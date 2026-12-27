using System.Runtime.InteropServices;

namespace CoreXml.Media.Dash;

/// <summary>Resource limits for MPEG-DASH MPD parsing, timeline expansion, patching, and XLink resolution.</summary>
public sealed record DashLimits
{
    /// <summary>Shared default DASH limits.</summary>
    public static DashLimits Default { get; } = new();

    /// <summary>Maximum UTF-8 XML input size in bytes. Defaults to 16 MiB.</summary>
    public int MaxDocumentBytes { get; init; } = 16 * 1024 * 1024;

    /// <summary>Maximum XML element nesting depth. Defaults to 64.</summary>
    public int MaxDepth { get; init; } = 64;

    /// <summary>Maximum attributes per element. Defaults to 128.</summary>
    public int MaxAttributesPerElement { get; init; } = 128;

    /// <summary>Maximum <c>&lt;Period&gt;</c> elements in an MPD. Defaults to 1,024.</summary>
    public int MaxPeriods { get; init; } = 1_024;

    /// <summary>Maximum <c>&lt;AdaptationSet&gt;</c> elements per Period. Defaults to 256.</summary>
    public int MaxAdaptationSetsPerPeriod { get; init; } = 256;

    /// <summary>Maximum <c>&lt;Representation&gt;</c> elements per AdaptationSet. Defaults to 256.</summary>
    public int MaxRepresentationsPerSet { get; init; } = 256;

    /// <summary>Maximum <c>&lt;S&gt;</c> entries in a <c>&lt;SegmentTimeline&gt;</c>. Defaults to 100,000.</summary>
    public int MaxSegmentTimelineEntries { get; init; } = 100_000;

    /// <summary>Maximum allowed repeat count (<c>@r</c>) on a single <c>&lt;S&gt;</c> entry. Defaults to 100,000.</summary>
    public int MaxRepeatCountPerEntry { get; init; } = 100_000;

    /// <summary>Maximum total expanded segments returned by <see cref="SegmentTimelineExpander"/>. Defaults to 200,000.</summary>
    public int MaxExpandedSegments { get; init; } = 200_000;

    /// <summary>Maximum recursion depth for remote <c>xlink:href</c> Period resolution. Defaults to 4.</summary>
    public int MaxXLinkDepth { get; init; } = 4;

    /// <summary>Maximum total remote <c>xlink:href</c> expansions per MPD resolution. Defaults to 16.</summary>
    public int MaxXLinkExpansions { get; init; } = 16;

    /// <summary>Maximum operations in a DASH MPD Patch document. Defaults to 1,024.</summary>
    public int MaxPatchOperations { get; init; } = 1_024;
}

/// <summary>Exception thrown when an MPD document, duration, timeline, or patch is invalid or exceeds limits.</summary>
public sealed class DashException : FormatException
{
    /// <summary>Gets the stable diagnostic error code.</summary>
    public string ErrorCode { get; }

    /// <summary>Initializes a new <see cref="DashException"/>.</summary>
    public DashException(string errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ErrorCode = errorCode;
    }
}

/// <summary>MPEG-DASH Media Presentation Description (MPD) model.</summary>
public sealed class DashMpd
{
    /// <summary>Primary MPEG-DASH MPD namespace URI.</summary>
    public const string MpdNamespace = "urn:mpeg:dash:schema:mpd:2011";

    /// <summary>DASH MPD Patch namespace URI.</summary>
    public const string PatchNamespace = "urn:mpeg:dash:schema:mpd-patch:2020";

    /// <summary>Gets or sets the MPD namespace URI.</summary>
    public string NamespaceUri { get; set; } = MpdNamespace;

    /// <summary>Gets or sets the MPD presentation type (<see langword="static"/> or <see langword="dynamic"/>).</summary>
    public string Type { get; set; } = "static";

    /// <summary>Gets or sets the <c>profiles</c> attribute.</summary>
    public string? Profiles { get; set; }

    /// <summary>Gets or sets <c>mediaPresentationDuration</c>.</summary>
    public DashDuration? MediaPresentationDuration { get; set; }

    /// <summary>Gets or sets <c>minimumUpdatePeriod</c>.</summary>
    public DashDuration? MinimumUpdatePeriod { get; set; }

    /// <summary>Gets or sets <c>minBufferTime</c>.</summary>
    public DashDuration? MinBufferTime { get; set; }

    /// <summary>Gets or sets <c>timeShiftBufferDepth</c>.</summary>
    public DashDuration? TimeShiftBufferDepth { get; set; }

    /// <summary>Gets or sets <c>suggestedPresentationDelay</c>.</summary>
    public DashDuration? SuggestedPresentationDelay { get; set; }

    /// <summary>Gets or sets <c>availabilityStartTime</c>.</summary>
    public DateTimeOffset? AvailabilityStartTime { get; set; }

    /// <summary>Gets or sets <c>publishTime</c>.</summary>
    public DateTimeOffset? PublishTime { get; set; }

    /// <summary>Gets or sets top-level <c>&lt;BaseURL&gt;</c> entries.</summary>
    public IList<string> BaseUrls { get; set; } = [];

    /// <summary>Gets or sets the <c>&lt;Period&gt;</c> list.</summary>
    public IList<DashPeriod> Periods { get; set; } = [];

