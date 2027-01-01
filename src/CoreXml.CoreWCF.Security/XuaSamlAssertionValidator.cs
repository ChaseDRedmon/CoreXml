using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using CoreXml.Internal;
using System.Text;
using System.Xml;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Tokens.Saml2;

namespace CoreXml.CoreWCF.Security;

/// <summary>Controls whether SAML 2.0 XMLDSig verification runs once natively or with a secondary IdentityModel verification pass.</summary>
public enum XuaVerificationMode
{
    /// <summary>
    /// Verifies XMLDSig once natively via <see cref="XmlEnvelopedSignature"/> over the original UTF-8 wire bytes,
    /// then validates SAML 2.0 token policy and claims via <see cref="Saml2SecurityTokenHandler"/> over only the verified assertion bytes.
    /// </summary>
    SingleVerify = 1,

    /// <summary>
    /// Verifies XMLDSig natively via <see cref="XmlEnvelopedSignature"/> and additionally executes
    /// <see cref="Saml2SecurityTokenHandler"/>'s own XMLDSig signature check over the verified assertion bytes.
    /// </summary>
    DualVerify = 2,
}

/// <summary>Permitted SAML 2.0 <c>SubjectConfirmation/@Method</c> profiles.</summary>
[Flags]
public enum Saml2SubjectConfirmationMethods
{
    /// <summary>No confirmation method permitted.</summary>
    None = 0,

    /// <summary>SAML 2.0 Bearer confirmation (<c>urn:oasis:names:tc:SAML:2.0:cm:bearer</c>).</summary>
    Bearer = 1,

    /// <summary>SAML 2.0 Holder-of-Key confirmation (<c>urn:oasis:names:tc:SAML:2.0:cm:holder-of-key</c>) requiring cryptographic proof of possession.</summary>
    HolderOfKey = 2,

    /// <summary>SAML 2.0 Sender-Vouches confirmation (<c>urn:oasis:names:tc:SAML:2.0:cm:sender-vouches</c>) requiring attesting SOAP message signature coverage.</summary>
    SenderVouches = 4,
}

/// <summary>Permitted proof-of-possession sources for SAML 2.0 Holder-of-Key confirmation.</summary>
[Flags]
public enum HolderOfKeyProofSources
{
    /// <summary>No proof-of-possession source permitted.</summary>
    None = 0,

    /// <summary>Matches the verified WS-Security SOAP message signature key against <c>SubjectConfirmationData/ds:KeyInfo</c>.</summary>
    SoapMessageSignature = 1,

    /// <summary>Matches the verified mutual-TLS client certificate against <c>SubjectConfirmationData/ds:KeyInfo</c>.</summary>
    TlsClientCertificate = 2,
}

/// <summary>
/// Cryptographic proof-of-possession and attesting-entity evidence supplied to <see cref="XuaSamlAssertionValidator"/>
/// when validating SAML 2.0 Holder-of-Key or Sender-Vouches assertions.
/// </summary>
public sealed class XuaProofOfPossession
{
    /// <summary>Gets or initializes the verified WS-Security SOAP message signer summary, if the SOAP envelope carried a verified message signature.</summary>
    public XmlVerifiedSigner? SoapMessageSigner { get; init; }

    /// <summary>Gets or initializes the verified WS-Security SOAP message signing certificate, if available (borrowed; caller retains disposal ownership).</summary>
    public X509Certificate2? SoapMessageSignerCertificate { get; init; }

    /// <summary>Gets or initializes the verified mutual-TLS client certificate from the transport connection, if present (borrowed; caller retains disposal ownership).</summary>
    public X509Certificate2? TlsClientCertificate { get; init; }

    /// <summary>Gets or initializes the set of SAML 2.0 assertion <c>ID</c> values directly covered by the verified SOAP message signature.</summary>
    public IReadOnlyCollection<string>? SignedAssertionIds { get; init; }

    /// <summary>Gets or initializes whether the verified SOAP message signature covered a <c>wsse:SecurityTokenReference</c> bound to the assertion.</summary>
    public bool HasSignedAssertionReference { get; init; }
}

/// <summary>Configuration for IHE XUA SAML 2.0 assertion validation before CoreWCF dispatch.</summary>
public sealed class XuaSamlValidationOptions
{
    private readonly XmlSecurityLimits _limits = XmlSecurityLimits.Default;
    private readonly ImmutableArray<string> _validIssuers = [];
    private readonly ImmutableArray<string> _validAudiences = [];
    private readonly ImmutableArray<string> _protectedPathPrefixes = [];

    /// <summary>Gets or initializes the required signer trust policy (pinned certificates, key rotation set, or X.509 chain).</summary>
    public required IXmlSignerTrustPolicy SignerTrustPolicy { get; init; }

    /// <summary>Gets or initializes the exact allowlisted SAML 2.0 issuer URI(s).</summary>
    public required IReadOnlyList<string> ValidIssuers
    {
        get => _validIssuers;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _validIssuers = ValidateNonEmptyStrings(value, nameof(ValidIssuers));
        }
    }

    /// <summary>Gets or initializes the exact allowlisted SAML 2.0 audience URI(s) (strict ordinal match; no trailing-slash normalization).</summary>
    public required IReadOnlyList<string> ValidAudiences
    {
        get => _validAudiences;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _validAudiences = ValidateNonEmptyStrings(value, nameof(ValidAudiences));
        }
    }

    /// <summary>Gets or initializes the bounded, atomic replay cache (default: <see cref="BoundedMemoryReplayCache"/>).</summary>
    public IXmlReplayCache ReplayCache { get; init; } = new BoundedMemoryReplayCache();

    /// <summary>Gets or initializes the bounded resource limits enforced on SOAP envelopes and SAML assertions.</summary>
    public XmlSecurityLimits Limits
    {
        get => _limits;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _limits = value;
        }
    }

    /// <summary>Gets or initializes the allowed clock skew for SAML lifetime and IssueInstant checks (default: <see cref="TimeSpan.Zero"/>).</summary>
    public TimeSpan ClockSkew { get; init; } = TimeSpan.Zero;

    /// <summary>Gets or initializes the maximum permitted SAML 2.0 assertion lifetime (<c>Conditions/@NotOnOrAfter - Conditions/@NotBefore</c>, default: 1 hour, max 24 hours).</summary>
    public TimeSpan MaxAssertionLifetime { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Gets or initializes the clock provider used for SAML lifetime and replay checks (default: <see cref="TimeProvider.System"/>).</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Gets or initializes the expected SOAP 1.2 <c>s:role</c> attribute on <c>wsse:Security</c> (<see langword="null"/> requires no <c>s:role</c> attribute).</summary>
    public string? ExpectedSecurityHeaderRole { get; init; }

    /// <summary>Gets or initializes whether <c>wsse:Security</c> must declare <c>s:mustUnderstand="1"</c> (default <see langword="true"/>).</summary>
    public bool RequireMustUnderstand { get; init; } = true;

    /// <summary>
    /// Gets or initializes whether <see cref="XuaSoapSecurityMiddleware"/> removes the verified <c>wsse:Security</c> header
    /// before forwarding the SOAP envelope to downstream CoreWCF dispatch (default <see langword="true"/>).
    /// When <see langword="false"/>, the raw <c>wsse:Security</c> header is replaced with a canonical <c>wsse:Security</c> element
    /// containing strictly the canonical verified <c>saml:Assertion</c> bytes.
    /// </summary>
    public bool StripVerifiedSecurityHeader { get; init; } = true;

    /// <summary>Gets or initializes an optional expected <c>SubjectConfirmationData/@Recipient</c> URI.</summary>
    public string? ExpectedRecipient { get; init; }

    /// <summary>Gets or initializes an optional expected <c>SubjectConfirmationData/@InResponseTo</c> correlation identifier.</summary>
    public string? ExpectedInResponseTo { get; init; }

    /// <summary>Gets or initializes the authentication type assigned to the resulting <see cref="ClaimsPrincipal"/> (default: <c>"IheXuaSaml2"</c>).</summary>
    public string AuthenticationType { get; init; } = "IheXuaSaml2";

    /// <summary>Gets or initializes whether to run single native XMLDSig verification or dual verification (default: <see cref="XuaVerificationMode.SingleVerify"/>).</summary>
    public XuaVerificationMode VerificationMode { get; init; } = XuaVerificationMode.SingleVerify;

    /// <summary>
    /// Gets or initializes the permitted SAML 2.0 subject confirmation method(s) (default: <see cref="Saml2SubjectConfirmationMethods.Bearer"/>).
    /// Opt in to <see cref="Saml2SubjectConfirmationMethods.HolderOfKey"/> and/or <see cref="Saml2SubjectConfirmationMethods.SenderVouches"/> explicitly.
    /// </summary>
    public Saml2SubjectConfirmationMethods AllowedSubjectConfirmationMethods { get; init; } = Saml2SubjectConfirmationMethods.Bearer;

    /// <summary>
    /// Gets or initializes the permitted proof-of-possession sources when validating Holder-of-Key assertions
    /// (default: <see cref="HolderOfKeyProofSources.SoapMessageSignature"/> | <see cref="HolderOfKeyProofSources.TlsClientCertificate"/>).
    /// </summary>
    public HolderOfKeyProofSources AllowedHolderOfKeyProofSources { get; init; } =
        HolderOfKeyProofSources.SoapMessageSignature | HolderOfKeyProofSources.TlsClientCertificate;

    /// <summary>Gets or initializes the comparison mode for Holder-of-Key <c>ds:KeyInfo</c> verification (default: <see cref="XmlKeyInfoMatchMode.PublicKey"/>).</summary>
    public XmlKeyInfoMatchMode HolderOfKeyMatchMode { get; init; } = XmlKeyInfoMatchMode.PublicKey;

    /// <summary>
    /// Gets or initializes an optional separate trust policy applied to the attesting entity's SOAP message signing certificate
    /// when validating <see cref="Saml2SubjectConfirmationMethods.SenderVouches"/> assertions.
    /// </summary>
    public IXmlSignerTrustPolicy? SenderVouchesAttestingEntityTrustPolicy { get; init; }

    /// <summary>
    /// Gets or initializes the optional XMLDSig profile governing SAML 2.0 assertion signature verification.
    /// When omitted, defaults to <see cref="XmlSignatureProfile.Saml2EnvelopedRsaSha256V1"/>.
    /// Must enforce <see cref="XmlIdAttributeRule.SamlId"/>, single same-document <c>#ID</c> reference,
    /// and <c>[EnvelopedSignature, ExclusiveC14n10WithoutComments]</c> transforms.
    /// </summary>
    public XmlSignatureProfile? SignatureProfile { get; init; }

    /// <summary>
    /// Gets or initializes an optional key-strength policy enforced against the attesting entity's SOAP message
    /// signing certificate for <see cref="Saml2SubjectConfirmationMethods.SenderVouches"/> assertions.
    /// Defaults to the active <see cref="SignatureProfile"/>'s <see cref="XmlSignatureProfile.KeyConstraints"/>.
    /// </summary>
    public XmlKeyConstraintPolicy? SenderVouchesKeyConstraints { get; init; }

    /// <summary>Gets or initializes an optional admission gate bounding concurrent validation operations.</summary>
    public XmlSecurityAdmissionGate? AdmissionGate { get; init; }

    /// <summary>Gets or initializes optional request path prefixes protected by the middleware (empty protects all POST paths).</summary>
    public IReadOnlyList<string> ProtectedPathPrefixes
    {
        get => _protectedPathPrefixes;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var builder = ImmutableArray.CreateBuilder<string>();
            foreach (string p in value)
            {
                if (string.IsNullOrWhiteSpace(p) || p[0] != '/')
                    throw new ArgumentException("Protected path prefixes must start with '/'.", nameof(value));
                string normalized = p.Length > 1 ? p.TrimEnd('/') : p;
                if (normalized.Length == 0)
                    normalized = "/";
                builder.Add(normalized);
            }
            _protectedPathPrefixes = builder.ToImmutable();
        }
    }

    /// <summary>Gets or initializes an optional privacy-safe audit callback invoked for every accepted or rejected request.</summary>
    public Action<SoapSecurityAuditEvent>? AuditCallback { get; init; }

    private static ImmutableArray<string> ValidateNonEmptyStrings(IReadOnlyList<string> items, string paramName)
    {
        var builder = ImmutableArray.CreateBuilder<string>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(items[i]))
                throw new ArgumentException("Collection cannot contain null or whitespace entries.", paramName);
            builder.Add(items[i]);
        }
        if (builder.Count == 0)
            throw new ArgumentException("At least one entry is required.", paramName);
        return builder.ToImmutable();
    }
}

