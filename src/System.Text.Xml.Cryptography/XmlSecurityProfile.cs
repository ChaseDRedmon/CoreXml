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
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(EnvelopedStrictClassicalExcC14nV1), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorSignature", TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor; migrate to RSA >= 3072 or P-384+ strict classical presets.")]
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
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(EnvelopedStrictClassicalExcC14nV1), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorSignatureC14n11", TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor.")]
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
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(Saml2EnvelopedStrictClassicalV1), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorSaml2Signature", TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor; migrate to Saml2EnvelopedStrictClassicalV1.")]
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
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(EnvelopedEcdsaSha384ExcC14nV1), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorSignature", TargetEvictionVersion = "2.0", Reason = "Uses NIST P-256; migrate to P-384/P-521.")]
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
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(EnvelopedRsaPssSha384ExcC14nV1), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorSignature", TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor; migrate to EnvelopedRsaPssSha384ExcC14nV1.")]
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
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(MultiReferenceStrictClassicalExcC14nV1), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorMultiReferenceSignature", TargetEvictionVersion = "2.0", Reason = "Allows RSA-2048 and P-256; migrate to MultiReferenceStrictClassicalExcC14nV1.")]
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

    /// <summary>
    /// Strict classical enveloped XMLDSig profile enforcing RSA >= 3072 (<c>RSA-PSS-SHA384/512</c> preferred;
    /// optional <c>RSA-SHA384/512</c>), <c>ECDSA P-384/P-521</c> (rejecting P-256), and <c>SHA-384/512</c> digests.
    /// Note that RSA-3072 and P-384 are interim classical hardening per NIST IR 8547 (deprecated after 2030, disallowed after 2035) and CNSA 2.0.
    /// </summary>
    public static XmlSignatureProfile EnvelopedStrictClassicalExcC14nV1 { get; } = new(
        name: "stx-xmldsig-enveloped-strict-classical-exc-c14n/v1",
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha512,
            XmlSignatureAlgorithm.RsaSha384,
            XmlSignatureAlgorithm.RsaSha512,
        ],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.Id,
        additionalIdAttributeRules: null,
        minimumRsaKeySizeBits: 3072,
        allowWholeDocumentReference: true,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false,
        allowDetachedReferences: false,
        allowContentIdReferences: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        securityTier: XmlAlgorithmSecurityTier.ClassicalStrong,
        lifecycleStage: XmlCryptoLifecycleStage.Active);

    /// <summary>
    /// Strict classical enveloped XMLDSig profile using RSASSA-PSS with SHA-384 and MGF1-SHA384 (RSA >= 3072).
    /// Interim classical hardening per NIST IR 8547 (deprecated after 2030, disallowed after 2035) and CNSA 2.0.
    /// </summary>
    public static XmlSignatureProfile EnvelopedRsaPssSha384ExcC14nV1 { get; } = new(
        name: "stx-xmldsig-enveloped-rsa-pss-sha384-exc-c14n/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaPssSha384],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.Id,
        additionalIdAttributeRules: null,
        minimumRsaKeySizeBits: 3072,
        allowWholeDocumentReference: true,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false,
        allowDetachedReferences: false,
        allowContentIdReferences: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        securityTier: XmlAlgorithmSecurityTier.ClassicalStrong,
        lifecycleStage: XmlCryptoLifecycleStage.Active);

    /// <summary>
    /// Strict classical enveloped XMLDSig profile using ECDSA-SHA384 (NIST P-384, rejecting P-256) and SHA-384 digests.
    /// Interim classical hardening per NIST IR 8547 (deprecated after 2030, disallowed after 2035) and CNSA 2.0.
    /// </summary>
    public static XmlSignatureProfile EnvelopedEcdsaSha384ExcC14nV1 { get; } = new(
        name: "stx-xmldsig-enveloped-ecdsa-sha384-exc-c14n/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.EcdsaSha384],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.Id,
        additionalIdAttributeRules: null,
        minimumRsaKeySizeBits: 3072,
        allowWholeDocumentReference: true,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false,
        allowDetachedReferences: false,
        allowContentIdReferences: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        securityTier: XmlAlgorithmSecurityTier.ClassicalStrong,
        lifecycleStage: XmlCryptoLifecycleStage.Active);

    /// <summary>
    /// Strict classical SAML 2.0 enveloped XMLDSig profile enforcing RSA >= 3072, P-384/P-521 (rejecting P-256),
    /// SHA-384/512 digests, exact <c>ID</c> matching, and same-document <c>#ID</c> reference only.
    /// Interim classical hardening per NIST IR 8547 (deprecated after 2030, disallowed after 2035) and CNSA 2.0.
    /// </summary>
    public static XmlSignatureProfile Saml2EnvelopedStrictClassicalV1 { get; } = new(
        name: "stx-xmldsig-saml2-enveloped-strict-classical/v1",
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha512,
            XmlSignatureAlgorithm.RsaSha384,
            XmlSignatureAlgorithm.RsaSha512,
        ],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.SamlId,
        additionalIdAttributeRules: null,
        minimumRsaKeySizeBits: 3072,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false,
        allowDetachedReferences: false,
        allowContentIdReferences: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        securityTier: XmlAlgorithmSecurityTier.ClassicalStrong,
        lifecycleStage: XmlCryptoLifecycleStage.Active);

    /// <summary>
    /// Strict classical bounded multi-reference XMLDSig profile enforcing RSA >= 3072, P-384/P-521 (rejecting P-256),
    /// and SHA-384/512 digests. Interim classical hardening per NIST IR 8547 (deprecated after 2030, disallowed after 2035) and CNSA 2.0.
    /// </summary>
    public static XmlSignatureProfile MultiReferenceStrictClassicalExcC14nV1 { get; } = new(
        name: "stx-xmldsig-multiref-strict-classical-exc-c14n/v1",
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha512,
            XmlSignatureAlgorithm.RsaSha384,
            XmlSignatureAlgorithm.RsaSha512,
        ],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [],
        idAttributeRule: XmlIdAttributeRule.Id,
        additionalIdAttributeRules: null,
        minimumRsaKeySizeBits: 3072,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: true,
        allowDetachedReferences: true,
        allowContentIdReferences: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        securityTier: XmlAlgorithmSecurityTier.ClassicalStrong,
        lifecycleStage: XmlCryptoLifecycleStage.Active);

