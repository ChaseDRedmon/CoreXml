using System.Buffers;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Xml.Cryptography;

namespace System.Text.Xml.CoreWCF.Security;

/// <summary>
/// Explicitly distinguishes the two SOAP attachment security models qualified in P16.9 (#689):
/// OASIS WS-Security SwA Profile 1.1.1 (content-only vs. complete with canonicalized MIME headers)
/// and binary-optimized W3C MTOM/XOP (<c>xop:Include href="cid:..."</c>) under an explicit peer agreement.
/// </summary>
public enum SoapAttachmentSecurityModel
{
    /// <summary>
    /// OASIS WS-Security SwA Profile 1.1.1 Attachment-Content-Only:
    /// signs decoded attachment content octets via <c>cid:</c> (and encrypts content octets directly when encrypted).
    /// </summary>
    SwaContentOnly = 1,

    /// <summary>
    /// OASIS WS-Security SwA Profile 1.1.1 Attachment-Complete:
    /// signs canonicalized protected MIME headers + decoded content octets via <c>cid:</c>
    /// (and encrypts protected headers + content together when encrypted).
    /// </summary>
    SwaComplete = 2,

    /// <summary>
    /// W3C MTOM/XOP binary-optimized explicit peer agreement (e.g., IHE ITI-43 / ITI-80):
    /// signs <c>s:Body</c> containing <c>xop:Include href="cid:..."</c> and hashes each attachment's
    /// raw binary octets directly via <c>cid:</c> with zero XOP-to-Base64 string round-trip.
    /// </summary>
    MtomXopBinaryOptimized = 3,
}

/// <summary>Supported MIME <c>Content-Transfer-Encoding</c> modes for SOAP attachment parts.</summary>
public enum SoapAttachmentTransferEncoding
{
    /// <summary>Raw binary octets (<c>binary</c>).</summary>
    Binary = 1,

    /// <summary>8-bit text/XML octets (<c>8bit</c>).</summary>
    EightBit = 2,

    /// <summary>7-bit ASCII octets (<c>7bit</c>).</summary>
    SevenBit = 3,

    /// <summary>RFC 2045 Base64-encoded attachment part (<c>base64</c>), decoded incrementally on receive.</summary>
    Base64 = 4,
}

/// <summary>
/// Strict resource, memory, and temporary staging budgets for multipart SOAP attachment processing.
/// Bounds part count, MIME headers, per-part decoded bytes, aggregate bytes, retained managed memory,
/// and disk staging, with guaranteed zeroing and cleanup on completion, failure, or cancellation.
/// </summary>
public sealed class SoapAttachmentLimits
{
    /// <summary>Gets the default conservative attachment resource limits.</summary>
    public static SoapAttachmentLimits Default { get; } = new();

    /// <summary>Gets or initializes the maximum number of MIME parts including the SOAP root part (default: 16).</summary>
    public int MaxParts { get; init; } = 16;

    /// <summary>Gets or initializes the maximum MIME header bytes permitted per part (default: 8 KiB).</summary>
    public int MaxHeaderBytesPerPart { get; init; } = 8 * 1024;

    /// <summary>Gets or initializes the maximum MIME headers permitted per part (default: 32).</summary>
    public int MaxHeadersPerPart { get; init; } = 32;

    /// <summary>Gets or initializes the maximum decoded payload bytes per attachment part (default: 16 MiB).</summary>
    public long MaxDecodedBytesPerPart { get; init; } = 16L * 1024 * 1024;

    /// <summary>Gets or initializes the maximum aggregate decoded bytes across all parts in one message (default: 32 MiB).</summary>
    public long MaxAggregateDecodedBytes { get; init; } = 32L * 1024 * 1024;

    /// <summary>
    /// Gets or initializes the per-part threshold above which a staged part spills from managed memory to a
    /// temporary file on disk (default: 256 KiB).
    /// </summary>
    public int MaxInMemoryPartBytes { get; init; } = 256 * 1024;

    /// <summary>Gets or initializes the maximum total managed bytes retained in memory across all staged parts of a message (default: 4 MiB).</summary>
    public long MaxRetainedMemoryBytes { get; init; } = 4L * 1024 * 1024;

    /// <summary>Gets or initializes the maximum total temporary disk staging bytes allowed for a message (default: 32 MiB).</summary>
    public long MaxTotalStagingBytes { get; init; } = 32L * 1024 * 1024;

    /// <summary>Gets or initializes an optional directory for temporary attachment staging files (defaults to <see cref="Path.GetTempPath"/>).</summary>
    public string? StagingDirectory { get; init; }

    /// <summary>Gets or initializes the underlying XML security limits for the SOAP 1.2 root envelope.</summary>
    public XmlSecurityLimits XmlLimits { get; init; } = XmlSecurityLimits.Default;

