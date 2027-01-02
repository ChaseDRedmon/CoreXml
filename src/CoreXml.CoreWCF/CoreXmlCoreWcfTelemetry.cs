using System.Diagnostics;
using System.Diagnostics.Metrics;
using CoreWCF;
using CoreWCF.Channels;

namespace CoreXml.CoreWCF;

/// <summary>
/// Shared BCL <see cref="ActivitySource"/> and <see cref="Meter"/> constants for privacy-safe,
/// low-cardinality CoreWCF SOAP operation formatter telemetry.
/// Zero heap allocations occur when no listener is attached.
/// </summary>
public static class CoreXmlCoreWcfTelemetry
{
    /// <summary>Gets the <see cref="ActivitySource"/> name emitted by <c>CoreXml.CoreWCF</c>.</summary>
    public const string ActivitySourceName = "CoreXml.CoreWCF";

    /// <summary>Gets the <see cref="Meter"/> name emitted by <c>CoreXml.CoreWCF</c>.</summary>
    public const string MeterName = "CoreXml.CoreWCF";

    private static readonly ActivitySource s_activitySource = new(ActivitySourceName);
    private static readonly Meter s_meter = new(MeterName);
    private static readonly Counter<long> s_operations = s_meter.CreateCounter<long>(
        "corexml.corewcf.operations",
        "{operation}",
        "Count of CoreXml.CoreWCF SOAP body serialization and deserialization operations.");
    private static readonly Histogram<double> s_durationMs = s_meter.CreateHistogram<double>(
        "corexml.corewcf.duration",
        "ms",
        "Duration of CoreXml.CoreWCF SOAP body operations in milliseconds.");

    internal static bool IsMetricsEnabled => s_operations.Enabled || s_durationMs.Enabled;

    internal static Activity? StartSerializeBody() =>
        s_activitySource.HasListeners()
            ? s_activitySource.StartActivity("corexml.corewcf.serialize_body", ActivityKind.Internal)
            : null;

    internal static Activity? StartDeserializeBody() =>
        s_activitySource.HasListeners()
            ? s_activitySource.StartActivity("corexml.corewcf.deserialize_body", ActivityKind.Internal)
            : null;

    internal static long GetStartTimestamp(Activity? activity) =>
        activity is not null || IsMetricsEnabled ? Stopwatch.GetTimestamp() : 0;

    internal static string SoapVersionTag(MessageVersion? version)
    {
        if (version is null)
        {
            return "other";
        }

        if (Equals(version.Envelope, EnvelopeVersion.Soap11))
        {
            return "soap11";
        }

        if (Equals(version.Envelope, EnvelopeVersion.Soap12))
        {
            return "soap12";
        }

        return "other";
    }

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
        bool isRequest,
        MessageVersion? version,
        string outcome,
        string? failureKind = null)
    {
        bool metricsEnabled = IsMetricsEnabled;
        if (activity is null && !metricsEnabled)
        {
            return;
        }

        string direction = isRequest ? "request" : "reply";
        string soapVersion = SoapVersionTag(version);

        if (activity is not null)
        {
            activity.SetTag("corexml.operation", operation);
            activity.SetTag("corexml.direction", direction);
            activity.SetTag("corexml.soap_version", soapVersion);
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
            tags.Add("corexml.direction", direction);
            tags.Add("corexml.soap_version", soapVersion);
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
