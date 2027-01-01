using CoreXml.Cryptography;

namespace CoreXml.Iso20022;

/// <summary>
/// Immutable ISO 20022 dual-reference XMLDSig profile binding both <c>&lt;AppHdr&gt;</c> and <c>&lt;Document&gt;</c>
/// with unique <c>Id</c> attributes using modern algorithms only (RSA-SHA256/384/512, RSA-PSS, ECDSA-SHA256/384/512;
/// Exc-C14N 1.0 or C14N 1.1). Weak algorithms, XPath 1.0/XSLT transforms, and detached/network references are permanently disallowed.
/// </summary>
public sealed class Iso20022SignatureProfile
{
    /// <summary>Gets the underlying <see cref="XmlSignatureProfile"/> enforced by <c>CoreXml.Cryptography</c>.</summary>
    public XmlSignatureProfile UnderlyingProfile { get; }

    /// <summary>Gets the profile name.</summary>
    public string Name => UnderlyingProfile.Name;

    /// <summary>Gets the default signature algorithm emitted during signing.</summary>
    public XmlSignatureAlgorithm DefaultSignatureAlgorithm { get; }

    /// <summary>Gets the default digest algorithm emitted during signing.</summary>
    public XmlDigestAlgorithm DefaultDigestAlgorithm { get; }

    /// <summary>Gets the default canonicalization algorithm emitted during signing.</summary>
    public XmlCanonicalizationAlgorithm DefaultCanonicalizationAlgorithm { get; }

    /// <summary>Dual-reference RSA-SHA256 + SHA-256 + Exc-C14N 1.0 profile (default).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(StrictClassicalExcC14nV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor and SHA-256; migrate to StrictClassicalExcC14nV1.")]
    public static Iso20022SignatureProfile RsaSha256ExcC14nV1 { get; } = Create(
        "stx-iso20022-rsa-sha256-exc-c14n/v1",
        XmlSignatureAlgorithm.RsaSha256,
        XmlDigestAlgorithm.Sha256,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments);

    /// <summary>Dual-reference RSA-SHA256 + SHA-256 + C14N 1.1 profile.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(StrictClassicalC14n11V1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor and SHA-256; migrate to StrictClassicalC14n11V1.")]
    public static Iso20022SignatureProfile RsaSha256C14n11V1 { get; } = Create(
        "stx-iso20022-rsa-sha256-c14n11/v1",
        XmlSignatureAlgorithm.RsaSha256,
        XmlDigestAlgorithm.Sha256,
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments);

    /// <summary>Dual-reference RSASSA-PSS-SHA256 + SHA-256 + Exc-C14N 1.0 profile.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(RsaPssSha384ExcC14nV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor and SHA-256; migrate to RsaPssSha384ExcC14nV1.")]
    public static Iso20022SignatureProfile RsaPssSha256ExcC14nV1 { get; } = Create(
        "stx-iso20022-rsapss-sha256-exc-c14n/v1",
        XmlSignatureAlgorithm.RsaPssSha256,
        XmlDigestAlgorithm.Sha256,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments);

    /// <summary>Dual-reference RSASSA-PSS-SHA256 + SHA-256 + C14N 1.1 profile.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(StrictClassicalC14n11V1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor and SHA-256; migrate to StrictClassicalC14n11V1.")]
    public static Iso20022SignatureProfile RsaPssSha256C14n11V1 { get; } = Create(
        "stx-iso20022-rsapss-sha256-c14n11/v1",
        XmlSignatureAlgorithm.RsaPssSha256,
        XmlDigestAlgorithm.Sha256,
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments);

    /// <summary>Dual-reference ECDSA-SHA256 + SHA-256 + Exc-C14N 1.0 profile.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(EcdsaSha384ExcC14nV1), TargetEvictionVersion = "2.0", Reason = "Uses NIST P-256 and SHA-256; migrate to EcdsaSha384ExcC14nV1.")]
    public static Iso20022SignatureProfile EcdsaSha256ExcC14nV1 { get; } = Create(
        "stx-iso20022-ecdsa-sha256-exc-c14n/v1",
        XmlSignatureAlgorithm.EcdsaSha256,
        XmlDigestAlgorithm.Sha256,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments);