    internal void Validate(string paramName)
    {
        if (MaxParts < 2 || MaxParts > 1024)
            throw new ArgumentOutOfRangeException(paramName, "MaxParts must be between 2 and 1024.");
        if (MaxHeaderBytesPerPart < 256 || MaxHeaderBytesPerPart > 1024 * 1024)
            throw new ArgumentOutOfRangeException(paramName, "MaxHeaderBytesPerPart must be between 256 and 1 MiB.");
        if (MaxHeadersPerPart < 2 || MaxHeadersPerPart > 256)
            throw new ArgumentOutOfRangeException(paramName, "MaxHeadersPerPart must be between 2 and 256.");
        if (MaxDecodedBytesPerPart <= 0 || MaxDecodedBytesPerPart > 512L * 1024 * 1024)
            throw new ArgumentOutOfRangeException(paramName, "MaxDecodedBytesPerPart must be between 1 byte and 512 MiB.");
        if (MaxAggregateDecodedBytes < MaxDecodedBytesPerPart || MaxAggregateDecodedBytes > 1024L * 1024 * 1024)
            throw new ArgumentOutOfRangeException(paramName, "MaxAggregateDecodedBytes must be between MaxDecodedBytesPerPart and 1 GiB.");
        if (MaxInMemoryPartBytes < 0)
            throw new ArgumentOutOfRangeException(paramName, "MaxInMemoryPartBytes cannot be negative.");
        if (MaxRetainedMemoryBytes < 0)
            throw new ArgumentOutOfRangeException(paramName, "MaxRetainedMemoryBytes cannot be negative.");
        if (MaxTotalStagingBytes < 0)
            throw new ArgumentOutOfRangeException(paramName, "MaxTotalStagingBytes cannot be negative.");
        ArgumentNullException.ThrowIfNull(XmlLimits, paramName);
    }
}

