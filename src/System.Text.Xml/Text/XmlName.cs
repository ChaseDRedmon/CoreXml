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
}
