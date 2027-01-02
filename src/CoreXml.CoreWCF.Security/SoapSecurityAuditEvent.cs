using System.Diagnostics;
using CoreXml.Cryptography;
using Microsoft.AspNetCore.Http;

namespace CoreXml.CoreWCF.Security;

/// <summary>
/// Privacy-safe structured security audit record emitted for SOAP security middleware decisions.
/// Contains only non-sensitive metadata (stage, outcome, constant failure code, algorithm URI,
/// security tier, trace correlation ID, and SHA-256 key/signer hashes);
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

    /// <summary>Gets the verified cryptographic signature algorithm URI, or <see langword="null"/> if authentication did not succeed.</summary>
    public string? AlgorithmUri { get; }

    /// <summary>Gets the security tier classification of the verified signature algorithm, or <see langword="null"/> if not reached.</summary>
    public XmlAlgorithmSecurityTier? SecurityTier { get; }

    /// <summary>Gets the distributed trace or HTTP request correlation identifier, if available.</summary>
    public string? TraceId { get; }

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
        : this(
            succeeded,
            stage,
            failureKind,
            failureCode,
            endpointPath,
            replayKeyHashSha256,
            signerThumbprintSha256,
            elapsedMicroseconds,
            timestampUtc,
            algorithmUri: null,
            securityTier: null,
            traceId: null)
    {
    }

    /// <summary>Initializes a new <see cref="SoapSecurityAuditEvent"/> with algorithm compliance and trace correlation metadata.</summary>
    public SoapSecurityAuditEvent(
        bool succeeded,
        string stage,
        XmlSecurityFailureKind? failureKind,
        string? failureCode,
        string endpointPath,
        string? replayKeyHashSha256,
        string? signerThumbprintSha256,
        double elapsedMicroseconds,
        DateTimeOffset timestampUtc,
        string? algorithmUri,
        XmlAlgorithmSecurityTier? securityTier,
        string? traceId)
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
        AlgorithmUri = algorithmUri;
        SecurityTier = securityTier;
        TraceId = traceId;
        ElapsedMicroseconds = elapsedMicroseconds;
        TimestampUtc = timestampUtc;
    }
}

internal static class SoapSecurityTelemetry
{
    internal static bool IsEnabled(Activity? activity, Action<SoapSecurityAuditEvent>? callback) =>
        activity is not null || callback is not null || XmlSecurityTelemetry.IsMetricsEnabled;

    internal static Activity? StartActivity(string component, string operation) =>
        XmlSecurityTelemetry.StartActivity(component, operation);

    internal static string? GetTraceId(HttpContext context)
    {
        string? traceId = XmlSecurityTelemetry.GetCurrentTraceId();
        if (traceId is not null)
            return traceId;

        return string.IsNullOrWhiteSpace(context.TraceIdentifier) ? null : context.TraceIdentifier;
    }

    internal static void RecordMetricsAndActivity(
        Activity? activity,
        string component,
        string operation,
        bool succeeded,
        string stage,
        string? failureCode,
        string? algorithmUri,
        XmlAlgorithmSecurityTier? securityTier,
        double elapsedMicroseconds) =>
        XmlSecurityTelemetry.RecordMetricsAndActivity(
            activity,
            component,
            operation,
            succeeded,
            stage,
            failureCode,
            algorithmUri,
            securityTier,
            elapsedMicroseconds);

    internal static void Record(
        Activity? activity,
        string component,
        string operation,
        SoapSecurityAuditEvent auditEvent,
        Action<SoapSecurityAuditEvent>? callback)
    {
        XmlSecurityTelemetry.RecordMetricsAndActivity(
            activity,
            component,
            operation,
            auditEvent.Succeeded,
            auditEvent.Stage,
            auditEvent.FailureCode,
            auditEvent.AlgorithmUri,
            auditEvent.SecurityTier,
            auditEvent.ElapsedMicroseconds);

        callback?.Invoke(auditEvent);
    }
}

internal static class SecurityFailures
{
    internal static XmlSecurityException Create(XmlSecurityFailureKind kind, string code, Exception? inner = null) =>
        new(kind, code, GetSafeMessage(kind), inner);

