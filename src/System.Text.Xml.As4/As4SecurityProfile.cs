using System.Collections.Immutable;
using System.Text.Xml.Cryptography;

namespace System.Text.Xml.As4;

/// <summary>Identifies the EU eDelivery AS4 security profile version.</summary>
public enum As4ProfileVersion
{
    /// <summary>EU eDelivery AS4 1.15 (RSA-SHA256/RSA-PSS, RSA-OAEP-SHA256, AES-128/256-GCM, Exc-C14N 1.0).</summary>
    EDelivery115 = 1,

    /// <summary>EU eDelivery AS4 2.0 (ECDSA/RSA-PSS + ECDH-ES/HKDF/AES-KW/AES-GCM, plus fail-closed Ed25519/X25519 wire URI support).</summary>
    EDelivery20 = 2,
}

/// <summary>
/// Immutable AS4 security profile constraining signature, digest, canonicalization, content encryption,
/// and key management algorithms with permanent fail-closed bans on legacy/weak primitives.
/// </summary>
public sealed class As4SecurityProfile
{
    private readonly ImmutableArray<XmlSignatureAlgorithm> _allowedSigAlgs;
    private readonly ImmutableArray<XmlDigestAlgorithm> _allowedDigestAlgs;
    private readonly ImmutableArray<XmlCanonicalizationAlgorithm> _allowedC14nAlgs;
    private readonly ImmutableArray<XmlContentEncryptionAlgorithm> _allowedEncAlgs;
    private readonly ImmutableArray<XmlKeyManagementAlgorithm> _allowedKeyMgmtAlgs;

    /// <summary>
    /// EU eDelivery AS4 1.15 preset: RSA-SHA256 / RSA-PSS (SHA-256/384/512), SHA-256/384/512 digests,
    /// Exclusive C14N 1.0 without comments, RSA-OAEP-SHA256, AES-128/256-GCM.
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(EDelivery115StrictClassical), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor and AES-128-GCM; migrate to EDelivery115StrictClassical.")]
    public static As4SecurityProfile EDelivery115 { get; } = new(
        name: "edelivery-as4-1.15",
        version: As4ProfileVersion.EDelivery115,
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.RsaSha256,
            XmlSignatureAlgorithm.RsaSha384,
            XmlSignatureAlgorithm.RsaSha512,
            XmlSignatureAlgorithm.RsaPssSha256,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
        ],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256, XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm, XmlContentEncryptionAlgorithm.Aes128Gcm],
        allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256],
        minimumRsaKeySizeBits: 2048);

    /// <summary>
    /// Strict classical EU eDelivery AS4 1.15 preset: RSA >= 3072 (RSA-PSS-SHA384/512, RSA-SHA384/512),
    /// SHA-384/512 digests, Exclusive C14N 1.0 without comments, RSA-OAEP-SHA256, AES-256-GCM.
    /// </summary>
    public static As4SecurityProfile EDelivery115StrictClassical { get; } = new(
        name: "edelivery-as4-1.15-strict-classical",
        version: As4ProfileVersion.EDelivery115,
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
            XmlSignatureAlgorithm.RsaSha384,
            XmlSignatureAlgorithm.RsaSha512,
        ],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256],
        minimumRsaKeySizeBits: 3072,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical);

    /// <summary>
    /// EU eDelivery AS4 2.0 preset: ECDSA-SHA256/384/512, RSA-PSS-SHA256/384/512, plus fail-closed
    /// <see cref="XmlSignatureAlgorithm.Ed25519"/> wire URI support; ECDH-ES+HKDF-SHA256+AES-128/256-KW,
    /// plus fail-closed <see cref="XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap"/> wire URI support;
    /// AES-128/256-GCM; Exclusive C14N 1.0 without comments.
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(EDelivery20StrictClassical), TargetEvictionVersion = "2.0", Reason = "Allows RSA-2048, P-256, and AES-128-GCM; migrate to EDelivery20StrictClassical.")]
    public static As4SecurityProfile EDelivery20 { get; } = new(
        name: "edelivery-as4-2.0",
        version: As4ProfileVersion.EDelivery20,
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.EcdsaSha256,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha512,
            XmlSignatureAlgorithm.RsaPssSha256,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
            XmlSignatureAlgorithm.Ed25519,
        ],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256, XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm, XmlContentEncryptionAlgorithm.Aes128Gcm],
        allowedKeyManagementAlgorithms:
        [
            XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap,
            XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap,
            XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap,
        ],
        minimumRsaKeySizeBits: 2048);

    /// <summary>
    /// Strict classical EU eDelivery AS4 2.0 preset: ECDSA P-384/P-521 (rejecting P-256), RSA-PSS-SHA384/512 (>= 3072),
    /// SHA-384/512 digests, ECDH-ES+HKDF-SHA384/512+AES-256-KW, AES-256-GCM, Exclusive C14N 1.0 without comments.
    /// </summary>
    public static As4SecurityProfile EDelivery20StrictClassical { get; } = new(
        name: "edelivery-as4-2.0-strict-classical",
        version: As4ProfileVersion.EDelivery20,
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha512,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
        ],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm],
        allowedKeyManagementAlgorithms:
        [
            XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap,
            XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap,
        ],
        minimumRsaKeySizeBits: 3072,
        keyConstraints: XmlKeyConstraintPolicy.StrictClassical);