    /// <summary>Dual-reference ECDSA-SHA256 + SHA-256 + C14N 1.1 profile.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(StrictClassicalC14n11V1), TargetEvictionVersion = "2.0", Reason = "Uses NIST P-256 and SHA-256; migrate to StrictClassicalC14n11V1.")]
    public static Iso20022SignatureProfile EcdsaSha256C14n11V1 { get; } = Create(
        "stx-iso20022-ecdsa-sha256-c14n11/v1",
        XmlSignatureAlgorithm.EcdsaSha256,
        XmlDigestAlgorithm.Sha256,
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments);

    /// <summary>Strict classical dual-reference ISO 20022 profile (RSA >= 3072, P-384/P-521, SHA-384/512, Exc-C14N 1.0).</summary>
    public static Iso20022SignatureProfile StrictClassicalExcC14nV1 { get; } = CreateStrictClassical(
        "stx-iso20022-strict-classical-exc-c14n/v1",
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments);

    /// <summary>Strict classical dual-reference ISO 20022 profile (RSA >= 3072, P-384/P-521, SHA-384/512, C14N 1.1).</summary>
    public static Iso20022SignatureProfile StrictClassicalC14n11V1 { get; } = CreateStrictClassical(
        "stx-iso20022-strict-classical-c14n11/v1",
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments);

    /// <summary>Strict classical dual-reference RSASSA-PSS-SHA384 (RSA >= 3072) + SHA-384 + Exc-C14N 1.0 profile.</summary>
    public static Iso20022SignatureProfile RsaPssSha384ExcC14nV1 { get; } = CreateSingleStrictClassical(
        "stx-iso20022-rsapss-sha384-exc-c14n/v1",
        XmlSignatureAlgorithm.RsaPssSha384,
        XmlDigestAlgorithm.Sha384,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments);

    /// <summary>Strict classical dual-reference ECDSA-SHA384 (NIST P-384) + SHA-384 + Exc-C14N 1.0 profile.</summary>
    public static Iso20022SignatureProfile EcdsaSha384ExcC14nV1 { get; } = CreateSingleStrictClassical(
        "stx-iso20022-ecdsa-sha384-exc-c14n/v1",
        XmlSignatureAlgorithm.EcdsaSha384,
        XmlDigestAlgorithm.Sha384,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments);

#pragma warning disable CXMLPQC001
    /// <summary>Post-quantum dual-reference ISO 20022 profile (<c>ML-DSA-65/87</c>, outbound <c>ML-DSA-65</c>, SHA-384/512, Exc-C14N 1.0).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static Iso20022SignatureProfile PostQuantumV1 { get; } = new(
        new XmlSignatureProfile(
            name: "stx-iso20022-pq-exc-c14n/v1",
            allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaPssSha384],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            requiredTransforms: [],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: 3072,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false,
            allowContentIdReferences: false)
            .WithKeyConstraints(XmlKeyConstraintPolicy.StrictClassical)
            .WithCryptoProviders(
                XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.PostQuantumDefault),
                allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.MlDsa65, XmlSecurityAlgorithmUris.MlDsa87],
                outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa65),
        XmlSignatureAlgorithm.RsaPssSha384,
        XmlDigestAlgorithm.Sha384,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments);

    /// <summary>CNSA 2.0 dual-reference ISO 20022 profile (<c>ML-DSA-87</c>, SHA-384/512, Exc-C14N 1.0).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static Iso20022SignatureProfile Cnsa20V1 { get; } = new(
        new XmlSignatureProfile(
            name: "stx-iso20022-cnsa20-exc-c14n/v1",
            allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaPssSha384],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            requiredTransforms: [],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: 3072,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false,
            allowContentIdReferences: false)
            .WithKeyConstraints(XmlKeyConstraintPolicy.StrictClassical)
            .WithCryptoProviders(
                XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.Cnsa20),
                allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.MlDsa87],
                outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa87),
        XmlSignatureAlgorithm.RsaPssSha384,
        XmlDigestAlgorithm.Sha384,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments);

    /// <summary>Transition dual-reference ISO 20022 profile: outbound <c>ML-DSA-87</c>; inbound <c>ML-DSA-65/87</c> or strict classical (RSA >= 3072, P-384/P-521, SHA-384/512).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static Iso20022SignatureProfile TransitionPostQuantumStrictClassicalV1 { get; } = new(
        new XmlSignatureProfile(
            name: "stx-iso20022-transition-pq-strict-classical-exc-c14n/v1",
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
            minimumRsaKeySizeBits: 3072,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false,
            allowContentIdReferences: false)
            .WithKeyConstraints(XmlKeyConstraintPolicy.StrictClassical)
            .WithCryptoProviders(
                XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.PostQuantumDefault),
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
                outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa87),
        XmlSignatureAlgorithm.RsaPssSha384,
        XmlDigestAlgorithm.Sha384,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments);
