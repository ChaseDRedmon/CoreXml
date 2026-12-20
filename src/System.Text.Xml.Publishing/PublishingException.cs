namespace System.Text.Xml.Publishing;

/// <summary>Categorizes publishing parsing, resolution, security, and validation failures.</summary>
public enum PublishingFailureKind
{
    /// <summary>Unspecified publishing failure.</summary>
    Unspecified = 0,

    /// <summary>Malformed XML or schema violation.</summary>
    InvalidXml = 1,

    /// <summary>A prohibited DTD or external entity declaration was encountered.</summary>
    DtdProhibited = 2,

    /// <summary>A reference path attempted traversal, backslash injection, control-character smuggling, or symlink escape.</summary>
    PathTraversal = 3,

    /// <summary>A network or prohibited URI scheme was encountered in an offline context.</summary>
    NetworkSchemeProhibited = 4,

    /// <summary>A reference cycle was detected during map, conref, conkeyref, or assembly traversal.</summary>
    CycleDetected = 5,

    /// <summary>A configured depth, count, byte, or expansion limit was exceeded.</summary>
    LimitExceeded = 6,

    /// <summary>A referenced topic, key, conref target, or resource could not be resolved.</summary>
    UnresolvedReference = 7,

    /// <summary>A duplicate header, key, resource ID, or conflicting DITAVAL rule was encountered.</summary>
    DuplicateDefinition = 8,

    /// <summary>An unsupported or malformed publishing profile or feed version was encountered.</summary>
    InvalidProfile = 9,
}

/// <summary>Structured exception raised by <c>System.Text.Xml.Publishing</c> processors.</summary>
public sealed class PublishingException : Exception
{
    /// <summary>Initializes a new instance of <see cref="PublishingException"/>.</summary>
    public PublishingException(PublishingFailureKind failureKind, string message, string? location = null, Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
        Location = location;
    }

    /// <summary>Gets the failure category.</summary>
    public PublishingFailureKind FailureKind { get; }

    /// <summary>Gets the optional URI, element path, or record reference associated with the failure.</summary>
    public string? Location { get; }
}

/// <summary>Severity level for publishing diagnostics.</summary>
public enum PublishingDiagnosticSeverity
{
    /// <summary>Validation or resolution error.</summary>
    Error = 0,

    /// <summary>Non-fatal warning.</summary>
    Warning = 1,

    /// <summary>Informational notice.</summary>
    Information = 2,
}

/// <summary>Represents a single diagnostic emitted by publishing resolvers or validators.</summary>
public sealed record PublishingDiagnostic(
    PublishingDiagnosticSeverity Severity,
    string Code,
    string Message,
    string? Location = null)
{
    /// <inheritdoc />
    public override string ToString() =>
        Location is null
            ? $"[{Severity}] {Code}: {Message}"
            : $"[{Severity}] {Code} ({Location}): {Message}";
}