/// <summary>
/// Immutable, versioned SOAP 1.2 attachment security profile defining exact SwA vs. MTOM/XOP semantics,
/// protected MIME headers, cryptographic algorithms, and protection order.
/// </summary>
public sealed class SoapAttachmentSecurityProfile
{
    /// <summary>
    /// Dedicated multi-reference XMLDSig profile unlocking message-local <c>cid:</c> attachment references
    /// alongside <c>wsu:Id</c> SOAP 1.2 targets (RSA-SHA256 >= 2048-bit, SHA-256, Exc-C14N).
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(AttachmentSignatureStrictClassicalV1), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorMultiReferenceSignature", TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor; migrate to AttachmentSignatureStrictClassicalV1.")]
    public static XmlSignatureProfile AttachmentSignatureRsaSha256V1 { get; } = new(
        name: "stx-wssec-attachment-multiref-rsa-sha256/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [],
        idAttributeRule: XmlIdAttributeRule.WsuId,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: true,
        allowDetachedReferences: true,
        allowContentIdReferences: true);

    /// <summary>
    /// Strict classical multi-reference XMLDSig profile unlocking message-local <c>cid:</c> attachment references
    /// alongside <c>wsu:Id</c> SOAP 1.2 targets (RSA >= 3072, P-384/P-521, SHA-384/512, Exc-C14N).
    /// </summary>
    public static XmlSignatureProfile AttachmentSignatureStrictClassicalV1 { get; } = new XmlSignatureProfile(
        name: "stx-wssec-attachment-multiref-strict-classical/v1",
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
        idAttributeRule: XmlIdAttributeRule.WsuId,
        minimumRsaKeySizeBits: 3072,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: true,
        allowDetachedReferences: true,
        allowContentIdReferences: true)
        .WithKeyConstraints(XmlKeyConstraintPolicy.StrictClassical);

    /// <summary>Default protected MIME headers canonicalized under <see cref="SoapAttachmentSecurityModel.SwaComplete"/>.</summary>
    public static IReadOnlyList<string> DefaultProtectedMimeHeaders { get; } =
        ImmutableArray.Create("Content-Description", "Content-Disposition", "Content-ID", "Content-Type");

    /// <summary>WS-Security SwA Profile 1.1.1 content-only signed profile.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(SwaContentOnlySignedStrictClassicalV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor.")]
    public static SoapAttachmentSecurityProfile SwaContentOnlySignedV1 { get; } = new(
        name: "stx-swa111-content-only-signed/v1",
        model: SoapAttachmentSecurityModel.SwaContentOnly,
        protectionMode: WsSecurityProtectionMode.SignedOnly);

    /// <summary>WS-Security SwA Profile 1.1.1 content-only sign-then-encrypt profile (AES-256-GCM + RSA-OAEP-SHA256).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(SwaContentOnlySignThenEncryptStrictClassicalV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor.")]
    public static SoapAttachmentSecurityProfile SwaContentOnlySignThenEncryptV1 { get; } = new(
        name: "stx-swa111-content-only-sign-then-encrypt/v1",
        model: SoapAttachmentSecurityModel.SwaContentOnly,
        protectionMode: WsSecurityProtectionMode.SignThenEncrypt);

    /// <summary>WS-Security SwA Profile 1.1.1 complete (protected MIME headers + content) signed profile.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(SwaCompleteSignedStrictClassicalV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor.")]
    public static SoapAttachmentSecurityProfile SwaCompleteSignedV1 { get; } = new(
        name: "stx-swa111-complete-signed/v1",
        model: SoapAttachmentSecurityModel.SwaComplete,
        protectionMode: WsSecurityProtectionMode.SignedOnly);

    /// <summary>WS-Security SwA Profile 1.1.1 complete (protected MIME headers + content) sign-then-encrypt profile.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(SwaCompleteSignThenEncryptStrictClassicalV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor.")]
    public static SoapAttachmentSecurityProfile SwaCompleteSignThenEncryptV1 { get; } = new(
        name: "stx-swa111-complete-sign-then-encrypt/v1",
        model: SoapAttachmentSecurityModel.SwaComplete,
        protectionMode: WsSecurityProtectionMode.SignThenEncrypt);

    /// <summary>W3C MTOM/XOP binary-optimized signed profile (zero Base64 string round-trip, explicit peer agreement).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(MtomXopBinarySignedStrictClassicalV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor.")]
    public static SoapAttachmentSecurityProfile MtomXopBinarySignedV1 { get; } = new(
        name: "stx-mtom-xop-binary-signed/v1",
        model: SoapAttachmentSecurityModel.MtomXopBinaryOptimized,
        protectionMode: WsSecurityProtectionMode.SignedOnly);

    /// <summary>W3C MTOM/XOP binary-optimized sign-then-encrypt profile (AES-256-GCM + RSA-OAEP-SHA256, zero Base64 string round-trip).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(MtomXopBinarySignThenEncryptStrictClassicalV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor.")]
    public static SoapAttachmentSecurityProfile MtomXopBinarySignThenEncryptV1 { get; } = new(
        name: "stx-mtom-xop-binary-sign-then-encrypt/v1",
        model: SoapAttachmentSecurityModel.MtomXopBinaryOptimized,
        protectionMode: WsSecurityProtectionMode.SignThenEncrypt);

    /// <summary>Strict classical SwA 1.1.1 content-only signed profile.</summary>
    public static SoapAttachmentSecurityProfile SwaContentOnlySignedStrictClassicalV1 { get; } = CreateStrictClassical(
        "stx-swa111-content-only-signed-strict-classical/v1",
        SoapAttachmentSecurityModel.SwaContentOnly,
        WsSecurityProtectionMode.SignedOnly);

    /// <summary>Strict classical SwA 1.1.1 content-only sign-then-encrypt profile.</summary>
    public static SoapAttachmentSecurityProfile SwaContentOnlySignThenEncryptStrictClassicalV1 { get; } = CreateStrictClassical(
        "stx-swa111-content-only-sign-then-encrypt-strict-classical/v1",
        SoapAttachmentSecurityModel.SwaContentOnly,
        WsSecurityProtectionMode.SignThenEncrypt);

    /// <summary>Strict classical SwA 1.1.1 complete signed profile.</summary>
    public static SoapAttachmentSecurityProfile SwaCompleteSignedStrictClassicalV1 { get; } = CreateStrictClassical(
        "stx-swa111-complete-signed-strict-classical/v1",
        SoapAttachmentSecurityModel.SwaComplete,
        WsSecurityProtectionMode.SignedOnly);

    /// <summary>Strict classical SwA 1.1.1 complete sign-then-encrypt profile.</summary>
    public static SoapAttachmentSecurityProfile SwaCompleteSignThenEncryptStrictClassicalV1 { get; } = CreateStrictClassical(
        "stx-swa111-complete-sign-then-encrypt-strict-classical/v1",
        SoapAttachmentSecurityModel.SwaComplete,
        WsSecurityProtectionMode.SignThenEncrypt);

    /// <summary>Strict classical MTOM/XOP binary-optimized signed profile.</summary>
    public static SoapAttachmentSecurityProfile MtomXopBinarySignedStrictClassicalV1 { get; } = CreateStrictClassical(
        "stx-mtom-xop-binary-signed-strict-classical/v1",
        SoapAttachmentSecurityModel.MtomXopBinaryOptimized,
        WsSecurityProtectionMode.SignedOnly);

    /// <summary>Strict classical MTOM/XOP binary-optimized sign-then-encrypt profile.</summary>
    public static SoapAttachmentSecurityProfile MtomXopBinarySignThenEncryptStrictClassicalV1 { get; } = CreateStrictClassical(
        "stx-mtom-xop-binary-sign-then-encrypt-strict-classical/v1",
        SoapAttachmentSecurityModel.MtomXopBinaryOptimized,
        WsSecurityProtectionMode.SignThenEncrypt);

