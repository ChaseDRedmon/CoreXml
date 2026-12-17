using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.CoreWCF;

namespace System.Text.Xml.CoreWCF.Security;

/// <summary>OASIS WS-Trust protocol version.</summary>
public enum WsTrustVersion
{
    /// <summary>WS-Trust 1.3 (<c>http://docs.oasis-open.org/ws-sx/ws-trust/200512</c>).</summary>
    WsTrust13 = 0,

    /// <summary>WS-Trust 1.4 (<c>http://docs.oasis-open.org/ws-sx/ws-trust/200802</c> extensions atop WS-Trust 1.3).</summary>
    WsTrust14 = 1,
}

/// <summary>OASIS WS-Trust 1.3 / 1.4 namespaces, actions, request types, key types, and token types.</summary>
public static class WsTrustConstants
{
    /// <summary>WS-Trust 1.3 XML namespace (<c>http://docs.oasis-open.org/ws-sx/ws-trust/200512</c>).</summary>
    public const string WsTrust13Namespace = "http://docs.oasis-open.org/ws-sx/ws-trust/200512";

    /// <summary>WS-Trust 1.4 XML namespace (<c>http://docs.oasis-open.org/ws-sx/ws-trust/200802</c>).</summary>
    public const string WsTrust14Namespace = "http://docs.oasis-open.org/ws-sx/ws-trust/200802";

    /// <summary>WS-Policy 1.2 XML namespace (<c>http://schemas.xmlsoap.org/ws/2004/09/policy</c>) used by <c>wsp:AppliesTo</c>.</summary>
    public const string WsPolicyNamespace = "http://schemas.xmlsoap.org/ws/2004/09/policy";

    /// <summary>WS-Identity claims dialect URI (<c>http://schemas.xmlsoap.org/ws/2005/05/identity</c>).</summary>
    public const string IdentityClaimsDialect = "http://schemas.xmlsoap.org/ws/2005/05/identity";

    /// <summary>WS-Trust 1.3 Issue RST WS-Addressing action.</summary>
    public const string IssueAction = "http://docs.oasis-open.org/ws-sx/ws-trust/200512/RST/Issue";

    /// <summary>WS-Trust 1.3 Issue RSTR WS-Addressing action.</summary>
    public const string IssueResponseAction = "http://docs.oasis-open.org/ws-sx/ws-trust/200512/RSTR/Issue";

    /// <summary>WS-Trust 1.3 Issue final RSTRC WS-Addressing action.</summary>
    public const string IssueFinalResponseAction = "http://docs.oasis-open.org/ws-sx/ws-trust/200512/RSTRC/IssueFinal";

    /// <summary>WS-Trust 1.3 Issue <c>RequestType</c> URI.</summary>
    public const string IssueRequestType = "http://docs.oasis-open.org/ws-sx/ws-trust/200512/Issue";

    /// <summary>WS-Trust 1.3 Renew <c>RequestType</c> URI.</summary>
    public const string RenewRequestType = "http://docs.oasis-open.org/ws-sx/ws-trust/200512/Renew";

    /// <summary>WS-Trust 1.3 Validate <c>RequestType</c> URI.</summary>
    public const string ValidateRequestType = "http://docs.oasis-open.org/ws-sx/ws-trust/200512/Validate";

    /// <summary>WS-Trust 1.3 Cancel <c>RequestType</c> URI.</summary>
    public const string CancelRequestType = "http://docs.oasis-open.org/ws-sx/ws-trust/200512/Cancel";

    /// <summary>WS-Trust 1.3 Bearer <c>KeyType</c> URI.</summary>
    public const string BearerKeyType = "http://docs.oasis-open.org/ws-sx/ws-trust/200512/Bearer";

    /// <summary>WS-Trust 1.3 PublicKey (Holder-of-Key) <c>KeyType</c> URI.</summary>
    public const string PublicKeyKeyType = "http://docs.oasis-open.org/ws-sx/ws-trust/200512/PublicKey";

    /// <summary>WS-Trust 1.3 SymmetricKey <c>KeyType</c> URI.</summary>
    public const string SymmetricKeyKeyType = "http://docs.oasis-open.org/ws-sx/ws-trust/200512/SymmetricKey";