#pragma warning disable STXPQC001 // Draft PQ wire presets are themselves marked [Experimental("STXPQC001")].
    /// <summary>CNSA 2.0 enveloped XMLDSig profile: <c>ML-DSA-87</c> exclusively with <c>SHA-384/512</c> digests and Exclusive C14N 1.0.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlSignatureProfile Cnsa20V1 { get; } = new(
        name: "stx-xmldsig-enveloped-cnsa20/v1",
        allowedSignatureAlgorithms: [],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.Id,
        additionalIdAttributeRules: null,
        minimumRsaKeySizeBits: 3072,
        allowWholeDocumentReference: true,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false,
        allowDetachedReferences: false,
        allowContentIdReferences: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        cryptoProviders: XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.Cnsa20),
        allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.MlDsa87],
        outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa87,
        securityTier: XmlAlgorithmSecurityTier.PostQuantum,
        lifecycleStage: XmlCryptoLifecycleStage.Preview);

    /// <summary>Post-quantum enveloped XMLDSig profile: <c>ML-DSA-65</c> and <c>ML-DSA-87</c> with <c>SHA-384/512</c> digests.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlSignatureProfile PostQuantumV1 { get; } = new(
        name: "stx-xmldsig-enveloped-pq/v1",
        allowedSignatureAlgorithms: [],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.Id,
        additionalIdAttributeRules: null,
        minimumRsaKeySizeBits: 3072,
        allowWholeDocumentReference: true,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false,
        allowDetachedReferences: false,
        allowContentIdReferences: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        cryptoProviders: XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.PostQuantumDefault),
        allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.MlDsa65, XmlSecurityAlgorithmUris.MlDsa87],
        outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa65,
        securityTier: XmlAlgorithmSecurityTier.PostQuantum,
        lifecycleStage: XmlCryptoLifecycleStage.Preview);

    /// <summary>Transition enveloped XMLDSig profile: outbound <c>ML-DSA-87</c>; inbound <c>ML-DSA-65/87</c> or strict classical (<c>RSA >= 3072</c>, <c>P-384/P-521</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlSignatureProfile TransitionPostQuantumStrictClassicalV1 { get; } = new(
        name: "stx-xmldsig-enveloped-transition-pq-strict-classical/v1",
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha512,
            XmlSignatureAlgorithm.RsaSha384,
            XmlSignatureAlgorithm.RsaSha512,
        ],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.Id,
        additionalIdAttributeRules: null,
        minimumRsaKeySizeBits: 3072,
        allowWholeDocumentReference: true,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false,
        allowDetachedReferences: false,
        allowContentIdReferences: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        cryptoProviders: XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.PostQuantumDefault),
        allowedSignatureAlgorithmUris:
        [
            XmlSecurityAlgorithmUris.MlDsa87,
            XmlSecurityAlgorithmUris.MlDsa65,
            XmlSecurityAlgorithmUris.RsaPssSha384,
            XmlSecurityAlgorithmUris.RsaPssSha512,
            XmlSecurityAlgorithmUris.EcdsaSha384,
            XmlSecurityAlgorithmUris.EcdsaSha512,
            XmlSecurityAlgorithmUris.RsaSha384,
            XmlSecurityAlgorithmUris.RsaSha512,
        ],
        outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa87,
        securityTier: XmlAlgorithmSecurityTier.PostQuantum,
        lifecycleStage: XmlCryptoLifecycleStage.Preview);

    /// <summary>CNSA 2.0 multi-reference XMLDSig profile: <c>ML-DSA-87</c> exclusively with <c>SHA-384/512</c> digests.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlSignatureProfile MultiReferenceCnsa20V1 { get; } = new(
        name: "stx-xmldsig-multiref-cnsa20/v1",
        allowedSignatureAlgorithms: [],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [],
        idAttributeRule: XmlIdAttributeRule.Id,
        additionalIdAttributeRules: null,
        minimumRsaKeySizeBits: 3072,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: true,
        allowDetachedReferences: true,
        allowContentIdReferences: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        cryptoProviders: XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.Cnsa20),
        allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.MlDsa87],
        outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa87,
        securityTier: XmlAlgorithmSecurityTier.PostQuantum,
        lifecycleStage: XmlCryptoLifecycleStage.Preview);

    /// <summary>Post-quantum multi-reference XMLDSig profile: <c>ML-DSA-65/87</c> with <c>SHA-384/512</c> digests.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlSignatureProfile MultiReferencePostQuantumV1 { get; } = new(
        name: "stx-xmldsig-multiref-pq/v1",
        allowedSignatureAlgorithms: [],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [],
        idAttributeRule: XmlIdAttributeRule.Id,
        additionalIdAttributeRules: null,
        minimumRsaKeySizeBits: 3072,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: true,
        allowDetachedReferences: true,
        allowContentIdReferences: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        cryptoProviders: XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.PostQuantumDefault),
        allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.MlDsa65, XmlSecurityAlgorithmUris.MlDsa87],
        outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa65,
        securityTier: XmlAlgorithmSecurityTier.PostQuantum,
        lifecycleStage: XmlCryptoLifecycleStage.Preview);
