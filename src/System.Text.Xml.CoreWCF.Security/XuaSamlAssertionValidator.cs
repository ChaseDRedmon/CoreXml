using System.Buffers;
using System.Collections.Immutable;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Xml.Cryptography;
using System.Xml;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Tokens.Saml2;

namespace System.Text.Xml.CoreWCF.Security;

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

    /// <summary>Gets or initializes the clock provider used for SAML lifetime and replay checks (default: <see cref="TimeProvider.System"/>).</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Gets or initializes the expected SOAP 1.2 <c>s:role</c> attribute on <c>wsse:Security</c> (<see langword="null"/> requires no <c>s:role</c> attribute).</summary>
    public string? ExpectedSecurityHeaderRole { get; init; }

    /// <summary>Gets or initializes whether <c>wsse:Security</c> must declare <c>s:mustUnderstand="1"</c> (default <see langword="true"/>).</summary>
    public bool RequireMustUnderstand { get; init; } = true;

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
    public bool SoapBodyIsProtected => false;

    internal AuthenticatedXuaContext(
        string assertionId,
        string issuer,
        XmlVerifiedSigner signer,
        ClaimsPrincipal principal,
        DateTimeOffset notBeforeUtc,
        DateTimeOffset notOnOrAfterUtc,
        string replayKeyHashSha256,
        Saml2SubjectConfirmationMethods confirmationMethod = Saml2SubjectConfirmationMethods.Bearer)
    {
        AssertionId = assertionId;
        Issuer = issuer;
        Signer = signer;
        Principal = principal;
        NotBeforeUtc = notBeforeUtc;
        NotOnOrAfterUtc = notOnOrAfterUtc;
        ReplayKeyHashSha256 = replayKeyHashSha256;
        ConfirmationMethod = confirmationMethod;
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

    private static readonly XmlTargetSelector AssertionSelector = XmlTargetSelector.ForIdentifiedElement(
        new XmlExpandedName("Assertion", Saml2Namespace),
        XmlIdAttributeRule.SamlId,
        [
            new XmlExpandedName("Envelope", Soap12Namespace),
            new XmlExpandedName("Header", Soap12Namespace),
            new XmlExpandedName("Security", WsseNamespace),
        ]);

    private readonly XuaSamlValidationOptions _options;
    private readonly Saml2SecurityTokenHandler _handler;

    /// <summary>Initializes a new <see cref="XuaSamlAssertionValidator"/>.</summary>
    public XuaSamlAssertionValidator(XuaSamlValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.SignerTrustPolicy);
        ArgumentNullException.ThrowIfNull(options.ReplayCache);
        ArgumentNullException.ThrowIfNull(options.TimeProvider);
        if (options.ClockSkew < TimeSpan.Zero || options.ClockSkew > TimeSpan.FromMinutes(15))
            throw new ArgumentOutOfRangeException(nameof(options), "ClockSkew must be between 0 and 15 minutes.");
        if (!Enum.IsDefined(options.VerificationMode))
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid VerificationMode.");
        if (options.AllowedSubjectConfirmationMethods == Saml2SubjectConfirmationMethods.None)
            throw new ArgumentOutOfRangeException(nameof(options), "At least one SAML 2.0 subject confirmation method must be allowed.");
        if (!Enum.IsDefined(options.HolderOfKeyMatchMode))
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid HolderOfKeyMatchMode.");
        if (string.IsNullOrWhiteSpace(options.AuthenticationType))
            throw new ArgumentException("AuthenticationType cannot be null or whitespace.", nameof(options));

        _options = options;
        _handler = new Saml2SecurityTokenHandler { MaximumTokenSizeInBytes = options.Limits.MaxInputBytes };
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
        CancellationToken cancellationToken)
    {
        failedStage = "preflight";
        replayKeyHash = null;

        if (soapEnvelopeUtf8.IsEmpty)
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_XUA_EMPTY_INPUT");
        if (soapEnvelopeUtf8.Length > _options.Limits.MaxInputBytes)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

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

        if (assertionHadEnvelopedSignature)
        {
            var verifyOptions = new XmlVerificationOptions
            {
                Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1,
                Limits = _options.Limits,
            };

            using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
                soapEnvelopeUtf8,
                AssertionSelector,
                _options.SignerTrustPolicy,
                verifyOptions);

            expectedId = verified.TargetId
                ?? throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_MISSING_ASSERTION_ID");
            verifiedSigner = verified.Signer;
            verifiedAssertionBytes = verified.ToUtf8Bytes();
        }
        else
        {
            // Unsigned assertion is ONLY permissible for Sender-Vouches vouched for by a verified SOAP message signature.
            if (!_options.AllowedSubjectConfirmationMethods.HasFlag(Saml2SubjectConfirmationMethods.SenderVouches))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_ASSERTION_NOT_SIGNED");
            if (proofOfPossession is null ||
                (proofOfPossession.SoapMessageSigner is null && proofOfPossession.SoapMessageSignerCertificate is null))
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_SV_MISSING_MESSAGE_SIGNATURE");
            }
            if (!HasSenderVouchesAssertionCoverage(proofOfPossession, assertionSpan.AssertionId))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_SV_ASSERTION_NOT_SIGNED");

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

        ClaimsPrincipal principal;
        Saml2SecurityToken samlToken;
        Saml2SubjectConfirmationMethods matchedConfirmationMethod;

        try
        {
            (principal, samlToken) = ValidateSaml2TokenPolicy(
                soapEnvelopeUtf8,
                verifiedAssertionBytes,
                expectedId,
                verifiedSigner,
                assertionHadEnvelopedSignature,
                nowDateTimeUtc);

            // Strict binding between XMLDSig-verified ID and SAML 2.0 assertion ID + subject confirmation.
            if (!string.Equals(samlToken.Id, expectedId, StringComparison.Ordinal))
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_ASSERTION_ID_MISMATCH");

            Saml2Assertion assertion = samlToken.Assertion;
            if (assertion.Conditions is null ||
                assertion.Conditions.NotBefore is null ||
                assertion.Conditions.NotOnOrAfter is null ||
                assertion.Conditions.AudienceRestrictions.Count != 1)
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_INVALID_CONDITIONS");
            }

            DateTime issueInstantUtc = NormalizeUtc(assertion.IssueInstant);
            if (issueInstantUtc > AddSkewClamped(nowDateTimeUtc, _options.ClockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_FUTURE_ISSUE_INSTANT");

            matchedConfirmationMethod = ValidateSubjectConfirmation(
                assertion,
                verifiedAssertionBytes,
                expectedId,
                assertionHadEnvelopedSignature,
                proofOfPossession,
                nowDateTimeUtc);

            if (principal.Identity?.IsAuthenticated != true)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_UNAUTHENTICATED_PRINCIPAL");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(verifiedAssertionBytes);
        }

        DateTimeOffset notBeforeUtc = new(NormalizeUtc(samlToken.Assertion.Conditions.NotBefore!.Value));
        DateTimeOffset notOnOrAfterUtc = new(NormalizeUtc(samlToken.Assertion.Conditions.NotOnOrAfter!.Value));

        // Stage 4: Atomic, bounded, expiry-aware replay check (fail closed if replayed or cache unavailable).
        failedStage = "replay";
        string keyHash = BoundedMemoryReplayCache.ComputeHashedKey(samlToken.Issuer, expectedId);
        replayKeyHash = keyHash;

        DateTimeOffset replayExpiryUtc = AddSkewClamped(notOnOrAfterUtc, _options.ClockSkew);
        XmlReplayCheckResult replayResult;
        try
        {
            replayResult = _options.ReplayCache.TryAdd(keyHash, replayExpiryUtc, nowUtc);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "STX_XUA_REPLAY_CACHE_UNAVAILABLE", ex);
        }

        if (replayResult == XmlReplayCheckResult.Replayed)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_REPLAY_DETECTED");
        if (replayResult != XmlReplayCheckResult.Accepted)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "STX_XUA_REPLAY_CACHE_UNAVAILABLE");

        failedStage = "accepted";
        return new AuthenticatedXuaContext(
            expectedId,
            samlToken.Issuer,
            verifiedSigner,
            principal,
            notBeforeUtc,
            notOnOrAfterUtc,
            keyHash,
            matchedConfirmationMethod);
    }

    private (ClaimsPrincipal Principal, Saml2SecurityToken Token) ValidateSaml2TokenPolicy(
        ReadOnlySpan<byte> originalSoapEnvelopeUtf8,
        byte[] verifiedAssertionBytes,
        string expectedId,
        XmlVerifiedSigner verifiedSigner,
        bool assertionHadEnvelopedSignature,
        DateTime nowUtc)
    {
        bool dualVerify = assertionHadEnvelopedSignature && _options.VerificationMode == XuaVerificationMode.DualVerify;
        SecurityKey? dualSigningKey = null;
        if (dualVerify)
        {
            X509Certificate2? matchedCert = FindTrustedCertificateByThumbprint(originalSoapEnvelopeUtf8, verifiedSigner.ThumbprintSha256);
            if (matchedCert is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.UntrustedSigner, "STX_XUA_SIGNER_CERT_REQUIRED");
            dualSigningKey = new X509SecurityKey(matchedCert);
        }

        var parameters = new TokenValidationParameters
        {
            RequireSignedTokens = dualVerify,
            ValidateIssuerSigningKey = dualVerify,
            IssuerSigningKey = dualSigningKey,
            TryAllIssuerSigningKeys = false,
            ValidAlgorithms = [XmlSecurityAlgorithmUris.RsaSha256],
            ValidateIssuer = true,
            ValidIssuers = _options.ValidIssuers,
            ValidateAudience = true,
            ValidAudiences = _options.ValidAudiences,
            RequireAudience = true,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = _options.ClockSkew,
            LifetimeValidator = (notBefore, expires, _, validationParams) =>
            {
                if (!notBefore.HasValue || !expires.HasValue)
                    return false;
                DateTime nb = NormalizeUtc(notBefore.Value);
                DateTime exp = NormalizeUtc(expires.Value);
                TimeSpan skew = validationParams.ClockSkew;
                return SubtractSkewClamped(nb, skew) <= nowUtc && nowUtc < AddSkewClamped(exp, skew);
            },
            AuthenticationType = _options.AuthenticationType,
        };

        ClaimsPrincipal principal;
        SecurityToken validated;
        try
        {
            if (dualVerify)
            {
                byte[] envelopeCopy = originalSoapEnvelopeUtf8.ToArray();
                try
                {
                    using var envStream = new MemoryStream(envelopeCopy, writable: false);
                    using var envReader = XmlReader.Create(envStream, new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver = null,
                        MaxCharactersInDocument = _options.Limits.MaxDecodedCharacters,
                    });
                    var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
                    doc.Load(envReader);
                    XmlElement? assertionElem = FindDirectSamlAssertionElement(doc, expectedId);
                    if (assertionElem is null)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.TargetNotFound, "STX_XUA_ASSERTION_NOT_FOUND");
                    using var nodeReader = new XmlNodeReader(assertionElem);
                    nodeReader.MoveToContent();
                    principal = _handler.ValidateToken(nodeReader, parameters, out validated);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(envelopeCopy);
                }
            }
            else
            {
                using var stream = new MemoryStream(verifiedAssertionBytes, writable: false);
                using var reader = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = _options.Limits.MaxDecodedCharacters,
                });
                reader.MoveToContent();
                principal = _handler.ValidateToken(reader, parameters, out validated);
            }
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (SecurityTokenInvalidIssuerException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_INVALID_ISSUER", ex);
        }
        catch (SecurityTokenInvalidAudienceException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_INVALID_AUDIENCE", ex);
        }
        catch (SecurityTokenExpiredException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_TOKEN_EXPIRED", ex);
        }
        catch (SecurityTokenNotYetValidException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_TOKEN_NOT_YET_VALID", ex);
        }
        catch (SecurityTokenInvalidLifetimeException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_INVALID_LIFETIME", ex);
        }
        catch (Exception ex) when (ex is SecurityTokenException or XmlException or CryptographicException or FormatException)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_TOKEN_VALIDATION_FAILED", ex);
        }

        if (validated is not Saml2SecurityToken samlToken)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_UNEXPECTED_TOKEN_TYPE");

        return (principal, samlToken);
    }

    private X509Certificate2? FindTrustedCertificateByThumbprint(ReadOnlySpan<byte> envelopeUtf8, string expectedThumbprintSha256)
    {
        XmlSecurityPreflightResult preflight = XmlSecurityPreflight.Analyze(
            envelopeUtf8,
            AssertionSelector,
            XmlSignatureProfile.Saml2EnvelopedRsaSha256V1,
            encryptionProfile: null,
            _options.Limits);

        IReadOnlyList<X509Certificate2>? candidates = _options.SignerTrustPolicy.ResolveCandidateCertificates(preflight.UntrustedSignerHint);
        if (candidates is null)
            return null;
        for (int i = 0; i < candidates.Count; i++)
        {
            X509Certificate2? candidate = candidates[i];
            if (candidate is not null &&
                string.Equals(candidate.GetCertHashString(HashAlgorithmName.SHA256), expectedThumbprintSha256, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }
        return null;
    }

    private static XmlElement? FindDirectSamlAssertionElement(XmlDocument doc, string expectedId)
    {
        XmlElement? env = doc.DocumentElement;
        if (env is null) return null;
        foreach (XmlNode hNode in env.ChildNodes)
        {
            if (hNode is XmlElement hdr && string.Equals(hdr.LocalName, "Header", StringComparison.Ordinal) &&
                string.Equals(hdr.NamespaceURI, Soap12Namespace, StringComparison.Ordinal))
            {
                foreach (XmlNode sNode in hdr.ChildNodes)
                {
                    if (sNode is XmlElement sec && string.Equals(sec.LocalName, "Security", StringComparison.Ordinal) &&
                        string.Equals(sec.NamespaceURI, WsseNamespace, StringComparison.Ordinal))
                    {
                        foreach (XmlNode aNode in sec.ChildNodes)
                        {
                            if (aNode is XmlElement a && string.Equals(a.LocalName, "Assertion", StringComparison.Ordinal) &&
                                string.Equals(a.NamespaceURI, Saml2Namespace, StringComparison.Ordinal) &&
                                string.Equals(a.GetAttribute("ID"), expectedId, StringComparison.Ordinal))
                            {
                                return a;
                            }
                        }
                    }
                }
            }
        }
        return null;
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
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_INVALID_SUBJECT_CONFIRMATION");

        Saml2SubjectConfirmation confirmation = assertion.Subject.SubjectConfirmations.Single();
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
                ? "STX_XUA_NON_BEARER_CONFIRMATION"
                : "STX_XUA_CONFIRMATION_METHOD_NOT_ALLOWED";
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, code);
        }

        // Bearer and Holder-of-Key MUST have an IdP enveloped signature on the assertion itself.
        if (!assertionHadEnvelopedSignature && method != Saml2SubjectConfirmationMethods.SenderVouches)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_ASSERTION_NOT_SIGNED");

        Saml2SubjectConfirmationData? data = confirmation.SubjectConfirmationData;
        if (data?.NotOnOrAfter is DateTime scNotOnOrAfter)
        {
            DateTime exp = NormalizeUtc(scNotOnOrAfter);
            if (nowUtc >= AddSkewClamped(exp, _options.ClockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_CONFIRMATION_EXPIRED");
        }
        if (data?.NotBefore is DateTime scNotBefore)
        {
            DateTime nb = NormalizeUtc(scNotBefore);
            if (nowUtc < SubtractSkewClamped(nb, _options.ClockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_CONFIRMATION_NOT_YET_VALID");
        }

        if (_options.ExpectedRecipient is not null)
        {
            string? actualRecipient = data?.Recipient?.AbsoluteUri;
            if (!string.Equals(actualRecipient, _options.ExpectedRecipient, StringComparison.Ordinal))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_INVALID_RECIPIENT");
        }

        if (_options.ExpectedInResponseTo is not null)
        {
            string? actualInResponseTo = data?.InResponseTo?.Value;
            if (!string.Equals(actualInResponseTo, _options.ExpectedInResponseTo, StringComparison.Ordinal))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_INVALID_IN_RESPONSE_TO");
        }

        if (method == Saml2SubjectConfirmationMethods.HolderOfKey)
        {
            ValidateHolderOfKeyProof(verifiedAssertionBytes, proofOfPossession);
        }
        else if (method == Saml2SubjectConfirmationMethods.SenderVouches)
        {
            ValidateSenderVouchesAttestation(assertionId, proofOfPossession);
        }

        return method;
    }

    private void ValidateHolderOfKeyProof(ReadOnlySpan<byte> verifiedAssertionBytes, XuaProofOfPossession? proof)
    {
        if (proof is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_HOK_MISSING_PROOF");

        List<byte[]> keyInfoFragments = ExtractSubjectConfirmationKeyInfos(verifiedAssertionBytes);
        if (keyInfoFragments.Count == 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_HOK_MISSING_KEY_INFO");

        bool allowSoapSig = _options.AllowedHolderOfKeyProofSources.HasFlag(HolderOfKeyProofSources.SoapMessageSignature);
        bool allowTlsCert = _options.AllowedHolderOfKeyProofSources.HasFlag(HolderOfKeyProofSources.TlsClientCertificate);
        if (!allowSoapSig && !allowTlsCert)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_HOK_NO_PROOF_SOURCE");

        bool hasAnyProofSource =
            (allowSoapSig && (proof.SoapMessageSignerCertificate is not null || proof.SoapMessageSigner is not null)) ||
            (allowTlsCert && proof.TlsClientCertificate is not null);
        if (!hasAnyProofSource)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_HOK_MISSING_PROOF");

        XmlKeyInfoMatchMode mode = _options.HolderOfKeyMatchMode;
        for (int i = 0; i < keyInfoFragments.Count; i++)
        {
            XmlParsedKeyInfo parsed = XmlKeyInfoMatcher.ParseKeyInfo(keyInfoFragments[i], _options.Limits);
            if (!parsed.HasKeyMaterial)
                continue;

            if (allowSoapSig)
            {
                if (proof.SoapMessageSignerCertificate is not null &&
                    XmlKeyInfoMatcher.MatchesCertificate(parsed, proof.SoapMessageSignerCertificate, mode))
                {
                    return;
                }
                if (proof.SoapMessageSigner is not null &&
                    XmlKeyInfoMatcher.MatchesSigner(parsed, proof.SoapMessageSigner, mode))
                {
                    return;
                }
            }

            if (allowTlsCert && proof.TlsClientCertificate is not null &&
                XmlKeyInfoMatcher.MatchesCertificate(parsed, proof.TlsClientCertificate, mode))
            {
                return;
            }
        }

        throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_HOK_PROOF_MISMATCH");
    }

    private void ValidateSenderVouchesAttestation(string assertionId, XuaProofOfPossession? proof)
    {
        if (proof is null ||
            (proof.SoapMessageSigner is null && proof.SoapMessageSignerCertificate is null))
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_SV_MISSING_MESSAGE_SIGNATURE");
        }

        if (!HasSenderVouchesAssertionCoverage(proof, assertionId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_SV_ASSERTION_NOT_SIGNED");

        if (_options.SenderVouchesAttestingEntityTrustPolicy is { } attestingPolicy)
        {
            if (proof.SoapMessageSignerCertificate is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.UntrustedSigner, "STX_XUA_SV_ATTESTING_CERT_REQUIRED");

            XmlSignatureAlgorithm attestingAlg = InferSignatureAlgorithm(proof.SoapMessageSignerCertificate);
            XmlTrustDecision decision = attestingPolicy.EvaluateSigner(
                proof.SoapMessageSignerCertificate,
                attestingAlg,
                minimumRsaKeySizeBits: 2048);
            if (!decision.IsTrusted)
                throw SecurityFailures.Create(XmlSecurityFailureKind.UntrustedSigner, "STX_XUA_SV_UNTRUSTED_ATTESTING_ENTITY");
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

    private List<byte[]> ExtractSubjectConfirmationKeyInfos(ReadOnlySpan<byte> verifiedAssertionBytes)
    {
        var results = new List<byte[]>();
        using var stream = new MemoryStream(verifiedAssertionBytes.ToArray(), writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = _options.Limits.MaxDecodedCharacters,
        });

        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        doc.Load(reader);
        XmlElement? root = doc.DocumentElement;
        if (root is null)
            return results;

        foreach (XmlNode child in root.ChildNodes)
        {
            if (child is not XmlElement subject ||
                !string.Equals(subject.LocalName, "Subject", StringComparison.Ordinal) ||
                !string.Equals(subject.NamespaceURI, Saml2Namespace, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (XmlNode scNode in subject.ChildNodes)
            {
                if (scNode is not XmlElement sc ||
                    !string.Equals(sc.LocalName, "SubjectConfirmation", StringComparison.Ordinal) ||
                    !string.Equals(sc.NamespaceURI, Saml2Namespace, StringComparison.Ordinal) ||
                    !string.Equals(sc.GetAttribute("Method"), HolderOfKeyConfirmationMethod, StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (XmlNode scdNode in sc.ChildNodes)
                {
                    if (scdNode is not XmlElement scd ||
                        !string.Equals(scd.LocalName, "SubjectConfirmationData", StringComparison.Ordinal) ||
                        !string.Equals(scd.NamespaceURI, Saml2Namespace, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    foreach (XmlNode kiNode in scd.ChildNodes)
                    {
                        if (kiNode is XmlElement ki &&
                            string.Equals(ki.LocalName, "KeyInfo", StringComparison.Ordinal) &&
                            string.Equals(ki.NamespaceURI, XmlDsigNamespace, StringComparison.Ordinal))
                        {
                            results.Add(SerializeElementWithInScopeNamespaces(ki));
                        }
                    }
                }
            }
        }

        return results;
    }

    private static byte[] SerializeElementWithInScopeNamespaces(XmlElement element)
    {
        using var ms = new MemoryStream(256);
        using (var writer = XmlWriter.Create(ms, new XmlWriterSettings { OmitXmlDeclaration = true, Encoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false) }))
        using (var nodeReader = new XmlNodeReader(element))
        {
            writer.WriteNode(nodeReader, defattr: false);
        }
        return ms.ToArray();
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

    private SoapAssertionSpan ValidateSoap12XuaStructure(ReadOnlySpan<byte> utf8, CancellationToken cancellationToken)
    {
        var reader = new Utf8XmlReader(utf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = _options.Limits.MaxDepth,
            MaxAttributes = _options.Limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        var stack = new List<(string Local, string Ns, int StartOffset)>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(_options.Limits.MaxNamespaceBindings);
        var rawAttrs = new List<(string Local, string Prefix, string Value)>(8);

        int headerCount = 0;
        int bodyCount = 0;
        int securityCount = 0;
        int totalAssertionCount = 0;
        int validDirectAssertionCount = 0;
        string? assertionId = null;
        int assertionStart = -1;
        int assertionEnd = -1;
        bool hasEnvelopedSignature = false;
        long workUnits = 0;
        long maxWorkUnits = _options.Limits.MaxAggregateWorkUnits;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++workUnits > maxWorkUnits)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int depth = stack.Count + 1;
                    int elemStart = checked((int)reader.TokenStartIndex);
                    nsResolver.PushScope();

                    string prefix = reader.GetPrefix();
                    string local = reader.GetLocalName();
                    rawAttrs.Clear();

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (++workUnits > maxWorkUnits)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                        string aPrefix = reader.GetPrefix();
                        string aLocal = reader.GetLocalName();
                        string aVal = reader.GetString();
                        if (aPrefix.Length == 0 && string.Equals(aLocal, "xmlns", StringComparison.Ordinal))
                        {
                            SecurityFailures.DeclareNamespace(nsResolver, string.Empty, aVal, _options.Limits.MaxNamespaceBindings);
                        }
                        else if (string.Equals(aPrefix, "xmlns", StringComparison.Ordinal))
                        {
                            SecurityFailures.DeclareNamespace(nsResolver, aLocal, aVal, _options.Limits.MaxNamespaceBindings);
                        }
                        else
                        {
                            rawAttrs.Add((aLocal, aPrefix, aVal));
                        }
                    }

                    string ns = SecurityFailures.ResolveNamespace(nsResolver, prefix, isAttribute: false);

                    if (depth == 1)
                    {
                        if (!string.Equals(local, "Envelope", StringComparison.Ordinal) ||
                            !string.Equals(ns, Soap12Namespace, StringComparison.Ordinal))
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_NOT_SOAP12_ENVELOPE");
                        }
                    }
                    else if (depth == 2 && string.Equals(ns, Soap12Namespace, StringComparison.Ordinal))
                    {
                        if (string.Equals(local, "Header", StringComparison.Ordinal))
                            headerCount++;
                        else if (string.Equals(local, "Body", StringComparison.Ordinal))
                            bodyCount++;
                    }
                    else if (depth == 3 &&
                        string.Equals(ns, WsseNamespace, StringComparison.Ordinal) &&
                        string.Equals(local, "Security", StringComparison.Ordinal))
                    {
                        if (!IsParent(stack, "Header", Soap12Namespace))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_MISPLACED_SECURITY_HEADER");

                        securityCount++;
                        if (securityCount > 1)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_DUPLICATE_SECURITY_HEADER");

                        string? mustUnderstand = null;
                        string? role = null;
                        for (int i = 0; i < rawAttrs.Count; i++)
                        {
                            (string aLocal, string aPrefix, string aVal) = rawAttrs[i];
                            string aNs = SecurityFailures.ResolveNamespace(nsResolver, aPrefix, isAttribute: true);
                            if (string.Equals(aNs, Soap12Namespace, StringComparison.Ordinal))
                            {
                                if (string.Equals(aLocal, "mustUnderstand", StringComparison.Ordinal))
                                    mustUnderstand = aVal;
                                else if (string.Equals(aLocal, "role", StringComparison.Ordinal))
                                    role = aVal;
                            }
                        }

                        if (_options.RequireMustUnderstand &&
                            !string.Equals(mustUnderstand, "1", StringComparison.Ordinal) &&
                            !string.Equals(mustUnderstand, "true", StringComparison.Ordinal))
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_MUST_UNDERSTAND_REQUIRED");
                        }

                        if (_options.ExpectedSecurityHeaderRole is null)
                        {
                            if (role is not null)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_UNEXPECTED_SECURITY_ROLE");
                        }
                        else if (!string.Equals(role, _options.ExpectedSecurityHeaderRole, StringComparison.Ordinal))
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_UNEXPECTED_SECURITY_ROLE");
                        }
                    }

                    if (string.Equals(ns, Saml2Namespace, StringComparison.Ordinal) &&
                        string.Equals(local, "Assertion", StringComparison.Ordinal))
                    {
                        totalAssertionCount++;
                        if (depth != 4 || !IsParent(stack, "Security", WsseNamespace))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_MISPLACED_ASSERTION");

                        string? version = null;
                        string? id = null;
                        for (int i = 0; i < rawAttrs.Count; i++)
                        {
                            (string aLocal, string aPrefix, string aVal) = rawAttrs[i];
                            if (aPrefix.Length == 0)
                            {
                                if (string.Equals(aLocal, "Version", StringComparison.Ordinal)) version = aVal;
                                else if (string.Equals(aLocal, "ID", StringComparison.Ordinal)) id = aVal;
                            }
                        }

                        if (!string.Equals(version, "2.0", StringComparison.Ordinal) || string.IsNullOrEmpty(id))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_INVALID_ASSERTION_ATTRIBUTES");

                        validDirectAssertionCount++;
                        assertionId = id;
                        assertionStart = elemStart;
                    }
                    else if (depth == 5 &&
                        string.Equals(ns, XmlDsigNamespace, StringComparison.Ordinal) &&
                        string.Equals(local, "Signature", StringComparison.Ordinal) &&
                        IsParent(stack, "Assertion", Saml2Namespace))
                    {
                        hasEnvelopedSignature = true;
                    }

                    stack.Add((local, ns, elemStart));
                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement)
                {
                    int depth = stack.Count;
                    if (depth > 0)
                    {
                        (string closedLocal, string closedNs, _) = stack[depth - 1];
                        if (depth == 4 &&
                            string.Equals(closedLocal, "Assertion", StringComparison.Ordinal) &&
                            string.Equals(closedNs, Saml2Namespace, StringComparison.Ordinal))
                        {
                            assertionEnd = checked((int)reader.BytesConsumed);
                        }
                        stack.RemoveAt(depth - 1);
                        nsResolver.PopScope();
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
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw SecurityFailures.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }

        if (headerCount != 1 || bodyCount != 1 || securityCount != 1 || totalAssertionCount != 1 || validDirectAssertionCount != 1 ||
            assertionId is null || assertionStart < 0 || assertionEnd <= assertionStart)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_INVALID_SOAP_STRUCTURE");
        }

        return new SoapAssertionSpan(assertionId, assertionStart, assertionEnd, hasEnvelopedSignature);
    }

    private static bool IsParent(List<(string Local, string Ns, int StartOffset)> stack, string local, string ns) =>
        stack.Count > 0 &&
        string.Equals(stack[^1].Local, local, StringComparison.Ordinal) &&
        string.Equals(stack[^1].Ns, ns, StringComparison.Ordinal);

    private static DateTime NormalizeUtc(DateTime value) =>
        value.Kind == DateTimeKind.Local
            ? value.ToUniversalTime()
            : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DateTime AddSkewClamped(DateTime valueUtc, TimeSpan skew) =>
        DateTime.MaxValue - valueUtc <= skew ? DateTime.MaxValue : valueUtc + skew;

    private static DateTime SubtractSkewClamped(DateTime valueUtc, TimeSpan skew) =>
        valueUtc - DateTime.MinValue <= skew ? DateTime.MinValue : valueUtc - skew;

    private static DateTimeOffset AddSkewClamped(DateTimeOffset valueUtc, TimeSpan skew) =>
        DateTimeOffset.MaxValue - valueUtc <= skew ? DateTimeOffset.MaxValue : valueUtc + skew;

    private readonly record struct SoapAssertionSpan(string AssertionId, int StartOffset, int EndOffset, bool HasEnvelopedSignature);
}
