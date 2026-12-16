using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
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

/// <summary>Configuration for IHE XUA SAML 2.0 bearer assertion validation before CoreWCF dispatch.</summary>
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

    /// <summary>Gets whether the SOAP <c>Body</c> was cryptographically protected by this validation step (always <see langword="false"/> for XUA assertion-only validation).</summary>
    public bool SoapBodyIsProtected => false;

    internal AuthenticatedXuaContext(
        string assertionId,
        string issuer,
        XmlVerifiedSigner signer,
        ClaimsPrincipal principal,
        DateTimeOffset notBeforeUtc,
        DateTimeOffset notOnOrAfterUtc,
        string replayKeyHashSha256)
    {
        AssertionId = assertionId;
        Issuer = issuer;
        Signer = signer;
        Principal = principal;
        NotBeforeUtc = notBeforeUtc;
        NotOnOrAfterUtc = notOnOrAfterUtc;
        ReplayKeyHashSha256 = replayKeyHashSha256;
    }
}

/// <summary>
/// Validates signed IHE XUA SAML 2.0 bearer assertions carried in SOAP 1.2 <c>wsse:Security</c> headers
/// prior to CoreWCF dispatch while preserving original wire whitespace and namespace context.
/// </summary>
public sealed class XuaSamlAssertionValidator
{
    internal const string Soap12Namespace = "http://www.w3.org/2003/05/soap-envelope";
    internal const string WsseNamespace = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    internal const string Saml2Namespace = "urn:oasis:names:tc:SAML:2.0:assertion";
    private const string BearerConfirmationMethod = "urn:oasis:names:tc:SAML:2.0:cm:bearer";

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
        if (string.IsNullOrWhiteSpace(options.AuthenticationType))
            throw new ArgumentException("AuthenticationType cannot be null or whitespace.", nameof(options));

