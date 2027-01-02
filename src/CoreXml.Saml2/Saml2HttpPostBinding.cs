using System.Security.Cryptography;
using CoreXml.Cryptography;

namespace CoreXml.Saml2;

/// <summary>Structured, HTML-free representation of a SAML 2.0 HTTP-POST binding payload.</summary>
public sealed record Saml2HttpPostPayload(
    string FieldName,
    string Base64Message,
    string? RelayState);

/// <summary>
/// Bounded, HTML-free OASIS SAML 2.0 HTTP-POST binding helper for Base64 message encoding/decoding
/// and XMLDSig verification via <see cref="Saml2ProtocolVerifier"/>.
/// </summary>
public static class Saml2HttpPostBinding
{
    /// <summary>Encodes a UTF-8 SAML 2.0 message as a structured HTTP-POST form payload (no HTML emission).</summary>
    public static Saml2HttpPostPayload EncodeRequest(ReadOnlySpan<byte> requestXmlUtf8, string? relayState = null, Saml2Limits? limits = null) =>
        EncodeCore("SAMLRequest", requestXmlUtf8, relayState, limits);

    /// <summary>Encodes a UTF-8 SAML 2.0 response as a structured HTTP-POST form payload (no HTML emission).</summary>
    public static Saml2HttpPostPayload EncodeResponse(ReadOnlySpan<byte> responseXmlUtf8, string? relayState = null, Saml2Limits? limits = null) =>
        EncodeCore("SAMLResponse", responseXmlUtf8, relayState, limits);

    /// <summary>Decodes a Base64 HTTP-POST SAML message payload with strict size bounds.</summary>
    public static byte[] DecodeMessage(string base64Message, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(base64Message);
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        if (base64Message.Length == 0)
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_EMPTY_INPUT");
        if (base64Message.Length > effective.MaxPostBase64Bytes)
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_BASE64_BYTES");
        // Reject markup injection inside Base64 payload explicitly.
        if (base64Message.Contains('<', StringComparison.Ordinal) || base64Message.Contains('>', StringComparison.Ordinal))
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_INVALID_BASE64");

        byte[] decoded = Saml2HttpRedirectBinding.DecodeStrictBase64(base64Message, effective.MaxPostBase64Bytes);
        if (decoded.Length > effective.MaxXmlBytes)
        {
            CryptographicOperations.ZeroMemory(decoded);
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_XML_BYTES");
        }
        return decoded;
    }

    /// <summary>Decodes a Base64 HTTP-POST <c>SAMLResponse</c> and verifies it via <see cref="Saml2ProtocolVerifier.VerifyResponse"/>.</summary>
    public static Saml2VerifiedResponse DecodeAndVerifyResponse(
        string base64Response,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null)
    {
        Saml2VerificationOptions effective = options ?? Saml2VerificationOptions.Default;
        byte[] xml = DecodeMessage(base64Response, effective.Limits);
        try
        {
            return Saml2ProtocolVerifier.VerifyResponse(xml, trustPolicy, effective);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(xml);
        }
    }

    /// <summary>Decodes a Base64 HTTP-POST <c>SAMLResponse</c> and verifies it asynchronously via <see cref="Saml2ProtocolVerifier.VerifyResponseAsync(ReadOnlyMemory{byte}, IXmlSignerTrustPolicy, Saml2VerificationOptions?, CancellationToken)"/>.</summary>
    public static async ValueTask<Saml2VerifiedResponse> DecodeAndVerifyResponseAsync(
        string base64Response,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Saml2VerificationOptions effective = options ?? Saml2VerificationOptions.Default;
        byte[] xml = DecodeMessage(base64Response, effective.Limits);
        try
        {
            return await Saml2ProtocolVerifier.VerifyResponseAsync(xml, trustPolicy, effective, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(xml);
        }
    }

    /// <summary>Decodes a Base64 HTTP-POST <c>SAMLRequest</c> and verifies it via <see cref="Saml2ProtocolVerifier.VerifyAuthnRequest"/>.</summary>
    public static (Saml2AuthnRequest Request, XmlVerifiedSigner Signer) DecodeAndVerifyAuthnRequest(
        string base64Request,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null)
    {
        Saml2VerificationOptions effective = options ?? Saml2VerificationOptions.Default;
        byte[] xml = DecodeMessage(base64Request, effective.Limits);
        try
        {
            return Saml2ProtocolVerifier.VerifyAuthnRequest(xml, trustPolicy, effective);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(xml);
        }
    }

    /// <summary>Decodes a Base64 HTTP-POST <c>LogoutRequest</c> and verifies it via <see cref="Saml2ProtocolVerifier.VerifyLogoutRequest"/>.</summary>
    public static (Saml2LogoutRequest Request, XmlVerifiedSigner Signer) DecodeAndVerifyLogoutRequest(
        string base64Request,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null)
    {
        Saml2VerificationOptions effective = options ?? Saml2VerificationOptions.Default;
        byte[] xml = DecodeMessage(base64Request, effective.Limits);
        try
        {
            return Saml2ProtocolVerifier.VerifyLogoutRequest(xml, trustPolicy, effective);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(xml);
        }
    }

    /// <summary>Decodes a Base64 HTTP-POST <c>LogoutResponse</c> and verifies it via <see cref="Saml2ProtocolVerifier.VerifyLogoutResponse"/>.</summary>
    public static (Saml2LogoutResponse Response, XmlVerifiedSigner Signer) DecodeAndVerifyLogoutResponse(
        string base64Response,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null)
    {
        Saml2VerificationOptions effective = options ?? Saml2VerificationOptions.Default;
        byte[] xml = DecodeMessage(base64Response, effective.Limits);
        try
        {
            return Saml2ProtocolVerifier.VerifyLogoutResponse(xml, trustPolicy, effective);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(xml);
        }
    }

    private static Saml2HttpPostPayload EncodeCore(string fieldName, ReadOnlySpan<byte> utf8Xml, string? relayState, Saml2Limits? limits)
    {
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        if (utf8Xml.IsEmpty)
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_EMPTY_INPUT");
        if (utf8Xml.Length > effective.MaxXmlBytes)
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_XML_BYTES");

        string base64 = Convert.ToBase64String(utf8Xml);
        if (base64.Length > effective.MaxPostBase64Bytes)
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_BASE64_BYTES");

        return new Saml2HttpPostPayload(fieldName, base64, relayState);
    }
}
