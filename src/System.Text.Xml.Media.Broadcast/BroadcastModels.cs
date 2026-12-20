namespace System.Text.Xml.Media.Broadcast;

/// <summary>Resource limits for EBUCore, BXF, and SCTE 224 streaming XML codecs.</summary>
public sealed record BroadcastOptions
{
    /// <summary>Shared default options.</summary>
    public static BroadcastOptions Default { get; } = new();

    /// <summary>Maximum UTF-8 XML input size in bytes. Defaults to 16 MiB.</summary>
    public int MaxDocumentBytes { get; init; } = 16 * 1024 * 1024;

    /// <summary>Maximum XML nesting depth. Defaults to 64.</summary>
    public int MaxDepth { get; init; } = 64;

    /// <summary>Maximum collection items (events, media points, titles, etc.). Defaults to 50,000.</summary>
    public int MaxItems { get; init; } = 50_000;

    /// <summary>Maximum attributes per element. Defaults to 128.</summary>
    public int MaxAttributesPerElement { get; init; } = 128;
}

/// <summary>Exception thrown when a broadcast XML document is malformed or exceeds limits.</summary>
public sealed class BroadcastException : FormatException
{
    /// <summary>Gets the stable diagnostic error code.</summary>
    public string ErrorCode { get; }

    /// <summary>Initializes a new <see cref="BroadcastException"/>.</summary>
    public BroadcastException(string errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ErrorCode = errorCode;
    }
}

/// <summary>Localized text entry in EBUCore metadata.</summary>
public sealed record EbuCoreText(string Value, string? Language = null, string? TypeLabel = null);

/// <summary>Identifier entry in EBUCore metadata.</summary>
public sealed record EbuCoreIdentifier(string Value, string? TypeLabel = null, string? FormatLabel = null);

/// <summary>Creator/contributor entity in EBUCore metadata.</summary>
public sealed record EbuCoreEntity(string Name, string? Role = null, string? Organisation = null);

/// <summary>Technical format description in EBUCore metadata.</summary>
public sealed record EbuCoreFormat(
    string? FormatId = null,
    string? Duration = null,
    string? MimeType = null,
    int? VideoWidth = null,
    int? VideoHeight = null,
    string? VideoFrameRate = null,
    string? VideoCodec = null,
    int? AudioChannels = null,
    int? AudioSampleRate = null,
    string? AudioCodec = null);

/// <summary>EBUCore v1.10 <c>coreMetadata</c> container.</summary>
public sealed class EbuCoreMetadata
{
    /// <summary>Gets or sets title entries.</summary>
    public IList<EbuCoreText> Titles { get; set; } = [];

    /// <summary>Gets or sets description entries.</summary>
    public IList<EbuCoreText> Descriptions { get; set; } = [];

    /// <summary>Gets or sets identifier entries.</summary>
    public IList<EbuCoreIdentifier> Identifiers { get; set; } = [];

    /// <summary>Gets or sets creator entities.</summary>
    public IList<EbuCoreEntity> Creators { get; set; } = [];

    /// <summary>Gets or sets format descriptions.</summary>
    public IList<EbuCoreFormat> Formats { get; set; } = [];

    /// <summary>Gets or sets language tags.</summary>
    public IList<string> Languages { get; set; } = [];

    /// <summary>Gets or sets rights statements.</summary>
    public IList<string> Rights { get; set; } = [];

    /// <summary>Gets or sets creation date text.</summary>
    public string? DateCreated { get; set; }
}

/// <summary>EBUCore v1.10 root document (<c>ebuCoreMain</c>).</summary>
public sealed class EbuCoreDocument
{
    /// <summary>EBUCore v1.10 namespace URI.</summary>
    public const string DefaultNamespace = "urn:ebu:metadata-schema:ebucore";

    /// <summary>Gets or sets the namespace URI.</summary>
    public string NamespaceUri { get; set; } = DefaultNamespace;

    /// <summary>Gets or sets the optional <c>version</c> attribute.</summary>
    public string? Version { get; set; } = "1.10";

    /// <summary>Gets or sets the optional <c>xml:lang</c> attribute.</summary>
    public string? Language { get; set; }

    /// <summary>Gets or sets the <c>coreMetadata</c> payload.</summary>
    public EbuCoreMetadata CoreMetadata { get; set; } = new();
}

/// <summary>BXF scheduled playlist event.</summary>
public sealed record BxfScheduledEvent(
    string EventId,
    string EventType,
    string Title,
    string? HouseNumber = null,
    string? StartMode = null,
    string? StartTime = null,
    string? Duration = null);

/// <summary>BXF linear schedule container.</summary>
public sealed class BxfSchedule
{
    /// <summary>Gets or sets the schedule identifier.</summary>
    public string? ScheduleId { get; set; }

    /// <summary>Gets or sets the channel name.</summary>
    public string? ChannelName { get; set; }

    /// <summary>Gets or sets schedule start date.</summary>
    public string? StartDate { get; set; }

    /// <summary>Gets or sets schedule end date.</summary>
    public string? EndDate { get; set; }