        _options = options;
        _handler = new Saml2SecurityTokenHandler { MaximumTokenSizeInBytes = options.Limits.MaxInputBytes };
    }

    /// <summary>
    /// Validates a bounded SOAP 1.2 UTF-8 envelope containing an IHE XUA SAML 2.0 bearer assertion.
    /// Fails closed on any structural, cryptographic, trust, SAML policy, or replay violation.
    /// </summary>
    public AuthenticatedXuaContext Validate(ReadOnlySpan<byte> soapEnvelopeUtf8, CancellationToken cancellationToken = default) =>
        ValidateCore(soapEnvelopeUtf8, out _, out _, cancellationToken);

    internal AuthenticatedXuaContext ValidateCore(
        ReadOnlySpan<byte> soapEnvelopeUtf8,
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
        ValidateSoap12XuaStructure(soapEnvelopeUtf8, cancellationToken);

        // Stage 2: Native UTF-8 XMLDSig verification & trust policy enforcement over original wire bytes.
        failedStage = "signature";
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

        string expectedId = verified.TargetId
            ?? throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_MISSING_ASSERTION_ID");

        // Stage 3: SAML 2.0 token policy & claim validation over ONLY the verified assertion bytes.
        failedStage = "token-policy";
        DateTimeOffset nowUtc = _options.TimeProvider.GetUtcNow();
        DateTime nowDateTimeUtc = nowUtc.UtcDateTime;

        byte[] verifiedAssertionBytes = verified.ToUtf8Bytes();
        ClaimsPrincipal principal;
        Saml2SecurityToken samlToken;

        try
        {
            (principal, samlToken) = ValidateSaml2TokenPolicy(
                soapEnvelopeUtf8,
                verifiedAssertionBytes,
                expectedId,
                verified.Signer,
                nowDateTimeUtc);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(verifiedAssertionBytes);
        }

        // Strict binding between XMLDSig-verified ID and SAML 2.0 assertion ID + bearer subject confirmation.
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

        ValidateBearerSubjectConfirmation(assertion, nowDateTimeUtc);

        if (principal.Identity?.IsAuthenticated != true)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_XUA_UNAUTHENTICATED_PRINCIPAL");

        DateTimeOffset notBeforeUtc = new(NormalizeUtc(assertion.Conditions.NotBefore.Value));
        DateTimeOffset notOnOrAfterUtc = new(NormalizeUtc(assertion.Conditions.NotOnOrAfter.Value));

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
            verified.Signer,
            principal,
            notBeforeUtc,
            notOnOrAfterUtc,
            keyHash);
    }

    private (ClaimsPrincipal Principal, Saml2SecurityToken Token) ValidateSaml2TokenPolicy(
        ReadOnlySpan<byte> originalSoapEnvelopeUtf8,
        byte[] verifiedAssertionBytes,
        string expectedId,
        XmlVerifiedSigner verifiedSigner,
        DateTime nowUtc)
    {
        bool dualVerify = _options.VerificationMode == XuaVerificationMode.DualVerify;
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

    private void ValidateBearerSubjectConfirmation(Saml2Assertion assertion, DateTime nowUtc)
    {
        if (assertion.Subject is null || assertion.Subject.SubjectConfirmations.Count != 1)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_INVALID_SUBJECT_CONFIRMATION");

        Saml2SubjectConfirmation confirmation = assertion.Subject.SubjectConfirmations.Single();
        if (confirmation.Method is null ||
            !string.Equals(confirmation.Method.AbsoluteUri, BearerConfirmationMethod, StringComparison.Ordinal))
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_NON_BEARER_CONFIRMATION");
        }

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
    }

    private void ValidateSoap12XuaStructure(ReadOnlySpan<byte> utf8, CancellationToken cancellationToken)
    {
        int maxDepth = _options.Limits.MaxDepth < int.MaxValue ? _options.Limits.MaxDepth + 1 : int.MaxValue;
        int maxAttrs = Math.Min(_options.Limits.MaxAttributesPerElement, int.MaxValue - 2) + 1;
        var reader = new Utf8XmlReader(utf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = maxDepth,
            MaxAttributes = maxAttrs,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        var stack = new List<(string Local, string Ns)>(16);
        var bindings = new List<(string Prefix, string Uri, int Depth)>(16);
        var rawAttrs = new List<(string Local, string Prefix, string Value)>(8);

        int headerCount = 0;
        int bodyCount = 0;
        int securityCount = 0;
        int totalAssertionCount = 0;
        int validDirectAssertionCount = 0;
        long workUnits = 0;
        long maxWorkUnits = _options.Limits.MaxAggregateWorkUnits;
        int maxBindings = _options.Limits.MaxNamespaceBindings;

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
                    if (depth > _options.Limits.MaxDepth)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DEPTH");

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
                            if (bindings.Count >= maxBindings)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_NAMESPACES");
                            bindings.Add((string.Empty, aVal, depth));
                        }
                        else if (string.Equals(aPrefix, "xmlns", StringComparison.Ordinal))
                        {
                            if (bindings.Count >= maxBindings)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_NAMESPACES");
                            bindings.Add((aLocal, aVal, depth));
                        }
                        else
                        {
                            rawAttrs.Add((aLocal, aPrefix, aVal));
                        }
                    }

                    string ns = ResolveNamespace(prefix, bindings, isAttribute: false);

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
                            string aNs = ResolveNamespace(aPrefix, bindings, isAttribute: true);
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
                    }

                    stack.Add((local, ns));
                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement)
                {
                    int depth = stack.Count;
                    if (depth > 0)
                        stack.RemoveAt(depth - 1);
                    while (bindings.Count > 0 && bindings[^1].Depth == depth)
                        bindings.RemoveAt(bindings.Count - 1);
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
        catch (InvalidOperationException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_READER", ex);
        }
        catch (Exception ex) when (ex is FormatException or XmlProcessingException)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }

        if (headerCount != 1 || bodyCount != 1 || securityCount != 1 || totalAssertionCount != 1 || validDirectAssertionCount != 1)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_XUA_INVALID_SOAP_STRUCTURE");
    }

    private static bool IsParent(List<(string Local, string Ns)> stack, string local, string ns) =>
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

    private static string ResolveNamespace(string prefix, List<(string Prefix, string Uri, int Depth)> bindings, bool isAttribute)
    {
        if (prefix.Length == 0 && isAttribute)
            return string.Empty;
        if (string.Equals(prefix, "xml", StringComparison.Ordinal))
            return "http://www.w3.org/XML/1998/namespace";
        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal))
            return "http://www.w3.org/2000/xmlns/";
        for (int i = bindings.Count - 1; i >= 0; i--)
        {
            if (string.Equals(bindings[i].Prefix, prefix, StringComparison.Ordinal))
                return bindings[i].Uri;
        }
        return string.Empty;
    }
}
