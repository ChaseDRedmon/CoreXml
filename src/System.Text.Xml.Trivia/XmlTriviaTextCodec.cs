using System.Buffers;
using System.Globalization;

namespace System.Text.Xml.Trivia;

internal static class XmlTriviaTextCodec
{
    private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly SearchValues<char> s_attrEscapeChars = SearchValues.Create('&', '<', '>', '"', '\'', '\r', '\n', '\t');
    private static readonly SearchValues<char> s_textEscapeChars = SearchValues.Create('&', '<', '>');
    private static readonly SearchValues<byte> s_attrDecodeTriggerBytes = SearchValues.Create([(byte)'&', (byte)'\t', (byte)'\r', (byte)'\n']);
    private static readonly SearchValues<byte> s_attrDecodeTriggerBytes11 = SearchValues.Create([(byte)'&', (byte)'\t', (byte)'\r', (byte)'\n', 0xC2, 0xE2]);
    private static readonly SearchValues<byte> s_textDecodeTriggerBytes11 = SearchValues.Create([(byte)'&', (byte)'\r', 0xC2, 0xE2]);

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

    internal static string DecodeAttributeValue(ReadOnlySpan<byte> rawUtf8, XmlVersion xmlVersion)
    {
        if (rawUtf8.IsEmpty)
        {
            return string.Empty;
        }

        // Fast path: no entities and no characters needing attribute normalization.
        SearchValues<byte> triggers = xmlVersion == XmlVersion.Xml11 ? s_attrDecodeTriggerBytes11 : s_attrDecodeTriggerBytes;
        if (rawUtf8.IndexOfAny(triggers) < 0)
        {
            return s_strictUtf8.GetString(rawUtf8);
        }

        string raw = s_strictUtf8.GetString(rawUtf8);
        return DecodeWithEntities(raw.AsSpan(), isAttribute: true, xmlVersion);
    }

    internal static string DecodeText(ReadOnlySpan<byte> rawUtf8, XmlVersion xmlVersion)
    {
        if (rawUtf8.IsEmpty)
        {
            return string.Empty;
        }

        // Fast path: no entities and no line-ending normalization needed.
        bool needsDecode = xmlVersion == XmlVersion.Xml11
            ? rawUtf8.IndexOfAny(s_textDecodeTriggerBytes11) >= 0
            : rawUtf8.IndexOfAny((byte)'&', (byte)'\r') >= 0;
        if (!needsDecode)
        {
            return s_strictUtf8.GetString(rawUtf8);
        }

        string raw = s_strictUtf8.GetString(rawUtf8);
        return DecodeWithEntities(raw.AsSpan(), isAttribute: false, xmlVersion);
    }