    /// <summary>Gets or sets scheduled events.</summary>
    public IList<BxfScheduledEvent> Events { get; set; } = [];
}

/// <summary>BXF as-run playback log event.</summary>
public sealed record BxfAsRunEvent(
    string EventId,
    string Title,
    string Status,
    string? HouseNumber = null,
    string? ActualStartTime = null,
    string? ActualDuration = null,
    string? ChannelName = null);

/// <summary>SMPTE ST 2021-4 BXF root message (<c>BxfMessage</c>).</summary>
public sealed class BxfMessage
{
    /// <summary>BXF namespace URI.</summary>
    public const string DefaultNamespace = "http://smpte-ra.org/schemas/2021/2008/BXF";

    /// <summary>Gets or sets the message namespace URI.</summary>
    public string NamespaceUri { get; set; } = DefaultNamespace;

    /// <summary>Gets or sets the message identifier.</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets <c>messageType</c>.</summary>
    public string MessageType { get; set; } = "Information";

    /// <summary>Gets or sets the message timestamp.</summary>
    public DateTimeOffset? DateTime { get; set; }

    /// <summary>Gets or sets the origin identifier.</summary>
    public string? Origin { get; set; }

    /// <summary>Gets or sets the destination identifier.</summary>
    public string? Destination { get; set; }

    /// <summary>Gets or sets the user name.</summary>
    public string? UserName { get; set; }

    /// <summary>Gets or sets the optional schedule payload.</summary>
    public BxfSchedule? Schedule { get; set; }

    /// <summary>Gets or sets as-run events.</summary>
    public IList<BxfAsRunEvent> AsRunEvents { get; set; } = [];
}

/// <summary>SCTE 224 <c>MatchSignal</c> descriptor.</summary>
public sealed record Scte224MatchSignal(
    string Match,
    IReadOnlyList<string> Assertions,
    string? Schema = null);

/// <summary>SCTE 224 <c>MediaPoint</c> signaling window.</summary>
public sealed class Scte224MediaPoint
{
    /// <summary>Gets or sets the MediaPoint identifier.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets <c>effective</c> timestamp.</summary>
    public DateTimeOffset? Effective { get; set; }

    /// <summary>Gets or sets <c>expires</c> timestamp.</summary>
    public DateTimeOffset? Expires { get; set; }

    /// <summary>Gets or sets <c>matchTime</c> timestamp.</summary>
    public DateTimeOffset? MatchTime { get; set; }

    /// <summary>Gets or sets the source URI.</summary>
    public string? Source { get; set; }

    /// <summary>Gets or sets the optional ordering integer.</summary>
    public int? Order { get; set; }

    /// <summary>Gets or sets the optional <c>MatchSignal</c>.</summary>
    public Scte224MatchSignal? MatchSignal { get; set; }

    /// <summary>Gets or sets referenced policy identifiers.</summary>
    public IList<string> ApplyPolicies { get; set; } = [];

    /// <summary>Gets or sets alternate identifiers.</summary>
    public IList<string> AltIds { get; set; } = [];
}

/// <summary>SCTE 224 <c>Audience</c> match entry.</summary>
public sealed record Scte224AudienceEntry(string Type, string Value);

/// <summary>SCTE 224 <c>Audience</c> target definition.</summary>
public sealed class Scte224Audience
{
    /// <summary>Gets or sets the Audience identifier.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets the audience match entries.</summary>
    public IList<Scte224AudienceEntry> Entries { get; set; } = [];
}

/// <summary>SCTE 224 <c>ViewingPolicy</c> directive.</summary>
public sealed record Scte224ViewingPolicy(string AudienceRef, string Action, string? Content = null);

/// <summary>SCTE 224 <c>Policy</c> container.</summary>
public sealed class Scte224Policy
{
    /// <summary>Gets or sets the Policy identifier.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets viewing policy rules.</summary>
    public IList<Scte224ViewingPolicy> ViewingPolicies { get; set; } = [];
}

/// <summary>SCTE 224 (ESNI) root <c>Media</c> document.</summary>
public sealed class Scte224Media
{
    /// <summary>SCTE 224 HTTPS namespace URI.</summary>
    public const string DefaultNamespace = "https://www.scte.org/schemas/224";

    /// <summary>Gets or sets the namespace URI.</summary>
    public string NamespaceUri { get; set; } = DefaultNamespace;

    /// <summary>Gets or sets the Media identifier.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets <c>lastUpdated</c>.</summary>
    public DateTimeOffset? LastUpdated { get; set; }

    /// <summary>Gets or sets <c>MediaPoint</c> entries.</summary>
    public IList<Scte224MediaPoint> MediaPoints { get; set; } = [];

    /// <summary>Gets or sets <c>Audience</c> entries.</summary>
    public IList<Scte224Audience> Audiences { get; set; } = [];

    /// <summary>Gets or sets <c>Policy</c> entries.</summary>
    public IList<Scte224Policy> Policies { get; set; } = [];
}