#pragma warning disable STXPQC001
    /// <summary>CNSA 2.0 multi-reference attachment XMLDSig profile (<c>ML-DSA-87</c>, <c>SHA-384/512</c>, <c>wsu:Id</c>, <c>cid:</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlSignatureProfile AttachmentSignatureCnsa20V1 { get; } = AttachmentSignatureStrictClassicalV1.WithCryptoProviders(
        XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.Cnsa20),
        allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.MlDsa87],
        outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa87);

    /// <summary>Post-quantum multi-reference attachment XMLDSig profile (<c>ML-DSA-65/87</c>, <c>SHA-384/512</c>, <c>wsu:Id</c>, <c>cid:</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlSignatureProfile AttachmentSignaturePostQuantumV1 { get; } = AttachmentSignatureStrictClassicalV1.WithCryptoProviders(
        XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.PostQuantumDefault),
        allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.MlDsa65, XmlSecurityAlgorithmUris.MlDsa87],
        outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa65);

    /// <summary>CNSA 2.0 SwA 1.1.1 content-only signed profile (<c>ML-DSA-87</c>, <c>SHA-384/512</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static SoapAttachmentSecurityProfile SwaContentOnlySignedCnsa20V1 { get; } = new(
        name: "stx-swa111-content-only-signed-cnsa20/v1",
        model: SoapAttachmentSecurityModel.SwaContentOnly,
        protectionMode: WsSecurityProtectionMode.SignedOnly,
        encryptSoapBody: false,
        protectedMimeHeaders: null,
        soapProfile: new WsSecuritySoapProfile(
            name: "stx-swa111-content-only-signed-cnsa20/v1/soap",
            protectionMode: WsSecurityProtectionMode.SignedOnly,
            requireActionHeader: true,
            requireToHeader: true,
            requireMessageIdHeader: true,
            requireRelatesToHeader: false,
            signRelatesToWhenPresent: true,
            signatureProfile: AttachmentSignatureCnsa20V1,
            encryptionProfile: XmlEncryptionProfile.Cnsa20V1),
        attachmentEncryptionProfile: XmlEncryptionProfile.DetachedCnsa20V1);

    /// <summary>CNSA 2.0 SwA 1.1.1 content-only sign-then-encrypt profile (<c>ML-DSA-87</c>, <c>ML-KEM-1024</c>, <c>AES-256-GCM</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static SoapAttachmentSecurityProfile SwaContentOnlySignThenEncryptCnsa20V1 { get; } = new(
        name: "stx-swa111-content-only-sign-then-encrypt-cnsa20/v1",
        model: SoapAttachmentSecurityModel.SwaContentOnly,
        protectionMode: WsSecurityProtectionMode.SignThenEncrypt,
        encryptSoapBody: false,
        protectedMimeHeaders: null,
        soapProfile: new WsSecuritySoapProfile(
            name: "stx-swa111-content-only-sign-then-encrypt-cnsa20/v1/soap",
            protectionMode: WsSecurityProtectionMode.SignedOnly,
            requireActionHeader: true,
            requireToHeader: true,
            requireMessageIdHeader: true,
            requireRelatesToHeader: false,
            signRelatesToWhenPresent: true,
            signatureProfile: AttachmentSignatureCnsa20V1,
            encryptionProfile: XmlEncryptionProfile.Cnsa20V1),
        attachmentEncryptionProfile: XmlEncryptionProfile.DetachedCnsa20V1);
