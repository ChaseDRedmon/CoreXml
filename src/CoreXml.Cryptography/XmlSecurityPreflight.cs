using System.Buffers;
using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Cryptography;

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
public static partial class XmlSecurityPreflight
{
    private const string XmlEncElementType = "http://www.w3.org/2001/04/xmlenc#Element";
    private const string XmlEncContentType = "http://www.w3.org/2001/04/xmlenc#Content";
    private static ReadOnlySpan<byte> XmlEncElementTypeUtf8 => "http://www.w3.org/2001/04/xmlenc#Element"u8;
    private static ReadOnlySpan<byte> XmlEncContentTypeUtf8 => "http://www.w3.org/2001/04/xmlenc#Content"u8;
    private static ReadOnlySpan<byte> XmlDsigNamespaceUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;
    private static ReadOnlySpan<byte> XmlEncNamespaceUtf8 => "http://www.w3.org/2001/04/xmlenc#"u8;
    private static ReadOnlySpan<byte> XmlEnc11NamespaceUtf8 => "http://www.w3.org/2009/xmlenc11#"u8;
    private static ReadOnlySpan<byte> ExcC14nNamespaceUtf8 => "http://www.w3.org/2001/10/xml-exc-c14n#"u8;
    private static ReadOnlySpan<byte> RsaOaep11UriUtf8 => "http://www.w3.org/2009/xmlenc11#rsa-oaep"u8;
    private static ReadOnlySpan<byte> Aes128KeyWrapUriUtf8 => "http://www.w3.org/2001/04/xmlenc#kw-aes128"u8;
    private static ReadOnlySpan<byte> Aes256KeyWrapUriUtf8 => "http://www.w3.org/2001/04/xmlenc#kw-aes256"u8;
    private static ReadOnlySpan<byte> EcdhEsUriUtf8 => "http://www.w3.org/2009/xmlenc11#ECDH-ES"u8;
    private static ReadOnlySpan<byte> X25519UriUtf8 => "http://www.w3.org/2021/04/xmldsig-more#x25519"u8;
    private static ReadOnlySpan<byte> HkdfUriUtf8 => "http://www.w3.org/2021/04/xmldsig-more#hkdf"u8;
    private static ReadOnlySpan<byte> Sha256UriUtf8 => "http://www.w3.org/2001/04/xmlenc#sha256"u8;
    private static ReadOnlySpan<byte> Sha384UriUtf8 => "http://www.w3.org/2001/04/xmldsig-more#sha384"u8;
    private static ReadOnlySpan<byte> Sha512UriUtf8 => "http://www.w3.org/2001/04/xmlenc#sha512"u8;
    private static ReadOnlySpan<byte> Mgf1Sha256UriUtf8 => "http://www.w3.org/2009/xmlenc11#mgf1sha256"u8;
    private static ReadOnlySpan<byte> XmlDsig11NamespaceUtf8 => "http://www.w3.org/2009/xmldsig11#"u8;

    /// <summary>Analyzes a bounded UTF-8 XML payload and fails closed if any limit, profile, or target rule is violated.</summary>
    public static XmlSecurityPreflightResult Analyze(
        ReadOnlySpan<byte> utf8Xml,
        XmlTargetSelector targetSelector,
        XmlSignatureProfile? signatureProfile = null,
        XmlEncryptionProfile? encryptionProfile = null,
        XmlSecurityLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        PreflightExtractionState extraction = default;
        return AnalyzeCore(
            utf8Xml,
            targetSelector,
            signatureProfile,
            encryptionProfile,
            limits,
            requireTargetReferenceMatch: true,
            ref extraction,
            cancellationToken);
    }

    internal static XmlSecurityPreflightResult AnalyzeCore(
        ReadOnlySpan<byte> utf8Xml,
        XmlTargetSelector targetSelector,
        XmlSignatureProfile? signatureProfile,
        XmlEncryptionProfile? encryptionProfile,
        XmlSecurityLimits? limits,
        bool requireTargetReferenceMatch,
        CancellationToken cancellationToken)
    {
        PreflightExtractionState extraction = default;
        return AnalyzeCore(
            utf8Xml,
            targetSelector,
            signatureProfile,
            encryptionProfile,
            limits,
            requireTargetReferenceMatch,
            ref extraction,
            cancellationToken);
    }

    internal static XmlSecurityPreflightResult AnalyzeCore(
        ReadOnlySpan<byte> utf8Xml,
        XmlTargetSelector targetSelector,
        XmlSignatureProfile? signatureProfile,
        XmlEncryptionProfile? encryptionProfile,
        XmlSecurityLimits? limits,
        bool requireTargetReferenceMatch,
        ref PreflightExtractionState extraction,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        XmlSecurityLimits effectiveLimits = limits ?? XmlSecurityLimits.Default;
        bool isFragmentMode = extraction.Mode == PreflightMode.FragmentValidate;
        if (extraction.Mode != PreflightMode.None)
            extraction.InitializeSentinels();

        if (targetSelector.IdAttributeRule is not null && signatureProfile is not null &&
            !signatureProfile.IsIdAttributeRuleAllowed(targetSelector.IdAttributeRule))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_RULE_MISMATCH");
        }

