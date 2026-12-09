using System.Globalization;

namespace System.Text.Xml;

/// <summary>An error reported by owned XML processing or object binding.</summary>
/// <remarks>Line and position use the originating XML operation's coordinates; zero means
/// unavailable. The source URI is distinct from <see cref="Exception.Source"/>.</remarks>
public class XmlProcessingException : Exception
{
    public XmlProcessingException(string? message, Exception? innerException = null,
        int lineNumber = 0, int linePosition = 0, string? sourceUri = null)
        : base(FormatMessage(message, lineNumber, linePosition), innerException)
    {
        LineNumber = lineNumber;
        LinePosition = linePosition;
        SourceUri = sourceUri;
        HResult = unchecked((int)0x80131940); // Existing XML processing error code.
    }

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
