using System.Buffers;
using System.Text;
using System.Text.Xml.Internal;

namespace System.Text.Xml;

/// <summary>
/// XML 1.0 name validation helpers supporting both Fourth and Fifth Edition productions.
/// </summary>
public static class XmlName
{
    private static readonly SearchValues<char> s_asciiNameChars =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._:");
    private static readonly SearchValues<byte> s_asciiNameBytes =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._:"u8);
    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="name"/> is a valid XML NCName (non-colonized name)
    /// under the specified XML 1.0 <paramref name="edition"/> (Fifth Edition by default).
    /// </summary>
    public static bool IsValidNCName(ReadOnlySpan<char> name, Xml10Edition edition = Xml10Edition.Fifth) =>
        edition switch
        {
            Xml10Edition.Fifth => XmlNameCharacters.IsNCName(name, fourthEdition: false),
            Xml10Edition.Fourth => XmlNameCharacters.IsNCName(name, fourthEdition: true),
            _ => throw new ArgumentOutOfRangeException(nameof(edition)),
        };

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="name"/> is a non-null, valid XML NCName
    /// under the specified XML 1.0 <paramref name="edition"/> (Fifth Edition by default).
    /// </summary>
    public static bool IsValidNCName(string? name, Xml10Edition edition = Xml10Edition.Fifth)
    {
        if (edition is not (Xml10Edition.Fifth or Xml10Edition.Fourth))
            throw new ArgumentOutOfRangeException(nameof(edition));
        return name is not null && IsValidNCName(name.AsSpan(), edition);
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="utf8Name"/> is a valid UTF-8 XML NCName
    /// under the specified XML 1.0 <paramref name="edition"/> (Fifth Edition by default).
    /// </summary>
    public static bool IsValidNCName(ReadOnlySpan<byte> utf8Name, Xml10Edition edition = Xml10Edition.Fifth) =>
        edition switch
        {
            Xml10Edition.Fifth => XmlNameCharacters.IsUtf8NCName(utf8Name, fourthEdition: false),
            Xml10Edition.Fourth => XmlNameCharacters.IsUtf8NCName(utf8Name, fourthEdition: true),
            _ => throw new ArgumentOutOfRangeException(nameof(edition)),
        };

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="name"/> is a valid XML Name (colons permitted)
    /// under the specified XML 1.0 <paramref name="edition"/> (Fifth Edition by default).
    /// </summary>
    public static bool IsValidName(ReadOnlySpan<char> name, Xml10Edition edition = Xml10Edition.Fifth)
    {
        bool fourth = ValidateEdition(edition);
        if (name.IsEmpty)
            return false;

        int offset;
        if (name[0] < 128)
        {
            if (!XmlNameCharacters.IsAsciiStartByte((byte)name[0]))
                return false;
            offset = 1;
        }
        else
        {
            if (Rune.DecodeFromUtf16(name, out Rune first, out int consumed) != OperationStatus.Done ||
                !XmlNameCharacters.IsStart(first.Value, fourth))
                return false;
            offset = consumed;
        }

        if (offset < name.Length)
        {
            int bad = name[offset..].IndexOfAnyExcept(s_asciiNameChars);
            if (bad < 0)
                return true;
            offset += bad;
        }

        while (offset < name.Length)
        {
            if (Rune.DecodeFromUtf16(name[offset..], out Rune next, out int c) != OperationStatus.Done ||
                !XmlNameCharacters.IsCharacter(next.Value, fourth))
                return false;
            offset += c;
        }
        return true;
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="utf8Name"/> is a valid UTF-8 XML Name (colons permitted)
    /// under the specified XML 1.0 <paramref name="edition"/> (Fifth Edition by default) and XML <paramref name="version"/>
    /// (XML 1.0 by default).
    /// </summary>
    /// <remarks>
    /// Rejects empty spans, invalid, truncated, overlong, or surrogate UTF-8 sequences, and disallowed start or
    /// continuation characters. XML 1.1 (Second Edition) and XML 1.0 Fifth Edition share identical
    /// <c>NameStartChar</c> and <c>NameChar</c> productions; combining <see cref="Xml10Edition.Fourth"/> with
    /// <see cref="XmlVersion.Xml11"/> throws <see cref="ArgumentException"/>.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="edition"/> or <paramref name="version"/> is not a defined enum value.</exception>
    /// <exception cref="ArgumentException"><paramref name="edition"/> is <see cref="Xml10Edition.Fourth"/> while <paramref name="version"/> is <see cref="XmlVersion.Xml11"/>.</exception>
    public static bool IsValidName(
        ReadOnlySpan<byte> utf8Name,
        Xml10Edition edition = Xml10Edition.Fifth,
        XmlVersion version = XmlVersion.Xml10)
    {
        bool fourth = ValidateEdition(edition);
        bool xml11 = version switch
        {
            XmlVersion.Xml10 => false,
            XmlVersion.Xml11 => true,
            _ => throw new ArgumentOutOfRangeException(nameof(version)),
        };
        if (fourth && xml11)
            throw new ArgumentException("XML 1.1 cannot be combined with XML 1.0 Fourth Edition.", nameof(edition));

        if (utf8Name.IsEmpty)
            return false;

        int offset;
        byte firstByte = utf8Name[0];
        if (firstByte < 128)
        {
            if (!XmlNameCharacters.IsAsciiStartByte(firstByte))
                return false;
            offset = 1;
        }
        else
        {
            if (Rune.DecodeFromUtf8(utf8Name, out Rune first, out int consumed) != OperationStatus.Done ||
                !XmlNameCharacters.IsStart(first.Value, fourth))
                return false;
            offset = consumed;
        }

        if (offset < utf8Name.Length)
        {
            int bad = utf8Name[offset..].IndexOfAnyExcept(s_asciiNameBytes);
            if (bad < 0)
                return true;
            offset += bad;
        }

        while (offset < utf8Name.Length)
        {
            byte b = utf8Name[offset];
            if (b < 128)
            {
                if (!XmlNameCharacters.IsAsciiCharacterByte(b))
                    return false;
                offset++;
            }
            else
            {
                if (Rune.DecodeFromUtf8(utf8Name[offset..], out Rune next, out int c) != OperationStatus.Done ||
                    !XmlNameCharacters.IsCharacter(next.Value, fourth))
                    return false;
                offset += c;
            }
        }
        return true;
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="token"/> is a valid XML NMTOKEN
    /// under the specified XML 1.0 <paramref name="edition"/> (Fifth Edition by default).
    /// </summary>
    public static bool IsValidNmToken(ReadOnlySpan<char> token, Xml10Edition edition = Xml10Edition.Fifth)
    {
        bool fourth = ValidateEdition(edition);
        if (token.IsEmpty)
            return false;

        int offset = token.IndexOfAnyExcept(s_asciiNameChars);
        if (offset < 0)
            return true;

        while (offset < token.Length)
        {
            if (Rune.DecodeFromUtf16(token[offset..], out Rune next, out int c) != OperationStatus.Done ||
                !XmlNameCharacters.IsCharacter(next.Value, fourth))
                return false;
            offset += c;
        }
        return true;
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="rune"/> is a valid XML NameStartChar
    /// under the specified XML 1.0 <paramref name="edition"/> (Fifth Edition by default).
    /// </summary>
    public static bool IsNameStartChar(Rune rune, Xml10Edition edition = Xml10Edition.Fifth) =>
        XmlNameCharacters.IsStart(rune.Value, ValidateEdition(edition));

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="rune"/> is a valid XML NameChar
    /// under the specified XML 1.0 <paramref name="edition"/> (Fifth Edition by default).
    /// </summary>
    public static bool IsNameChar(Rune rune, Xml10Edition edition = Xml10Edition.Fifth) =>
        XmlNameCharacters.IsCharacter(rune.Value, ValidateEdition(edition));

    /// <summary>
    /// Returns <see langword="true"/> if every character in <paramref name="value"/> is a valid XML
    /// <c>Char</c> production (rejecting lone surrogates, disallowed C0 controls, and <c>U+FFFE</c>/<c>U+FFFF</c>)
    /// under the specified <paramref name="version"/> (XML 1.0 by default).
    /// </summary>
    public static bool IsValidXmlChars(ReadOnlySpan<char> value, XmlVersion version = XmlVersion.Xml10)
    {
        bool xml11 = version switch
        {
            XmlVersion.Xml10 => false,
            XmlVersion.Xml11 => true,
            _ => throw new ArgumentOutOfRangeException(nameof(version)),
        };

        if (value.IsEmpty)
            return true;

        if (!xml11)
            return Utf8XmlPrimitives.HasOnlyValidXmlChars(value);

        int offset = value.IndexOfAnyExceptInRange('\x0001', '\uD7FF');
        if (offset < 0)
            return true;

        while (offset < value.Length)
        {
            if (Rune.DecodeFromUtf16(value[offset..], out Rune rune, out int consumed) != OperationStatus.Done)
                return false;

            int scalar = rune.Value;
            if (scalar is not ((>= 0x1 and <= 0xD7FF) or (>= 0xE000 and <= 0xFFFD) or (>= 0x10000 and <= 0x10FFFF)))
                return false;

            offset += consumed;
            if (value.Length - offset >= 16)
            {
                int next = value[offset..].IndexOfAnyExceptInRange('\x0001', '\uD7FF');
                if (next < 0)
                    return true;
                offset += next;
            }
        }

        return true;
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="value"/> is non-null and every character is a valid XML
    /// <c>Char</c> production under the specified <paramref name="version"/> (XML 1.0 by default).
    /// </summary>
    public static bool IsValidXmlChars(string? value, XmlVersion version = XmlVersion.Xml10)
    {
        if (version is not (XmlVersion.Xml10 or XmlVersion.Xml11))
            throw new ArgumentOutOfRangeException(nameof(version));
        return value is not null && IsValidXmlChars(value.AsSpan(), version);
    }

    private static bool ValidateEdition(Xml10Edition edition) => edition switch
    {
        Xml10Edition.Fifth => false,
        Xml10Edition.Fourth => true,
        _ => throw new ArgumentOutOfRangeException(nameof(edition)),
    };
}
