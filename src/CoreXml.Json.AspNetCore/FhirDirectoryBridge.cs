using System.Diagnostics;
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
    private const string ActivityXmlToJson = "fhir-bridge.xml-to-json";
    private const string ActivityJsonToXml = "fhir-bridge.json-to-xml";
    private const string ActivityRejected = "fhir-bridge.rejected";
    private readonly XmlJsonTranscoder _transcoder;
    private readonly long _limit;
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

        if (!MediaTypeHeaderValue.TryParse(input.ContentType, out MediaTypeHeaderValue? content) ||
            !ValidParameters(content, allowWeight: false, out _) ||
            (!content.MediaType.Equals(Xml, StringComparison.OrdinalIgnoreCase) &&
             !content.MediaType.Equals(Json, StringComparison.OrdinalIgnoreCase)) ||
            (!StringValues.IsNullOrEmpty(input.Headers.ContentEncoding) &&
             !string.Equals(input.Headers.ContentEncoding.ToString(), "identity", StringComparison.OrdinalIgnoreCase)))
        {
            return Reject(context, output, StatusCodes.Status415UnsupportedMediaType, "FHIR_BRIDGE_UNSUPPORTED_MEDIA_TYPE", startTs);
        }

        if (input.ContentLength > _limit)
            return Reject(context, output, StatusCodes.Status413PayloadTooLarge, "FHIR_BRIDGE_PAYLOAD_TOO_LARGE", startTs);

        bool fromXml = content.MediaType.Equals(Xml, StringComparison.OrdinalIgnoreCase);
        string target = fromXml ? Json : Xml;
        string direction = fromXml ? "xml-to-json" : "json-to-xml";
        output.Headers.Append(HeaderNames.Vary, HeaderNames.Accept);
        if (!StringValues.IsNullOrEmpty(input.Headers.Accept))
        {
            if (!MediaTypeHeaderValue.TryParseStrictList(input.Headers.Accept, out var accept))
                return Reject(context, output, StatusCodes.Status400BadRequest, "FHIR_BRIDGE_INVALID_ACCEPT", startTs);
            int priority = -1;
            double quality = 0;
            foreach (MediaTypeHeaderValue candidate in accept)
            {
                if (!HasValidQuality(candidate))
                    return Reject(context, output, StatusCodes.Status400BadRequest, "FHIR_BRIDGE_INVALID_ACCEPT", startTs);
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
            if (quality == 0)
                return Reject(context, output, StatusCodes.Status406NotAcceptable, "FHIR_BRIDGE_NOT_ACCEPTABLE", startTs);
        }

        output.ContentLength = null;
        output.ContentType = fromXml ? JsonContentType : XmlContentType;
        return TranscodeWithAuditAsync(context, fromXml, direction, input, output, startTs, context.RequestAborted);
    }

    private async Task TranscodeWithAuditAsync(
        HttpContext context,
        bool fromXml,
        string direction,
        HttpRequest input,
        HttpResponse output,
        long startTs,
        CancellationToken cancellationToken)
    {
        using Activity? activity = FhirDirectoryTelemetry.StartActivity(fromXml ? ActivityXmlToJson : ActivityJsonToXml);
        try
        {
            Task work = fromXml
                ? _transcoder.XmlToJsonAsync(input.BodyReader, output.BodyWriter, cancellationToken)
                : _transcoder.JsonToXmlAsync(input.BodyReader, output.BodyWriter, cancellationToken);
            await work.ConfigureAwait(false);
            EmitAudit(context, activity, succeeded: true, direction, output.StatusCode, failureCode: null, startTs);
        }
        catch
        {
            EmitAudit(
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
}