/// <summary>
/// Immutable authenticated identity context produced by <see cref="XuaSamlAssertionValidator"/> and attached to
/// <c>HttpContext.Features</c> and <c>HttpContext.User</c> prior to CoreWCF dispatch.
/// Application authorization must read claims exclusively from <see cref="Principal"/>, never from deserialized SOAP DTOs.
/// </summary>
public sealed class AuthenticatedXuaContext
{
    /// <summary>Gets the verified SAML 2.0 Assertion <c>ID</c>.</summary>
    public string AssertionId { get; }

    /// <summary>Gets the verified SAML 2.0 <c>Issuer</c>.</summary>
    public string Issuer { get; }

    /// <summary>Gets the verified cryptographic signer identity.</summary>
    public XmlVerifiedSigner Signer { get; }

    /// <summary>Gets the authenticated <see cref="ClaimsPrincipal"/> projected exclusively from the verified SAML 2.0 assertion.</summary>
    public ClaimsPrincipal Principal { get; }

    /// <summary>Gets the validated <c>Conditions/@NotBefore</c> UTC timestamp.</summary>
    public DateTimeOffset NotBeforeUtc { get; }

    /// <summary>Gets the validated <c>Conditions/@NotOnOrAfter</c> UTC timestamp.</summary>
    public DateTimeOffset NotOnOrAfterUtc { get; }

    /// <summary>Gets the SHA-256 hex digest of the replay key recorded for this assertion.</summary>
    public string ReplayKeyHashSha256 { get; }

    /// <summary>Gets the verified SAML 2.0 subject confirmation method satisfied by this assertion.</summary>
    public Saml2SubjectConfirmationMethods ConfirmationMethod { get; }

    /// <summary>Gets whether the SOAP <c>Body</c> was cryptographically protected by this validation step (always <see langword="false"/> for XUA assertion-only validation).</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Public API instance property preserved for contract compatibility.")]
    public bool SoapBodyIsProtected => false;

    internal string? VerifiedSignatureAlgorithmUri { get; }

    internal XmlAlgorithmSecurityTier? VerifiedSecurityTier { get; }

    internal AuthenticatedXuaContext(
        string assertionId,
        string issuer,
        XmlVerifiedSigner signer,
        ClaimsPrincipal principal,
        DateTimeOffset notBeforeUtc,
        DateTimeOffset notOnOrAfterUtc,
        string replayKeyHashSha256,
        Saml2SubjectConfirmationMethods confirmationMethod = Saml2SubjectConfirmationMethods.Bearer,
        string? verifiedSignatureAlgorithmUri = null,
        XmlAlgorithmSecurityTier? verifiedSecurityTier = null)
    {
        AssertionId = assertionId;
        Issuer = issuer;
        Signer = signer;
        Principal = principal;
        NotBeforeUtc = notBeforeUtc;
        NotOnOrAfterUtc = notOnOrAfterUtc;
        ReplayKeyHashSha256 = replayKeyHashSha256;
        ConfirmationMethod = confirmationMethod;
        VerifiedSignatureAlgorithmUri = verifiedSignatureAlgorithmUri;
        VerifiedSecurityTier = verifiedSecurityTier;
    }
}

/// <summary>
/// Validates signed IHE XUA SAML 2.0 assertions (Bearer, Holder-of-Key, and Sender-Vouches) carried in SOAP 1.2
/// <c>wsse:Security</c> headers prior to CoreWCF dispatch while preserving original wire whitespace and namespace context.
/// </summary>
public sealed class XuaSamlAssertionValidator
{
    internal const string Soap12Namespace = "http://www.w3.org/2003/05/soap-envelope";
    internal const string WsseNamespace = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    internal const string Saml2Namespace = "urn:oasis:names:tc:SAML:2.0:assertion";
    private const string XmlDsigNamespace = "http://www.w3.org/2000/09/xmldsig#";
    private const string BearerConfirmationMethod = "urn:oasis:names:tc:SAML:2.0:cm:bearer";
    private const string HolderOfKeyConfirmationMethod = "urn:oasis:names:tc:SAML:2.0:cm:holder-of-key";
    private const string SenderVouchesConfirmationMethod = "urn:oasis:names:tc:SAML:2.0:cm:sender-vouches";

    private static ReadOnlySpan<byte> Soap12NamespaceUtf8 => "http://www.w3.org/2003/05/soap-envelope"u8;
    private static ReadOnlySpan<byte> WsseNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"u8;
    private static ReadOnlySpan<byte> WsuNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8;
    private static ReadOnlySpan<byte> XmlNamespaceUtf8 => "http://www.w3.org/XML/1998/namespace"u8;
    private static ReadOnlySpan<byte> Saml2NamespaceUtf8 => "urn:oasis:names:tc:SAML:2.0:assertion"u8;
    private static ReadOnlySpan<byte> XmlDsigNamespaceUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;
    private static ReadOnlySpan<byte> HolderOfKeyConfirmationMethodUtf8 => "urn:oasis:names:tc:SAML:2.0:cm:holder-of-key"u8;

    private static readonly XmlTargetSelector AssertionSelector = XmlTargetSelector.ForIdentifiedElement(
        new XmlExpandedName("Assertion", Saml2Namespace),
        XmlIdAttributeRule.SamlId,
        [
            new XmlExpandedName("Envelope", Soap12Namespace),
            new XmlExpandedName("Header", Soap12Namespace),
            new XmlExpandedName("Security", WsseNamespace),
        ]);

    private readonly XuaSamlValidationOptions _options;
    private readonly XmlSignatureProfile _signatureProfile;
    private readonly string[] _validAlgorithms;
    private readonly Saml2SecurityTokenHandler _handler;
    private readonly XmlReaderSettings _xmlReaderSettings;
    private readonly TokenValidationParameters _singleVerifyParameters;

    /// <summary>Initializes a new <see cref="XuaSamlAssertionValidator"/>.</summary>
    public XuaSamlAssertionValidator(XuaSamlValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.SignerTrustPolicy, nameof(options));
        ArgumentNullException.ThrowIfNull(options.ReplayCache, nameof(options));
        ArgumentNullException.ThrowIfNull(options.TimeProvider, nameof(options));
        if (options.ClockSkew < TimeSpan.Zero || options.ClockSkew > TimeSpan.FromMinutes(15))
            throw new ArgumentOutOfRangeException(nameof(options), "ClockSkew must be between 0 and 15 minutes.");
        if (options.MaxAssertionLifetime <= TimeSpan.Zero || options.MaxAssertionLifetime > TimeSpan.FromHours(24))
            throw new ArgumentOutOfRangeException(nameof(options), "MaxAssertionLifetime must be between 1 tick and 24 hours.");
        if (!Enum.IsDefined(options.VerificationMode))
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid VerificationMode.");
        if (options.AllowedSubjectConfirmationMethods == Saml2SubjectConfirmationMethods.None)
            throw new ArgumentOutOfRangeException(nameof(options), "At least one SAML 2.0 subject confirmation method must be allowed.");
        if (!Enum.IsDefined(options.HolderOfKeyMatchMode))
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid HolderOfKeyMatchMode.");
        if (string.IsNullOrWhiteSpace(options.AuthenticationType))
            throw new ArgumentException("AuthenticationType cannot be null or whitespace.", nameof(options));

        XmlSignatureProfile effectiveSigProfile = options.SignatureProfile ?? XmlSignatureProfile.Saml2EnvelopedRsaSha256V1;
        if (!effectiveSigProfile.IdAttributeRule.Equals(XmlIdAttributeRule.SamlId) ||
            !effectiveSigProfile.AllowSameDocumentIdReference ||
            effectiveSigProfile.AllowWholeDocumentReference ||
            effectiveSigProfile.AllowMultipleReferences ||
            effectiveSigProfile.RequiredTransforms.Count != 2 ||
            effectiveSigProfile.RequiredTransforms[0] != XmlTransformAlgorithm.EnvelopedSignature ||
            effectiveSigProfile.RequiredTransforms[1] != XmlTransformAlgorithm.ExclusiveC14n10WithoutComments)
        {
            throw new ArgumentException(
                "SignatureProfile must enforce SAML 2.0 ID matching, single same-document #ID reference, and [EnvelopedSignature, ExclusiveC14n10WithoutComments] transforms.",
                nameof(options));
        }