#pragma warning restore STXPQC001

    private static SoapAttachmentSecurityProfile CreateStrictClassical(
        string name,
        SoapAttachmentSecurityModel model,
        WsSecurityProtectionMode mode)
    {
        var soap = new WsSecuritySoapProfile(
            name: name + "/soap",
            protectionMode: WsSecurityProtectionMode.SignedOnly,
            requireActionHeader: true,
            requireToHeader: true,
            requireMessageIdHeader: true,
            requireRelatesToHeader: false,
            signRelatesToWhenPresent: true,
            signatureProfile: AttachmentSignatureStrictClassicalV1,
            encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1);
        return new SoapAttachmentSecurityProfile(
            name: name,
            model: model,
            protectionMode: mode,
            encryptSoapBody: false,
            protectedMimeHeaders: null,
            soapProfile: soap,
            attachmentEncryptionProfile: XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256StrictClassicalV1);
    }

    private readonly ImmutableArray<string> _protectedMimeHeaders;

    /// <summary>Gets the versioned profile identifier.</summary>
    public string Name { get; }

    /// <summary>Gets the attachment representation and signing model.</summary>
    public SoapAttachmentSecurityModel Model { get; }

    /// <summary>Gets the cryptographic protection mode (<see cref="WsSecurityProtectionMode.SignedOnly"/> or <see cref="WsSecurityProtectionMode.SignThenEncrypt"/>).</summary>
    public WsSecurityProtectionMode ProtectionMode { get; }

    /// <summary>Gets the underlying SOAP 1.2 envelope WS-Security profile.</summary>
    public WsSecuritySoapProfile SoapProfile { get; }

    /// <summary>Gets the detached XML Encryption 1.1 profile used to encrypt and decrypt attachment parts.</summary>
    public XmlEncryptionProfile AttachmentEncryptionProfile { get; }

    /// <summary>Gets the normalized list of MIME headers canonicalized and authenticated under <see cref="SoapAttachmentSecurityModel.SwaComplete"/>.</summary>
    public IReadOnlyList<string> ProtectedMimeHeaders => _protectedMimeHeaders;

    /// <summary>Gets whether the SOAP <c>s:Body</c> is also encrypted alongside attachments when <see cref="ProtectionMode"/> is <see cref="WsSecurityProtectionMode.SignThenEncrypt"/>.</summary>
    public bool EncryptSoapBody { get; }

    /// <summary>Initializes an immutable SOAP attachment security profile.</summary>
    public SoapAttachmentSecurityProfile(
        string name,
        SoapAttachmentSecurityModel model,
        WsSecurityProtectionMode protectionMode,
        bool encryptSoapBody = false,
        IEnumerable<string>? protectedMimeHeaders = null,
        WsSecuritySoapProfile? soapProfile = null)
        : this(name, model, protectionMode, encryptSoapBody, protectedMimeHeaders, soapProfile, attachmentEncryptionProfile: null)
    {
    }

    /// <summary>Initializes an immutable SOAP attachment security profile with an explicit detached attachment encryption profile.</summary>
    public SoapAttachmentSecurityProfile(
        string name,
        SoapAttachmentSecurityModel model,
        WsSecurityProtectionMode protectionMode,
        bool encryptSoapBody,
        IEnumerable<string>? protectedMimeHeaders,
        WsSecuritySoapProfile? soapProfile,
        XmlEncryptionProfile? attachmentEncryptionProfile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Enum.IsDefined(model))
            throw new ArgumentOutOfRangeException(nameof(model));
        if (!Enum.IsDefined(protectionMode))
            throw new ArgumentOutOfRangeException(nameof(protectionMode));

        Name = name;
        Model = model;
        ProtectionMode = protectionMode;
        EncryptSoapBody = encryptSoapBody && protectionMode == WsSecurityProtectionMode.SignThenEncrypt;
        AttachmentEncryptionProfile = attachmentEncryptionProfile ?? XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1;
        if (!AttachmentEncryptionProfile.AllowDetachedCipherReference)
            throw new ArgumentException("AttachmentEncryptionProfile must enable AllowDetachedCipherReference.", nameof(attachmentEncryptionProfile));

        SoapProfile = soapProfile ?? new WsSecuritySoapProfile(
            name: name + "/soap",
            protectionMode: EncryptSoapBody ? WsSecurityProtectionMode.SignThenEncrypt : WsSecurityProtectionMode.SignedOnly,
            requireActionHeader: true,
            requireToHeader: true,
            requireMessageIdHeader: true,
            requireRelatesToHeader: false,
            signRelatesToWhenPresent: true,
            signatureProfile: AttachmentSignatureRsaSha256V1);

        if (!SoapProfile.SignatureProfile.AllowContentIdReferences)
            throw new ArgumentException("SoapProfile.SignatureProfile must enable AllowContentIdReferences.", nameof(soapProfile));
        if (SoapProfile.SignReplyToWhenPresent ||
            SoapProfile.SignFaultToWhenPresent ||
            SoapProfile.SignFromWhenPresent ||
            SoapProfile.SignReferenceParametersWhenPresent ||
            SoapProfile.SignSamlAssertionWhenPresent)
        {
            throw new ArgumentException(
                "SoapProfile extended header protection flags (SignReplyToWhenPresent, SignFaultToWhenPresent, SignFromWhenPresent, SignReferenceParametersWhenPresent, SignSamlAssertionWhenPresent) are not supported for attachment profiles.",
                nameof(soapProfile));
        }

        var headers = ImmutableArray.CreateBuilder<string>();
        IEnumerable<string> srcHeaders = protectedMimeHeaders ?? DefaultProtectedMimeHeaders;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string h in srcHeaders)
        {
            if (string.IsNullOrWhiteSpace(h))
                throw new ArgumentException("Protected MIME header names cannot be null or whitespace.", nameof(protectedMimeHeaders));
            string trimmed = h.Trim();
            if (seen.Add(trimmed))
                headers.Add(trimmed);
        }
        headers.Sort(StringComparer.OrdinalIgnoreCase);
        _protectedMimeHeaders = headers.ToImmutable();
    }
}

/// <summary>Describes an outbound MIME attachment part to protect alongside a SOAP 1.2 envelope.</summary>
public sealed class SoapAttachmentInput
{
    /// <summary>Gets or initializes the bare Content-ID (without angle brackets or <c>cid:</c>, e.g., <c>doc-1@example.invalid</c>).</summary>
    public required string ContentId { get; init; }

    /// <summary>Gets or initializes the attachment MIME <c>Content-Type</c> (e.g., <c>application/octet-stream</c> or <c>text/xml</c>).</summary>
    public string ContentType { get; init; } = "application/octet-stream";

    /// <summary>Gets or initializes the wire <c>Content-Transfer-Encoding</c> (default: <see cref="SoapAttachmentTransferEncoding.Binary"/>).</summary>
    public SoapAttachmentTransferEncoding TransferEncoding { get; init; } = SoapAttachmentTransferEncoding.Binary;

    /// <summary>Gets or initializes optional additional MIME headers (e.g., <c>Content-Disposition</c>, <c>Content-Description</c>).</summary>
    public IReadOnlyDictionary<string, string>? AdditionalHeaders { get; init; }

    /// <summary>Gets or initializes an optional logical document ID (e.g., XDS <c>Document/@id</c>) bound to this attachment.</summary>
    public string? DocumentId { get; init; }

    /// <summary>Gets or initializes in-memory raw binary payload bytes (mutually exclusive with <see cref="PayloadStream"/>).</summary>
    public ReadOnlyMemory<byte>? PayloadBytes { get; init; }

