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

    internal static bool TryGetCharset(string? contentType, out ReadOnlySpan<char> charset)
    {
        charset = default;
        if (string.IsNullOrEmpty(contentType))
            return false;

        ReadOnlySpan<char> span = contentType.AsSpan();
        int semi = span.IndexOf(';');
        if (semi < 0)
            return false;

        span = span[(semi + 1)..];
        while (!span.IsEmpty)
        {
            int next = IndexOfUnquotedSemicolon(span);
            ReadOnlySpan<char> part = next < 0 ? span : span[..next];
            span = next < 0 ? default : span[(next + 1)..];

            part = part.Trim();
            if (part.Length >= 8 && part[..7].Equals("charset", StringComparison.OrdinalIgnoreCase))
            {
                ReadOnlySpan<char> rest = part[7..].TrimStart();
                if (!rest.IsEmpty && rest[0] == '=')
                {
                    ReadOnlySpan<char> val = rest[1..].Trim();
                    if (val.Length >= 2 && val[0] == '"' && val[^1] == '"')
                        val = val[1..^1].Trim();
                    if (!val.IsEmpty)
                    {
                        charset = val;
                        return true;
                    }
                    return false;
                }
            }
        }

        return false;
    }

    private static int IndexOfUnquotedSemicolon(ReadOnlySpan<char> span)
    {
        bool inQuotes = false;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (inQuotes && c == '\\' && i + 1 < span.Length)
            {
                i++;
                continue;
            }
            if (c == '"')
                inQuotes = !inQuotes;
            else if (!inQuotes && c == ';')
                return i;
        }
        return -1;
    }

    internal static bool HasCharset(string? contentType, string charset) =>
        TryGetCharset(contentType, out ReadOnlySpan<char> cs) &&
        cs.Equals(charset, StringComparison.OrdinalIgnoreCase);

    internal static bool IsExplicit(string? contentType) =>
        TryGetCharset(contentType, out ReadOnlySpan<char> cs) &&
        (cs.Equals("utf-16le", StringComparison.OrdinalIgnoreCase) ||
         cs.Equals("utf-16be", StringComparison.OrdinalIgnoreCase));
}
