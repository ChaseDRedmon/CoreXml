using System.Diagnostics;
using System.IO.Pipelines;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace CoreXml.Json.AspNetCore;

/// <summary>Maps a UTF-8 FHIR R4 directory request body to the opposite representation.</summary>
/// <remarks>
/// Register the method on a dedicated conversion endpoint. This is a streaming wire mapping.
/// The caller supplies authentication, size and timeout policies and handles conversion failures.
/// </remarks>
public sealed class FhirDirectoryBridge
{
    private const string Xml = "application/fhir+xml";
    private const string Json = "application/fhir+json";
    private const string XmlContentType = "application/fhir+xml; charset=utf-8; fhirVersion=4.0";
    private const string JsonContentType = "application/fhir+json; charset=utf-8; fhirVersion=4.0";
    private const string XmlCharsetContentType = "application/fhir+xml; charset=utf-8";
    private const string JsonCharsetContentType = "application/fhir+json; charset=utf-8";
    private const string XmlVersionContentType = "application/fhir+xml; fhirVersion=4.0";
    private const string JsonVersionContentType = "application/fhir+json; fhirVersion=4.0";
    private const string ActivityXmlToJson = "fhir-bridge.xml-to-json";
    private const string ActivityJsonToXml = "fhir-bridge.json-to-xml";
    private const string ActivityRejected = "fhir-bridge.rejected";
    private readonly XmlJsonTranscoder _transcoder;
    private readonly long _limit;
    private readonly int _stagingThreshold;
    private readonly Action<FhirDirectoryAuditEvent>? _auditCallback;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates a reusable bridge with optional document, depth and staging limits.</summary>
    public FhirDirectoryBridge(XmlJsonTranscodeOptions? options = null)
        : this(options, auditCallback: null, timeProvider: null)
    {
    }

    /// <summary>Creates a reusable bridge with optional limits, privacy-safe audit callback, and clock.</summary>
    public FhirDirectoryBridge(
        XmlJsonTranscodeOptions? options,
        Action<FhirDirectoryAuditEvent>? auditCallback,
        TimeProvider? timeProvider = null)
    {
        options ??= new XmlJsonTranscodeOptions();
        _transcoder = XmlJsonTranscoder.ForFhirR4Directory(options);
        _limit = options.MaxDocumentBytes;
        _stagingThreshold = Math.Min(64 * 1024, options.MaxBufferedBytes / 2);
        _auditCallback = auditCallback;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Negotiates the output, then maps the request and response pipes using request cancellation.</summary>
    /// <remarks>
    /// Returns 415 for an unsupported input type or encoding, 413 for an oversized known length,
    /// 400 for malformed Accept, and 406 if the destination format is excluded. A later conversion
    /// error propagates. Discard any partial output and abort an already started response on failure.
    /// </remarks>
    public Task TranscodeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        HttpRequest input = context.Request;
        HttpResponse output = context.Response;
        if (output.HasStarted) throw new InvalidOperationException("Response already started.");
        context.RequestAborted.ThrowIfCancellationRequested();

        long startTs = Stopwatch.GetTimestamp();

        if (!TryParseInputContentType(input.ContentType, out bool fromXml) ||
            (!StringValues.IsNullOrEmpty(input.Headers.ContentEncoding) &&
             !(input.Headers.ContentEncoding.Count == 1 &&
               string.Equals(input.Headers.ContentEncoding[0], "identity", StringComparison.OrdinalIgnoreCase))))
        {
            return Reject(context, output, StatusCodes.Status415UnsupportedMediaType, "FHIR_BRIDGE_UNSUPPORTED_MEDIA_TYPE", startTs);
        }

        if (input.ContentLength > _limit)
            return Reject(context, output, StatusCodes.Status413PayloadTooLarge, "FHIR_BRIDGE_PAYLOAD_TOO_LARGE", startTs);

        string direction = fromXml ? "xml-to-json" : "json-to-xml";
        output.Headers.Append(HeaderNames.Vary, HeaderNames.Accept);
        AcceptResult acceptResult = NegotiateAccept(input.Headers.Accept, fromXml);
        if (acceptResult == AcceptResult.Invalid)
            return Reject(context, output, StatusCodes.Status400BadRequest, "FHIR_BRIDGE_INVALID_ACCEPT", startTs);
        if (acceptResult == AcceptResult.NotAcceptable)
            return Reject(context, output, StatusCodes.Status406NotAcceptable, "FHIR_BRIDGE_NOT_ACCEPTABLE", startTs);

        string targetContentType = fromXml ? JsonContentType : XmlContentType;
        return TranscodeWithAuditAsync(context, fromXml, direction, targetContentType, input, output, startTs, context.RequestAborted);
    }

