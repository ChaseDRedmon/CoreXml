using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace System.Text.Xml.Cryptography;

/// <summary>Immutable summary produced by <see cref="XmlSecurityPreflight"/> after bounded structural and policy validation.</summary>
public sealed class XmlSecurityPreflightResult
{
    /// <summary>Gets the UTF-8 byte offset where the selected target element starts.</summary>
    public int TargetStartOffset { get; }

    /// <summary>Gets the UTF-8 byte length of the selected target element.</summary>
    public int TargetLength { get; }

    /// <summary>Gets the expanded name of the selected target element.</summary>
    public XmlExpandedName TargetName { get; }

    /// <summary>Gets the verified unique ID of the selected target element, or <see langword="null"/> for whole-document selection.</summary>
    public string? TargetId { get; }

    /// <summary>Gets the count of recognized profile IDs discovered in the document.</summary>
    public int IdCount { get; }

    /// <summary>Gets the count of <c>ds:Reference</c> elements inspected.</summary>
    public int ReferenceCount { get; }

    /// <summary>Gets the count of <c>ds:X509Certificate</c> elements inspected.</summary>
    public int CertificateCount { get; }

    /// <summary>Gets the count of <c>xenc:EncryptedData</c> and <c>xenc:EncryptedKey</c> elements inspected.</summary>
    public int EncryptedNodeCount { get; }

    /// <summary>Gets the aggregate decoded character count observed.</summary>
    public int DecodedCharacterCount { get; }

    /// <summary>Gets the aggregate decoded Base64 byte count observed across cryptographic elements.</summary>
    public int DecodedBase64ByteCount { get; }

    /// <summary>Gets the aggregate work units consumed during preflight.</summary>
    public long AggregateWorkUnits { get; }

    /// <summary>Gets the untrusted signer hint extracted from the first <c>ds:X509Certificate</c> / <c>ds:KeyName</c>, if present.</summary>
    public XmlSignerHint UntrustedSignerHint { get; }

    /// <summary>Gets the declared reference URIs discovered inside <c>ds:SignedInfo</c>.</summary>
    public IReadOnlyList<string> ReferenceUris => _referenceUris;

    private readonly ImmutableArray<string> _referenceUris;

    internal XmlSecurityPreflightResult(
        int targetStartOffset,
        int targetLength,
        XmlExpandedName targetName,
        string? targetId,
        int idCount,
        int referenceCount,
        int certificateCount,
        int encryptedNodeCount,
        int decodedCharacterCount,
        int decodedBase64ByteCount,
        long aggregateWorkUnits,
        XmlSignerHint untrustedSignerHint,
        ImmutableArray<string> referenceUris)
    {
        TargetStartOffset = targetStartOffset;
        TargetLength = targetLength;
        TargetName = targetName;
        TargetId = targetId;
        IdCount = idCount;
        ReferenceCount = referenceCount;
        CertificateCount = certificateCount;
        EncryptedNodeCount = encryptedNodeCount;
        DecodedCharacterCount = decodedCharacterCount;
        DecodedBase64ByteCount = decodedBase64ByteCount;
        AggregateWorkUnits = aggregateWorkUnits;
        UntrustedSignerHint = untrustedSignerHint;
        _referenceUris = referenceUris;
    }
}

/// <summary>
/// Bounded UTF-8 preflight analyzer that enforces DTD prohibition, resource limits, document-wide ID uniqueness,
/// exact target location, strict XMLDSig/XMLEnc structural rules, and algorithm/transform allowlists before
/// cryptographic operations execute.
/// </summary>
public static class XmlSecurityPreflight
{
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private const string XmlEncElementType = "http://www.w3.org/2001/04/xmlenc#Element";
    private const string XmlEncContentType = "http://www.w3.org/2001/04/xmlenc#Content";

    /// <summary>Analyzes a bounded UTF-8 XML payload and fails closed if any limit, profile, or target rule is violated.</summary>
    public static XmlSecurityPreflightResult Analyze(
        ReadOnlySpan<byte> utf8Xml,
        XmlTargetSelector targetSelector,
        XmlSignatureProfile? signatureProfile = null,
        XmlEncryptionProfile? encryptionProfile = null,
        XmlSecurityLimits? limits = null,
        CancellationToken cancellationToken = default) =>
        AnalyzeCore(utf8Xml, targetSelector, signatureProfile, encryptionProfile, limits, requireTargetReferenceMatch: true, cancellationToken);

    internal static XmlSecurityPreflightResult AnalyzeCore(
        ReadOnlySpan<byte> utf8Xml,
        XmlTargetSelector targetSelector,
        XmlSignatureProfile? signatureProfile,
        XmlEncryptionProfile? encryptionProfile,
        XmlSecurityLimits? limits,
        bool requireTargetReferenceMatch,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        XmlSecurityLimits effectiveLimits = limits ?? XmlSecurityLimits.Default;

        if (targetSelector.IdAttributeRule is not null && signatureProfile is not null &&
            !targetSelector.IdAttributeRule.Equals(signatureProfile.IdAttributeRule))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_RULE_MISMATCH");
        }

