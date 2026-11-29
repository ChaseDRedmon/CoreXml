// Licensed under the MIT license. See DOTNET-LICENSE.txt in this directory and the package.
// Originally maintained in experiments/System.Text.Xml.Reader; provenance:
// ../../experiments/System.Text.Xml.Reader/PROVENANCE.md (pinned upstream basis).
// The intervals below come from the XML specification, not native Unicode tables.
// XML 1.0 Fifth Edition productions [4] and [4a], not Unicode-category approximations.

#if XML_EXPERIMENTAL_READER
namespace System.Text.Xml.Experimental.Reader;
#else
namespace System.Text.Xml.Internal;
#endif

internal static class XmlNameCharacters
{
    internal static bool IsNCName(string name) =>
        name.Length != 0 && IsNCName(System.MemoryExtensions.AsSpan(name));

    internal static bool IsNCName(System.ReadOnlySpan<char> name)
    {
        if (name.Length == 0) return false;
        for (int i = 0; i < name.Length; i++)
        {
            int c = name[i];
            bool start = i == 0;
            if (char.IsHighSurrogate(name[i]))
            {
                if (i + 1 == name.Length || !char.IsLowSurrogate(name[i + 1])) return false;
                c = char.ConvertToUtf32(name[i], name[++i]);
            }
            else if (char.IsLowSurrogate(name[i])) return false;
            if (c == ':' || !(start ? IsStart(c) : IsCharacter(c))) return false;
        }
        return true;
    }

    internal static bool IsStart(int scalar) => scalar is ':' or '_' or >= 'A' and <= 'Z' or >= 'a' and <= 'z'
        or >= 0xC0 and <= 0xD6 or >= 0xD8 and <= 0xF6 or >= 0xF8 and <= 0x2FF
        or >= 0x370 and <= 0x37D or >= 0x37F and <= 0x1FFF or >= 0x200C and <= 0x200D
        or >= 0x2070 and <= 0x218F or >= 0x2C00 and <= 0x2FEF or >= 0x3001 and <= 0xD7FF
        or >= 0xF900 and <= 0xFDCF or >= 0xFDF0 and <= 0xFFFD or >= 0x10000 and <= 0xEFFFF;

    internal static bool IsCharacter(int scalar) => IsStart(scalar) ||
        scalar is '-' or '.' or >= '0' and <= '9' or 0xB7 or >= 0x300 and <= 0x36F or >= 0x203F and <= 0x2040;
}