    /// <summary>OASIS WSS SAML 2.0 token type URI (<c>http://docs.oasis-open.org/wss/oasis-wss-saml-token-profile-1.1#SAMLV2.0</c>).</summary>
    public const string Saml2TokenType = "http://docs.oasis-open.org/wss/oasis-wss-saml-token-profile-1.1#SAMLV2.0";

    /// <summary>SAML 2.0 assertion URN token type (<c>urn:oasis:names:tc:SAML:2.0:assertion</c>).</summary>
    public const string Saml2AssertionUrnTokenType = "urn:oasis:names:tc:SAML:2.0:assertion";
}

/// <summary>Represents a WS-Trust <c>wst:Lifetime</c> element (<c>wsu:Created</c> / <c>wsu:Expires</c>).</summary>
public sealed class WsTrustLifetime
{
    /// <summary>Gets or sets the UTC creation timestamp (<c>wsu:Created</c>).</summary>
    public DateTimeOffset? CreatedUtc { get; set; }

    /// <summary>Gets or sets the UTC expiration timestamp (<c>wsu:Expires</c>).</summary>
    public DateTimeOffset? ExpiresUtc { get; set; }

    /// <summary>Initializes a new <see cref="WsTrustLifetime"/>.</summary>
    public WsTrustLifetime(DateTimeOffset? createdUtc = null, DateTimeOffset? expiresUtc = null)
    {
        CreatedUtc = createdUtc;
        ExpiresUtc = expiresUtc;
    }
}

/// <summary>Represents a requested claim inside <c>wst:Claims</c> (<c>i:ClaimType Uri="..." Optional="..."</c>).</summary>
public sealed class WsTrustClaimType
{
    /// <summary>Gets the claim type URI.</summary>
    public string Uri { get; }

    /// <summary>Gets whether the claim is optional.</summary>
    public bool IsOptional { get; }

    /// <summary>Initializes a new <see cref="WsTrustClaimType"/>.</summary>
    public WsTrustClaimType(string uri, bool isOptional = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        Uri = uri.Trim();
        IsOptional = isOptional;
    }
}

/// <summary>
/// WS-Trust 1.3 / 1.4 <c>wst:RequestSecurityToken</c> (RST) contract supporting STS token issuance
/// for SAML 2.0 Bearer, Holder-of-Key (<c>UseKey</c>), and WS-Trust 1.4 delegation (<c>wst14:ActAs</c>).
/// </summary>
public sealed class WsTrustRequestSecurityToken
{
    /// <summary>Gets or sets the WS-Trust version (default: <see cref="WsTrustVersion.WsTrust13"/>).</summary>
    public WsTrustVersion Version { get; set; } = WsTrustVersion.WsTrust13;

    /// <summary>Gets or sets the optional <c>Context</c> correlation attribute.</summary>
    public string? Context { get; set; }

    /// <summary>Gets or sets the <c>wst:RequestType</c> URI (default: <see cref="WsTrustConstants.IssueRequestType"/>).</summary>
    public string RequestType { get; set; } = WsTrustConstants.IssueRequestType;

    /// <summary>Gets or sets the requested <c>wst:TokenType</c> URI (e.g. <see cref="WsTrustConstants.Saml2TokenType"/>).</summary>
    public string? TokenType { get; set; }

    /// <summary>Gets or sets the target relying party <c>wsp:AppliesTo/wsa:EndpointReference</c>.</summary>
    public WsAddressingEndpointReference? AppliesTo { get; set; }

    /// <summary>Gets or sets the requested <c>wst:KeyType</c> URI (Bearer, PublicKey, or SymmetricKey).</summary>
    public string? KeyType { get; set; }

    /// <summary>Gets or sets the optional requested key size in bits (<c>wst:KeySize</c>).</summary>
    public int? KeySize { get; set; }

    /// <summary>Gets or sets the optional requested <c>wst:Lifetime</c>.</summary>
    public WsTrustLifetime? Lifetime { get; set; }