        if (utf8Xml.Length == 0)
        {
            if (isFragmentMode)
                return new XmlSecurityPreflightResult(0, 0, new XmlExpandedName(string.Empty, string.Empty), null, 0, 0, 0, 0, 0, 0, 0, XmlSignerHint.Empty, []);
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        }
        if (utf8Xml.Length > effectiveLimits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        cancellationToken.ThrowIfCancellationRequested();

        var readerState = new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = effectiveLimits.MaxDepth,
            MaxAttributes = effectiveLimits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
            FragmentMode = isFragmentMode,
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

        // Pre-encode extra targets if MultiSignatureSign / MultiSignatureVerify
        ExtraTargetSpec[]? extraSpecs = extraction.ExtraTargets is { Count: > 0 } et
            ? PrepareExtraTargets(et, signatureProfile)
            : null;
        XmlTargetSelector? allowedNestedSigParent = extraction.AllowedNestedSignatureParent;
        byte[]? nestedParentLocalUtf8 = null;
        byte[]? nestedParentNsUtf8 = null;
        (byte[] Local, byte[] Ns)[]? nestedParentAncestorsUtf8 = null;
        int nestedParentAncestorCount = 0;
        if (allowedNestedSigParent is not null && !allowedNestedSigParent.IsWholeDocument && allowedNestedSigParent.ElementName is { } npn)
        {
            nestedParentLocalUtf8 = Encoding.UTF8.GetBytes(npn.Name);
            nestedParentNsUtf8 = npn.Namespace.Length == 0 ? [] : Encoding.UTF8.GetBytes(npn.Namespace);
            nestedParentAncestorCount = allowedNestedSigParent.ExpectedAncestorPath.Count;
            if (nestedParentAncestorCount > 0)
            {
                nestedParentAncestorsUtf8 = new (byte[] Local, byte[] Ns)[nestedParentAncestorCount];
                for (int i = 0; i < nestedParentAncestorCount; i++)
                {
                    XmlExpandedName anc = allowedNestedSigParent.ExpectedAncestorPath[i];
                    nestedParentAncestorsUtf8[i] = (
                        Encoding.UTF8.GetBytes(anc.Name),
                        anc.Namespace.Length == 0 ? [] : Encoding.UTF8.GetBytes(anc.Namespace));
                }
            }
        }

        int nsMaxBindings = isFragmentMode
            ? SaturatingAdd(effectiveLimits.MaxNamespaceBindings, extraction.InheritedNamespaces.Length)
            : effectiveLimits.MaxNamespaceBindings;

        var elementStack = new PooledList<ElementFrame>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(nsMaxBindings);
        var arena = new Utf8ByteArena(4096, Math.Max(effectiveLimits.MaxInputBytes, 4096));
        var seenIds = new PooledUtf8IdSet();
        int idCount = 0;
        var extraBitStack = extraSpecs is { Length: > 64 } ? new PooledExtraBitStack(extraSpecs.Length) : default;
        bool collectRefUriStrings = extraction.Mode == PreflightMode.None;
        ImmutableArray<string>.Builder? referenceUris = null;
        var referenceUriUtf8Arena = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        int expectedTargetRefSliceOffset = -1;
        int expectedTargetRefSliceLen = 0;

        if (isFragmentMode && extraction.InheritedNamespaces.Length > 0)
        {
            nsResolver.PushScope();
            for (int i = 0; i < extraction.InheritedNamespaces.Length; i++)
            {
                (byte[] pfx, byte[] uri) = extraction.InheritedNamespaces[i];
                if (!IsAbsoluteNamespaceUri(uri))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_RELATIVE_NAMESPACE_URI");
                nsResolver.Declare(pfx, uri);
            }
        }

        int decodedChars = 0;
        int decodedBase64Bytes = 0;
        int signatureCount = 0;
        int nestedSignatureDepth = -1;
        int nestedSignatureCount = 0;
        bool isOuterSigParentTargetMode = extraction.Mode == PreflightMode.MultiSignatureSign ||
            (extraction.Mode == PreflightMode.MultiSignatureVerify && extraction.HasSignatureParentSelector);
        int referenceCount = 0;
        int certificateCount = 0;
        int signatureKeyInfoCertCount = 0;
        int encryptedNodeCount = 0;
        int canonicalEstimateBytes = 0;
        int canonicalActiveDepth = isFragmentMode ? 1 : 0;
        long workUnits = 0;
        long nextCancelCheck = 256;
        int elementOrdinal = 0;

        int targetStart = -1;
        int targetLength = -1;
        XmlExpandedName? targetName = null;
        string? targetId = null;
        int targetMatchCount = 0;

        byte[]? firstCertDer = null;
        List<ReadOnlyMemory<byte>>? sigKeyInfoCertsDer = null;
        string? firstKeyName = null;
        int wsseStrCount = 0;
        bool wsseStrHasReference = false;
        bool wsseStrHasKeyIdentifier = false;
        string? wsseStrTokenReferenceId = null;
        string? wsseStrReferenceUri = null;
        string? wsseStrReferenceValueType = null;
        string? wsseStrKeyIdentifierValueType = null;
        string? wsseStrKeyIdentifierEncodingType = null;
        string? wsseStrKeyIdentifierValue = null;
        byte[]? wsseStrKeyIdentifierBytes = null;
        bool wsseStrHasEmbeddedToken = false;
        byte[]? wsseStrEmbeddedCertDer = null;
        List<ReadOnlyMemory<byte>>? wsseStrNestedX509CertsDer = null;

        InlineBuffer16<AttrSlice> attrInlineBuf = default;
        var attrBuffer = new StackList<AttrSlice>(attrInlineBuf);
        Utf8XmlBase64Decoder? base64Decoder = null;
        XmlPooledBufferWriter? certCaptureWriter = null;
        XmlPooledBufferWriter? extractLeafWriter = null;
        bool captureCurrentCertBase64 = false;
        XmlPooledBufferWriter? keyNameWriter = null;
        StackBuffer512<byte> textScratchStorage = default;
        Span<byte> textScratch = textScratchStorage.AsSpan();

        try
        {
            bool more = reader.Read();
            while (more)
            {
                ChargeWork(1, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    elementOrdinal++;
                    int depth = elementStack.Count + 1;
                    int parentIdx = elementStack.Count - 1;
                    ElementRole parentRole = parentIdx >= 0 ? elementStack[parentIdx].Role : ElementRole.None;

                    // Reject any child element nested inside a Base64 or KeyName leaf element.
                    if (parentIdx >= 0 && IsLeafRole(parentRole))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNEXPECTED_CHILD_IN_LEAF");

                    nsResolver.PushScope();
                    arena.Rewind(0);

                    int elemStart = checked((int)reader.TokenStartIndex);
                    int elemNameByteLen = reader.NameByteLength;
                    ArenaSlice elemQNameSlice = extraction.NeedsElementQName ? arena.AppendName(ref reader) : ArenaSlice.Empty;
                    ArenaSlice elemPrefixSlice = arena.AppendPrefix(ref reader);
                    ArenaSlice elemLocalSlice = arena.AppendLocalName(ref reader);

                    attrBuffer.Clear();
                    int nsDeclCountBeforeElem = nsResolver.BindingCount;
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
                            if (nsResolver.BindingCount >= nsMaxBindings)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES");
                            if (!IsAbsoluteNamespaceUri(aValSpan))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_RELATIVE_NAMESPACE_URI");
                            try
                            {
                                nsResolver.Declare(declaredPrefix, aValSpan);
                            }
                            catch (FormatException ex)
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_NAMESPACE_DECL", ex);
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
                                ChargeDecodedChars(XmlEncoding.CountUtf16Chars(aValSpan), ref decodedChars, effectiveLimits);
                            }
                            attrBuffer.Add(new AttrSlice(aPrefixSlice, aLocalSlice, aValSlice));
                        }
                    }

                    ReadOnlySpan<byte> elemPrefixSpan = arena.GetSpan(elemPrefixSlice);
                    ReadOnlySpan<byte> elemLocalSpan = arena.GetSpan(elemLocalSlice);
                    if (!nsResolver.TryLookupNamespace(elemPrefixSpan, isAttribute: false, out ReadOnlySpan<byte> elemNsSpan))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNBOUND_PREFIX");

                    // Determine strict per-frame cryptographic role using immediate parent only,
                    // while tolerating a single allowed nested ds:Signature subtree under AllowedNestedSignatureParent.
                    bool wasInNestedSignature = nestedSignatureDepth > 0;
                    bool startsNestedSignature = false;
                    if (!wasInNestedSignature &&
                        nestedParentLocalUtf8 is not null &&
                        parentIdx >= 0 &&
                        parentRole == ElementRole.None &&
                        elementStack[parentIdx].MatchesNestedSignatureParent &&
                        !(isOuterSigParentTargetMode && elementStack[parentIdx].IsTarget) &&
                        elemNsSpan.SequenceEqual(XmlDsigNamespaceUtf8) &&
                        elemLocalSpan.SequenceEqual("Signature"u8))
                    {
                        nestedSignatureCount++;
                        if (nestedSignatureCount > 1)
                        {
                            throw XmlSecurityException.Create(
                                extraction.Mode == PreflightMode.MultiSignatureVerify
                                    ? XmlSecurityFailureKind.AmbiguousTarget
                                    : XmlSecurityFailureKind.ProfileMismatch,
                                "CXML_SEC_MULTIPLE_SIGNATURES");
                        }
                        nestedSignatureDepth = depth;
                        startsNestedSignature = true;
                    }

                    ElementRole role = startsNestedSignature
                        ? ElementRole.None
                        : ClassifyCryptoRole(
                            elemNsSpan,
                            elemLocalSpan,
                            parentRole,
                            signatureProfile is not null,
                            encryptionProfile is not null,
                            extraction.Mode,
                            wasInNestedSignature);

                    // Resolve attribute namespaces, enforce expanded-name uniqueness, and inspect profile attributes.
                    string? matchedIdOnThisElement = null;
                    ArenaSlice matchedIdSliceOnThisElement = ArenaSlice.Empty;
                    bool hasMatchedIdOnThisElement = false;
                    ArenaSlice algorithmAttrSlice = ArenaSlice.Empty;
                    bool hasAlgorithmAttr = false;
                    ArenaSlice uriAttrSlice = ArenaSlice.Empty;
                    bool hasUriAttr = false;
                    ArenaSlice typeAttrSlice = ArenaSlice.Empty;
                    bool hasTypeAttr = false;
                    ArenaSlice idAttrValueSlice = ArenaSlice.Empty;
                    bool hasIdAttr = false;
                    ArenaSlice prefixListAttrSlice = ArenaSlice.Empty;
                    bool hasPrefixListAttr = false;
                    ArenaSlice valueTypeAttrSlice = ArenaSlice.Empty;
                    bool hasValueTypeAttr = false;
                    ArenaSlice encodingTypeAttrSlice = ArenaSlice.Empty;
                    bool hasEncodingTypeAttr = false;
                    ArenaSlice wsuIdAttrSlice = ArenaSlice.Empty;
                    bool hasWsuIdAttr = false;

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
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNBOUND_PREFIX");

                            if (!nsResolver.TryAddExpandedAttribute(aNsSpan, aLocalSpan))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_DUPLICATE_ATTRIBUTE");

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
                            if (extraSpecs is not null)
                            {
                                for (int t = 0; t < extraSpecs.Length; t++)
                                {
                                    if (extraSpecs[t].IdRule is { } tr && tr.MatchesUtf8(aLocalSpan, aNsSpan))
                                    {
                                        extraSpecs[t].TempMatchedId = attr.Value;
                                        extraSpecs[t].HasTempMatchedId = true;
                                        matchesAnyProfileRule = true;
                                    }
                                }
                            }

                            if (matchesAnyProfileRule)
                            {
                                ChargeWork(2, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                                if (!XmlName.IsValidNCName(aValSpan))
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_ID");
                                if (!seenIds.TryAdd(aValSpan))
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_DUPLICATE_ID");
                                if (seenIds.Count > effectiveLimits.MaxIdsInDocument)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_IDS");
                                if (matchesPrimarySelectorRule)
                                {
                                    matchedIdSliceOnThisElement = attr.Value;
                                    hasMatchedIdOnThisElement = true;
                                    if (extraction.Mode is PreflightMode.None or PreflightMode.EnvelopedSign or PreflightMode.EnvelopedVerify)
                                        matchedIdOnThisElement = Encoding.UTF8.GetString(aValSpan);
                                }
                            }

                            if (role != ElementRole.None && aNsSpan.IsEmpty)
                            {
                                if (aLocalSpan.SequenceEqual("Algorithm"u8))
                                {
                                    algorithmAttrSlice = attr.Value;
                                    hasAlgorithmAttr = true;
                                }
                                else if (aLocalSpan.SequenceEqual("URI"u8))
                                {
                                    uriAttrSlice = attr.Value;
                                    hasUriAttr = true;
                                }
                                else if (aLocalSpan.SequenceEqual("Type"u8))
                                {
                                    typeAttrSlice = attr.Value;
                                    hasTypeAttr = true;
                                }
                                else if (aLocalSpan.SequenceEqual("Id"u8))
                                {
                                    idAttrValueSlice = attr.Value;
                                    hasIdAttr = true;
                                }
                                else if (aLocalSpan.SequenceEqual("PrefixList"u8))
                                {
                                    prefixListAttrSlice = attr.Value;
                                    hasPrefixListAttr = true;
                                }
                                else if (aLocalSpan.SequenceEqual("ValueType"u8))
                                {
                                    valueTypeAttrSlice = attr.Value;
                                    hasValueTypeAttr = true;
                                }
                                else if (aLocalSpan.SequenceEqual("EncodingType"u8))
                                {
                                    encodingTypeAttrSlice = attr.Value;
                                    hasEncodingTypeAttr = true;
                                }
                            }
                            else if (role == ElementRole.WsseSecurityTokenReference &&
                                     aNsSpan.SequenceEqual(WsseSecurityTokenReferenceHelper.WsuNamespaceUtf8) &&
                                     aLocalSpan.SequenceEqual("Id"u8))
                            {
                                wsuIdAttrSlice = attr.Value;
                                hasWsuIdAttr = true;
                            }
                        }
                    }

