namespace System.Text.Xml.Analyzers;

/// <summary>
/// XML 1.0 Fifth Edition NCName validator (netstandard2.0-compatible, zero external dependencies).
/// Implements W3C Namespaces in XML 1.0 (Third Edition) / XML 1.0 Fifth Edition [4]-[4a] excluding ':'.
/// </summary>
internal static class XmlNameValidator
{
    public static bool IsValidNCName(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        string value = name!;
        int index = 0;
        if (!TryReadScalar(value, ref index, out int first) || !IsNCNameStartChar(first))
        {
            return false;
        }

        while (index < value.Length)
        {
            if (!TryReadScalar(value, ref index, out int scalar) || !IsNCNameChar(scalar))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadScalar(string value, ref int index, out int scalar)
    {
        char c = value[index++];
        if (!char.IsSurrogate(c))
        {
            scalar = c;
            return true;
        }

        if (char.IsHighSurrogate(c) && index < value.Length && char.IsLowSurrogate(value[index]))
        {
            scalar = char.ConvertToUtf32(c, value[index++]);
            return true;
        }

        scalar = 0;
        return false;
    }

    public static bool IsNCNameStartChar(int scalar) => scalar is
        (>= 'A' and <= 'Z') or '_' or (>= 'a' and <= 'z')
        or (>= 0x00C0 and <= 0x00D6)
        or (>= 0x00D8 and <= 0x00F6)
        or (>= 0x00F8 and <= 0x02FF)
        or (>= 0x0370 and <= 0x037D)
        or (>= 0x037F and <= 0x1FFF)
        or (>= 0x200C and <= 0x200D)
        or (>= 0x2070 and <= 0x218F)
        or (>= 0x2C00 and <= 0x2FEF)
        or (>= 0x3001 and <= 0xD7FF)
        or (>= 0xF900 and <= 0xFDCF)
        or (>= 0xFDF0 and <= 0xFFFD)
        or (>= 0x10000 and <= 0xEFFFF);

    public static bool IsNCNameChar(int scalar) =>
        IsNCNameStartChar(scalar) || scalar is
        '-' or '.' or (>= '0' and <= '9') or 0x00B7
        or (>= 0x0300 and <= 0x036F)
        or (>= 0x203F and <= 0x2040);
}
