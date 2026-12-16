using System.Text;
using System.Text.Xml.Cryptography;
using Microsoft.AspNetCore.Http;

namespace System.Text.Xml.CoreWCF.Security;

/// <summary>
/// Privacy-safe structured security audit record emitted for SOAP security middleware decisions.
/// Contains only non-sensitive metadata (stage, outcome, constant failure code, SHA-256 key/signer hashes);
/// raw SAML assertions, claims, signatures, and patient/clinical payloads are never included.
/// </summary>
public sealed class SoapSecurityAuditEvent
{
    /// <summary>Gets whether the request passed security validation and was allowed to proceed to CoreWCF dispatch.</summary>
    public bool Succeeded { get; }

    /// <summary>Gets the constant security stage label (e.g., <c>accepted</c>, <c>preflight</c>, <c>signature</c>, <c>token-policy</c>, <c>replay</c>).</summary>
    public string Stage { get; }

    /// <summary>Gets the failure category when <see cref="Succeeded"/> is <see langword="false"/>.</summary>
    public XmlSecurityFailureKind? FailureKind { get; }

    /// <summary>Gets the constant diagnostic failure code, or <see langword="null"/> on success.</summary>
    public string? FailureCode { get; }

    /// <summary>Gets the HTTP request path (without query string).</summary>
    public string EndpointPath { get; }

    /// <summary>Gets the SHA-256 hex digest of the validated assertion/message replay key, or <see langword="null"/> if not reached.</summary>
    public string? ReplayKeyHashSha256 { get; }

    /// <summary>Gets the verified signer certificate SHA-256 hex thumbprint, or <see langword="null"/> if authentication did not succeed.</summary>
    public string? SignerThumbprintSha256 { get; }

    /// <summary>Gets the elapsed validation duration in microseconds.</summary>
    public double ElapsedMicroseconds { get; }

    /// <summary>Gets the UTC timestamp when the audit record was emitted.</summary>
    public DateTimeOffset TimestampUtc { get; }

    /// <summary>Initializes a new <see cref="SoapSecurityAuditEvent"/>.</summary>
    public SoapSecurityAuditEvent(
        bool succeeded,
        string stage,
        XmlSecurityFailureKind? failureKind,
        string? failureCode,
        string endpointPath,
        string? replayKeyHashSha256,
        string? signerThumbprintSha256,
        double elapsedMicroseconds,
        DateTimeOffset timestampUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stage);
        ArgumentNullException.ThrowIfNull(endpointPath);
        Succeeded = succeeded;
        Stage = stage;
        FailureKind = failureKind;
        FailureCode = failureCode;
        EndpointPath = endpointPath;
        ReplayKeyHashSha256 = replayKeyHashSha256;
        SignerThumbprintSha256 = signerThumbprintSha256;
        ElapsedMicroseconds = elapsedMicroseconds;
        TimestampUtc = timestampUtc;
    }
}

internal static class SecurityFailures
{
    internal static XmlSecurityException Create(XmlSecurityFailureKind kind, string code, Exception? inner = null) =>
        new(kind, code, GetSafeMessage(kind), inner);

