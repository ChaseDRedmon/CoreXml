using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using CoreXml.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace CoreXml.CoreWCF.Security;

/// <summary>
/// ASP.NET Core middleware that validates signed IHE XUA SAML 2.0 bearer assertions on the original wire SOAP 1.2 bytes
/// before CoreWCF <c>UseServiceModel</c> dispatch. Preserves exact XML whitespace and namespace context, returns SOAP 1.2
/// faults on rejection with zero dispatch, and binds <see cref="AuthenticatedXuaContext"/> + <c>HttpContext.User</c>.
/// </summary>
public sealed class XuaSoapSecurityMiddleware
{
    private readonly RequestDelegate _next;
    private readonly XuaSamlValidationOptions _options;
    private readonly XuaSamlAssertionValidator _validator;

    /// <summary>Initializes a new <see cref="XuaSoapSecurityMiddleware"/>.</summary>
    public XuaSoapSecurityMiddleware(RequestDelegate next, XuaSamlValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(options);
        _next = next;
        _options = options;
        _validator = new XuaSamlAssertionValidator(options);
    }

    /// <summary>Processes an incoming HTTP request and enforces XUA SAML 2.0 validation before CoreWCF dispatch.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!MatchesProtectedPath(context.Request.Path))
        {
            await _next(context).ConfigureAwait(ConfigureAwaitOptions.None);
            return;
        }

        if (!HttpMethods.IsPost(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = SoapSecurityTelemetry.StartActivity("xua", "validate");

        using var bodyBuffer = new XmlPooledBufferWriter(
            Math.Min(_options.Limits.MaxInputBytes, 16 * 1024),
            zeroBuffersOnDispose: true,
            maxBytes: _options.Limits.MaxInputBytes);

        AuthenticatedXuaContext authenticated;
        byte[] dispatchEnvelopeUtf8;
        string stage = "preflight";
        string? replayKeyHash = null;
        try
        {
            if (!await bodyBuffer.TryReadFromAsync(context.Request.Body, context.RequestAborted).ConfigureAwait(false))
                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

            XuaProofOfPossession? proof = context.Connection.ClientCertificate is { } tlsClientCert
                ? new XuaProofOfPossession { TlsClientCertificate = tlsClientCert }
                : null;

            byte[]? builtDispatchEnvelope;
            using (IMemoryOwner<byte> bodyLease = bodyBuffer.LeaseWrittenMemory())
            {
                (authenticated, stage, replayKeyHash, builtDispatchEnvelope) = await _validator.ValidateCoreForDispatchAsync(
                    bodyLease.Memory,
                    proof,
                    context.RequestAborted).ConfigureAwait(false);
            }
            dispatchEnvelopeUtf8 = builtDispatchEnvelope!;
        }
        catch (XuaSamlAssertionValidator.XuaStageException ex)
        {
            EmitAudit(context, activity, false, ex.Stage, ex.SecurityException.FailureKind, ex.SecurityException.FailureCode, ex.ReplayKeyHash, null, null, null, startTs);
            await Soap12FaultWriter.WriteSecurityFaultAsync(context.Response, ex.SecurityException.FailureKind, context.RequestAborted).ConfigureAwait(false);
            return;
        }
        catch (XmlSecurityException ex)
        {
            EmitAudit(context, activity, false, stage, ex.FailureKind, ex.FailureCode, replayKeyHash, null, null, null, startTs);
            await Soap12FaultWriter.WriteSecurityFaultAsync(context.Response, ex.FailureKind, context.RequestAborted).ConfigureAwait(false);
            return;
        }

        // Forward sanitized SOAP envelope (with wsse:Security stripped by default or replaced by canonical verified
        // assertion bytes when StripVerifiedSecurityHeader is false) rather than replaying raw wire security headers.
        // Downstream middleware/service exceptions intentionally propagate out of XUA without
        // emitting a spurious second XUA audit or attempting to write a fault over a started response.
        Stream originalBody = context.Request.Body;
        long? originalContentLength = context.Request.ContentLength;
        try
        {
            EmitAudit(
                context,
                activity,
                true,
                "accepted",
                null,
                null,
                authenticated.ReplayKeyHashSha256,
                authenticated.Signer.ThumbprintSha256,
                authenticated.VerifiedSignatureAlgorithmUri,
                authenticated.VerifiedSecurityTier,
                startTs);

            using var replayStream = new MemoryStream(dispatchEnvelopeUtf8, 0, dispatchEnvelopeUtf8.Length, writable: false);
            context.Request.Body = replayStream;
            context.Request.ContentLength = dispatchEnvelopeUtf8.Length;
            context.User = authenticated.Principal;
            context.Features.Set(authenticated);
            await _next(context).ConfigureAwait(ConfigureAwaitOptions.None);
        }
        finally
        {
            context.Request.Body = originalBody;
            context.Request.ContentLength = originalContentLength;
            CryptographicOperations.ZeroMemory(dispatchEnvelopeUtf8);
        }
    }

    private bool MatchesProtectedPath(PathString requestPath)
    {
        if (_options.ProtectedPathPrefixes.Count == 0)
            return true;

        for (int i = 0; i < _options.ProtectedPathPrefixes.Count; i++)
        {
            if (requestPath.StartsWithSegments(_options.ProtectedPathPrefixes[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private void EmitAudit(
        HttpContext context,
        Activity? activity,
        bool succeeded,
        string stage,
        XmlSecurityFailureKind? failureKind,
        string? failureCode,
        string? replayKeyHash,
        string? signerThumbprint,
        string? algorithmUri,
        XmlAlgorithmSecurityTier? securityTier,
        long startTs)
    {
        Action<SoapSecurityAuditEvent>? callback = _options.AuditCallback;
        if (!SoapSecurityTelemetry.IsEnabled(activity, callback))
            return;

        double elapsedUs = Stopwatch.GetElapsedTime(startTs).TotalMicroseconds;
        if (callback is null)
        {
            SoapSecurityTelemetry.RecordMetricsAndActivity(
                activity,
                "xua",
                "validate",
                succeeded,
                stage,
                failureCode,
                algorithmUri,
                securityTier,
                elapsedUs);
            return;
        }

        string endpointPath = context.Request.Path.Value ?? "/";
        string? traceId = SoapSecurityTelemetry.GetTraceId(context);
        var auditEvent = new SoapSecurityAuditEvent(
            succeeded,
            stage,
            failureKind,
            failureCode,
            endpointPath,
            replayKeyHash,
            signerThumbprint,
            elapsedUs,
            _options.TimeProvider.GetUtcNow(),
            algorithmUri,
            securityTier,
            traceId);
        SoapSecurityTelemetry.Record(activity, "xua", "validate", auditEvent, callback);
    }
}

/// <summary>Extension methods for registering opt-in SOAP 1.2 / CoreWCF pre-dispatch security middleware.</summary>
public static partial class CoreXmlCoreWcfSecurityExtensions
{
    /// <summary>
    /// Registers <see cref="XuaSoapSecurityMiddleware"/> in the ASP.NET Core pipeline.
    /// Must be called <b>before</b> <c>UseServiceModel(...)</c> so raw wire SOAP bytes are verified before CoreWCF dispatch.
    /// </summary>
    public static IApplicationBuilder UseCoreXmlXuaSecurity(
        this IApplicationBuilder app,
        XuaSamlValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(options);
        return app.UseMiddleware<XuaSoapSecurityMiddleware>(options);
    }
}