    /// <summary>Gets or sets an optional X.509 certificate DER payload emitted inside <c>wst:UseKey/ds:KeyInfo/ds:X509Data/ds:X509Certificate</c>.</summary>
    public ReadOnlyMemory<byte> UseKeyCertificateDer { get; set; }

    /// <summary>Gets or sets optional raw UTF-8 XML placed inside <c>wst:UseKey</c> when <see cref="UseKeyCertificateDer"/> is empty.</summary>
    public ReadOnlyMemory<byte> UseKeyRawXmlUtf8 { get; set; }

    /// <summary>Gets or sets optional raw UTF-8 XML placed inside WS-Trust 1.4 <c>wst14:ActAs</c> (for on-behalf-of / delegation).</summary>
    public ReadOnlyMemory<byte> ActAsRawXmlUtf8 { get; set; }

    /// <summary>Gets or sets the <c>wst:Claims/@Dialect</c> URI (defaults to <see cref="WsTrustConstants.IdentityClaimsDialect"/> when <see cref="Claims"/> is non-empty).</summary>
    public string? ClaimsDialect { get; set; }

    /// <summary>Gets the list of requested <c>ClaimType</c> entries inside <c>wst:Claims</c>.</summary>
    public IList<WsTrustClaimType> Claims { get; } = [];
}

/// <summary>
/// WS-Trust 1.3 / 1.4 <c>wst:RequestSecurityTokenResponse</c> (RSTR) contract preserving the exact
/// UTF-8 wire bytes of <c>wst:RequestedSecurityToken</c> so embedded SAML 2.0 XMLDSig signatures remain intact.
/// </summary>
public sealed class WsTrustRequestSecurityTokenResponse
{
    /// <summary>Gets or sets the WS-Trust version (default: <see cref="WsTrustVersion.WsTrust13"/>).</summary>
    public WsTrustVersion Version { get; set; } = WsTrustVersion.WsTrust13;

    /// <summary>Gets or sets the optional <c>Context</c> correlation attribute.</summary>
    public string? Context { get; set; }

    /// <summary>Gets or sets the issued <c>wst:TokenType</c> URI.</summary>
    public string? TokenType { get; set; }

    /// <summary>Gets or sets the relying party <c>wsp:AppliesTo/wsa:EndpointReference</c>.</summary>
    public WsAddressingEndpointReference? AppliesTo { get; set; }

    /// <summary>Gets or sets the issued <c>wst:Lifetime</c>.</summary>
    public WsTrustLifetime? Lifetime { get; set; }

    /// <summary>Gets or sets the optional <c>wst:KeySize</c> in bits.</summary>
    public int? KeySize { get; set; }

    /// <summary>
    /// Gets or sets the exact UTF-8 bytes of the inner security token element inside <c>wst:RequestedSecurityToken</c>
    /// (for example, a signed <c>&lt;saml:Assertion ...&gt;...&lt;/saml:Assertion&gt;</c> with original whitespace preserved).
    /// </summary>
    public ReadOnlyMemory<byte> RequestedSecurityTokenUtf8 { get; set; }

    /// <summary>Gets or sets the optional <c>wst:RequestedAttachedReference</c> token identifier (e.g. SAML Assertion ID).</summary>
    public string? RequestedAttachedReferenceId { get; set; }

    /// <summary>Gets or sets the optional <c>wst:RequestedUnattachedReference</c> token identifier (e.g. SAML Assertion ID).</summary>
    public string? RequestedUnattachedReferenceId { get; set; }
}

/// <summary>WS-Trust 1.3 / 1.4 <c>wst:RequestSecurityTokenResponseCollection</c> (RSTRC) envelope.</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Matches the OASIS WS-Trust 1.3 RequestSecurityTokenResponseCollection wire contract name.")]
public sealed class WsTrustRequestSecurityTokenResponseCollection
{
    /// <summary>Gets or sets the WS-Trust version (default: <see cref="WsTrustVersion.WsTrust13"/>).</summary>
    public WsTrustVersion Version { get; set; } = WsTrustVersion.WsTrust13;

    /// <summary>Gets the ordered list of <see cref="WsTrustRequestSecurityTokenResponse"/> items.</summary>
    public IList<WsTrustRequestSecurityTokenResponse> Responses { get; } = [];
}
