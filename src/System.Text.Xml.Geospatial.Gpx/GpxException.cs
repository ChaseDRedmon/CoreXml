namespace System.Text.Xml.Geospatial.Gpx;

/// <summary>Categorizes failures raised while reading, validating, or writing GPX 1.1 documents.</summary>
public enum GpxFailureKind
{
    /// <summary>Malformed XML or DTD/XXE construct rejected fail-closed.</summary>
    InvalidXml = 1,

    /// <summary>Missing required GPX element or attribute, or invalid root namespace/version.</summary>
    InvalidStructure = 2,

    /// <summary>Latitude, longitude, or elevation failed finiteness or range validation.</summary>
    InvalidCoordinate = 3,

    /// <summary>Invalid timestamp, numeric attribute, or lexical value.</summary>
    InvalidValue = 4,

    /// <summary>Configured resource limit (depth, points, extensions, or document bytes) was exceeded.</summary>
    LimitExceeded = 5,
}

/// <summary>Exception raised when a GPX 1.1 document violates XML safety, structure, coordinate bounds, or resource limits.</summary>
public sealed class GpxException : Exception
{
    /// <summary>Initializes a new instance of <see cref="GpxException"/>.</summary>
    public GpxException(GpxFailureKind failureKind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
    }

    /// <summary>Gets the failure category.</summary>
    public GpxFailureKind FailureKind { get; }
}