                    // Determine target match
                    bool isTarget = false;
                    if (!isFragmentMode)
                    {
                        if (targetSelector.IsWholeDocument)
                        {
                            if (depth == 1)
                            {
                                if (expectedTargetLocalUtf8 is not null &&
                                    (!elemLocalSpan.SequenceEqual(expectedTargetLocalUtf8) ||
                                     !elemNsSpan.SequenceEqual(expectedTargetNsUtf8!)))
                                {
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_SEC_TARGET_ROOT_MISMATCH");
                                }
                                isTarget = true;
                                targetMatchCount++;
                                targetStart = elemStart;
                                if (extraction.Mode is PreflightMode.None or PreflightMode.EnvelopedVerify)
                                {
                                    string tLocal = Encoding.UTF8.GetString(elemLocalSpan);
                                    string tNs = elemNsSpan.IsEmpty ? string.Empty : Encoding.UTF8.GetString(elemNsSpan);
                                    targetName = new XmlExpandedName(tLocal, tNs);
                                    extraction.TargetLocalName = tLocal;
                                    extraction.TargetNamespaceUri = tNs;
                                }
                                else
                                {
                                    targetName = targetSelector.ElementName ?? new XmlExpandedName(string.Empty, string.Empty);
                                }
                                targetId = matchedIdOnThisElement;
                            }
                        }
                        else if ((targetSelector.IdAttributeRule is null || hasMatchedIdOnThisElement) &&
                            elemLocalSpan.SequenceEqual(expectedTargetLocalUtf8!) &&
                            elemNsSpan.SequenceEqual(expectedTargetNsUtf8!) &&
                            elementStack.Count == expectedAncestorCount &&
                            (expectedAncestorCount == 0 || elementStack[parentIdx].MatchesAncestorSlot))
                        {
                            targetMatchCount++;
                            if (targetMatchCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_AMBIGUOUS_TARGET");
                            isTarget = true;
                            targetStart = elemStart;
                            targetName = targetSelector.ElementName!;
                            if (hasMatchedIdOnThisElement)
                                matchedIdOnThisElement ??= Encoding.UTF8.GetString(arena.GetSpan(matchedIdSliceOnThisElement));
                            targetId = matchedIdOnThisElement;
                            if (extraction.Mode == PreflightMode.EnvelopedVerify)
                            {
                                extraction.TargetLocalName = Encoding.UTF8.GetString(elemLocalSpan);
                                extraction.TargetNamespaceUri = elemNsSpan.IsEmpty ? string.Empty : Encoding.UTF8.GetString(elemNsSpan);
                            }
                        }
                    }

                    bool matchesAncestorSlot = expectedAncestorsUtf8 is not null &&
                        depth <= expectedAncestorCount &&
                        (depth == 1 || elementStack[parentIdx].MatchesAncestorSlot) &&
                        elemLocalSpan.SequenceEqual(expectedAncestorsUtf8[depth - 1].Local) &&
                        elemNsSpan.SequenceEqual(expectedAncestorsUtf8[depth - 1].Ns);

                    bool matchesNestedParentAncestorSlot = nestedParentAncestorsUtf8 is not null &&
                        depth <= nestedParentAncestorCount &&
                        (depth == 1 || elementStack[parentIdx].MatchesNestedParentAncestorSlot) &&
                        elemLocalSpan.SequenceEqual(nestedParentAncestorsUtf8[depth - 1].Local) &&
                        elemNsSpan.SequenceEqual(nestedParentAncestorsUtf8[depth - 1].Ns);

                    bool matchesNestedSignatureParent = nestedParentLocalUtf8 is not null &&
                        elemLocalSpan.SequenceEqual(nestedParentLocalUtf8) &&
                        elemNsSpan.SequenceEqual(nestedParentNsUtf8!) &&
                        elementStack.Count == nestedParentAncestorCount &&
                        (nestedParentAncestorCount == 0 || elementStack[parentIdx].MatchesNestedParentAncestorSlot);

                    // Match extra targets (MultiSignatureSign / MultiSignatureVerify)
                    ulong matchedExtraTargetMask = 0;
                    ulong extraAncestorSlotMask = 0;
                    bool matchesAnyExtraTarget = false;
                    if (extraSpecs is not null)
                    {
                        bool useWideBits = extraBitStack.IsActive;
                        int frameIdx = depth - 1;
                        if (useWideBits)
                            extraBitStack.PrepareFrame(frameIdx);

                        ulong parentExtraAncMask = (!useWideBits && parentIdx >= 0) ? elementStack[parentIdx].ExtraAncestorMatchMask : 0;
                        for (int t = 0; t < extraSpecs.Length; t++)
                        {
                            ref ExtraTargetSpec spec = ref extraSpecs[t];
                            bool idOk = spec.IdRule is null || spec.HasTempMatchedId;
                            bool parentAncOk = spec.Ancestors.Length == 0 ||
                                (useWideBits
                                    ? (parentIdx >= 0 && extraBitStack.GetAncestorBit(parentIdx, t))
                                    : (parentExtraAncMask & (1UL << t)) != 0);

                            if (idOk &&
                                elemLocalSpan.SequenceEqual(spec.LocalUtf8) &&
                                elemNsSpan.SequenceEqual(spec.NsUtf8) &&
                                elementStack.Count == spec.Ancestors.Length &&
                                parentAncOk)
                            {
                                spec.MatchCount++;
                                if (spec.MatchCount > 1)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_AMBIGUOUS_TARGET");
                                spec.StartOffset = elemStart;
                                if (spec.HasTempMatchedId)
                                    spec.TargetId = Encoding.UTF8.GetString(arena.GetSpan(spec.TempMatchedId));
                                matchesAnyExtraTarget = true;
                                if (useWideBits)
                                    extraBitStack.SetTargetBit(frameIdx, t);
                                else
                                    matchedExtraTargetMask |= 1UL << t;
                            }

                            if (spec.Ancestors.Length > 0 &&
                                depth <= spec.Ancestors.Length &&
                                (depth == 1 ||
                                 (useWideBits
                                     ? (parentIdx >= 0 && extraBitStack.GetAncestorBit(parentIdx, t))
                                     : (parentExtraAncMask & (1UL << t)) != 0)) &&
                                elemLocalSpan.SequenceEqual(spec.Ancestors[depth - 1].Local) &&
                                elemNsSpan.SequenceEqual(spec.Ancestors[depth - 1].Ns))
                            {
                                if (useWideBits)
                                    extraBitStack.SetAncestorBit(frameIdx, t);
                                else
                                    extraAncestorSlotMask |= 1UL << t;
                            }

                            spec.HasTempMatchedId = false;
                            spec.TempMatchedId = ArenaSlice.Empty;
                        }
                    }

                    bool inSignatureKeyInfo = role == ElementRole.DsKeyInfo
                        ? parentRole == ElementRole.DsSignature
                        : (parentIdx >= 0 && elementStack[parentIdx].InSignatureKeyInfo);
                    bool inWsseStr = role == ElementRole.WsseSecurityTokenReference ||
                        (parentIdx >= 0 && elementStack[parentIdx].InWsseStr);
                    bool inWsseEmbedded = role == ElementRole.WsseEmbedded ||
                        (parentIdx >= 0 && elementStack[parentIdx].InWsseEmbedded);

                    var frame = new ElementFrame(
                        elemStart,
                        isTarget,
                        matchesAncestorSlot,
                        matchesNestedParentAncestorSlot,
                        matchesNestedSignatureParent,
                        role,
                        inSignatureKeyInfo,
                        inWsseStr,
                        inWsseEmbedded,
                        matchesAnyExtraTarget,
                        matchedExtraTargetMask,
                        extraAncestorSlotMask);

                    // Charge conservative canonical expansion estimate for target / extra targets / SignedInfo subtrees.
                    if (isTarget || matchesAnyExtraTarget || role == ElementRole.DsSignedInfo)
                    {
                        if (canonicalActiveDepth == 0)
                        {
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
                        long tagCanonicalBytes = (elemNameByteLen * 2L) + 5L + localNsBytes + ordinaryAttrCanonicalBytes;
                        ChargeCanonicalBytes(tagCanonicalBytes, ref canonicalEstimateBytes, effectiveLimits);
                    }

                    // Apply strict structural, quota, and allowlist validation by role.
                    Span<ElementFrame> stackSpan = elementStack.AsSpan();
                    ReadOnlySpan<byte> algSpan = hasAlgorithmAttr ? arena.GetSpan(algorithmAttrSlice) : default;
                    ReadOnlySpan<byte> uriSpan = hasUriAttr ? arena.GetSpan(uriAttrSlice) : default;
                    ReadOnlySpan<byte> typeSpan = hasTypeAttr ? arena.GetSpan(typeAttrSlice) : default;

                    switch (role)
                    {
                        case ElementRole.DsSignature:
                            signatureCount++;
                            if (extraction.RejectExistingSignature)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ALREADY_SIGNED");
                            if (signatureProfile is not null && !signatureProfile.AllowMultipleReferences && signatureCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_MULTIPLE_SIGNATURES");
                            break;

                        case ElementRole.DsSignedInfo:
                            stackSpan[parentIdx].ChildSignedInfoCount++;
                            if (stackSpan[parentIdx].ChildSignedInfoCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_SIGNED_INFO");
                            break;

                        case ElementRole.DsCanonicalizationMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            stackSpan[parentIdx].ChildC14nCount++;
                            if (stackSpan[parentIdx].ChildC14nCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_C14N");
                            if (signatureProfile is not null &&
                                (!hasAlgorithmAttr || !signatureProfile.IsCanonicalizationAlgorithmAllowed(algSpan, out _)))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_C14N");
                            }
                            break;

                        case ElementRole.DsSignatureMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            stackSpan[parentIdx].ChildSigMethodCount++;
                            if (stackSpan[parentIdx].ChildSigMethodCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_SIGNATURE_METHOD");
                            if (signatureProfile is not null)
                            {
                                if (!hasAlgorithmAttr)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG");
                                if (signatureProfile.IsSignatureAlgorithmAllowed(algSpan, out XmlSignatureAlgorithm sigAlg))
                                {
                                    XmlSignatureCrypto.EnsureAlgorithmSupported(sigAlg, extraction.CustomSignatureProvider);
                                }
                                else if (!signatureProfile.CryptoProviders.IsEmpty)
                                {
                                    string sigUri = Encoding.UTF8.GetString(algSpan);
                                    if (!signatureProfile.IsSignatureAlgorithmUriAllowed(sigUri) ||
                                        !signatureProfile.CryptoProviders.TryGetSignatureProvider(sigUri, out IXmlSignatureAlgorithmProvider? sigProv) ||
                                        sigProv is null)
                                    {
                                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG");
                                    }
                                    if (!sigProv.IsSupportedOnCurrentPlatform(sigUri))
                                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_SIGNATURE");
                                }
                                else
                                {
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG");
                                }
                            }
                            break;

                        case ElementRole.DsReference:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            referenceCount++;
                            stackSpan[parentIdx].ChildRefCount++;
                            if (referenceCount > effectiveLimits.MaxReferences)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_REFERENCES");
                            if (signatureProfile is not null && !signatureProfile.AllowMultipleReferences && referenceCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_MULTIPLE_REFERENCES_DISALLOWED");

                            ValidateReferenceUri(hasUriAttr, uriSpan, signatureProfile);
                            if (collectRefUriStrings)
                            {
                                (referenceUris ??= ImmutableArray.CreateBuilder<string>()).Add(Encoding.UTF8.GetString(uriSpan));
                            }
                            else if (requireTargetReferenceMatch && signatureProfile is not null)
                            {
                                // Store raw URI bytes in pooled arena for end-of-document comparison if needed
                                if (expectedTargetRefSliceOffset < 0)
                                    expectedTargetRefSliceOffset = referenceUriUtf8Arena.WrittenCount;
                                referenceUriUtf8Arena.Write(uriSpan);
                                referenceUriUtf8Arena.Write("\0"u8); // null-delimited (URIs cannot contain NUL)
                                expectedTargetRefSliceLen = referenceUriUtf8Arena.WrittenCount;
                            }
                            break;

                        case ElementRole.DsTransforms:
                            stackSpan[parentIdx].ChildTransformsCount++;
                            if (stackSpan[parentIdx].ChildTransformsCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_TRANSFORMS");
                            break;

                        case ElementRole.DsTransform:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            int tCount = ++stackSpan[parentIdx].TransformCount;
                            if (tCount > effectiveLimits.MaxTransformsPerReference)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_TRANSFORMS");
                            if (!hasAlgorithmAttr || !XmlSecurityAlgorithmUris.TryParseTransformAlgorithm(algSpan, out XmlTransformAlgorithm transformAlg))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_TRANSFORM");
                            if (tCount <= 16)
                                stackSpan[parentIdx].TransformMask |= (ulong)transformAlg << ((tCount - 1) * 4);
                            break;

                        case ElementRole.DsDigestMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            if (parentRole == ElementRole.DsReference)
                            {
                                stackSpan[parentIdx].ChildDigestMethodCount++;
                                if (stackSpan[parentIdx].ChildDigestMethodCount > 1)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_DIGEST_METHOD");
                                if (signatureProfile is not null)
                                {
                                    if (!hasAlgorithmAttr)
                                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_DIGEST_ALG");
                                    if (signatureProfile.IsDigestAlgorithmAllowed(algSpan, out XmlDigestAlgorithm digestAlg))
                                    {
                                        XmlCryptoProviderCapabilities.EnsureSupported(digestAlg);
                                    }
                                    else if (!signatureProfile.CryptoProviders.IsEmpty)
                                    {
                                        string digUri = Encoding.UTF8.GetString(algSpan);
                                        if (!signatureProfile.IsDigestAlgorithmUriAllowed(digUri) ||
                                            !signatureProfile.CryptoProviders.TryGetDigestProvider(digUri, out IXmlDigestAlgorithmProvider? digProv) ||
                                            digProv is null)
                                        {
                                            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_DIGEST_ALG");
                                        }
                                    }
                                    else
                                    {
                                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_DIGEST_ALG");
                                    }
                                }
                            }
                            else if (parentRole == ElementRole.XencKeyEncryptionMethod)
                            {
                                if (stackSpan[parentIdx].HasPendingKeyMgmtDigest)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_DIGEST_METHOD");
                                stackSpan[parentIdx].HasPendingKeyMgmtDigest = true;
                                stackSpan[parentIdx].PendingKeyMgmtDigestValid = hasAlgorithmAttr && algSpan.SequenceEqual(Sha256UriUtf8);
                            }
                            else if (parentRole == ElementRole.XencKeyDerivationMethod)
                            {
                                if (stackSpan[parentIdx].HasPendingKdfDigest)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_DIGEST_METHOD");
                                stackSpan[parentIdx].HasPendingKdfDigest = true;
                                byte kdfDigestKind = 0;
                                if (hasAlgorithmAttr)
                                {
                                    if (algSpan.SequenceEqual(Sha256UriUtf8)) kdfDigestKind = 1;
                                    else if (algSpan.SequenceEqual(Sha384UriUtf8)) kdfDigestKind = 2;
                                    else if (algSpan.SequenceEqual(Sha512UriUtf8)) kdfDigestKind = 3;
                                }
                                stackSpan[parentIdx].PendingKdfDigestKind = kdfDigestKind;
                                stackSpan[parentIdx].PendingKdfDigestValid = kdfDigestKind != 0;
                            }
                            break;

                        case ElementRole.DsDigestValue:
                            stackSpan[parentIdx].ChildDigestValueCount++;
                            if (stackSpan[parentIdx].ChildDigestValueCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_DIGEST_VALUE");
                            ResetBase64Decoder(ref base64Decoder, effectiveLimits.MaxDecodedBase64Bytes - decodedBase64Bytes);
                            captureCurrentCertBase64 = false;
                            break;

                        case ElementRole.DsSignatureValue:
                            stackSpan[parentIdx].ChildSigValueCount++;
                            if (stackSpan[parentIdx].ChildSigValueCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_SIGNATURE_VALUE");
                            ResetBase64Decoder(ref base64Decoder, effectiveLimits.MaxDecodedBase64Bytes - decodedBase64Bytes);
                            captureCurrentCertBase64 = false;
                            break;

                        case ElementRole.DsX509Certificate:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            certificateCount++;
                            if (frame.InSignatureKeyInfo)
                            {
                                signatureKeyInfoCertCount++;
                                if (signatureKeyInfoCertCount > effectiveLimits.MaxKeyInfoCertificates)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_CERTIFICATES");
                            }
                            else if (certificateCount > effectiveLimits.MaxCertificatesInKeyInfo)
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_CERTIFICATES");
                            }
                            ResetBase64Decoder(ref base64Decoder, effectiveLimits.MaxDecodedBase64Bytes - decodedBase64Bytes);
                            captureCurrentCertBase64 = frame.InSignatureKeyInfo;
                            if (captureCurrentCertBase64)
                                (certCaptureWriter ??= new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true)).Reset();
                            break;

                        case ElementRole.WsseSecurityTokenReference:
                            wsseStrCount++;
                            if (wsseStrCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_MULTIPLE_STR");
                            if (hasWsuIdAttr)
                            {
                                ReadOnlySpan<byte> wsuIdSpan = arena.GetSpan(wsuIdAttrSlice);
                                if (!wsuIdSpan.IsEmpty)
                                    wsseStrTokenReferenceId = Encoding.UTF8.GetString(wsuIdSpan);
                            }
                            break;

                        case ElementRole.WsseReference:
                            if (wsseStrHasReference)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_STR_CHILD");
                            wsseStrHasReference = true;
                            if (!extraction.AllowExternalStrReference &&
                                (!hasUriAttr || !WsseSecurityTokenReferenceHelper.IsSameDocumentFragmentUriUtf8(uriSpan)))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_EXTERNAL_KEY_REF");
                            }
                            if (hasUriAttr && !uriSpan.IsEmpty)
                                wsseStrReferenceUri = Encoding.UTF8.GetString(uriSpan);
                            if (hasValueTypeAttr)
                            {
                                ReadOnlySpan<byte> vtSpan = arena.GetSpan(valueTypeAttrSlice);
                                if (!vtSpan.IsEmpty)
                                    wsseStrReferenceValueType = Encoding.UTF8.GetString(vtSpan);
                            }
                            break;

                        case ElementRole.WsseKeyIdentifier:
                            if (wsseStrHasKeyIdentifier)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_STR_CHILD");
                            wsseStrHasKeyIdentifier = true;
                            if (hasValueTypeAttr)
                            {
                                ReadOnlySpan<byte> vtSpan = arena.GetSpan(valueTypeAttrSlice);
                                if (!vtSpan.IsEmpty)
                                    wsseStrKeyIdentifierValueType = Encoding.UTF8.GetString(vtSpan);
                            }
                            if (hasEncodingTypeAttr)
                            {
                                ReadOnlySpan<byte> etSpan = arena.GetSpan(encodingTypeAttrSlice);
                                if (!etSpan.IsEmpty)
                                    wsseStrKeyIdentifierEncodingType = Encoding.UTF8.GetString(etSpan);
                            }
                            (keyNameWriter ??= new XmlPooledBufferWriter(128, zeroBuffersOnDispose: true)).Reset();
                            break;

                        case ElementRole.WsseBinarySecurityToken:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            if (!hasValueTypeAttr || !WsseSecurityTokenReferenceHelper.IsX509v3ValueTypeUtf8(arena.GetSpan(valueTypeAttrSlice)))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_STR_INVALID_VALUE_TYPE");
                            if (!hasEncodingTypeAttr || !WsseSecurityTokenReferenceHelper.IsBase64BinaryEncodingTypeUtf8(arena.GetSpan(encodingTypeAttrSlice)))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_STR_INVALID_ENCODING_TYPE");
                            if (frame.InSignatureKeyInfo)
                            {
                                signatureKeyInfoCertCount++;
                                if (signatureKeyInfoCertCount > effectiveLimits.MaxKeyInfoCertificates)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_CERTIFICATES");
                            }
                            ResetBase64Decoder(ref base64Decoder, effectiveLimits.MaxDecodedBase64Bytes - decodedBase64Bytes);
                            captureCurrentCertBase64 = frame.InSignatureKeyInfo;
                            if (captureCurrentCertBase64)
                                (certCaptureWriter ??= new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true)).Reset();
                            break;

                        case ElementRole.XencEncryptedDataKeyInfo:
                        case ElementRole.XencEncryptedKeyKeyInfo:
                            stackSpan[parentIdx].ChildKeyInfoCount++;
                            if (stackSpan[parentIdx].ChildKeyInfoCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_KEY_INFO");
                            break;

                        case ElementRole.DsKeyName:
                            (keyNameWriter ??= new XmlPooledBufferWriter(128, zeroBuffersOnDispose: true)).Reset();
                            break;

                        case ElementRole.XencEncryptedData:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            encryptedNodeCount++;
                            if (encryptedNodeCount > effectiveLimits.MaxEncryptedNodes)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_ENCRYPTED_NODES");
                            if (encryptionProfile is not null)
                                ValidateEncryptionDataType(hasTypeAttr, typeSpan, encryptionProfile);
                            break;

                        case ElementRole.XencEncryptedKey:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            for (int a = 0; a < stackSpan.Length; a++)
                            {
                                if (stackSpan[a].Role == ElementRole.XencEncryptedKey)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_RECURSIVE_ENCRYPTED_KEY");
                            }
                            encryptedNodeCount++;
                            if (encryptedNodeCount > effectiveLimits.MaxEncryptedNodes)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_ENCRYPTED_NODES");
                            break;

                        case ElementRole.XencContentEncryptionMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            stackSpan[parentIdx].ChildEncMethodCount++;
                            if (stackSpan[parentIdx].ChildEncMethodCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_ENC_METHOD");
                            if (encryptionProfile is not null)
                            {
                                if (!hasAlgorithmAttr)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG");
                                if (encryptionProfile.IsContentEncryptionAlgorithmAllowed(algSpan, out XmlContentEncryptionAlgorithm contentAlg))
                                {
                                    XmlCryptoProviderCapabilities.EnsureSupported(contentAlg);
                                }
                                else if (!encryptionProfile.CryptoProviders.IsEmpty)
                                {
                                    string encUri = Encoding.UTF8.GetString(algSpan);
                                    if (!encryptionProfile.IsContentEncryptionAlgorithmUriAllowed(encUri) ||
                                        !encryptionProfile.CryptoProviders.TryGetContentEncryptionProvider(encUri, out IXmlContentEncryptionProvider? encProv) ||
                                        encProv is null)
                                    {
                                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG");
                                    }
                                    if (!encProv.IsSupportedOnCurrentPlatform(encUri))
                                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_CONTENT_ENC");
                                }
                                else
                                {
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG");
                                }
                            }
                            break;

                        case ElementRole.XencKeyEncryptionMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            stackSpan[parentIdx].ChildEncMethodCount++;
                            if (stackSpan[parentIdx].ChildEncMethodCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_ENC_METHOD");
                            if (hasAlgorithmAttr && algSpan.SequenceEqual(RsaOaep11UriUtf8))
                            {
                                frame.PendingKeyMgmtAlgValid = true;
                            }
                            else if (hasAlgorithmAttr && algSpan.SequenceEqual(Aes128KeyWrapUriUtf8))
                            {
                                frame.PendingKeyWrapBits = 128;
                            }
                            else if (hasAlgorithmAttr && algSpan.SequenceEqual(Aes256KeyWrapUriUtf8))
                            {
                                frame.PendingKeyWrapBits = 256;
                            }
                            else if (hasAlgorithmAttr && encryptionProfile is not null && !encryptionProfile.CryptoProviders.IsEmpty)
                            {
                                string kmUri = Encoding.UTF8.GetString(algSpan);
                                if (encryptionProfile.IsKeyManagementAlgorithmUriAllowed(kmUri) &&
                                    encryptionProfile.CryptoProviders.TryGetKeyManagementProvider(kmUri, out IXmlKeyManagementProvider? kmProv) &&
                                    kmProv is not null)
                                {
                                    if (!kmProv.IsSupportedOnCurrentPlatform(kmUri))
                                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_KEYMGMT");
                                    frame.PendingCustomKeyMgmtValid = true;
                                }
                            }
                            break;

                        case ElementRole.XencAgreementMethod:
                            ChargeWork(10, ref workUnits, ref nextCancelCheck, effectiveLimits, cancellationToken);
                            if (parentIdx < 1 || stackSpan[parentIdx].Role != ElementRole.XencEncryptedKeyKeyInfo || stackSpan[parentIdx - 1].Role != ElementRole.XencEncryptedKey)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            if (stackSpan[parentIdx].ChildAgreementMethodCount > 0)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            stackSpan[parentIdx].ChildAgreementMethodCount++;
                            if (hasAlgorithmAttr && algSpan.SequenceEqual(EcdhEsUriUtf8))
                                frame.PendingAgreementKind = 1;
                            else if (hasAlgorithmAttr && algSpan.SequenceEqual(X25519UriUtf8))
                                frame.PendingAgreementKind = 2;
                            break;

                        case ElementRole.XencKeyDerivationMethod:
                            if (stackSpan[parentIdx].ChildKdfCount > 0)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            stackSpan[parentIdx].ChildKdfCount++;
                            frame.PendingKdfValid = hasAlgorithmAttr && algSpan.SequenceEqual(HkdfUriUtf8);
                            break;

                        case ElementRole.XencOriginatorKeyInfo:
                            if (stackSpan[parentIdx].ChildOriginatorKeyInfoCount > 0)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            stackSpan[parentIdx].ChildOriginatorKeyInfoCount++;
                            break;

                        case ElementRole.XencRecipientKeyInfo:
                            if (stackSpan[parentIdx].ChildRecipientKeyInfoCount > 0)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            stackSpan[parentIdx].ChildRecipientKeyInfoCount++;
                            break;

                        case ElementRole.DsKeyValue:
                            if (stackSpan[parentIdx].ChildKeyValueCount > 0)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            stackSpan[parentIdx].ChildKeyValueCount++;
                            break;

                        case ElementRole.Dsig11EcKeyValue:
                            if (stackSpan[parentIdx].ChildEcKeyValueCount > 0)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            stackSpan[parentIdx].ChildEcKeyValueCount++;
                            break;

                        case ElementRole.Dsig11NamedCurve:
                            if (stackSpan[parentIdx].ChildNamedCurveCount > 0)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            stackSpan[parentIdx].ChildNamedCurveCount++;
                            break;

                        case ElementRole.Dsig11PublicKey:
                            if (stackSpan[parentIdx].ChildPublicKeyCount > 0)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            stackSpan[parentIdx].ChildPublicKeyCount++;
                            ResetBase64Decoder(ref base64Decoder, effectiveLimits.MaxDecodedBase64Bytes - decodedBase64Bytes);
                            captureCurrentCertBase64 = false;
                            break;

                        case ElementRole.XencMgf:
                            if (stackSpan[parentIdx].HasPendingKeyMgmtMgf)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_MGF");
                            stackSpan[parentIdx].HasPendingKeyMgmtMgf = true;
                            stackSpan[parentIdx].PendingKeyMgmtMgfValid = hasAlgorithmAttr && algSpan.SequenceEqual(Mgf1Sha256UriUtf8);
                            break;

                        case ElementRole.XencCipherData:
                            stackSpan[parentIdx].ChildCipherDataCount++;
                            if (stackSpan[parentIdx].ChildCipherDataCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_CIPHER_DATA");
                            break;

                        case ElementRole.XencCipherValue:
                            stackSpan[parentIdx].ChildCipherValueCount++;
                            if (stackSpan[parentIdx].ChildCipherValueCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_CIPHER_VALUE");
                            ResetBase64Decoder(ref base64Decoder, effectiveLimits.MaxDecodedBase64Bytes - decodedBase64Bytes);
                            captureCurrentCertBase64 = false;
                            break;

                        case ElementRole.DsigMoreSignatureContext:
                            stackSpan[parentIdx].ChildSigContextCount++;
                            if (stackSpan[parentIdx].ChildSigContextCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_SIG_CONTEXT");
                            ResetBase64Decoder(ref base64Decoder, Math.Min(255, effectiveLimits.MaxDecodedBase64Bytes - decodedBase64Bytes));
                            captureCurrentCertBase64 = false;
                            break;
                    }

                    // Extraction hooks run after preflight structural/quota/allowlist validation.
                    if (extraction.Mode != PreflightMode.None && nestedSignatureDepth < 0)
                    {
                        OnStartElementExtraction(
                            ref extraction,
                            ref arena,
                            nsResolver,
                            nsDeclCountBeforeElem,
                            depth,
                            elementOrdinal,
                            elemStart,
                            elemQNameSlice,
                            isTarget,
                            parentIdx >= 0 && elementStack[parentIdx].IsTarget,
                            role,
                            parentRole,
                            hasAlgorithmAttr ? arena.GetSpan(algorithmAttrSlice) : [],
                            hasAlgorithmAttr,
                            hasTypeAttr ? arena.GetSpan(typeAttrSlice) : [],
                            hasTypeAttr,
                            hasUriAttr ? arena.GetSpan(uriAttrSlice) : [],
                            hasUriAttr,
                            hasIdAttr ? arena.GetSpan(idAttrValueSlice) : [],
                            hasIdAttr,
                            hasPrefixListAttr ? arena.GetSpan(prefixListAttrSlice) : [],
                            hasPrefixListAttr,
                            signatureProfile,
                            encryptionProfile,
                            effectiveLimits,
                            ref extractLeafWriter);
                    }

                    elementStack.Add(frame);
                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (elementStack.Count == 0)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");

                    int depth = elementStack.Count;
                    ElementFrame frame = elementStack[depth - 1];
                    elementStack.RemoveAt(depth - 1);

                    int endOffset = checked((int)reader.BytesConsumed);
                    if (frame.IsTarget)
                        targetLength = endOffset - frame.StartOffset;
                    if (extraSpecs is not null && frame.MatchesAnyExtraTarget)
                    {
                        if (!extraBitStack.IsActive)
                        {
                            ulong m = frame.MatchedExtraTargetMask;
                            while (m != 0)
                            {
                                int t = BitOperations.TrailingZeroCount(m);
                                m &= m - 1;
                                extraSpecs[t].Length = endOffset - extraSpecs[t].StartOffset;
                            }
                        }
                        else
                        {
                            int frameIdx = depth - 1;
                            int words = extraBitStack.WordCountPerSection;
                            for (int w = 0; w < words; w++)
                            {
                                ulong m = extraBitStack.GetTargetWord(frameIdx, w);
                                while (m != 0)
                                {
                                    int bit = BitOperations.TrailingZeroCount(m);
                                    m &= m - 1;
                                    int t = (w << 6) + bit;
                                    extraSpecs[t].Length = endOffset - extraSpecs[t].StartOffset;
                                }
                            }
                        }
                    }
                    if (frame.IsTarget || frame.MatchesAnyExtraTarget || frame.Role == ElementRole.DsSignedInfo)
                        canonicalActiveDepth--;

                    // Validate closed frame completeness & Base64 leaf decoding.
                    switch (frame.Role)
                    {
                        case ElementRole.DsSignature:
                            if (signatureProfile is not null && (frame.ChildSignedInfoCount != 1 || frame.ChildSigValueCount != 1))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCOMPLETE_SIGNATURE");
                            break;

                        case ElementRole.DsSignedInfo:
                            if (signatureProfile is not null &&
                                (frame.ChildC14nCount != 1 || frame.ChildSigMethodCount != 1 || frame.ChildRefCount == 0))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCOMPLETE_SIGNED_INFO");
                            }
                            break;

                        case ElementRole.DsTransforms:
                            if (signatureProfile is not null && signatureProfile.RequiredTransforms.Count > 0)
                            {
                                if (frame.TransformCount != signatureProfile.RequiredTransforms.Count ||
                                    !MatchesTransformMask(frame.TransformMask, frame.TransformCount, signatureProfile))
                                {
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_TRANSFORM_MISMATCH");
                                }
                            }
                            break;

                        case ElementRole.DsReference:
                            if (signatureProfile is not null)
                            {
                                if (frame.ChildDigestMethodCount != 1 || frame.ChildDigestValueCount != 1)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCOMPLETE_REFERENCE");
                                if (frame.ChildTransformsCount == 0 && signatureProfile.RequiredTransforms.Count > 0)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_TRANSFORM_MISMATCH");
                            }
                            break;

                        case ElementRole.DsX509Certificate:
                        {
                            CompleteBase64Decoder(base64Decoder!, ref decodedBase64Bytes);
                            if (captureCurrentCertBase64 && certCaptureWriter is not null)
                            {
                                byte[] certBytes = certCaptureWriter.WrittenSpan.ToArray();
                                certCaptureWriter.Reset();
                                if (frame.InWsseEmbedded)
                                {
                                    wsseStrHasEmbeddedToken = true;
                                    wsseStrEmbeddedCertDer ??= certBytes;
                                }
                                else if (frame.InWsseStr)
                                {
                                    (wsseStrNestedX509CertsDer ??= []).Add(certBytes);
                                    firstCertDer ??= certBytes;
                                }
                                else
                                {
                                    firstCertDer ??= certBytes;
                                    (sigKeyInfoCertsDer ??= []).Add(certBytes);
                                }
                            }
                            captureCurrentCertBase64 = false;
                            if (extraction.Mode != PreflightMode.None)
                            {
                                OnEndCertificateExtraction(ref extraction, depth, extractLeafWriter);
                            }
                            break;
                        }

                        case ElementRole.WsseBinarySecurityToken:
                        {
                            CompleteBase64Decoder(base64Decoder!, ref decodedBase64Bytes);
                            if (captureCurrentCertBase64 && certCaptureWriter is not null)
                            {
                                byte[] certBytes = certCaptureWriter.WrittenSpan.ToArray();
                                certCaptureWriter.Reset();
                                wsseStrHasEmbeddedToken = true;
                                wsseStrEmbeddedCertDer ??= certBytes;
                            }
                            captureCurrentCertBase64 = false;
                            break;
                        }

                        case ElementRole.WsseKeyIdentifier:
                        {
                            if (keyNameWriter is not null && keyNameWriter.WrittenCount > 0)
                            {
                                string trimmed = Encoding.UTF8.GetString(keyNameWriter.WrittenSpan).Trim();
                                wsseStrKeyIdentifierValue = trimmed;
                                int maxKiBytes = Math.Min(effectiveLimits.MaxDecodedBase64Bytes, effectiveLimits.MaxInputBytes);
                                wsseStrKeyIdentifierBytes = WsseSecurityTokenReferenceHelper.DecodeKeyIdentifierBytes(
                                    trimmed,
                                    wsseStrKeyIdentifierValueType,
                                    wsseStrKeyIdentifierEncodingType,
                                    maxKiBytes);
                            }
                            keyNameWriter?.Reset();
                            break;
                        }

                        case ElementRole.DsSignatureValue:
                        case ElementRole.DsDigestValue:
                        case ElementRole.XencCipherValue:
                        case ElementRole.Dsig11PublicKey:
                        case ElementRole.DsigMoreSignatureContext:
                            CompleteBase64Decoder(base64Decoder!, ref decodedBase64Bytes);
                            if (extraction.Mode != PreflightMode.None)
                            {
                                OnEndBase64LeafExtraction(ref extraction, frame.Role, depth, extractLeafWriter);
                            }
                            break;

                        case ElementRole.DsKeyName:
                            if (frame.InSignatureKeyInfo && firstKeyName is null && keyNameWriter is not null && keyNameWriter.WrittenCount > 0)
                                firstKeyName = Encoding.UTF8.GetString(keyNameWriter.WrittenSpan);
                            if (extraction.Mode != PreflightMode.None)
                            {
                                OnEndKeyNameExtraction(ref extraction, depth, keyNameWriter);
                            }
                            keyNameWriter?.Reset();
                            break;

                        case ElementRole.XencKeyEncryptionMethod:
                            if (encryptionProfile is not null)
                            {
                                if (frame.PendingCustomKeyMgmtValid)
                                {
                                    if (depth >= 2)
                                        elementStack.AsSpan()[depth - 2].PendingCustomKeyMgmtValid = true;
                                }
                                else if (frame.PendingKeyWrapBits is 128 or 256)
                                {
                                    if (frame.HasPendingKeyMgmtDigest || frame.HasPendingKeyMgmtMgf)
                                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                    if (depth >= 2)
                                        elementStack.AsSpan()[depth - 2].PendingKeyWrapBits = frame.PendingKeyWrapBits;
                                }
                                else if (!frame.PendingKeyMgmtAlgValid ||
                                    !frame.PendingKeyMgmtDigestValid ||
                                    !frame.PendingKeyMgmtMgfValid ||
                                    !encryptionProfile.IsKeyManagementAlgorithmAllowed(XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256))
                                {
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEYMGMT_ALG");
                                }
                                else
                                {
                                    XmlCryptoProviderCapabilities.EnsureSupported(XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256);
                                }
                            }
                            break;

                        case ElementRole.XencKeyDerivationMethod:
                            if (encryptionProfile is not null)
                            {
                                if (!frame.PendingKdfValid || !frame.HasPendingKdfDigest || !frame.PendingKdfDigestValid)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEYMGMT_ALG");
                                if (depth >= 2)
                                    elementStack.AsSpan()[depth - 2].PendingKdfDigestKind = frame.PendingKdfDigestKind;
                            }
                            break;

                        case ElementRole.XencOriginatorKeyInfo:
                            if (encryptionProfile is not null && frame.ChildKeyValueCount != 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCOMPLETE_ENCRYPTED_NODE");
                            break;

                        case ElementRole.DsKeyValue:
                            if (encryptionProfile is not null && frame.ChildEcKeyValueCount != 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCOMPLETE_ENCRYPTED_NODE");
                            break;

                        case ElementRole.Dsig11EcKeyValue:
                            if (encryptionProfile is not null && (frame.ChildNamedCurveCount != 1 || frame.ChildPublicKeyCount != 1))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCOMPLETE_ENCRYPTED_NODE");
                            break;

                        case ElementRole.XencAgreementMethod:
                            if (encryptionProfile is not null)
                            {
                                if (frame.PendingAgreementKind == 0 ||
                                    frame.ChildKdfCount != 1 ||
                                    frame.ChildOriginatorKeyInfoCount != 1 ||
                                    depth < 3 ||
                                    elementStack.AsSpan()[depth - 3].Role != ElementRole.XencEncryptedKey)
                                {
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCOMPLETE_ENCRYPTED_NODE");
                                }
                                elementStack.AsSpan()[depth - 3].PendingAgreementKind = frame.PendingAgreementKind;
                                elementStack.AsSpan()[depth - 3].PendingKdfDigestKind = frame.PendingKdfDigestKind;
                            }
                            break;

                        case ElementRole.XencEncryptedKey:
                            if (encryptionProfile is not null)
                            {
                                if (frame.ChildEncMethodCount != 1 || frame.ChildCipherDataCount != 1)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCOMPLETE_ENCRYPTED_NODE");

                                if (!frame.PendingCustomKeyMgmtValid && (frame.PendingKeyWrapBits is 128 or 256 || frame.PendingAgreementKind != 0))
                                {
                                    XmlKeyManagementAlgorithm agreedAlg = (frame.PendingAgreementKind, frame.PendingKdfDigestKind, frame.PendingKeyWrapBits) switch
                                    {
                                        (1, 1, 128) => XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap,
                                        (1, 1, 256) => XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap,
                                        (1, 2, 256) => XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap,
                                        (1, 3, 256) => XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap,
                                        (2, 1, 128) => XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap,
                                        _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEYMGMT_ALG"),
                                    };
                                    if (!encryptionProfile.IsKeyManagementAlgorithmAllowed(agreedAlg))
                                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEYMGMT_ALG");
                                    if (extraction.KeyAgreementProvider is null || !extraction.KeyAgreementProvider.Supports(agreedAlg))
                                        XmlCryptoProviderCapabilities.EnsureSupported(agreedAlg);
                                    extraction.KeyManagementAlgorithm = agreedAlg;
                                    extraction.KeyManagementUri = XmlSecurityAlgorithmUris.GetUri(agreedAlg);
                                    extraction.HasKeyMgmtAlg = true;
                                }
                            }
                            break;

                        case ElementRole.XencEncryptedData:
                            if (encryptionProfile is not null && (frame.ChildEncMethodCount != 1 || frame.ChildCipherDataCount != 1))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCOMPLETE_ENCRYPTED_NODE");
                            break;

                        case ElementRole.XencCipherData:
                            if (encryptionProfile is not null && frame.ChildCipherValueCount != 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCOMPLETE_CIPHER_DATA");
                            break;
                    }

                    if (extraction.Mode != PreflightMode.None && nestedSignatureDepth < 0)
                    {
                        OnEndElementExtraction(
                            ref extraction,
                            utf8Xml,
                            depth,
                            endOffset,
                            elementOrdinal,
                            frame.IsTarget,
                            frame.Role,
                            signatureProfile);
                    }

                    if (depth == nestedSignatureDepth)
                        nestedSignatureDepth = -1;

                    nsResolver.PopScope();
                }
                else if (reader.TokenType == XmlTokenType.XmlDeclaration)
                {
                    ValidateXmlDeclarationVersion(ref reader);
                }
                else if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace
                         or XmlTokenType.Comment or XmlTokenType.ProcessingInstruction)
                {
                    ReadOnlySpan<byte> valSpan = reader.ValueSpan;
                    ElementRole activeRole = elementStack.Count > 0 ? elementStack[^1].Role : ElementRole.None;
                    bool captureBase64 = reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace &&
                        IsBase64LeafRole(activeRole);
                    bool inKeyInfo = elementStack.Count > 0 && elementStack[^1].InSignatureKeyInfo;
                    bool captureKeyName = reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace &&
                        ((activeRole == ElementRole.DsKeyName && ((inKeyInfo && firstKeyName is null) || extraction.ActiveKeyNameCapture)) ||
                         activeRole == ElementRole.WsseKeyIdentifier);

                    if (!reader.ValueIsEscaped && !reader.HasValueSequence)
                    {
                        ChargeContentMetrics(reader.TokenType, valSpan, canonicalActiveDepth > 0, ref decodedChars, ref canonicalEstimateBytes, effectiveLimits);
                        if (extraction.Mode == PreflightMode.EncryptionDecrypt)
                            CheckContainerPlaintext(ref extraction, reader.TokenType, valSpan, elementStack.Count);

                        if (captureBase64)
                        {
                            XmlPooledBufferWriter? extraWriter = GetActiveBase64ExtractWriter(ref extraction, activeRole, certCaptureWriter, extractLeafWriter, captureCurrentCertBase64);
                            DecodeBase64Chunk(base64Decoder!, valSpan, captureCurrentCertBase64 ? certCaptureWriter : null, extraWriter);
                        }
                        else if (captureKeyName)
                        {
                            keyNameWriter!.Write(valSpan);
                        }
                    }
                    else
                    {
                        long rawLen = reader.HasValueSequence ? reader.ValueSequence.Length : valSpan.Length;
                        if (rawLen > 0)
                        {
                            int len = checked((int)rawLen);
                            byte[]? rented = len > textScratch.Length ? ArrayPool<byte>.Shared.Rent(len) : null;
                            Span<byte> scratch = rented is not null ? rented.AsSpan(0, len) : textScratch;
                            try
                            {
                                if (!reader.TryCopyValueTo(scratch, out int written))
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
                                ReadOnlySpan<byte> unescapedUtf8 = scratch[..written];
                                ChargeContentMetrics(reader.TokenType, unescapedUtf8, canonicalActiveDepth > 0, ref decodedChars, ref canonicalEstimateBytes, effectiveLimits);
                                if (extraction.Mode == PreflightMode.EncryptionDecrypt)
                                    CheckContainerPlaintext(ref extraction, reader.TokenType, unescapedUtf8, elementStack.Count);

                                if (captureBase64)
                                {
                                    XmlPooledBufferWriter? extraWriter = GetActiveBase64ExtractWriter(ref extraction, activeRole, certCaptureWriter, extractLeafWriter, captureCurrentCertBase64);
                                    DecodeBase64Chunk(base64Decoder!, unescapedUtf8, captureCurrentCertBase64 ? certCaptureWriter : null, extraWriter);
                                }
                                else if (captureKeyName)
                                {
                                    keyNameWriter!.Write(unescapedUtf8);
                                }
                            }
                            finally
                            {
                                if (rented is not null)
                                    ZeroingArrayPool.Return(rented);
                                else
                                    CryptographicOperations.ZeroMemory(textScratch[..len]);
                            }
                        }
                    }
                }

                more = reader.Read();
            }

            idCount = seenIds.Count;
        }
        catch (XmlSecurityException)
        {
            extraction.ZeroOwnedSensitiveBuffers();
            throw;
        }
        catch (OperationCanceledException)
        {
            extraction.ZeroOwnedSensitiveBuffers();
            throw;
        }
        catch (NotSupportedException ex)
        {
            extraction.ZeroOwnedSensitiveBuffers();
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        catch (XmlProcessingException ex)
        {
            extraction.ZeroOwnedSensitiveBuffers();
            throw XmlSecurityException.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            extraction.ZeroOwnedSensitiveBuffers();
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        finally
        {
            base64Decoder?.Dispose();
            certCaptureWriter?.Dispose();
            extractLeafWriter?.Dispose();
            keyNameWriter?.Dispose();
            extraBitStack.Dispose();
            seenIds.Dispose();
            elementStack.Dispose();
            attrBuffer.Dispose();
            arena.Dispose();
        }

        try
        {
            try
            {
                if (!isFragmentMode)
                {
                    if (targetMatchCount == 0 || targetStart < 0 || targetLength <= 0 || targetName is null)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_SEC_TARGET_NOT_FOUND");
                }
                else
                {
                    targetStart = 0;
                    targetLength = utf8Xml.Length;
                    targetName = new XmlExpandedName(string.Empty, string.Empty);
                }

                if (extraSpecs is not null)
                {
                    var resolved = new ResolvedExtraTarget[extraSpecs.Length];
                    for (int i = 0; i < extraSpecs.Length; i++)
                    {
                        if (extraSpecs[i].MatchCount == 0 || extraSpecs[i].StartOffset < 0 || extraSpecs[i].Length <= 0)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_SEC_TARGET_NOT_FOUND");
                        resolved[i] = new ResolvedExtraTarget(extraSpecs[i].TargetId, extraSpecs[i].StartOffset, extraSpecs[i].Length);
                    }
                    extraction.ResolvedExtraTargets = resolved;
                }

                // When a signature profile is active and references were found, ensure the target matches the declared reference.
                if (requireTargetReferenceMatch && signatureProfile is not null && referenceCount > 0)
                {
                    if (collectRefUriStrings)
                    {
                        string expectedUri = targetSelector.IsWholeDocument ? string.Empty : "#" + targetId;
                        bool matchedRef = false;
                        for (int i = 0; i < referenceUris!.Count; i++)
                        {
                            if (string.Equals(referenceUris[i], expectedUri, StringComparison.Ordinal))
                            {
                                matchedRef = true;
                                break;
                            }
                        }
                        if (!matchedRef)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_TARGET_REFERENCE_MISMATCH");
                    }
                    else if (!MatchesTargetUriUtf8(referenceUriUtf8Arena.WrittenSpan, expectedTargetRefSliceLen, targetSelector.IsWholeDocument, targetId))
                    {
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_TARGET_REFERENCE_MISMATCH");
                    }
                }
            }
            finally
            {
                referenceUriUtf8Arena.Dispose();
            }

            if (extraction.Mode != PreflightMode.None)
            {
                FinalizeExtraction(ref extraction, signatureProfile, targetSelector, targetId);
            }
        }
        catch
        {
            extraction.ZeroOwnedSensitiveBuffers();
            throw;
        }

        XmlSecurityTokenReference? wsseStr = null;
        if (wsseStrCount == 1 &&
            (wsseStrReferenceUri is not null ||
             wsseStrReferenceValueType is not null ||
             wsseStrKeyIdentifierValue is not null ||
             wsseStrKeyIdentifierValueType is not null ||
             wsseStrHasEmbeddedToken ||
             wsseStrNestedX509CertsDer is not null ||
             wsseStrTokenReferenceId is not null))
        {
            wsseStr = new XmlSecurityTokenReference(
                referenceUri: wsseStrReferenceUri,
                referenceValueType: wsseStrReferenceValueType,
                keyIdentifierValueType: wsseStrKeyIdentifierValueType,
                keyIdentifierEncodingType: wsseStrKeyIdentifierEncodingType,
                keyIdentifierBytes: wsseStrKeyIdentifierBytes is not null ? wsseStrKeyIdentifierBytes : ReadOnlyMemory<byte>.Empty,
                keyIdentifierValue: wsseStrKeyIdentifierValue,
                hasEmbeddedToken: wsseStrHasEmbeddedToken,
                embeddedCertificateDer: wsseStrEmbeddedCertDer is not null ? wsseStrEmbeddedCertDer : ReadOnlyMemory<byte>.Empty,
                nestedX509CertificatesDer: wsseStrNestedX509CertsDer,
                tokenReferenceId: wsseStrTokenReferenceId);
        }

        IReadOnlyList<ReadOnlyMemory<byte>>? effectiveChainDer =
            sigKeyInfoCertsDer is { Count: > 0 }
                ? sigKeyInfoCertsDer
                : wsseStrNestedX509CertsDer;

        XmlSignerHint hint = (firstCertDer is null && firstKeyName is null && effectiveChainDer is null && wsseStr is null)
            ? XmlSignerHint.Empty
            : (effectiveChainDer is { Count: > 1 } || wsseStr is not null)
                ? new XmlSignerHint(
                    firstCertDer is not null ? firstCertDer : ReadOnlyMemory<byte>.Empty,
                    firstKeyName,
                    effectiveChainDer,
                    wsseStr)
                : new XmlSignerHint(
                    firstCertDer is not null ? firstCertDer : ReadOnlyMemory<byte>.Empty,
                    firstKeyName);

        return new XmlSecurityPreflightResult(
            targetStart,
            targetLength,
            targetName!,
            targetId,
            idCount,
            referenceCount,
            certificateCount,
            encryptedNodeCount,
            decodedChars,
            decodedBase64Bytes,
            workUnits,
            hint,
            referenceUris is null ? [] : referenceUris.ToImmutable());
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

        using var writer = new XmlPooledBufferWriter(
            Math.Min(effectiveLimits.MaxInputBytes, 16 * 1024),
            zeroBuffersOnDispose: true,
            effectiveLimits.MaxInputBytes);
        if (!await writer.TryReadFromAsync(stream, cancellationToken).ConfigureAwait(false))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        return Analyze(writer.WrittenSpan, targetSelector, signatureProfile, encryptionProfile, effectiveLimits, cancellationToken);
    }

    private static bool MatchesTransformMask(ulong mask, int count, XmlSignatureProfile profile)
    {
        IReadOnlyList<XmlTransformAlgorithm> required = profile.RequiredTransforms;
        if (count != required.Count || count > 16)
            return false;
        for (int i = 0; i < count; i++)
        {
            var alg = (XmlTransformAlgorithm)((mask >> (i * 4)) & 0xFu);
            if (alg != required[i])
                return false;
        }
        return true;
    }

    private static bool MatchesTargetUriUtf8(ReadOnlySpan<byte> nulDelimitedUris, int len, bool isWholeDocument, string? targetId)
    {
        if (len <= 0)
            return false;
        ReadOnlySpan<byte> span = nulDelimitedUris[..len];
        int idByteLen = !isWholeDocument && targetId is not null ? Encoding.UTF8.GetByteCount(targetId) : 0;
        byte[]? rented = null;
        StackBuffer256<byte> expectedStorage = default;
        Span<byte> expected = isWholeDocument
            ? default
            : (1 + idByteLen <= 256 ? expectedStorage.AsSpan() : (rented = ArrayPool<byte>.Shared.Rent(1 + idByteLen)));
        try
        {
            int expectedLen = 0;
            if (!isWholeDocument)
            {
                expected[0] = (byte)'#';
                if (targetId is not null)
                    _ = Encoding.UTF8.GetBytes(targetId, expected[1..]);
                expectedLen = 1 + idByteLen;
            }
            ReadOnlySpan<byte> expectedSpan = expected[..expectedLen];

            int pos = 0;
            while (pos < span.Length)
            {
                int nul = span[pos..].IndexOf((byte)0);
                ReadOnlySpan<byte> entry = nul < 0 ? span[pos..] : span.Slice(pos, nul);
                if (entry.SequenceEqual(expectedSpan))
                    return true;
                if (nul < 0)
                    break;
                pos += nul + 1;
            }
            return false;
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    private static ElementRole ClassifyCryptoRole(
        ReadOnlySpan<byte> ns,
        ReadOnlySpan<byte> local,
        ElementRole parentRole,
        bool hasSigProfile,
        bool hasEncProfile,
        PreflightMode mode,
        bool inNestedSignature)
    {
        if (parentRole == ElementRole.DsSignatureMethod && local.SequenceEqual("RSAPSSParams"u8))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_RSAPSS_PARAMS");

        if (ns.SequenceEqual(XmlDsigNamespaceUtf8))
        {
            if (inNestedSignature)
            {
                if (local.SequenceEqual("Signature"u8))
                {
                    throw XmlSecurityException.Create(
                        mode == PreflightMode.MultiSignatureVerify
                            ? XmlSecurityFailureKind.AmbiguousTarget
                            : XmlSecurityFailureKind.ProfileMismatch,
                        "CXML_SEC_MULTIPLE_SIGNATURES");
                }
                if (local.SequenceEqual("RetrievalMethod"u8))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_EXTERNAL_KEY_REF");
                return ElementRole.None;
            }
            if (local.SequenceEqual("Signature"u8))
                return parentRole == ElementRole.None ? ElementRole.DsSignature : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("SignedInfo"u8))
                return parentRole == ElementRole.DsSignature ? ElementRole.DsSignedInfo : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("CanonicalizationMethod"u8))
                return parentRole == ElementRole.DsSignedInfo ? ElementRole.DsCanonicalizationMethod : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("SignatureMethod"u8))
                return parentRole == ElementRole.DsSignedInfo ? ElementRole.DsSignatureMethod : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("Reference"u8))
                return parentRole == ElementRole.DsSignedInfo ? ElementRole.DsReference : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("Transforms"u8))
                return parentRole == ElementRole.DsReference ? ElementRole.DsTransforms : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("Transform"u8))
                return parentRole == ElementRole.DsTransforms ? ElementRole.DsTransform : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("DigestMethod"u8))
                return parentRole is ElementRole.DsReference or ElementRole.XencKeyEncryptionMethod or ElementRole.XencKeyDerivationMethod ? ElementRole.DsDigestMethod : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("DigestValue"u8))
                return parentRole == ElementRole.DsReference ? ElementRole.DsDigestValue : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("SignatureValue"u8))
                return parentRole == ElementRole.DsSignature ? ElementRole.DsSignatureValue : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("KeyInfo"u8))
            {
                return parentRole switch
                {
                    ElementRole.DsSignature or ElementRole.None => ElementRole.DsKeyInfo,
                    ElementRole.XencEncryptedData => ElementRole.XencEncryptedDataKeyInfo,
                    ElementRole.XencEncryptedKey => ElementRole.XencEncryptedKeyKeyInfo,
                    _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE"),
                };
            }
            if (local.SequenceEqual("KeyValue"u8))
                return parentRole == ElementRole.XencOriginatorKeyInfo
                    ? ElementRole.DsKeyValue
                    : (hasEncProfile && IsStrictEncParent(parentRole)
                        ? throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE")
                        : ElementRole.None);
            if (local.SequenceEqual("X509Data"u8))
            {
                return parentRole switch
                {
                    ElementRole.DsKeyInfo or ElementRole.WsseSecurityTokenReference or ElementRole.WsseEmbedded => ElementRole.DsX509Data,
                    ElementRole.XencEncryptedKeyKeyInfo or ElementRole.XencRecipientKeyInfo => ElementRole.XencX509Data,
                    _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE"),
                };
            }
            if (local.SequenceEqual("X509Certificate"u8))
                return parentRole is ElementRole.DsX509Data or ElementRole.XencX509Data ? ElementRole.DsX509Certificate : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("KeyName"u8))
                return parentRole is ElementRole.DsKeyInfo or ElementRole.XencEncryptedKeyKeyInfo or ElementRole.XencRecipientKeyInfo ? ElementRole.DsKeyName : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE");
            if (local.SequenceEqual("Object"u8) && mode == PreflightMode.MultiSignatureVerify && parentRole == ElementRole.DsSignature)
                return ElementRole.DsObject;
            if (local.SequenceEqual("RetrievalMethod"u8) && (hasEncProfile || parentRole is ElementRole.DsKeyInfo or ElementRole.XencEncryptedDataKeyInfo or ElementRole.XencEncryptedKeyKeyInfo or ElementRole.XencOriginatorKeyInfo or ElementRole.XencRecipientKeyInfo))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_EXTERNAL_KEY_REF");
            if (hasSigProfile && parentRole is ElementRole.DsSignedInfo or ElementRole.DsReference or ElementRole.DsTransforms)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_STRUCTURE");
            if (hasEncProfile && IsStrictEncParent(parentRole))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            return ElementRole.None;
        }

        if (ns.SequenceEqual(XmlEncNamespaceUtf8))
        {
            if (local.SequenceEqual("CipherReference"u8))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_EXTERNAL_CIPHER_REF");
            if (local.SequenceEqual("OAEPparams"u8))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_OAEP_PARAMS");
            if (local.SequenceEqual("EncryptedData"u8))
                return parentRole == ElementRole.None ? ElementRole.XencEncryptedData : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            if (local.SequenceEqual("EncryptedKey"u8))
                return parentRole is ElementRole.XencEncryptedDataKeyInfo or ElementRole.XencEncryptedKeyKeyInfo or ElementRole.None ? ElementRole.XencEncryptedKey : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            if (local.SequenceEqual("EncryptionMethod"u8))
            {
                return parentRole switch
                {
                    ElementRole.XencEncryptedData => ElementRole.XencContentEncryptionMethod,
                    ElementRole.XencEncryptedKey => ElementRole.XencKeyEncryptionMethod,
                    _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE"),
                };
            }
            if (local.SequenceEqual("AgreementMethod"u8))
                return hasEncProfile && parentRole == ElementRole.XencEncryptedKeyKeyInfo ? ElementRole.XencAgreementMethod : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            if (local.SequenceEqual("OriginatorKeyInfo"u8))
                return parentRole == ElementRole.XencAgreementMethod ? ElementRole.XencOriginatorKeyInfo : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            if (local.SequenceEqual("RecipientKeyInfo"u8))
                return parentRole == ElementRole.XencAgreementMethod ? ElementRole.XencRecipientKeyInfo : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            if (local.SequenceEqual("CipherData"u8))
                return parentRole is ElementRole.XencEncryptedData or ElementRole.XencEncryptedKey ? ElementRole.XencCipherData : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            if (local.SequenceEqual("CipherValue"u8))
                return parentRole == ElementRole.XencCipherData ? ElementRole.XencCipherValue : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            if (hasEncProfile && IsStrictEncParent(parentRole))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            return ElementRole.None;
        }

        if (ns.SequenceEqual(XmlEnc11NamespaceUtf8))
        {
            if (local.SequenceEqual("MGF"u8))
            {
                return parentRole == ElementRole.XencKeyEncryptionMethod
                    ? ElementRole.XencMgf
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            }
            if (local.SequenceEqual("KeyDerivationMethod"u8))
            {
                return parentRole is ElementRole.XencAgreementMethod or ElementRole.XencKeyEncryptionMethod
                    ? ElementRole.XencKeyDerivationMethod
                    : throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            }
            if (hasEncProfile && IsStrictEncParent(parentRole))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
        }

        if (ns.SequenceEqual(XmlDsig11NamespaceUtf8))
        {
            if (local.SequenceEqual("ECKeyValue"u8) && parentRole == ElementRole.DsKeyValue)
                return ElementRole.Dsig11EcKeyValue;
            if (local.SequenceEqual("NamedCurve"u8) && parentRole == ElementRole.Dsig11EcKeyValue)
                return ElementRole.Dsig11NamedCurve;
            if (local.SequenceEqual("PublicKey"u8) && parentRole == ElementRole.Dsig11EcKeyValue)
                return ElementRole.Dsig11PublicKey;
            if (hasEncProfile && IsStrictEncParent(parentRole))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
        }

        if (ns.SequenceEqual(ExcC14nNamespaceUtf8) && local.SequenceEqual("InclusiveNamespaces"u8) &&
            mode is PreflightMode.EnvelopedVerify or PreflightMode.MultiSignatureVerify &&
            parentRole is ElementRole.DsCanonicalizationMethod or ElementRole.DsTransform)
        {
            return ElementRole.ExcInclusiveNamespaces;
        }

        if (ns.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigMore2026NamespaceUtf8) &&
            local.SequenceEqual("SignatureContext"u8) &&
            parentRole == ElementRole.DsSignatureMethod)
        {
            return ElementRole.DsigMoreSignatureContext;
        }

        if (ns.SequenceEqual(WsseSecurityTokenReferenceHelper.WsseNamespaceUtf8))
        {
            if (inNestedSignature)
                return ElementRole.None;
            if (local.SequenceEqual("SecurityTokenReference"u8) && parentRole == ElementRole.DsKeyInfo)
                return ElementRole.WsseSecurityTokenReference;
            if (local.SequenceEqual("Reference"u8) && parentRole == ElementRole.WsseSecurityTokenReference)
                return ElementRole.WsseReference;
            if (local.SequenceEqual("KeyIdentifier"u8) && parentRole == ElementRole.WsseSecurityTokenReference)
                return ElementRole.WsseKeyIdentifier;
            if (local.SequenceEqual("Embedded"u8) && parentRole == ElementRole.WsseSecurityTokenReference)
                return ElementRole.WsseEmbedded;
            if (local.SequenceEqual("BinarySecurityToken"u8) && parentRole == ElementRole.WsseEmbedded)
                return ElementRole.WsseBinarySecurityToken;
            if (hasEncProfile && IsStrictEncParent(parentRole))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            return ElementRole.None;
        }

        if (hasEncProfile && IsStrictEncParent(parentRole))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");

        return ElementRole.None;
    }

    private static bool IsStrictEncParent(ElementRole role) => role is
        ElementRole.XencEncryptedData or
        ElementRole.XencEncryptedKey or
        ElementRole.XencEncryptedDataKeyInfo or
        ElementRole.XencEncryptedKeyKeyInfo or
        ElementRole.XencX509Data or
        ElementRole.XencCipherData or
        ElementRole.XencContentEncryptionMethod or
        ElementRole.XencKeyEncryptionMethod or
        ElementRole.XencAgreementMethod or
        ElementRole.XencKeyDerivationMethod or
        ElementRole.XencOriginatorKeyInfo or
        ElementRole.XencRecipientKeyInfo or
        ElementRole.DsKeyValue or
        ElementRole.Dsig11EcKeyValue;

    private static bool IsBase64LeafRole(ElementRole role) => role is
        ElementRole.DsX509Certificate or
        ElementRole.DsSignatureValue or
        ElementRole.DsDigestValue or
        ElementRole.XencCipherValue or
        ElementRole.Dsig11PublicKey or
        ElementRole.DsigMoreSignatureContext or
        ElementRole.WsseBinarySecurityToken;

    private static bool IsLeafRole(ElementRole role) =>
        IsBase64LeafRole(role) || role is ElementRole.DsKeyName or ElementRole.WsseKeyIdentifier;

    private static void ValidateReferenceUri(bool hasUriAttr, ReadOnlySpan<byte> uriUtf8, XmlSignatureProfile? profile)
    {
        if (!hasUriAttr)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_MISSING_REFERENCE_URI");

        if (uriUtf8.IsEmpty)
        {
            if (profile is not null && !profile.AllowWholeDocumentReference)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_WHOLE_DOC_REF_DISALLOWED");
            return;
        }

        if (uriUtf8[0] == (byte)'#')
        {
            if (uriUtf8.Length < 2 || !XmlName.IsValidNCName(uriUtf8[1..]))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_EXTERNAL_REFERENCE");

            if (profile is not null && !profile.AllowSameDocumentIdReference)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_REF_DISALLOWED");
            return;
        }

        if (uriUtf8.Length >= 4 &&
            (uriUtf8[0] is (byte)'c' or (byte)'C') &&
            (uriUtf8[1] is (byte)'i' or (byte)'I') &&
            (uriUtf8[2] is (byte)'d' or (byte)'D') &&
            uriUtf8[3] == (byte)':')
        {
            if (profile is null || !profile.AllowContentIdReferences || !profile.AllowDetachedReferences ||
                uriUtf8.Length < 5 || uriUtf8.Length > 2048 || ContainsWhitespaceOrControlUtf8(uriUtf8))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_CID_REQUIRES_ATTACHMENT_PROFILE");
            }
            return;
        }

        if (profile is null || !profile.AllowDetachedReferences || uriUtf8.Length > 2048 || ContainsWhitespaceOrControlUtf8(uriUtf8))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_EXTERNAL_REFERENCE");
    }

