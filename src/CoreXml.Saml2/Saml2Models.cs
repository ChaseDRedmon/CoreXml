using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;

namespace CoreXml.Saml2;

/// <summary>Represents a SAML 2.0 <c>saml:NameID</c> element.</summary>
public sealed record Saml2NameId(
    string Value,
    string? Format = null,
    string? NameQualifier = null,
    string? SpNameQualifier = null);

/// <summary>Represents a SAML 2.0 <c>saml:Issuer</c> element.</summary>
public sealed record Saml2Issuer(
    string Value,
    string? Format = null);

/// <summary>Represents a SAML 2.0 <c>saml:SubjectConfirmationData</c> element.</summary>
public sealed record Saml2SubjectConfirmationData(
    DateTimeOffset? NotBefore = null,
    DateTimeOffset? NotOnOrAfter = null,
    string? Recipient = null,
    string? InResponseTo = null,
    string? Address = null);

/// <summary>Represents a SAML 2.0 <c>saml:SubjectConfirmation</c> element.</summary>
public sealed record Saml2SubjectConfirmation(
    string Method,
    Saml2SubjectConfirmationData? ConfirmationData = null);

/// <summary>Represents a SAML 2.0 <c>saml:Subject</c> element.</summary>
public sealed record Saml2Subject(
    Saml2NameId? NameId,
    IReadOnlyList<Saml2SubjectConfirmation> Confirmations);

/// <summary>Represents a SAML 2.0 <c>saml:AudienceRestriction</c> element.</summary>
public sealed record Saml2AudienceRestriction(IReadOnlyList<string> Audiences);

/// <summary>Represents a SAML 2.0 <c>saml:Conditions</c> element.</summary>
public sealed record Saml2Conditions(
    DateTimeOffset? NotBefore = null,
    DateTimeOffset? NotOnOrAfter = null,
    IReadOnlyList<Saml2AudienceRestriction>? AudienceRestrictions = null);

/// <summary>Represents a SAML 2.0 <c>saml:AuthnContext</c> element.</summary>
public sealed record Saml2AuthnContext(
    string? AuthnContextClassRef = null,
    string? AuthnContextDeclRef = null);

/// <summary>Represents a SAML 2.0 <c>saml:AuthnStatement</c> element.</summary>
public sealed record Saml2AuthnStatement(
    DateTimeOffset AuthnInstant,
    Saml2AuthnContext AuthnContext,
    string? SessionIndex = null,
    DateTimeOffset? SessionNotOnOrAfter = null);

/// <summary>Represents a SAML 2.0 <c>saml:Attribute</c> element.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Matches OASIS SAML 2.0 Assertion <saml:Attribute> element name.")]
public sealed record Saml2Attribute(
    string Name,
    IReadOnlyList<string> Values,
    string? NameFormat = null,
    string? FriendlyName = null);

/// <summary>Represents a SAML 2.0 <c>saml:AttributeStatement</c> element.</summary>
public sealed record Saml2AttributeStatement(IReadOnlyList<Saml2Attribute> Attributes);

/// <summary>Represents a SAML 2.0 <c>samlp:StatusCode</c> element.</summary>
public sealed record Saml2StatusCode(string Value, Saml2StatusCode? SubCode = null);

/// <summary>Represents a SAML 2.0 <c>samlp:Status</c> element.</summary>
public sealed record Saml2Status(Saml2StatusCode StatusCode, string? StatusMessage = null);

/// <summary>Represents a SAML 2.0 <c>saml:Assertion</c> element.</summary>
public sealed record Saml2Assertion(
    string Id,
    DateTimeOffset IssueInstant,
    Saml2Issuer Issuer,
    Saml2Subject? Subject = null,
    Saml2Conditions? Conditions = null,
    IReadOnlyList<Saml2AuthnStatement>? AuthnStatements = null,
    IReadOnlyList<Saml2AttributeStatement>? AttributeStatements = null,
    string Version = "2.0");

/// <summary>Represents a SAML 2.0 <c>samlp:AuthnRequest</c> element.</summary>
public sealed record Saml2AuthnRequest(
    string Id,
    DateTimeOffset IssueInstant,
    Saml2Issuer Issuer,
    string? Destination = null,
    string? AssertionConsumerServiceUrl = null,
    string? ProtocolBinding = null,
    bool? ForceAuthn = null,
    bool? IsPassive = null,
    string? NameIdPolicyFormat = null,
    bool? NameIdPolicyAllowCreate = null,
    string Version = "2.0");

