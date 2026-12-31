using System.Collections.Immutable;
using System.Globalization;
using CoreXml.Cryptography;

namespace CoreXml.As4;

/// <summary>OASIS ebMS 3.0 / AS4 Message Exchange Patterns (MEPs).</summary>
public enum As4Mep
{
    /// <summary>One-Way Push (<c>http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/oneWay</c> + Push).</summary>
    OneWayPush = 1,

    /// <summary>One-Way Pull (<c>http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/oneWay</c> + Pull).</summary>
    OneWayPull = 2,

    /// <summary>Two-Way Synchronous Push-and-Push.</summary>
    TwoWaySync = 3,

    /// <summary>Two-Way Asynchronous Push-and-Push.</summary>
    TwoWayAsync = 4,
}

/// <summary>Resource, MIME, compression, and replay bounds enforced during AS4 processing.</summary>
public sealed class As4Limits
{
    private const int MaxAllowedXmlDepth = 1024;
    private const int MaxAllowedCandidateVerificationAttempts = 256;

    private readonly int _maxXmlDepth = 32;
    private readonly int _maxCandidateVerificationAttempts = 16;

    /// <summary>Gets a default <see cref="As4Limits"/> instance.</summary>
    public static As4Limits Default { get; } = new();

    /// <summary>Gets or initializes the maximum SOAP 1.2 envelope size in bytes. Defaults to 4 MiB.</summary>
    public int MaxEnvelopeBytes { get; init; } = 4 * 1024 * 1024;

    /// <summary>Gets or initializes the maximum raw (wire) size of any single attachment MIME part in bytes. Defaults to 64 MiB.</summary>
    public long MaxAttachmentBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>Gets or initializes the maximum aggregate wire size across all attachment MIME parts. Defaults to 256 MiB.</summary>
    public long MaxTotalAttachmentBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>Gets or initializes the maximum number of attachment MIME parts (excluding the SOAP root part). Defaults to 64.</summary>
    public int MaxAttachments { get; init; } = 64;

    /// <summary>Gets or initializes the maximum raw MIME header block size in bytes per part. Defaults to 16 KiB.</summary>
    public int MaxHeaderBytes { get; init; } = 16 * 1024;

    /// <summary>Gets or initializes the maximum decompressed size in bytes of any GZip-compressed attachment. Defaults to 64 MiB.</summary>
    public long MaxUncompressedBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>Gets or initializes the maximum permitted GZip decompression ratio (<c>uncompressed / compressed</c>). Defaults to 100.0.</summary>
    public double MaxCompressionRatio { get; init; } = 100.0;

    /// <summary>Gets or initializes the in-memory threshold in bytes before an attachment spills to an ephemeral AES-256-GCM encrypted temp file (<c>0600</c> on Unix). Defaults to 1 MiB.</summary>
    public int InMemoryThresholdBytes { get; init; } = 1024 * 1024;

    /// <summary>
    /// Gets or initializes an optional private directory for encrypted temporary payload spill files.
    /// Defaults to <see cref="Path.GetTempPath"/> when <see langword="null"/> or whitespace.
    /// </summary>
    /// <remarks>
    /// On Windows Services or IIS, set an explicit ACL-restricted directory because <see cref="Path.GetTempPath"/>
    /// may resolve to a shared temporary directory.
    /// </remarks>
    public string? StagingDirectory { get; init; }

    /// <summary>Gets or initializes the maximum XML element nesting depth for SOAP and ebMS headers (default 32, range 1..1024).</summary>
    public int MaxXmlDepth
    {
        get => _maxXmlDepth;
        init
        {
            if (value < 1 || value > MaxAllowedXmlDepth)
                throw new ArgumentOutOfRangeException(nameof(value), string.Create(CultureInfo.InvariantCulture, $"MaxXmlDepth must be between 1 and {MaxAllowedXmlDepth}."));
            _maxXmlDepth = value;
        }
    }

