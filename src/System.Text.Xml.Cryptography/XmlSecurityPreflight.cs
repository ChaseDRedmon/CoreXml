using System.Buffers;
using System.Collections.Immutable;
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
    private const string XmlEncElementType = "http://www.w3.org/2001/04/xmlenc#Element";
    private const string XmlEncContentType = "http://www.w3.org/2001/04/xmlenc#Content";
    private static ReadOnlySpan<byte> XmlDsigNamespaceUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;
    private static ReadOnlySpan<byte> XmlEncNamespaceUtf8 => "http://www.w3.org/2001/04/xmlenc#"u8;
    private static ReadOnlySpan<byte> XmlEnc11NamespaceUtf8 => "http://www.w3.org/2009/xmlenc11#"u8;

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
            !signatureProfile.IsIdAttributeRuleAllowed(targetSelector.IdAttributeRule))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_RULE_MISMATCH");
        }

        if (utf8Xml.Length == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_EMPTY_INPUT");
        if (utf8Xml.Length > effectiveLimits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        cancellationToken.ThrowIfCancellationRequested();

        var readerState = new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = effectiveLimits.MaxDepth,
            MaxAttributes = effectiveLimits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        });
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, readerState);

        XmlIdAttributeRule? idRule = targetSelector.IdAttributeRule ?? signatureProfile?.IdAttributeRule;
        IReadOnlyList<XmlIdAttributeRule>? additionalIdRules = signatureProfile is { AdditionalIdAttributeRules.Count: > 0 }
            ? signatureProfile.AdditionalIdAttributeRules
            : null;
        XmlIdAttributeRule? primaryProfileIdRule = signatureProfile?.IdAttributeRule;

        byte[]? expectedTargetLocalUtf8 = targetSelector.ElementName is { } tn ? Encoding.UTF8.GetBytes(tn.Name) : null;
        byte[]? expectedTargetNsUtf8 = targetSelector.ElementName is { } tns
            ? (tns.Namespace.Length == 0 ? [] : Encoding.UTF8.GetBytes(tns.Namespace))
            : null;
        (byte[] Local, byte[] Ns)[]? expectedAncestorsUtf8 = null;
        int expectedAncestorCount = targetSelector.ExpectedAncestorPath.Count;
        if (expectedAncestorCount > 0)
        {
            expectedAncestorsUtf8 = new (byte[] Local, byte[] Ns)[expectedAncestorCount];
            for (int i = 0; i < expectedAncestorCount; i++)
            {
                XmlExpandedName anc = targetSelector.ExpectedAncestorPath[i];
                expectedAncestorsUtf8[i] = (
                    Encoding.UTF8.GetBytes(anc.Name),
                    anc.Namespace.Length == 0 ? [] : Encoding.UTF8.GetBytes(anc.Namespace));
            }
        }

        var elementStack = new List<ElementFrame>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(effectiveLimits.MaxNamespaceBindings);
        var arena = new Utf8ByteArena(4096, Math.Max(effectiveLimits.MaxInputBytes, 4096));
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

        var attrBuffer = new List<AttrSlice>(8);
        PooledZeroBufferWriter? base64Writer = null;
        StringBuilder? keyNameText = null;
        Span<byte> textScratch = stackalloc byte[512];

        try
        {
            bool more = reader.Read();
            while (more)
            {
                ChargeWork(1, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int depth = elementStack.Count + 1;
                    int parentIdx = elementStack.Count - 1;
                    ElementRole parentRole = parentIdx >= 0 ? elementStack[parentIdx].Role : ElementRole.None;

                    // Reject any child element nested inside a Base64 or KeyName leaf element.
                    if (parentIdx >= 0 && IsLeafRole(parentRole))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNEXPECTED_CHILD_IN_LEAF");

                    nsResolver.PushScope();
                    arena.Rewind(0);

                    int elemStart = checked((int)reader.TokenStartIndex);
                    int elemNameByteLen = reader.NameSpan.Length;
                    ArenaSlice elemPrefixSlice = arena.AppendPrefix(ref reader);
                    ArenaSlice elemLocalSlice = arena.AppendLocalName(ref reader);

                    attrBuffer.Clear();
                    long localNsBytes = 0;
                    long ordinaryAttrCanonicalBytes = 0;
                    bool estimateOrdinaryAttrs = canonicalActiveDepth > 0 ||
                        (targetSelector.IsWholeDocument && depth == 1) ||
                        (expectedTargetLocalUtf8 is not null && arena.GetSpan(elemLocalSlice).SequenceEqual(expectedTargetLocalUtf8)) ||
                        (parentRole == ElementRole.DsSignature && arena.GetSpan(elemLocalSlice).SequenceEqual("SignedInfo"u8));

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        ChargeWork(1, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);

                        ArenaSlice aPrefixSlice = arena.AppendPrefix(ref reader);
                        ArenaSlice aLocalSlice = arena.AppendLocalName(ref reader);
                        ArenaSlice aValSlice = arena.AppendNormalizedValue(ref reader);

                        ReadOnlySpan<byte> aPrefixSpan = arena.GetSpan(aPrefixSlice);
                        ReadOnlySpan<byte> aLocalSpan = arena.GetSpan(aLocalSlice);
                        ReadOnlySpan<byte> aValSpan = arena.GetSpan(aValSlice);

                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(aPrefixSpan, aLocalSpan, out ReadOnlySpan<byte> declaredPrefix))
                        {
                            int valChars = XmlPreflightSimd.CountCharsAndCanonicalAttributeValueBytes(aValSpan, out long nsValCanonicalBytes);
                            ChargeDecodedChars(valChars, ref decodedChars, effectiveLimits);
                            ChargeWork(1, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            if (nsResolver.BindingCount >= effectiveLimits.MaxNamespaceBindings)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_NAMESPACES");
                            try
                            {
                                nsResolver.Declare(declaredPrefix, aValSpan);
                            }
                            catch (FormatException ex)
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_NAMESPACE_DECL", ex);
                            }
                            localNsBytes += (declaredPrefix.IsEmpty ? 6L : 7L + declaredPrefix.Length) + nsValCanonicalBytes + 3L;
                        }
                        else
                        {
                            if (estimateOrdinaryAttrs)
                            {
                                int valChars = XmlPreflightSimd.CountCharsAndCanonicalAttributeValueBytes(aValSpan, out long attrValCanonicalBytes);
                                ChargeDecodedChars(valChars, ref decodedChars, effectiveLimits);
                                ordinaryAttrCanonicalBytes += 1L + (aPrefixSpan.IsEmpty ? 0L : aPrefixSpan.Length + 1L) +
                                    aLocalSpan.Length + 3L + attrValCanonicalBytes;
                            }
                            else
                            {
                                ChargeDecodedChars(XmlPreflightSimd.CountUtf16Chars(aValSpan), ref decodedChars, effectiveLimits);
                            }
                            attrBuffer.Add(new AttrSlice(aPrefixSlice, aLocalSlice, aValSlice));
                        }
                    }

                    ReadOnlySpan<byte> elemPrefixSpan = arena.GetSpan(elemPrefixSlice);
                    ReadOnlySpan<byte> elemLocalSpan = arena.GetSpan(elemLocalSlice);
                    if (!nsResolver.TryLookupNamespace(elemPrefixSpan, isAttribute: false, out ReadOnlySpan<byte> elemNsSpan))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNBOUND_PREFIX");

                    // Determine strict per-frame cryptographic role using immediate parent only.
                    ElementRole role = ClassifyCryptoRole(elemNsSpan, elemLocalSpan, parentRole, signatureProfile is not null, encryptionProfile is not null);

                    // Resolve attribute namespaces, enforce expanded-name uniqueness, and inspect profile attributes.
                    string? matchedIdOnThisElement = null;
                    string? algorithmAttr = null;
                    string? uriAttr = null;
                    string? typeAttr = null;

                    if (attrBuffer.Count > 0)
                    {
                        nsResolver.BeginAttributeCheck();
                        for (int i = 0; i < attrBuffer.Count; i++)
                        {
                            AttrSlice attr = attrBuffer[i];
                            ReadOnlySpan<byte> aPrefixSpan = arena.GetSpan(attr.Prefix);
                            ReadOnlySpan<byte> aLocalSpan = arena.GetSpan(attr.Local);
                            ReadOnlySpan<byte> aValSpan = arena.GetSpan(attr.Value);

                            if (!nsResolver.TryLookupNamespace(aPrefixSpan, isAttribute: true, out ReadOnlySpan<byte> aNsSpan))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNBOUND_PREFIX");

                            if (!nsResolver.TryAddExpandedAttribute(aNsSpan, aLocalSpan))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DUPLICATE_ATTRIBUTE");

                            bool matchesPrimarySelectorRule = idRule is not null && idRule.MatchesUtf8(aLocalSpan, aNsSpan);
                            bool matchesAnyProfileRule = matchesPrimarySelectorRule;
                            if (!matchesAnyProfileRule && primaryProfileIdRule is not null && !ReferenceEquals(primaryProfileIdRule, idRule) &&
                                primaryProfileIdRule.MatchesUtf8(aLocalSpan, aNsSpan))
                            {
                                matchesAnyProfileRule = true;
                            }
                            if (!matchesAnyProfileRule && additionalIdRules is not null)
                            {
                                for (int r = 0; r < additionalIdRules.Count; r++)
                                {
                                    if (additionalIdRules[r].MatchesUtf8(aLocalSpan, aNsSpan))
                                    {
                                        matchesAnyProfileRule = true;
                                        break;
                                    }
                                }
                            }

                            if (matchesAnyProfileRule)
                            {
                                ChargeWork(2, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                                string idVal = Encoding.UTF8.GetString(aValSpan);
                                if (!IsValidNcName(idVal.AsSpan()))
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_ID");
                                if (!seenIds!.Add(idVal))
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_DUPLICATE_ID");
                                if (seenIds.Count > effectiveLimits.MaxIdsInDocument)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_IDS");
                                if (matchesPrimarySelectorRule)
                                    matchedIdOnThisElement = idVal;
                            }

                            if (role != ElementRole.None && aNsSpan.IsEmpty)
                            {
                                if (aLocalSpan.SequenceEqual("Algorithm"u8)) algorithmAttr = Encoding.UTF8.GetString(aValSpan);
                                else if (aLocalSpan.SequenceEqual("URI"u8)) uriAttr = Encoding.UTF8.GetString(aValSpan);
                                else if (aLocalSpan.SequenceEqual("Type"u8)) typeAttr = Encoding.UTF8.GetString(aValSpan);
                            }
                        }
                    }

                    // Determine target match
                    bool isTarget = false;
                    if (targetSelector.IsWholeDocument)
                    {
                        if (depth == 1)
                        {
                            if (expectedTargetLocalUtf8 is not null &&
                                (!elemLocalSpan.SequenceEqual(expectedTargetLocalUtf8) ||
                                 !elemNsSpan.SequenceEqual(expectedTargetNsUtf8!)))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_TARGET_ROOT_MISMATCH");
                            }
                            isTarget = true;
                            targetMatchCount++;
                            targetStart = elemStart;
                            targetName = new XmlExpandedName(
                                Encoding.UTF8.GetString(elemLocalSpan),
                                elemNsSpan.IsEmpty ? string.Empty : Encoding.UTF8.GetString(elemNsSpan));
                            targetId = matchedIdOnThisElement;
                        }
                    }
                    else if ((targetSelector.IdAttributeRule is null || matchedIdOnThisElement is not null) &&
                        elemLocalSpan.SequenceEqual(expectedTargetLocalUtf8!) &&
                        elemNsSpan.SequenceEqual(expectedTargetNsUtf8!) &&
                        elementStack.Count == expectedAncestorCount &&
                        (expectedAncestorCount == 0 || elementStack[parentIdx].MatchesAncestorSlot))
                    {
                        targetMatchCount++;
                        if (targetMatchCount > 1)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_AMBIGUOUS_TARGET");
                        isTarget = true;
                        targetStart = elemStart;
                        targetName = targetSelector.ElementName!;
                        targetId = matchedIdOnThisElement;
                    }

                    bool matchesAncestorSlot = expectedAncestorsUtf8 is not null &&
                        depth <= expectedAncestorCount &&
                        (depth == 1 || elementStack[parentIdx].MatchesAncestorSlot) &&
                        elemLocalSpan.SequenceEqual(expectedAncestorsUtf8[depth - 1].Local) &&
                        elemNsSpan.SequenceEqual(expectedAncestorsUtf8[depth - 1].Ns);

                    bool inSignatureKeyInfo = role == ElementRole.DsKeyInfo
                        ? parentRole == ElementRole.DsSignature
                        : (parentIdx >= 0 && elementStack[parentIdx].InSignatureKeyInfo);

                    var frame = new ElementFrame(elemStart, isTarget, matchesAncestorSlot, role, inSignatureKeyInfo);

                    // Charge conservative canonical expansion estimate for target / SignedInfo subtrees.
                    if (isTarget || role == ElementRole.DsSignedInfo)
                    {
                        if (canonicalActiveDepth == 0)
                        {
                            // Charge inherited in-scope ancestor namespace declarations on entry.
                            long inheritedNsBytes = 0;
                            int bindingCount = nsResolver.BindingCount;
                            for (int b = 0; b < bindingCount; b++)
                            {
                                nsResolver.GetBinding(b, out int bDepth, out ReadOnlySpan<byte> bPrefix, out ReadOnlySpan<byte> bUri);
                                if (bDepth < depth)
                                    inheritedNsBytes += EstimateNamespaceAttrBytes(bPrefix, bUri);
                            }
                            ChargeCanonicalBytes(inheritedNsBytes, ref canonicalEstimateBytes, effectiveLimits);
                        }
                        canonicalActiveDepth++;
                    }
                    if (canonicalActiveDepth > 0)
                    {
                        // Charge full open + close tag bytes (<name ...></name>) so self-closing expansion is bounded.
                        long tagCanonicalBytes = ((long)elemNameByteLen * 2L) + 5L + localNsBytes + ordinaryAttrCanonicalBytes;
                        ChargeCanonicalBytes(tagCanonicalBytes, ref canonicalEstimateBytes, effectiveLimits);
                    }

                    // Apply strict structural, quota, and allowlist validation by role.
                    Span<ElementFrame> stackSpan = CollectionsMarshal.AsSpan(elementStack);
                    switch (role)
                    {
                        case ElementRole.DsSignature:
                            signatureCount++;
                            if (signatureProfile is not null && !signatureProfile.AllowMultipleReferences && signatureCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MULTIPLE_SIGNATURES");
                            break;

                        case ElementRole.DsSignedInfo:
                            stackSpan[parentIdx].ChildSignedInfoCount++;
                            if (stackSpan[parentIdx].ChildSignedInfoCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNED_INFO");
                            break;

                        case ElementRole.DsCanonicalizationMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            stackSpan[parentIdx].ChildC14nCount++;
                            if (stackSpan[parentIdx].ChildC14nCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_C14N");
                            if (signatureProfile is not null && !signatureProfile.IsCanonicalizationAlgorithmAllowed(algorithmAttr, out _))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_C14N");
                            break;

                        case ElementRole.DsSignatureMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            stackSpan[parentIdx].ChildSigMethodCount++;
                            if (stackSpan[parentIdx].ChildSigMethodCount > 1)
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
                            stackSpan[parentIdx].ChildRefCount++;
                            if (referenceCount > effectiveLimits.MaxReferences)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_REFERENCES");
                            if (signatureProfile is not null && !signatureProfile.AllowMultipleReferences && referenceCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MULTIPLE_REFERENCES_DISALLOWED");

                            ValidateReferenceUri(uriAttr, signatureProfile);
                            referenceUris.Add(uriAttr!);
                            break;

                        case ElementRole.DsTransforms:
                            stackSpan[parentIdx].ChildTransformsCount++;
                            if (stackSpan[parentIdx].ChildTransformsCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_TRANSFORMS");
                            frame.TransformUris = [];
                            break;

                        case ElementRole.DsTransform:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            stackSpan[parentIdx].TransformUris!.Add(algorithmAttr ?? string.Empty);
                            if (stackSpan[parentIdx].TransformUris!.Count > effectiveLimits.MaxTransformsPerReference)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_TRANSFORMS");
                            if (!XmlSecurityAlgorithmUris.TryParseTransformAlgorithm(algorithmAttr, out _))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_TRANSFORM");
                            break;

                        case ElementRole.DsDigestMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            if (parentRole == ElementRole.DsReference)
                            {
                                stackSpan[parentIdx].ChildDigestMethodCount++;
                                if (stackSpan[parentIdx].ChildDigestMethodCount > 1)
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
                                if (stackSpan[parentIdx].PendingKeyMgmtDigest is not null)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_DIGEST_METHOD");
                                stackSpan[parentIdx].PendingKeyMgmtDigest = algorithmAttr ?? string.Empty;
                            }
                            break;

                        case ElementRole.DsDigestValue:
                            stackSpan[parentIdx].ChildDigestValueCount++;
                            if (stackSpan[parentIdx].ChildDigestValueCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_DIGEST_VALUE");
                            (base64Writer ??= new PooledZeroBufferWriter(256)).Reset();
                            break;

                        case ElementRole.DsSignatureValue:
                            stackSpan[parentIdx].ChildSigValueCount++;
                            if (stackSpan[parentIdx].ChildSigValueCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNATURE_VALUE");
                            (base64Writer ??= new PooledZeroBufferWriter(256)).Reset();
                            break;

                        case ElementRole.DsX509Certificate:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            certificateCount++;
                            if (certificateCount > effectiveLimits.MaxCertificatesInKeyInfo)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_CERTIFICATES");
                            (base64Writer ??= new PooledZeroBufferWriter(256)).Reset();
                            break;

                        case ElementRole.DsKeyInfo:
                            if (parentIdx >= 0 && parentRole is ElementRole.XencEncryptedData or ElementRole.XencEncryptedKey)
                            {
                                stackSpan[parentIdx].ChildKeyInfoCount++;
                                if (stackSpan[parentIdx].ChildKeyInfoCount > 1)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_KEY_INFO");
                            }
                            break;

                        case ElementRole.DsKeyName:
                            (keyNameText ??= new StringBuilder()).Clear();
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
                            for (int a = 0; a < stackSpan.Length; a++)
                            {
                                if (stackSpan[a].Role == ElementRole.XencEncryptedKey)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_RECURSIVE_ENCRYPTED_KEY");
                            }
                            encryptedNodeCount++;
                            if (encryptedNodeCount > effectiveLimits.MaxEncryptedNodes)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_ENCRYPTED_NODES");
                            break;

                        case ElementRole.XencContentEncryptionMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            stackSpan[parentIdx].ChildEncMethodCount++;
                            if (stackSpan[parentIdx].ChildEncMethodCount > 1)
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
                            stackSpan[parentIdx].ChildEncMethodCount++;
                            if (stackSpan[parentIdx].ChildEncMethodCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_ENC_METHOD");
                            frame.PendingKeyMgmtAlg = algorithmAttr;
                            break;

                        case ElementRole.XencMgf:
                            if (stackSpan[parentIdx].PendingKeyMgmtMgf is not null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_MGF");
                            stackSpan[parentIdx].PendingKeyMgmtMgf = algorithmAttr ?? string.Empty;
                            break;

                        case ElementRole.XencCipherData:
                            stackSpan[parentIdx].ChildCipherDataCount++;
                            if (stackSpan[parentIdx].ChildCipherDataCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_CIPHER_DATA");
                            break;

                        case ElementRole.XencCipherValue:
                            stackSpan[parentIdx].ChildCipherValueCount++;
                            if (stackSpan[parentIdx].ChildCipherValueCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_CIPHER_VALUE");
                            (base64Writer ??= new PooledZeroBufferWriter(256)).Reset();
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
                        {
                            bool captureHint = frame.InSignatureKeyInfo && firstCertDer is null;
                            byte[]? certBytes = DecodeAndChargeBase64(base64Writer!.WrittenSpan, ref decodedBase64Bytes, effectiveLimits, retainBytes: captureHint);
                            if (captureHint && certBytes is not null)
                                firstCertDer = certBytes;
                            base64Writer.Reset();
                            break;
                        }

                        case ElementRole.DsSignatureValue:
                        case ElementRole.DsDigestValue:
                        case ElementRole.XencCipherValue:
                            _ = DecodeAndChargeBase64(base64Writer!.WrittenSpan, ref decodedBase64Bytes, effectiveLimits, retainBytes: false);
                            base64Writer.Reset();
                            break;

                        case ElementRole.DsKeyName:
                            if (frame.InSignatureKeyInfo && firstKeyName is null && keyNameText!.Length > 0)
                                firstKeyName = keyNameText.ToString();
                            keyNameText!.Clear();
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

                    nsResolver.PopScope();
                }
                else if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace
                         or XmlTokenType.Comment or XmlTokenType.ProcessingInstruction)
                {
                    ReadOnlySpan<byte> valSpan = reader.ValueSpan;
                    ElementRole activeRole = elementStack.Count > 0 ? elementStack[^1].Role : ElementRole.None;
                    bool captureBase64 = reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace &&
                        IsBase64LeafRole(activeRole);
                    bool captureKeyName = reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace &&
                        activeRole == ElementRole.DsKeyName && elementStack[^1].InSignatureKeyInfo && firstKeyName is null;

                    if (!reader.ValueIsEscaped)
                    {
                        ChargeContentMetrics(reader.TokenType, valSpan, canonicalActiveDepth > 0, ref decodedChars, ref canonicalEstimateBytes, effectiveLimits);
                        if (captureBase64)
                            AppendBase64ChunkBoundedUtf8(base64Writer!, valSpan, decodedBase64Bytes, effectiveLimits);
                        else if (captureKeyName)
                            keyNameText!.Append(Encoding.UTF8.GetString(valSpan));
                    }
                    else
                    {
                        byte[]? rented = valSpan.Length > textScratch.Length ? ArrayPool<byte>.Shared.Rent(valSpan.Length) : null;
                        Span<byte> scratch = rented is not null ? rented.AsSpan(0, valSpan.Length) : textScratch;
                        try
                        {
                            if (!Utf8XmlReader.TryUnescapeUtf8(valSpan, reader.TokenType, scratch, out int written))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML");
                            ReadOnlySpan<byte> unescapedUtf8 = scratch[..written];
                            ChargeContentMetrics(reader.TokenType, unescapedUtf8, canonicalActiveDepth > 0, ref decodedChars, ref canonicalEstimateBytes, effectiveLimits);
                            if (captureBase64)
                                AppendBase64ChunkBoundedUtf8(base64Writer!, unescapedUtf8, decodedBase64Bytes, effectiveLimits);
                            else if (captureKeyName)
                                keyNameText!.Append(Encoding.UTF8.GetString(unescapedUtf8));
                        }
                        finally
                        {
                            if (rented is not null)
                                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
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
        catch (XmlProcessingException ex)
        {
            throw XmlSecurityException.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }
        finally
        {
            base64Writer?.Dispose();
            arena.Dispose();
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
        ReadOnlySpan<byte> ns,
        ReadOnlySpan<byte> local,
        ElementRole parentRole,
        bool hasSigProfile,
        bool hasEncProfile)
    {
        if (ns.SequenceEqual(XmlDsigNamespaceUtf8))
        {
            if (local.SequenceEqual("Signature"u8))
                return parentRole == ElementRole.None ? ElementRole.DsSignature : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("SignedInfo"u8))
                return parentRole == ElementRole.DsSignature ? ElementRole.DsSignedInfo : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("CanonicalizationMethod"u8))
                return parentRole == ElementRole.DsSignedInfo ? ElementRole.DsCanonicalizationMethod : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("SignatureMethod"u8))
                return parentRole == ElementRole.DsSignedInfo ? ElementRole.DsSignatureMethod : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("Reference"u8))
                return parentRole == ElementRole.DsSignedInfo ? ElementRole.DsReference : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("Transforms"u8))
                return parentRole == ElementRole.DsReference ? ElementRole.DsTransforms : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("Transform"u8))
                return parentRole == ElementRole.DsTransforms ? ElementRole.DsTransform : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("DigestMethod"u8))
                return parentRole is ElementRole.DsReference or ElementRole.XencKeyEncryptionMethod ? ElementRole.DsDigestMethod : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("DigestValue"u8))
                return parentRole == ElementRole.DsReference ? ElementRole.DsDigestValue : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("SignatureValue"u8))
                return parentRole == ElementRole.DsSignature ? ElementRole.DsSignatureValue : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("KeyInfo"u8))
                return parentRole is ElementRole.DsSignature or ElementRole.XencEncryptedData or ElementRole.XencEncryptedKey or ElementRole.None ? ElementRole.DsKeyInfo : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("X509Data"u8))
                return parentRole == ElementRole.DsKeyInfo ? ElementRole.DsX509Data : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("X509Certificate"u8))
                return parentRole == ElementRole.DsX509Data ? ElementRole.DsX509Certificate : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("KeyName"u8))
                return parentRole == ElementRole.DsKeyInfo ? ElementRole.DsKeyName : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("RetrievalMethod"u8) && (hasEncProfile || parentRole == ElementRole.DsKeyInfo))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_EXTERNAL_KEY_REF");
            if (hasSigProfile && parentRole is ElementRole.DsSignedInfo or ElementRole.DsReference or ElementRole.DsTransforms)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_STRUCTURE");
            if (hasEncProfile && parentRole is ElementRole.XencEncryptedData or ElementRole.XencEncryptedKey or ElementRole.XencCipherData or ElementRole.XencContentEncryptionMethod or ElementRole.XencKeyEncryptionMethod or ElementRole.DsKeyInfo or ElementRole.DsX509Data)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
            return ElementRole.None;
        }

        if (ns.SequenceEqual(XmlEncNamespaceUtf8))
        {
            if (local.SequenceEqual("CipherReference"u8))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_EXTERNAL_CIPHER_REF");
            if (local.SequenceEqual("OAEPparams"u8))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_OAEP_PARAMS");
            if (local.SequenceEqual("EncryptedData"u8))
                return parentRole == ElementRole.None ? ElementRole.XencEncryptedData : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
            if (local.SequenceEqual("EncryptedKey"u8))
                return parentRole is ElementRole.DsKeyInfo or ElementRole.None ? ElementRole.XencEncryptedKey : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
            if (local.SequenceEqual("EncryptionMethod"u8))
            {
                return parentRole switch
                {
                    ElementRole.XencEncryptedData => ElementRole.XencContentEncryptionMethod,
                    ElementRole.XencEncryptedKey => ElementRole.XencKeyEncryptionMethod,
                    _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE"),
                };
            }
            if (local.SequenceEqual("CipherData"u8))
                return parentRole is ElementRole.XencEncryptedData or ElementRole.XencEncryptedKey ? ElementRole.XencCipherData : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
            if (local.SequenceEqual("CipherValue"u8))
                return parentRole == ElementRole.XencCipherData ? ElementRole.XencCipherValue : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
            if (hasEncProfile && parentRole is ElementRole.XencEncryptedData or ElementRole.XencEncryptedKey or ElementRole.XencCipherData or ElementRole.XencContentEncryptionMethod or ElementRole.XencKeyEncryptionMethod or ElementRole.DsKeyInfo or ElementRole.DsX509Data)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
            return ElementRole.None;
        }

        if (ns.SequenceEqual(XmlEnc11NamespaceUtf8))
        {
            if (local.SequenceEqual("MGF"u8))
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

    private static void AppendBase64ChunkBoundedUtf8(
        PooledZeroBufferWriter target,
        ReadOnlySpan<byte> chunk,
        int alreadyDecodedBytes,
        XmlSecurityLimits limits)
    {
        if (chunk.IsEmpty)
            return;

        int remainingBytes = limits.MaxDecodedBase64Bytes - alreadyDecodedBytes;
        // Maximum non-whitespace Base64 characters that can legally decode into <= remainingBytes.
        long maxCharsLong = (((long)remainingBytes + 2) / 3) * 4;
        int maxChars = (int)Math.Min(maxCharsLong, int.MaxValue);
        int remainingChars = maxChars - target.WrittenCount;

        // Fast path: raw chunk fits inside remaining Base64 char budget — compact directly in one SIMD pass.
        if (chunk.Length <= remainingChars)
        {
            Span<byte> dest = target.GetSpan(chunk.Length);
            int written = XmlEncoding.RemoveXmlWhitespace(chunk, dest);
            target.RecordScratchExtent(chunk.Length);
            target.Advance(written);
            return;
        }

        // Bounded slow path: raw chunk exceeds remaining budget (may contain whitespace or exceed limit).
        Span<byte> scratch = stackalloc byte[512];
        try
        {
            while (!chunk.IsEmpty)
            {
                int sliceLen = Math.Min(chunk.Length, scratch.Length);
                int written = XmlEncoding.RemoveXmlWhitespace(chunk[..sliceLen], scratch);
                if (written > 0)
                {
                    int fit = maxChars - target.WrittenCount;
                    if (written > fit)
                    {
                        if (!Ascii.IsValid(target.WrittenSpan) || (fit > 0 && !Ascii.IsValid(scratch[..fit])))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64");
                    }

                    Span<byte> dest = target.GetSpan(written);
                    scratch[..written].CopyTo(dest);
                    target.Advance(written);
                }

                chunk = chunk[sliceLen..];
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(scratch);
        }
    }

    private static byte[]? DecodeAndChargeBase64(
        ReadOnlySpan<byte> cleanUtf8,
        ref int totalDecodedBytes,
        XmlSecurityLimits limits,
        bool retainBytes)
    {
        if (cleanUtf8.IsEmpty || (cleanUtf8.Length & 3) != 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");

        int padding = 0;
        if (cleanUtf8[^1] == (byte)'=') padding++;
        if (cleanUtf8.Length >= 2 && cleanUtf8[^2] == (byte)'=') padding++;
        int expectedDecoded = (cleanUtf8.Length / 4) * 3 - padding;
        if (expectedDecoded <= 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");
        if (expectedDecoded > limits.MaxDecodedBase64Bytes - totalDecodedBytes)
        {
            if (!Ascii.IsValid(cleanUtf8))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64");
        }

        if (retainBytes)
        {
            byte[] result = new byte[expectedDecoded];
            OperationStatus status = System.Buffers.Text.Base64.DecodeFromUtf8(
                cleanUtf8, result, out int consumed, out int written, isFinalBlock: true);
            if (status != OperationStatus.Done || consumed != cleanUtf8.Length || written != expectedDecoded)
            {
                CryptographicOperations.ZeroMemory(result);
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");
            }
            totalDecodedBytes += written;
            return result;
        }

        const int ChunkQuartetBytes = 4096;
        Span<byte> sink = stackalloc byte[3072];
        int decodedSum = 0;
        try
        {
            int offset = 0;
            while (offset < cleanUtf8.Length)
            {
                int chunkLen = Math.Min(ChunkQuartetBytes, cleanUtf8.Length - offset);
                bool isLast = offset + chunkLen == cleanUtf8.Length;
                ReadOnlySpan<byte> chunk = cleanUtf8.Slice(offset, chunkLen);

                OperationStatus status = System.Buffers.Text.Base64.DecodeFromUtf8(
                    chunk, sink, out int consumed, out int written, isFinalBlock: true);
                if (status != OperationStatus.Done || consumed != chunkLen)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");
                if (!isLast && chunk[^1] == (byte)'=')
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");

                decodedSum += written;
                offset += chunkLen;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sink);
        }

        if (decodedSum != expectedDecoded)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");

        totalDecodedBytes += decodedSum;
        return null;
    }

    private static void ChargeContentMetrics(
        XmlTokenType tokenType,
        ReadOnlySpan<byte> validUtf8,
        bool chargeCanonical,
        ref int decodedChars,
        ref int canonicalEstimateBytes,
        XmlSecurityLimits limits)
    {
        if (!chargeCanonical)
        {
            ChargeDecodedChars(XmlPreflightSimd.CountUtf16Chars(validUtf8), ref decodedChars, limits);
            return;
        }

        if (tokenType == XmlTokenType.Comment)
        {
            ChargeDecodedChars(XmlPreflightSimd.CountUtf16Chars(validUtf8), ref decodedChars, limits);
            ChargeCanonicalBytes((long)validUtf8.Length + 7L, ref canonicalEstimateBytes, limits);
            return;
        }

        if (tokenType == XmlTokenType.ProcessingInstruction)
        {
            ChargeDecodedChars(XmlPreflightSimd.CountUtf16Chars(validUtf8), ref decodedChars, limits);
            ChargeCanonicalBytes((long)validUtf8.Length + 6L, ref canonicalEstimateBytes, limits);
            return;
        }

        int chars = XmlPreflightSimd.CountCharsAndCanonicalTextBytes(validUtf8, out long canonicalBytes);
        ChargeDecodedChars(chars, ref decodedChars, limits);
        ChargeCanonicalBytes(canonicalBytes, ref canonicalEstimateBytes, limits);
    }

    private static void ChargeDecodedChars(int count, ref int total, XmlSecurityLimits limits)
    {
        if (count > limits.MaxDecodedCharacters - total)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DECODED_CHARS");
        total += count;
    }

    private static void ChargeCanonicalBytes(long delta, ref int total, XmlSecurityLimits limits)
    {
        if (delta > limits.MaxExpandedCanonicalBytes - total)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_EXPANDED_CANONICAL");
        total += (int)delta;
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

    private static long EstimateNamespaceAttrBytes(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> uri) =>
        (prefix.IsEmpty ? 6L : 7L + prefix.Length) +
        XmlPreflightSimd.CountCanonicalAttributeValueBytes(uri) + 3L;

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

    [StructLayout(LayoutKind.Auto)]
    private readonly struct AttrSlice(ArenaSlice prefix, ArenaSlice local, ArenaSlice value)
    {
        internal readonly ArenaSlice Prefix = prefix;
        internal readonly ArenaSlice Local = local;
        internal readonly ArenaSlice Value = value;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct ElementFrame(int startOffset, bool isTarget, bool matchesAncestorSlot, ElementRole role, bool inSignatureKeyInfo)
    {
        internal readonly int StartOffset = startOffset;
        internal readonly bool IsTarget = isTarget;
        internal readonly bool MatchesAncestorSlot = matchesAncestorSlot;
        internal readonly ElementRole Role = role;
        internal readonly bool InSignatureKeyInfo = inSignatureKeyInfo;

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