    /// <summary>Gets or initializes a readable payload stream (mutually exclusive with <see cref="PayloadBytes"/>).</summary>
    public Stream? PayloadStream { get; init; }
}

/// <summary>Options for protecting an outbound multipart SOAP 1.2 + attachment package.</summary>
public sealed class SoapAttachmentProtectionOptions
{
    /// <summary>Gets or initializes the attachment security profile.</summary>
    public SoapAttachmentSecurityProfile Profile { get; init; } = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1;

    /// <summary>Gets or initializes the sender X.509 signing credentials.</summary>
    public required XmlSigningCredentials SigningCredentials { get; init; }

    /// <summary>Gets or initializes the recipient encryption key (required when <see cref="SoapAttachmentSecurityProfile.ProtectionMode"/> is <see cref="WsSecurityProtectionMode.SignThenEncrypt"/>).</summary>
    public XmlEncryptionRecipient? EncryptionRecipient { get; init; }

    /// <summary>Gets or initializes attachment resource and staging limits.</summary>
    public SoapAttachmentLimits Limits { get; init; } = SoapAttachmentLimits.Default;

    /// <summary>Gets or initializes the UTC clock used for <c>wsu:Timestamp</c>.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Gets or initializes the generated <c>wsu:Timestamp</c> lifetime (default: 5 minutes).</summary>
    public TimeSpan TimestampLifetime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Gets or initializes the root SOAP part Content-ID (default: <c>root@stx.invalid</c>).</summary>
    public string RootContentId { get; init; } = "root@stx.invalid";

    /// <summary>Gets or initializes an optional MIME multipart boundary (randomly generated when omitted).</summary>
    public string? Boundary { get; init; }

    internal bool ReverseAttachmentOrder { get; init; }

    internal bool PlaceAttachmentsBeforeRoot { get; init; }
}

/// <summary>Options for validating (and decrypting when configured) an inbound multipart SOAP 1.2 + attachment package.</summary>
public sealed class SoapAttachmentValidationOptions
{
    private ImmutableArray<string> _allowedActions = [];
    private ImmutableArray<string> _allowedRecipients = [];
    private ImmutableArray<string> _protectedPathPrefixes = [];

    /// <summary>Gets or initializes the required attachment security profile.</summary>
    public SoapAttachmentSecurityProfile Profile { get; init; } = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1;

    /// <summary>Gets or initializes the explicit caller-supplied signer trust policy.</summary>
    public required IXmlSignerTrustPolicy SignerTrustPolicy { get; init; }

    /// <summary>Gets or initializes the recipient decryption key resolver (required when <see cref="SoapAttachmentSecurityProfile.ProtectionMode"/> is <see cref="WsSecurityProtectionMode.SignThenEncrypt"/> and <see cref="KeyMaterialResolver"/> is not set).</summary>
    public IXmlDecryptionKeyResolver? DecryptionKeyResolver { get; init; }

    /// <summary>Gets or initializes an optional algorithm-agnostic key material resolver for provider-backed attachment decryption.</summary>
    public IXmlKeyMaterialResolver? KeyMaterialResolver { get; init; }

    /// <summary>Gets or initializes the atomic replay cache.</summary>
    public IXmlReplayCache ReplayCache { get; init; } = new BoundedMemoryReplayCache();

    /// <summary>Gets or initializes the UTC clock for timestamp and replay checks.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Gets or initializes allowed clock skew (default: 2 minutes, max 15 minutes).</summary>
    public TimeSpan ClockSkew { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Gets or initializes optional exact allowed <c>a:Action</c> URIs.</summary>
    public IReadOnlyList<string> AllowedActions
    {
        get => _allowedActions;
        init => _allowedActions = SnapshotNonEmpty(value, nameof(value));
    }

    /// <summary>Gets or initializes optional exact allowed <c>a:To</c> recipient URIs.</summary>
    public IReadOnlyList<string> AllowedRecipients
    {
        get => _allowedRecipients;
        init => _allowedRecipients = SnapshotNonEmpty(value, nameof(value));
    }

    /// <summary>Gets or initializes attachment resource, memory, and staging budgets.</summary>
    public SoapAttachmentLimits Limits { get; init; } = SoapAttachmentLimits.Default;

    /// <summary>Gets or initializes an optional concurrent admission gate.</summary>
    public XmlSecurityAdmissionGate? AdmissionGate { get; init; }

    /// <summary>Gets or initializes optional case-insensitive protected HTTP path prefixes for middleware.</summary>
    public IReadOnlyList<string> ProtectedPathPrefixes
    {
        get => _protectedPathPrefixes;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var builder = ImmutableArray.CreateBuilder<string>(value.Count);
            foreach (string p in value)
            {
                if (string.IsNullOrWhiteSpace(p) || p[0] != '/')
                    throw new ArgumentException("Protected path prefixes must start with '/'.", nameof(value));
                string normalized = p.Length > 1 ? p.TrimEnd('/') : p;
                builder.Add(normalized.Length == 0 ? "/" : normalized);
            }
            _protectedPathPrefixes = builder.ToImmutable();
        }
    }

