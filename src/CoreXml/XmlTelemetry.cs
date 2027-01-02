using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace CoreXml;

/// <summary>
/// Shared BCL <see cref="ActivitySource"/> and <see cref="Meter"/> constants for privacy-safe,
/// low-cardinality CoreXml security quota telemetry.
/// Zero heap allocations occur when no listener is attached.
/// </summary>
public static class XmlTelemetry
{
    /// <summary>Gets the <see cref="ActivitySource"/> name emitted by core <c>CoreXml</c> instrumentation.</summary>
    public const string ActivitySourceName = "CoreXml";

    /// <summary>Gets the <see cref="Meter"/> name emitted by core <c>CoreXml</c> instrumentation.</summary>
    public const string MeterName = "CoreXml";

    private static readonly Meter s_meter = new(MeterName);
    private static readonly Counter<long> s_quotaRejections = s_meter.CreateCounter<long>(
        "corexml.quota.rejections",
        "{rejection}",
        "Count of CoreXml security quota and policy rejections.");

    /// <summary>Gets whether any metric listener is actively collecting <c>CoreXml</c> quota metrics.</summary>
    internal static bool IsQuotaMetricsEnabled => s_quotaRejections.Enabled;

    /// <summary>
    /// Maps an <see cref="XmlProcessingFailureKind"/> to its constant low-cardinality telemetry tag string
    /// without reflection or enum formatting allocations.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static string FormatFailureKind(XmlProcessingFailureKind failureKind) => failureKind switch
    {
        XmlProcessingFailureKind.MaxDepthExceeded => "max_depth_exceeded",
        XmlProcessingFailureKind.MaxAttributesExceeded => "max_attributes_exceeded",
        XmlProcessingFailureKind.MaxNameLengthExceeded => "max_name_length_exceeded",
        XmlProcessingFailureKind.MaxSizeExceeded => "max_size_exceeded",
        XmlProcessingFailureKind.DtdProhibited => "dtd_prohibited",
        XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded => "max_namespace_declarations_exceeded",
        XmlProcessingFailureKind.UnsupportedXmlVersion => "unsupported_xml_version",
        _ => "unspecified",
    };

    /// <summary>
    /// Records a security quota or policy rejection when a metric listener is attached.
    /// Allocates zero bytes when unobserved or when <paramref name="failureKind"/> is <see cref="XmlProcessingFailureKind.Unspecified"/>.
    /// </summary>
    internal static void RecordQuotaRejection(XmlProcessingFailureKind failureKind)
    {
        if (failureKind == XmlProcessingFailureKind.Unspecified || !s_quotaRejections.Enabled)
        {
            return;
        }

        s_quotaRejections.Add(
            1,
            new KeyValuePair<string, object?>("corexml.failure_kind", FormatFailureKind(failureKind)));
    }
}