#pragma warning disable STXPQC001
    /// <summary>CNSA 2.0 EU eDelivery AS4 preset (<c>ML-DSA-87</c>, <c>ML-KEM-1024</c>, <c>SHA-384/512</c>, <c>AES-256-GCM</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static As4SecurityProfile Cnsa20 { get; } = new(
        name: "edelivery-as4-cnsa20",
        version: As4ProfileVersion.EDelivery20,
        signatureProfile: EDelivery20StrictClassical.SignatureProfile.WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.Cnsa20),
            allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.MlDsa87],
            outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa87),
        encryptionProfile: XmlEncryptionProfile.DetachedCnsa20V1,
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm]);

    /// <summary>Post-quantum EU eDelivery AS4 preset (<c>ML-DSA-65/87</c>, <c>ML-KEM-768/1024</c>, <c>SHA-384/512</c>, <c>AES-256-GCM</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static As4SecurityProfile PostQuantum { get; } = new(
        name: "edelivery-as4-pq",
        version: As4ProfileVersion.EDelivery20,
        signatureProfile: EDelivery20StrictClassical.SignatureProfile.WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.PostQuantumDefault),
            allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.MlDsa65, XmlSecurityAlgorithmUris.MlDsa87],
            outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa65),
        encryptionProfile: XmlEncryptionProfile.DetachedPostQuantumV1,
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm]);

    /// <summary>Transition EU eDelivery AS4 preset: outbound <c>ML-DSA-87</c>/<c>ML-KEM-1024</c>; inbound PQ or strict classical.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static As4SecurityProfile TransitionPostQuantumStrictClassical { get; } = new(
        name: "edelivery-as4-transition-pq-strict-classical",
        version: As4ProfileVersion.EDelivery20,
        signatureProfile: EDelivery20StrictClassical.SignatureProfile.WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.PostQuantumDefault),
            allowedSignatureAlgorithmUris:
            [
                XmlSecurityAlgorithmUris.MlDsa87,
                XmlSecurityAlgorithmUris.MlDsa65,
                XmlSecurityAlgorithmUris.EcdsaSha384,
                XmlSecurityAlgorithmUris.EcdsaSha512,
                XmlSecurityAlgorithmUris.RsaPssSha384,
                XmlSecurityAlgorithmUris.RsaPssSha512,
            ],
            outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa87),
        encryptionProfile: EDelivery20StrictClassical.EncryptionProfile.WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithKeyManagementProvider(XmlMlKemKeyManagementProvider.PostQuantumDefault),
            allowedKeyManagementAlgorithmUris:
            [
                XmlSecurityAlgorithmUris.MlKem1024,
                XmlSecurityAlgorithmUris.MlKem768,
                XmlSecurityAlgorithmUris.EcdhEs,
                XmlSecurityAlgorithmUris.RsaOaep11,
            ],
            outboundKeyManagementAlgorithmUri: XmlSecurityAlgorithmUris.MlKem1024),
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm]);
#pragma warning restore STXPQC001

    /// <summary>
    /// EU eDelivery AS4 2.0 strict Ed25519 + X25519 + HKDF-SHA256 + kw-aes128 + aes128-gcm preset.
    /// Fails closed with <see cref="As4FailureKind.UnsupportedProvider"/> unless caller supplies
    /// <see cref="IXmlCustomSignatureProvider"/> and <see cref="IXmlKeyAgreementProvider"/>.
    /// </summary>
    public static As4SecurityProfile EDelivery20Curve25519 { get; } = new(
        name: "edelivery-as4-2.0-curve25519",
        version: As4ProfileVersion.EDelivery20,
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.Ed25519],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes128Gcm],
        allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap],
        minimumRsaKeySizeBits: 2048);

    /// <summary>Gets the profile identifier.</summary>
    public string Name { get; }

    /// <summary>Gets the EU eDelivery AS4 profile version.</summary>
    public As4ProfileVersion Version { get; }

    /// <summary>Gets the allowlisted signature algorithms.</summary>
    public IReadOnlyList<XmlSignatureAlgorithm> AllowedSignatureAlgorithms => _allowedSigAlgs;

    /// <summary>Gets the allowlisted digest algorithms.</summary>
    public IReadOnlyList<XmlDigestAlgorithm> AllowedDigestAlgorithms => _allowedDigestAlgs;

    /// <summary>Gets the allowlisted canonicalization algorithms.</summary>
    public IReadOnlyList<XmlCanonicalizationAlgorithm> AllowedCanonicalizationAlgorithms => _allowedC14nAlgs;

    /// <summary>Gets the allowlisted authenticated content encryption algorithms.</summary>
    public IReadOnlyList<XmlContentEncryptionAlgorithm> AllowedContentEncryptionAlgorithms => _allowedEncAlgs;

    /// <summary>Gets the allowlisted key management algorithms.</summary>
    public IReadOnlyList<XmlKeyManagementAlgorithm> AllowedKeyManagementAlgorithms => _allowedKeyMgmtAlgs;

    /// <summary>Gets the minimum permitted RSA key size in bits (at least 2048).</summary>
    public int MinimumRsaKeySizeBits { get; }

    /// <summary>Gets the immutable key-strength constraint policy enforced by this AS4 profile.</summary>
    public XmlKeyConstraintPolicy KeyConstraints { get; }

    /// <summary>Gets the underlying <see cref="XmlSignatureProfile"/> configured for WS-Security <c>wsu:Id</c> and SwA <c>cid:</c> multi-reference signing.</summary>
    public XmlSignatureProfile SignatureProfile { get; }

    /// <summary>Gets the underlying <see cref="XmlEncryptionProfile"/> configured for detached SwA <c>xenc:CipherReference</c> attachment encryption.</summary>
    public XmlEncryptionProfile EncryptionProfile { get; }

    /// <summary>Initializes an immutable <see cref="As4SecurityProfile"/>.</summary>
    public As4SecurityProfile(
        string name,
        As4ProfileVersion version,
        IEnumerable<XmlSignatureAlgorithm> allowedSignatureAlgorithms,
        IEnumerable<XmlDigestAlgorithm> allowedDigestAlgorithms,
        IEnumerable<XmlCanonicalizationAlgorithm> allowedCanonicalizationAlgorithms,
        IEnumerable<XmlContentEncryptionAlgorithm> allowedContentEncryptionAlgorithms,
        IEnumerable<XmlKeyManagementAlgorithm> allowedKeyManagementAlgorithms,
        int minimumRsaKeySizeBits = 2048)
        : this(
            name,
            version,
            allowedSignatureAlgorithms,
            allowedDigestAlgorithms,
            allowedCanonicalizationAlgorithms,
            allowedContentEncryptionAlgorithms,
            allowedKeyManagementAlgorithms,
            minimumRsaKeySizeBits,
            keyConstraints: null)
    {
    }

    /// <summary>Initializes an immutable <see cref="As4SecurityProfile"/> with an explicit <see cref="XmlKeyConstraintPolicy"/>.</summary>
    public As4SecurityProfile(
        string name,
        As4ProfileVersion version,
        IEnumerable<XmlSignatureAlgorithm> allowedSignatureAlgorithms,
        IEnumerable<XmlDigestAlgorithm> allowedDigestAlgorithms,
        IEnumerable<XmlCanonicalizationAlgorithm> allowedCanonicalizationAlgorithms,
        IEnumerable<XmlContentEncryptionAlgorithm> allowedContentEncryptionAlgorithms,
        IEnumerable<XmlKeyManagementAlgorithm> allowedKeyManagementAlgorithms,
        int minimumRsaKeySizeBits,
        XmlKeyConstraintPolicy? keyConstraints)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Enum.IsDefined(version))
            throw new ArgumentOutOfRangeException(nameof(version));
        ArgumentNullException.ThrowIfNull(allowedSignatureAlgorithms);
        ArgumentNullException.ThrowIfNull(allowedDigestAlgorithms);
        ArgumentNullException.ThrowIfNull(allowedCanonicalizationAlgorithms);
        ArgumentNullException.ThrowIfNull(allowedContentEncryptionAlgorithms);
        ArgumentNullException.ThrowIfNull(allowedKeyManagementAlgorithms);
        if (minimumRsaKeySizeBits < 2048)
            throw new ArgumentOutOfRangeException(nameof(minimumRsaKeySizeBits), "Minimum RSA key size must be at least 2048 bits.");

        _allowedSigAlgs = [.. allowedSignatureAlgorithms];
        _allowedDigestAlgs = [.. allowedDigestAlgorithms];
        _allowedC14nAlgs = [.. allowedCanonicalizationAlgorithms];
        _allowedEncAlgs = [.. allowedContentEncryptionAlgorithms];
        _allowedKeyMgmtAlgs = [.. allowedKeyManagementAlgorithms];

        if (_allowedSigAlgs.IsEmpty || _allowedDigestAlgs.IsEmpty || _allowedC14nAlgs.IsEmpty ||
            _allowedEncAlgs.IsEmpty || _allowedKeyMgmtAlgs.IsEmpty)
        {
            throw new ArgumentException("Security profile algorithm allowlists cannot be empty.", nameof(allowedSignatureAlgorithms));
        }

        XmlKeyConstraintPolicy effectiveConstraints = keyConstraints ?? new XmlKeyConstraintPolicy(minimumRsaKeySizeBits, XmlKeyConstraintPolicy.Default.AllowedEcCurves);
        Name = name;
        Version = version;
        KeyConstraints = effectiveConstraints;
        MinimumRsaKeySizeBits = effectiveConstraints.MinimumRsaKeySizeBits;

        SignatureProfile = new XmlSignatureProfile(
            name: name + "/sig",
            allowedSignatureAlgorithms: _allowedSigAlgs,
            allowedDigestAlgorithms: _allowedDigestAlgs,
            allowedCanonicalizationAlgorithms: _allowedC14nAlgs,
            requiredTransforms: [],
            idAttributeRule: XmlIdAttributeRule.WsuId,
            minimumRsaKeySizeBits: effectiveConstraints.MinimumRsaKeySizeBits,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: true,
            allowContentIdReferences: true)
            .WithKeyConstraints(effectiveConstraints);

        EncryptionProfile = new XmlEncryptionProfile(
            name: name + "/enc",
            allowedContentEncryptionAlgorithms: _allowedEncAlgs,
            allowedKeyManagementAlgorithms: _allowedKeyMgmtAlgs,
            minimumRsaKeySizeBits: effectiveConstraints.MinimumRsaKeySizeBits,
            allowElementReplacement: false,
            allowContentReplacement: false,
            allowDetachedCipherReference: true)
            .WithKeyConstraints(effectiveConstraints);
    }

    private As4SecurityProfile(
        string name,
        As4ProfileVersion version,
        XmlSignatureProfile signatureProfile,
        XmlEncryptionProfile encryptionProfile,
        IEnumerable<XmlDigestAlgorithm> allowedDigestAlgorithms,
        IEnumerable<XmlCanonicalizationAlgorithm> allowedCanonicalizationAlgorithms,
        IEnumerable<XmlContentEncryptionAlgorithm> allowedContentEncryptionAlgorithms)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(signatureProfile);
        ArgumentNullException.ThrowIfNull(encryptionProfile);
        Name = name;
        Version = version;
        KeyConstraints = signatureProfile.KeyConstraints;
        MinimumRsaKeySizeBits = signatureProfile.MinimumRsaKeySizeBits;
        _allowedSigAlgs = [.. signatureProfile.AllowedSignatureAlgorithms];
        _allowedDigestAlgs = [.. allowedDigestAlgorithms];
        _allowedC14nAlgs = [.. allowedCanonicalizationAlgorithms];
        _allowedEncAlgs = [.. allowedContentEncryptionAlgorithms];
        _allowedKeyMgmtAlgs = [.. encryptionProfile.AllowedKeyManagementAlgorithms];
        SignatureProfile = signatureProfile;
        EncryptionProfile = encryptionProfile;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="algorithm"/> is allowed by this profile.</summary>
    public bool Allows(XmlSignatureAlgorithm algorithm) => _allowedSigAlgs.Contains(algorithm);

    /// <summary>Returns <see langword="true"/> when <paramref name="algorithm"/> is allowed by this profile.</summary>
    public bool Allows(XmlDigestAlgorithm algorithm) => _allowedDigestAlgs.Contains(algorithm);

    /// <summary>Returns <see langword="true"/> when <paramref name="algorithm"/> is allowed by this profile.</summary>
    public bool Allows(XmlCanonicalizationAlgorithm algorithm) => _allowedC14nAlgs.Contains(algorithm);

    /// <summary>Returns <see langword="true"/> when <paramref name="algorithm"/> is allowed by this profile.</summary>
    public bool Allows(XmlContentEncryptionAlgorithm algorithm) => _allowedEncAlgs.Contains(algorithm);

    /// <summary>Returns <see langword="true"/> when <paramref name="algorithm"/> is allowed by this profile.</summary>
    public bool Allows(XmlKeyManagementAlgorithm algorithm) => _allowedKeyMgmtAlgs.Contains(algorithm);

    /// <summary>Returns <see langword="true"/> when the supplied URI represents a permanently banned legacy algorithm or transform.</summary>
    public static bool IsPermanentlyBannedUri(string? uri)
    {
        if (string.IsNullOrEmpty(uri))
            return false;

        return uri.Contains("sha1", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("sha-1", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("md5", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("cbc", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("rsa-1_5", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("rsa-oaep-mgf1p", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri, "http://www.w3.org/TR/1999/REC-xpath-19991116", StringComparison.Ordinal)
            || string.Equals(uri, "http://www.w3.org/TR/1999/REC-xslt-19991116", StringComparison.Ordinal)
            || string.Equals(uri, "http://www.w3.org/2002/06/xmldsig-filter2", StringComparison.Ordinal)
            || string.Equals(uri, "http://www.w3.org/2000/09/xmldsig#rsa-sha1", StringComparison.Ordinal)
            || string.Equals(uri, "http://www.w3.org/2000/09/xmldsig#dsa-sha1", StringComparison.Ordinal)
            || string.Equals(uri, "http://www.w3.org/2000/09/xmldsig#sha1", StringComparison.Ordinal);
    }

    internal static As4Exception MapSecurityException(XmlSecurityException ex)
    {
        As4FailureKind kind = ex.FailureKind switch
        {
            XmlSecurityFailureKind.UnsupportedProvider => As4FailureKind.UnsupportedProvider,
            XmlSecurityFailureKind.UnsupportedAlgorithm => As4FailureKind.AlgorithmNotAllowed,
            XmlSecurityFailureKind.LimitExceeded or XmlSecurityFailureKind.ConcurrencyLimitExceeded => As4FailureKind.LimitExceeded,
            XmlSecurityFailureKind.AmbiguousTarget => As4FailureKind.DuplicateElement,
            XmlSecurityFailureKind.UntrustedSigner => As4FailureKind.SignatureFailed,
            XmlSecurityFailureKind.AuthenticationFailed => ex.FailureCode.Contains("DECRYPT", StringComparison.Ordinal)
                ? As4FailureKind.DecryptionFailed
                : As4FailureKind.SignatureFailed,
            XmlSecurityFailureKind.ProfileMismatch => As4FailureKind.AlgorithmNotAllowed,
            _ => As4FailureKind.InvalidMessage,
        };
        return As4Exception.Create(kind, ex.FailureCode, ex);
    }
}
