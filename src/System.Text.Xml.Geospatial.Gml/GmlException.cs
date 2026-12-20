namespace System.Text.Xml.Geospatial.Gml;

/// <summary>Categorizes failures raised while parsing GML coordinates, resolving references, or binding CityGML/OWS payloads.</summary>
public enum GmlFailureKind
{
    /// <summary>Malformed XML or DTD/XXE construct rejected fail-closed.</summary>
    InvalidXml = 1,

    /// <summary>Invalid GML structure or missing required element/attribute.</summary>
    InvalidStructure = 2,

    /// <summary>Invalid coordinate token, non-finite value, or <c>srsDimension</c>/<c>count</c> mismatch.</summary>
    InvalidCoordinate = 3,

    /// <summary>Duplicate <c>gml:id</c> detected in document.</summary>
    DuplicateId = 4,

    /// <summary>Reference cycle detected while traversing <c>xlink:href</c> links.</summary>
    CycleDetected = 5,

    /// <summary>Missing <c>#gml:id</c> target or disallowed external reference.</summary>
    ReferenceResolutionFailed = 6,

    /// <summary>Configured coordinate, token, depth, or graph traversal limit was exceeded.</summary>
    LimitExceeded = 7,
}

/// <summary>Exception raised when GML coordinate streaming, SRS validation, or reference traversal fails.</summary>
public sealed class GmlException : Exception
{
    /// <summary>Initializes a new instance of <see cref="GmlException"/>.</summary>
    public GmlException(GmlFailureKind failureKind, string message, string? target = null, Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
        Target = target;
    }

    /// <summary>Gets the failure category.</summary>
    public GmlFailureKind FailureKind { get; }

    /// <summary>Gets the offending reference URI, <c>gml:id</c>, or element name when applicable.</summary>
    public string? Target { get; }
}