    /// <summary>Gets or sets additional MPD attributes preserved across round-trips.</summary>
    public IDictionary<string, string> ExtraAttributes { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>DASH <c>&lt;Period&gt;</c> element.</summary>
public sealed class DashPeriod
{
    /// <summary>Gets or sets the optional Period identifier.</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets the optional <c>start</c> offset.</summary>
    public DashDuration? Start { get; set; }

    /// <summary>Gets or sets the optional Period <c>duration</c>.</summary>
    public DashDuration? Duration { get; set; }

    /// <summary>Gets or sets <c>xlink:href</c>, if present.</summary>
    public string? XLinkHref { get; set; }

    /// <summary>Gets or sets <c>xlink:actuate</c>, if present.</summary>
    public string? XLinkActuate { get; set; }

    /// <summary>Gets or sets Period-level <c>&lt;BaseURL&gt;</c> entries.</summary>
    public IList<string> BaseUrls { get; set; } = [];

    /// <summary>Gets or sets the <c>&lt;AdaptationSet&gt;</c> list.</summary>
    public IList<DashAdaptationSet> AdaptationSets { get; set; } = [];

    /// <summary>Gets or sets additional attributes.</summary>
    public IDictionary<string, string> ExtraAttributes { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>DASH <c>&lt;AdaptationSet&gt;</c> element.</summary>
public sealed class DashAdaptationSet
{
    /// <summary>Gets or sets the optional AdaptationSet identifier.</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets <c>mimeType</c>.</summary>
    public string? MimeType { get; set; }

    /// <summary>Gets or sets <c>contentType</c>.</summary>
    public string? ContentType { get; set; }

    /// <summary>Gets or sets <c>lang</c>.</summary>
    public string? Lang { get; set; }

    /// <summary>Gets or sets <c>codecs</c>.</summary>
    public string? Codecs { get; set; }

    /// <summary>Gets or sets <c>segmentAlignment</c>.</summary>
    public bool? SegmentAlignment { get; set; }

    /// <summary>Gets or sets the shared <c>&lt;SegmentTemplate&gt;</c>.</summary>
    public DashSegmentTemplate? SegmentTemplate { get; set; }

    /// <summary>Gets or sets the <c>&lt;Representation&gt;</c> list.</summary>
    public IList<DashRepresentation> Representations { get; set; } = [];

    /// <summary>Gets or sets additional attributes.</summary>
    public IDictionary<string, string> ExtraAttributes { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>DASH <c>&lt;Representation&gt;</c> element.</summary>
public sealed class DashRepresentation
{
    /// <summary>Gets or sets the Representation identifier.</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets <c>bandwidth</c> in bits per second.</summary>
    public long? Bandwidth { get; set; }

    /// <summary>Gets or sets video <c>width</c>.</summary>
    public int? Width { get; set; }

    /// <summary>Gets or sets video <c>height</c>.</summary>
    public int? Height { get; set; }

    /// <summary>Gets or sets <c>frameRate</c>.</summary>
    public string? FrameRate { get; set; }

    /// <summary>Gets or sets <c>codecs</c>.</summary>
    public string? Codecs { get; set; }

    /// <summary>Gets or sets <c>mimeType</c>.</summary>
    public string? MimeType { get; set; }

    /// <summary>Gets or sets Representation-level <c>&lt;BaseURL&gt;</c> entries.</summary>
    public IList<string> BaseUrls { get; set; } = [];

    /// <summary>Gets or sets the Representation-level <c>&lt;SegmentTemplate&gt;</c>.</summary>
    public DashSegmentTemplate? SegmentTemplate { get; set; }

    /// <summary>Gets or sets additional attributes.</summary>
    public IDictionary<string, string> ExtraAttributes { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>DASH <c>&lt;SegmentTemplate&gt;</c> element.</summary>
public sealed class DashSegmentTemplate
{
    /// <summary>Gets or sets <c>timescale</c> (ticks per second). Defaults to 1.</summary>
    public long Timescale { get; set; } = 1;

    /// <summary>Gets or sets fixed segment <c>duration</c> in timescale units.</summary>
    public long? Duration { get; set; }

    /// <summary>Gets or sets <c>presentationTimeOffset</c> in timescale units.</summary>
    public long PresentationTimeOffset { get; set; }

    /// <summary>Gets or sets <c>startNumber</c>. Defaults to 1.</summary>
    public long StartNumber { get; set; } = 1;

    /// <summary>Gets or sets the <c>media</c> URI template.</summary>
    public string? Media { get; set; }

    /// <summary>Gets or sets the <c>initialization</c> URI template.</summary>
    public string? Initialization { get; set; }

    /// <summary>Gets or sets LL-DASH <c>availabilityTimeOffset</c> in seconds.</summary>
    public decimal? AvailabilityTimeOffset { get; set; }

    /// <summary>Gets or sets LL-DASH <c>availabilityTimeComplete</c>.</summary>
    public bool? AvailabilityTimeComplete { get; set; }

    /// <summary>Gets or sets the <c>&lt;SegmentTimeline&gt;</c> <c>&lt;S&gt;</c> entries.</summary>
    public IList<DashSegmentTimelineEntry> SegmentTimeline { get; set; } = [];

    /// <summary>Gets or sets additional attributes.</summary>
    public IDictionary<string, string> ExtraAttributes { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>Single <c>&lt;S&gt;</c> entry within a DASH <c>&lt;SegmentTimeline&gt;</c>.</summary>
public sealed record DashSegmentTimelineEntry(
    long? StartTime,
    long Duration,
    long RepeatCount = 0,
    long? K = null);

/// <summary>Expanded media segment generated by <see cref="SegmentTimelineExpander"/>.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct DashExpandedSegment(
    long Number,
    long StartTime,
    long Duration,
    long Timescale)
{
    /// <summary>Gets the exclusive segment end time in timescale units.</summary>
    public long EndTime => checked(StartTime + Duration);

    /// <summary>Returns the exact rational segment start time.</summary>
    public DashDuration ToStartDuration() => DashDuration.FromRational(StartTime, Timescale);

    /// <summary>Returns the exact rational segment duration.</summary>
    public DashDuration ToDuration() => DashDuration.FromRational(Duration, Timescale);
}