#pragma warning restore CXMLPQC001

    private Iso20022SignatureProfile(
        XmlSignatureProfile underlyingProfile,
        XmlSignatureAlgorithm defaultSignatureAlgorithm,
        XmlDigestAlgorithm defaultDigestAlgorithm,
        XmlCanonicalizationAlgorithm defaultCanonicalizationAlgorithm)
    {
        UnderlyingProfile = underlyingProfile;
        DefaultSignatureAlgorithm = defaultSignatureAlgorithm;
        DefaultDigestAlgorithm = defaultDigestAlgorithm;
        DefaultCanonicalizationAlgorithm = defaultCanonicalizationAlgorithm;
    }

    /// <summary>Creates a custom immutable dual-reference ISO 20022 profile constrained to secure modern algorithms.</summary>
    public static Iso20022SignatureProfile Create(
        string name,
        XmlSignatureAlgorithm signatureAlgorithm,
        XmlDigestAlgorithm digestAlgorithm,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm,
        int minimumRsaKeySizeBits = 2048)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (minimumRsaKeySizeBits < 2048)
            throw new Iso20022ValidationException(Iso20022ErrorCode.WeakAlgorithmRejected, "Minimum RSA key size must be at least 2048 bits.");

        if (signatureAlgorithm is not (
            XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512 or
            XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512 or
            XmlSignatureAlgorithm.EcdsaSha256 or XmlSignatureAlgorithm.EcdsaSha384 or XmlSignatureAlgorithm.EcdsaSha512))
        {
            throw new Iso20022ValidationException(
                Iso20022ErrorCode.WeakAlgorithmRejected,
                "Only modern RSA, RSA-PSS, and ECDSA SHA-256/384/512 signature algorithms are permitted.");
        }

        if (digestAlgorithm is not (XmlDigestAlgorithm.Sha256 or XmlDigestAlgorithm.Sha384 or XmlDigestAlgorithm.Sha512))
        {
            throw new Iso20022ValidationException(
                Iso20022ErrorCode.WeakAlgorithmRejected,
                "Only SHA-256, SHA-384, and SHA-512 digest algorithms are permitted.");
        }

        if (canonicalizationAlgorithm is not (
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments or
            XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments))
        {
            throw new Iso20022ValidationException(
                Iso20022ErrorCode.WeakAlgorithmRejected,
                "ISO 20022 dual-reference profile requires Exc-C14N 1.0 or C14N 1.1 without comments.");
        }

        var underlying = new XmlSignatureProfile(
            name: name,
            allowedSignatureAlgorithms: [signatureAlgorithm],
            allowedDigestAlgorithms: [digestAlgorithm],
            allowedCanonicalizationAlgorithms: [canonicalizationAlgorithm],
            requiredTransforms: [],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: minimumRsaKeySizeBits,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false,
            allowContentIdReferences: false);

        return new Iso20022SignatureProfile(underlying, signatureAlgorithm, digestAlgorithm, canonicalizationAlgorithm);
    }

    private static Iso20022SignatureProfile CreateStrictClassical(
        string name,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm)
    {
        var underlying = new XmlSignatureProfile(
            name: name,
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
            allowedCanonicalizationAlgorithms: [canonicalizationAlgorithm],
            requiredTransforms: [],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: 3072,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false,
            allowContentIdReferences: false)
            .WithKeyConstraints(XmlKeyConstraintPolicy.StrictClassical);

        return new Iso20022SignatureProfile(
            underlying,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlDigestAlgorithm.Sha384,
            canonicalizationAlgorithm);
    }

    private static Iso20022SignatureProfile CreateSingleStrictClassical(
        string name,
        XmlSignatureAlgorithm signatureAlgorithm,
        XmlDigestAlgorithm digestAlgorithm,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm)
    {
        var underlying = new XmlSignatureProfile(
            name: name,
            allowedSignatureAlgorithms: [signatureAlgorithm],
            allowedDigestAlgorithms: [digestAlgorithm],
            allowedCanonicalizationAlgorithms: [canonicalizationAlgorithm],
            requiredTransforms: [],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: 3072,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false,
            allowContentIdReferences: false)
            .WithKeyConstraints(XmlKeyConstraintPolicy.StrictClassical);

        return new Iso20022SignatureProfile(underlying, signatureAlgorithm, digestAlgorithm, canonicalizationAlgorithm);
    }
}