    private static string DecodeWithEntities(ReadOnlySpan<char> raw, bool isAttribute, XmlVersion xmlVersion)
    {
        var sb = new StringBuilder(raw.Length);
        int i = 0;
        while (i < raw.Length)
        {
            char c = raw[i];
            if (c == '\r')
            {
                if (i + 1 < raw.Length && raw[i + 1] == '\n')
                {
                    i++;
                }
                else if (xmlVersion == XmlVersion.Xml11 && i + 1 < raw.Length && raw[i + 1] == '\u0085')
                {
                    i++;
                }

                sb.Append(isAttribute ? ' ' : '\n');
                i++;
                continue;
            }

            if (isAttribute && c is '\n' or '\t')
            {
                sb.Append(' ');
                i++;
                continue;
            }

            if (xmlVersion == XmlVersion.Xml11 && c is '\u0085' or '\u2028')
            {
                sb.Append(isAttribute ? ' ' : '\n');
                i++;
                continue;
            }

            if (c == '&')
            {
                int semi = raw[(i + 1)..].IndexOf(';');
                if (semi < 0)
                {
                    throw new FormatException("Unterminated entity or character reference.");
                }

                ReadOnlySpan<char> entity = raw.Slice(i + 1, semi);
                AppendDecodedEntity(sb, entity, xmlVersion);
                i += semi + 2;
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static void AppendDecodedEntity(StringBuilder sb, ReadOnlySpan<char> entity, XmlVersion xmlVersion)
    {
        if (entity.Length > 0 && entity[0] == '#')
        {
            int codePoint;
            if (entity.Length > 2 && (entity[1] is 'x' or 'X'))
            {
                if (!int.TryParse(entity[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out codePoint))
                {
                    throw new FormatException($"Invalid hexadecimal character reference '&#{entity};'.");
                }
            }
            else if (entity.Length > 1 && int.TryParse(entity[1..], NumberStyles.None, CultureInfo.InvariantCulture, out codePoint))
            {
                // Parsed decimal.
            }
            else
            {
                throw new FormatException($"Invalid character reference '&#{entity};'.");
            }

            if (!IsValidXmlCodePoint(codePoint, xmlVersion))
            {
                throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"Invalid XML character reference code point U+{codePoint:X}."));
            }

            if (codePoint <= 0xFFFF)
            {
                sb.Append((char)codePoint);
            }
            else
            {
                Span<char> pair = stackalloc char[2];
                int written = new Rune(codePoint).EncodeToUtf16(pair);
                sb.Append(pair[..written]);
            }

            return;
        }

        if (entity is "amp")
        {
            sb.Append('&');
        }
        else if (entity is "lt")
        {
            sb.Append('<');
        }
        else if (entity is "gt")
        {
            sb.Append('>');
        }
        else if (entity is "quot")
        {
            sb.Append('"');
        }
        else if (entity is "apos")
        {
            sb.Append('\'');
        }
        else
        {
            throw new FormatException($"Unknown XML entity reference '&{entity};'.");
        }
    }

    internal static byte[] EscapeAttributeValueUtf8(string value, char quoteChar, XmlVersion xmlVersion)
    {
        ArgumentNullException.ThrowIfNull(value);
        ValidateXmlCharacters(value.AsSpan(), xmlVersion);

        ReadOnlySpan<char> span = value.AsSpan();
        bool needsXml11Check = xmlVersion == XmlVersion.Xml11 && NeedsXml11Escaping(span);
        int first = span.IndexOfAny(s_attrEscapeChars);
        if (first < 0 && !needsXml11Check)
        {
            return EncodeStrictUtf8(value);
        }

        var sb = new StringBuilder(value.Length + 16);
        int start = first < 0 ? 0 : first;
        if (needsXml11Check)
        {
            start = 0;
        }
        else if (start > 0)
        {
            sb.Append(span[..start]);
        }

        for (int i = start; i < span.Length; i++)
        {
            char c = span[i];
            switch (c)
            {
                case '&':
                    sb.Append("&amp;");
                    break;
                case '<':
                    sb.Append("&lt;");
                    break;
                case '>':
                    sb.Append("&gt;");
                    break;
                case '"' when quoteChar == '"':
                    sb.Append("&quot;");
                    break;
                case '\'' when quoteChar == '\'':
                    sb.Append("&apos;");
                    break;
                case '\r':
                    sb.Append("&#xD;");
                    break;
                case '\n':
                    sb.Append("&#xA;");
                    break;
                case '\t':
                    sb.Append("&#x9;");
                    break;
                default:
                    if (xmlVersion == XmlVersion.Xml11 && MustEscapeXml11Char(c))
                    {
                        AppendHexCharReference(sb, c);
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        return EncodeStrictUtf8(sb.ToString());
    }

    internal static byte[] EscapeElementTextUtf8(string value, XmlVersion xmlVersion)
    {
        ArgumentNullException.ThrowIfNull(value);
        ValidateXmlCharacters(value.AsSpan(), xmlVersion);

        ReadOnlySpan<char> span = value.AsSpan();
        bool needsXml11Check = xmlVersion == XmlVersion.Xml11 && NeedsXml11Escaping(span);
        int first = span.IndexOfAny(s_textEscapeChars);
        if (first < 0 && !needsXml11Check)
        {
            return EncodeStrictUtf8(value);
        }

        var sb = new StringBuilder(value.Length + 16);
        int start = needsXml11Check ? 0 : first;
        if (start > 0)
        {
            sb.Append(span[..start]);
        }

        for (int i = start; i < span.Length; i++)
        {
            char c = span[i];
            switch (c)
            {
                case '&':
                    sb.Append("&amp;");
                    break;
                case '<':
                    sb.Append("&lt;");
                    break;
                case '>':
                    sb.Append("&gt;");
                    break;
                default:
                    if (xmlVersion == XmlVersion.Xml11 && MustEscapeXml11Char(c))
                    {
                        AppendHexCharReference(sb, c);
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        return EncodeStrictUtf8(sb.ToString());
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

    private static void AppendHexCharReference(StringBuilder sb, char c) =>
        sb.Append(CultureInfo.InvariantCulture, $"&#x{(int)c:X};");

    internal static void ValidateXmlCharacters(ReadOnlySpan<char> text, XmlVersion xmlVersion)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    throw new FormatException("Input contains an unpaired UTF-16 high surrogate.");
                }

                i++;
                continue;
            }

            if (char.IsLowSurrogate(c))
            {
                throw new FormatException("Input contains an unpaired UTF-16 low surrogate.");
            }

            if (!IsValidXmlCodePoint(c, xmlVersion))
            {
                throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"Input contains invalid XML character U+{(int)c:X4}."));
            }
        }
    }

    private static bool IsValidXmlCodePoint(int codePoint, XmlVersion xmlVersion)
    {
        if (codePoint is 0x9 or 0xA or 0xD)
        {
            return true;
        }

        if (xmlVersion == XmlVersion.Xml11)
        {
            return codePoint is (>= 0x1 and <= 0xD7FF) or (>= 0xE000 and <= 0xFFFD) or (>= 0x10000 and <= 0x10FFFF);
        }

        return codePoint is (>= 0x20 and <= 0xD7FF) or (>= 0xE000 and <= 0xFFFD) or (>= 0x10000 and <= 0x10FFFF);
    }

    internal static (string Prefix, string LocalName) SplitQName(string name)
    {
        int colon = name.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? (string.Empty, name) : (name[..colon], name[(colon + 1)..]);
    }
}
