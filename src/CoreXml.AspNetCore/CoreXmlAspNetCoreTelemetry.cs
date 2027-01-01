using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace CoreXml.AspNetCore;

/// <summary>
/// Shared BCL <see cref="ActivitySource"/> and <see cref="Meter"/> constants for privacy-safe,
/// low-cardinality ASP.NET Core XML formatter telemetry.
/// Zero heap allocations occur when no listener is attached.
/// </summary>
public static class CoreXmlAspNetCoreTelemetry
{
    /// <summary>Gets the <see cref="ActivitySource"/> name emitted by <c>CoreXml.AspNetCore</c>.</summary>
    public const string ActivitySourceName = "CoreXml.AspNetCore";

    /// <summary>Gets the <see cref="Meter"/> name emitted by <c>CoreXml.AspNetCore</c>.</summary>
    public const string MeterName = "CoreXml.AspNetCore";

    private static readonly ActivitySource s_activitySource = new(ActivitySourceName);
    private static readonly Meter s_meter = new(MeterName);
    private static readonly Counter<long> s_operations = s_meter.CreateCounter<long>(
        "corexml.aspnetcore.operations",
        "{operation}",
        "Count of CoreXml.AspNetCore XML formatter read and write operations.");
    private static readonly Histogram<double> s_durationMs = s_meter.CreateHistogram<double>(
        "corexml.aspnetcore.duration",
        "ms",
        "Duration of CoreXml.AspNetCore XML formatter operations in milliseconds.");

    internal static bool IsMetricsEnabled => s_operations.Enabled || s_durationMs.Enabled;

    internal static Activity? StartRead() =>
        s_activitySource.HasListeners()
            ? s_activitySource.StartActivity("corexml.aspnetcore.read", ActivityKind.Internal)
            : null;

    internal static Activity? StartWrite() =>
        s_activitySource.HasListeners()
            ? s_activitySource.StartActivity("corexml.aspnetcore.write", ActivityKind.Internal)
            : null;

    internal static long GetStartTimestamp(Activity? activity) =>
        activity is not null || IsMetricsEnabled ? Stopwatch.GetTimestamp() : 0;

    internal static string FailureKindTag(Exception ex) =>
        ex is XmlProcessingException { FailureKind: not XmlProcessingFailureKind.Unspecified } xpe
            ? XmlTelemetry.FormatFailureKind(xpe.FailureKind)
            : ex.InnerException is XmlProcessingException { FailureKind: not XmlProcessingFailureKind.Unspecified } inner
                ? XmlTelemetry.FormatFailureKind(inner.FailureKind)
                : "error";

    internal static void Record(
        Activity? activity,
        long startTimestamp,
        string operation,
        string outcome,
        string? failureKind = null)
    {
        bool metricsEnabled = IsMetricsEnabled;
        if (activity is null && !metricsEnabled)
        {
            return;
        }

        if (activity is not null)
        {
            activity.SetTag("corexml.operation", operation);
            activity.SetTag("corexml.outcome", outcome);
            if (failureKind is not null)
            {
                activity.SetTag("corexml.failure_kind", failureKind);
            }

            if (string.Equals(outcome, "failure", StringComparison.Ordinal))
            {
                activity.SetStatus(ActivityStatusCode.Error);
            }
        }

        if (metricsEnabled)
        {
            TagList tags = default;
            tags.Add("corexml.operation", operation);
            tags.Add("corexml.outcome", outcome);
            if (failureKind is not null)
            {
                tags.Add("corexml.failure_kind", failureKind);
            }

            if (s_operations.Enabled)
            {
                s_operations.Add(1, tags);
            }

            if (s_durationMs.Enabled && startTimestamp != 0)
            {
                s_durationMs.Record(Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds, tags);
            }
        }
    }
}