/// <summary>Represents a SAML 2.0 <c>samlp:Response</c> element.</summary>
public sealed record Saml2Response(
    string Id,
    DateTimeOffset IssueInstant,
    Saml2Status Status,
    Saml2Issuer? Issuer = null,
    string? Destination = null,
    string? InResponseTo = null,
    IReadOnlyList<Saml2Assertion>? Assertions = null,
    string Version = "2.0");

/// <summary>Represents a SAML 2.0 <c>samlp:LogoutRequest</c> element.</summary>
public sealed record Saml2LogoutRequest(
    string Id,
    DateTimeOffset IssueInstant,
    Saml2Issuer Issuer,
    Saml2NameId NameId,
    string? Destination = null,
    string? Reason = null,
    DateTimeOffset? NotOnOrAfter = null,
    string? SessionIndex = null,
    string Version = "2.0");

/// <summary>Represents a SAML 2.0 <c>samlp:LogoutResponse</c> element.</summary>
public sealed record Saml2LogoutResponse(
    string Id,
    DateTimeOffset IssueInstant,
    Saml2Status Status,
    Saml2Issuer? Issuer = null,
    string? Destination = null,
    string? InResponseTo = null,
    string Version = "2.0");

/// <summary>Specifies the intended use of a SAML 2.0 metadata <c>md:KeyDescriptor</c>.</summary>
public enum Saml2KeyUse
{
    /// <summary>Key descriptor does not specify a <c>use</c> attribute (usable for both signing and encryption).</summary>
    Unspecified = 0,

    /// <summary>Key descriptor is restricted to <c>signing</c>.</summary>
    Signing = 1,

    /// <summary>Key descriptor is restricted to <c>encryption</c>.</summary>
    Encryption = 2,
}

/// <summary>Represents a SAML 2.0 metadata <c>md:KeyDescriptor</c> element.</summary>
public sealed record Saml2KeyDescriptor(
    Saml2KeyUse Use,
    IReadOnlyList<ReadOnlyMemory<byte>> CertificatesDer,
    string? KeyName = null);

/// <summary>Represents a SAML 2.0 metadata endpoint (<c>SingleSignOnService</c> or <c>SingleLogoutService</c>).</summary>
public sealed record Saml2Endpoint(
    string Binding,
    string Location,
    string? ResponseLocation = null);

/// <summary>Represents a SAML 2.0 metadata indexed endpoint (<c>AssertionConsumerService</c>).</summary>
public sealed record Saml2IndexedEndpoint(
    string Binding,
    string Location,
    int Index,
    bool? IsDefault = null,
    string? ResponseLocation = null);

/// <summary>Represents a SAML 2.0 <c>md:IDPSSODescriptor</c> element.</summary>
public sealed record Saml2IdpSsoDescriptor(
    IReadOnlyList<string> ProtocolSupportEnumeration,
    IReadOnlyList<Saml2KeyDescriptor> KeyDescriptors,
    IReadOnlyList<Saml2Endpoint> SingleSignOnServices,
    IReadOnlyList<Saml2Endpoint>? SingleLogoutServices = null,
    IReadOnlyList<string>? NameIdFormats = null,
    bool? WantAuthnRequestsSigned = null);

/// <summary>Represents a SAML 2.0 <c>md:SPSSODescriptor</c> element.</summary>
public sealed record Saml2SpSsoDescriptor(
    IReadOnlyList<string> ProtocolSupportEnumeration,
    IReadOnlyList<Saml2KeyDescriptor> KeyDescriptors,
    IReadOnlyList<Saml2IndexedEndpoint> AssertionConsumerServices,
    IReadOnlyList<Saml2Endpoint>? SingleLogoutServices = null,
    IReadOnlyList<string>? NameIdFormats = null,
    bool? AuthnRequestsSigned = null,
    bool? WantAssertionsSigned = null);