    internal static XmlSecurityException FromProcessingException(XmlProcessingException ex) =>
        ex.FailureKind switch
        {
            XmlProcessingFailureKind.MaxDepthExceeded => Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DEPTH", ex),
            XmlProcessingFailureKind.MaxAttributesExceeded => Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_ATTRIBUTES", ex),
            XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded => Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex),
            XmlProcessingFailureKind.MaxNameLengthExceeded or XmlProcessingFailureKind.MaxSizeExceeded => Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_READER", ex),
            XmlProcessingFailureKind.DtdProhibited => Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_DTD_PROHIBITED", ex),
            _ => Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex),
        };

    internal static void DeclareNamespace(Utf8XmlNamespaceResolver resolver, string prefix, string uri, int maxBindings)
    {
        if (resolver.BindingCount >= maxBindings)
            throw Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES");

        resolver.Declare(prefix.AsSpan(), uri.AsSpan());
    }

    internal static SoapFaultOverride GetFaultOverride(string? failureCode)
    {
        if (string.Equals(failureCode, WsSecuritySoapProtector.SoapVersionMismatchFailureCode, StringComparison.Ordinal))
            return SoapFaultOverride.VersionMismatch;
        if (string.Equals(failureCode, WsSecuritySoapProtector.UnrecognizedMustUnderstandFailureCode, StringComparison.Ordinal))
            return SoapFaultOverride.MustUnderstand;
        return SoapFaultOverride.None;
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

internal enum SoapFaultOverride
{
    None = 0,
    VersionMismatch = 1,
    MustUnderstand = 2,
}

internal static class Soap12FaultWriter
{
    private const string Soap12ContentType = "application/soap+xml; charset=utf-8";

    private static readonly ReadOnlyMemory<byte> s_mustUnderstandFaultUtf8 =
        "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><s:Fault><s:Code><s:Value>s:MustUnderstand</s:Value></s:Code><s:Reason><s:Text xml:lang=\"en\">One or more mandatory SOAP header blocks were not understood.</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>"u8.ToArray();

    private static readonly ReadOnlyMemory<byte> s_authFailedFaultUtf8 =
        "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><s:Body><s:Fault><s:Code><s:Value>s:Sender</s:Value><s:Subcode><s:Value>wsse:FailedAuthentication</s:Value></s:Subcode></s:Code><s:Reason><s:Text xml:lang=\"en\">The security token could not be authenticated or authorized.</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>"u8.ToArray();

    private static readonly ReadOnlyMemory<byte> s_limitExceededFaultUtf8 =
        "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><s:Body><s:Fault><s:Code><s:Value>s:Sender</s:Value><s:Subcode><s:Value>wsse:InvalidSecurity</s:Value></s:Subcode></s:Code><s:Reason><s:Text xml:lang=\"en\">The SOAP security header exceeded configured resource limits.</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>"u8.ToArray();

    private static readonly ReadOnlyMemory<byte> s_concurrencyFaultUtf8 =
        "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><s:Body><s:Fault><s:Code><s:Value>s:Sender</s:Value><s:Subcode><s:Value>wsse:InvalidSecurity</s:Value></s:Subcode></s:Code><s:Reason><s:Text xml:lang=\"en\">The SOAP security validator is temporarily unavailable.</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>"u8.ToArray();

    private static readonly ReadOnlyMemory<byte> s_badRequestFaultUtf8 =
        "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><s:Body><s:Fault><s:Code><s:Value>s:Sender</s:Value><s:Subcode><s:Value>wsse:InvalidSecurity</s:Value></s:Subcode></s:Code><s:Reason><s:Text xml:lang=\"en\">An error was discovered processing the WS-Security header.</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>"u8.ToArray();

    internal static ValueTask WriteSecurityFaultAsync(
        HttpResponse response,
        XmlSecurityFailureKind failureKind,
        CancellationToken cancellationToken) =>
        WriteSecurityFaultAsync(response, failureKind, SoapFaultOverride.None, cancellationToken);

    internal static async ValueTask WriteSecurityFaultAsync(
        HttpResponse response,
        XmlSecurityFailureKind failureKind,
        SoapFaultOverride faultOverride,
        CancellationToken cancellationToken)
    {
        (int statusCode, ReadOnlyMemory<byte> bytes) = faultOverride == SoapFaultOverride.MustUnderstand
            ? (StatusCodes.Status500InternalServerError, s_mustUnderstandFaultUtf8)
            : failureKind switch
            {
                XmlSecurityFailureKind.AuthenticationFailed or XmlSecurityFailureKind.UntrustedSigner =>
                    (StatusCodes.Status401Unauthorized, s_authFailedFaultUtf8),
                XmlSecurityFailureKind.LimitExceeded =>
                    (StatusCodes.Status413PayloadTooLarge, s_limitExceededFaultUtf8),
                XmlSecurityFailureKind.ConcurrencyLimitExceeded =>
                    (StatusCodes.Status503ServiceUnavailable, s_concurrencyFaultUtf8),
                _ =>
                    (StatusCodes.Status400BadRequest, s_badRequestFaultUtf8),
            };

        response.StatusCode = statusCode;
        response.ContentType = Soap12ContentType;
        response.ContentLength = bytes.Length;
        await response.Body.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }
}

internal static class Soap11FaultWriter
{
    private const string Soap11ContentType = "text/xml; charset=utf-8";

    private static readonly ReadOnlyMemory<byte> s_versionMismatchFaultUtf8 =
        "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><soap:Body><soap:Fault><faultcode>soap:VersionMismatch</faultcode><faultstring>SOAP envelope version is not permitted by this endpoint.</faultstring><detail>CXML_WSSEC_SOAP_VERSION_MISMATCH</detail></soap:Fault></soap:Body></soap:Envelope>"u8.ToArray();

    private static readonly ReadOnlyMemory<byte> s_mustUnderstandFaultUtf8 =
        "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\"><soap:Body><soap:Fault><faultcode>soap:MustUnderstand</faultcode><faultstring>One or more mandatory SOAP header blocks were not understood.</faultstring><detail>CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND</detail></soap:Fault></soap:Body></soap:Envelope>"u8.ToArray();

    private static readonly ReadOnlyMemory<byte> s_authFailedFaultUtf8 =
        "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><soap:Body><soap:Fault><faultcode>wsse:FailedAuthentication</faultcode><faultstring>The security token could not be authenticated or authorized.</faultstring><detail>CXML_WSSEC_AUTH_FAILED</detail></soap:Fault></soap:Body></soap:Envelope>"u8.ToArray();

    private static readonly ReadOnlyMemory<byte> s_limitExceededFaultUtf8 =
        "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><soap:Body><soap:Fault><faultcode>wsse:InvalidSecurity</faultcode><faultstring>The SOAP security header exceeded configured resource limits.</faultstring><detail>CXML_WSSEC_LIMIT_EXCEEDED</detail></soap:Fault></soap:Body></soap:Envelope>"u8.ToArray();

    private static readonly ReadOnlyMemory<byte> s_concurrencyFaultUtf8 =
        "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><soap:Body><soap:Fault><faultcode>wsse:InvalidSecurity</faultcode><faultstring>The SOAP security validator is temporarily unavailable.</faultstring><detail>CXML_WSSEC_UNAVAILABLE</detail></soap:Fault></soap:Body></soap:Envelope>"u8.ToArray();

    private static readonly ReadOnlyMemory<byte> s_badRequestFaultUtf8 =
        "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><soap:Body><soap:Fault><faultcode>wsse:InvalidSecurity</faultcode><faultstring>An error was discovered processing the WS-Security header.</faultstring><detail>CXML_WSSEC_INVALID_SECURITY</detail></soap:Fault></soap:Body></soap:Envelope>"u8.ToArray();

    internal static async ValueTask WriteSecurityFaultAsync(
        HttpResponse response,
        XmlSecurityFailureKind failureKind,
        SoapFaultOverride faultOverride,
        CancellationToken cancellationToken)
    {
        (int statusCode, ReadOnlyMemory<byte> bytes) = faultOverride switch
        {
            SoapFaultOverride.VersionMismatch => (StatusCodes.Status400BadRequest, s_versionMismatchFaultUtf8),
            SoapFaultOverride.MustUnderstand => (StatusCodes.Status500InternalServerError, s_mustUnderstandFaultUtf8),
            _ => failureKind switch
            {
                XmlSecurityFailureKind.AuthenticationFailed or XmlSecurityFailureKind.UntrustedSigner =>
                    (StatusCodes.Status401Unauthorized, s_authFailedFaultUtf8),
                XmlSecurityFailureKind.LimitExceeded =>
                    (StatusCodes.Status413PayloadTooLarge, s_limitExceededFaultUtf8),
                XmlSecurityFailureKind.ConcurrencyLimitExceeded =>
                    (StatusCodes.Status503ServiceUnavailable, s_concurrencyFaultUtf8),
                _ =>
                    (StatusCodes.Status400BadRequest, s_badRequestFaultUtf8),
            },
        };

        response.StatusCode = statusCode;
        response.ContentType = Soap11ContentType;
        response.ContentLength = bytes.Length;
        await response.Body.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }
}