    private const int Status499ClientClosedRequest = 499;

    private async Task TranscodeWithAuditAsync(
        HttpContext context,
        bool fromXml,
        string direction,
        string targetContentType,
        HttpRequest input,
        HttpResponse output,
        long startTs,
        CancellationToken cancellationToken)
    {
        using Activity? activity = FhirDirectoryTelemetry.StartActivity(fromXml ? ActivityXmlToJson : ActivityJsonToXml);
        using (var staged = new StagingResponsePipeWriter(output, targetContentType, _stagingThreshold))
        {
            try
            {
                Task work = fromXml
                    ? _transcoder.XmlToJsonAsync(input.BodyReader, staged, cancellationToken)
                    : _transcoder.JsonToXmlAsync(input.BodyReader, staged, cancellationToken);
                await work.ConfigureAwait(false);
                await staged.CommitFinalAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (staged.HasCommitted || output.HasStarted)
                    context.Abort();
                EmitAuditSafe(
                    context,
                    activity,
                    succeeded: false,
                    direction,
                    output.HasStarted ? output.StatusCode : Status499ClientClosedRequest,
                    "FHIR_BRIDGE_CANCELED",
                    startTs);
                throw;
            }
            catch
            {
                if (staged.HasCommitted || output.HasStarted)
                    context.Abort();
                EmitAuditSafe(
                    context,
                    activity,
                    succeeded: false,
                    direction,
                    output.HasStarted ? output.StatusCode : StatusCodes.Status400BadRequest,
                    "FHIR_BRIDGE_TRANSCODE_FAILED",
                    startTs);
                throw;
            }
        }

        EmitAudit(context, activity, succeeded: true, direction, output.StatusCode, failureCode: null, startTs);
    }

    private void EmitAuditSafe(
        HttpContext context,
        Activity? activity,
        bool succeeded,
        string direction,
        int statusCode,
        string? failureCode,
        long startTs)
    {
        try
        {
            EmitAudit(context, activity, succeeded, direction, statusCode, failureCode, startTs);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Never allow a throwing audit callback on a fault path to mask the primary exception.
        }
    }

    private Task Reject(
        HttpContext context,
        HttpResponse response,
        int status,
        string failureCode,
        long startTs)
    {
        response.StatusCode = status;
        response.ContentLength = 0;
        using Activity? activity = FhirDirectoryTelemetry.StartActivity(ActivityRejected);
        EmitAudit(context, activity, succeeded: false, "rejected", status, failureCode, startTs);
        return Task.CompletedTask;
    }

    private void EmitAudit(
        HttpContext context,
        Activity? activity,
        bool succeeded,
        string direction,
        int statusCode,
        string? failureCode,
        long startTs)
    {
        Action<FhirDirectoryAuditEvent>? callback = _auditCallback;
        if (activity is null && callback is null && !FhirDirectoryTelemetry.IsMetricsEnabled)
            return;

        double elapsedUs = Stopwatch.GetElapsedTime(startTs).TotalMicroseconds;
        if (callback is null)
        {
            FhirDirectoryTelemetry.RecordMetricsAndActivity(activity, succeeded, direction, statusCode, failureCode, elapsedUs);
            return;
        }

        string endpointPath = context.Request.Path.Value ?? "/";
        string? traceId = GetTraceId(context);
        var auditEvent = new FhirDirectoryAuditEvent(
            succeeded,
            direction,
            statusCode,
            failureCode,
            endpointPath,
            traceId,
            elapsedUs,
            _timeProvider.GetUtcNow());
        FhirDirectoryTelemetry.Record(activity, auditEvent, callback);
    }

    private static string? GetTraceId(HttpContext context)
    {
        Activity? current = Activity.Current;
        if (current is not null && current.TraceId != default)
            return current.TraceId.ToString();

        return string.IsNullOrWhiteSpace(context.TraceIdentifier) ? null : context.TraceIdentifier;
    }

    private enum AcceptResult
    {
        Accepted,
        Invalid,
        NotAcceptable,
    }