    /// <summary>Gets or initializes whether the middleware strips the verified <c>wsse:Security</c> header before CoreWCF dispatch (default: <see langword="true"/>).</summary>
    public bool StripVerifiedSecurityHeader { get; init; } = true;

    /// <summary>Gets or initializes whether the middleware resolves verified MTOM/XOP <c>xop:Include</c> parts for non-MTOM CoreWCF text encoders (default: <see langword="true"/>).</summary>
    public bool ReconstructXopForTextCoreWcf { get; init; } = true;

    /// <summary>Gets or initializes an optional privacy-safe audit callback.</summary>
    public Action<SoapSecurityAuditEvent>? AuditCallback { get; init; }

    private static ImmutableArray<string> SnapshotNonEmpty(IReadOnlyList<string> items, string paramName)
    {
        ArgumentNullException.ThrowIfNull(items);
        var builder = ImmutableArray.CreateBuilder<string>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(items[i]))
                throw new ArgumentException("Collection cannot contain null or whitespace entries.", paramName);
            builder.Add(items[i]);
        }
        return builder.ToImmutable();
    }
}

/// <summary>
/// Represents one cryptographically authenticated (and decrypted, when encrypted) SOAP MIME attachment part.
/// Only constructed and exposed after the entire multipart message and all required references pass verification.
/// </summary>
public sealed class VerifiedSoapAttachment : IDisposable
{
    private byte[]? _memoryBytes;
    private string? _tempFilePath;
    private bool _disposed;

    /// <summary>Gets the normalized bare <c>Content-ID</c> (without angle brackets or <c>cid:</c>).</summary>
    public string ContentId { get; }

    /// <summary>Gets the logical document identifier bound via <c>Document/@id</c> (if present under MTOM/XOP).</summary>
    public string? DocumentId { get; }

    /// <summary>Gets the verified attachment <c>Content-Type</c>.</summary>
    public string ContentType { get; }

    /// <summary>Gets the immutable map of MIME headers for this attachment (protected under <see cref="SoapAttachmentSecurityModel.SwaComplete"/>).</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>Gets the exact decoded byte length of the authenticated attachment.</summary>
    public long Length { get; }

    /// <summary>Gets the verified SHA-256 digest of the decoded attachment payload bytes.</summary>
    public ReadOnlyMemory<byte> PayloadSha256 { get; }

    /// <summary>Gets whether the attachment was encrypted and authenticated with AES-256-GCM prior to verification.</summary>
    public bool WasEncrypted { get; }

    /// <summary>Gets whether this attachment was spilled to a bounded temporary staging file on disk.</summary>
    public bool WasSpilledToDisk => _tempFilePath is not null;

    internal VerifiedSoapAttachment(
        string contentId,
        string? documentId,
        string contentType,
        IReadOnlyDictionary<string, string> headers,
        long length,
        byte[] payloadSha256,
        bool wasEncrypted,
        byte[]? memoryBytes,
        string? tempFilePath)
    {
        ContentId = contentId;
        DocumentId = documentId;
        ContentType = contentType;
        Headers = headers;
        Length = length;
        PayloadSha256 = payloadSha256;
        WasEncrypted = wasEncrypted;
        _memoryBytes = memoryBytes;
        _tempFilePath = tempFilePath;
    }

