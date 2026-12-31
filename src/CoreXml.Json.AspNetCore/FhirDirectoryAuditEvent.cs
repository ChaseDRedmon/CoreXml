using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace CoreXml.Json.AspNetCore;

/// <summary>
/// Privacy-safe structured audit record emitted by <see cref="FhirDirectoryBridge"/>.
/// Contains strictly non-PHI HTTP routing and outcome metadata (direction, HTTP status code,
/// constant failure code, endpoint path without query string, trace ID, and timing).
/// Request/response bodies, query parameters, identifiers, and clinical payloads are never included.
/// </summary>
public sealed class FhirDirectoryAuditEvent
{
    /// <summary>Gets whether the directory transcoding request succeeded.</summary>
    public bool Succeeded { get; }

    /// <summary>Gets the constant conversion direction label (<c>xml-to-json</c>, <c>json-to-xml</c>, or <c>rejected</c>).</summary>
    public string Direction { get; }

    /// <summary>Gets the HTTP status code produced for the request.</summary>
    public int StatusCode { get; }

    /// <summary>Gets the constant failure code when <see cref="Succeeded"/> is <see langword="false"/>, or <see langword="null"/> on success.</summary>
    public string? FailureCode { get; }

    /// <summary>Gets the HTTP request path without query string.</summary>
    public string EndpointPath { get; }

    /// <summary>Gets the trace identifier associated with the request, if present.</summary>
    public string? TraceId { get; }

    /// <summary>Gets the elapsed request handling duration in microseconds.</summary>
    public double ElapsedMicroseconds { get; }

    /// <summary>Gets the UTC timestamp when the audit record was emitted.</summary>
    public DateTimeOffset TimestampUtc { get; }

    /// <summary>Initializes a new <see cref="FhirDirectoryAuditEvent"/>.</summary>
    public FhirDirectoryAuditEvent(
        bool succeeded,
        string direction,
        int statusCode,
        string? failureCode,
        string endpointPath,
        string? traceId,
        double elapsedMicroseconds,
        DateTimeOffset timestampUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(direction);
        ArgumentNullException.ThrowIfNull(endpointPath);

        Succeeded = succeeded;
        Direction = direction;
        StatusCode = statusCode;
        FailureCode = failureCode;
        EndpointPath = endpointPath;
        TraceId = traceId;
        ElapsedMicroseconds = elapsedMicroseconds;
        TimestampUtc = timestampUtc;
    }
}

/// <summary>
/// BCL <see cref="ActivitySource"/> and <see cref="Meter"/> constants for privacy-safe,
/// low-cardinality telemetry emitted by <see cref="FhirDirectoryBridge"/>.
/// </summary>
public static class FhirDirectoryTelemetry
{
    /// <summary>Gets the <see cref="ActivitySource"/> name emitted by <see cref="FhirDirectoryBridge"/>.</summary>
    public const string ActivitySourceName = "CoreXml.Json.AspNetCore";

    /// <summary>Gets the <see cref="Meter"/> name emitted by <see cref="FhirDirectoryBridge"/>.</summary>
    public const string MeterName = "CoreXml.Json.AspNetCore";

    private static readonly ActivitySource s_activitySource = new(ActivitySourceName);
    private static readonly Meter s_meter = new(MeterName);
    private static readonly Counter<long> s_requests = s_meter.CreateCounter<long>(
        "corexml.fhir_bridge.requests",
        "{request}",
        "Count of FHIR directory bridge transcoding requests.");
    private static readonly Histogram<double> s_durationMs = s_meter.CreateHistogram<double>(
        "corexml.fhir_bridge.duration",
        "ms",
        "Duration of FHIR directory bridge transcoding requests in milliseconds.");

    internal static bool IsMetricsEnabled => s_requests.Enabled || s_durationMs.Enabled;

    internal static Activity? StartActivity(string operation) =>
        s_activitySource.HasListeners()
            ? s_activitySource.StartActivity(operation, ActivityKind.Internal)
            : null;

    internal static void RecordMetricsAndActivity(
        Activity? activity,
        bool succeeded,
        string direction,
        int statusCode,
        string? failureCode,
        double elapsedMicroseconds)
    {
        bool metricsEnabled = s_requests.Enabled || s_durationMs.Enabled;
        if (activity is null && !metricsEnabled)
            return;

        string outcome = succeeded ? "succeeded" : "failed";
        if (metricsEnabled)
        {
            var tags = new TagList
            {
                { "corexml.direction", direction },
                { "corexml.outcome", outcome },
                { "http.response.status_code", statusCode },
            };
            if (failureCode is not null)
                tags.Add("corexml.failure_code", failureCode);

            s_requests.Add(1, tags);
            s_durationMs.Record(elapsedMicroseconds / 1000.0, tags);
        }

        if (activity is not null)
        {
            activity.SetTag("corexml.direction", direction);
            activity.SetTag("corexml.outcome", outcome);
            activity.SetTag("http.response.status_code", statusCode);
            if (failureCode is not null)
                activity.SetTag("corexml.failure_code", failureCode);
            activity.SetStatus(
                succeeded ? ActivityStatusCode.Ok : ActivityStatusCode.Error,
                failureCode);
        }
    }

    internal static void Record(
        Activity? activity,
        FhirDirectoryAuditEvent auditEvent,
        Action<FhirDirectoryAuditEvent>? callback)
    {
        RecordMetricsAndActivity(
            activity,
            auditEvent.Succeeded,
            auditEvent.Direction,
            auditEvent.StatusCode,
            auditEvent.FailureCode,
            auditEvent.ElapsedMicroseconds);

        callback?.Invoke(auditEvent);
    }
}
