using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Security.Cryptography;
using CoreXml.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace CoreXml.CoreWCF.Security;

/// <summary>
/// ASP.NET Core middleware that validates (and decrypts when configured) SOAP 1.2 WS-Security 1.1.1
/// message protection before CoreWCF reads or dispatches the message, and optionally protects outgoing
/// CoreWCF SOAP 1.2 responses and faults. Must be registered BEFORE <c>app.UseServiceModel(...)</c>.
/// </summary>
public sealed class WsSecuritySoapMiddleware
{
    private readonly RequestDelegate _next;
    private readonly WsSecuritySoapValidationOptions _options;

    /// <summary>Initializes a new <see cref="WsSecuritySoapMiddleware"/>.</summary>
    public WsSecuritySoapMiddleware(RequestDelegate next, WsSecuritySoapValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Profile, nameof(options));
        ArgumentNullException.ThrowIfNull(options.SignerTrustPolicy, nameof(options));
        ArgumentNullException.ThrowIfNull(options.ReplayCache, nameof(options));
        ArgumentNullException.ThrowIfNull(options.TimeProvider, nameof(options));
        ArgumentNullException.ThrowIfNull(options.Limits, nameof(options));
        if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt && options.DecryptionKeyResolver is null)
            throw new ArgumentException("DecryptionKeyResolver is required when ProtectionMode is SignThenEncrypt.", nameof(options));
        if (options.RequireXuaAssertion && options.XuaValidator is null)
            throw new ArgumentException("XuaValidator is required when RequireXuaAssertion is true.", nameof(options));
        if (options.ClockSkew < TimeSpan.Zero || options.ClockSkew > TimeSpan.FromMinutes(15))
            throw new ArgumentOutOfRangeException(nameof(options), "ClockSkew must be between 0 and 15 minutes.");
        if (string.IsNullOrWhiteSpace(options.AuthenticationType))
            throw new ArgumentException("AuthenticationType cannot be null or whitespace.", nameof(options));

        _next = next;
        _options = options;
    }

    /// <summary>Validates WS-Security message protection on matching SOAP POST requests before dispatching downstream.</summary>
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
        using Activity? activity = SoapSecurityTelemetry.StartActivity("ws-security", "validate");

        using var bodyBuffer = new XmlPooledBufferWriter(
            Math.Min(_options.Limits.MaxInputBytes, 16 * 1024),
            zeroBuffersOnDispose: true,
            maxBytes: _options.Limits.MaxInputBytes);

        ValidatedSoapEnvelope validated;
        bool allowSoap11 = _options.Profile.AllowedSoapVersions.HasFlag(SoapEnvelopeVersions.Soap11);
        bool allowSoap12 = _options.Profile.AllowedSoapVersions.HasFlag(SoapEnvelopeVersions.Soap12);
        bool soap11Only = allowSoap11 && !allowSoap12;
        bool requestIsSoap11 = soap11Only || (allowSoap11 && IsTextXmlContentType(context.Request.ContentType));

        try
        {
            string? httpAction = null;
            string? soap11Action = null;
            XmlSecurityException? soap11ActionError = null;

            if (soap11Only)
            {
                soap11Action = ExtractSoap11ActionHeader(context.Request.Headers["SOAPAction"], _options.RequireHttpContentTypeActionMatch);
            }
            else if (allowSoap11)
            {
                // Dual-mode: extract both headers and bind SOAPAction whenever the detected envelope is SOAP 1.1,
                // preventing SOAPAction bypass via non-text/xml Content-Type.
                httpAction = ExtractSoap12ContentTypeAction(context.Request.ContentType, _options.RequireHttpContentTypeActionMatch);
                try
                {
                    soap11Action = ExtractSoap11ActionHeader(context.Request.Headers["SOAPAction"], _options.RequireHttpContentTypeActionMatch);
                }
                catch (XmlSecurityException ex)
                {
                    soap11ActionError = ex;
                }
                if (requestIsSoap11 && soap11ActionError is not null)
                    throw soap11ActionError;
            }
            else
            {
                httpAction = ExtractSoap12ContentTypeAction(context.Request.ContentType, _options.RequireHttpContentTypeActionMatch);
            }

            if (!await bodyBuffer.TryReadFromAsync(context.Request.Body, context.RequestAborted).ConfigureAwait(false))
                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

            using (IMemoryOwner<byte> bodyLease = bodyBuffer.LeaseWrittenMemory())
            {
                (validated, _, _) = await WsSecuritySoapProtector.ValidateCoreWithStageAsync(
                    bodyLease.Memory,
                    _options,
                    httpAction,
                    context.RequestAborted,
                    context.Connection.ClientCertificate,
                    soap11Action,
                    soap11ActionError).ConfigureAwait(false);
            }
        }
        catch (WsSecurityStageException stageEx)
        {
            EmitAudit(
                context,
                activity,
                false,
                stageEx.Stage,
                stageEx.InnerSecurityException.FailureKind,
                stageEx.InnerSecurityException.FailureCode,
                stageEx.ReplayKeyHash,
                null,
                null,
                null,
                startTs);
            bool isVersionMismatch = string.Equals(stageEx.InnerSecurityException.FailureCode, "CXML_WSSEC_SOAP_VERSION_MISMATCH", StringComparison.Ordinal);
            bool faultAsSoap11 = allowSoap11 && (soap11Only || requestIsSoap11 || stageEx.DetectedSoapVersion == SoapEnvelopeVersions.Soap11);
            if (faultAsSoap11)
            {
                await Soap11FaultWriter.WriteSecurityFaultAsync(
                    context.Response,
                    stageEx.InnerSecurityException.FailureKind,
                    isVersionMismatch,
                    context.RequestAborted).ConfigureAwait(false);
            }
            else
            {
                await Soap12FaultWriter.WriteSecurityFaultAsync(
                    context.Response,
                    stageEx.InnerSecurityException.FailureKind,
                    context.RequestAborted).ConfigureAwait(false);
            }
            return;
        }
        catch (XmlSecurityException ex)
        {
            EmitAudit(context, activity, false, "preflight", ex.FailureKind, ex.FailureCode, null, null, null, null, startTs);
            if (allowSoap11 && (soap11Only || requestIsSoap11))
            {
                await Soap11FaultWriter.WriteSecurityFaultAsync(
                    context.Response,
                    ex.FailureKind,
                    isVersionMismatch: false,
                    context.RequestAborted).ConfigureAwait(false);
            }
            else
            {
                await Soap12FaultWriter.WriteSecurityFaultAsync(
                    context.Response,
                    ex.FailureKind,
                    context.RequestAborted).ConfigureAwait(false);
            }
            return;
        }

        using (validated)
        {
            AuthenticatedWsSecurityContext auth = validated.Context;
            EmitAudit(
                context,
                activity,
                true,
                "accepted",
                null,
                null,
                auth.ReplayKeyHashSha256,
                auth.Signer.ThumbprintSha256,
                auth.VerifiedSignatureAlgorithmUri,
                auth.VerifiedSecurityTier,
                startTs);

            byte[] dispatchBytes = validated.CreateDispatchEnvelopeUtf8(_options.StripVerifiedSecurityHeader, context.RequestAborted);
            Stream originalReqBody = context.Request.Body;
            long? originalReqLength = context.Request.ContentLength;

            IHttpResponseBodyFeature? originalBodyFeature = null;
            BufferingResponseBodyFeature? bufferingFeature = null;

            try
            {
                using var replayStream = new MemoryStream(dispatchBytes, 0, dispatchBytes.Length, writable: false);
                context.Request.Body = replayStream;
                context.Request.ContentLength = dispatchBytes.Length;
                context.User = auth.Principal;
                context.Features.Set(auth);
                if (auth.XuaContext is not null)
                    context.Features.Set(auth.XuaContext);

                if (_options.ResponseProtection is not null)
                {
                    originalBodyFeature = context.Features.Get<IHttpResponseBodyFeature>();
                    bufferingFeature = new BufferingResponseBodyFeature(_options.ResponseProtection.Limits.MaxInputBytes);
                    context.Features.Set<IHttpResponseBodyFeature>(bufferingFeature);
                }

                await _next(context).ConfigureAwait(ConfigureAwaitOptions.None);

                if (_options.ResponseProtection is { } respProtection && bufferingFeature is not null && originalBodyFeature is not null)
                {
                    await bufferingFeature.CompleteAsync().ConfigureAwait(ConfigureAwaitOptions.None);
                    context.Features.Set(originalBodyFeature);
                    originalBodyFeature = null;

                    XmlPooledBufferWriter capturedResp = bufferingFeature.Buffer;
                    if (bufferingFeature.Overflowed || capturedResp.WrittenCount > respProtection.Limits.MaxInputBytes)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

                    if (capturedResp.WrittenCount > 0 && IsSoapResponseContentType(context.Response.ContentType, respProtection.Profile.AllowedSoapVersions))
                    {
                        byte[]? protectedResp = null;
                        try
                        {
                            using (IMemoryOwner<byte> respLease = capturedResp.LeaseWrittenMemory())
                            {
                                protectedResp = await WsSecuritySoapProtector.ProtectAsync(
                                    respLease.Memory,
                                    respProtection,
                                    context.RequestAborted).ConfigureAwait(false);
                            }

                            context.Response.ContentLength = protectedResp.Length;
                            await context.Response.Body.WriteAsync(protectedResp, context.RequestAborted).ConfigureAwait(false);
                        }
                        finally
                        {
                            if (protectedResp is not null)
                                CryptographicOperations.ZeroMemory(protectedResp);
                        }
                    }
                    else if (capturedResp.WrittenCount > 0)
                    {
                        context.Response.ContentLength = capturedResp.WrittenCount;
                        await capturedResp.WriteToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (
                bufferingFeature is not null &&
                ((ex is XmlSecurityException && (bufferingFeature.Overflowed || bufferingFeature.Completed)) ||
                 (ex is XmlProcessingException { FailureKind: XmlProcessingFailureKind.MaxSizeExceeded } && bufferingFeature.Overflowed)))
            {
                XmlSecurityException secEx = ex as XmlSecurityException
                    ?? SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
                if (originalBodyFeature is not null)
                {
                    context.Features.Set(originalBodyFeature);
                    originalBodyFeature = null;
                }
                EmitAudit(
                    context,
                    activity,
                    false,
                    "response-protection",
                    secEx.FailureKind,
                    secEx.FailureCode,
                    auth.ReplayKeyHashSha256,
                    auth.Signer.ThumbprintSha256,
                    auth.VerifiedSignatureAlgorithmUri,
                    auth.VerifiedSecurityTier,
                    startTs);
                if (!context.Response.HasStarted)
                {
                    context.Response.Clear();
                    if (auth.DetectedSoapVersion == SoapEnvelopeVersions.Soap11)
                    {
                        await Soap11FaultWriter.WriteSecurityFaultAsync(
                            context.Response,
                            secEx.FailureKind,
                            isVersionMismatch: false,
                            context.RequestAborted).ConfigureAwait(false);
                    }
                    else
                    {
                        await Soap12FaultWriter.WriteSecurityFaultAsync(
                            context.Response,
                            secEx.FailureKind,
                            context.RequestAborted).ConfigureAwait(false);
                    }
                }
                return;
            }
            finally
            {
                context.Request.Body = originalReqBody;
                context.Request.ContentLength = originalReqLength;
                if (originalBodyFeature is not null)
                    context.Features.Set(originalBodyFeature);
                bufferingFeature?.Dispose();
                CryptographicOperations.ZeroMemory(dispatchBytes);
            }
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
        long startTimestamp)
    {
        Action<SoapSecurityAuditEvent>? callback = _options.AuditCallback;
        if (!SoapSecurityTelemetry.IsEnabled(activity, callback))
            return;

        double elapsedUs = Stopwatch.GetElapsedTime(startTimestamp).TotalMicroseconds;
        if (callback is null)
        {
            SoapSecurityTelemetry.RecordMetricsAndActivity(
                activity,
                "ws-security",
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
        SoapSecurityTelemetry.Record(activity, "ws-security", "validate", auditEvent, callback);
    }

    private static string? ExtractSoap12ContentTypeAction(string? contentType, bool strict)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return null;
        if (!MediaTypeHeaderValue.TryParse(contentType, out MediaTypeHeaderValue? parsed))
        {
            if (strict)
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_WSSEC_INVALID_CONTENT_TYPE");
            return null;
        }

        string? foundAction = null;
        for (int i = 0; i < parsed.Parameters.Count; i++)
        {
            NameValueHeaderValue param = parsed.Parameters[i];
            if (!param.Name.Equals("action", StringComparison.OrdinalIgnoreCase))
                continue;

            if (foundAction is not null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_HTTP_ACTION_MISMATCH");

            string raw = HeaderUtilities.RemoveQuotes(param.Value).ToString();

            if (string.IsNullOrWhiteSpace(raw))
            {
                if (strict)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_HTTP_ACTION_MISMATCH");
                return null;
            }

            foundAction = raw;
        }
        return foundAction;
    }

    private static bool IsTextXmlContentType(string? contentType) =>
        !string.IsNullOrEmpty(contentType) &&
        MediaTypeHeaderValue.TryParse(contentType, out MediaTypeHeaderValue? parsed) &&
        parsed.MediaType.Equals("text/xml", StringComparison.OrdinalIgnoreCase);

    private static string? ExtractSoap11ActionHeader(Microsoft.Extensions.Primitives.StringValues soapActionValues, bool strict)
    {
        if (soapActionValues.Count == 0)
            return null;
        if (soapActionValues.Count > 1)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_HTTP_ACTION_MISMATCH");

        string? raw = soapActionValues[0];
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        ReadOnlySpan<char> trimmed = raw.AsSpan().Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            trimmed = trimmed[1..^1];
        }
        else if (trimmed.StartsWith('"') || trimmed.EndsWith('"'))
        {
            if (strict)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_HTTP_ACTION_MISMATCH");
            return null;
        }

        trimmed = trimmed.Trim();
        return trimmed.IsEmpty ? null : trimmed.ToString();
    }

    private static bool IsSoapResponseContentType(string? contentType, SoapEnvelopeVersions allowedSoapVersions)
    {
        if (string.IsNullOrEmpty(contentType))
            return false;
        if (allowedSoapVersions.HasFlag(SoapEnvelopeVersions.Soap12) &&
            contentType.Contains("application/soap+xml", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return allowedSoapVersions.HasFlag(SoapEnvelopeVersions.Soap11) &&
            IsTextXmlContentType(contentType);
    }

    private sealed class BufferingResponseBodyFeature : IHttpResponseBodyFeature, IDisposable
    {
        private static readonly StreamPipeWriterOptions s_pipeWriterOptions = new(pool: XmlZeroingMemoryPool.Shared, leaveOpen: true);
        private readonly XmlPooledBufferWriter _buffer;
        private readonly OverflowTrackingStream _stream;
        private PipeWriter? _writer;
        private bool _completed;

        public BufferingResponseBodyFeature(int maxBytes)
        {
            _buffer = new XmlPooledBufferWriter(Math.Min(4096, Math.Max(256, maxBytes)), zeroBuffersOnDispose: true, maxBytes: maxBytes);
            _stream = new OverflowTrackingStream(_buffer.AsWriteStream(leaveOpen: true));
        }

        public XmlPooledBufferWriter Buffer => _buffer;

        public bool Completed => _completed;

        public bool Overflowed => _stream.Overflowed;

        public Stream Stream => _stream;

        public PipeWriter Writer => _writer ??= PipeWriter.Create(_stream, s_pipeWriterOptions);

        public void DisableBuffering() { }

        public Task StartAsync(CancellationToken cancellationToken = default) =>
            cancellationToken.IsCancellationRequested ? Task.FromCanceled(cancellationToken) : Task.CompletedTask;

        public Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("SendFileAsync is not supported when WS-Security response protection is enabled.");

        public async Task CompleteAsync()
        {
            if (_completed)
                return;
            _completed = true;
            if (_writer is not null)
                await _writer.CompleteAsync().ConfigureAwait(false);
        }

        public void Dispose()
        {
            try
            {
                _stream.Dispose();
            }
            finally
            {
                _buffer.Dispose();
            }
        }
    }

    private sealed class OverflowTrackingStream(Stream inner) : Stream
    {
        public bool Overflowed { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            Write(buffer.AsSpan(offset, count));
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            try { inner.Write(buffer); }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded) { Overflowed = true; throw; }
        }
        public override void WriteByte(byte value)
        {
            try { inner.WriteByte(value); }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded) { Overflowed = true; throw; }
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ValueTask vt;
            try { vt = inner.WriteAsync(buffer, cancellationToken); }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded) { Overflowed = true; throw; }
            return vt.IsCompletedSuccessfully ? vt : AwaitOverflowAsync(vt);
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }
        private async ValueTask AwaitOverflowAsync(ValueTask vt)
        {
            try { await vt.ConfigureAwait(false); }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded) { Overflowed = true; throw; }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}

public static partial class CoreXmlCoreWcfSecurityExtensions
{
    /// <summary>
    /// Registers pre-dispatch SOAP 1.2 WS-Security signature &amp; encryption validation (and optional response protection).
    /// Must be called BEFORE <c>app.UseServiceModel(...)</c>.
    /// </summary>
    public static IApplicationBuilder UseCoreXmlWsSecurity(
        this IApplicationBuilder app,
        WsSecuritySoapValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(options);
        return app.UseMiddleware<WsSecuritySoapMiddleware>(options);
    }
}
