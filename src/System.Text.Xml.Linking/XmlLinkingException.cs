namespace System.Text.Xml.Linking;

/// <summary>Categorizes failures encountered during XLink parsing, traversal, fragment resolution, or external link policy checks.</summary>
public enum XmlLinkingFailureKind
{
    /// <summary>An XML link attribute or element structure is invalid.</summary>
    InvalidLink = 1,

    /// <summary>A fragment identifier or XPointer expression is malformed.</summary>
    InvalidXPointer = 2,

    /// <summary>An XPointer expression uses an unsupported scheme.</summary>
    UnsupportedXPointerScheme = 3,

    /// <summary>Duplicate identifier values were detected while indexing a document.</summary>
    DuplicateId = 4,

    /// <summary>The requested fragment identifier or XPointer target element was not found.</summary>
    TargetNotFound = 5,

    /// <summary>A cycle was detected while traversing XLink arcs.</summary>
    CycleDetected = 6,

    /// <summary>A configured depth, node, arc, or link expansion quota was exceeded.</summary>
    LimitExceeded = 7,

    /// <summary>An external link was denied by policy.</summary>
    ExternalLinkDenied = 8,

    /// <summary>The input XML document could not be parsed safely (for example, malformed XML or disallowed DTD).</summary>
    InvalidDocument = 9,
}

/// <summary>Exception thrown when XML linking, XPointer resolution, ID indexing, or policy enforcement fails.</summary>
public sealed class XmlLinkingException : Exception
{
    /// <summary>Gets the failure category.</summary>
    public XmlLinkingFailureKind FailureKind { get; }

    /// <summary>Gets the stable machine-readable diagnostic code.</summary>
    public string FailureCode { get; }

    /// <summary>Gets the URI, fragment, or label associated with the failure, or <see langword="null"/> if not applicable.</summary>
    public string? TargetUri { get; }

    /// <summary>Initializes a new <see cref="XmlLinkingException"/>.</summary>
    public XmlLinkingException(
        XmlLinkingFailureKind failureKind,
        string failureCode,
        string message,
        string? targetUri = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        FailureKind = failureKind;
        FailureCode = failureCode;
        TargetUri = targetUri;
    }

    internal static XmlLinkingException Create(
        XmlLinkingFailureKind kind,
        string code,
        string message,
        string? targetUri = null,
        Exception? innerException = null) =>
        new(kind, code, message, targetUri, innerException);
}
