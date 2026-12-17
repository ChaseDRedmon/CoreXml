using System.ComponentModel;

namespace System.Text.Xml.Internal;

/// <summary>
/// Validates XML writer input, including generated and reflection fast paths. The scan proves a
/// complete prefix, then the writer checks any remaining characters for identical diagnostics.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class FastWriteValidation
{
    /// <summary>
    /// Throws the serializer's XML-character diagnostics unless every unit of <paramref name="value"/>
    /// is a legal XML character. Mirrors <c>Utf8XmlWriter.ValidateCharacters</c> exactly: legal units
    /// are 0x9, 0xA, 0xD, 0x20–0xD7FF, 0xE000–0xFFFD and surrogate pairs encoding 0x10000–0x10FFFF.
    /// </summary>
    public static void Validate(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        ValidateSpan(value.AsSpan());
    }

    internal static void ValidateSpan(ReadOnlySpan<char> span)
    {
        int prefix = XmlCharacterScan.ValidPrefixLength(span);
        if (prefix < span.Length)
            Utf8XmlWriter.ValidateCharacters(span[prefix..]);
    }
}