    private static bool TryParseInputContentType(string? contentType, out bool fromXml)
    {
        if (string.IsNullOrEmpty(contentType))
        {
            fromXml = false;
            return false;
        }

        ReadOnlySpan<char> span = contentType.AsSpan();
        if (span.Equals(Xml.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
            span.Equals(XmlContentType.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
            span.Equals(XmlCharsetContentType.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
            span.Equals(XmlVersionContentType.AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            fromXml = true;
            return true;
        }

        if (span.Equals(Json.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
            span.Equals(JsonContentType.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
            span.Equals(JsonCharsetContentType.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
            span.Equals(JsonVersionContentType.AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            fromXml = false;
            return true;
        }

        if (!MediaTypeHeaderValue.TryParse(contentType, out MediaTypeHeaderValue? content) ||
            !ValidParameters(content, allowWeight: false, out _))
        {
            fromXml = false;
            return false;
        }

        if (content.MediaType.Equals(Xml, StringComparison.OrdinalIgnoreCase))
        {
            fromXml = true;
            return true;
        }

        if (content.MediaType.Equals(Json, StringComparison.OrdinalIgnoreCase))
        {
            fromXml = false;
            return true;
        }

        fromXml = false;
        return false;
    }

    private static AcceptResult NegotiateAccept(StringValues acceptHeader, bool fromXml)
    {
        if (StringValues.IsNullOrEmpty(acceptHeader))
            return AcceptResult.Accepted;

        if (acceptHeader.Count == 1)
        {
            ReadOnlySpan<char> single = acceptHeader[0].AsSpan();
            if (fromXml
                ? (single.Equals(Json.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
                   single.Equals(JsonContentType.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
                   single.Equals(JsonCharsetContentType.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
                   single.Equals(JsonVersionContentType.AsSpan(), StringComparison.OrdinalIgnoreCase))
                : (single.Equals(Xml.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
                   single.Equals(XmlContentType.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
                   single.Equals(XmlCharsetContentType.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
                   single.Equals(XmlVersionContentType.AsSpan(), StringComparison.OrdinalIgnoreCase)))
            {
                return AcceptResult.Accepted;
            }

            if (single.Equals("*/*".AsSpan(), StringComparison.Ordinal) ||
                single.Equals("application/*".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return AcceptResult.Accepted;
            }
        }

        if (!MediaTypeHeaderValue.TryParseStrictList(acceptHeader, out var accept))
            return AcceptResult.Invalid;

        string target = fromXml ? Json : Xml;
        int priority = -1;
        double quality = 0;
        foreach (MediaTypeHeaderValue candidate in accept)
        {
            if (!HasValidQuality(candidate))
                return AcceptResult.Invalid;
            int match = candidate.MediaType.Equals(target, StringComparison.OrdinalIgnoreCase) ? 2 :
                candidate.MediaType.Equals("application/*", StringComparison.OrdinalIgnoreCase) ? 1 :
                candidate.MediaType.Equals("*/*", StringComparison.Ordinal) ? 0 : -1;
            if (match == -1 || !ValidParameters(candidate, allowWeight: true, out int attributes)) continue;
            int specificity = match * 4 + attributes;
            if (specificity < priority) continue;
            double q = candidate.Quality ?? 1;
            quality = specificity == priority ? Math.Min(quality, q) : q;
            priority = specificity;
        }

        return quality == 0 ? AcceptResult.NotAcceptable : AcceptResult.Accepted;
    }

    // The generic media type parser accepts token-valued parameters. Enforce
    // the narrower qvalue grammar from RFC 9110 section 12.4.2 before scoring.
    private static bool HasValidQuality(MediaTypeHeaderValue candidate)
    {
        bool found = false;
        foreach (NameValueHeaderValue parameter in candidate.Parameters)
        {
            if (!parameter.Name.Equals("q", StringComparison.OrdinalIgnoreCase)) continue;
            ReadOnlySpan<char> value = parameter.Value.AsSpan();
            if (found || value.IsEmpty || value.Length > 5 || value[0] is not ('0' or '1') ||
                (value.Length > 1 && value[1] != '.')) return false;
            for (int i = 2; i < value.Length; ++i)
                if (!char.IsAsciiDigit(value[i]) || (value[0] == '1' && value[i] != '0')) return false;
            found = true;
        }
        return true;
    }

    private static bool ValidParameters(MediaTypeHeaderValue media, bool allowWeight, out int attributes)
    {
        attributes = 0;
        bool charset = false, version = false, weight = false;
        foreach (NameValueHeaderValue parameter in media.Parameters)
        {
            StringSegment value = HeaderUtilities.RemoveQuotes(parameter.Value);
            if (!charset && parameter.Name.Equals("charset", StringComparison.OrdinalIgnoreCase) &&
                value.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            {
                charset = true;
                attributes++;
            }
            else if (!version && parameter.Name.Equals("fhirVersion", StringComparison.OrdinalIgnoreCase) &&
                value.Equals("4.0", StringComparison.Ordinal))
            {
                version = true;
                attributes++;
            }
            else if (allowWeight && !weight && parameter.Name.Equals("q", StringComparison.OrdinalIgnoreCase)
                     && media.Quality is >= 0 and <= 1)
            {
                weight = true;
            }
            else return false;
        }
        return true;
    }

    /// <summary>
    /// Buffers initial transcoding output in a zeroing pooled buffer up to <paramref name="stagingThreshold"/>
    /// bytes before touching response headers or <see cref="HttpResponse.BodyWriter"/>, so pre-commit
    /// validation faults never leave advanced-but-unflushed FHIR bytes in Kestrel's response pipe.
    /// Once committed, delegates directly to <see cref="HttpResponse.BodyWriter"/> without double-buffering.
    /// </summary>
    private sealed class StagingResponsePipeWriter(HttpResponse response, string contentType, int stagingThreshold) : PipeWriter, IDisposable
    {
        private const int InitialCapacity = 4096;

        private XmlPooledBufferWriter? _stage = new(InitialCapacity, zeroBuffersOnDispose: true);
        private PipeWriter? _inner;
        private bool _disposed;

        internal bool HasCommitted { get; private set; }

        public override void Advance(int bytes)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (HasCommitted)
                _inner!.Advance(bytes);
            else
                _stage!.Advance(bytes);
        }

        public override Memory<byte> GetMemory(int sizeHint = 0)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return HasCommitted ? _inner!.GetMemory(sizeHint) : _stage!.GetMemory(sizeHint);
        }

        public override Span<byte> GetSpan(int sizeHint = 0)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return HasCommitted ? _inner!.GetSpan(sizeHint) : _stage!.GetSpan(sizeHint);
        }

        public override void CancelPendingFlush() => _inner?.CancelPendingFlush();

        public override void Complete(Exception? exception = null)
        {
            // Bridge never owns completing the HTTP response pipe.
        }

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (HasCommitted)
                return _inner!.FlushAsync(cancellationToken);

            int stagedCount = _stage?.WrittenCount ?? 0;
            if (stagedCount == 0 || stagedCount < stagingThreshold)
                return new ValueTask<FlushResult>(new FlushResult(isCanceled: cancellationToken.IsCancellationRequested, isCompleted: false));

            return CommitAndFlushAsync(cancellationToken);
        }

        internal async ValueTask CommitFinalAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (HasCommitted)
                return;

            FlushResult flushed = await CommitAndFlushAsync(cancellationToken).ConfigureAwait(false);
            if (flushed.IsCanceled)
                throw new OperationCanceledException(cancellationToken);
        }

        private ValueTask<FlushResult> CommitAndFlushAsync(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<FlushResult>(cancellationToken);

            response.ContentLength = null;
            response.ContentType = contentType;
            PipeWriter inner = response.BodyWriter;
            _inner = inner;
            HasCommitted = true;

            XmlPooledBufferWriter? stage = _stage;
            _stage = null;
            if (stage is not null)
            {
                try
                {
                    if (stage.WrittenCount > 0)
                        CopyToPipeWriter(stage.WrittenSpan, inner);
                }
                finally
                {
                    stage.Dispose();
                }
            }

            return inner.FlushAsync(cancellationToken);
        }

        private static void CopyToPipeWriter(ReadOnlySpan<byte> source, PipeWriter destination)
        {
            while (!source.IsEmpty)
            {
                Span<byte> span = destination.GetSpan();
                if (span.IsEmpty)
                    throw new InvalidOperationException("Destination PipeWriter returned an empty span.");
                int chunk = Math.Min(source.Length, span.Length);
                source[..chunk].CopyTo(span);
                destination.Advance(chunk);
                source = source[chunk..];
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _stage?.Dispose();
            _stage = null;
        }
    }
}
