using System.Buffers;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Trivia;

internal static class XmlTriviaTextCodec
{
    private static readonly Encoding s_strictUtf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8);

    private static readonly SearchValues<char> s_attrEscapeChars = SearchValues.Create('&', '<', '>', '"', '\'', '\r', '\n', '\t');
    private static readonly SearchValues<char> s_textEscapeChars = SearchValues.Create('&', '<', '>', '\r');

    internal static string DecodeStrictUtf8(ReadOnlySpan<byte> utf8) =>
        utf8.IsEmpty ? string.Empty : s_strictUtf8.GetString(utf8);

    internal static byte[] EncodeStrictUtf8(string text)
    {
        try
        {
            return s_strictUtf8.GetBytes(text);
        }
        catch (EncoderFallbackException ex)
        {
            throw new FormatException("Input contains invalid UTF-16 surrogate sequences.", ex);
        }
    }

    internal static string DecodeAttributeValue(ReadOnlySpan<byte> rawUtf8, XmlVersion xmlVersion) =>
        Utf8XmlReader.UnescapeToString(rawUtf8, XmlTokenType.Attribute, xmlVersion);

    internal static string DecodeText(ReadOnlySpan<byte> rawUtf8, XmlVersion xmlVersion) =>
        Utf8XmlReader.UnescapeToString(rawUtf8, XmlTokenType.Text, xmlVersion);

    internal static void WriteEscapedAttributeValueUtf8(string value, char quoteChar, XmlVersion xmlVersion, ref PatchArena arena, out int written)
    {
        ArgumentNullException.ThrowIfNull(value);
        ValidateXmlCharacters(value.AsSpan(), xmlVersion);

        ReadOnlySpan<char> span = value.AsSpan();
        bool needsXml11Check = xmlVersion == XmlVersion.Xml11 && NeedsXml11Escaping(span);
        int first = span.IndexOfAny(s_attrEscapeChars);
        if (first < 0 && !needsXml11Check)
        {
            written = arena.WriteUtf8(span);
            return;
        }

        int start = needsXml11Check ? 0 : first;
        written = 0;
        if (start > 0)
        {
            written += arena.WriteUtf8(span[..start]);
        }

        for (int i = start; i < span.Length; i++)
        {
            char c = span[i];
            switch (c)
            {
                case '&':
                    written += arena.WriteBytes("&amp;"u8);
                    break;
                case '<':
                    written += arena.WriteBytes("&lt;"u8);
                    break;
                case '>':
                    written += arena.WriteBytes("&gt;"u8);
                    break;
                case '"' when quoteChar == '"':
                    written += arena.WriteBytes("&quot;"u8);
                    break;
                case '\'' when quoteChar == '\'':
                    written += arena.WriteBytes("&apos;"u8);
                    break;
                case '\r':
                    written += arena.WriteBytes("&#xD;"u8);
                    break;
                case '\n':
                    written += arena.WriteBytes("&#xA;"u8);
                    break;
                case '\t':
                    written += arena.WriteBytes("&#x9;"u8);
                    break;
                default:
                    if (xmlVersion == XmlVersion.Xml11 && MustEscapeXml11Char(c))
                    {
                        written += WriteHexCharReference(ref arena, c);
                    }
                    else if (char.IsHighSurrogate(c))
                    {
                        written += arena.WriteUtf8(span.Slice(i, 2));
                        i++;
                    }
                    else
                    {
                        written += arena.WriteUtf8(span.Slice(i, 1));
                    }

                    break;
            }
        }
    }

    internal static void WriteEscapedElementTextUtf8(string value, XmlVersion xmlVersion, ref PatchArena arena, out int written)
    {
        ArgumentNullException.ThrowIfNull(value);
        ValidateXmlCharacters(value.AsSpan(), xmlVersion);

        ReadOnlySpan<char> span = value.AsSpan();
        bool needsXml11Check = xmlVersion == XmlVersion.Xml11 && NeedsXml11Escaping(span);
        int first = span.IndexOfAny(s_textEscapeChars);
        if (first < 0 && !needsXml11Check)
        {
            written = arena.WriteUtf8(span);
            return;
        }

        int start = needsXml11Check ? 0 : first;
        written = 0;
        if (start > 0)
        {
            written += arena.WriteUtf8(span[..start]);
        }

        for (int i = start; i < span.Length; i++)
        {
            char c = span[i];
            switch (c)
            {
                case '&':
                    written += arena.WriteBytes("&amp;"u8);
                    break;
                case '<':
                    written += arena.WriteBytes("&lt;"u8);
                    break;
                case '>':
                    written += arena.WriteBytes("&gt;"u8);
                    break;
                case '\r':
                    written += arena.WriteBytes("&#xD;"u8);
                    break;
                default:
                    if (xmlVersion == XmlVersion.Xml11 && MustEscapeXml11Char(c))
                    {
                        written += WriteHexCharReference(ref arena, c);
                    }
                    else if (char.IsHighSurrogate(c))
                    {
                        written += arena.WriteUtf8(span.Slice(i, 2));
                        i++;
                    }
                    else
                    {
                        written += arena.WriteUtf8(span.Slice(i, 1));
                    }

                    break;
            }
        }
    }

    private static int WriteHexCharReference(ref PatchArena arena, char c)
    {
        StackBuffer8<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan(); // Max: "&#xFFFF;" = 8 bytes
        buf[0] = (byte)'&';
        buf[1] = (byte)'#';
        buf[2] = (byte)'x';
        int pos = 3;
        int val = c;
        StackBuffer4<byte> digitsStorage = default;
        Span<byte> digits = digitsStorage.AsSpan();
        int digitCount = 0;
        do
        {
            int d = val & 0xF;
            digits[digitCount++] = (byte)(d < 10 ? '0' + d : 'A' + (d - 10));
            val >>= 4;
        }
        while (val != 0);

        for (int i = digitCount - 1; i >= 0; i--)
        {
            buf[pos++] = digits[i];
        }

        buf[pos++] = (byte)';';
        return arena.WriteBytes(buf[..pos]);
    }

    internal static int EncodeStrictUtf8Length(ReadOnlySpan<char> text)
    {
        try
        {
            return s_strictUtf8.GetByteCount(text);
        }
        catch (EncoderFallbackException ex)
        {
            throw new FormatException("Input contains invalid UTF-16 surrogate sequences.", ex);
        }
    }

    internal static int EncodeStrictUtf8Into(ReadOnlySpan<char> text, Span<byte> destination)
    {
        try
        {
            return s_strictUtf8.GetBytes(text, destination);
        }
        catch (EncoderFallbackException ex)
        {
            throw new FormatException("Input contains invalid UTF-16 surrogate sequences.", ex);
        }
    }

    private static bool NeedsXml11Escaping(ReadOnlySpan<char> text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (MustEscapeXml11Char(text[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MustEscapeXml11Char(char c) =>
        c is (>= '\u0001' and <= '\u0008')
            or (>= '\u000B' and <= '\u000C')
            or (>= '\u000E' and <= '\u001F')
            or (>= '\u007F' and <= '\u009F')
            or '\u2028';

    internal static void ValidateXmlCharacters(ReadOnlySpan<char> text, XmlVersion xmlVersion)
    {
        if (!XmlName.IsValidXmlChars(text, xmlVersion))
        {
            throw new FormatException($"Input contains an invalid {(xmlVersion == XmlVersion.Xml11 ? "XML 1.1" : "XML 1.0")} character or unpaired UTF-16 surrogate.");
        }
    }

    internal static (string Prefix, string LocalName) SplitQName(string name)
    {
        int colon = name.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? (string.Empty, name) : (name[..colon], name[(colon + 1)..]);
    }
}