#pragma warning restore STXPQC001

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

    /// <summary>Gets the immutable key-strength constraint policy enforced by this profile.</summary>
    public XmlKeyConstraintPolicy KeyConstraints { get; }

    /// <summary>Gets the allowlisted NIST elliptic curves for ECDSA signing and verification.</summary>
    public IReadOnlyList<XmlEcCurve> AllowedEcCurves => KeyConstraints.AllowedEcCurves;

    /// <summary>Gets the minimum permitted elliptic curve bit length derived from <see cref="AllowedEcCurves"/>.</summary>
    public int MinimumEcCurveBits => KeyConstraints.MinimumEcCurveBits;

    /// <summary>Gets the immutable per-profile URI-keyed cryptographic provider set.</summary>
    public XmlCryptoProviderSet CryptoProviders { get; }

    /// <summary>Gets the immutable allowlist of permitted signature algorithm URIs (built-in and provider-supplied).</summary>
    public IReadOnlyList<string> AllowedSignatureAlgorithmUris => _allowedSignatureAlgorithmUris;

    /// <summary>Gets the immutable allowlist of permitted digest algorithm URIs (built-in and provider-supplied).</summary>
    public IReadOnlyList<string> AllowedDigestAlgorithmUris => _allowedDigestAlgorithmUris;

    /// <summary>Gets the default outbound signature algorithm URI emitted when signing options do not override it.</summary>
    public string OutboundSignatureAlgorithmUri { get; }

    /// <summary>Gets the default outbound digest algorithm URI emitted when signing options do not override it.</summary>
    public string OutboundDigestAlgorithmUri { get; }

    /// <summary>Gets the security tier classification of this profile.</summary>
    public XmlAlgorithmSecurityTier SecurityTier { get; }

    /// <summary>Gets the rolling deprecation lifecycle stage of this profile.</summary>
    public XmlCryptoLifecycleStage LifecycleStage { get; }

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
    private readonly ImmutableArray<string> _allowedSignatureAlgorithmUris;
    private readonly ImmutableArray<string> _allowedDigestAlgorithmUris;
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
        bool allowContentIdReferences,
        XmlKeyConstraintPolicy? keyConstraints = null,
        XmlCryptoProviderSet? cryptoProviders = null,
        IEnumerable<string>? allowedSignatureAlgorithmUris = null,
        IEnumerable<string>? allowedDigestAlgorithmUris = null,
        string? outboundSignatureAlgorithmUri = null,
        string? outboundDigestAlgorithmUri = null,
        XmlAlgorithmSecurityTier? securityTier = null,
        XmlCryptoLifecycleStage? lifecycleStage = null)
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

        XmlCryptoProviderSet providers = cryptoProviders ?? XmlCryptoProviderSet.Empty;
        ImmutableArray<string> resolvedSigUris = MergeAlgorithmUris(
            allowedSignatureAlgorithms.Select(XmlSecurityAlgorithmUris.GetUri),
            allowedSignatureAlgorithmUris,
            nameof(allowedSignatureAlgorithmUris));
        ImmutableArray<string> resolvedDigUris = MergeAlgorithmUris(
            allowedDigestAlgorithms.Select(XmlSecurityAlgorithmUris.GetUri),
            allowedDigestAlgorithmUris,
            nameof(allowedDigestAlgorithmUris));

        _allowedSignatureAlgorithms = SnapshotEnums(
            allowedSignatureAlgorithmUris is null
                ? allowedSignatureAlgorithms
                : allowedSignatureAlgorithms.Where(a => resolvedSigUris.Contains(XmlSecurityAlgorithmUris.GetUri(a), StringComparer.Ordinal)),
            nameof(allowedSignatureAlgorithms),
            allowEmpty: allowedSignatureAlgorithmUris is not null);
        _allowedDigestAlgorithms = SnapshotEnums(
            allowedDigestAlgorithmUris is null
                ? allowedDigestAlgorithms
                : allowedDigestAlgorithms.Where(a => resolvedDigUris.Contains(XmlSecurityAlgorithmUris.GetUri(a), StringComparer.Ordinal)),
            nameof(allowedDigestAlgorithms),
            allowEmpty: allowedDigestAlgorithmUris is not null);
        _allowedCanonicalizationAlgorithms = SnapshotEnums(allowedCanonicalizationAlgorithms, nameof(allowedCanonicalizationAlgorithms), allowEmpty: false);
        _requiredTransforms = SnapshotEnums(requiredTransforms, nameof(requiredTransforms), allowEmpty: true);

        _allowedSignatureAlgorithmUris = resolvedSigUris;
        _allowedDigestAlgorithmUris = resolvedDigUris;

        if (_allowedSignatureAlgorithmUris.IsEmpty)
            throw new ArgumentException("At least one allowed signature algorithm URI is required.", nameof(allowedSignatureAlgorithms));
        if (_allowedDigestAlgorithmUris.IsEmpty)
            throw new ArgumentException("At least one allowed digest algorithm URI is required.", nameof(allowedDigestAlgorithms));

        string outSig = outboundSignatureAlgorithmUri ?? _allowedSignatureAlgorithmUris[0];
        string outDig = outboundDigestAlgorithmUri ?? _allowedDigestAlgorithmUris[0];
        if (!_allowedSignatureAlgorithmUris.Contains(outSig, StringComparer.Ordinal))
            throw new ArgumentException($"Outbound signature algorithm URI '{outSig}' must be included in allowed URIs.", nameof(outboundSignatureAlgorithmUri));
        if (!_allowedDigestAlgorithmUris.Contains(outDig, StringComparer.Ordinal))
            throw new ArgumentException($"Outbound digest algorithm URI '{outDig}' must be included in allowed URIs.", nameof(outboundDigestAlgorithmUri));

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

        XmlKeyConstraintPolicy effectiveConstraints = keyConstraints ?? new XmlKeyConstraintPolicy(minimumRsaKeySizeBits, XmlKeyConstraintPolicy.Default.AllowedEcCurves);

        Name = name;
        IdAttributeRule = idAttributeRule;
        KeyConstraints = effectiveConstraints;
        MinimumRsaKeySizeBits = effectiveConstraints.MinimumRsaKeySizeBits;
        CryptoProviders = providers;
        OutboundSignatureAlgorithmUri = outSig;
        OutboundDigestAlgorithmUri = outDig;
        SecurityTier = securityTier ?? (effectiveConstraints.MinimumRsaKeySizeBits >= 3072 && !effectiveConstraints.IsEcCurveAllowed(XmlEcCurve.NistP256)
            ? XmlAlgorithmSecurityTier.ClassicalStrong
            : XmlAlgorithmSecurityTier.LegacyCompat);
        LifecycleStage = lifecycleStage ?? (SecurityTier == XmlAlgorithmSecurityTier.LegacyCompat ? XmlCryptoLifecycleStage.Deprecated : XmlCryptoLifecycleStage.Active);
        AllowWholeDocumentReference = allowWholeDocumentReference;
        AllowSameDocumentIdReference = allowSameDocumentIdReference;
        AllowMultipleReferences = allowMultipleReferences;
        AllowDetachedReferences = allowDetachedReferences;
        AllowContentIdReferences = allowContentIdReferences;
    }

    /// <summary>Returns a new <see cref="XmlSignatureProfile"/> with an attached per-profile <see cref="XmlCryptoProviderSet"/> and optional expanded inbound algorithm URI allowlists.</summary>
    public XmlSignatureProfile WithCryptoProviders(
        XmlCryptoProviderSet providers,
        IEnumerable<string>? allowedSignatureAlgorithmUris = null,
        IEnumerable<string>? allowedDigestAlgorithmUris = null,
        string? outboundSignatureAlgorithmUri = null,
        string? outboundDigestAlgorithmUri = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        XmlCryptoProviderSet merged = CryptoProviders.Merge(providers);
        string? effectiveOutSig = outboundSignatureAlgorithmUri ?? (allowedSignatureAlgorithmUris is null ? OutboundSignatureAlgorithmUri : null);
        XmlAlgorithmSecurityTier tier = SecurityTier;
        XmlCryptoLifecycleStage stage = LifecycleStage;
        if ((outboundSignatureAlgorithmUri is not null || allowedSignatureAlgorithmUris is not null) &&
            effectiveOutSig is not null &&
            merged.TryGetDescriptor(effectiveOutSig, out XmlAlgorithmUri desc))
        {
            tier = desc.SecurityTier;
            stage = desc.LifecycleStage;
        }
        return new XmlSignatureProfile(
            Name,
            _allowedSignatureAlgorithms,
            _allowedDigestAlgorithms,
            _allowedCanonicalizationAlgorithms,
            _requiredTransforms,
            IdAttributeRule,
            _additionalIdAttributeRules,
            MinimumRsaKeySizeBits,
            AllowWholeDocumentReference,
            AllowSameDocumentIdReference,
            AllowMultipleReferences,
            AllowDetachedReferences,
            AllowContentIdReferences,
            KeyConstraints,
            merged,
            allowedSignatureAlgorithmUris ?? _allowedSignatureAlgorithmUris,
            allowedDigestAlgorithmUris ?? _allowedDigestAlgorithmUris,
            effectiveOutSig,
            outboundDigestAlgorithmUri ?? (allowedDigestAlgorithmUris is null ? OutboundDigestAlgorithmUri : null),
            tier,
            stage);
    }

    /// <summary>Returns a new <see cref="XmlSignatureProfile"/> enforcing the specified <see cref="XmlKeyConstraintPolicy"/>.</summary>
    public XmlSignatureProfile WithKeyConstraints(XmlKeyConstraintPolicy keyConstraints)
    {
        ArgumentNullException.ThrowIfNull(keyConstraints);
        return new XmlSignatureProfile(
            Name,
            _allowedSignatureAlgorithms,
            _allowedDigestAlgorithms,
            _allowedCanonicalizationAlgorithms,
            _requiredTransforms,
            IdAttributeRule,
            _additionalIdAttributeRules,
            keyConstraints.MinimumRsaKeySizeBits,
            AllowWholeDocumentReference,
            AllowSameDocumentIdReference,
            AllowMultipleReferences,
            AllowDetachedReferences,
            AllowContentIdReferences,
            keyConstraints,
            CryptoProviders,
            _allowedSignatureAlgorithmUris,
            _allowedDigestAlgorithmUris,
            OutboundSignatureAlgorithmUri,
            OutboundDigestAlgorithmUri,
            securityTier: null,
            lifecycleStage: null);
    }

    /// <summary>Returns a new <see cref="XmlSignatureProfile"/> with explicit outbound default algorithm URIs (which must already be in the inbound allowlists).</summary>
    public XmlSignatureProfile WithOutboundAlgorithms(string signatureAlgorithmUri, string digestAlgorithmUri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(signatureAlgorithmUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(digestAlgorithmUri);
        return new XmlSignatureProfile(
            Name,
            _allowedSignatureAlgorithms,
            _allowedDigestAlgorithms,
            _allowedCanonicalizationAlgorithms,
            _requiredTransforms,
            IdAttributeRule,
            _additionalIdAttributeRules,
            MinimumRsaKeySizeBits,
            AllowWholeDocumentReference,
            AllowSameDocumentIdReference,
            AllowMultipleReferences,
            AllowDetachedReferences,
            AllowContentIdReferences,
            KeyConstraints,
            CryptoProviders,
            _allowedSignatureAlgorithmUris,
            _allowedDigestAlgorithmUris,
            signatureAlgorithmUri,
            digestAlgorithmUri,
            SecurityTier,
            LifecycleStage);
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
            AllowContentIdReferences,
            KeyConstraints,
            CryptoProviders,
            _allowedSignatureAlgorithmUris,
            _allowedDigestAlgorithmUris,
            OutboundSignatureAlgorithmUri,
            OutboundDigestAlgorithmUri,
            SecurityTier,
            LifecycleStage);
    }

    /// <summary>Returns <see langword="true"/> if the signature algorithm URI is permitted by this profile (built-in or registered provider).</summary>
    public bool IsSignatureAlgorithmUriAllowed(string? uri) =>
        !string.IsNullOrEmpty(uri) && _allowedSignatureAlgorithmUris.Contains(uri, StringComparer.Ordinal);

    /// <summary>Returns <see langword="true"/> if the digest algorithm URI is permitted by this profile (built-in or registered provider).</summary>
    public bool IsDigestAlgorithmUriAllowed(string? uri) =>
        !string.IsNullOrEmpty(uri) && _allowedDigestAlgorithmUris.Contains(uri, StringComparer.Ordinal);

    internal static ImmutableArray<string> MergeAlgorithmUris(
        IEnumerable<string> builtIns,
        IEnumerable<string>? explicitUris,
        string paramName)
    {
        var builder = ImmutableArray.CreateBuilder<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (explicitUris is not null)
        {
            foreach (string uri in explicitUris)
            {
                if (string.IsNullOrWhiteSpace(uri))
                    throw new ArgumentException("Algorithm URI allowlist cannot contain null or whitespace entries.", paramName);
                if (seen.Add(uri))
                    builder.Add(uri);
            }
        }
        else
        {
            foreach (string uri in builtIns)
            {
                if (seen.Add(uri))
                    builder.Add(uri);
            }
        }
        return builder.ToImmutable();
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
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(Aes256GcmRsaOaepSha256StrictClassicalV1), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorEncryption", TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor; migrate to Aes256GcmRsaOaepSha256StrictClassicalV1.")]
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
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(DetachedAes256GcmRsaOaepSha256StrictClassicalV1), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorDetachedEncryption", TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor.")]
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
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(Aes256GcmEcdhEsHkdfSha384V1), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorEcdhP256Encryption", TargetEvictionVersion = "2.0", Reason = "Permits NIST P-256; migrate to Aes256GcmEcdhEsHkdfSha384V1.")]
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
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(Aes256GcmEcdhEsHkdfSha384V1), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorEcdhP256Encryption", TargetEvictionVersion = "2.0", Reason = "Uses AES-128-GCM and permits NIST P-256; migrate to Aes256GcmEcdhEsHkdfSha384V1.")]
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
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(DetachedAes256GcmEcdhEsHkdfSha384V1), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorDetachedEncryption", TargetEvictionVersion = "2.0", Reason = "Permits NIST P-256; migrate to DetachedAes256GcmEcdhEsHkdfSha384V1.")]
    public static XmlEncryptionProfile DetachedAes256GcmEcdhEsHkdfV1 { get; } = new(
        name: "stx-xmlenc11-detached-aes256-gcm-ecdh-es-hkdf/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap],
        minimumRsaKeySizeBits: 2048,
        allowElementReplacement: false,
        allowContentReplacement: false,
        allowDetachedCipherReference: true);

    /// <summary>
    /// Strict classical XML Encryption 1.1 profile: AES-256-GCM with RSA-OAEP (SHA-256 + MGF1-SHA256), RSA >= 3072.
    /// Interim classical hardening per NIST IR 8547 (deprecated after 2030, disallowed after 2035) and CNSA 2.0.
    /// </summary>
    public static XmlEncryptionProfile Aes256GcmRsaOaepSha256StrictClassicalV1 { get; } = new(
        name: "stx-xmlenc11-aes256-gcm-rsa-oaep-sha256-strict-classical/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256],
        minimumRsaKeySizeBits: 3072,
        allowElementReplacement: true,
        allowContentReplacement: true,
        allowDetachedCipherReference: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        securityTier: XmlAlgorithmSecurityTier.ClassicalStrong,
        lifecycleStage: XmlCryptoLifecycleStage.Active);

    /// <summary>
    /// Strict classical detached binary XML Encryption 1.1 profile: AES-256-GCM with RSA-OAEP (SHA-256 + MGF1-SHA256), RSA >= 3072.
    /// Interim classical hardening per NIST IR 8547 (deprecated after 2030, disallowed after 2035) and CNSA 2.0.
    /// </summary>
    public static XmlEncryptionProfile DetachedAes256GcmRsaOaepSha256StrictClassicalV1 { get; } = new(
        name: "stx-xmlenc11-detached-aes256-gcm-rsa-oaep-sha256-strict-classical/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256],
        minimumRsaKeySizeBits: 3072,
        allowElementReplacement: false,
        allowContentReplacement: false,
        allowDetachedCipherReference: true,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        securityTier: XmlAlgorithmSecurityTier.ClassicalStrong,
        lifecycleStage: XmlCryptoLifecycleStage.Active);

    /// <summary>
    /// Strict classical XML Encryption 1.1 profile: AES-256-GCM with ECDH-ES (P-384/P-521 only, rejecting P-256),
    /// HKDF-SHA384/512, and RFC 3394 AES-256 Key Wrap.
    /// Interim classical hardening per NIST IR 8547 (deprecated after 2030, disallowed after 2035) and CNSA 2.0.
    /// </summary>
    public static XmlEncryptionProfile Aes256GcmEcdhEsHkdfSha384V1 { get; } = new(
        name: "stx-xmlenc11-aes256-gcm-ecdh-es-hkdf-sha384/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms:
        [
            XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap,
            XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap,
        ],
        minimumRsaKeySizeBits: 3072,
        allowElementReplacement: true,
        allowContentReplacement: true,
        allowDetachedCipherReference: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        securityTier: XmlAlgorithmSecurityTier.ClassicalStrong,
        lifecycleStage: XmlCryptoLifecycleStage.Active);

    /// <summary>
    /// Strict classical detached binary XML Encryption 1.1 profile: AES-256-GCM with ECDH-ES (P-384/P-521 only, rejecting P-256),
    /// HKDF-SHA384/512, and RFC 3394 AES-256 Key Wrap.
    /// Interim classical hardening per NIST IR 8547 (deprecated after 2030, disallowed after 2035) and CNSA 2.0.
    /// </summary>
    public static XmlEncryptionProfile DetachedAes256GcmEcdhEsHkdfSha384V1 { get; } = new(
        name: "stx-xmlenc11-detached-aes256-gcm-ecdh-es-hkdf-sha384/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms:
        [
            XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap,
            XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap,
        ],
        minimumRsaKeySizeBits: 3072,
        allowElementReplacement: false,
        allowContentReplacement: false,
        allowDetachedCipherReference: true,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        securityTier: XmlAlgorithmSecurityTier.ClassicalStrong,
        lifecycleStage: XmlCryptoLifecycleStage.Active);

