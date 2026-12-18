using System.Buffers;
using System.Text;
using System.Text.Xml.Internal;

namespace System.Text.Xml;

/// <summary>
/// XML 1.0 name validation helpers supporting both Fourth and Fifth Edition productions.
/// </summary>
public static class XmlName
{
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
        int offset = 0;
        if (Rune.DecodeFromUtf16(name, out Rune first, out int consumed) != OperationStatus.Done ||
            !XmlNameCharacters.IsStart(first.Value, fourth))
            return false;
        offset += consumed;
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
    /// Returns <see langword="true"/> if <paramref name="token"/> is a valid XML NMTOKEN
    /// under the specified XML 1.0 <paramref name="edition"/> (Fifth Edition by default).
    /// </summary>
    public static bool IsValidNmToken(ReadOnlySpan<char> token, Xml10Edition edition = Xml10Edition.Fifth)
    {
        bool fourth = ValidateEdition(edition);
        if (token.IsEmpty)
            return false;
        int offset = 0;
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

        int offset = 0;
        while (offset < value.Length)
        {
            if (Rune.DecodeFromUtf16(value[offset..], out Rune rune, out int consumed) != OperationStatus.Done)
                return false;

            int scalar = rune.Value;
            bool valid = xml11
                ? (scalar is (>= 0x1 and <= 0xD7FF) or (>= 0xE000 and <= 0xFFFD) or (>= 0x10000 and <= 0x10FFFF))
                : (scalar is 0x9 or 0xA or 0xD or (>= 0x20 and <= 0xD7FF) or (>= 0xE000 and <= 0xFFFD) or (>= 0x10000 and <= 0x10FFFF));
            if (!valid)
                return false;

            offset += consumed;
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