        _options = options;
        _signatureProfile = effectiveSigProfile;
        _validAlgorithms = [.. effectiveSigProfile.AllowedSignatureAlgorithmUris];
        _handler = new Saml2SecurityTokenHandler { MaximumTokenSizeInBytes = options.Limits.MaxInputBytes };
        _xmlReaderSettings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = options.Limits.MaxDecodedCharacters,
        };
        _singleVerifyParameters = new TokenValidationParameters
        {
            RequireSignedTokens = false,
            ValidateIssuerSigningKey = false,
            TryAllIssuerSigningKeys = false,
            ValidAlgorithms = _validAlgorithms,
            ValidateIssuer = true,
            ValidIssuers = options.ValidIssuers,
            ValidateAudience = true,
            ValidAudiences = options.ValidAudiences,
            RequireAudience = true,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidateLifetime = false,
            RequireExpirationTime = true,
            ClockSkew = options.ClockSkew,
            AuthenticationType = options.AuthenticationType,
        };
    }

    /// <summary>
    /// Validates a bounded SOAP 1.2 UTF-8 envelope containing an IHE XUA SAML 2.0 assertion.
    /// Fails closed on any structural, cryptographic, trust, SAML policy, or replay violation.
    /// </summary>
    public AuthenticatedXuaContext Validate(ReadOnlySpan<byte> soapEnvelopeUtf8, CancellationToken cancellationToken = default) =>
        ValidateCore(soapEnvelopeUtf8, proofOfPossession: null, out _, out _, cancellationToken);

    /// <summary>
    /// Validates a bounded SOAP 1.2 UTF-8 envelope containing an IHE XUA SAML 2.0 assertion using
    /// caller-supplied <paramref name="proofOfPossession"/> evidence for Holder-of-Key or Sender-Vouches confirmation.
    /// Fails closed on any structural, cryptographic, trust, proof-of-possession, SAML policy, or replay violation.
    /// </summary>
    public AuthenticatedXuaContext Validate(
        ReadOnlySpan<byte> soapEnvelopeUtf8,
        XuaProofOfPossession? proofOfPossession,
        CancellationToken cancellationToken = default) =>
        ValidateCore(soapEnvelopeUtf8, proofOfPossession, out _, out _, cancellationToken);

    internal AuthenticatedXuaContext ValidateCore(
        ReadOnlySpan<byte> soapEnvelopeUtf8,
        out string failedStage,
        out string? replayKeyHash,
        CancellationToken cancellationToken) =>
        ValidateCore(soapEnvelopeUtf8, proofOfPossession: null, out failedStage, out replayKeyHash, cancellationToken);

    internal AuthenticatedXuaContext ValidateCore(
        ReadOnlySpan<byte> soapEnvelopeUtf8,
        XuaProofOfPossession? proofOfPossession,
        out string failedStage,
        out string? replayKeyHash,
        CancellationToken cancellationToken) =>
        ValidateCoreInternal(soapEnvelopeUtf8, proofOfPossession, buildDispatchEnvelope: false, out failedStage, out replayKeyHash, out _, cancellationToken);

    internal AuthenticatedXuaContext ValidateCoreForDispatch(
        ReadOnlySpan<byte> soapEnvelopeUtf8,
        XuaProofOfPossession? proofOfPossession,
        out string failedStage,
        out string? replayKeyHash,
        out byte[] dispatchEnvelopeUtf8,
        CancellationToken cancellationToken)
    {
        AuthenticatedXuaContext ctx = ValidateCoreInternal(
            soapEnvelopeUtf8,
            proofOfPossession,
            buildDispatchEnvelope: true,
            out failedStage,
            out replayKeyHash,
            out byte[]? builtEnvelope,
            cancellationToken);
        dispatchEnvelopeUtf8 = builtEnvelope!;
        return ctx;
    }

    /// <summary>
    /// Validates a bounded SOAP 1.2 UTF-8 envelope containing an IHE XUA SAML 2.0 assertion asynchronously.
    /// Fails closed on any structural, cryptographic, trust, SAML policy, or replay violation.
    /// </summary>
    public ValueTask<AuthenticatedXuaContext> ValidateAsync(ReadOnlyMemory<byte> soapEnvelopeUtf8, CancellationToken cancellationToken = default) =>
        ValidateAsync(soapEnvelopeUtf8, proofOfPossession: null, cancellationToken);

    /// <summary>
    /// Validates a bounded SOAP 1.2 UTF-8 envelope containing an IHE XUA SAML 2.0 assertion asynchronously using
    /// caller-supplied <paramref name="proofOfPossession"/> evidence for Holder-of-Key or Sender-Vouches confirmation.
    /// Fails closed on any structural, cryptographic, trust, proof-of-possession, SAML policy, or replay violation.
    /// </summary>
    public async ValueTask<AuthenticatedXuaContext> ValidateAsync(
        ReadOnlyMemory<byte> soapEnvelopeUtf8,
        XuaProofOfPossession? proofOfPossession,
        CancellationToken cancellationToken = default)
    {
        try
        {
            (AuthenticatedXuaContext context, _, _, _) = await ValidateCoreInternalAsync(
                soapEnvelopeUtf8,
                proofOfPossession,
                buildDispatchEnvelope: false,
                cancellationToken).ConfigureAwait(false);
            return context;
        }
        catch (XuaStageException ex)
        {
            throw ex.SecurityException;
        }
    }

    internal ValueTask<AuthenticatedXuaContext> ValidateCoreAsync(
        ReadOnlyMemory<byte> soapEnvelopeUtf8,
        XuaProofOfPossession? proofOfPossession,
        CancellationToken cancellationToken) =>
        ValidateAsync(soapEnvelopeUtf8, proofOfPossession, cancellationToken);

    internal sealed class PreparedCombinedXuaValidation : IDisposable
    {
        private bool _disposed;
        internal PreparedXuaAssertion Inner { get; }

        internal PreparedCombinedXuaValidation(PreparedXuaAssertion inner) => Inner = inner;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CryptographicOperations.ZeroMemory(Inner.VerifiedAssertionBytes);
        }
    }

    internal PreparedCombinedXuaValidation PrepareCombinedValidation(
        ReadOnlySpan<byte> soapEnvelopeUtf8,
        XuaProofOfPossession? proofOfPossession,
        CancellationToken cancellationToken)
    {
        try
        {
            PreparedXuaAssertion prepared = PrepareVerifiedAssertion(
                soapEnvelopeUtf8,
                proofOfPossession,
                out _,
                out _,
                cancellationToken);
            return new PreparedCombinedXuaValidation(prepared);
        }
        catch (XuaStageException ex)
        {
            throw ex.SecurityException;
        }
    }

    internal async ValueTask<AuthenticatedXuaContext> CommitCombinedValidationAsync(
        PreparedCombinedXuaValidation prepared,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        XmlReplayCheckResult replayResult;
        try
        {
            replayResult = await _options.ReplayCache.CheckAndRecordAsync(
                prepared.Inner.ReplayKeyHash,
                prepared.Inner.ReplayExpiryUtc,
                prepared.Inner.NowUtc,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "CXML_XUA_REPLAY_CACHE_UNAVAILABLE", ex);
        }

        return CompleteValidatedAssertion(
            ReadOnlySpan<byte>.Empty,
            prepared.Inner,
            replayResult,
            buildDispatchEnvelope: false,
            out _);
    }

    internal ValueTask<(AuthenticatedXuaContext Context, string FailedStage, string? ReplayKeyHash, byte[]? DispatchEnvelopeUtf8)> ValidateCoreForDispatchAsync(
        ReadOnlyMemory<byte> soapEnvelopeUtf8,
        XuaProofOfPossession? proofOfPossession,
        CancellationToken cancellationToken) =>
        ValidateCoreInternalAsync(soapEnvelopeUtf8, proofOfPossession, buildDispatchEnvelope: true, cancellationToken);

    private AuthenticatedXuaContext ValidateCoreInternal(
        ReadOnlySpan<byte> soapEnvelopeUtf8,
        XuaProofOfPossession? proofOfPossession,
        bool buildDispatchEnvelope,
        out string failedStage,
        out string? replayKeyHash,
        out byte[]? dispatchEnvelopeUtf8,
        CancellationToken cancellationToken)
    {
        failedStage = "preflight";
        replayKeyHash = null;
        dispatchEnvelopeUtf8 = null;

        PreparedXuaAssertion prepared = PrepareVerifiedAssertion(
            soapEnvelopeUtf8,
            proofOfPossession,
            out failedStage,
            out replayKeyHash,
            cancellationToken);
        try
        {
            failedStage = "replay";
            XmlReplayCheckResult replayResult;
            bool requiresAsync = false;
            try
            {
                if (_options.ReplayCache is AsyncXmlReplayCacheAdapter asyncAdapter)
                {
                    if (!asyncAdapter.TryCheckAndRecord(prepared.ReplayKeyHash, prepared.ReplayExpiryUtc, prepared.NowUtc, out replayResult))
                        requiresAsync = true;
                }
                else
                {
                    replayResult = _options.ReplayCache.CheckAndRecord(prepared.ReplayKeyHash, prepared.ReplayExpiryUtc, prepared.NowUtc);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "CXML_XUA_REPLAY_CACHE_UNAVAILABLE", ex);
            }

            if (requiresAsync)
                throw new InvalidOperationException("The configured IXmlAsyncReplayCache requires asynchronous execution; call ValidateAsync instead.");

            AuthenticatedXuaContext ctx = CompleteValidatedAssertion(
                soapEnvelopeUtf8,
                prepared,
                replayResult,
                buildDispatchEnvelope,
                out dispatchEnvelopeUtf8);
            failedStage = "accepted";
            return ctx;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(prepared.VerifiedAssertionBytes);
        }
    }

    private async ValueTask<(AuthenticatedXuaContext Context, string FailedStage, string? ReplayKeyHash, byte[]? DispatchEnvelopeUtf8)> ValidateCoreInternalAsync(
        ReadOnlyMemory<byte> soapEnvelopeUtf8,
        XuaProofOfPossession? proofOfPossession,
        bool buildDispatchEnvelope,
        CancellationToken cancellationToken)
    {
        string stage = "preflight";
        string? replayKeyHash = null;
        PreparedXuaAssertion? prepared = null;
        try
        {
            PreparedXuaAssertion local = PrepareVerifiedAssertion(
                soapEnvelopeUtf8.Span,
                proofOfPossession,
                out stage,
                out replayKeyHash,
                cancellationToken);
            prepared = local;

            stage = "replay";
            XmlReplayCheckResult replayResult;
            try
            {
                replayResult = await _options.ReplayCache.CheckAndRecordAsync(
                    local.ReplayKeyHash,
                    local.ReplayExpiryUtc,
                    local.NowUtc,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "CXML_XUA_REPLAY_CACHE_UNAVAILABLE", ex);
            }

            AuthenticatedXuaContext ctx = CompleteValidatedAssertion(
                soapEnvelopeUtf8.Span,
                local,
                replayResult,
                buildDispatchEnvelope,
                out byte[]? dispatchEnvelopeUtf8);
            stage = "accepted";
            return (ctx, stage, replayKeyHash, dispatchEnvelopeUtf8);
        }
        catch (XmlSecurityException ex)
        {
            throw new XuaStageException(ex, stage, replayKeyHash);
        }
        finally
        {
            if (prepared is { } p)
                CryptographicOperations.ZeroMemory(p.VerifiedAssertionBytes);
        }
    }

    private PreparedXuaAssertion PrepareVerifiedAssertion(
        ReadOnlySpan<byte> soapEnvelopeUtf8,
        XuaProofOfPossession? proofOfPossession,
        out string failedStage,
        out string? replayKeyHash,
        CancellationToken cancellationToken)
    {
        failedStage = "preflight";
        replayKeyHash = null;

        if (soapEnvelopeUtf8.IsEmpty)
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_XUA_EMPTY_INPUT");
        if (soapEnvelopeUtf8.Length > _options.Limits.MaxInputBytes)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        using XmlSecurityAdmissionLease? lease = _options.AdmissionGate?.AcquireImmediate();
        cancellationToken.ThrowIfCancellationRequested();

        // Stage 1: Strict SOAP 1.2 + WS-Security header structure check (single Header, single Body,
        //          single wsse:Security with mustUnderstand & role, single direct saml:Assertion Version="2.0").
        SoapAssertionSpan assertionSpan = ValidateSoap12XuaStructure(soapEnvelopeUtf8, cancellationToken);

        // Stage 2: Native UTF-8 XMLDSig verification & trust policy enforcement over original wire bytes
        //          (or verified Sender-Vouches attesting signature coverage when assertion has no enveloped signature).
        failedStage = "signature";
        string expectedId;
        XmlVerifiedSigner verifiedSigner;
        byte[] verifiedAssertionBytes;
        bool assertionHadEnvelopedSignature = assertionSpan.HasEnvelopedSignature;
        string? verifiedSigAlgUri = null;
        XmlAlgorithmSecurityTier? verifiedSecurityTier = null;

        if (assertionHadEnvelopedSignature)
        {
            var verifyOptions = new XmlVerificationOptions
            {
                Profile = _signatureProfile,
                Limits = _options.Limits,
            };

            using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
                soapEnvelopeUtf8,
                AssertionSelector,
                _options.SignerTrustPolicy,
                verifyOptions,
                cancellationToken);

            expectedId = verified.TargetId
                ?? throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_MISSING_ASSERTION_ID");
            verifiedSigner = verified.Signer;
            verifiedSigAlgUri = verified.AlgorithmUri;
            verifiedSecurityTier = verified.SecurityTier;
            verifiedAssertionBytes = verified.ToUtf8Bytes();
        }
        else
        {
            // Unsigned assertion is ONLY permissible for Sender-Vouches vouched for by a verified SOAP message signature.
            if (!_options.AllowedSubjectConfirmationMethods.HasFlag(Saml2SubjectConfirmationMethods.SenderVouches))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_ASSERTION_NOT_SIGNED");
            if (proofOfPossession is null ||
                (proofOfPossession.SoapMessageSigner is null && proofOfPossession.SoapMessageSignerCertificate is null))
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_SV_MISSING_MESSAGE_SIGNATURE");
            }
            if (!HasSenderVouchesAssertionCoverage(proofOfPossession, assertionSpan.AssertionId))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_SV_ASSERTION_NOT_SIGNED");

            expectedId = assertionSpan.AssertionId;
            verifiedSigner = proofOfPossession.SoapMessageSigner
                ?? CreateSignerSummary(proofOfPossession.SoapMessageSignerCertificate!);
            verifiedAssertionBytes = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
                soapEnvelopeUtf8,
                new XmlCanonicalizationOptions
                {
                    Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                    TargetSelector = AssertionSelector,
                    Limits = _options.Limits,
                },
                cancellationToken);
        }

        // Stage 3: SAML 2.0 token policy & claim validation over ONLY the verified assertion bytes.
        failedStage = "token-policy";
        DateTimeOffset nowUtc = _options.TimeProvider.GetUtcNow();
        DateTime nowDateTimeUtc = nowUtc.UtcDateTime;

        bool ownershipTransferred = false;
        try
        {
            ValidateStrictSamlTimestamps(verifiedAssertionBytes, nowUtc, _options.ClockSkew, _options.Limits);

            (ClaimsPrincipal principal, Saml2SecurityToken samlToken) = ValidateSaml2TokenPolicy(
                soapEnvelopeUtf8,
                assertionSpan,
                verifiedAssertionBytes,
                expectedId,
                verifiedSigner,
                verifiedSigAlgUri,
                assertionHadEnvelopedSignature,
                nowDateTimeUtc);

            // Strict binding between XMLDSig-verified ID and SAML 2.0 assertion ID + subject confirmation.
            if (!string.Equals(samlToken.Id, expectedId, StringComparison.Ordinal))
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_ASSERTION_ID_MISMATCH");

            Saml2Assertion assertion = samlToken.Assertion;
            if (assertion.Conditions is null ||
                assertion.Conditions.NotBefore is null ||
                assertion.Conditions.NotOnOrAfter is null ||
                assertion.Conditions.AudienceRestrictions.Count != 1)
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_INVALID_CONDITIONS");
            }

            DateTime issueInstantUtc = NormalizeUtc(assertion.IssueInstant);
            if (issueInstantUtc > AddSkewClamped(nowDateTimeUtc, _options.ClockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_FUTURE_ISSUE_INSTANT");

            Saml2SubjectConfirmationMethods matchedConfirmationMethod = ValidateSubjectConfirmation(
                assertion,
                verifiedAssertionBytes,
                expectedId,
                assertionHadEnvelopedSignature,
                proofOfPossession,
                nowDateTimeUtc);

            if (principal.Identity?.IsAuthenticated != true)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_UNAUTHENTICATED_PRINCIPAL");

            DateTimeOffset notBeforeUtc = new(NormalizeUtc(samlToken.Assertion.Conditions.NotBefore!.Value));
            DateTimeOffset notOnOrAfterUtc = new(NormalizeUtc(samlToken.Assertion.Conditions.NotOnOrAfter!.Value));

            failedStage = "replay";
            string keyHash = BoundedMemoryReplayCache.ComputeHashedKey(samlToken.Issuer, expectedId);
            replayKeyHash = keyHash;
            DateTimeOffset replayExpiryUtc = AddSkewClamped(notOnOrAfterUtc, _options.ClockSkew);

            ownershipTransferred = true;
            return new PreparedXuaAssertion(
                verifiedAssertionBytes,
                assertionSpan.SecurityStartOffset,
                assertionSpan.SecurityEndOffset,
                expectedId,
                samlToken.Issuer,
                verifiedSigner,
                principal,
                notBeforeUtc,
                notOnOrAfterUtc,
                keyHash,
                replayExpiryUtc,
                nowUtc,
                matchedConfirmationMethod,
                verifiedSigAlgUri,
                verifiedSecurityTier);
        }
        finally
        {
            if (!ownershipTransferred)
                CryptographicOperations.ZeroMemory(verifiedAssertionBytes);
        }
    }

    private AuthenticatedXuaContext CompleteValidatedAssertion(
        ReadOnlySpan<byte> soapEnvelopeUtf8,
        PreparedXuaAssertion prepared,
        XmlReplayCheckResult replayResult,
        bool buildDispatchEnvelope,
        out byte[]? dispatchEnvelopeUtf8)
    {
        if (replayResult == XmlReplayCheckResult.Replayed)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_REPLAY_DETECTED");
        if (replayResult != XmlReplayCheckResult.Accepted)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "CXML_XUA_REPLAY_CACHE_UNAVAILABLE");

        dispatchEnvelopeUtf8 = buildDispatchEnvelope
            ? BuildSanitizedDispatchEnvelope(
                soapEnvelopeUtf8,
                prepared.SecurityStartOffset,
                prepared.SecurityEndOffset,
                prepared.VerifiedAssertionBytes,
                _options.StripVerifiedSecurityHeader)
            : null;

        return new AuthenticatedXuaContext(
            prepared.ExpectedId,
            prepared.Issuer,
            prepared.VerifiedSigner,
            prepared.Principal,
            prepared.NotBeforeUtc,
            prepared.NotOnOrAfterUtc,
            prepared.ReplayKeyHash,
            prepared.MatchedConfirmationMethod,
            prepared.VerifiedSignatureAlgorithmUri,
            prepared.VerifiedSecurityTier);
    }

    internal readonly struct PreparedXuaAssertion(
        byte[] verifiedAssertionBytes,
        int securityStartOffset,
        int securityEndOffset,
        string expectedId,
        string issuer,
        XmlVerifiedSigner verifiedSigner,
        ClaimsPrincipal principal,
        DateTimeOffset notBeforeUtc,
        DateTimeOffset notOnOrAfterUtc,
        string replayKeyHash,
        DateTimeOffset replayExpiryUtc,
        DateTimeOffset nowUtc,
        Saml2SubjectConfirmationMethods matchedConfirmationMethod,
        string? verifiedSignatureAlgorithmUri,
        XmlAlgorithmSecurityTier? verifiedSecurityTier)
    {
        public byte[] VerifiedAssertionBytes { get; } = verifiedAssertionBytes;
        public int SecurityStartOffset { get; } = securityStartOffset;
        public int SecurityEndOffset { get; } = securityEndOffset;
        public string ExpectedId { get; } = expectedId;
        public string Issuer { get; } = issuer;
        public XmlVerifiedSigner VerifiedSigner { get; } = verifiedSigner;
        public ClaimsPrincipal Principal { get; } = principal;
        public DateTimeOffset NotBeforeUtc { get; } = notBeforeUtc;
        public DateTimeOffset NotOnOrAfterUtc { get; } = notOnOrAfterUtc;
        public string ReplayKeyHash { get; } = replayKeyHash;
        public DateTimeOffset ReplayExpiryUtc { get; } = replayExpiryUtc;
        public DateTimeOffset NowUtc { get; } = nowUtc;
        public Saml2SubjectConfirmationMethods MatchedConfirmationMethod { get; } = matchedConfirmationMethod;
        public string? VerifiedSignatureAlgorithmUri { get; } = verifiedSignatureAlgorithmUri;
        public XmlAlgorithmSecurityTier? VerifiedSecurityTier { get; } = verifiedSecurityTier;
    }

    internal sealed class XuaStageException(XmlSecurityException securityException, string stage, string? replayKeyHash)
        : Exception(securityException.Message, securityException)
    {
        public XmlSecurityException SecurityException { get; } = securityException;
        public string Stage { get; } = stage;
        public string? ReplayKeyHash { get; } = replayKeyHash;
    }

    private static byte[] BuildSanitizedDispatchEnvelope(
        ReadOnlySpan<byte> soapEnvelopeUtf8,
        int securityStartOffset,
        int securityEndOffset,
        ReadOnlySpan<byte> verifiedAssertionBytes,
        bool stripVerifiedSecurityHeader)
    {
        if (stripVerifiedSecurityHeader)
            return WsSecurityXmlHelpers.RemoveByteRange(soapEnvelopeUtf8, securityStartOffset, securityEndOffset);

        ReadOnlySpan<byte> secOpen = "<wsse:Security xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\" xmlns=\"\">"u8;
        ReadOnlySpan<byte> secClose = "</wsse:Security>"u8;
        int prefixLen = securityStartOffset;
        int suffixLen = soapEnvelopeUtf8.Length - securityEndOffset;
        int totalLen = checked(prefixLen + secOpen.Length + verifiedAssertionBytes.Length + secClose.Length + suffixLen);

        byte[] output = new byte[totalLen];
        int pos = 0;
        soapEnvelopeUtf8[..prefixLen].CopyTo(output.AsSpan(pos));
        pos += prefixLen;
        secOpen.CopyTo(output.AsSpan(pos));
        pos += secOpen.Length;
        verifiedAssertionBytes.CopyTo(output.AsSpan(pos));
        pos += verifiedAssertionBytes.Length;
        secClose.CopyTo(output.AsSpan(pos));
        pos += secClose.Length;
        soapEnvelopeUtf8[securityEndOffset..].CopyTo(output.AsSpan(pos));
        return output;
    }

    private (ClaimsPrincipal Principal, Saml2SecurityToken Token) ValidateSaml2TokenPolicy(
        ReadOnlySpan<byte> originalSoapEnvelopeUtf8,
        SoapAssertionSpan assertionSpan,
        byte[] verifiedAssertionBytes,
        string expectedId,
        XmlVerifiedSigner verifiedSigner,
        string? verifiedSigAlgUri,
        bool assertionHadEnvelopedSignature,
        DateTime nowUtc)
    {
        bool dualVerify = assertionHadEnvelopedSignature && _options.VerificationMode == XuaVerificationMode.DualVerify;
        TokenValidationParameters parameters;
        if (dualVerify)
        {
            if (string.IsNullOrEmpty(verifiedSigAlgUri) ||
                !XmlSecurityAlgorithmUris.TryParseSignatureAlgorithm(verifiedSigAlgUri, out _))
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XUA_DUAL_VERIFY_UNSUPPORTED_ALG");
            }
            if (!_signatureProfile.IsSignatureAlgorithmUriAllowed(verifiedSigAlgUri))
                throw SecurityFailures.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XUA_DUAL_VERIFY_UNSUPPORTED_ALG");

            X509Certificate2? matchedCert = FindTrustedCertificateByThumbprint(verifiedSigner.ThumbprintSha256) ?? throw SecurityFailures.Create(XmlSecurityFailureKind.UntrustedSigner, "CXML_XUA_SIGNER_CERT_REQUIRED");
            parameters = new TokenValidationParameters
            {
                RequireSignedTokens = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new X509SecurityKey(matchedCert),
                TryAllIssuerSigningKeys = false,
                ValidAlgorithms = _validAlgorithms,
                ValidateIssuer = true,
                ValidIssuers = _options.ValidIssuers,
                ValidateAudience = true,
                ValidAudiences = _options.ValidAudiences,
                RequireAudience = true,
                IgnoreTrailingSlashWhenValidatingAudience = false,
                ValidateLifetime = false,
                RequireExpirationTime = true,
                ClockSkew = _options.ClockSkew,
                AuthenticationType = _options.AuthenticationType,
            };
        }
        else
        {
            parameters = _singleVerifyParameters;
        }

        ClaimsPrincipal principal;
        SecurityToken validated;
        Saml2SecurityToken? dualSamlToken = null;
        try
        {
            if (dualVerify)
            {
                // Execute BCL Saml2SecurityTokenHandler cryptographic signature verification as an independent secondary check,
                // then discard its ClaimsPrincipal and project identity strictly from the canonical VerifiedXmlSelection bytes below.
                int sliceLen = originalSoapEnvelopeUtf8.Length;
                byte[] rentedEnv = ArrayPool<byte>.Shared.Rent(sliceLen);
                try
                {
                    originalSoapEnvelopeUtf8.CopyTo(rentedEnv);
                    using var envStream = new MemoryStream(rentedEnv, 0, sliceLen, writable: false);
                    using var envReader = XmlReader.Create(envStream, _xmlReaderSettings);
                    if (!MoveToDirectSamlAssertionElement(envReader, expectedId))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_XUA_ASSERTION_NOT_FOUND");
                    _ = _handler.ValidateToken(envReader, parameters, out SecurityToken dualValidated);
                    if (dualValidated is not Saml2SecurityToken parsedDual ||
                        !string.Equals(parsedDual.Id, expectedId, StringComparison.Ordinal))
                    {
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_ASSERTION_ID_MISMATCH");
                    }
                    dualSamlToken = parsedDual;
                }
                finally
                {
                    ZeroingArrayPool.Return(rentedEnv);
                }
            }

            using var stream = new MemoryStream(verifiedAssertionBytes, writable: false);
            using var reader = XmlReader.Create(stream, _xmlReaderSettings);
            reader.MoveToContent();
            principal = _handler.ValidateToken(reader, _singleVerifyParameters, out validated);
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (SecurityTokenInvalidIssuerException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_INVALID_ISSUER", ex);
        }
        catch (SecurityTokenInvalidAudienceException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_INVALID_AUDIENCE", ex);
        }
        catch (SecurityTokenExpiredException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_TOKEN_EXPIRED", ex);
        }
        catch (SecurityTokenNotYetValidException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_TOKEN_NOT_YET_VALID", ex);
        }
        catch (SecurityTokenInvalidLifetimeException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_INVALID_LIFETIME", ex);
        }
        catch (Exception ex) when (ex is SecurityTokenException or XmlException or CryptographicException or FormatException)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_TOKEN_VALIDATION_FAILED", ex);
        }

        if (validated is not Saml2SecurityToken samlToken)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_UNEXPECTED_TOKEN_TYPE");
        if (dualSamlToken is not null && !string.Equals(dualSamlToken.Issuer, samlToken.Issuer, StringComparison.Ordinal))
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_INVALID_ISSUER");

        ValidateTokenLifetime(samlToken, nowUtc, _options.ClockSkew, _options.MaxAssertionLifetime);

        return (principal, samlToken);
    }

    private static void ValidateTokenLifetime(Saml2SecurityToken samlToken, DateTime nowUtc, TimeSpan clockSkew, TimeSpan maxAssertionLifetime)
    {
        DateTime? notBefore = samlToken.Assertion.Conditions?.NotBefore;
        DateTime? expires = samlToken.Assertion.Conditions?.NotOnOrAfter;
        if (!notBefore.HasValue || !expires.HasValue)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_INVALID_LIFETIME");

        DateTime nb = NormalizeUtc(notBefore.Value);
        DateTime exp = NormalizeUtc(expires.Value);
        if (nb >= exp || (exp - nb) > maxAssertionLifetime)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_INVALID_LIFETIME");
        if (nowUtc < SubtractSkewClamped(nb, clockSkew))
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_TOKEN_NOT_YET_VALID");
        if (nowUtc >= AddSkewClamped(exp, clockSkew))
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_TOKEN_EXPIRED");

        foreach (Saml2Statement statement in samlToken.Assertion.Statements)
        {
            if (statement is Saml2AuthenticationStatement authn && authn.SessionNotOnOrAfter is DateTime sessionExp)
            {
                DateTime sExp = NormalizeUtc(sessionExp);
                if (nowUtc >= AddSkewClamped(sExp, clockSkew))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_SESSION_EXPIRED");
            }
        }
    }

    private X509Certificate2? FindTrustedCertificateByThumbprint(string expectedThumbprintSha256)
    {
        IReadOnlyList<X509Certificate2>? candidates = _options.SignerTrustPolicy.ResolveCandidateCertificates(XmlSignerHint.Empty);
        if (candidates is null || candidates.Count == 0)
            return null;

        StackBuffer32<byte> expectedHashStorage = default;
        Span<byte> expectedHash = expectedHashStorage.AsSpan();
        if (Convert.FromHexString(expectedThumbprintSha256, expectedHash, out int charsConsumed, out int hexBytes) != OperationStatus.Done ||
            charsConsumed != expectedThumbprintSha256.Length ||
            hexBytes != 32)
        {
            return null;
        }

        StackBuffer32<byte> actualHashStorage = default;
        Span<byte> actualHash = actualHashStorage.AsSpan();
        for (int i = 0; i < candidates.Count; i++)
        {
            X509Certificate2? candidate = candidates[i];
            if (candidate is not null &&
                candidate.TryGetCertHash(HashAlgorithmName.SHA256, actualHash, out int written) &&
                written == 32 &&
                CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
            {
                return candidate;
            }
        }
        return null;
    }

    private static bool MoveToDirectSamlAssertionElement(XmlReader reader, string expectedId)
    {
        if (reader.MoveToContent() != XmlNodeType.Element ||
            !string.Equals(reader.LocalName, "Envelope", StringComparison.Ordinal) ||
            !string.Equals(reader.NamespaceURI, Soap12Namespace, StringComparison.Ordinal))
        {
            return false;
        }

        if (reader.IsEmptyElement || !reader.Read())
            return false;

        while (reader.NodeType != XmlNodeType.None)
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 0)
                return false;

            if (reader.NodeType == XmlNodeType.Element && reader.Depth == 1)
            {
                if (string.Equals(reader.LocalName, "Header", StringComparison.Ordinal) &&
                    string.Equals(reader.NamespaceURI, Soap12Namespace, StringComparison.Ordinal) &&
                    !reader.IsEmptyElement)
                {
                    if (!reader.Read())
                        return false;

                    while (reader.NodeType != XmlNodeType.None)
                    {
                        if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 1)
                            break;

                        if (reader.NodeType == XmlNodeType.Element && reader.Depth == 2)
                        {
                            if (string.Equals(reader.LocalName, "Security", StringComparison.Ordinal) &&
                                string.Equals(reader.NamespaceURI, WsseNamespace, StringComparison.Ordinal) &&
                                !reader.IsEmptyElement)
                            {
                                if (!reader.Read())
                                    return false;

                                while (reader.NodeType != XmlNodeType.None)
                                {
                                    if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 2)
                                        break;

                                    if (reader.NodeType == XmlNodeType.Element && reader.Depth == 3)
                                    {
                                        if (string.Equals(reader.LocalName, "Assertion", StringComparison.Ordinal) &&
                                            string.Equals(reader.NamespaceURI, Saml2Namespace, StringComparison.Ordinal) &&
                                            string.Equals(reader.GetAttribute("ID"), expectedId, StringComparison.Ordinal))
                                        {
                                            return true;
                                        }
                                        reader.Skip();
                                        continue;
                                    }

                                    if (!reader.Read())
                                        return false;
                                }
                            }
                            else
                            {
                                reader.Skip();
                                continue;
                            }
                        }

                        if (!reader.Read())
                            return false;
                    }
                }
                else
                {
                    reader.Skip();
                    continue;
                }
            }

            if (!reader.Read())
                return false;
        }

        return false;
    }

    private Saml2SubjectConfirmationMethods ValidateSubjectConfirmation(
        Saml2Assertion assertion,
        ReadOnlySpan<byte> verifiedAssertionBytes,
        string assertionId,
        bool assertionHadEnvelopedSignature,
        XuaProofOfPossession? proofOfPossession,
        DateTime nowUtc)
    {
        if (assertion.Subject is null || assertion.Subject.SubjectConfirmations.Count != 1)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_INVALID_SUBJECT_CONFIRMATION");

        Saml2SubjectConfirmation? confirmation = null;
        foreach (Saml2SubjectConfirmation sc in assertion.Subject.SubjectConfirmations)
        {
            confirmation = sc;
            break;
        }
        if (confirmation is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_INVALID_SUBJECT_CONFIRMATION");
        string? methodUri = confirmation.Method?.AbsoluteUri;
        Saml2SubjectConfirmationMethods method = methodUri switch
        {
            BearerConfirmationMethod => Saml2SubjectConfirmationMethods.Bearer,
            HolderOfKeyConfirmationMethod => Saml2SubjectConfirmationMethods.HolderOfKey,
            SenderVouchesConfirmationMethod => Saml2SubjectConfirmationMethods.SenderVouches,
            _ => Saml2SubjectConfirmationMethods.None,
        };

        if (method == Saml2SubjectConfirmationMethods.None ||
            !_options.AllowedSubjectConfirmationMethods.HasFlag(method))
        {
            string code = _options.AllowedSubjectConfirmationMethods == Saml2SubjectConfirmationMethods.Bearer
                ? "CXML_XUA_NON_BEARER_CONFIRMATION"
                : "CXML_XUA_CONFIRMATION_METHOD_NOT_ALLOWED";
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, code);
        }

        // Bearer and Holder-of-Key MUST have an IdP enveloped signature on the assertion itself.
        if (!assertionHadEnvelopedSignature && method != Saml2SubjectConfirmationMethods.SenderVouches)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_ASSERTION_NOT_SIGNED");

        Saml2SubjectConfirmationData? data = confirmation.SubjectConfirmationData;
        if (data?.NotBefore is DateTime scNotBeforeVal &&
            data?.NotOnOrAfter is DateTime scNotOnOrAfterVal &&
            NormalizeUtc(scNotBeforeVal) >= NormalizeUtc(scNotOnOrAfterVal))
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_INVALID_LIFETIME");
        }
        if (data?.NotOnOrAfter is DateTime scNotOnOrAfter)
        {
            DateTime exp = NormalizeUtc(scNotOnOrAfter);
            if (nowUtc >= AddSkewClamped(exp, _options.ClockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_CONFIRMATION_EXPIRED");
        }
        if (data?.NotBefore is DateTime scNotBefore)
        {
            DateTime nb = NormalizeUtc(scNotBefore);
            if (nowUtc < SubtractSkewClamped(nb, _options.ClockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_CONFIRMATION_NOT_YET_VALID");
        }

        if (_options.ExpectedRecipient is not null)
        {
            string? actualRecipient = data?.Recipient?.AbsoluteUri;
            if (!string.Equals(actualRecipient, _options.ExpectedRecipient, StringComparison.Ordinal))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_INVALID_RECIPIENT");
        }

        if (_options.ExpectedInResponseTo is not null)
        {
            string? actualInResponseTo = data?.InResponseTo?.Value;
            if (!string.Equals(actualInResponseTo, _options.ExpectedInResponseTo, StringComparison.Ordinal))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_INVALID_IN_RESPONSE_TO");
        }

        if (method == Saml2SubjectConfirmationMethods.HolderOfKey)
        {
            ValidateHolderOfKeyProof(verifiedAssertionBytes, proofOfPossession, nowUtc);
        }
        else if (method == Saml2SubjectConfirmationMethods.SenderVouches)
        {
            ValidateSenderVouchesAttestation(assertionId, proofOfPossession);
        }

        return method;
    }

    private void ValidateHolderOfKeyProof(ReadOnlySpan<byte> verifiedAssertionBytes, XuaProofOfPossession? proof, DateTime nowUtc)
    {
        if (proof is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_HOK_MISSING_PROOF");

        bool allowSoapSig = _options.AllowedHolderOfKeyProofSources.HasFlag(HolderOfKeyProofSources.SoapMessageSignature);
        bool allowTlsCert = _options.AllowedHolderOfKeyProofSources.HasFlag(HolderOfKeyProofSources.TlsClientCertificate);
        bool hasAnyProofSource =
            (allowSoapSig && (proof.SoapMessageSignerCertificate is not null || proof.SoapMessageSigner is not null)) ||
            (allowTlsCert && proof.TlsClientCertificate is not null);

        var reader = new Utf8XmlReader(verifiedAssertionBytes, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = _options.Limits.MaxDepth,
            MaxAttributes = _options.Limits.MaxAttributesPerElement,
            MaxNamespaceDeclarations = _options.Limits.MaxNamespaceBindings,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        using var tag = new Utf8XmlStartTag(256, 8, zeroBuffersOnDispose: true);
        using var nsResolver = new Utf8XmlNamespaceResolver(_options.Limits.MaxNamespaceBindings);
        using var kiScratch = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
        var ancestorNs = new List<(int Depth, int PrefixOffset, int PrefixLength, int UriOffset, int UriLength)>(4);
        byte[] nsBuf = ArrayPool<byte>.Shared.Rent(256);
        int nsUsed = 0;

        bool inSubject = false;
        bool inHokSc = false;
        bool inScd = false;
        int kiDepth = -1;
        int kiStart = -1;
        int kiNameEnd = -1;
        int kiStartBindingCount = 0;
        int keyInfoCount = 0;
        int depth = 0;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int start = checked((int)reader.TokenStartIndex);
                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: true))
                        break;

                    depth++;
                    if (depth <= 4)
                    {
                        for (int i = 0; i < tag.AttributeCount; i++)
                        {
                            if (tag.GetAttributeIsNamespaceDeclaration(i))
                            {
                                ReadOnlySpan<byte> declPrefix = tag.GetAttributePrefixUtf8(i).IsEmpty
                                    ? []
                                    : tag.GetAttributeLocalNameUtf8(i);
                                AppendNsBinding(ref nsBuf, ref nsUsed, depth, declPrefix, tag.GetAttributeValueUtf8(i), ancestorNs);
                            }
                        }
                    }

                    ReadOnlySpan<byte> local = tag.ElementLocalNameUtf8;
                    ReadOnlySpan<byte> ns = tag.ElementNamespaceUriUtf8;

                    if (depth == 2)
                    {
                        inSubject = local.SequenceEqual("Subject"u8) && ns.SequenceEqual(Saml2NamespaceUtf8);
                    }
                    else if (depth == 3 && inSubject)
                    {
                        inHokSc = local.SequenceEqual("SubjectConfirmation"u8) &&
                            ns.SequenceEqual(Saml2NamespaceUtf8) &&
                            tag.TryGetAttributeValue([], "Method"u8, out ReadOnlySpan<byte> method) &&
                            method.SequenceEqual(HolderOfKeyConfirmationMethodUtf8);
                    }
                    else if (depth == 4 && inHokSc)
                    {
                        inScd = local.SequenceEqual("SubjectConfirmationData"u8) && ns.SequenceEqual(Saml2NamespaceUtf8);
                    }
                    else if (depth == 5 && inScd && kiDepth < 0 &&
                        local.SequenceEqual("KeyInfo"u8) && ns.SequenceEqual(XmlDsigNamespaceUtf8))
                    {
                        kiDepth = depth;
                        kiStart = start;
                        kiNameEnd = start + 1 + tag.ElementNameUtf8.Length;
                        kiStartBindingCount = ancestorNs.Count;
                        for (int i = 0; i < tag.AttributeCount; i++)
                        {
                            if (tag.GetAttributeIsNamespaceDeclaration(i))
                            {
                                ReadOnlySpan<byte> declPrefix = tag.GetAttributePrefixUtf8(i).IsEmpty
                                    ? []
                                    : tag.GetAttributeLocalNameUtf8(i);
                                AppendNsBinding(ref nsBuf, ref nsUsed, depth, declPrefix, tag.GetAttributeValueUtf8(i), ancestorNs);
                            }
                        }
                    }

                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (depth == kiDepth)
                    {
                        int kiEnd = checked((int)reader.BytesConsumed);
                        keyInfoCount++;
                        if (!allowSoapSig && !allowTlsCert)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_HOK_NO_PROOF_SOURCE");
                        if (!hasAnyProofSource)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_HOK_MISSING_PROOF");

                        ReadOnlySpan<byte> kiSlice = BuildKeyInfoWithInheritedNamespaces(
                            verifiedAssertionBytes[kiStart..kiEnd],
                            kiNameEnd - kiStart,
                            ancestorNs,
                            nsBuf.AsSpan(0, nsUsed),
                            kiStartBindingCount,
                            kiScratch);

                        if (MatchesHolderOfKey(kiSlice, proof, allowSoapSig, allowTlsCert, nowUtc))
                            return;

                        kiDepth = -1;
                        while (ancestorNs.Count > kiStartBindingCount)
                        {
                            var (Depth, PrefixOffset, PrefixLength, UriOffset, UriLength) = ancestorNs[^1];
                            ancestorNs.RemoveAt(ancestorNs.Count - 1);
                            nsUsed = PrefixOffset;
                        }
                    }

                    if (depth <= 4)
                    {
                        while (ancestorNs.Count > 0 && ancestorNs[^1].Depth >= depth)
                        {
                            var (Depth, PrefixOffset, PrefixLength, UriOffset, UriLength) = ancestorNs[^1];
                            ancestorNs.RemoveAt(ancestorNs.Count - 1);
                            nsUsed = PrefixOffset;
                        }
                    }

                    if (depth == 4) inScd = false;
                    else if (depth == 3) inHokSc = false;
                    else if (depth == 2) inSubject = false;

                    if (depth > 0)
                    {
                        depth--;
                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        finally
        {
            ZeroingArrayPool.Return(nsBuf);
        }

        if (keyInfoCount == 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_HOK_MISSING_KEY_INFO");

        throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_HOK_PROOF_MISMATCH");
    }

    private static void AppendNsBinding(
        ref byte[] buf,
        ref int used,
        int depth,
        ReadOnlySpan<byte> prefix,
        ReadOnlySpan<byte> uri,
        List<(int Depth, int PrefixOffset, int PrefixLength, int UriOffset, int UriLength)> bindings)
    {
        int needed = checked(used + prefix.Length + uri.Length);
        if (needed > buf.Length)
        {
            int newSize = buf.Length > int.MaxValue / 2 ? needed : Math.Max(buf.Length * 2, needed);
            byte[] grown = ArrayPool<byte>.Shared.Rent(newSize);
            buf.AsSpan(0, used).CopyTo(grown);
            ZeroingArrayPool.Return(buf);
            buf = grown;
        }

        int prefixOffset = used;
        prefix.CopyTo(buf.AsSpan(prefixOffset));
        used += prefix.Length;

        int uriOffset = used;
        uri.CopyTo(buf.AsSpan(uriOffset));
        used += uri.Length;

        bindings.Add((depth, prefixOffset, prefix.Length, uriOffset, uri.Length));
    }

    private static ReadOnlySpan<byte> BuildKeyInfoWithInheritedNamespaces(
        ReadOnlySpan<byte> kiSlice,
        int nameEndRelative,
        List<(int Depth, int PrefixOffset, int PrefixLength, int UriOffset, int UriLength)> bindings,
        ReadOnlySpan<byte> nsData,
        int inheritedCount,
        XmlPooledBufferWriter scratch)
    {
        if (inheritedCount == 0)
            return kiSlice;

        StackBuffer64<int> pickedStorage = default;
        Span<int> picked = inheritedCount <= 64 ? pickedStorage.AsSpan() : new int[inheritedCount];
        int pickedCount = 0;
        int maxNameLen = 1024;

        for (int i = 0; i < inheritedCount; i++)
        {
            ReadOnlySpan<byte> prefix = nsData.Slice(bindings[i].PrefixOffset, bindings[i].PrefixLength);
            // Skip if shadowed by a newer binding in inheritedCount or already declared on <KeyInfo>.
            bool shadowed = false;
            for (int j = i + 1; j < bindings.Count; j++)
            {
                if (nsData.Slice(bindings[j].PrefixOffset, bindings[j].PrefixLength).SequenceEqual(prefix))
                {
                    shadowed = true;
                    break;
                }
            }
            if (shadowed)
                continue;

            ReadOnlySpan<byte> uri = nsData.Slice(bindings[i].UriOffset, bindings[i].UriLength);
            if (prefix.Length == 0 && uri.Length == 0)
                continue;

            picked[pickedCount++] = i;
            int nameLen = prefix.Length == 0 ? 5 : 6 + prefix.Length;
            if (nameLen > maxNameLen)
                maxNameLen = nameLen;
        }

        if (pickedCount == 0)
            return kiSlice;

        using var attrBuffer = new XmlPooledBufferWriter((int)Math.Min(pickedCount * 48L, 65536L), zeroBuffersOnDispose: true);
        StackBuffer128<byte> stackNameBufStorage = default;
        Span<byte> stackNameBuf = stackNameBufStorage.AsSpan();
        using (var xmlWriter = new Utf8XmlWriter(attrBuffer, new XmlWriterOptions
        {
            MaxDepth = 1,
            MaxNameLength = maxNameLen,
            MaxAttributes = pickedCount,
            MaxDocumentBytes = long.MaxValue,
            NamespaceMode = true,
        }))
        {
            xmlWriter.StartElementUtf8("_"u8);
            for (int p = 0; p < pickedCount; p++)
            {
                var (Depth, PrefixOffset, PrefixLength, UriOffset, UriLength) = bindings[picked[p]];
                ReadOnlySpan<byte> prefix = nsData.Slice(PrefixOffset, PrefixLength);
                ReadOnlySpan<byte> uri = nsData.Slice(UriOffset, UriLength);
                if (prefix.Length == 0)
                {
                    xmlWriter.AttributeUtf8("xmlns"u8, uri);
                }
                else
                {
                    int nameByteLen = 6 + prefix.Length;
                    byte[]? rentedName = nameByteLen > stackNameBuf.Length ? ArrayPool<byte>.Shared.Rent(nameByteLen) : null;
                    Span<byte> nameBuf = rentedName is not null ? rentedName.AsSpan(0, nameByteLen) : stackNameBuf[..nameByteLen];
                    try
                    {
                        "xmlns:"u8.CopyTo(nameBuf);
                        prefix.CopyTo(nameBuf[6..]);
                        xmlWriter.AttributeUtf8(nameBuf, uri);
                    }
                    finally
                    {
                        if (rentedName is not null)
                            ZeroingArrayPool.Return(rentedName);
                    }
                }
            }
            xmlWriter.EndElement();
            xmlWriter.Complete();
        }

        scratch.Reset();
        scratch.Write(kiSlice[..nameEndRelative]);
        scratch.Write(attrBuffer.WrittenSpan[2..^2]);
        scratch.Write(kiSlice[nameEndRelative..]);
        return scratch.WrittenSpan;
    }

    private bool MatchesHolderOfKey(
        ReadOnlySpan<byte> keyInfoUtf8,
        XuaProofOfPossession proof,
        bool allowSoapSig,
        bool allowTlsCert,
        DateTime nowUtc)
    {
        XmlParsedKeyInfo parsed = XmlKeyInfoMatcher.ParseKeyInfo(keyInfoUtf8, _options.Limits);
        if (!parsed.HasKeyMaterial)
            return false;

        XmlKeyInfoMatchMode mode = _options.HolderOfKeyMatchMode;
        if (allowSoapSig)
        {
            if (proof.SoapMessageSignerCertificate is not null &&
                XmlKeyInfoMatcher.MatchesCertificate(parsed, proof.SoapMessageSignerCertificate, mode))
            {
                return true;
            }
            if (proof.SoapMessageSigner is not null &&
                XmlKeyInfoMatcher.MatchesSigner(parsed, proof.SoapMessageSigner, mode))
            {
                return true;
            }
        }

        if (allowTlsCert && proof.TlsClientCertificate is not null &&
            IsCertificateWithinValidityWindow(proof.TlsClientCertificate, nowUtc, _options.ClockSkew) &&
            XmlKeyInfoMatcher.MatchesCertificate(parsed, proof.TlsClientCertificate, mode))
        {
            return true;
        }

        return false;
    }

    private static bool IsCertificateWithinValidityWindow(X509Certificate2 certificate, DateTime nowUtc, TimeSpan clockSkew)
    {
        DateTime notBeforeUtc = certificate.NotBefore.ToUniversalTime();
        DateTime notAfterUtc = certificate.NotAfter.ToUniversalTime();
        if (notBeforeUtc > notAfterUtc)
            return false;
        return nowUtc >= SubtractSkewClamped(notBeforeUtc, clockSkew) &&
            nowUtc <= AddSkewClamped(notAfterUtc, clockSkew);
    }

    private void ValidateSenderVouchesAttestation(string assertionId, XuaProofOfPossession? proof)
    {
        if (proof is null ||
            (proof.SoapMessageSigner is null && proof.SoapMessageSignerCertificate is null))
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_SV_MISSING_MESSAGE_SIGNATURE");
        }

        if (!HasSenderVouchesAssertionCoverage(proof, assertionId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_SV_ASSERTION_NOT_SIGNED");

        if (_options.SenderVouchesAttestingEntityTrustPolicy is { } attestingPolicy)
        {
            if (proof.SoapMessageSignerCertificate is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.UntrustedSigner, "CXML_XUA_SV_ATTESTING_CERT_REQUIRED");

            XmlSignatureAlgorithm attestingAlg = InferSignatureAlgorithm(proof.SoapMessageSignerCertificate);
            XmlKeyConstraintPolicy svConstraints = _options.SenderVouchesKeyConstraints ?? _signatureProfile.KeyConstraints;
            var evalCtx = new XmlSignerEvaluationContext(
                proof.SoapMessageSignerCertificate,
                XmlSecurityAlgorithmUris.GetUri(attestingAlg),
                attestingAlg,
                svConstraints,
                _signatureProfile.CryptoProviders);
            XmlTrustDecision decision = attestingPolicy.EvaluateSigner(evalCtx);
            if (!decision.IsTrusted)
                throw SecurityFailures.Create(XmlSecurityFailureKind.UntrustedSigner, "CXML_XUA_SV_UNTRUSTED_ATTESTING_ENTITY");
        }
    }

    private static XmlSignatureAlgorithm InferSignatureAlgorithm(X509Certificate2 certificate)
    {
        using ECDsa? ecdsa = certificate.GetECDsaPublicKey();
        if (ecdsa is not null)
        {
            return ecdsa.KeySize switch
            {
                384 => XmlSignatureAlgorithm.EcdsaSha384,
                521 => XmlSignatureAlgorithm.EcdsaSha512,
                _ => XmlSignatureAlgorithm.EcdsaSha256,
            };
        }
        return XmlSignatureAlgorithm.RsaSha256;
    }

    private static bool HasSenderVouchesAssertionCoverage(XuaProofOfPossession proof, string assertionId)
    {
        if (proof.HasSignedAssertionReference)
            return true;
        if (proof.SignedAssertionIds is null)
            return false;
        foreach (string signedId in proof.SignedAssertionIds)
        {
            if (string.Equals(signedId, assertionId, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static XmlVerifiedSigner CreateSignerSummary(X509Certificate2 cert)
    {
        byte[] spki = cert.PublicKey.ExportSubjectPublicKeyInfo();
        byte[] ski = [];
        foreach (X509Extension ext in cert.Extensions)
        {
            if (ext is X509SubjectKeyIdentifierExtension skiExt)
            {
                ski = skiExt.SubjectKeyIdentifierBytes.ToArray();
                break;
            }
        }

        return new XmlVerifiedSigner(
            cert.Subject,
            cert.GetCertHashString(HashAlgorithmName.SHA256),
            new DateTimeOffset(cert.NotBefore.ToUniversalTime(), TimeSpan.Zero),
            new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero),
            keyId: null,
            spki,
            ski);
    }

    private enum XuaSlot : byte
    {
        None = 0,
        Envelope,
        Header,
        Body,
        Security,
        Assertion,
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct XuaFrame(XuaSlot Slot, int StartOffset, bool ForbidCommentsAndPis);

    private SoapAssertionSpan ValidateSoap12XuaStructure(ReadOnlySpan<byte> utf8, CancellationToken cancellationToken)
    {
        var reader = new Utf8XmlReader(utf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = _options.Limits.MaxDepth,
            MaxAttributes = _options.Limits.MaxAttributesPerElement,
            MaxNamespaceDeclarations = _options.Limits.MaxNamespaceBindings,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        using var tag = new Utf8XmlStartTag(512, 16, zeroBuffersOnDispose: true);
        using var nsResolver = new Utf8XmlNamespaceResolver(_options.Limits.MaxNamespaceBindings);
        XuaFrame[] stack = ArrayPool<XuaFrame>.Shared.Rent(16);
        int stackDepth = 0;

        int headerCount = 0;
        int bodyCount = 0;
        int securityCount = 0;
        int securityStart = -1;
        int securityEnd = -1;
        int totalAssertionCount = 0;
        int validDirectAssertionCount = 0;
        string? assertionId = null;
        int assertionStart = -1;
        int assertionEnd = -1;
        bool hasEnvelopedSignature = false;
        HashSet<string>? seenIds = null;
        long workUnits = 0;
        long maxWorkUnits = _options.Limits.MaxAggregateWorkUnits;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++workUnits > maxWorkUnits)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: true))
                        break;

                    int depth = stackDepth + 1;
                    workUnits += tag.AttributeCount;
                    if (workUnits > maxWorkUnits)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                    int elemStart = checked((int)tag.ElementTokenStartIndex);
                    ReadOnlySpan<byte> local = tag.ElementLocalNameUtf8;
                    ReadOnlySpan<byte> ns = tag.ElementNamespaceUriUtf8;
                    XuaSlot slot = XuaSlot.None;

                    if (depth == 1)
                    {
                        if (!local.SequenceEqual("Envelope"u8) || !ns.SequenceEqual(Soap12NamespaceUtf8))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_NOT_SOAP12_ENVELOPE");
                        slot = XuaSlot.Envelope;
                    }
                    else if (depth == 2 && ns.SequenceEqual(Soap12NamespaceUtf8))
                    {
                        if (local.SequenceEqual("Header"u8))
                        {
                            headerCount++;
                            slot = XuaSlot.Header;
                        }
                        else if (local.SequenceEqual("Body"u8))
                        {
                            bodyCount++;
                            slot = XuaSlot.Body;
                        }
                    }
                    else if (depth == 3 && ns.SequenceEqual(WsseNamespaceUtf8) && local.SequenceEqual("Security"u8))
                    {
                        if (stackDepth == 0 || stack[stackDepth - 1].Slot != XuaSlot.Header)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_MISPLACED_SECURITY_HEADER");

                        securityCount++;
                        if (securityCount > 1)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_DUPLICATE_SECURITY_HEADER");

                        bool mustUnderstandOk = false;
                        bool hasRole = false;
                        ReadOnlySpan<byte> roleUtf8 = default;

                        for (int i = 0; i < tag.AttributeCount; i++)
                        {
                            if (tag.GetAttributeIsNamespaceDeclaration(i))
                                continue;
                            if (tag.GetAttributeNamespaceUriUtf8(i).SequenceEqual(Soap12NamespaceUtf8))
                            {
                                ReadOnlySpan<byte> aLocal = tag.GetAttributeLocalNameUtf8(i);
                                ReadOnlySpan<byte> aVal = tag.GetAttributeValueUtf8(i);
                                if (aLocal.SequenceEqual("mustUnderstand"u8))
                                    mustUnderstandOk = aVal.SequenceEqual("1"u8) || aVal.SequenceEqual("true"u8);
                                else if (aLocal.SequenceEqual("role"u8))
                                {
                                    hasRole = true;
                                    roleUtf8 = aVal;
                                }
                            }
                        }

                        if (_options.RequireMustUnderstand && !mustUnderstandOk)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_MUST_UNDERSTAND_REQUIRED");

                        if (_options.ExpectedSecurityHeaderRole is null)
                        {
                            if (hasRole)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_UNEXPECTED_SECURITY_ROLE");
                        }
                        else if (!hasRole || !string.Equals(Encoding.UTF8.GetString(roleUtf8), _options.ExpectedSecurityHeaderRole, StringComparison.Ordinal))
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_UNEXPECTED_SECURITY_ROLE");
                        }

                        securityStart = elemStart;
                        slot = XuaSlot.Security;
                    }

                    if (ns.SequenceEqual(Saml2NamespaceUtf8) && local.SequenceEqual("Assertion"u8))
                    {
                        totalAssertionCount++;
                        if (depth != 4 || stackDepth == 0 || stack[stackDepth - 1].Slot != XuaSlot.Security)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_MISPLACED_ASSERTION");

                        bool versionOk = tag.TryGetAttributeValue([], "Version"u8, out ReadOnlySpan<byte> verUtf8) &&
                            verUtf8.SequenceEqual("2.0"u8);
                        bool hasId = tag.TryGetAttributeValue([], "ID"u8, out ReadOnlySpan<byte> idUtf8) &&
                            !idUtf8.IsEmpty;

                        if (!versionOk || !hasId)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_INVALID_ASSERTION_ATTRIBUTES");

                        validDirectAssertionCount++;
                        assertionId = Encoding.UTF8.GetString(idUtf8);
                        assertionStart = elemStart;
                        slot = XuaSlot.Assertion;
                    }
                    else if (depth == 5 &&
                        ns.SequenceEqual(XmlDsigNamespaceUtf8) &&
                        local.SequenceEqual("Signature"u8) &&
                        stackDepth > 0 && stack[stackDepth - 1].Slot == XuaSlot.Assertion)
                    {
                        hasEnvelopedSignature = true;
                    }

                    for (int i = 0; i < tag.AttributeCount; i++)
                    {
                        if (tag.GetAttributeIsNamespaceDeclaration(i))
                            continue;

                        ReadOnlySpan<byte> aLocal = tag.GetAttributeLocalNameUtf8(i);
                        ReadOnlySpan<byte> aNs = tag.GetAttributeNamespaceUriUtf8(i);
                        bool isIdAttr =
                            (aNs.IsEmpty && (aLocal.SequenceEqual("ID"u8) || aLocal.SequenceEqual("Id"u8))) ||
                            (aNs.SequenceEqual(WsuNamespaceUtf8) && aLocal.SequenceEqual("Id"u8)) ||
                            (aNs.SequenceEqual(XmlNamespaceUtf8) && aLocal.SequenceEqual("id"u8));

                        if (!isIdAttr)
                            continue;

                        ReadOnlySpan<byte> aVal = tag.GetAttributeValueUtf8(i);
                        if (aVal.IsEmpty || !XmlName.IsValidNCName(aVal))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_XUA_INVALID_ID");

                        seenIds ??= [with(StringComparer.Ordinal)];
                        if (!seenIds.Add(Encoding.UTF8.GetString(aVal)))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XUA_DUPLICATE_ID");

                        if (seenIds.Count > _options.Limits.MaxIdsInDocument)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_IDS");
                    }

                    bool forbidCommentsAndPis = (stackDepth > 0 && stack[stackDepth - 1].ForbidCommentsAndPis) ||
                        IsCommentForbiddenElement(ns, local);

                    if (stackDepth == stack.Length)
                    {
                        XuaFrame[] grown = ArrayPool<XuaFrame>.Shared.Rent(stack.Length * 2);
                        stack.AsSpan(0, stackDepth).CopyTo(grown);
                        ArrayPool<XuaFrame>.Shared.Return(stack, clearArray: true);
                        stack = grown;
                    }
                    stack[stackDepth++] = new XuaFrame(slot, elemStart, forbidCommentsAndPis);
                    continue;
                }

                if (reader.TokenType is XmlTokenType.Comment or XmlTokenType.ProcessingInstruction &&
                    stackDepth > 0 && stack[stackDepth - 1].ForbidCommentsAndPis)
                {
                    throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_XUA_COMMENT_INJECTION");
                }

                if (reader.TokenType == XmlTokenType.EndElement && stackDepth > 0)
                {
                    XuaFrame closed = stack[--stackDepth];
                    if (stackDepth + 1 == 3 && closed.Slot == XuaSlot.Security)
                        securityEnd = checked((int)reader.BytesConsumed);
                    else if (stackDepth + 1 == 4 && closed.Slot == XuaSlot.Assertion)
                        assertionEnd = checked((int)reader.BytesConsumed);
                    nsResolver.PopScope();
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
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && nsResolver.BindingCount >= _options.Limits.MaxNamespaceBindings)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw SecurityFailures.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        finally
        {
            ArrayPool<XuaFrame>.Shared.Return(stack, clearArray: true);
        }

        if (headerCount != 1 || bodyCount != 1 || securityCount != 1 || totalAssertionCount != 1 || validDirectAssertionCount != 1 ||
            securityStart < 0 || securityEnd <= securityStart ||
            assertionId is null || assertionStart < 0 || assertionEnd <= assertionStart)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_XUA_INVALID_SOAP_STRUCTURE");
        }

        return new SoapAssertionSpan(assertionId, assertionStart, assertionEnd, securityStart, securityEnd, hasEnvelopedSignature);
    }

    private static bool IsCommentForbiddenElement(ReadOnlySpan<byte> ns, ReadOnlySpan<byte> local)
    {
        if (ns.SequenceEqual(Saml2NamespaceUtf8))
        {
            return local.SequenceEqual("NameID"u8) ||
                   local.SequenceEqual("BaseID"u8) ||
                   local.SequenceEqual("Issuer"u8) ||
                   local.SequenceEqual("Audience"u8) ||
                   local.SequenceEqual("AuthnContextClassRef"u8) ||
                   local.SequenceEqual("AuthnContextDeclRef"u8) ||
                   local.SequenceEqual("AuthenticatingAuthority"u8) ||
                   local.SequenceEqual("AttributeValue"u8) ||
                   local.SequenceEqual("SubjectConfirmationData"u8);
        }

        if (ns.SequenceEqual(XmlDsigNamespaceUtf8))
        {
            return local.SequenceEqual("KeyName"u8) ||
                   local.SequenceEqual("X509Certificate"u8);
        }

        return false;
    }

    private static DateTime NormalizeUtc(DateTime value) =>
        value.Kind == DateTimeKind.Local
            ? value.ToUniversalTime()
            : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static void ValidateStrictSamlTimestamps(
        ReadOnlySpan<byte> verifiedAssertionBytes,
        DateTimeOffset nowUtc,
        TimeSpan clockSkew,
        XmlSecurityLimits limits)
    {
        var reader = new Utf8XmlReader(verifiedAssertionBytes, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
        }));
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        using var tag = new Utf8XmlStartTag();
        int depth = 0;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: true))
                        break;

                    depth++;
                    ReadOnlySpan<byte> ns = tag.ElementNamespaceUriUtf8;
                    if (ns.SequenceEqual(Saml2NamespaceUtf8))
                    {
                        ReadOnlySpan<byte> local = tag.ElementLocalNameUtf8;
                        if (local.SequenceEqual("Assertion"u8))
                        {
                            if (!tag.TryGetAttributeValue([], "IssueInstant"u8, out ReadOnlySpan<byte> issueInstant) ||
                                !WsSecurityXmlHelpers.TryParseStrictSaml2UtcTimestamp(XmlWhitespace.Trim(issueInstant), out _))
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_XUA_INVALID_TIMESTAMP");
                            }
                        }
                        else if (local.SequenceEqual("Conditions"u8) || local.SequenceEqual("SubjectConfirmationData"u8))
                        {
                            ValidateOptionalSamlTimestampAttr(tag, "NotBefore"u8, out _);
                            ValidateOptionalSamlTimestampAttr(tag, "NotOnOrAfter"u8, out _);
                        }
                        else if (local.SequenceEqual("AuthnStatement"u8))
                        {
                            ValidateOptionalSamlTimestampAttr(tag, "AuthnInstant"u8, out _);
                            if (ValidateOptionalSamlTimestampAttr(tag, "SessionNotOnOrAfter"u8, out DateTimeOffset sessionExp) &&
                                depth == 2 &&
                                nowUtc >= AddSkewClamped(sessionExp, clockSkew))
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XUA_SESSION_EXPIRED");
                            }
                        }
                    }

                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement && depth > 0)
                {
                    depth--;
                    nsResolver.PopScope();
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (XmlProcessingException ex)
        {
            throw SecurityFailures.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_XUA_INVALID_TIMESTAMP", ex);
        }
    }

    private static bool ValidateOptionalSamlTimestampAttr(Utf8XmlStartTag tag, ReadOnlySpan<byte> attrLocalName, out DateTimeOffset parsed)
    {
        parsed = default;
        if (!tag.TryGetAttributeValue([], attrLocalName, out ReadOnlySpan<byte> raw))
            return false;
        if (!WsSecurityXmlHelpers.TryParseStrictSaml2UtcTimestamp(XmlWhitespace.Trim(raw), out parsed))
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_XUA_INVALID_TIMESTAMP");
        return true;
    }

    private static DateTime AddSkewClamped(DateTime valueUtc, TimeSpan skew)
    {
        if (skew >= TimeSpan.Zero)
            return DateTime.MaxValue - valueUtc <= skew ? DateTime.MaxValue : valueUtc + skew;
        if (skew == TimeSpan.MinValue)
            return DateTime.MinValue;
        TimeSpan absSkew = -skew;
        return valueUtc - DateTime.MinValue <= absSkew ? DateTime.MinValue : valueUtc + skew;
    }

    private static DateTime SubtractSkewClamped(DateTime valueUtc, TimeSpan skew)
    {
        if (skew >= TimeSpan.Zero)
            return valueUtc - DateTime.MinValue <= skew ? DateTime.MinValue : valueUtc - skew;
        if (skew == TimeSpan.MinValue)
            return DateTime.MaxValue;
        TimeSpan absSkew = -skew;
        return DateTime.MaxValue - valueUtc <= absSkew ? DateTime.MaxValue : valueUtc - skew;
    }

    private static DateTimeOffset AddSkewClamped(DateTimeOffset valueUtc, TimeSpan skew)
    {
        if (skew >= TimeSpan.Zero)
            return DateTimeOffset.MaxValue - valueUtc <= skew ? DateTimeOffset.MaxValue : valueUtc + skew;
        if (skew == TimeSpan.MinValue)
            return DateTimeOffset.MinValue;
        TimeSpan absSkew = -skew;
        return valueUtc - DateTimeOffset.MinValue <= absSkew ? DateTimeOffset.MinValue : valueUtc + skew;
    }

    private readonly record struct SoapAssertionSpan(
        string AssertionId,
        int StartOffset,
        int EndOffset,
        int SecurityStartOffset,
        int SecurityEndOffset,
        bool HasEnvelopedSignature);
}
