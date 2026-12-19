using System.Collections.Immutable;
using System.Text;

namespace System.Text.Xml.Cryptography;

/// <summary>Identifies the exact attribute local name and namespace recognized as an XML ID by a security profile.</summary>
public sealed class XmlIdAttributeRule : IEquatable<XmlIdAttributeRule>
{
    /// <summary>Standard unqualified <c>Id</c> attribute.</summary>
    public static XmlIdAttributeRule Id { get; } = new("Id", string.Empty);

    /// <summary>SAML 2.0 unqualified <c>ID</c> attribute.</summary>
    public static XmlIdAttributeRule SamlId { get; } = new("ID", string.Empty);

    /// <summary>WS-Security Utility <c>wsu:Id</c> attribute.</summary>
    public static XmlIdAttributeRule WsuId { get; } = new("Id", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd");

    /// <summary>XML Core <c>xml:id</c> attribute.</summary>
    public static XmlIdAttributeRule XmlId { get; } = new("id", "http://www.w3.org/XML/1998/namespace");

    /// <summary>Gets the exact attribute local name.</summary>
    public string LocalName { get; }

    /// <summary>Gets the exact attribute namespace URI (empty string for unqualified attributes).</summary>
    public string NamespaceUri { get; }

    internal byte[] LocalNameUtf8 { get; }
    internal byte[] NamespaceUriUtf8 { get; }

    /// <summary>Initializes a new exact-match ID attribute rule.</summary>
    public XmlIdAttributeRule(string localName, string namespaceUri = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        if (localName.Contains(':', StringComparison.Ordinal))
            throw new ArgumentException("ID attribute local name cannot contain a namespace prefix.", nameof(localName));
        LocalName = localName;
        NamespaceUri = namespaceUri;
        LocalNameUtf8 = Encoding.UTF8.GetBytes(localName);
        NamespaceUriUtf8 = namespaceUri.Length == 0 ? [] : Encoding.UTF8.GetBytes(namespaceUri);
    }

    /// <summary>Returns <see langword="true"/> when the supplied attribute expanded name matches this rule.</summary>
    public bool Matches(string localName, string namespaceUri) =>
        string.Equals(LocalName, localName, StringComparison.Ordinal) &&
        string.Equals(NamespaceUri, namespaceUri, StringComparison.Ordinal);

    internal bool MatchesUtf8(ReadOnlySpan<byte> localNameUtf8, ReadOnlySpan<byte> namespaceUriUtf8) =>
        localNameUtf8.SequenceEqual(LocalNameUtf8) &&
        namespaceUriUtf8.SequenceEqual(NamespaceUriUtf8);

    /// <inheritdoc/>
    public bool Equals(XmlIdAttributeRule? other) =>
        other is not null &&
        string.Equals(LocalName, other.LocalName, StringComparison.Ordinal) &&
        string.Equals(NamespaceUri, other.NamespaceUri, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is XmlIdAttributeRule other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(
        StringComparer.Ordinal.GetHashCode(LocalName),
        StringComparer.Ordinal.GetHashCode(NamespaceUri));
}

/// <summary>Immutable, versioned XML Signature protection profile specifying exact algorithm and transform allowlists.</summary>
public sealed class XmlSignatureProfile
{
    /// <summary>
    /// Initial bounded enveloped XMLDSig profile: RSA-SHA256, SHA-256 digest,
    /// Exclusive C14N 1.0 without comments, exact transform sequence [EnvelopedSignature, Exc-C14N],
    /// minimum 2048-bit RSA key, single reference.
    /// </summary>
    public static XmlSignatureProfile EnvelopedRsaSha256ExcC14nV1 { get; } = new(
        name: "stx-xmldsig-enveloped-rsa-sha256-exc-c14n/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: true,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false);

    /// <summary>
    /// Opt-in enveloped XMLDSig profile using W3C Canonical XML 1.1 (without comments): RSA-SHA256, SHA-256 digest,
    /// Canonical XML 1.1 without comments, exact transform sequence [EnvelopedSignature, InclusiveC14n11WithoutComments],
    /// minimum 2048-bit RSA key, single reference.
    /// </summary>
    public static XmlSignatureProfile EnvelopedRsaSha256C14n11V1 { get; } = new(
        name: "stx-xmldsig-enveloped-rsa-sha256-c14n11/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.InclusiveC14n11WithoutComments],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: true,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false);

    /// <summary>
    /// SAML 2.0 assertion enveloped signature profile: RSA-SHA256, SHA-256 digest,
    /// Exclusive C14N 1.0 without comments, exact transform sequence [EnvelopedSignature, Exc-C14N],
    /// exact <c>ID</c> attribute matching, same-document <c>#ID</c> reference only.
    /// </summary>
    public static XmlSignatureProfile Saml2EnvelopedRsaSha256V1 { get; } = new(
        name: "stx-xmldsig-saml2-enveloped-rsa-sha256/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.SamlId,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false);

    /// <summary>
    /// Enveloping XMLDSig profile over a single <c>ds:Object</c> XML element (<c>URI="#objId"</c>):
    /// RSA-SHA256, SHA-256 digest, Exclusive C14N 1.0 without comments, single reference.
    /// </summary>
    public static XmlSignatureProfile EnvelopingRsaSha256ExcC14nV1 { get; } = new(
        name: "stx-xmldsig-enveloping-rsa-sha256-exc-c14n/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false,
        allowDetachedReferences: false);

    /// <summary>
    /// Enveloping XMLDSig profile over a single Base64-encoded <c>ds:Object</c> (<c>URI="#objId"</c>):
    /// RSA-SHA256, SHA-256 digest, XMLDSig Base64 transform, single reference.
    /// </summary>
    public static XmlSignatureProfile EnvelopingBase64RsaSha256V1 { get; } = new(
        name: "stx-xmldsig-enveloping-base64-rsa-sha256/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.Base64],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false,
        allowDetachedReferences: false);

    /// <summary>
    /// Detached XMLDSig profile over one or more explicitly caller-bound binary, Base64, or canonicalized XML resources.
    /// File, network, and general URI resolution remain disabled.
    /// </summary>
    public static XmlSignatureProfile DetachedRsaSha256V1 { get; } = new(
        name: "stx-xmldsig-detached-rsa-sha256/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: false,
        allowMultipleReferences: true,
        allowDetachedReferences: true);

    /// <summary>
    /// Bounded multi-reference XMLDSig profile supporting exact caller-expected sets of same-document <c>#ID</c>
    /// elements and/or caller-bound detached resources under RSA-SHA256, SHA-256, and Exclusive C14N 1.0.
    /// </summary>
    public static XmlSignatureProfile MultiReferenceRsaSha256ExcC14nV1 { get; } = new(
        name: "stx-xmldsig-multiref-rsa-sha256-exc-c14n/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: true,
        allowDetachedReferences: true);

    /// <summary>
    /// Opt-in enveloped XMLDSig profile using ECDSA-SHA256 (NIST P-256, IEEE P1363 fixed concatenation):
    /// SHA-256 digest, Exclusive C14N 1.0 without comments, exact transform sequence [EnvelopedSignature, Exc-C14N],
    /// single reference.
    /// </summary>
    public static XmlSignatureProfile EnvelopedEcdsaSha256ExcC14nV1 { get; } = new(
        name: "stx-xmldsig-enveloped-ecdsa-sha256-exc-c14n/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.EcdsaSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: true,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false);

    /// <summary>
    /// Opt-in enveloped XMLDSig profile using RSASSA-PSS with SHA-256 and MGF1-SHA256:
    /// SHA-256 digest, Exclusive C14N 1.0 without comments, exact transform sequence [EnvelopedSignature, Exc-C14N],
    /// minimum 2048-bit RSA key, single reference.
    /// </summary>
    public static XmlSignatureProfile EnvelopedRsaPssSha256ExcC14nV1 { get; } = new(
        name: "stx-xmldsig-enveloped-rsa-pss-sha256-exc-c14n/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaPssSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: true,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false);

    /// <summary>
    /// Opt-in bounded multi-reference XMLDSig profile allowing modern BCL signature algorithms
    /// (RSA-SHA256/384/512, RSASSA-PSS-SHA256/384/512, ECDSA-SHA256/384/512), SHA-256/384/512 digests,
    /// and Exclusive C14N 1.0 without comments.
    /// </summary>
    public static XmlSignatureProfile MultiReferenceModernExcC14nV1 { get; } = new(
        name: "stx-xmldsig-multiref-modern-exc-c14n/v1",
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.RsaSha256,
            XmlSignatureAlgorithm.RsaSha384,
            XmlSignatureAlgorithm.RsaSha512,
            XmlSignatureAlgorithm.RsaPssSha256,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
            XmlSignatureAlgorithm.EcdsaSha256,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha512,
        ],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256, XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: true,
        allowDetachedReferences: true);

    /// <summary>Gets the versioned profile identifier.</summary>
    public string Name { get; }

    /// <summary>Gets the immutable allowlist of permitted signature algorithms.</summary>
    public IReadOnlyList<XmlSignatureAlgorithm> AllowedSignatureAlgorithms => _allowedSignatureAlgorithms;

    /// <summary>Gets the immutable allowlist of permitted reference digest algorithms.</summary>
    public IReadOnlyList<XmlDigestAlgorithm> AllowedDigestAlgorithms => _allowedDigestAlgorithms;

    /// <summary>Gets the immutable allowlist of permitted SignedInfo canonicalization algorithms.</summary>
    public IReadOnlyList<XmlCanonicalizationAlgorithm> AllowedCanonicalizationAlgorithms => _allowedCanonicalizationAlgorithms;

    /// <summary>Gets the immutable required reference transform sequence in exact order.</summary>
    public IReadOnlyList<XmlTransformAlgorithm> RequiredTransforms => _requiredTransforms;

    /// <summary>Gets the exact ID attribute rule recognized by this profile.</summary>
    public XmlIdAttributeRule IdAttributeRule { get; }

    /// <summary>Gets any additional exact ID attribute rules recognized by this profile for multi-reference signatures (e.g., <see cref="XmlIdAttributeRule.SamlId"/> alongside <see cref="XmlIdAttributeRule.WsuId"/>).</summary>
    public IReadOnlyList<XmlIdAttributeRule> AdditionalIdAttributeRules => _additionalIdAttributeRules;

    /// <summary>Gets the minimum permitted RSA key size in bits (at least 2048).</summary>
    public int MinimumRsaKeySizeBits { get; }

    /// <summary>Gets whether whole-document empty-URI references (<c>URI=""</c>) are permitted.</summary>
    public bool AllowWholeDocumentReference { get; }

    /// <summary>Gets whether same-document <c>#ID</c> references are permitted.</summary>
    public bool AllowSameDocumentIdReference { get; }

    /// <summary>Gets whether more than one <c>ds:Reference</c> is permitted in <c>ds:SignedInfo</c>.</summary>
    public bool AllowMultipleReferences { get; }

    /// <summary>Gets whether explicitly caller-bound detached reference URIs are permitted (file/network resolution always remains disabled).</summary>
    public bool AllowDetachedReferences { get; }

    /// <summary>Gets whether message-local MIME Content-ID (<c>cid:</c>) attachment references are permitted (only for dedicated attachment security profiles).</summary>
    public bool AllowContentIdReferences { get; }

    private readonly ImmutableArray<XmlSignatureAlgorithm> _allowedSignatureAlgorithms;
    private readonly ImmutableArray<XmlDigestAlgorithm> _allowedDigestAlgorithms;
    private readonly ImmutableArray<XmlCanonicalizationAlgorithm> _allowedCanonicalizationAlgorithms;
    private readonly ImmutableArray<XmlTransformAlgorithm> _requiredTransforms;
    private readonly ImmutableArray<XmlIdAttributeRule> _additionalIdAttributeRules;

    /// <summary>Initializes an immutable, versioned XML signature profile.</summary>
    public XmlSignatureProfile(
        string name,
        IEnumerable<XmlSignatureAlgorithm> allowedSignatureAlgorithms,
        IEnumerable<XmlDigestAlgorithm> allowedDigestAlgorithms,
        IEnumerable<XmlCanonicalizationAlgorithm> allowedCanonicalizationAlgorithms,
        IEnumerable<XmlTransformAlgorithm> requiredTransforms,
        XmlIdAttributeRule idAttributeRule,
        int minimumRsaKeySizeBits = 2048,
        bool allowWholeDocumentReference = true,
        bool allowSameDocumentIdReference = true,
        bool allowMultipleReferences = false,
        bool allowDetachedReferences = false,
        bool allowContentIdReferences = false)
        : this(
            name,
            allowedSignatureAlgorithms,
            allowedDigestAlgorithms,
            allowedCanonicalizationAlgorithms,
            requiredTransforms,
            idAttributeRule,
            additionalIdAttributeRules: null,
            minimumRsaKeySizeBits,
            allowWholeDocumentReference,
            allowSameDocumentIdReference,
            allowMultipleReferences,
            allowDetachedReferences,
            allowContentIdReferences)
    {
    }

    private XmlSignatureProfile(
        string name,
        IEnumerable<XmlSignatureAlgorithm> allowedSignatureAlgorithms,
        IEnumerable<XmlDigestAlgorithm> allowedDigestAlgorithms,
        IEnumerable<XmlCanonicalizationAlgorithm> allowedCanonicalizationAlgorithms,
        IEnumerable<XmlTransformAlgorithm> requiredTransforms,
        XmlIdAttributeRule idAttributeRule,
        IEnumerable<XmlIdAttributeRule>? additionalIdAttributeRules,
        int minimumRsaKeySizeBits,
        bool allowWholeDocumentReference,
        bool allowSameDocumentIdReference,
        bool allowMultipleReferences,
        bool allowDetachedReferences,
        bool allowContentIdReferences)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(allowedSignatureAlgorithms);
        ArgumentNullException.ThrowIfNull(allowedDigestAlgorithms);
        ArgumentNullException.ThrowIfNull(allowedCanonicalizationAlgorithms);
        ArgumentNullException.ThrowIfNull(requiredTransforms);
        ArgumentNullException.ThrowIfNull(idAttributeRule);

        if (minimumRsaKeySizeBits < 2048)
            throw new ArgumentOutOfRangeException(nameof(minimumRsaKeySizeBits), "Minimum RSA key size must be at least 2048 bits.");
        if (!allowWholeDocumentReference && !allowSameDocumentIdReference && !allowDetachedReferences)
            throw new ArgumentException("At least one reference form (whole-document, same-document #ID, or caller-bound detached) must be permitted.", nameof(allowWholeDocumentReference));
        if (allowContentIdReferences && !allowDetachedReferences)
            throw new ArgumentException("AllowContentIdReferences requires AllowDetachedReferences to be true.", nameof(allowContentIdReferences));

        _allowedSignatureAlgorithms = SnapshotEnums(allowedSignatureAlgorithms, nameof(allowedSignatureAlgorithms), allowEmpty: false);
        _allowedDigestAlgorithms = SnapshotEnums(allowedDigestAlgorithms, nameof(allowedDigestAlgorithms), allowEmpty: false);
        _allowedCanonicalizationAlgorithms = SnapshotEnums(allowedCanonicalizationAlgorithms, nameof(allowedCanonicalizationAlgorithms), allowEmpty: false);
        _requiredTransforms = SnapshotEnums(requiredTransforms, nameof(requiredTransforms), allowEmpty: true);

        if (additionalIdAttributeRules is null)
        {
            _additionalIdAttributeRules = [];
        }
        else
        {
            var extraBuilder = ImmutableArray.CreateBuilder<XmlIdAttributeRule>();
            foreach (XmlIdAttributeRule rule in additionalIdAttributeRules)
            {
                if (rule is null)
                    throw new ArgumentException("Additional ID attribute rules cannot contain null entries.", nameof(additionalIdAttributeRules));
                if (!rule.Equals(idAttributeRule) && !extraBuilder.Contains(rule))
                    extraBuilder.Add(rule);
            }
            _additionalIdAttributeRules = extraBuilder.ToImmutable();
        }

        Name = name;
        IdAttributeRule = idAttributeRule;
        MinimumRsaKeySizeBits = minimumRsaKeySizeBits;
        AllowWholeDocumentReference = allowWholeDocumentReference;
        AllowSameDocumentIdReference = allowSameDocumentIdReference;
        AllowMultipleReferences = allowMultipleReferences;
        AllowDetachedReferences = allowDetachedReferences;
        AllowContentIdReferences = allowContentIdReferences;
    }

    /// <summary>Returns a new <see cref="XmlSignatureProfile"/> allowing the specified additional ID attribute rules alongside <see cref="IdAttributeRule"/>.</summary>
    public XmlSignatureProfile WithAdditionalIdAttributeRules(IEnumerable<XmlIdAttributeRule> additionalIdAttributeRules)
    {
        ArgumentNullException.ThrowIfNull(additionalIdAttributeRules);
        var merged = new List<XmlIdAttributeRule>(_additionalIdAttributeRules);
        foreach (XmlIdAttributeRule rule in additionalIdAttributeRules)
        {
            if (rule is null)
                throw new ArgumentException("Additional ID attribute rules cannot contain null entries.", nameof(additionalIdAttributeRules));
            merged.Add(rule);
        }
        return new XmlSignatureProfile(
            Name,
            _allowedSignatureAlgorithms,
            _allowedDigestAlgorithms,
            _allowedCanonicalizationAlgorithms,
            _requiredTransforms,
            IdAttributeRule,
            merged,
            MinimumRsaKeySizeBits,
            AllowWholeDocumentReference,
            AllowSameDocumentIdReference,
            AllowMultipleReferences,
            AllowDetachedReferences,
            AllowContentIdReferences);
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="rule"/> equals <see cref="IdAttributeRule"/> or any entry in <see cref="AdditionalIdAttributeRules"/>.</summary>
    public bool IsIdAttributeRuleAllowed(XmlIdAttributeRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (IdAttributeRule.Equals(rule))
            return true;
        for (int i = 0; i < _additionalIdAttributeRules.Length; i++)
        {
            if (_additionalIdAttributeRules[i].Equals(rule))
                return true;
        }
        return false;
    }

    /// <summary>Returns <see langword="true"/> if the signature algorithm URI is permitted by this profile.</summary>
    public bool IsSignatureAlgorithmAllowed(string? uri, out XmlSignatureAlgorithm algorithm) =>
        XmlSecurityAlgorithmUris.TryParseSignatureAlgorithm(uri, out algorithm) &&
        _allowedSignatureAlgorithms.Contains(algorithm);

    /// <summary>Returns <see langword="true"/> if the digest algorithm URI is permitted by this profile.</summary>
    public bool IsDigestAlgorithmAllowed(string? uri, out XmlDigestAlgorithm algorithm) =>
        XmlSecurityAlgorithmUris.TryParseDigestAlgorithm(uri, out algorithm) &&
        _allowedDigestAlgorithms.Contains(algorithm);

    /// <summary>Returns <see langword="true"/> if the canonicalization algorithm URI is permitted by this profile.</summary>
    public bool IsCanonicalizationAlgorithmAllowed(string? uri, out XmlCanonicalizationAlgorithm algorithm) =>
        XmlSecurityAlgorithmUris.TryParseCanonicalizationAlgorithm(uri, out algorithm) &&
        _allowedCanonicalizationAlgorithms.Contains(algorithm);

    /// <summary>Returns <see langword="true"/> if the supplied transform URI sequence matches this profile's exact required transform order.</summary>
    public bool MatchesRequiredTransforms(IReadOnlyList<string> transformUris)
    {
        ArgumentNullException.ThrowIfNull(transformUris);
        if (transformUris.Count != _requiredTransforms.Length)
            return false;
        for (int i = 0; i < _requiredTransforms.Length; i++)
        {
            if (!XmlSecurityAlgorithmUris.TryParseTransformAlgorithm(transformUris[i], out XmlTransformAlgorithm parsed) ||
                parsed != _requiredTransforms[i])
            {
                return false;
            }
        }
        return true;
    }

    internal bool IsSignatureAlgorithmAllowed(ReadOnlySpan<byte> uriUtf8, out XmlSignatureAlgorithm algorithm) =>
        XmlSecurityAlgorithmUris.TryParseSignatureAlgorithm(uriUtf8, out algorithm) &&
        _allowedSignatureAlgorithms.Contains(algorithm);

    internal bool IsDigestAlgorithmAllowed(ReadOnlySpan<byte> uriUtf8, out XmlDigestAlgorithm algorithm) =>
        XmlSecurityAlgorithmUris.TryParseDigestAlgorithm(uriUtf8, out algorithm) &&
        _allowedDigestAlgorithms.Contains(algorithm);

    internal bool IsCanonicalizationAlgorithmAllowed(ReadOnlySpan<byte> uriUtf8, out XmlCanonicalizationAlgorithm algorithm) =>
        XmlSecurityAlgorithmUris.TryParseCanonicalizationAlgorithm(uriUtf8, out algorithm) &&
        _allowedCanonicalizationAlgorithms.Contains(algorithm);

    internal bool MatchesRequiredTransforms(ReadOnlySpan<XmlTransformAlgorithm> transforms)
    {
        if (transforms.Length != _requiredTransforms.Length)
            return false;
        for (int i = 0; i < _requiredTransforms.Length; i++)
        {
            if (transforms[i] != _requiredTransforms[i])
                return false;
        }
        return true;
    }

    internal static ImmutableArray<TEnum> SnapshotEnums<TEnum>(IEnumerable<TEnum> values, string paramName, bool allowEmpty)
        where TEnum : struct, Enum
    {
        var builder = ImmutableArray.CreateBuilder<TEnum>();
        foreach (TEnum item in values)
        {
            if (!Enum.IsDefined(item))
                throw new ArgumentOutOfRangeException(paramName, $"Undefined algorithm value '{item}'.");
            builder.Add(item);
        }
        if (!allowEmpty && builder.Count == 0)
            throw new ArgumentException("Allowlist cannot be empty.", paramName);
        return builder.ToImmutable();
    }
}

/// <summary>Immutable, versioned XML Encryption 1.1 protection profile requiring authenticated encryption.</summary>
public sealed class XmlEncryptionProfile
{
    /// <summary>
    /// Initial bounded XML Encryption 1.1 profile: AES-256-GCM content encryption with
    /// RSA-OAEP (SHA-256 digest and MGF1-SHA256) key transport; element and content modes permitted;
    /// detached <c>&lt;xenc:CipherReference&gt;</c> explicitly disabled.
    /// </summary>
    public static XmlEncryptionProfile Aes256GcmRsaOaepSha256V1 { get; } = new(
        name: "stx-xmlenc11-aes256-gcm-rsa-oaep-sha256/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256],
        minimumRsaKeySizeBits: 2048,
        allowElementReplacement: true,
        allowContentReplacement: true);

    /// <summary>
    /// Opt-in detached binary XML Encryption 1.1 profile: raw binary AES-256-GCM (<c>IV[12] || CT || TAG[16]</c>)
    /// with RSA-OAEP (SHA-256 + MGF1-SHA256) key transport and explicit <c>&lt;xenc:CipherReference&gt;</c> descriptors
    /// (for SOAP SwA/MTOM attachment encryption). Disabled in <see cref="Aes256GcmRsaOaepSha256V1"/>.
    /// </summary>
    public static XmlEncryptionProfile DetachedAes256GcmRsaOaepSha256V1 { get; } = new(
        name: "stx-xmlenc11-detached-aes256-gcm-rsa-oaep-sha256/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256],
        minimumRsaKeySizeBits: 2048,
        allowElementReplacement: false,
        allowContentReplacement: false,
        allowDetachedCipherReference: true);

    /// <summary>
    /// Opt-in XML Encryption 1.1 profile: AES-256-GCM content encryption with ECDH-ES (NIST P-256/P-384/P-521),
    /// HKDF-SHA256 key derivation, and RFC 3394 AES-256 Key Wrap; element and content modes permitted.
    /// </summary>
    public static XmlEncryptionProfile Aes256GcmEcdhEsHkdfV1 { get; } = new(
        name: "stx-xmlenc11-aes256-gcm-ecdh-es-hkdf/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap],
        minimumRsaKeySizeBits: 2048,
        allowElementReplacement: true,
        allowContentReplacement: true);

    /// <summary>
    /// Opt-in XML Encryption 1.1 profile: AES-128-GCM content encryption with ECDH-ES (NIST P-256/P-384/P-521),
    /// HKDF-SHA256 key derivation, and RFC 3394 AES-128 Key Wrap; element and content modes permitted.
    /// </summary>
    public static XmlEncryptionProfile Aes128GcmEcdhEsHkdfV1 { get; } = new(
        name: "stx-xmlenc11-aes128-gcm-ecdh-es-hkdf/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes128Gcm],
        allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap],
        minimumRsaKeySizeBits: 2048,
        allowElementReplacement: true,
        allowContentReplacement: true);

    /// <summary>
    /// Opt-in detached binary XML Encryption 1.1 profile: raw binary AES-256-GCM (<c>IV[12] || CT || TAG[16]</c>)
    /// with ECDH-ES, HKDF-SHA256, RFC 3394 AES-256 Key Wrap, and explicit <c>&lt;xenc:CipherReference&gt;</c> descriptors.
    /// </summary>
    public static XmlEncryptionProfile DetachedAes256GcmEcdhEsHkdfV1 { get; } = new(
        name: "stx-xmlenc11-detached-aes256-gcm-ecdh-es-hkdf/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap],
        minimumRsaKeySizeBits: 2048,
        allowElementReplacement: false,
        allowContentReplacement: false,
        allowDetachedCipherReference: true);

    /// <summary>
    /// Opt-in enveloped XMLDSig profile using ECDSA-SHA256 (NIST P-256, IEEE P1363 fixed concatenation):
    /// SHA-256 digest, Exclusive C14N 1.0 without comments, exact transform sequence [EnvelopedSignature, Exc-C14N],
    /// single reference.
    /// </summary>
    public static XmlSignatureProfile EnvelopedEcdsaSha256ExcC14nV1 { get; } = new(
        name: "stx-xmldsig-enveloped-ecdsa-sha256-exc-c14n/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.EcdsaSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: true,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false);

    /// <summary>
    /// Opt-in enveloped XMLDSig profile using RSASSA-PSS with SHA-256 and MGF1-SHA256:
    /// SHA-256 digest, Exclusive C14N 1.0 without comments, exact transform sequence [EnvelopedSignature, Exc-C14N],
    /// minimum 2048-bit RSA key, single reference.
    /// </summary>
    public static XmlSignatureProfile EnvelopedRsaPssSha256ExcC14nV1 { get; } = new(
        name: "stx-xmldsig-enveloped-rsa-pss-sha256-exc-c14n/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaPssSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: true,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false);

    /// <summary>
    /// Opt-in bounded multi-reference XMLDSig profile allowing modern BCL signature algorithms
    /// (RSA-SHA256/384/512, RSASSA-PSS-SHA256/384/512, ECDSA-SHA256/384/512), SHA-256/384/512 digests,
    /// and Exclusive C14N 1.0 without comments.
    /// </summary>
    public static XmlSignatureProfile MultiReferenceModernExcC14nV1 { get; } = new(
        name: "stx-xmldsig-multiref-modern-exc-c14n/v1",
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.RsaSha256,
            XmlSignatureAlgorithm.RsaSha384,
            XmlSignatureAlgorithm.RsaSha512,
            XmlSignatureAlgorithm.RsaPssSha256,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
            XmlSignatureAlgorithm.EcdsaSha256,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha512,
        ],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256, XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: true,
        allowDetachedReferences: true);

    /// <summary>Gets the versioned profile identifier.</summary>
    public string Name { get; }

    /// <summary>Gets the immutable allowlist of permitted authenticated content encryption algorithms.</summary>
    public IReadOnlyList<XmlContentEncryptionAlgorithm> AllowedContentEncryptionAlgorithms => _allowedContentEncryptionAlgorithms;

    /// <summary>Gets the immutable allowlist of permitted key management algorithms.</summary>
    public IReadOnlyList<XmlKeyManagementAlgorithm> AllowedKeyManagementAlgorithms => _allowedKeyManagementAlgorithms;

    /// <summary>Gets the minimum permitted RSA recipient key size in bits (at least 2048).</summary>
    public int MinimumRsaKeySizeBits { get; }

    /// <summary>Gets whether element replacement (<c>#Element</c>) is permitted.</summary>
    public bool AllowElementReplacement { get; }

    /// <summary>Gets whether element content replacement (<c>#Content</c>) is permitted.</summary>
    public bool AllowContentReplacement { get; }

    /// <summary>
    /// Gets whether opt-in detached binary encryption with <c>&lt;xenc:CipherReference&gt;</c> descriptors is permitted.
    /// Defaults to <see langword="false"/> to keep general XML Encryption fail-closed against external cipher references.
    /// </summary>
    public bool AllowDetachedCipherReference { get; }

    private readonly ImmutableArray<XmlContentEncryptionAlgorithm> _allowedContentEncryptionAlgorithms;
    private readonly ImmutableArray<XmlKeyManagementAlgorithm> _allowedKeyManagementAlgorithms;

    /// <summary>Initializes an immutable, versioned XML Encryption 1.1 profile.</summary>
    public XmlEncryptionProfile(
        string name,
        IEnumerable<XmlContentEncryptionAlgorithm> allowedContentEncryptionAlgorithms,
        IEnumerable<XmlKeyManagementAlgorithm> allowedKeyManagementAlgorithms,
        int minimumRsaKeySizeBits = 2048,
        bool allowElementReplacement = true,
        bool allowContentReplacement = true,
        bool allowDetachedCipherReference = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(allowedContentEncryptionAlgorithms);
        ArgumentNullException.ThrowIfNull(allowedKeyManagementAlgorithms);

        if (minimumRsaKeySizeBits < 2048)
            throw new ArgumentOutOfRangeException(nameof(minimumRsaKeySizeBits), "Minimum RSA key size must be at least 2048 bits.");
        if (!allowElementReplacement && !allowContentReplacement && !allowDetachedCipherReference)
            throw new ArgumentException("At least one encryption mode (element, content, or detached CipherReference) must be permitted.", nameof(allowElementReplacement));

        _allowedContentEncryptionAlgorithms = XmlSignatureProfile.SnapshotEnums(allowedContentEncryptionAlgorithms, nameof(allowedContentEncryptionAlgorithms), allowEmpty: false);
        _allowedKeyManagementAlgorithms = XmlSignatureProfile.SnapshotEnums(allowedKeyManagementAlgorithms, nameof(allowedKeyManagementAlgorithms), allowEmpty: false);

        Name = name;
        MinimumRsaKeySizeBits = minimumRsaKeySizeBits;
        AllowElementReplacement = allowElementReplacement;
        AllowContentReplacement = allowContentReplacement;
        AllowDetachedCipherReference = allowDetachedCipherReference;
    }

    /// <summary>Returns <see langword="true"/> if the content encryption URI is permitted by this profile.</summary>
    public bool IsContentEncryptionAlgorithmAllowed(string? uri, out XmlContentEncryptionAlgorithm algorithm) =>
        XmlSecurityAlgorithmUris.TryParseContentEncryptionAlgorithm(uri, out algorithm) &&
        _allowedContentEncryptionAlgorithms.Contains(algorithm);

    /// <summary>Returns <see langword="true"/> if the key management URI and explicit OAEP parameters are permitted by this profile.</summary>
    public bool IsKeyManagementAlgorithmAllowed(string? uri, string? digestMethodUri, string? mgfUri, out XmlKeyManagementAlgorithm algorithm) =>
        XmlSecurityAlgorithmUris.TryParseKeyManagementAlgorithm(uri, digestMethodUri, mgfUri, out algorithm) &&
        _allowedKeyManagementAlgorithms.Contains(algorithm);

    /// <summary>Returns <see langword="true"/> if the key agreement tuple (agreement URI, HKDF KDF URI, SHA-256 digest URI, and AES Key Wrap URI) is permitted by this profile.</summary>
    public bool IsKeyAgreementAlgorithmAllowed(
        string? agreementUri,
        string? keyDerivationUri,
        string? digestMethodUri,
        string? keyWrapUri,
        out XmlKeyManagementAlgorithm algorithm) =>
        XmlSecurityAlgorithmUris.TryParseKeyAgreementAlgorithm(agreementUri, keyDerivationUri, digestMethodUri, keyWrapUri, out algorithm) &&
        _allowedKeyManagementAlgorithms.Contains(algorithm);

    internal bool IsContentEncryptionAlgorithmAllowed(ReadOnlySpan<byte> uriUtf8, out XmlContentEncryptionAlgorithm algorithm) =>
        XmlSecurityAlgorithmUris.TryParseContentEncryptionAlgorithm(uriUtf8, out algorithm) &&
        _allowedContentEncryptionAlgorithms.Contains(algorithm);

    internal bool IsKeyManagementAlgorithmAllowed(
        ReadOnlySpan<byte> uriUtf8,
        ReadOnlySpan<byte> digestMethodUriUtf8,
        ReadOnlySpan<byte> mgfUriUtf8,
        out XmlKeyManagementAlgorithm algorithm) =>
        XmlSecurityAlgorithmUris.TryParseKeyManagementAlgorithm(uriUtf8, digestMethodUriUtf8, mgfUriUtf8, out algorithm) &&
        _allowedKeyManagementAlgorithms.Contains(algorithm);

    internal bool IsKeyAgreementAlgorithmAllowed(
        ReadOnlySpan<byte> agreementUriUtf8,
        ReadOnlySpan<byte> keyDerivationUriUtf8,
        ReadOnlySpan<byte> digestMethodUriUtf8,
        ReadOnlySpan<byte> keyWrapUriUtf8,
        out XmlKeyManagementAlgorithm algorithm) =>
        XmlSecurityAlgorithmUris.TryParseKeyAgreementAlgorithm(agreementUriUtf8, keyDerivationUriUtf8, digestMethodUriUtf8, keyWrapUriUtf8, out algorithm) &&
        _allowedKeyManagementAlgorithms.Contains(algorithm);

    internal bool IsKeyManagementAlgorithmAllowed(XmlKeyManagementAlgorithm algorithm) =>
        _allowedKeyManagementAlgorithms.Contains(algorithm);
}