/// <summary>Options controlling dual-reference ISO 20022 envelope signing.</summary>
public sealed class Iso20022SigningOptions
{
    /// <summary>Gets the default signing options using <see cref="Iso20022SignatureProfile.RsaSha256ExcC14nV1"/>.</summary>
    public static Iso20022SigningOptions Default { get; } = new();

    /// <summary>Gets or initializes the immutable ISO 20022 signature profile.</summary>
    public Iso20022SignatureProfile Profile
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = Iso20022SignatureProfile.RsaSha256ExcC14nV1;

    /// <summary>Gets or initializes bounded XML security resource limits.</summary>
    public XmlSecurityLimits Limits
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = XmlSecurityLimits.Default;

    /// <summary>Gets or initializes envelope validation options enforced before signing.</summary>
    public Iso20022EnvelopeValidationOptions EnvelopeOptions
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = Iso20022EnvelopeValidationOptions.Default;
}

/// <summary>Options controlling XSW-safe dual-reference ISO 20022 envelope verification.</summary>
public sealed class Iso20022VerificationOptions
{
    /// <summary>Gets the default verification options using <see cref="Iso20022SignatureProfile.RsaSha256ExcC14nV1"/>.</summary>
    public static Iso20022VerificationOptions Default { get; } = new();

    /// <summary>Gets or initializes the immutable ISO 20022 signature profile.</summary>
    public Iso20022SignatureProfile Profile
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = Iso20022SignatureProfile.RsaSha256ExcC14nV1;

    /// <summary>Gets or initializes bounded XML security resource limits.</summary>
    public XmlSecurityLimits Limits
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = XmlSecurityLimits.Default;

    /// <summary>Gets or initializes envelope validation options enforced strictly over the envelope structure and verified canonical slices.</summary>
    public Iso20022EnvelopeValidationOptions EnvelopeOptions
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = Iso20022EnvelopeValidationOptions.Default;

    /// <summary>Gets or initializes whether <c>AppHdr/MsgDefIdr</c> must match the <c>&lt;Document&gt;</c> namespace definition ID. Defaults to <see langword="true"/>.</summary>
    public bool RequireMsgDefIdrMatch { get; init; } = true;
}

/// <summary>
/// Owns the strictly verified canonical <c>&lt;AppHdr&gt;</c> and <c>&lt;Document&gt;</c> slices produced after
/// full dual-reference XMLDSig verification and XSW/slot enforcement. Disposing zeroes and returns all rented buffers.
/// </summary>
public sealed class Iso20022VerifiedEnvelope : IDisposable
{
    private readonly VerifiedXmlSignatureBundle _bundle;
    private bool _disposed;

    /// <summary>Gets the profile name under which the envelope was authenticated.</summary>
    public string ProfileName => _bundle.ProfileName;

    /// <summary>Gets the trusted signer metadata.</summary>
    public XmlVerifiedSigner Signer => _bundle.Signer;