    internal static XmlSecurityException FromProcessingException(XmlProcessingException ex) =>
        ex.FailureKind switch
        {
            XmlProcessingFailureKind.MaxDepthExceeded => Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DEPTH", ex),
            XmlProcessingFailureKind.MaxAttributesExceeded => Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_ATTRIBUTES", ex),
            XmlProcessingFailureKind.MaxNameLengthExceeded or XmlProcessingFailureKind.MaxSizeExceeded => Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_READER", ex),
            _ => Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex),
        };

    internal static void DeclareNamespace(Utf8XmlNamespaceResolver resolver, string prefix, string uri, int maxBindings)
    {
        if (resolver.BindingCount >= maxBindings)
            throw Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_NAMESPACES");

        byte[] prefixBytes = prefix.Length == 0 ? [] : System.Text.Encoding.UTF8.GetBytes(prefix);
        byte[] uriBytes = uri.Length == 0 ? [] : System.Text.Encoding.UTF8.GetBytes(uri);
        resolver.Declare(prefixBytes, uriBytes);
    }

    internal static string ResolveNamespace(Utf8XmlNamespaceResolver resolver, string prefix, bool isAttribute)
    {
        if (prefix.Length == 0 && isAttribute)
            return string.Empty;

        byte[] prefixBytes = prefix.Length == 0 ? [] : System.Text.Encoding.UTF8.GetBytes(prefix);
        return resolver.TryLookupNamespace(prefixBytes, isAttribute, out ReadOnlySpan<byte> uri) && !uri.IsEmpty
            ? System.Text.Encoding.UTF8.GetString(uri)
            : string.Empty;
    }

    private static string GetSafeMessage(XmlSecurityFailureKind kind) => kind switch
    {
        XmlSecurityFailureKind.InvalidInput => "The XML security input is invalid or uses a prohibited construct.",
        XmlSecurityFailureKind.LimitExceeded => "The XML security input exceeded a configured resource limit.",
        XmlSecurityFailureKind.ProfileMismatch => "The XML message does not satisfy the required security profile.",
        XmlSecurityFailureKind.AmbiguousTarget => "The XML security target or identifier is ambiguous.",
        XmlSecurityFailureKind.TargetNotFound => "The required XML security target was not found.",
        XmlSecurityFailureKind.UnsupportedAlgorithm => "The XML message specifies an algorithm not permitted by the security profile.",
        XmlSecurityFailureKind.UnsupportedProvider => "The required cryptographic provider or algorithm is unavailable on this platform.",
        XmlSecurityFailureKind.UntrustedSigner => "The XML signer did not satisfy the configured trust policy.",
        XmlSecurityFailureKind.AuthenticationFailed => "XML cryptographic authentication failed.",
        XmlSecurityFailureKind.ConcurrencyLimitExceeded => "The configured concurrent XML security admission limit was exceeded.",
        _ => "XML security processing failed.",
    };
}

internal static class Soap12FaultWriter
{
    private const string Soap12ContentType = "application/soap+xml; charset=utf-8";

    internal static async ValueTask WriteSecurityFaultAsync(
        HttpResponse response,
        XmlSecurityFailureKind failureKind,
        CancellationToken cancellationToken)
    {
        (int statusCode, string subcode, string reasonText) = failureKind switch
        {
            XmlSecurityFailureKind.AuthenticationFailed or XmlSecurityFailureKind.UntrustedSigner =>
                (StatusCodes.Status401Unauthorized, "wsse:FailedAuthentication", "The security token could not be authenticated or authorized."),
            XmlSecurityFailureKind.LimitExceeded =>
                (StatusCodes.Status413PayloadTooLarge, "wsse:InvalidSecurity", "The SOAP security header exceeded configured resource limits."),
            XmlSecurityFailureKind.ConcurrencyLimitExceeded =>
                (StatusCodes.Status503ServiceUnavailable, "wsse:InvalidSecurity", "The SOAP security validator is temporarily unavailable."),
            _ =>
                (StatusCodes.Status400BadRequest, "wsse:InvalidSecurity", "An error was discovered processing the WS-Security header."),
        };

        string faultXml =
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" " +
            "xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\">" +
            "<s:Body><s:Fault>" +
            "<s:Code><s:Value>s:Sender</s:Value><s:Subcode><s:Value>" + subcode + "</s:Value></s:Subcode></s:Code>" +
            "<s:Reason><s:Text xml:lang=\"en\">" + reasonText + "</s:Text></s:Reason>" +
            "</s:Fault></s:Body></s:Envelope>";

        byte[] bytes = Encoding.UTF8.GetBytes(faultXml);
        response.StatusCode = statusCode;
        response.ContentType = Soap12ContentType;
        response.ContentLength = bytes.Length;
        await response.Body.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }
}
