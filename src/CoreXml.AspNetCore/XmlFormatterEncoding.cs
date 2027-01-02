using System.Text;
namespace CoreXml.AspNetCore;

// MVC selects an output encoding and writes its WebName to Content-Type.
// UnicodeEncoding normally maps little-endian data to the generic UTF-16 label.
internal sealed class XmlFormatterEncoding(bool bigEndian) : UnicodeEncoding(bigEndian, false, true)
{
    internal static readonly XmlFormatterEncoding Little = new(false);
    internal static readonly XmlFormatterEncoding Big = new(true);
    internal static readonly Encoding Generic = new UnicodeEncoding(false, true, true);
    internal static readonly Encoding GenericBig = new UnicodeEncoding(true, true, true);

    public override string WebName => CodePage == 1201 ? "utf-16be" : "utf-16le";

    internal static bool TryGetCharset(string? contentType, out ReadOnlySpan<char> charset) =>
        XmlEncoding.TryExtractContentTypeCharset(contentType.AsSpan(), out charset);

    internal static bool HasCharset(string? contentType, string charset) =>
        TryGetCharset(contentType, out ReadOnlySpan<char> cs) &&
        cs.Equals(charset, StringComparison.OrdinalIgnoreCase);

    internal static bool IsExplicit(string? contentType) =>
        TryGetCharset(contentType, out ReadOnlySpan<char> cs) &&
        (cs.Equals("utf-16le", StringComparison.OrdinalIgnoreCase) ||
         cs.Equals("utf-16be", StringComparison.OrdinalIgnoreCase));
}