    /// <summary>Gets the verified canonical <c>&lt;AppHdr&gt;</c> selection.</summary>
    public VerifiedXmlSelection AppHdrSelection
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _appHdrSelection;
        }
    }

    /// <summary>Gets the verified canonical <c>&lt;Document&gt;</c> selection.</summary>
    public VerifiedXmlSelection DocumentSelection
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _documentSelection;
        }
    }

    /// <summary>Gets the <c>&lt;AppHdr&gt;</c> metadata parsed exclusively from the verified canonical slice.</summary>
    public Iso20022MessageHeader Header { get; }

    /// <summary>Gets the <c>&lt;Document&gt;</c> metadata parsed exclusively from the verified canonical slice.</summary>
    public Iso20022DocumentMetadata DocumentMetadata { get; }

    private readonly VerifiedXmlSelection _appHdrSelection;
    private readonly VerifiedXmlSelection _documentSelection;

    internal Iso20022VerifiedEnvelope(
        VerifiedXmlSignatureBundle bundle,
        VerifiedXmlSelection appHdrSelection,
        VerifiedXmlSelection documentSelection,
        Iso20022MessageHeader header,
        Iso20022DocumentMetadata documentMetadata)
    {
        _bundle = bundle;
        _appHdrSelection = appHdrSelection;
        _documentSelection = documentSelection;
        Header = header;
        DocumentMetadata = documentMetadata;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _bundle.Dispose();
    }
}