    /// <summary>Gets or initializes the maximum permitted candidate public-key signature verification attempts (default 16, range 1..256).</summary>
    public int MaxCandidateVerificationAttempts
    {
        get => _maxCandidateVerificationAttempts;
        init
        {
            if (value < 1 || value > MaxAllowedCandidateVerificationAttempts)
                throw new ArgumentOutOfRangeException(nameof(value), string.Create(CultureInfo.InvariantCulture, $"MaxCandidateVerificationAttempts must be between 1 and {MaxAllowedCandidateVerificationAttempts}."));
            _maxCandidateVerificationAttempts = value;
        }
    }

    /// <summary>Gets or initializes the maximum attributes permitted per XML element. Defaults to 32.</summary>
    public int MaxXmlAttributes { get; init; } = 32;

    /// <summary>Gets or initializes the maximum XML reference/input bytes passed to cryptographic preflight. Defaults to 16 MiB.</summary>
    public int MaxCryptoInputBytes { get; init; } = 64 * 1024 * 1024;

    /// <summary>Validates all configured limits are positive and coherent.</summary>
    internal void Validate()
    {
        if (MaxEnvelopeBytes <= 0)
            throw new InvalidOperationException("MaxEnvelopeBytes must be positive.");
        if (MaxAttachmentBytes <= 0)
            throw new InvalidOperationException("MaxAttachmentBytes must be positive.");
        if (MaxTotalAttachmentBytes <= 0)
            throw new InvalidOperationException("MaxTotalAttachmentBytes must be positive.");
        if (MaxAttachments <= 0)
            throw new InvalidOperationException("MaxAttachments must be positive.");
        if (MaxHeaderBytes <= 0)
            throw new InvalidOperationException("MaxHeaderBytes must be positive.");
        if (MaxUncompressedBytes <= 0)
            throw new InvalidOperationException("MaxUncompressedBytes must be positive.");
        if (double.IsNaN(MaxCompressionRatio) || double.IsInfinity(MaxCompressionRatio) || MaxCompressionRatio <= 0.0)
            throw new InvalidOperationException("MaxCompressionRatio must be a finite positive value.");
        if (InMemoryThresholdBytes < 0)
            throw new InvalidOperationException("InMemoryThresholdBytes cannot be negative.");
        if (MaxXmlDepth <= 0 || MaxXmlDepth > MaxAllowedXmlDepth)
            throw new InvalidOperationException("MaxXmlDepth must be between 1 and 1024.");
        if (MaxCandidateVerificationAttempts <= 0 || MaxCandidateVerificationAttempts > MaxAllowedCandidateVerificationAttempts)
            throw new InvalidOperationException("MaxCandidateVerificationAttempts must be between 1 and 256.");
        if (MaxXmlAttributes <= 0)
            throw new InvalidOperationException("MaxXmlAttributes must be positive.");
        if (MaxCryptoInputBytes <= 0)
            throw new InvalidOperationException("MaxCryptoInputBytes must be positive.");
    }

    internal XmlSecurityLimits ToXmlSecurityLimits() => new()
    {
        MaxInputBytes = MaxCryptoInputBytes,
        MaxDepth = MaxXmlDepth,
        MaxAttributesPerElement = MaxXmlAttributes,
        MaxReferences = (int)Math.Min(int.MaxValue, Math.Max(16L, MaxAttachments + 4L)),
        MaxEncryptedNodes = (int)Math.Min(int.MaxValue, Math.Max(16L, MaxAttachments + 2L)),
        MaxExpandedCanonicalBytes = (int)Math.Min(int.MaxValue, Math.Max(MaxEnvelopeBytes * 2L, 1024L * 1024L)),
        MaxCandidateVerificationAttempts = MaxCandidateVerificationAttempts,
    };
}

/// <summary>
/// Immutable OASIS ebMS 3.0 / AS4 Processing Mode (P-Mode) binding MEP, security profile, algorithms,
/// compression rules, receipt policy, and resource limits.
/// </summary>
public sealed class As4PMode
{
    private readonly ImmutableArray<string> _allowedCompressionTypes;