    internal static readonly SearchValues<char> WhitespaceOrControlChars = SearchValues.Create(
        "\x00\x01\x02\x03\x04\x05\x06\x07\x08\x09\x0A\x0B\x0C\x0D\x0E\x0F\x10\x11\x12\x13\x14\x15\x16\x17\x18\x19\x1A\x1B\x1C\x1D\x1E\x1F\x20\x7F");

    private static readonly SearchValues<byte> s_whitespaceOrControlBytes = SearchValues.Create(
        "\x00\x01\x02\x03\x04\x05\x06\x07\x08\x09\x0A\x0B\x0C\x0D\x0E\x0F\x10\x11\x12\x13\x14\x15\x16\x17\x18\x19\x1A\x1B\x1C\x1D\x1E\x1F\x20\x7F"u8);

    private static bool ContainsWhitespaceOrControlUtf8(ReadOnlySpan<byte> value) =>
        value.ContainsAny(s_whitespaceOrControlBytes);

    private static void ValidateEncryptionDataType(bool hasTypeAttr, ReadOnlySpan<byte> typeUtf8, XmlEncryptionProfile profile)
    {
        if (!hasTypeAttr)
            return;
        if (typeUtf8.SequenceEqual(XmlEncElementTypeUtf8))
        {
            if (!profile.AllowElementReplacement)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ENC_TYPE_DISALLOWED");
            return;
        }
        if (typeUtf8.SequenceEqual(XmlEncContentTypeUtf8))
        {
            if (!profile.AllowContentReplacement)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ENC_TYPE_DISALLOWED");
            return;
        }
        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ENC_TYPE_DISALLOWED");
    }