/// <summary>Represents a SAML 2.0 <c>md:EntityDescriptor</c> element.</summary>
public sealed record Saml2EntityDescriptor(
    string EntityId,
    string? Id = null,
    DateTimeOffset? ValidUntil = null,
    TimeSpan? CacheDuration = null,
    Saml2IdpSsoDescriptor? IdpSsoDescriptor = null,
    Saml2SpSsoDescriptor? SpSsoDescriptor = null);

/// <summary>Represents a SAML 2.0 <c>md:EntitiesDescriptor</c> bundle.</summary>
public sealed record Saml2EntitiesDescriptor(
    IReadOnlyList<Saml2EntityDescriptor> Entities,
    string? Id = null,
    string? Name = null,
    DateTimeOffset? ValidUntil = null,
    TimeSpan? CacheDuration = null);

/// <summary>
/// Resolved, caller-owned trusted entity extracted from verified SAML 2.0 metadata supporting seamless key rollover.
/// Dispose to release materialized <see cref="X509Certificate2"/> instances.
/// </summary>
public sealed class Saml2TrustedEntity : IDisposable
{
    private readonly X509Certificate2[] _signingCertificates;
    private readonly X509Certificate2[] _encryptionCertificates;
    private readonly X509Certificate2[] _ownedCertificates;
    private bool _disposed;

    /// <summary>Gets the entity ID URI.</summary>
    public string EntityId { get; }

    /// <summary>Gets the metadata validity expiration timestamp, if declared.</summary>
    public DateTimeOffset? ValidUntil { get; }

    /// <summary>Gets all active signing certificates (including rollover keys).</summary>
    public IReadOnlyList<X509Certificate2> SigningCertificates
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _signingCertificates;
        }
    }

    /// <summary>Gets all active encryption certificates (including rollover keys).</summary>
    public IReadOnlyList<X509Certificate2> EncryptionCertificates
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _encryptionCertificates;
        }
    }

    /// <summary>Gets the resolved SSO endpoints.</summary>
    public IReadOnlyList<Saml2Endpoint> SingleSignOnServices { get; }

    /// <summary>Gets the resolved ACS endpoints.</summary>
    public IReadOnlyList<Saml2IndexedEndpoint> AssertionConsumerServices { get; }

    internal Saml2TrustedEntity(
        string entityId,
        DateTimeOffset? validUntil,
        X509Certificate2[] signingCertificates,
        X509Certificate2[] encryptionCertificates,
        IReadOnlyList<Saml2Endpoint> singleSignOnServices,
        IReadOnlyList<Saml2IndexedEndpoint> assertionConsumerServices,
        X509Certificate2[]? ownedCertificates = null)
    {
        EntityId = entityId;
        ValidUntil = validUntil;
        _signingCertificates = signingCertificates;
        _encryptionCertificates = encryptionCertificates;
        _ownedCertificates = ownedCertificates ?? CombineDistinct(signingCertificates, encryptionCertificates);
        SingleSignOnServices = singleSignOnServices;
        AssertionConsumerServices = assertionConsumerServices;
    }

    /// <summary>
    /// Builds a <see cref="PinnedCertificateTrustPolicy"/> over all active signing certificates (including rollover keys).
    /// </summary>
    public PinnedCertificateTrustPolicy CreateSigningTrustPolicy(
        TimeProvider? timeProvider = null,
        TimeSpan? clockSkew = null,
        bool enforceValidityWindow = true,
        bool requireDigitalSignatureKeyUsage = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_signingCertificates.Length == 0)
            throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_NO_SIGNING_KEYS");
        return new PinnedCertificateTrustPolicy(
            _signingCertificates,
            timeProvider,
            clockSkew,
            enforceValidityWindow,
            requireDigitalSignatureKeyUsage);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (X509Certificate2 cert in _ownedCertificates)
            cert.Dispose();
    }

    private static X509Certificate2[] CombineDistinct(X509Certificate2[] signing, X509Certificate2[] encryption)
    {
        var owned = new List<X509Certificate2>(signing.Length + encryption.Length);
        for (int i = 0; i < signing.Length; i++)
        {
            if (!ContainsReference(owned, signing[i]))
                owned.Add(signing[i]);
        }
        for (int i = 0; i < encryption.Length; i++)
        {
            if (!ContainsReference(owned, encryption[i]))
                owned.Add(encryption[i]);
        }
        return [.. owned];
    }

    private static bool ContainsReference(List<X509Certificate2> list, X509Certificate2 target)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], target))
                return true;
        }
        return false;
    }
}