    /// <summary>Gets the P-Mode identifier.</summary>
    public string Id { get; }

    /// <summary>Gets the message exchange pattern.</summary>
    public As4Mep Mep { get; }

    /// <summary>Gets the immutable security profile constraining allowed algorithms.</summary>
    public As4SecurityProfile SecurityProfile { get; }

    /// <summary>Gets the signature algorithm emitted on send.</summary>
    public XmlSignatureAlgorithm SignatureAlgorithm { get; }

    /// <summary>Gets the digest algorithm emitted on send.</summary>
    public XmlDigestAlgorithm DigestAlgorithm { get; }

    /// <summary>Gets the canonicalization algorithm emitted on send.</summary>
    public XmlCanonicalizationAlgorithm CanonicalizationAlgorithm { get; }

    /// <summary>Gets the authenticated content encryption algorithm emitted on send.</summary>
    public XmlContentEncryptionAlgorithm ContentEncryptionAlgorithm { get; }

    /// <summary>Gets the key management algorithm emitted on send.</summary>
    public XmlKeyManagementAlgorithm KeyManagementAlgorithm { get; }

    /// <summary>Gets whether WS-Security signing is required. Defaults to <see langword="true"/>.</summary>
    public bool RequireSignature { get; init; } = true;

    /// <summary>Gets whether SwA attachment encryption is required when attachments are present. Defaults to <see langword="true"/>.</summary>
    public bool RequireEncryption { get; init; } = true;

    /// <summary>Gets whether <c>wsu:Timestamp</c> is required. Defaults to <see langword="true"/>.</summary>
    public bool RequireTimestamp { get; init; } = true;

    /// <summary>Gets whether an AS4 NRR receipt is expected for user messages. Defaults to <see langword="true"/>.</summary>
    public bool RequireReceipt { get; init; } = true;

    /// <summary>Gets whether generated receipts must be signed. Defaults to <see langword="true"/>.</summary>
    public bool RequireSignedReceipt { get; init; } = true;

    /// <summary>Gets whether GZip compression is enabled by default for outgoing attachments. Defaults to <see langword="false"/>.</summary>
    public bool CompressionEnabled { get; init; }

    /// <summary>Gets the allowlisted AS4 <c>CompressionType</c> media types. Defaults to <c>["application/gzip"]</c>.</summary>
    public IReadOnlyList<string> AllowedCompressionTypes => _allowedCompressionTypes;