    /// <summary>Opens a read-only stream over the authenticated attachment bytes.</summary>
    public Stream OpenReadStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_memoryBytes is not null)
            return new MemoryStream(_memoryBytes, 0, checked((int)Length), writable: false);
        return new FileStream(_tempFilePath!, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 16 * 1024, useAsync: true);
    }

    /// <summary>Returns a newly allocated copy of the authenticated attachment bytes.</summary>
    public byte[] ToArray()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_memoryBytes is not null)
            return _memoryBytes.AsSpan(0, checked((int)Length)).ToArray();
        return File.ReadAllBytes(_tempFilePath!);
    }

    /// <summary>Zeros managed memory and deletes any temporary staging file.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_memoryBytes is not null)
        {
            CryptographicOperations.ZeroMemory(_memoryBytes);
            _memoryBytes = null;
        }
        if (_tempFilePath is not null)
        {
            TryDeleteTempFile(_tempFilePath);
            _tempFilePath = null;
        }
    }

    internal static void TryDeleteTempFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return;

            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None, bufferSize: 16 * 1024);
                long remaining = fs.Length;
                if (remaining > 0)
                {
                    int rentSize = (int)Math.Min(remaining, 64 * 1024);
                    byte[] zeroBuf = ArrayPool<byte>.Shared.Rent(rentSize);
                    try
                    {
                        int clearLen = (int)Math.Min(remaining, zeroBuf.Length);
                        zeroBuf.AsSpan(0, clearLen).Clear();
                        while (remaining > 0)
                        {
                            int chunk = (int)Math.Min(remaining, zeroBuf.Length);
                            fs.Write(zeroBuf, 0, chunk);
                            remaining -= chunk;
                        }
                        fs.Flush();
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(zeroBuf);
                    }
                }
                fs.SetLength(0);
            }
            catch (FileNotFoundException)
            {
                return;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Owned, disposable validated multipart SOAP 1.2 + attachment package.
/// Exposes authenticated envelope and attachment parts strictly after all signatures, decryptions,
/// header rules, document-ID bindings, and replay checks pass.
/// </summary>
public sealed class ValidatedSoapAttachmentPackage : IDisposable
{
    private readonly ValidatedSoapEnvelope _envelope;
    private readonly ImmutableArray<VerifiedSoapAttachment> _attachments;
    private readonly Dictionary<string, VerifiedSoapAttachment> _byCid;
    private readonly Dictionary<string, VerifiedSoapAttachment> _byDocumentId;
    private bool _disposed;

    /// <summary>Gets the versioned attachment security profile verified for this message.</summary>
    public string AttachmentProfileName { get; }

    /// <summary>Gets the verified attachment security model (SwA content-only, SwA complete, or MTOM/XOP binary-optimized).</summary>
    public SoapAttachmentSecurityModel Model { get; }

    /// <summary>Gets the authenticated WS-Security context for the SOAP 1.2 envelope.</summary>
    public AuthenticatedWsSecurityContext SoapContext => _envelope.Context;

    /// <summary>Gets the verified (and decrypted, if encrypted) UTF-8 SOAP 1.2 envelope bytes.</summary>
    public ReadOnlyMemory<byte> VerifiedEnvelopeUtf8
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _envelope.VerifiedEnvelopeUtf8;
        }
    }

    /// <summary>Gets the canonical verified UTF-8 <c>s:Body</c> bytes.</summary>
    public ReadOnlyMemory<byte> VerifiedBodyUtf8
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _envelope.VerifiedBodyUtf8;
        }
    }

    /// <summary>Gets all authenticated attachments in logical reference order.</summary>
    public IReadOnlyList<VerifiedSoapAttachment> Attachments
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _attachments;
        }
    }

    /// <summary>Gets the total temporary disk staging bytes used during validation of this package.</summary>
    public long DiskStagingBytes { get; }

    /// <summary>Gets the total retained managed memory bytes across staged attachment parts.</summary>
    public long RetainedMemoryBytes { get; }

    internal ValidatedSoapAttachmentPackage(
        string attachmentProfileName,
        SoapAttachmentSecurityModel model,
        ValidatedSoapEnvelope envelope,
        ImmutableArray<VerifiedSoapAttachment> attachments,
        long diskStagingBytes,
        long retainedMemoryBytes)
    {
        AttachmentProfileName = attachmentProfileName;
        Model = model;
        _envelope = envelope;
        _attachments = attachments;
        DiskStagingBytes = diskStagingBytes;
        RetainedMemoryBytes = retainedMemoryBytes;
        _byCid = new Dictionary<string, VerifiedSoapAttachment>(attachments.Length, StringComparer.Ordinal);
        _byDocumentId = new Dictionary<string, VerifiedSoapAttachment>(attachments.Length, StringComparer.Ordinal);
        for (int i = 0; i < attachments.Length; i++)
        {
            VerifiedSoapAttachment att = attachments[i];
            _byCid[att.ContentId] = att;
            if (!string.IsNullOrEmpty(att.DocumentId) && !_byDocumentId.TryAdd(att.DocumentId, att))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_ATT_DUPLICATE_DOCUMENT_ID");
        }
    }

    /// <summary>Looks up a verified attachment by bare or <c>cid:</c>-prefixed Content-ID.</summary>
    public bool TryGetAttachmentByContentId(string contentId, out VerifiedSoapAttachment? attachment)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string normalized = SoapAttachmentProcessor.NormalizeContentIdToken(contentId);
        return _byCid.TryGetValue(normalized, out attachment);
    }

    /// <summary>Looks up a verified attachment by its verified logical <c>Document/@id</c>.</summary>
    public bool TryGetAttachmentByDocumentId(string documentId, out VerifiedSoapAttachment? attachment)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _byDocumentId.TryGetValue(documentId, out attachment);
    }

    /// <summary>Creates a UTF-8 SOAP 1.2 envelope ready for CoreWCF dispatch (optionally stripping <c>wsse:Security</c>).</summary>
    public byte[] CreateDispatchEnvelopeUtf8(bool stripVerifiedSecurityHeader = true, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        return _envelope.CreateDispatchEnvelopeUtf8(stripVerifiedSecurityHeader, cancellationToken);
    }

    /// <summary>Zeros and deletes all owned envelope and attachment buffers/staging files.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _envelope.Dispose();
        for (int i = 0; i < _attachments.Length; i++)
            _attachments[i].Dispose();
    }
}

/// <summary>
/// Request-scoped feature attached to <c>HttpContext.Features</c> by <see cref="SoapAttachmentMiddleware"/>
/// exposing the verified multipart SOAP envelope and authenticated attachments to CoreWCF operations.
/// </summary>
public sealed class AuthenticatedSoapAttachmentsContext
{
    /// <summary>Gets the validated attachment package owned for the lifetime of the HTTP request.</summary>
    public ValidatedSoapAttachmentPackage Package { get; }

    internal AuthenticatedSoapAttachmentsContext(ValidatedSoapAttachmentPackage package) => Package = package;
}