/// <summary>Options controlling SAML 2.0 signature verification and optional assertion condition checks.</summary>
public sealed class Saml2VerificationOptions
{
    private TimeSpan _maxAssertionLifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// Gets stateless default verification options using <see cref="Saml2SignatureProfiles.ModernV1"/>.
    /// Does not share a global replay cache across unrelated callers; construct a new <see cref="Saml2VerificationOptions"/>
    /// with a shared <see cref="ReplayCache"/> for production assertion verification.
    /// </summary>
    public static Saml2VerificationOptions Default { get; } = new() { ReplayCache = null };

    /// <summary>Gets or initializes the XMLDSig signature profile.</summary>
    public XmlSignatureProfile SignatureProfile { get; init; } = Saml2SignatureProfiles.ModernV1;

    /// <summary>Gets or initializes the bounded SAML 2.0 resource limits.</summary>
    public Saml2Limits Limits { get; init; } = Saml2Limits.Default;

    /// <summary>Gets or initializes the time source used for validity checks.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Gets or initializes allowed clock skew for <c>NotBefore</c>, <c>NotOnOrAfter</c>, and <c>validUntil</c> checks.</summary>
    public TimeSpan ClockSkew { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Gets or initializes whether to enforce assertion lifetime conditions (<c>NotBefore</c>/<c>NotOnOrAfter</c>).</summary>
    public bool ValidateLifetime { get; init; } = true;

    /// <summary>
    /// Gets or initializes the maximum permitted assertion lifetime (<c>NotOnOrAfter - NotBefore</c>, or <c>NotOnOrAfter - IssueInstant</c> when <c>NotBefore</c> is absent).
    /// Defaults to 1 hour; must be between 1 tick and 24 hours.
    /// </summary>
    public TimeSpan MaxAssertionLifetime
    {
        get => _maxAssertionLifetime;
        init
        {
            if (value <= TimeSpan.Zero || value > TimeSpan.FromHours(24))
                throw new ArgumentOutOfRangeException(nameof(value), "MaxAssertionLifetime must be between 1 tick and 24 hours.");
            _maxAssertionLifetime = value;
        }
    }

    /// <summary>
    /// Gets or initializes the replay cache enforced after assertion signature and condition verification.
    /// Defaults to a new <see cref="BoundedXmlReplayCache"/> on constructed instances so standalone verification fails closed on replays.
    /// </summary>
    public IXmlAsyncReplayCache? ReplayCache { get; init; } = new BoundedXmlReplayCache();

    /// <summary>Gets or initializes the expected audience URI checked against <c>AudienceRestriction</c> when specified.</summary>
    public string? ExpectedAudience { get; init; }

    /// <summary>Gets or initializes the expected recipient URI checked against <c>SubjectConfirmationData/@Recipient</c> when specified.</summary>
    public string? ExpectedRecipient { get; init; }

    /// <summary>Gets or initializes the expected <c>InResponseTo</c> request ID when specified.</summary>
    public string? ExpectedInResponseTo { get; init; }

    /// <summary>Gets or initializes an optional privacy-safe audit callback invoked for every verification outcome.</summary>
    public Action<XmlSecurityAuditEvent>? AuditCallback { get; init; }
}

/// <summary>Authenticated SAML 2.0 assertion together with verified signer metadata.</summary>
public sealed record Saml2VerifiedAssertion(
    Saml2Assertion Assertion,
    XmlVerifiedSigner Signer,
    string ProfileName);

/// <summary>Authenticated SAML 2.0 response together with verified signer metadata and whether the Response or Assertion held the signature.</summary>
public sealed record Saml2VerifiedResponse(
    Saml2Response Response,
    Saml2Assertion Assertion,
    XmlVerifiedSigner Signer,
    bool IsResponseSigned,
    string ProfileName);

/// <summary>Authenticated SAML 2.0 metadata object together with verified signer metadata.</summary>
public sealed record Saml2VerifiedMetadata<T>(
    T Metadata,
    XmlVerifiedSigner Signer,
    string ProfileName);
