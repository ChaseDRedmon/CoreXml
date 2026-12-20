namespace System.Text.Xml.Geospatial.Kml;

/// <summary>Categorizes failures raised while reading, validating, or writing KML/KMZ content.</summary>
public enum KmlFailureKind
{
    /// <summary>Malformed XML or DTD/XXE construct rejected fail-closed.</summary>
    InvalidXml = 1,

    /// <summary>Invalid KML structure, namespace, or missing required element.</summary>
    InvalidStructure = 2,

    /// <summary>Invalid or out-of-range coordinate tuple.</summary>
    InvalidCoordinate = 3,

    /// <summary>External or disallowed <c>&lt;NetworkLink&gt;</c> URI blocked by <see cref="KmlLinkPolicy"/>.</summary>
    NetworkLinkDenied = 4,

    /// <summary>Invalid or missing <c>doc.kml</c> entry or hardened KMZ archive violation.</summary>
    InvalidArchive = 5,

    /// <summary>Configured resource limit was exceeded.</summary>
    LimitExceeded = 6,
}

/// <summary>Exception raised when KML/KMZ parsing, link policy evaluation, or archive extraction fails.</summary>
public sealed class KmlException : Exception
{
    /// <summary>Initializes a new instance of <see cref="KmlException"/>.</summary>
    public KmlException(KmlFailureKind failureKind, string message, string? uri = null, Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
        Uri = uri;
    }

    /// <summary>Gets the failure category.</summary>
    public KmlFailureKind FailureKind { get; }

    /// <summary>Gets the offending URI or archive entry path when applicable.</summary>
    public string? Uri { get; }
}