        if (utf8Xml.Length == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_EMPTY_INPUT");
        if (utf8Xml.Length > effectiveLimits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        cancellationToken.ThrowIfCancellationRequested();

        // Allow +1 in Utf8XmlReader (capped below int.MaxValue for MaxAttributes) so our own loop reports
        // deterministic LimitExceeded codes at N+1.
        int readerMaxDepth = effectiveLimits.MaxDepth < int.MaxValue ? effectiveLimits.MaxDepth + 1 : int.MaxValue;
        int readerMaxAttrs = Math.Min(effectiveLimits.MaxAttributesPerElement, int.MaxValue - 2) + 1;
        var readerState = new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = readerMaxDepth,
            MaxAttributes = readerMaxAttrs,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        });
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, readerState);

        XmlIdAttributeRule? idRule = targetSelector.IdAttributeRule ?? signatureProfile?.IdAttributeRule;

        var elementStack = new List<ElementFrame>(16);
        var bindings = new List<(string Prefix, string Uri, int Depth)>(16);
        var seenIds = idRule is not null ? new HashSet<string>(StringComparer.Ordinal) : null;
        var referenceUris = ImmutableArray.CreateBuilder<string>();

        int decodedChars = 0;
        int decodedBase64Bytes = 0;
        int signatureCount = 0;
        int referenceCount = 0;
        int certificateCount = 0;
        int encryptedNodeCount = 0;
        int canonicalEstimateBytes = 0;
        int canonicalActiveDepth = 0;
        long workUnits = 0;
        long nextCancelCheck = 256;

        int targetStart = -1;
        int targetLength = -1;
        XmlExpandedName? targetName = null;
        string? targetId = null;
        int targetMatchCount = 0;

        byte[]? firstCertDer = null;
        string? firstKeyName = null;

        var attrBuffer = new List<(string Local, string Prefix, string Value)>(8);
        var resolvedAttrNames = new List<(string Ns, string Local)>(8);
        HashSet<(string Ns, string Local)>? largeAttrNames = null;
        var leafText = new StringBuilder();

        try
        {
            bool more = reader.Read();
            while (more)
            {
                ChargeWork(1, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int depth = elementStack.Count + 1;
                    if (depth > effectiveLimits.MaxDepth)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DEPTH");

                    // Reject any child element nested inside a Base64 or KeyName leaf element.
                    if (elementStack.Count > 0 && IsLeafRole(elementStack[^1].Role))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNEXPECTED_CHILD_IN_LEAF");

                    int elemStart = (int)Unsafe.ByteOffset(ref MemoryMarshal.GetReference(utf8Xml), ref MemoryMarshal.GetReference(reader.NameSpan)) - 1;
                    int elemNameByteLen = reader.NameSpan.Length;
                    string elemPrefix = reader.GetPrefix();
                    string elemLocal = reader.GetLocalName();

                    attrBuffer.Clear();
                    int attrCount = 0;
                    int localNsBytes = 0;

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        attrCount++;
                        if (attrCount > effectiveLimits.MaxAttributesPerElement)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_ATTRIBUTES");
                        ChargeWork(1, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);

                        string aPrefix = reader.GetPrefix();
                        string aLocal = reader.GetLocalName();
                        string aVal = reader.GetString();
                        ChargeDecodedChars(aVal.Length, ref decodedChars, effectiveLimits);

                        if (aPrefix.Length == 0 && string.Equals(aLocal, "xmlns", StringComparison.Ordinal))
                        {
                            ValidateNamespaceDeclaration(string.Empty, aVal);
                            AddNamespaceBinding(string.Empty, aVal, depth, bindings, effectiveLimits, ref workUnits, ref nextCancelCheck, cancellationToken);
                            localNsBytes += EstimateNamespaceAttrBytes(string.Empty, aVal);
                        }
                        else if (string.Equals(aPrefix, "xmlns", StringComparison.Ordinal))
                        {
                            ValidateNamespaceDeclaration(aLocal, aVal);
                            AddNamespaceBinding(aLocal, aVal, depth, bindings, effectiveLimits, ref workUnits, ref nextCancelCheck, cancellationToken);
                            localNsBytes += EstimateNamespaceAttrBytes(aLocal, aVal);
                        }
                        else
                        {
                            attrBuffer.Add((aLocal, aPrefix, aVal));
                        }
                    }

                    string elemNs = ResolveNamespace(elemPrefix, bindings, isAttribute: false);

                    // Resolve attribute namespaces, enforce expanded-name uniqueness, and inspect profile attributes.
                    string? matchedIdOnThisElement = null;
                    string? algorithmAttr = null;
                    string? uriAttr = null;
                    string? typeAttr = null;
                    int ordinaryAttrCanonicalBytes = 0;

                    resolvedAttrNames.Clear();
                    largeAttrNames?.Clear();
                    if (attrBuffer.Count > 8)
                        largeAttrNames ??= new HashSet<(string, string)>(attrBuffer.Count);

                    for (int i = 0; i < attrBuffer.Count; i++)
                    {
                        (string aLocal, string aPrefix, string aVal) = attrBuffer[i];
                        string aNs = ResolveNamespace(aPrefix, bindings, isAttribute: true);

                        if (attrBuffer.Count > 8)
                        {
                            if (!largeAttrNames!.Add((aNs, aLocal)))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DUPLICATE_ATTRIBUTE");
                        }
                        else
                        {
                            for (int j = 0; j < resolvedAttrNames.Count; j++)
                            {
                                if (string.Equals(resolvedAttrNames[j].Ns, aNs, StringComparison.Ordinal) &&
                                    string.Equals(resolvedAttrNames[j].Local, aLocal, StringComparison.Ordinal))
                                {
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DUPLICATE_ATTRIBUTE");
                                }
                            }
                            resolvedAttrNames.Add((aNs, aLocal));
                        }

                        ordinaryAttrCanonicalBytes += EstimateAttributeCanonicalBytes(aPrefix, aLocal, aVal);

                        if (idRule is not null && idRule.Matches(aLocal, aNs))
                        {
                            ChargeWork(2, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            if (!IsValidNcName(aVal.AsSpan()))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_ID");
                            if (!seenIds!.Add(aVal))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_DUPLICATE_ID");
                            if (seenIds.Count > effectiveLimits.MaxIdsInDocument)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_IDS");
                            matchedIdOnThisElement = aVal;
                        }

                        if (aNs.Length == 0)
                        {
                            if (string.Equals(aLocal, "Algorithm", StringComparison.Ordinal)) algorithmAttr = aVal;
                            else if (string.Equals(aLocal, "URI", StringComparison.Ordinal)) uriAttr = aVal;
                            else if (string.Equals(aLocal, "Type", StringComparison.Ordinal)) typeAttr = aVal;
                        }
                    }

                    // Determine target match
                    bool isTarget = false;
                    if (targetSelector.IsWholeDocument)
                    {
                        if (depth == 1)
                        {
                            if (targetSelector.ElementName is { } expectedRoot &&
                                (!string.Equals(elemLocal, expectedRoot.Name, StringComparison.Ordinal) ||
                                 !string.Equals(elemNs, expectedRoot.Namespace, StringComparison.Ordinal)))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_TARGET_ROOT_MISMATCH");
                            }
                            isTarget = true;
                            targetMatchCount++;
                            targetStart = elemStart;
                            targetName = new XmlExpandedName(elemLocal, elemNs);
                            targetId = matchedIdOnThisElement;
                        }
                    }
                    else if ((targetSelector.IdAttributeRule is null || matchedIdOnThisElement is not null) &&
                        string.Equals(elemLocal, targetSelector.ElementName!.Name, StringComparison.Ordinal) &&
                        string.Equals(elemNs, targetSelector.ElementName.Namespace, StringComparison.Ordinal) &&
                        AncestorPathMatches(elementStack, targetSelector.ExpectedAncestorPath))
                    {
                        targetMatchCount++;
                        if (targetMatchCount > 1)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_AMBIGUOUS_TARGET");
                        isTarget = true;
                        targetStart = elemStart;
                        targetName = new XmlExpandedName(elemLocal, elemNs);
                        targetId = matchedIdOnThisElement;
                    }

                    // Determine strict per-frame cryptographic role using immediate parent only.
                    ElementFrame? parent = elementStack.Count > 0 ? elementStack[^1] : null;
                    ElementRole parentRole = parent?.Role ?? ElementRole.None;
                    ElementRole role = ClassifyCryptoRole(elemNs, elemLocal, parentRole, signatureProfile is not null, encryptionProfile is not null);

                    var frame = new ElementFrame(elemLocal, elemNs, elemStart, isTarget, role);

                    // Charge conservative canonical expansion estimate for target / SignedInfo subtrees.
                    if (isTarget || role == ElementRole.DsSignedInfo)
                    {
                        if (canonicalActiveDepth == 0)
                        {
                            // Charge inherited in-scope ancestor namespace declarations on entry.
                            int inheritedNsBytes = 0;
                            for (int b = 0; b < bindings.Count; b++)
                            {
                                if (bindings[b].Depth < depth)
                                    inheritedNsBytes += EstimateNamespaceAttrBytes(bindings[b].Prefix, bindings[b].Uri);
                            }
                            ChargeCanonicalBytes(inheritedNsBytes, ref canonicalEstimateBytes, effectiveLimits);
                        }
                        canonicalActiveDepth++;
                    }
                    if (canonicalActiveDepth > 0)
                    {
                        // Charge full open + close tag bytes (<name ...></name>) so self-closing expansion is bounded.
                        int tagCanonicalBytes = (elemNameByteLen * 2) + 5 + localNsBytes + ordinaryAttrCanonicalBytes;
                        ChargeCanonicalBytes(tagCanonicalBytes, ref canonicalEstimateBytes, effectiveLimits);
                    }

                    // Apply strict structural, quota, and allowlist validation by role.
                    switch (role)
                    {
                        case ElementRole.DsSignature:
                            signatureCount++;
                            if (signatureProfile is not null && !signatureProfile.AllowMultipleReferences && signatureCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MULTIPLE_SIGNATURES");
                            break;

                        case ElementRole.DsSignedInfo:
                            parent!.ChildSignedInfoCount++;
                            if (parent.ChildSignedInfoCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNED_INFO");
                            break;

                        case ElementRole.DsCanonicalizationMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            parent!.ChildC14nCount++;
                            if (parent.ChildC14nCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_C14N");
                            if (signatureProfile is not null && !signatureProfile.IsCanonicalizationAlgorithmAllowed(algorithmAttr, out _))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_C14N");
                            break;

                        case ElementRole.DsSignatureMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            parent!.ChildSigMethodCount++;
                            if (parent.ChildSigMethodCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNATURE_METHOD");
                            if (signatureProfile is not null)
                            {
                                if (!signatureProfile.IsSignatureAlgorithmAllowed(algorithmAttr, out XmlSignatureAlgorithm sigAlg))
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_SIGNATURE_ALG");
                                XmlCryptoProviderCapabilities.EnsureSupported(sigAlg);
                            }
                            break;

                        case ElementRole.DsReference:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            referenceCount++;
                            parent!.ChildRefCount++;
                            if (referenceCount > effectiveLimits.MaxReferences)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_REFERENCES");
                            if (signatureProfile is not null && !signatureProfile.AllowMultipleReferences && referenceCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MULTIPLE_REFERENCES_DISALLOWED");

                            ValidateReferenceUri(uriAttr, signatureProfile);
                            referenceUris.Add(uriAttr!);
                            break;

                        case ElementRole.DsTransforms:
                            parent!.ChildTransformsCount++;
                            if (parent.ChildTransformsCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_TRANSFORMS");
                            frame.TransformUris = [];
                            break;

                        case ElementRole.DsTransform:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            parent!.TransformUris!.Add(algorithmAttr ?? string.Empty);
                            if (parent.TransformUris.Count > effectiveLimits.MaxTransformsPerReference)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_TRANSFORMS");
                            if (!XmlSecurityAlgorithmUris.TryParseTransformAlgorithm(algorithmAttr, out _))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_TRANSFORM");
                            break;

                        case ElementRole.DsDigestMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            if (parentRole == ElementRole.DsReference)
                            {
                                parent!.ChildDigestMethodCount++;
                                if (parent.ChildDigestMethodCount > 1)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_DIGEST_METHOD");
                                if (signatureProfile is not null)
                                {
                                    if (!signatureProfile.IsDigestAlgorithmAllowed(algorithmAttr, out XmlDigestAlgorithm digestAlg))
                                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_DIGEST_ALG");
                                    XmlCryptoProviderCapabilities.EnsureSupported(digestAlg);
                                }
                            }
                            else if (parentRole == ElementRole.XencKeyEncryptionMethod)
                            {
                                if (parent!.PendingKeyMgmtDigest is not null)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_DIGEST_METHOD");
                                parent.PendingKeyMgmtDigest = algorithmAttr ?? string.Empty;
                            }
                            break;

                        case ElementRole.DsDigestValue:
                            parent!.ChildDigestValueCount++;
                            if (parent.ChildDigestValueCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_DIGEST_VALUE");
                            leafText.Clear();
                            break;

                        case ElementRole.DsSignatureValue:
                            parent!.ChildSigValueCount++;
                            if (parent.ChildSigValueCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNATURE_VALUE");
                            leafText.Clear();
                            break;

                        case ElementRole.DsX509Certificate:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            certificateCount++;
                            if (certificateCount > effectiveLimits.MaxCertificatesInKeyInfo)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_CERTIFICATES");
                            leafText.Clear();
                            break;

                        case ElementRole.DsKeyInfo:
                            if (parent is not null && parentRole is ElementRole.XencEncryptedData or ElementRole.XencEncryptedKey)
                            {
                                parent.ChildKeyInfoCount++;
                                if (parent.ChildKeyInfoCount > 1)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_KEY_INFO");
                            }
                            break;

                        case ElementRole.DsKeyName:
                            leafText.Clear();
                            break;

                        case ElementRole.XencEncryptedData:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            encryptedNodeCount++;
                            if (encryptedNodeCount > effectiveLimits.MaxEncryptedNodes)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_ENCRYPTED_NODES");
                            if (encryptionProfile is not null)
                                ValidateEncryptionDataType(typeAttr, encryptionProfile);
                            break;

                        case ElementRole.XencEncryptedKey:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            for (int a = 0; a < elementStack.Count; a++)
                            {
                                if (elementStack[a].Role == ElementRole.XencEncryptedKey)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_RECURSIVE_ENCRYPTED_KEY");
                            }
                            encryptedNodeCount++;
                            if (encryptedNodeCount > effectiveLimits.MaxEncryptedNodes)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_ENCRYPTED_NODES");
                            break;

                        case ElementRole.XencContentEncryptionMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            parent!.ChildEncMethodCount++;
                            if (parent.ChildEncMethodCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_ENC_METHOD");
                            if (encryptionProfile is not null)
                            {
                                if (!encryptionProfile.IsContentEncryptionAlgorithmAllowed(algorithmAttr, out XmlContentEncryptionAlgorithm contentAlg))
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_ENC_ALG");
                                XmlCryptoProviderCapabilities.EnsureSupported(contentAlg);
                            }
                            break;

                        case ElementRole.XencKeyEncryptionMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            parent!.ChildEncMethodCount++;
                            if (parent.ChildEncMethodCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_ENC_METHOD");
                            frame.PendingKeyMgmtAlg = algorithmAttr;
                            break;

                        case ElementRole.XencMgf:
                            if (parent!.PendingKeyMgmtMgf is not null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_MGF");
                            parent.PendingKeyMgmtMgf = algorithmAttr ?? string.Empty;
                            break;

                        case ElementRole.XencCipherData:
                            parent!.ChildCipherDataCount++;
                            if (parent.ChildCipherDataCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_CIPHER_DATA");
                            break;

                        case ElementRole.XencCipherValue:
                            parent!.ChildCipherValueCount++;
                            if (parent.ChildCipherValueCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_CIPHER_VALUE");
                            leafText.Clear();
                            break;
                    }

                    elementStack.Add(frame);
                    continue; // Process the first non-attribute token already read into `reader`.
                }

                if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (elementStack.Count == 0)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML");

                    int depth = elementStack.Count;
                    ElementFrame frame = elementStack[depth - 1];
                    elementStack.RemoveAt(depth - 1);

                    int endOffset = checked((int)reader.BytesConsumed);
                    if (frame.IsTarget)
                        targetLength = endOffset - frame.StartOffset;
                    if (frame.IsTarget || frame.Role == ElementRole.DsSignedInfo)
                        canonicalActiveDepth--;

                    // Validate closed frame completeness & Base64 leaf decoding.
                    switch (frame.Role)
                    {
                        case ElementRole.DsSignature:
                            if (signatureProfile is not null && (frame.ChildSignedInfoCount != 1 || frame.ChildSigValueCount != 1))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_SIGNATURE");
                            break;

                        case ElementRole.DsSignedInfo:
                            if (signatureProfile is not null &&
                                (frame.ChildC14nCount != 1 || frame.ChildSigMethodCount != 1 || frame.ChildRefCount == 0))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_SIGNED_INFO");
                            }
                            break;

                        case ElementRole.DsTransforms:
                            if (signatureProfile is not null &&
                                signatureProfile.RequiredTransforms.Count > 0 &&
                                !signatureProfile.MatchesRequiredTransforms(frame.TransformUris ?? (IReadOnlyList<string>)[]))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_TRANSFORM_MISMATCH");
                            }
                            break;

                        case ElementRole.DsReference:
                            if (signatureProfile is not null)
                            {
                                if (frame.ChildDigestMethodCount != 1 || frame.ChildDigestValueCount != 1)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_REFERENCE");
                                if (frame.ChildTransformsCount == 0 && signatureProfile.RequiredTransforms.Count > 0)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_TRANSFORM_MISMATCH");
                            }
                            break;

                        case ElementRole.DsX509Certificate:
                            byte[] certBytes = DecodeAndChargeBase64(leafText, ref decodedBase64Bytes, effectiveLimits, retainBytes: firstCertDer is null)!;
                            if (firstCertDer is null)
                                firstCertDer = certBytes;
                            leafText.Clear();
                            break;

                        case ElementRole.DsSignatureValue:
                        case ElementRole.DsDigestValue:
                        case ElementRole.XencCipherValue:
                            _ = DecodeAndChargeBase64(leafText, ref decodedBase64Bytes, effectiveLimits, retainBytes: false);
                            leafText.Clear();
                            break;

                        case ElementRole.DsKeyName:
                            if (firstKeyName is null && leafText.Length > 0)
                                firstKeyName = leafText.ToString();
                            leafText.Clear();
                            break;

                        case ElementRole.XencKeyEncryptionMethod:
                            if (encryptionProfile is not null)
                            {
                                if (!encryptionProfile.IsKeyManagementAlgorithmAllowed(
                                    frame.PendingKeyMgmtAlg, frame.PendingKeyMgmtDigest, frame.PendingKeyMgmtMgf, out XmlKeyManagementAlgorithm kmAlg))
                                {
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_KEYMGMT_ALG");
                                }
                                XmlCryptoProviderCapabilities.EnsureSupported(kmAlg);
                            }
                            break;

                        case ElementRole.XencEncryptedData:
                        case ElementRole.XencEncryptedKey:
                            if (encryptionProfile is not null && (frame.ChildEncMethodCount != 1 || frame.ChildCipherDataCount != 1))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_ENCRYPTED_NODE");
                            break;

                        case ElementRole.XencCipherData:
                            if (encryptionProfile is not null && frame.ChildCipherValueCount != 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_CIPHER_DATA");
                            break;
                    }

                    while (bindings.Count > 0 && bindings[^1].Depth == depth)
                        bindings.RemoveAt(bindings.Count - 1);
                }
                else if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace
                         or XmlTokenType.Comment or XmlTokenType.ProcessingInstruction)
                {
                    ReadOnlySpan<byte> valSpan = reader.ValueSpan;
                    string? unescaped = reader.ValueIsEscaped ? reader.GetString() : null;
                    int charCount = unescaped?.Length ?? Encoding.UTF8.GetCharCount(valSpan);
                    ChargeDecodedChars(charCount, ref decodedChars, effectiveLimits);

                    if (canonicalActiveDepth > 0)
                    {
                        int canonicalBytes = EstimateContentCanonicalBytes(reader.TokenType, valSpan, unescaped);
                        ChargeCanonicalBytes(canonicalBytes, ref canonicalEstimateBytes, effectiveLimits);
                    }

                    if (elementStack.Count > 0 && reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                    {
                        ElementRole activeRole = elementStack[^1].Role;
                        if (IsBase64LeafRole(activeRole))
                        {
                            string chunkText = unescaped ?? reader.GetString();
                            AppendBase64ChunkBounded(leafText, chunkText, decodedBase64Bytes, effectiveLimits);
                        }
                        else if (activeRole == ElementRole.DsKeyName && firstKeyName is null)
                        {
                            leafText.Append(unescaped ?? reader.GetString());
                        }
                    }
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (NotSupportedException ex)
        {
            long pos = reader.BytesConsumed;
            if (pos >= 0 && pos <= utf8Xml.Length - 9 && utf8Xml.Slice((int)pos).StartsWith("<!DOCTYPE"u8))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex);
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }
        catch (InvalidOperationException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_READER", ex);
        }
        catch (Exception ex) when (ex is FormatException or XmlProcessingException)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }

        if (targetMatchCount == 0 || targetStart < 0 || targetLength <= 0 || targetName is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_TARGET_NOT_FOUND");

        // When a signature profile is active and references were found, ensure the target matches the declared reference.
        if (requireTargetReferenceMatch && signatureProfile is not null && referenceUris.Count > 0)
        {
            string expectedUri = targetSelector.IsWholeDocument ? string.Empty : "#" + targetId;
            bool matchedRef = false;
            for (int i = 0; i < referenceUris.Count; i++)
            {
                if (string.Equals(referenceUris[i], expectedUri, StringComparison.Ordinal))
                {
                    matchedRef = true;
                    break;
                }
            }
            if (!matchedRef)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_TARGET_REFERENCE_MISMATCH");
        }

        XmlSignerHint hint = (firstCertDer is null && firstKeyName is null)
            ? XmlSignerHint.Empty
            : new XmlSignerHint(firstCertDer is not null ? firstCertDer : ReadOnlyMemory<byte>.Empty, firstKeyName);

        return new XmlSecurityPreflightResult(
            targetStart,
            targetLength,
            targetName,
            targetId,
            seenIds?.Count ?? 0,
            referenceCount,
            certificateCount,
            encryptedNodeCount,
            decodedChars,
            decodedBase64Bytes,
            workUnits,
            hint,
            referenceUris.ToImmutable());
    }

    /// <summary>Reads at most <see cref="XmlSecurityLimits.MaxInputBytes"/> from <paramref name="stream"/> into a bounded pooled buffer and runs preflight.</summary>
    public static async ValueTask<XmlSecurityPreflightResult> AnalyzeAsync(
        Stream stream,
        XmlTargetSelector targetSelector,
        XmlSignatureProfile? signatureProfile = null,
        XmlEncryptionProfile? encryptionProfile = null,
        XmlSecurityLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(targetSelector);
        XmlSecurityLimits effectiveLimits = limits ?? XmlSecurityLimits.Default;

        int maxBytes = effectiveLimits.MaxInputBytes;
        int initialSize = Math.Min(maxBytes, 16 * 1024);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(initialSize);
        int totalRead = 0;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (totalRead >= maxBytes)
                {
                    // Probe one more byte to detect overflow without allocating unbounded memory.
                    byte[] probe = ArrayPool<byte>.Shared.Rent(1);
                    try
                    {
                        int extra = await stream.ReadAsync(probe.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
                        if (extra > 0)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(probe.AsSpan(0, 1));
                        ArrayPool<byte>.Shared.Return(probe);
                    }
                    break;
                }

                if (totalRead == buffer.Length)
                {
                    int nextSize = (int)Math.Min((long)buffer.Length * 2, maxBytes);
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    buffer.AsSpan(0, totalRead).CopyTo(grown);
                    CryptographicOperations.ZeroMemory(buffer.AsSpan(0, totalRead));
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = grown;
                }

                int space = Math.Min(buffer.Length - totalRead, maxBytes - totalRead);
                int read = await stream.ReadAsync(buffer.AsMemory(totalRead, space), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                totalRead += read;
            }

            return Analyze(buffer.AsSpan(0, totalRead), targetSelector, signatureProfile, encryptionProfile, effectiveLimits, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer.AsSpan(0, totalRead));
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static ElementRole ClassifyCryptoRole(
        string ns,
        string local,
        ElementRole parentRole,
        bool hasSigProfile,
        bool hasEncProfile)
    {
        if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal))
        {
            return local switch
            {
                "Signature" => parentRole == ElementRole.None
                    ? ElementRole.DsSignature
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "SignedInfo" => parentRole == ElementRole.DsSignature
                    ? ElementRole.DsSignedInfo
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "CanonicalizationMethod" => parentRole == ElementRole.DsSignedInfo
                    ? ElementRole.DsCanonicalizationMethod
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "SignatureMethod" => parentRole == ElementRole.DsSignedInfo
                    ? ElementRole.DsSignatureMethod
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "Reference" => parentRole == ElementRole.DsSignedInfo
                    ? ElementRole.DsReference
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "Transforms" => parentRole == ElementRole.DsReference
                    ? ElementRole.DsTransforms
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "Transform" => parentRole == ElementRole.DsTransforms
                    ? ElementRole.DsTransform
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "DigestMethod" => parentRole is ElementRole.DsReference or ElementRole.XencKeyEncryptionMethod
                    ? ElementRole.DsDigestMethod
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "DigestValue" => parentRole == ElementRole.DsReference
                    ? ElementRole.DsDigestValue
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "SignatureValue" => parentRole == ElementRole.DsSignature
                    ? ElementRole.DsSignatureValue
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "KeyInfo" => parentRole is ElementRole.DsSignature or ElementRole.XencEncryptedData or ElementRole.XencEncryptedKey or ElementRole.None
                    ? ElementRole.DsKeyInfo
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "X509Data" => parentRole == ElementRole.DsKeyInfo
                    ? ElementRole.DsX509Data
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "X509Certificate" => parentRole == ElementRole.DsX509Data
                    ? ElementRole.DsX509Certificate
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "KeyName" => parentRole == ElementRole.DsKeyInfo
                    ? ElementRole.DsKeyName
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                "RetrievalMethod" when hasEncProfile || parentRole == ElementRole.DsKeyInfo =>
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_EXTERNAL_KEY_REF"),
                _ when hasSigProfile && parentRole is ElementRole.DsSignedInfo or ElementRole.DsReference or ElementRole.DsTransforms =>
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE"),
                _ when hasEncProfile && parentRole is ElementRole.XencEncryptedData or ElementRole.XencEncryptedKey or ElementRole.XencCipherData or ElementRole.XencContentEncryptionMethod or ElementRole.XencKeyEncryptionMethod or ElementRole.DsKeyInfo or ElementRole.DsX509Data =>
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE"),
                _ => ElementRole.None,
            };
        }

        if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal))
        {
            return local switch
            {
                "CipherReference" => throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_EXTERNAL_CIPHER_REF"),
                "OAEPparams" => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_OAEP_PARAMS"),
                "EncryptedData" => parentRole == ElementRole.None
                    ? ElementRole.XencEncryptedData
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE"),
                "EncryptedKey" => parentRole is ElementRole.DsKeyInfo or ElementRole.None
                    ? ElementRole.XencEncryptedKey
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE"),
                "EncryptionMethod" => parentRole switch
                {
                    ElementRole.XencEncryptedData => ElementRole.XencContentEncryptionMethod,
                    ElementRole.XencEncryptedKey => ElementRole.XencKeyEncryptionMethod,
                    _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE"),
                },
                "CipherData" => parentRole is ElementRole.XencEncryptedData or ElementRole.XencEncryptedKey
                    ? ElementRole.XencCipherData
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE"),
                "CipherValue" => parentRole == ElementRole.XencCipherData
                    ? ElementRole.XencCipherValue
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE"),
                _ when hasEncProfile && parentRole is ElementRole.XencEncryptedData or ElementRole.XencEncryptedKey or ElementRole.XencCipherData or ElementRole.XencContentEncryptionMethod or ElementRole.XencKeyEncryptionMethod or ElementRole.DsKeyInfo or ElementRole.DsX509Data =>
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE"),
                _ => ElementRole.None,
            };
        }

        if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEnc11Namespace, StringComparison.Ordinal))
        {
            if (string.Equals(local, "MGF", StringComparison.Ordinal))
            {
                return parentRole == ElementRole.XencKeyEncryptionMethod
                    ? ElementRole.XencMgf
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
            }
            if (hasEncProfile && parentRole is ElementRole.XencEncryptedData or ElementRole.XencEncryptedKey or ElementRole.XencContentEncryptionMethod or ElementRole.XencKeyEncryptionMethod or ElementRole.XencCipherData or ElementRole.DsKeyInfo or ElementRole.DsX509Data)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
        }

        if (hasEncProfile && parentRole is ElementRole.XencEncryptedData or ElementRole.XencEncryptedKey or ElementRole.XencContentEncryptionMethod or ElementRole.XencKeyEncryptionMethod or ElementRole.XencCipherData or ElementRole.DsKeyInfo or ElementRole.DsX509Data)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");

        return ElementRole.None;
    }

    private static bool IsBase64LeafRole(ElementRole role) => role is
        ElementRole.DsX509Certificate or
        ElementRole.DsSignatureValue or
        ElementRole.DsDigestValue or
        ElementRole.XencCipherValue;

    private static bool IsLeafRole(ElementRole role) =>
        IsBase64LeafRole(role) || role == ElementRole.DsKeyName;

    private static void ValidateReferenceUri(string? uri, XmlSignatureProfile? profile)
    {
        if (uri is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MISSING_REFERENCE_URI");

        if (uri.Length == 0)
        {
            if (profile is not null && !profile.AllowWholeDocumentReference)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_WHOLE_DOC_REF_DISALLOWED");
            return;
        }

        if (uri[0] == '#')
        {
            if (uri.Length < 2 || !IsValidNcName(uri.AsSpan(1)))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_EXTERNAL_REFERENCE");

            if (profile is not null && !profile.AllowSameDocumentIdReference)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_REF_DISALLOWED");
            return;
        }

        if (uri.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
        {
            if (profile is null || !profile.AllowContentIdReferences || !profile.AllowDetachedReferences || uri.Length < 5 || uri.Length > 2048 || ContainsWhitespaceOrControl(uri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_CID_REQUIRES_ATTACHMENT_PROFILE");
            return;
        }

        if (profile is null || !profile.AllowDetachedReferences || uri.Length > 2048 || ContainsWhitespaceOrControl(uri))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_EXTERNAL_REFERENCE");
    }

    private static bool ContainsWhitespaceOrControl(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c <= 0x20 || c == 0x7F)
                return true;
        }
        return false;
    }

    private static void ValidateEncryptionDataType(string? typeAttr, XmlEncryptionProfile profile)
    {
        if (typeAttr is null) return;
        if (string.Equals(typeAttr, XmlEncElementType, StringComparison.Ordinal))
        {
            if (!profile.AllowElementReplacement)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ENC_TYPE_DISALLOWED");
            return;
        }
        if (string.Equals(typeAttr, XmlEncContentType, StringComparison.Ordinal))
        {
            if (!profile.AllowContentReplacement)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ENC_TYPE_DISALLOWED");
            return;
        }
        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ENC_TYPE_DISALLOWED");
    }

    private static void ValidateNamespaceDeclaration(string prefix, string uri)
    {
        if (prefix.Length == 0)
        {
            if (string.Equals(uri, XmlNamespace, StringComparison.Ordinal) ||
                string.Equals(uri, XmlnsNamespace, StringComparison.Ordinal))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_NAMESPACE_DECL");
            }
            return;
        }

        // Namespaces in XML 1.0 §3: prefix undeclaration (xmlns:p="") is illegal.
        if (uri.Length == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_NAMESPACE_DECL");

        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal) ||
            string.Equals(uri, XmlnsNamespace, StringComparison.Ordinal))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_NAMESPACE_DECL");
        }

        if (string.Equals(prefix, "xml", StringComparison.Ordinal))
        {
            if (!string.Equals(uri, XmlNamespace, StringComparison.Ordinal))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_NAMESPACE_DECL");
        }
        else if (string.Equals(uri, XmlNamespace, StringComparison.Ordinal))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_NAMESPACE_DECL");
        }
    }

    private static void AddNamespaceBinding(
        string prefix,
        string uri,
        int depth,
        List<(string Prefix, string Uri, int Depth)> bindings,
        XmlSecurityLimits limits,
        ref long workUnits,
        ref long nextCancelCheck,
        CancellationToken cancellationToken)
    {
        ChargeWork(1, ref workUnits, ref nextCancelCheck, limits, cancellationToken);
        if (bindings.Count >= limits.MaxNamespaceBindings)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_NAMESPACES");
        bindings.Add((prefix, uri, depth));
    }

    private static string ResolveNamespace(string prefix, List<(string Prefix, string Uri, int Depth)> bindings, bool isAttribute)
    {
        if (prefix.Length == 0)
        {
            if (isAttribute) return string.Empty;
        }
        else if (string.Equals(prefix, "xml", StringComparison.Ordinal))
        {
            return XmlNamespace;
        }
        else if (string.Equals(prefix, "xmlns", StringComparison.Ordinal))
        {
            return XmlnsNamespace;
        }

        for (int i = bindings.Count - 1; i >= 0; i--)
        {
            if (string.Equals(bindings[i].Prefix, prefix, StringComparison.Ordinal))
                return bindings[i].Uri;
        }

        if (prefix.Length > 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNBOUND_PREFIX");
        return string.Empty;
    }

    private static bool AncestorPathMatches(List<ElementFrame> stack, IReadOnlyList<XmlExpandedName> expectedPath)
    {
        if (stack.Count != expectedPath.Count)
            return false;
        for (int i = 0; i < expectedPath.Count; i++)
        {
            if (!string.Equals(stack[i].LocalName, expectedPath[i].Name, StringComparison.Ordinal) ||
                !string.Equals(stack[i].NamespaceUri, expectedPath[i].Namespace, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    private static void AppendBase64ChunkBounded(StringBuilder target, string chunk, int alreadyDecodedBytes, XmlSecurityLimits limits)
    {
        int remainingBytes = limits.MaxDecodedBase64Bytes - alreadyDecodedBytes;
        // Maximum non-whitespace Base64 characters that can legally decode into <= remainingBytes.
        long maxChars = (((long)remainingBytes + 2) / 3) * 4;
        for (int i = 0; i < chunk.Length; i++)
        {
            char c = chunk[i];
            if (c is ' ' or '\t' or '\r' or '\n') continue;
            if (target.Length >= maxChars)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64");
            target.Append(c);
        }
    }

    private static byte[]? DecodeAndChargeBase64(StringBuilder cleanChars, ref int totalDecodedBytes, XmlSecurityLimits limits, bool retainBytes)
    {
        if (cleanChars.Length == 0 || (cleanChars.Length & 3) != 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");

        int padding = 0;
        if (cleanChars[^1] == '=') padding++;
        if (cleanChars.Length >= 2 && cleanChars[^2] == '=') padding++;
        int expectedDecoded = (cleanChars.Length / 4) * 3 - padding;
        if (expectedDecoded <= 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");
        if (expectedDecoded > limits.MaxDecodedBase64Bytes - totalDecodedBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64");

        char[] rentedChars = ArrayPool<char>.Shared.Rent(cleanChars.Length);
        byte[] rentedBytes = ArrayPool<byte>.Shared.Rent(expectedDecoded);
        try
        {
            cleanChars.CopyTo(0, rentedChars, 0, cleanChars.Length);
            if (!Convert.TryFromBase64Chars(rentedChars.AsSpan(0, cleanChars.Length), rentedBytes, out int written) || written == 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");
            if (written > limits.MaxDecodedBase64Bytes - totalDecodedBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64");
            totalDecodedBytes += written;
            return retainBytes ? rentedBytes.AsSpan(0, written).ToArray() : null;
        }
        finally
        {
            Array.Clear(rentedChars, 0, cleanChars.Length);
            CryptographicOperations.ZeroMemory(rentedBytes.AsSpan(0, expectedDecoded));
            ArrayPool<char>.Shared.Return(rentedChars);
            ArrayPool<byte>.Shared.Return(rentedBytes);
        }
    }

    private static void ChargeDecodedChars(int count, ref int total, XmlSecurityLimits limits)
    {
        if (count > limits.MaxDecodedCharacters - total)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DECODED_CHARS");
        total += count;
    }

    private static void ChargeCanonicalBytes(int delta, ref int total, XmlSecurityLimits limits)
    {
        if (delta > limits.MaxExpandedCanonicalBytes - total)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_EXPANDED_CANONICAL");
        total += delta;
    }

    private static void ChargeWork(long units, ref long total, ref long nextCancelCheck, XmlSecurityLimits limits, CancellationToken cancellationToken)
    {
        if (units > limits.MaxAggregateWorkUnits - total)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK");
        total += units;
        if (total >= nextCancelCheck)
        {
            cancellationToken.ThrowIfCancellationRequested();
            nextCancelCheck = total + 256;
        }
    }

    private static int EstimateNamespaceAttrBytes(string prefix, string uri) =>
        (prefix.Length == 0 ? 6 : 7 + Encoding.UTF8.GetByteCount(prefix)) +
        EstimateCanonicalAttributeValueBytes(uri) + 3;

    private static int EstimateAttributeCanonicalBytes(string prefix, string local, string value) =>
        1 + (prefix.Length == 0 ? 0 : Encoding.UTF8.GetByteCount(prefix) + 1) +
        Encoding.UTF8.GetByteCount(local) + 3 + EstimateCanonicalAttributeValueBytes(value);

    private static int EstimateCanonicalAttributeValueBytes(string value)
    {
        int bytes = 0;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            bytes += c switch
            {
                '"' => 6,        // &quot;
                '&' => 5,        // &amp;
                '<' => 4,        // &lt;
                '\t' or '\n' or '\r' => 5, // &#x9; / &#xA; / &#xD;
                < (char)0x80 => 1,
                _ => char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])
                    ? ConsumeSurrogate(ref i)
                    : (c < 0x800 ? 2 : 3),
            };
        }
        return bytes;

        static int ConsumeSurrogate(ref int index)
        {
            index++;
            return 4;
        }
    }

    private static int EstimateContentCanonicalBytes(XmlTokenType tokenType, ReadOnlySpan<byte> rawSpan, string? unescaped)
    {
        if (tokenType == XmlTokenType.Comment)
            return rawSpan.Length + 7;
        if (tokenType == XmlTokenType.ProcessingInstruction)
            return rawSpan.Length + 6;
        if (unescaped is not null)
        {
            int bytes = 0;
            for (int i = 0; i < unescaped.Length; i++)
            {
                char c = unescaped[i];
                bytes += c switch
                {
                    '&' => 5,
                    '<' or '>' => 4,
                    '\r' => 5,
                    < (char)0x80 => 1,
                    _ => char.IsHighSurrogate(c) && i + 1 < unescaped.Length && char.IsLowSurrogate(unescaped[i + 1])
                        ? ConsumePair(ref i)
                        : (c < 0x800 ? 2 : 3),
                };
            }
            return bytes;
        }

        int rawBytes = 0;
        for (int i = 0; i < rawSpan.Length; i++)
        {
            byte b = rawSpan[i];
            rawBytes += b switch
            {
                (byte)'&' => 5,
                (byte)'<' or (byte)'>' => 4,
                (byte)'\r' => 5,
                _ => 1,
            };
        }
        return rawBytes;

        static int ConsumePair(ref int index)
        {
            index++;
            return 4;
        }
    }

    // XML 1.0 Fifth Edition NCName (NameStartChar without ':' followed by NameChar without ':').
    private static bool IsValidNcName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty) return false;
        for (int i = 0; i < name.Length; i++)
        {
            int scalar = name[i];
            bool start = i == 0;
            if (char.IsHighSurrogate(name[i]))
            {
                if (i + 1 >= name.Length || !char.IsLowSurrogate(name[i + 1])) return false;
                scalar = char.ConvertToUtf32(name[i], name[++i]);
            }
            else if (char.IsLowSurrogate(name[i]))
            {
                return false;
            }
            if (scalar == ':') return false;
            if (start ? !IsNcNameStartScalar(scalar) : !IsNcNameCharScalar(scalar)) return false;
        }
        return true;

        static bool IsNcNameStartScalar(int c) =>
            c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_'
            or (>= 0xC0 and <= 0xD6) or (>= 0xD8 and <= 0xF6) or (>= 0xF8 and <= 0x2FF)
            or (>= 0x370 and <= 0x37D) or (>= 0x37F and <= 0x1FFF) or (>= 0x200C and <= 0x200D)
            or (>= 0x2070 and <= 0x218F) or (>= 0x2C00 and <= 0x2FEF) or (>= 0x3001 and <= 0xD7FF)
            or (>= 0xF900 and <= 0xFDCF) or (>= 0xFDF0 and <= 0xFFFD) or (>= 0x10000 and <= 0xEFFFF);

        static bool IsNcNameCharScalar(int c) =>
            IsNcNameStartScalar(c) ||
            c is '-' or '.' or (>= '0' and <= '9') or 0xB7 or (>= 0x300 and <= 0x36F) or (>= 0x203F and <= 0x2040);
    }

    private enum ElementRole
    {
        None = 0,
        DsSignature,
        DsSignedInfo,
        DsCanonicalizationMethod,
        DsSignatureMethod,
        DsReference,
        DsTransforms,
        DsTransform,
        DsDigestMethod,
        DsDigestValue,
        DsSignatureValue,
        DsKeyInfo,
        DsX509Data,
        DsX509Certificate,
        DsKeyName,
        XencEncryptedData,
        XencEncryptedKey,
        XencContentEncryptionMethod,
        XencKeyEncryptionMethod,
        XencMgf,
        XencCipherData,
        XencCipherValue,
    }

    private sealed class ElementFrame(string localName, string namespaceUri, int startOffset, bool isTarget, ElementRole role)
    {
        internal string LocalName { get; } = localName;
        internal string NamespaceUri { get; } = namespaceUri;
        internal int StartOffset { get; } = startOffset;
        internal bool IsTarget { get; } = isTarget;
        internal ElementRole Role { get; } = role;

        internal int ChildSignedInfoCount;
        internal int ChildSigValueCount;
        internal int ChildC14nCount;
        internal int ChildSigMethodCount;
        internal int ChildRefCount;
        internal int ChildTransformsCount;
        internal int ChildDigestMethodCount;
        internal int ChildDigestValueCount;
        internal int ChildEncMethodCount;
        internal int ChildCipherDataCount;
        internal int ChildCipherValueCount;
        internal int ChildKeyInfoCount;
        internal List<string>? TransformUris;
        internal string? PendingKeyMgmtAlg;
        internal string? PendingKeyMgmtDigest;
        internal string? PendingKeyMgmtMgf;
    }
}