    private static void ResetBase64Decoder(ref Utf8XmlBase64Decoder? decoder, int remainingBudget)
    {
        int clamped = Math.Max(0, remainingBudget);
        if (decoder is null)
            decoder = new Utf8XmlBase64Decoder(clamped, zeroBuffersOnDispose: true);
        else
            decoder.Reset(clamped);
    }

    private static void DecodeBase64Chunk(
        Utf8XmlBase64Decoder decoder,
        ReadOnlySpan<byte> chunk,
        XmlPooledBufferWriter? certCaptureWriter,
        XmlPooledBufferWriter? extractWriter)
    {
        try
        {
            if (certCaptureWriter is not null && extractWriter is not null && !ReferenceEquals(certCaptureWriter, extractWriter))
            {
                int prevCount = certCaptureWriter.WrittenCount;
                decoder.Decode(chunk, certCaptureWriter);
                extractWriter.Write(certCaptureWriter.WrittenSpan[prevCount..]);
            }
            else if (certCaptureWriter is not null)
            {
                decoder.Decode(chunk, certCaptureWriter);
            }
            else if (extractWriter is not null)
            {
                decoder.Decode(chunk, extractWriter);
            }
            else
            {
                decoder.Decode(chunk);
            }
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64", ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_BASE64", ex);
        }
    }

    private static void CompleteBase64Decoder(Utf8XmlBase64Decoder decoder, ref int totalDecodedBytes)
    {
        try
        {
            decoder.Complete(requireNonEmpty: true);
            totalDecodedBytes = checked(totalDecodedBytes + (int)decoder.DecodedByteCount);
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64", ex);
        }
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
            ChargeDecodedChars(XmlEncoding.CountUtf16Chars(validUtf8), ref decodedChars, limits);
            return;
        }

        if (tokenType == XmlTokenType.Comment)
        {
            ChargeDecodedChars(XmlEncoding.CountUtf16Chars(validUtf8), ref decodedChars, limits);
            ChargeCanonicalBytes(validUtf8.Length + 7L, ref canonicalEstimateBytes, limits);
            return;
        }

        if (tokenType == XmlTokenType.ProcessingInstruction)
        {
            ChargeDecodedChars(XmlEncoding.CountUtf16Chars(validUtf8), ref decodedChars, limits);
            ChargeCanonicalBytes(validUtf8.Length + 6L, ref canonicalEstimateBytes, limits);
            return;
        }

        int chars = XmlPreflightSimd.CountCharsAndCanonicalTextBytes(validUtf8, out long canonicalBytes);
        ChargeDecodedChars(chars, ref decodedChars, limits);
        ChargeCanonicalBytes(canonicalBytes, ref canonicalEstimateBytes, limits);
    }

    private static void ChargeDecodedChars(int count, ref int total, XmlSecurityLimits limits)
    {
        if (count > limits.MaxDecodedCharacters - total)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DECODED_CHARS");
        total += count;
    }

    private static void ChargeCanonicalBytes(long delta, ref int total, XmlSecurityLimits limits)
    {
        if (delta > limits.MaxExpandedCanonicalBytes - total)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_EXPANDED_CANONICAL");
        total += (int)delta;
    }

    private static void ChargeWork(long units, ref long total, ref long nextCancelCheck, XmlSecurityLimits limits, CancellationToken cancellationToken)
    {
        if (units > limits.MaxAggregateWorkUnits - total)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK");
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

    private static int SaturatingAdd(int a, int b)
    {
        long sum = (long)a + b;
        return sum > int.MaxValue ? int.MaxValue : (int)sum;
    }

    private enum ElementRole : byte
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
        XencEncryptedDataKeyInfo,
        XencEncryptedKeyKeyInfo,
        XencX509Data,
        DsX509Certificate,
        DsKeyName,
        DsObject,
        ExcInclusiveNamespaces,
        XencEncryptedData,
        XencEncryptedKey,
        XencContentEncryptionMethod,
        XencKeyEncryptionMethod,
        XencMgf,
        XencAgreementMethod,
        XencKeyDerivationMethod,
        XencOriginatorKeyInfo,
        XencRecipientKeyInfo,
        DsKeyValue,
        Dsig11EcKeyValue,
        Dsig11NamedCurve,
        Dsig11PublicKey,
        XencCipherData,
        XencCipherValue,
        DsigMoreSignatureContext,
        WsseSecurityTokenReference,
        WsseReference,
        WsseKeyIdentifier,
        WsseEmbedded,
        WsseBinarySecurityToken,
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct AttrSlice(ArenaSlice prefix, ArenaSlice local, ArenaSlice value)
    {
        internal readonly ArenaSlice Prefix = prefix;
        internal readonly ArenaSlice Local = local;
        internal readonly ArenaSlice Value = value;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct ElementFrame(
        int startOffset,
        bool isTarget,
        bool matchesAncestorSlot,
        bool matchesNestedParentAncestorSlot,
        bool matchesNestedSignatureParent,
        ElementRole role,
        bool inSignatureKeyInfo,
        bool inWsseStr,
        bool inWsseEmbedded,
        bool matchesAnyExtraTarget,
        ulong matchedExtraTargetMask,
        ulong extraAncestorMatchMask)
    {
        internal readonly int StartOffset = startOffset;
        internal readonly bool IsTarget = isTarget;
        internal readonly bool MatchesAncestorSlot = matchesAncestorSlot;
        internal readonly bool MatchesNestedParentAncestorSlot = matchesNestedParentAncestorSlot;
        internal readonly bool MatchesNestedSignatureParent = matchesNestedSignatureParent;
        internal readonly ElementRole Role = role;
        internal readonly bool InSignatureKeyInfo = inSignatureKeyInfo;
        internal readonly bool InWsseStr = inWsseStr;
        internal readonly bool InWsseEmbedded = inWsseEmbedded;
        internal readonly bool MatchesAnyExtraTarget = matchesAnyExtraTarget;
        internal readonly ulong MatchedExtraTargetMask = matchedExtraTargetMask;
        internal readonly ulong ExtraAncestorMatchMask = extraAncestorMatchMask;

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
        internal int TransformCount;
        internal ulong TransformMask;
        internal bool PendingKeyMgmtAlgValid;
        internal bool HasPendingKeyMgmtDigest;
        internal bool PendingKeyMgmtDigestValid;
        internal bool HasPendingKeyMgmtMgf;
        internal bool PendingKeyMgmtMgfValid;
        internal ushort PendingKeyWrapBits;
        internal byte PendingAgreementKind;
        internal int ChildAgreementMethodCount;
        internal int ChildKdfCount;
        internal int ChildSigContextCount;
        internal int ChildOriginatorKeyInfoCount;
        internal int ChildRecipientKeyInfoCount;
        internal int ChildKeyValueCount;
        internal int ChildEcKeyValueCount;
        internal int ChildNamedCurveCount;
        internal int ChildPublicKeyCount;
        internal bool PendingKdfValid;
        internal bool HasPendingKdfDigest;
        internal bool PendingKdfDigestValid;
        internal byte PendingKdfDigestKind;
        internal bool PendingCustomKeyMgmtValid;
    }

    internal static bool IsAbsoluteNamespaceUri(ReadOnlySpan<byte> uriUtf8)
    {
        if (uriUtf8.IsEmpty)
            return true;

        byte first = uriUtf8[0];
        if (!((uint)(first - 'A') <= ('Z' - 'A') || (uint)(first - 'a') <= ('z' - 'a')))
            return false;

        for (int i = 1; i < uriUtf8.Length; i++)
        {
            byte b = uriUtf8[i];
            if (b == (byte)':')
                return true;

            bool isValidSchemeChar =
                (uint)(b - 'A') <= ('Z' - 'A') ||
                (uint)(b - 'a') <= ('z' - 'a') ||
                (uint)(b - '0') <= ('9' - '0') ||
                b is (byte)'+' or (byte)'-' or (byte)'.';
            if (!isValidSchemeChar)
                return false;
        }

        return false;
    }

    internal static void ValidateXmlDeclarationVersion(ref Utf8XmlReader reader)
    {
        if (!reader.HasValueSequence)
        {
            ValidateXmlDeclarationVersion(reader.ValueSpan);
            return;
        }

        var sr = new SequenceReader<byte>(reader.ValueSequence);
        SkipXmlWhitespace(ref sr);
        if (!sr.IsNext("version"u8, advancePast: true))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNSUPPORTED_XML_VERSION");

        SkipXmlWhitespace(ref sr);
        if (!sr.TryRead(out byte eq) || eq != (byte)'=')
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNSUPPORTED_XML_VERSION");

        SkipXmlWhitespace(ref sr);
        if (!sr.TryRead(out byte quote) || quote is not ((byte)'"' or (byte)'\''))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNSUPPORTED_XML_VERSION");

        if (!sr.IsNext("1.0"u8, advancePast: true) || !sr.TryRead(out byte closeQuote) || closeQuote != quote)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNSUPPORTED_XML_VERSION");
    }

    private static void SkipXmlWhitespace(ref SequenceReader<byte> sr)
    {
        while (sr.TryPeek(out byte b) && b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            sr.Advance(1);
    }

    internal static void ValidateXmlDeclarationVersion(ReadOnlySpan<byte> declDataUtf8)
    {
        ReadOnlySpan<byte> s = declDataUtf8;
        int i = 0;
        while (i < s.Length && s[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        s = s[i..];

        if (!s.StartsWith("version"u8))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNSUPPORTED_XML_VERSION");
        s = s[7..];

        i = 0;
        while (i < s.Length && s[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i >= s.Length || s[i] != (byte)'=')
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNSUPPORTED_XML_VERSION");
        i++;
        while (i < s.Length && s[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i >= s.Length)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNSUPPORTED_XML_VERSION");

        byte quote = s[i];
        if (quote is not ((byte)'"' or (byte)'\''))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNSUPPORTED_XML_VERSION");

        ReadOnlySpan<byte> rest = s[(i + 1)..];
        int closeIdx = rest.IndexOf(quote);
        if (closeIdx < 0 || !rest[..closeIdx].SequenceEqual("1.0"u8))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNSUPPORTED_XML_VERSION");
    }
}