#pragma warning disable STXPQC001 // Draft PQ wire presets are themselves marked [Experimental("STXPQC001")].
    /// <summary>CNSA 2.0 XML Encryption profile: <c>AES-256-GCM</c> + <c>ML-KEM-1024</c> + <c>HKDF-SHA384</c> + <c>AES-256-KW</c>.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlEncryptionProfile Cnsa20V1 { get; } = new(
        name: "stx-xmlenc-cnsa20/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms: [],
        minimumRsaKeySizeBits: 3072,
        allowElementReplacement: true,
        allowContentReplacement: true,
        allowDetachedCipherReference: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        cryptoProviders: XmlCryptoProviderSet.Empty.WithKeyManagementProvider(XmlMlKemKeyManagementProvider.Cnsa20),
        allowedKeyManagementAlgorithmUris: [XmlSecurityAlgorithmUris.MlKem1024],
        outboundKeyManagementAlgorithmUri: XmlSecurityAlgorithmUris.MlKem1024,
        securityTier: XmlAlgorithmSecurityTier.PostQuantum,
        lifecycleStage: XmlCryptoLifecycleStage.Preview);

    /// <summary>Post-quantum XML Encryption profile: <c>AES-256-GCM</c> + <c>ML-KEM-768/1024</c> + <c>HKDF-SHA384</c> + <c>AES-256-KW</c>.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlEncryptionProfile PostQuantumV1 { get; } = new(
        name: "stx-xmlenc-pq/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms: [],
        minimumRsaKeySizeBits: 3072,
        allowElementReplacement: true,
        allowContentReplacement: true,
        allowDetachedCipherReference: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        cryptoProviders: XmlCryptoProviderSet.Empty.WithKeyManagementProvider(XmlMlKemKeyManagementProvider.PostQuantumDefault),
        allowedKeyManagementAlgorithmUris: [XmlSecurityAlgorithmUris.MlKem768, XmlSecurityAlgorithmUris.MlKem1024],
        outboundKeyManagementAlgorithmUri: XmlSecurityAlgorithmUris.MlKem768,
        securityTier: XmlAlgorithmSecurityTier.PostQuantum,
        lifecycleStage: XmlCryptoLifecycleStage.Preview);

    /// <summary>Transition XML Encryption profile: outbound <c>ML-KEM-1024</c>; inbound <c>ML-KEM-768/1024</c> or strict classical (<c>RSA-OAEP >= 3072</c>, <c>ECDH-ES P-384/P-521</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlEncryptionProfile TransitionPostQuantumStrictClassicalV1 { get; } = new(
        name: "stx-xmlenc-transition-pq-strict-classical/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms:
        [
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256,
            XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap,
            XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap,
        ],
        minimumRsaKeySizeBits: 3072,
        allowElementReplacement: true,
        allowContentReplacement: true,
        allowDetachedCipherReference: false,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        cryptoProviders: XmlCryptoProviderSet.Empty.WithKeyManagementProvider(XmlMlKemKeyManagementProvider.PostQuantumDefault),
        allowedKeyManagementAlgorithmUris:
        [
            XmlSecurityAlgorithmUris.MlKem1024,
            XmlSecurityAlgorithmUris.MlKem768,
            XmlSecurityAlgorithmUris.RsaOaep11,
            XmlSecurityAlgorithmUris.EcdhEs,
        ],
        outboundKeyManagementAlgorithmUri: XmlSecurityAlgorithmUris.MlKem1024,
        securityTier: XmlAlgorithmSecurityTier.PostQuantum,
        lifecycleStage: XmlCryptoLifecycleStage.Preview);

    /// <summary>Detached CNSA 2.0 XML Encryption profile: <c>AES-256-GCM</c> + <c>ML-KEM-1024</c> + <c>HKDF-SHA384</c> + <c>AES-256-KW</c>.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlEncryptionProfile DetachedCnsa20V1 { get; } = new(
        name: "stx-xmlenc-detached-cnsa20/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms: [],
        minimumRsaKeySizeBits: 3072,
        allowElementReplacement: false,
        allowContentReplacement: false,
        allowDetachedCipherReference: true,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        cryptoProviders: XmlCryptoProviderSet.Empty.WithKeyManagementProvider(XmlMlKemKeyManagementProvider.Cnsa20),
        allowedKeyManagementAlgorithmUris: [XmlSecurityAlgorithmUris.MlKem1024],
        outboundKeyManagementAlgorithmUri: XmlSecurityAlgorithmUris.MlKem1024,
        securityTier: XmlAlgorithmSecurityTier.PostQuantum,
        lifecycleStage: XmlCryptoLifecycleStage.Preview);

    /// <summary>Detached post-quantum XML Encryption profile: <c>AES-256-GCM</c> + <c>ML-KEM-768/1024</c> + <c>HKDF-SHA384</c> + <c>AES-256-KW</c>.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlEncryptionProfile DetachedPostQuantumV1 { get; } = new(
        name: "stx-xmlenc-detached-pq/v1",
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms: [],
        minimumRsaKeySizeBits: 3072,
        allowElementReplacement: false,
        allowContentReplacement: false,
        allowDetachedCipherReference: true,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical,
        cryptoProviders: XmlCryptoProviderSet.Empty.WithKeyManagementProvider(XmlMlKemKeyManagementProvider.PostQuantumDefault),
        allowedKeyManagementAlgorithmUris: [XmlSecurityAlgorithmUris.MlKem768, XmlSecurityAlgorithmUris.MlKem1024],
        outboundKeyManagementAlgorithmUri: XmlSecurityAlgorithmUris.MlKem768,
        securityTier: XmlAlgorithmSecurityTier.PostQuantum,
        lifecycleStage: XmlCryptoLifecycleStage.Preview);