    /// <summary>Gets the maximum allowed clock skew when validating <c>wsu:Timestamp</c>. Defaults to 5 minutes.</summary>
    public TimeSpan MaxTimestampSkew { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Gets the maximum allowed age (<c>now - Created</c>) of an incoming message. Defaults to 5 minutes.</summary>
    public TimeSpan MaxMessageAge { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Gets the default Message Partition Channel (MPC), if any.</summary>
    public string? Mpc { get; init; }

    /// <summary>Gets an optional expected <c>AgreementRef</c> value enforced on receive.</summary>
    public string? ExpectedAgreementRef { get; init; }

    /// <summary>Gets an optional expected <c>Service</c> value enforced on receive.</summary>
    public string? ExpectedService { get; init; }

    /// <summary>Gets an optional expected <c>Action</c> value enforced on receive.</summary>
    public string? ExpectedAction { get; init; }

    /// <summary>Gets an optional expected sender <c>PartyId</c> enforced on receive.</summary>
    public string? ExpectedFromPartyId { get; init; }

    /// <summary>Gets an optional expected receiver <c>PartyId</c> enforced on receive.</summary>
    public string? ExpectedToPartyId { get; init; }

    /// <summary>Gets an optional expected sender <c>Role</c> enforced on receive.</summary>
    public string? ExpectedFromRole { get; init; }

    /// <summary>Gets an optional expected receiver <c>Role</c> enforced on receive.</summary>
    public string? ExpectedToRole { get; init; }

    /// <summary>Gets the resource, MIME, compression, and disk-spill limits.</summary>
    public As4Limits Limits { get; init; } = As4Limits.Default;

    /// <summary>Initializes an immutable <see cref="As4PMode"/> and validates that all selected algorithms belong to <paramref name="securityProfile"/>.</summary>
    public As4PMode(
        string id,
        As4Mep mep,
        As4SecurityProfile securityProfile,
        XmlSignatureAlgorithm? signatureAlgorithm = null,
        XmlDigestAlgorithm? digestAlgorithm = null,
        XmlCanonicalizationAlgorithm? canonicalizationAlgorithm = null,
        XmlContentEncryptionAlgorithm? contentEncryptionAlgorithm = null,
        XmlKeyManagementAlgorithm? keyManagementAlgorithm = null,
        IEnumerable<string>? allowedCompressionTypes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!Enum.IsDefined(mep))
            throw new ArgumentOutOfRangeException(nameof(mep));
        ArgumentNullException.ThrowIfNull(securityProfile);

        Id = id;
        Mep = mep;
        SecurityProfile = securityProfile;
        SignatureAlgorithm = signatureAlgorithm ?? (securityProfile.AllowedSignatureAlgorithms.Count > 0 ? securityProfile.AllowedSignatureAlgorithms[0] : XmlSignatureAlgorithm.RsaPssSha384);
        DigestAlgorithm = digestAlgorithm ?? securityProfile.AllowedDigestAlgorithms[0];
        CanonicalizationAlgorithm = canonicalizationAlgorithm ?? securityProfile.AllowedCanonicalizationAlgorithms[0];
        ContentEncryptionAlgorithm = contentEncryptionAlgorithm ?? securityProfile.AllowedContentEncryptionAlgorithms[0];
        KeyManagementAlgorithm = keyManagementAlgorithm ?? (securityProfile.AllowedKeyManagementAlgorithms.Count > 0 ? securityProfile.AllowedKeyManagementAlgorithms[0] : XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap);

        if (securityProfile.AllowedSignatureAlgorithms.Count > 0 && !securityProfile.Allows(SignatureAlgorithm))
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_PMODE_SIG_ALG_DISALLOWED");
        if (!securityProfile.Allows(DigestAlgorithm))
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_PMODE_DIGEST_ALG_DISALLOWED");
        if (!securityProfile.Allows(CanonicalizationAlgorithm))
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_PMODE_C14N_ALG_DISALLOWED");
        if (!securityProfile.Allows(ContentEncryptionAlgorithm))
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_PMODE_ENC_ALG_DISALLOWED");
        if (securityProfile.AllowedKeyManagementAlgorithms.Count > 0 && !securityProfile.Allows(KeyManagementAlgorithm))
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_PMODE_KEY_MGMT_ALG_DISALLOWED");

        _allowedCompressionTypes = allowedCompressionTypes is null
            ? [As4Namespaces.ApplicationGzip]
            : [.. allowedCompressionTypes];
    }

    /// <summary>Creates a default EU eDelivery AS4 1.15 P-Mode for the specified MEP.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(CreateEDelivery115StrictClassical), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor and AES-128-GCM; migrate to CreateEDelivery115StrictClassical.")]
    public static As4PMode CreateEDelivery115(string id = "edelivery-1.15-default", As4Mep mep = As4Mep.OneWayPush, bool compressionEnabled = false, As4Limits? limits = null) =>
        new(
            id,
            mep,
            As4SecurityProfile.EDelivery115,
            XmlSignatureAlgorithm.RsaSha256,
            XmlDigestAlgorithm.Sha256,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes256Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            CompressionEnabled = compressionEnabled,
            Limits = limits ?? As4Limits.Default,
        };

    /// <summary>Creates a default EU eDelivery AS4 2.0 P-Mode (ECDSA-SHA256 + ECDH-ES/HKDF-SHA256/AES-256-KW/AES-256-GCM).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(CreateEDelivery20StrictClassical), TargetEvictionVersion = "2.0", Reason = "Allows RSA-2048, P-256, and AES-128-GCM; migrate to CreateEDelivery20StrictClassical.")]
    public static As4PMode CreateEDelivery20(string id = "edelivery-2.0-default", As4Mep mep = As4Mep.OneWayPush, bool compressionEnabled = false, As4Limits? limits = null) =>
        new(
            id,
            mep,
            As4SecurityProfile.EDelivery20,
            XmlSignatureAlgorithm.EcdsaSha256,
            XmlDigestAlgorithm.Sha256,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes256Gcm,
            XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap)
        {
            CompressionEnabled = compressionEnabled,
            Limits = limits ?? As4Limits.Default,
        };

    /// <summary>Creates a strict classical EU eDelivery AS4 1.15 P-Mode (RSA-PSS-SHA384 >= 3072, SHA-384, AES-256-GCM).</summary>
    public static As4PMode CreateEDelivery115StrictClassical(string id = "edelivery-1.15-strict-classical", As4Mep mep = As4Mep.OneWayPush, bool compressionEnabled = false, As4Limits? limits = null) =>
        new(
            id,
            mep,
            As4SecurityProfile.EDelivery115StrictClassical,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlDigestAlgorithm.Sha384,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes256Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            CompressionEnabled = compressionEnabled,
            Limits = limits ?? As4Limits.Default,
        };

    /// <summary>Creates a strict classical EU eDelivery AS4 2.0 P-Mode (ECDSA-SHA384 P-384, SHA-384, ECDH-ES/HKDF-SHA384/AES-256-KW/AES-256-GCM).</summary>
    public static As4PMode CreateEDelivery20StrictClassical(string id = "edelivery-2.0-strict-classical", As4Mep mep = As4Mep.OneWayPush, bool compressionEnabled = false, As4Limits? limits = null) =>
        new(
            id,
            mep,
            As4SecurityProfile.EDelivery20StrictClassical,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlDigestAlgorithm.Sha384,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes256Gcm,
            XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap)
        {
            CompressionEnabled = compressionEnabled,
            Limits = limits ?? As4Limits.Default,
        };

#pragma warning disable CXMLPQC001
    /// <summary>Creates a CNSA 2.0 EU eDelivery AS4 P-Mode (<c>ML-DSA-87</c>, <c>ML-KEM-1024</c>, <c>SHA-384</c>, <c>AES-256-GCM</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static As4PMode CreateCnsa20(string id = "edelivery-cnsa20", As4Mep mep = As4Mep.OneWayPush, bool compressionEnabled = false, As4Limits? limits = null) =>
        new(
            id,
            mep,
            As4SecurityProfile.Cnsa20,
            signatureAlgorithm: null,
            digestAlgorithm: XmlDigestAlgorithm.Sha384,
            canonicalizationAlgorithm: XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            contentEncryptionAlgorithm: XmlContentEncryptionAlgorithm.Aes256Gcm,
            keyManagementAlgorithm: null)
        {
            CompressionEnabled = compressionEnabled,
            Limits = limits ?? As4Limits.Default,
        };
#pragma warning restore CXMLPQC001

    internal void ValidateRuntimeLimits()
    {
        Limits.Validate();
        if (MaxTimestampSkew < TimeSpan.Zero)
            throw new InvalidOperationException("MaxTimestampSkew cannot be negative.");
        if (MaxMessageAge <= TimeSpan.Zero)
            throw new InvalidOperationException("MaxMessageAge must be positive.");
    }

    internal bool IsCompressionTypeAllowed(string compressionType)
    {
        for (int i = 0; i < _allowedCompressionTypes.Length; i++)
        {
            if (string.Equals(_allowedCompressionTypes[i], compressionType, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