/// <summary>Signs ISO 20022 Business Message envelopes binding both <c>&lt;AppHdr&gt;</c> and <c>&lt;Document&gt;</c> with unique <c>Id</c> attributes.</summary>
public static class Iso20022Signer
{
    /// <summary>
    /// Validates strict UTF-8 without BOM, verifies envelope structure (single <c>&lt;AppHdr&gt;</c> and single <c>&lt;Document&gt;</c>
    /// each carrying an <c>Id</c> attribute), and emits a dual-reference <c>&lt;ds:Signature&gt;</c> directly inside the envelope root.
    /// </summary>
    public static async ValueTask<byte[]> SignEnvelopeAsync(
        ReadOnlyMemory<byte> utf8Envelope,
        XmlSigningCredentials credentials,
        Iso20022SigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        Iso20022SigningOptions opts = options ?? Iso20022SigningOptions.Default;

        var preSignEnvelopeOpts = new Iso20022EnvelopeValidationOptions
        {
            CharacterSet = opts.EnvelopeOptions.CharacterSet,
            AllowMultilineAddressFields = opts.EnvelopeOptions.AllowMultilineAddressFields,
            CodeListProvider = opts.EnvelopeOptions.CodeListProvider,
            DecimalOptions = opts.EnvelopeOptions.DecimalOptions,
            CompiledSchema = opts.EnvelopeOptions.CompiledSchema,
            SchemaValidationOptions = opts.EnvelopeOptions.SchemaValidationOptions,
            MaxDocumentBytes = opts.EnvelopeOptions.MaxDocumentBytes,
            MaxDepth = opts.EnvelopeOptions.MaxDepth,
            MaxDiagnostics = opts.EnvelopeOptions.MaxDiagnostics,
            ValidateDecimals = opts.EnvelopeOptions.ValidateDecimals,
            ValidateDateTimeTimezone = opts.EnvelopeOptions.ValidateDateTimeTimezone,
            ValidateCharacterSet = opts.EnvelopeOptions.ValidateCharacterSet,
            ValidateCodeLists = opts.EnvelopeOptions.ValidateCodeLists,
            RequireMsgDefIdrMatch = opts.EnvelopeOptions.RequireMsgDefIdrMatch,
            AllowSignatureElement = false,
            AdditionalCriticalElements = opts.EnvelopeOptions.AdditionalCriticalElements,
        };

        Iso20022EnvelopeValidationResult validated = Iso20022EnvelopeReader.ValidateEnvelope(utf8Envelope.Span, preSignEnvelopeOpts);
        if (!validated.IsValid)
            throw Iso20022ValidationException.FromDiagnostic(validated.Diagnostics[0]);

        Iso20022EnvelopeReader.EnvelopeStructureInfo info =
            Iso20022EnvelopeReader.InspectEnvelopeStructure(utf8Envelope.Span, preSignEnvelopeOpts);

        if (info.HasSignature)
            throw new Iso20022ValidationException(Iso20022ErrorCode.DuplicateEnvelopeSection, "Envelope already contains a <ds:Signature> element.");

        if (string.IsNullOrEmpty(info.AppHdrId))
            throw new Iso20022ValidationException(Iso20022ErrorCode.MalformedEnvelope, "<AppHdr> must carry a unique Id attribute for dual-reference signing.");
        if (string.IsNullOrEmpty(info.DocumentId))
            throw new Iso20022ValidationException(Iso20022ErrorCode.MalformedEnvelope, "<Document> must carry a unique Id attribute for dual-reference signing.");
        if (string.Equals(info.AppHdrId, info.DocumentId, StringComparison.Ordinal))
            throw new Iso20022ValidationException(Iso20022ErrorCode.MalformedEnvelope, "<AppHdr> and <Document> must have distinct Id attributes.");

        var rootName = new XmlExpandedName(info.RootLocalName, info.RootNamespaceUri);
        var appHdrSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName(Iso20022Constants.AppHdrElementName, info.AppHdrNamespaceUri),
            XmlIdAttributeRule.Id,
            expectedAncestorPath: [rootName]);
        var docSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName(Iso20022Constants.DocumentElementName, info.DocumentNamespaceUri),
            XmlIdAttributeRule.Id,
            expectedAncestorPath: [rootName]);
        var placementParent = XmlTargetSelector.ForElement(rootName);

        var xmlSigningOptions = new XmlSigningOptions
        {
            Profile = opts.Profile.UnderlyingProfile,
            Limits = opts.Limits,
            SignatureAlgorithmUri = opts.Profile.UnderlyingProfile.OutboundSignatureAlgorithmUri,
            DigestAlgorithm = opts.Profile.DefaultDigestAlgorithm,
            CanonicalizationAlgorithm = opts.Profile.DefaultCanonicalizationAlgorithm,
        };

        return await XmlStreamingSignature.SignMultiReferenceAsync(
            utf8Envelope,
            [appHdrSelector, docSelector],
            placementParent,
            credentials,
            detachedResources: null,
            xmlSigningOptions,
            cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Verifies dual-reference ISO 20022 XMLDSig signatures with strict envelope slot checks,
/// unsigned <c>&lt;Document&gt;</c> injection detection, duplicate <c>Id</c> rejection,
/// BAH-Document swap (XSW) detection, and critical-element hardening.
/// </summary>
public static class Iso20022Verifier
{
    /// <summary>
    /// Verifies a signed ISO 20022 envelope fail-closed and returns an <see cref="Iso20022VerifiedEnvelope"/>
    /// owning ONLY the strictly verified canonical <c>&lt;AppHdr&gt;</c> and <c>&lt;Document&gt;</c> slices.
    /// </summary>
    public static async ValueTask<Iso20022VerifiedEnvelope> VerifyEnvelopeAsync(
        ReadOnlyMemory<byte> signedUtf8Envelope,
        IXmlSignerTrustPolicy trustPolicy,
        Iso20022VerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        Iso20022VerificationOptions opts = options ?? Iso20022VerificationOptions.Default;

        // Step 1: Strict UTF-8 no-BOM + structural slot check (exactly 1 AppHdr, 1 Document, 1 ds:Signature, 0 unexpected siblings, 0 comments/PIs in critical elements)
        Iso20022EnvelopeReader.EnvelopeStructureInfo info =
            Iso20022EnvelopeReader.InspectEnvelopeStructure(signedUtf8Envelope.Span, opts.EnvelopeOptions, treatDuplicateDocumentAsInjection: true);

        if (!info.HasSignature)
            throw new Iso20022ValidationException(Iso20022ErrorCode.SignatureVerificationFailed, "Signed ISO 20022 envelope is missing <ds:Signature>.");
        if (info.SignatureCount != 1)
            throw new Iso20022ValidationException(Iso20022ErrorCode.DuplicateEnvelopeSection, "Signed ISO 20022 envelope must contain exactly one <ds:Signature>.");
        if (string.IsNullOrEmpty(info.AppHdrId) || string.IsNullOrEmpty(info.DocumentId))
            throw new Iso20022ValidationException(Iso20022ErrorCode.SignatureVerificationFailed, "Both <AppHdr> and <Document> must carry unique Id attributes.");
        if (string.Equals(info.AppHdrId, info.DocumentId, StringComparison.Ordinal))
            throw new Iso20022ValidationException(Iso20022ErrorCode.EnvelopeSwapDetected, "<AppHdr> and <Document> share a duplicate Id attribute.");

        var rootName = new XmlExpandedName(info.RootLocalName, info.RootNamespaceUri);
        var appHdrSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName(Iso20022Constants.AppHdrElementName, info.AppHdrNamespaceUri),
            XmlIdAttributeRule.Id,
            expectedAncestorPath: [rootName]);
        var docSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName(Iso20022Constants.DocumentElementName, info.DocumentNamespaceUri),
            XmlIdAttributeRule.Id,
            expectedAncestorPath: [rootName]);
        var signatureParent = XmlTargetSelector.ForElement(rootName);

        XmlExpectedReference[] expectedRefs =
        [
            XmlExpectedReference.ForIdentifiedElement(appHdrSelector),
            XmlExpectedReference.ForIdentifiedElement(docSelector),
        ];

        var verifyOptions = new XmlVerificationOptions
        {
            Profile = opts.Profile.UnderlyingProfile,
            Limits = opts.Limits,
        };

        // Step 2: Cryptographically verify BOTH references in their exact expected ancestor slots
        VerifiedXmlSignatureBundle bundle = await XmlStreamingSignature.VerifyMultiReferenceAsync(
            signedUtf8Envelope,
            expectedRefs,
            signatureParent,
            trustPolicy,
            verifyOptions,
            cancellationToken).ConfigureAwait(false);

        try
        {
            if (bundle.References.Count != 2)
                throw new Iso20022ValidationException(Iso20022ErrorCode.SignatureVerificationFailed, "Expected exactly two verified XMLDSig references (<AppHdr> and <Document>).");

            VerifiedXmlSelection? appHdrSel = null;
            VerifiedXmlSelection? docSel = null;

            for (int i = 0; i < bundle.References.Count; i++)
            {
                VerifiedXmlReference vref = bundle.References[i];
                if (vref.Kind != XmlReferenceKind.SameDocumentXml || vref.XmlSelection is null)
                    throw new Iso20022ValidationException(Iso20022ErrorCode.SignatureVerificationFailed, "Expected same-document XML verified reference.");

                VerifiedXmlSelection sel = vref.XmlSelection;
                if (string.Equals(sel.TargetName.Name, Iso20022Constants.AppHdrElementName, StringComparison.Ordinal) &&
                    string.Equals(sel.TargetName.Namespace, info.AppHdrNamespaceUri, StringComparison.Ordinal) &&
                    string.Equals(sel.TargetId, info.AppHdrId, StringComparison.Ordinal))
                {
                    if (appHdrSel is not null)
                        throw new Iso20022ValidationException(Iso20022ErrorCode.EnvelopeSwapDetected, "Duplicate <AppHdr> reference detected.");
                    appHdrSel = sel;
                }
                else if (string.Equals(sel.TargetName.Name, Iso20022Constants.DocumentElementName, StringComparison.Ordinal) &&
                         string.Equals(sel.TargetName.Namespace, info.DocumentNamespaceUri, StringComparison.Ordinal) &&
                         string.Equals(sel.TargetId, info.DocumentId, StringComparison.Ordinal))
                {
                    if (docSel is not null)
                        throw new Iso20022ValidationException(Iso20022ErrorCode.EnvelopeSwapDetected, "Duplicate <Document> reference detected.");
                    docSel = sel;
                }
                else
                {
                    throw new Iso20022ValidationException(Iso20022ErrorCode.EnvelopeSwapDetected, "Verified XMLDSig reference does not match expected <AppHdr> or <Document> envelope slot.");
                }
            }

            if (appHdrSel is null || docSel is null)
                throw new Iso20022ValidationException(Iso20022ErrorCode.EnvelopeSwapDetected, "Both <AppHdr> and <Document> slots must be independently verified.");

            // Step 3: Re-parse strictly from the verified canonical slices (NEVER from unverified input!)
            byte[]? verifiedAppHdrBytes = null;
            byte[]? verifiedDocBytes = null;
            try
            {
                verifiedAppHdrBytes = appHdrSel.ToUtf8Bytes();
                verifiedDocBytes = docSel.ToUtf8Bytes();
                using var envelopeBuffer = new XmlPooledBufferWriter(
                    initialCapacity: verifiedAppHdrBytes.Length + verifiedDocBytes.Length + 128,
                    zeroBuffersOnDispose: true);
                WriteCanonicalEnvelope(envelopeBuffer, info.RootLocalName, info.RootNamespaceUri, verifiedAppHdrBytes, verifiedDocBytes);
                Iso20022EnvelopeValidationOptions postVerifyOpts = new()
                {
                    CharacterSet = opts.EnvelopeOptions.CharacterSet,
                    AllowMultilineAddressFields = opts.EnvelopeOptions.AllowMultilineAddressFields,
                    CodeListProvider = opts.EnvelopeOptions.CodeListProvider,
                    DecimalOptions = opts.EnvelopeOptions.DecimalOptions,
                    CompiledSchema = opts.EnvelopeOptions.CompiledSchema,
                    SchemaValidationOptions = opts.EnvelopeOptions.SchemaValidationOptions,
                    MaxDocumentBytes = opts.EnvelopeOptions.MaxDocumentBytes,
                    MaxDepth = opts.EnvelopeOptions.MaxDepth,
                    MaxDiagnostics = opts.EnvelopeOptions.MaxDiagnostics,
                    ValidateDecimals = opts.EnvelopeOptions.ValidateDecimals,
                    ValidateDateTimeTimezone = opts.EnvelopeOptions.ValidateDateTimeTimezone,
                    ValidateCharacterSet = opts.EnvelopeOptions.ValidateCharacterSet,
                    ValidateCodeLists = opts.EnvelopeOptions.ValidateCodeLists,
                    RequireMsgDefIdrMatch = opts.RequireMsgDefIdrMatch,
                    AllowSignatureElement = false,
                    AdditionalCriticalElements = opts.EnvelopeOptions.AdditionalCriticalElements,
                };

                Iso20022EnvelopeValidationResult validated = Iso20022EnvelopeReader.ValidateEnvelope(envelopeBuffer.WrittenSpan, postVerifyOpts);
                if (!validated.IsValid)
                    throw Iso20022ValidationException.FromDiagnostic(validated.Diagnostics[0]);

                return new Iso20022VerifiedEnvelope(bundle, appHdrSel, docSel, validated.Header!, validated.Document!);
            }
            finally
            {
                if (verifiedAppHdrBytes is not null)
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(verifiedAppHdrBytes);
                if (verifiedDocBytes is not null)
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(verifiedDocBytes);
            }
        }
        catch
        {
            bundle.Dispose();
            throw;
        }
    }

    private static void WriteCanonicalEnvelope(
        XmlPooledBufferWriter buffer,
        string rootLocalName,
        string rootNamespaceUri,
        ReadOnlySpan<byte> verifiedAppHdr,
        ReadOnlySpan<byte> verifiedDoc)
    {
        using var writer = new Utf8XmlWriter(buffer, new XmlWriterOptions { NamespaceMode = true, LexicalMode = true });
        writer.StartElement(rootLocalName);
        if (!string.IsNullOrEmpty(rootNamespaceUri))
            writer.Attribute("xmlns", rootNamespaceUri);
        writer.WriteRawUtf8(verifiedAppHdr);
        writer.WriteRawUtf8(verifiedDoc);
        writer.EndElement();
        writer.Complete();
    }
}
