using System.Globalization;

namespace CoreXml;

/// <summary>Categorizes an <see cref="XmlProcessingException"/> failure without requiring message parsing.</summary>
public enum XmlProcessingFailureKind
{
    /// <summary>A general or unclassified XML processing failure.</summary>
    Unspecified = 0,
    /// <summary>The configured maximum element nesting depth was exceeded.</summary>
    MaxDepthExceeded = 1,
    /// <summary>The configured maximum attribute count per element was exceeded.</summary>
    MaxAttributesExceeded = 2,
    /// <summary>The configured maximum XML name length was exceeded.</summary>
    MaxNameLengthExceeded = 3,
    /// <summary>A configured document, character, or token size budget was exceeded.</summary>
    MaxSizeExceeded = 4,
    /// <summary>A Document Type Definition (DTD) declaration was encountered where DTD processing is prohibited or unsupported.</summary>
    DtdProhibited = 5,
    /// <summary>The configured maximum XML namespace declaration count per element was exceeded.</summary>
    MaxNamespaceDeclarationsExceeded = 6,
    /// <summary>An XML declaration specified an unsupported XML version (for example, XML 1.1 when parsing under XML 1.0).</summary>
    UnsupportedXmlVersion = 7,
}

/// <summary>An error reported by owned XML processing or object binding.</summary>
/// <remarks>Line and position use the originating XML operation's coordinates; zero means
/// unavailable. The source URI is distinct from <see cref="Exception.Source"/>.</remarks>
public class XmlProcessingException : Exception
{
    public XmlProcessingException(string? message, Exception? innerException = null,
        int lineNumber = 0, int linePosition = 0, string? sourceUri = null)
        : this(message, XmlProcessingFailureKind.Unspecified, innerException, lineNumber, linePosition, sourceUri)
    {
    }

    public XmlProcessingException(string? message, XmlProcessingFailureKind failureKind,
        Exception? innerException = null, int lineNumber = 0, int linePosition = 0, string? sourceUri = null)
        : base(FormatMessage(message, lineNumber, linePosition), innerException)
    {
        FailureKind = failureKind;
        LineNumber = lineNumber;
        LinePosition = linePosition;
        SourceUri = sourceUri;
        HResult = unchecked((int)0x80131940); // Existing XML processing error code.
        XmlTelemetry.RecordQuotaRejection(failureKind);
    }

    /// <summary>Gets the machine-readable category of this XML processing failure.</summary>
    public XmlProcessingFailureKind FailureKind { get; }
    public int LineNumber { get; }
    public int LinePosition { get; }
    public string? SourceUri { get; }

    private static string FormatMessage(string? message, int lineNumber, int linePosition)
    {
        message ??= "An XML error has occurred.";
        return lineNumber == 0 ? message
            : message + string.Create(CultureInfo.InvariantCulture, $" Line {lineNumber}, position {linePosition}.");
    }
}