#pragma warning restore STXPQC001

    /// <summary>Gets the versioned profile identifier.</summary>
    public string Name { get; }

    /// <summary>Gets the immutable allowlist of permitted authenticated content encryption algorithms.</summary>
    public IReadOnlyList<XmlContentEncryptionAlgorithm> AllowedContentEncryptionAlgorithms => _allowedContentEncryptionAlgorithms;

    /// <summary>Gets the immutable allowlist of permitted key management algorithms.</summary>
    public IReadOnlyList<XmlKeyManagementAlgorithm> AllowedKeyManagementAlgorithms => _allowedKeyManagementAlgorithms;

    /// <summary>Gets the minimum permitted RSA recipient key size in bits (at least 2048).</summary>
    public int MinimumRsaKeySizeBits { get; }

    /// <summary>Gets the immutable key-strength constraint policy enforced by this profile.</summary>
    public XmlKeyConstraintPolicy KeyConstraints { get; }

    /// <summary>Gets the allowlisted NIST elliptic curves for ECDH-ES key agreement.</summary>
    public IReadOnlyList<XmlEcCurve> AllowedEcCurves => KeyConstraints.AllowedEcCurves;

    /// <summary>Gets the minimum permitted elliptic curve bit length derived from <see cref="AllowedEcCurves"/>.</summary>
    public int MinimumEcCurveBits => KeyConstraints.MinimumEcCurveBits;

    /// <summary>Gets the immutable per-profile URI-keyed cryptographic provider set.</summary>
    public XmlCryptoProviderSet CryptoProviders { get; }

    /// <summary>Gets the immutable allowlist of permitted content encryption algorithm URIs.</summary>
    public IReadOnlyList<string> AllowedContentEncryptionAlgorithmUris => _allowedContentEncryptionAlgorithmUris;

    /// <summary>Gets the immutable allowlist of permitted key management algorithm URIs.</summary>
    public IReadOnlyList<string> AllowedKeyManagementAlgorithmUris => _allowedKeyManagementAlgorithmUris;

    /// <summary>Gets the default outbound content encryption algorithm URI.</summary>
    public string OutboundContentEncryptionAlgorithmUri { get; }

    /// <summary>Gets the default outbound key management algorithm URI.</summary>
    public string OutboundKeyManagementAlgorithmUri { get; }

    /// <summary>Gets the security tier classification of this profile.</summary>
    public XmlAlgorithmSecurityTier SecurityTier { get; }

    /// <summary>Gets the rolling deprecation lifecycle stage of this profile.</summary>
    public XmlCryptoLifecycleStage LifecycleStage { get; }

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
    private readonly ImmutableArray<string> _allowedContentEncryptionAlgorithmUris;
    private readonly ImmutableArray<string> _allowedKeyManagementAlgorithmUris;

    /// <summary>Initializes an immutable, versioned XML Encryption 1.1 profile.</summary>
    public XmlEncryptionProfile(
        string name,
        IEnumerable<XmlContentEncryptionAlgorithm> allowedContentEncryptionAlgorithms,
        IEnumerable<XmlKeyManagementAlgorithm> allowedKeyManagementAlgorithms,
        int minimumRsaKeySizeBits = 2048,
        bool allowElementReplacement = true,
        bool allowContentReplacement = true,
        bool allowDetachedCipherReference = false)
        : this(
            name,
            allowedContentEncryptionAlgorithms,
            allowedKeyManagementAlgorithms,
            minimumRsaKeySizeBits,
            allowElementReplacement,
            allowContentReplacement,
            allowDetachedCipherReference,
            keyConstraints: null)
    {
    }

    private XmlEncryptionProfile(
        string name,
        IEnumerable<XmlContentEncryptionAlgorithm> allowedContentEncryptionAlgorithms,
        IEnumerable<XmlKeyManagementAlgorithm> allowedKeyManagementAlgorithms,
        int minimumRsaKeySizeBits,
        bool allowElementReplacement,
        bool allowContentReplacement,
        bool allowDetachedCipherReference,
        XmlKeyConstraintPolicy? keyConstraints,
        XmlCryptoProviderSet? cryptoProviders = null,
        IEnumerable<string>? allowedContentEncryptionAlgorithmUris = null,
        IEnumerable<string>? allowedKeyManagementAlgorithmUris = null,
        string? outboundContentEncryptionAlgorithmUri = null,
        string? outboundKeyManagementAlgorithmUri = null,
        XmlAlgorithmSecurityTier? securityTier = null,
        XmlCryptoLifecycleStage? lifecycleStage = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(allowedContentEncryptionAlgorithms);
        ArgumentNullException.ThrowIfNull(allowedKeyManagementAlgorithms);

        if (minimumRsaKeySizeBits < 2048)
            throw new ArgumentOutOfRangeException(nameof(minimumRsaKeySizeBits), "Minimum RSA key size must be at least 2048 bits.");
        if (!allowElementReplacement && !allowContentReplacement && !allowDetachedCipherReference)
            throw new ArgumentException("At least one encryption mode (element, content, or detached CipherReference) must be permitted.", nameof(allowElementReplacement));

        ImmutableArray<string> resolvedContentUris = XmlSignatureProfile.MergeAlgorithmUris(
            allowedContentEncryptionAlgorithms.Select(XmlSecurityAlgorithmUris.GetUri),
            allowedContentEncryptionAlgorithmUris,
            nameof(allowedContentEncryptionAlgorithmUris));
        ImmutableArray<string> resolvedKmUris = XmlSignatureProfile.MergeAlgorithmUris(
            allowedKeyManagementAlgorithms.Select(XmlSecurityAlgorithmUris.GetUri),
            allowedKeyManagementAlgorithmUris,
            nameof(allowedKeyManagementAlgorithmUris));

        _allowedContentEncryptionAlgorithms = XmlSignatureProfile.SnapshotEnums(
            allowedContentEncryptionAlgorithmUris is null
                ? allowedContentEncryptionAlgorithms
                : allowedContentEncryptionAlgorithms.Where(a => resolvedContentUris.Contains(XmlSecurityAlgorithmUris.GetUri(a), StringComparer.Ordinal)),
            nameof(allowedContentEncryptionAlgorithms),
            allowEmpty: allowedContentEncryptionAlgorithmUris is not null);
        _allowedKeyManagementAlgorithms = XmlSignatureProfile.SnapshotEnums(
            allowedKeyManagementAlgorithmUris is null
                ? allowedKeyManagementAlgorithms
                : allowedKeyManagementAlgorithms.Where(a => resolvedKmUris.Contains(XmlSecurityAlgorithmUris.GetUri(a), StringComparer.Ordinal)),
            nameof(allowedKeyManagementAlgorithms),
            allowEmpty: allowedKeyManagementAlgorithmUris is not null);
        _allowedContentEncryptionAlgorithmUris = resolvedContentUris;
        _allowedKeyManagementAlgorithmUris = resolvedKmUris;

        if (_allowedContentEncryptionAlgorithmUris.IsEmpty)
            throw new ArgumentException("At least one allowed content encryption algorithm URI is required.", nameof(allowedContentEncryptionAlgorithms));
        if (_allowedKeyManagementAlgorithmUris.IsEmpty)
            throw new ArgumentException("At least one allowed key management algorithm URI is required.", nameof(allowedKeyManagementAlgorithms));

        string outEnc = outboundContentEncryptionAlgorithmUri ?? _allowedContentEncryptionAlgorithmUris[0];
        string outKm = outboundKeyManagementAlgorithmUri ?? _allowedKeyManagementAlgorithmUris[0];
        if (!_allowedContentEncryptionAlgorithmUris.Contains(outEnc, StringComparer.Ordinal))
            throw new ArgumentException($"Outbound content encryption algorithm URI '{outEnc}' must be included in allowed URIs.", nameof(outboundContentEncryptionAlgorithmUri));
        if (!_allowedKeyManagementAlgorithmUris.Contains(outKm, StringComparer.Ordinal))
            throw new ArgumentException($"Outbound key management algorithm URI '{outKm}' must be included in allowed URIs.", nameof(outboundKeyManagementAlgorithmUri));

        XmlKeyConstraintPolicy effectiveConstraints = keyConstraints ?? new XmlKeyConstraintPolicy(minimumRsaKeySizeBits, XmlKeyConstraintPolicy.Default.AllowedEcCurves);

        Name = name;
        KeyConstraints = effectiveConstraints;
        MinimumRsaKeySizeBits = effectiveConstraints.MinimumRsaKeySizeBits;
        CryptoProviders = cryptoProviders ?? XmlCryptoProviderSet.Empty;
        OutboundContentEncryptionAlgorithmUri = outEnc;
        OutboundKeyManagementAlgorithmUri = outKm;
        SecurityTier = securityTier ?? (effectiveConstraints.MinimumRsaKeySizeBits >= 3072 && !effectiveConstraints.IsEcCurveAllowed(XmlEcCurve.NistP256)
            ? XmlAlgorithmSecurityTier.ClassicalStrong
            : XmlAlgorithmSecurityTier.LegacyCompat);
        LifecycleStage = lifecycleStage ?? (SecurityTier == XmlAlgorithmSecurityTier.LegacyCompat ? XmlCryptoLifecycleStage.Deprecated : XmlCryptoLifecycleStage.Active);
        AllowElementReplacement = allowElementReplacement;
        AllowContentReplacement = allowContentReplacement;
        AllowDetachedCipherReference = allowDetachedCipherReference;
    }

    /// <summary>Returns a new <see cref="XmlEncryptionProfile"/> with an attached per-profile <see cref="XmlCryptoProviderSet"/> and optional expanded inbound algorithm URI allowlists.</summary>
    public XmlEncryptionProfile WithCryptoProviders(
        XmlCryptoProviderSet providers,
        IEnumerable<string>? allowedContentEncryptionAlgorithmUris = null,
        IEnumerable<string>? allowedKeyManagementAlgorithmUris = null,
        string? outboundContentEncryptionAlgorithmUri = null,
        string? outboundKeyManagementAlgorithmUri = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        XmlCryptoProviderSet merged = CryptoProviders.Merge(providers);
        string? effectiveOutKm = outboundKeyManagementAlgorithmUri ?? (allowedKeyManagementAlgorithmUris is null ? OutboundKeyManagementAlgorithmUri : null);
        XmlAlgorithmSecurityTier tier = SecurityTier;
        XmlCryptoLifecycleStage stage = LifecycleStage;
        if ((outboundKeyManagementAlgorithmUri is not null || allowedKeyManagementAlgorithmUris is not null) &&
            effectiveOutKm is not null &&
            merged.TryGetDescriptor(effectiveOutKm, out XmlAlgorithmUri kmDesc))
        {
            tier = kmDesc.SecurityTier;
            stage = kmDesc.LifecycleStage;
        }
        return new XmlEncryptionProfile(
            Name,
            _allowedContentEncryptionAlgorithms,
            _allowedKeyManagementAlgorithms,
            MinimumRsaKeySizeBits,
            AllowElementReplacement,
            AllowContentReplacement,
            AllowDetachedCipherReference,
            KeyConstraints,
            merged,
            allowedContentEncryptionAlgorithmUris ?? _allowedContentEncryptionAlgorithmUris,
            allowedKeyManagementAlgorithmUris ?? _allowedKeyManagementAlgorithmUris,
            outboundContentEncryptionAlgorithmUri ?? (allowedContentEncryptionAlgorithmUris is null ? OutboundContentEncryptionAlgorithmUri : null),
            effectiveOutKm,
            tier,
            stage);
    }

    /// <summary>Returns a new <see cref="XmlEncryptionProfile"/> enforcing the specified <see cref="XmlKeyConstraintPolicy"/>.</summary>
    public XmlEncryptionProfile WithKeyConstraints(XmlKeyConstraintPolicy keyConstraints)
    {
        ArgumentNullException.ThrowIfNull(keyConstraints);
        return new XmlEncryptionProfile(
            Name,
            _allowedContentEncryptionAlgorithms,
            _allowedKeyManagementAlgorithms,
            keyConstraints.MinimumRsaKeySizeBits,
            AllowElementReplacement,
            AllowContentReplacement,
            AllowDetachedCipherReference,
            keyConstraints,
            CryptoProviders,
            _allowedContentEncryptionAlgorithmUris,
            _allowedKeyManagementAlgorithmUris,
            OutboundContentEncryptionAlgorithmUri,
            OutboundKeyManagementAlgorithmUri,
            securityTier: null,
            lifecycleStage: null);
    }

    /// <summary>Returns a new <see cref="XmlEncryptionProfile"/> with explicit outbound default algorithm URIs (which must already be in the inbound allowlists).</summary>
    public XmlEncryptionProfile WithOutboundAlgorithms(string contentEncryptionAlgorithmUri, string keyManagementAlgorithmUri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentEncryptionAlgorithmUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyManagementAlgorithmUri);
        return new XmlEncryptionProfile(
            Name,
            _allowedContentEncryptionAlgorithms,
            _allowedKeyManagementAlgorithms,
            MinimumRsaKeySizeBits,
            AllowElementReplacement,
            AllowContentReplacement,
            AllowDetachedCipherReference,
            KeyConstraints,
            CryptoProviders,
            _allowedContentEncryptionAlgorithmUris,
            _allowedKeyManagementAlgorithmUris,
            contentEncryptionAlgorithmUri,
            keyManagementAlgorithmUri,
            SecurityTier,
            LifecycleStage);
    }

    /// <summary>Returns <see langword="true"/> if the content encryption URI is permitted by this profile (built-in or registered provider).</summary>
    public bool IsContentEncryptionAlgorithmUriAllowed(string? uri) =>
        !string.IsNullOrEmpty(uri) && _allowedContentEncryptionAlgorithmUris.Contains(uri, StringComparer.Ordinal);

    /// <summary>Returns <see langword="true"/> if the key management URI is permitted by this profile (built-in or registered provider).</summary>
    public bool IsKeyManagementAlgorithmUriAllowed(string? uri) =>
        !string.IsNullOrEmpty(uri) && _allowedKeyManagementAlgorithmUris.Contains(uri, StringComparer.Ordinal);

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
