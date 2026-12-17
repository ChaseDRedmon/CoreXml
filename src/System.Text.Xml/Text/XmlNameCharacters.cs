// Licensed under the MIT license. See DOTNET-LICENSE.txt in this directory and the package.
// Originally maintained in experiments/System.Text.Xml.Reader; provenance:
// Internal/Reader/PROVENANCE.md (pinned upstream basis).
// The intervals below come from the XML specification, not native Unicode tables.
// Edition-specific normative productions, not Unicode-category approximations.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace System.Text.Xml.Internal;

internal static class XmlNameCharacters
{
    // XML 1.0 Fourth Edition REC: https://www.w3.org/TR/2006/REC-xml-20060816/
    // Appendix B [84]-[89], composed by NameChar [4] and Name [5].
    // Parsed from xml-fourth.html, SHA-256:
    // a520bc8c34a6ae9a6b9f80440f0edc5d017c8562f6ec259d3888f2a2a3520021.
    // Sorted, adjacent normative ranges merged; no runtime Unicode tables.
    // BMP counts including colon: start 34516, character 35122;
    // excluding colon (NCName): start 34515, character 35121. No supplementary names.
    internal static bool IsFourthEditionStart(int scalar) => (uint)scalar < 128 ? IsStartTable[scalar] != 0 : scalar is
        >= 0x00C0 and <= 0x00D6
        or >= 0x00D8 and <= 0x00F6 or >= 0x00F8 and <= 0x0131 or >= 0x0134 and <= 0x013E
        or >= 0x0141 and <= 0x0148 or >= 0x014A and <= 0x017E or >= 0x0180 and <= 0x01C3
        or >= 0x01CD and <= 0x01F0 or >= 0x01F4 and <= 0x01F5 or >= 0x01FA and <= 0x0217
        or >= 0x0250 and <= 0x02A8 or >= 0x02BB and <= 0x02C1 or 0x0386 or >= 0x0388 and <= 0x038A or 0x038C
        or >= 0x038E and <= 0x03A1 or >= 0x03A3 and <= 0x03CE or >= 0x03D0 and <= 0x03D6 or 0x03DA or 0x03DC
        or 0x03DE or 0x03E0 or >= 0x03E2 and <= 0x03F3 or >= 0x0401 and <= 0x040C or >= 0x040E and <= 0x044F
        or >= 0x0451 and <= 0x045C or >= 0x045E and <= 0x0481 or >= 0x0490 and <= 0x04C4
        or >= 0x04C7 and <= 0x04C8 or >= 0x04CB and <= 0x04CC or >= 0x04D0 and <= 0x04EB
        or >= 0x04EE and <= 0x04F5 or >= 0x04F8 and <= 0x04F9 or >= 0x0531 and <= 0x0556 or 0x0559
        or >= 0x0561 and <= 0x0586 or >= 0x05D0 and <= 0x05EA or >= 0x05F0 and <= 0x05F2
        or >= 0x0621 and <= 0x063A or >= 0x0641 and <= 0x064A or >= 0x0671 and <= 0x06B7
        or >= 0x06BA and <= 0x06BE or >= 0x06C0 and <= 0x06CE or >= 0x06D0 and <= 0x06D3 or 0x06D5
        or >= 0x06E5 and <= 0x06E6 or >= 0x0905 and <= 0x0939 or 0x093D or >= 0x0958 and <= 0x0961
        or >= 0x0985 and <= 0x098C or >= 0x098F and <= 0x0990 or >= 0x0993 and <= 0x09A8
        or >= 0x09AA and <= 0x09B0 or 0x09B2 or >= 0x09B6 and <= 0x09B9 or >= 0x09DC and <= 0x09DD
        or >= 0x09DF and <= 0x09E1 or >= 0x09F0 and <= 0x09F1 or >= 0x0A05 and <= 0x0A0A
        or >= 0x0A0F and <= 0x0A10 or >= 0x0A13 and <= 0x0A28 or >= 0x0A2A and <= 0x0A30
        or >= 0x0A32 and <= 0x0A33 or >= 0x0A35 and <= 0x0A36 or >= 0x0A38 and <= 0x0A39
        or >= 0x0A59 and <= 0x0A5C or 0x0A5E or >= 0x0A72 and <= 0x0A74 or >= 0x0A85 and <= 0x0A8B or 0x0A8D
        or >= 0x0A8F and <= 0x0A91 or >= 0x0A93 and <= 0x0AA8 or >= 0x0AAA and <= 0x0AB0
        or >= 0x0AB2 and <= 0x0AB3 or >= 0x0AB5 and <= 0x0AB9 or 0x0ABD or 0x0AE0 or >= 0x0B05 and <= 0x0B0C
        or >= 0x0B0F and <= 0x0B10 or >= 0x0B13 and <= 0x0B28 or >= 0x0B2A and <= 0x0B30
        or >= 0x0B32 and <= 0x0B33 or >= 0x0B36 and <= 0x0B39 or 0x0B3D or >= 0x0B5C and <= 0x0B5D
        or >= 0x0B5F and <= 0x0B61 or >= 0x0B85 and <= 0x0B8A or >= 0x0B8E and <= 0x0B90
        or >= 0x0B92 and <= 0x0B95 or >= 0x0B99 and <= 0x0B9A or 0x0B9C or >= 0x0B9E and <= 0x0B9F
        or >= 0x0BA3 and <= 0x0BA4 or >= 0x0BA8 and <= 0x0BAA or >= 0x0BAE and <= 0x0BB5
        or >= 0x0BB7 and <= 0x0BB9 or >= 0x0C05 and <= 0x0C0C or >= 0x0C0E and <= 0x0C10
        or >= 0x0C12 and <= 0x0C28 or >= 0x0C2A and <= 0x0C33 or >= 0x0C35 and <= 0x0C39
        or >= 0x0C60 and <= 0x0C61 or >= 0x0C85 and <= 0x0C8C or >= 0x0C8E and <= 0x0C90
        or >= 0x0C92 and <= 0x0CA8 or >= 0x0CAA and <= 0x0CB3 or >= 0x0CB5 and <= 0x0CB9 or 0x0CDE
        or >= 0x0CE0 and <= 0x0CE1 or >= 0x0D05 and <= 0x0D0C or >= 0x0D0E and <= 0x0D10
        or >= 0x0D12 and <= 0x0D28 or >= 0x0D2A and <= 0x0D39 or >= 0x0D60 and <= 0x0D61
        or >= 0x0E01 and <= 0x0E2E or 0x0E30 or >= 0x0E32 and <= 0x0E33 or >= 0x0E40 and <= 0x0E45
        or >= 0x0E81 and <= 0x0E82 or 0x0E84 or >= 0x0E87 and <= 0x0E88 or 0x0E8A or 0x0E8D
        or >= 0x0E94 and <= 0x0E97 or >= 0x0E99 and <= 0x0E9F or >= 0x0EA1 and <= 0x0EA3 or 0x0EA5 or 0x0EA7
        or >= 0x0EAA and <= 0x0EAB or >= 0x0EAD and <= 0x0EAE or 0x0EB0 or >= 0x0EB2 and <= 0x0EB3 or 0x0EBD
        or >= 0x0EC0 and <= 0x0EC4 or >= 0x0F40 and <= 0x0F47 or >= 0x0F49 and <= 0x0F69
        or >= 0x10A0 and <= 0x10C5 or >= 0x10D0 and <= 0x10F6 or 0x1100 or >= 0x1102 and <= 0x1103
        or >= 0x1105 and <= 0x1107 or 0x1109 or >= 0x110B and <= 0x110C or >= 0x110E and <= 0x1112 or 0x113C
        or 0x113E or 0x1140 or 0x114C or 0x114E or 0x1150 or >= 0x1154 and <= 0x1155 or 0x1159
        or >= 0x115F and <= 0x1161 or 0x1163 or 0x1165 or 0x1167 or 0x1169 or >= 0x116D and <= 0x116E
        or >= 0x1172 and <= 0x1173 or 0x1175 or 0x119E or 0x11A8 or 0x11AB or >= 0x11AE and <= 0x11AF
        or >= 0x11B7 and <= 0x11B8 or 0x11BA or >= 0x11BC and <= 0x11C2 or 0x11EB or 0x11F0 or 0x11F9
        or >= 0x1E00 and <= 0x1E9B or >= 0x1EA0 and <= 0x1EF9 or >= 0x1F00 and <= 0x1F15
        or >= 0x1F18 and <= 0x1F1D or >= 0x1F20 and <= 0x1F45 or >= 0x1F48 and <= 0x1F4D
        or >= 0x1F50 and <= 0x1F57 or 0x1F59 or 0x1F5B or 0x1F5D or >= 0x1F5F and <= 0x1F7D
        or >= 0x1F80 and <= 0x1FB4 or >= 0x1FB6 and <= 0x1FBC or 0x1FBE or >= 0x1FC2 and <= 0x1FC4
        or >= 0x1FC6 and <= 0x1FCC or >= 0x1FD0 and <= 0x1FD3 or >= 0x1FD6 and <= 0x1FDB
        or >= 0x1FE0 and <= 0x1FEC or >= 0x1FF2 and <= 0x1FF4 or >= 0x1FF6 and <= 0x1FFC or 0x2126
        or >= 0x212A and <= 0x212B or 0x212E or >= 0x2180 and <= 0x2182 or 0x3007 or >= 0x3021 and <= 0x3029
        or >= 0x3041 and <= 0x3094 or >= 0x30A1 and <= 0x30FA or >= 0x3105 and <= 0x312C
        or >= 0x4E00 and <= 0x9FA5 or >= 0xAC00 and <= 0xD7A3;

    internal static bool IsFourthEditionCharacter(int scalar) => (uint)scalar < 128 ? IsCharacterTable[scalar] != 0 :
        IsFourthEditionStart(scalar) || scalar is
        0x00B7 or >= 0x02D0 and <= 0x02D1
        or >= 0x0300 and <= 0x0345 or >= 0x0360 and <= 0x0361 or 0x0387 or >= 0x0483 and <= 0x0486
        or >= 0x0591 and <= 0x05A1 or >= 0x05A3 and <= 0x05B9 or >= 0x05BB and <= 0x05BD or 0x05BF
        or >= 0x05C1 and <= 0x05C2 or 0x05C4 or 0x0640 or >= 0x064B and <= 0x0652 or >= 0x0660 and <= 0x0669
        or 0x0670 or >= 0x06D6 and <= 0x06E4 or >= 0x06E7 and <= 0x06E8 or >= 0x06EA and <= 0x06ED
        or >= 0x06F0 and <= 0x06F9 or >= 0x0901 and <= 0x0903 or 0x093C or >= 0x093E and <= 0x094D
        or >= 0x0951 and <= 0x0954 or >= 0x0962 and <= 0x0963 or >= 0x0966 and <= 0x096F
        or >= 0x0981 and <= 0x0983 or 0x09BC or >= 0x09BE and <= 0x09C4 or >= 0x09C7 and <= 0x09C8
        or >= 0x09CB and <= 0x09CD or 0x09D7 or >= 0x09E2 and <= 0x09E3 or >= 0x09E6 and <= 0x09EF or 0x0A02
        or 0x0A3C or >= 0x0A3E and <= 0x0A42 or >= 0x0A47 and <= 0x0A48 or >= 0x0A4B and <= 0x0A4D
        or >= 0x0A66 and <= 0x0A71 or >= 0x0A81 and <= 0x0A83 or 0x0ABC or >= 0x0ABE and <= 0x0AC5
        or >= 0x0AC7 and <= 0x0AC9 or >= 0x0ACB and <= 0x0ACD or >= 0x0AE6 and <= 0x0AEF
        or >= 0x0B01 and <= 0x0B03 or 0x0B3C or >= 0x0B3E and <= 0x0B43 or >= 0x0B47 and <= 0x0B48
        or >= 0x0B4B and <= 0x0B4D or >= 0x0B56 and <= 0x0B57 or >= 0x0B66 and <= 0x0B6F
        or >= 0x0B82 and <= 0x0B83 or >= 0x0BBE and <= 0x0BC2 or >= 0x0BC6 and <= 0x0BC8
        or >= 0x0BCA and <= 0x0BCD or 0x0BD7 or >= 0x0BE7 and <= 0x0BEF or >= 0x0C01 and <= 0x0C03
        or >= 0x0C3E and <= 0x0C44 or >= 0x0C46 and <= 0x0C48 or >= 0x0C4A and <= 0x0C4D
        or >= 0x0C55 and <= 0x0C56 or >= 0x0C66 and <= 0x0C6F or >= 0x0C82 and <= 0x0C83
        or >= 0x0CBE and <= 0x0CC4 or >= 0x0CC6 and <= 0x0CC8 or >= 0x0CCA and <= 0x0CCD
        or >= 0x0CD5 and <= 0x0CD6 or >= 0x0CE6 and <= 0x0CEF or >= 0x0D02 and <= 0x0D03
        or >= 0x0D3E and <= 0x0D43 or >= 0x0D46 and <= 0x0D48 or >= 0x0D4A and <= 0x0D4D or 0x0D57
        or >= 0x0D66 and <= 0x0D6F or 0x0E31 or >= 0x0E34 and <= 0x0E3A or >= 0x0E46 and <= 0x0E4E
        or >= 0x0E50 and <= 0x0E59 or 0x0EB1 or >= 0x0EB4 and <= 0x0EB9 or >= 0x0EBB and <= 0x0EBC or 0x0EC6
        or >= 0x0EC8 and <= 0x0ECD or >= 0x0ED0 and <= 0x0ED9 or >= 0x0F18 and <= 0x0F19
        or >= 0x0F20 and <= 0x0F29 or 0x0F35 or 0x0F37 or 0x0F39 or >= 0x0F3E and <= 0x0F3F
        or >= 0x0F71 and <= 0x0F84 or >= 0x0F86 and <= 0x0F8B or >= 0x0F90 and <= 0x0F95 or 0x0F97
        or >= 0x0F99 and <= 0x0FAD or >= 0x0FB1 and <= 0x0FB7 or 0x0FB9 or >= 0x20D0 and <= 0x20DC or 0x20E1
        or 0x3005 or >= 0x302A and <= 0x302F or >= 0x3031 and <= 0x3035 or >= 0x3099 and <= 0x309A
        or >= 0x309D and <= 0x309E or >= 0x30FC and <= 0x30FE;

    internal static bool IsFourthEditionNCName(string name) =>
        IsNCName(System.MemoryExtensions.AsSpan(name), fourthEdition: true);

    // CLR default local names retain the Fourth Edition repertoire independently of the selected XML edition.
    // Preserve the original reference (including null/empty) unless escaping is necessary.
    internal static string EncodeLocalName(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        for (int i = 0; i < name.Length; i++)
        {
            if (NeedsEscape(name, i)) return EncodeEscapedName(name, i);
        }
        return name;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static bool NeedsEscape(string name, int i)
    {
        char c = name[i];
        return c == ':' || !(i == 0 ? IsStart(c, fourthEdition: true) : IsCharacter(c, fourthEdition: true)) ||
            (c == '_' && IsEncodedNameEscape(name, i));
    }

    private static string EncodeEscapedName(string name, int first)
    {
        int length = name.Length;
        for (int i = first; i < name.Length; i++)
        {
            if (!NeedsEscape(name, i)) continue;
            bool pair = char.IsSurrogatePair(name, i);
            length = checked(length + (pair ? 9 : 6));
            if (pair) i++;
        }
        return string.Create(length, (name, first), static (destination, state) =>
        {
            var (name, first) = state;
            name.AsSpan(0, first).CopyTo(destination);
            int written = first;
            for (int i = first; i < name.Length; i++)
            {
                if (!NeedsEscape(name, i))
                {
                    destination[written++] = name[i];
                    continue;
                }
                bool pair = char.IsSurrogatePair(name, i);
                int scalar = pair ? char.ConvertToUtf32(name, i) : name[i];
                if (pair) i++;
                destination[written++] = '_';
                destination[written++] = 'x';
                scalar.TryFormat(destination[written..], out int digits, pair ? "X8" : "X4",
                    System.Globalization.CultureInfo.InvariantCulture);
                written += digits;
                destination[written++] = '_';
            }
        });
    }

    private static bool IsEncodedNameEscape(string name, int index)
    {
        int remaining = name.Length - index;
        if (remaining < 7 || name[index + 1] is not ('x' or 'X')) return false;
        for (int digits = 1; digits <= 8 && digits + 2 < remaining; digits++)
        {
            char c = name[index + 1 + digits];
            if (!(c is >= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f')) return false;
            if ((digits == 4 || digits == 8) && name[index + 2 + digits] == '_') return true;
        }
        return false;
    }

    // Linked parsers use a captured internal bool so experimental assemblies do not
    // duplicate the public Core enum. Existing overloads retain Fifth Edition behavior.
    internal static bool IsStart(int scalar, bool fourthEdition) => (uint)scalar < 128 ? IsStartTable[scalar] != 0 :
        (fourthEdition ? IsFourthEditionStart(scalar) : IsStart(scalar));
    internal static bool IsCharacter(int scalar, bool fourthEdition) => (uint)scalar < 128 ? IsCharacterTable[scalar] != 0 :
        (fourthEdition ? IsFourthEditionCharacter(scalar) : IsCharacter(scalar));
    internal static bool IsNCName(string name, bool fourthEdition) => IsNCName(System.MemoryExtensions.AsSpan(name), fourthEdition);
    internal static bool IsNCName(System.ReadOnlySpan<char> name, bool fourthEdition)
    {
        if (!fourthEdition) return IsNCName(name);
        if (name.IsEmpty) return false;
        int first = name.Length >= 8 && name[0] < 128 && IsAsciiNcNameStartByte((byte)name[0])
            ? 1 + CountAsciiNameChars(name[1..]) : 0;
        for (int i = first; i < name.Length; i++)
        {
            int c = name[i];
            if (c == ':' || !(i == 0 ? IsFourthEditionStart(c) : IsFourthEditionCharacter(c))) return false;
        }
        return true;
    }

    // XML 1.0 Fifth Edition productions [4] and [4a].
    internal static bool IsNCName(string name) =>
        name.Length != 0 && IsNCName(System.MemoryExtensions.AsSpan(name));

    internal static bool IsNCName(System.ReadOnlySpan<char> name)
    {
        if (name.Length == 0) return false;
        int first = name.Length >= 8 && name[0] < 128 && IsAsciiNcNameStartByte((byte)name[0])
            ? 1 + CountAsciiNameChars(name[1..]) : 0;
        for (int i = first; i < name.Length; i++)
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

    // Both editions share the same ASCII NCName continuation characters.
    // Stop at the first other unit and let the edition-specific reader handle
    // any Unicode, malformed sequences, or colon at its original position.
    private static class AsciiNames
    {
        internal static readonly SearchValues<char> Chars =
            SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._");
        internal static readonly SearchValues<byte> Bytes =
            SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._"u8);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int CountAsciiNameChars(ReadOnlySpan<char> value)
    {
        if (Vector512.IsHardwareAccelerated && value.Length >= Vector512<ushort>.Count)
            return CountNameBlocks(value);
        int first = value.IndexOfAnyExcept(AsciiNames.Chars);
        return first < 0 ? value.Length : first;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CountAsciiNameChars(ReadOnlySpan<byte> value)
    {
        if (Vector512.IsHardwareAccelerated && value.Length >= Vector512<byte>.Count)
            return CountNameBlocks(value);
        int first = value.IndexOfAnyExcept(AsciiNames.Bytes);
        return first < 0 ? value.Length : first;
    }

    private static int CountNameBlocks(ReadOnlySpan<char> value)
    {
        ref ushort first = ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(value));
        int last = value.Length - Vector512<ushort>.Count;
        int offset = 0;
        while (true)
        {
            var block = Vector512.LoadUnsafe(ref first, (nuint)offset);
            var lower = block | Vector512.Create((ushort)0x20);
            var letters = Vector512.LessThanOrEqual(lower - Vector512.Create((ushort)'a'), Vector512.Create((ushort)25));
            var digits = Vector512.LessThanOrEqual(block - Vector512.Create((ushort)'0'), Vector512.Create((ushort)9));
            var other = Vector512.LessThanOrEqual(block - Vector512.Create((ushort)'-'), Vector512<ushort>.One) |
                Vector512.Equals(block, Vector512.Create((ushort)'_'));
            var special = ~(letters | digits | other);
            if (special != Vector512<ushort>.Zero)
                return offset + BitOperations.TrailingZeroCount(special.ExtractMostSignificantBits());
            if (offset == last) return value.Length;
            offset = Math.Min(offset + Vector512<ushort>.Count, last);
        }
    }

    private static int CountNameBlocks(ReadOnlySpan<byte> value)
    {
        ref byte first = ref MemoryMarshal.GetReference(value);
        int last = value.Length - Vector512<byte>.Count;
        int offset = 0;
        while (true)
        {
            var block = Vector512.LoadUnsafe(ref first, (nuint)offset);
            var lower = block | Vector512.Create((byte)0x20);
            var letters = Vector512.LessThanOrEqual(lower - Vector512.Create((byte)'a'), Vector512.Create((byte)25));
            var digits = Vector512.LessThanOrEqual(block - Vector512.Create((byte)'0'), Vector512.Create((byte)9));
            var other = Vector512.LessThanOrEqual(block - Vector512.Create((byte)'-'), Vector512<byte>.One) |
                Vector512.Equals(block, Vector512.Create((byte)'_'));
            var special = ~(letters | digits | other);
            if (special != Vector512<byte>.Zero)
                return offset + BitOperations.TrailingZeroCount(special.ExtractMostSignificantBits());
            if (offset == last) return value.Length;
            offset = Math.Min(offset + Vector512<byte>.Count, last);
        }
    }

    // The name-character checks run per character on the hot read path. The ASCII range (the common
    // case for names, identical in Fourth and Fifth Editions) is reduced to a single table load;
    // non-ASCII falls back to the edition-specific spec ranges.
    private static readonly byte[] IsStartTable = CreateIsStartTable();
    private static byte[] CreateIsStartTable()
    {
        var table = new byte[128];
        for (int c = 'A'; c <= 'Z'; c++) table[c] = 1;
        for (int c = 'a'; c <= 'z'; c++) table[c] = 1;
        table[':'] = 1;
        table['_'] = 1;
        return table;
    }

    private static readonly byte[] IsCharacterTable = CreateIsCharacterTable();
    private static byte[] CreateIsCharacterTable()
    {
        var table = new byte[128];
        for (int c = 'A'; c <= 'Z'; c++) table[c] = 1;
        for (int c = 'a'; c <= 'z'; c++) table[c] = 1;
        table[':'] = 1;
        table['_'] = 1;
        for (int c = '0'; c <= '9'; c++) table[c] = 1;
        table['-'] = 1;
        table['.'] = 1;
        return table;
    }

    internal static bool IsStart(int scalar) => (uint)scalar < 128 ? IsStartTable[scalar] != 0 :
        scalar is >= 0xC0 and <= 0xD6 or >= 0xD8 and <= 0xF6 or >= 0xF8 and <= 0x2FF
        or >= 0x370 and <= 0x37D or >= 0x37F and <= 0x1FFF or >= 0x200C and <= 0x200D
        or >= 0x2070 and <= 0x218F or >= 0x2C00 and <= 0x2FEF or >= 0x3001 and <= 0xD7FF
        or >= 0xF900 and <= 0xFDCF or >= 0xFDF0 and <= 0xFFFD or >= 0x10000 and <= 0xEFFFF;

    internal static bool IsCharacter(int scalar) => (uint)scalar < 128 ? IsCharacterTable[scalar] != 0 :
        IsStart(scalar) ||
        scalar is 0xB7 or >= 0x300 and <= 0x36F or >= 0x203F and <= 0x2040;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static bool IsAsciiStartByte(byte b) => b < 128 && IsStartTable[b] != 0;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static bool IsAsciiCharacterByte(byte b) => b < 128 && IsCharacterTable[b] != 0;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static bool IsAsciiNcNameStartByte(byte b) => b < 128 && b != (byte)':' && IsStartTable[b] != 0;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static bool IsAsciiNcNameCharacterByte(byte b) => b < 128 && b != (byte)':' && IsCharacterTable[b] != 0;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static bool IsPotentialUtf8NameByte(byte b) => b >= 128 || IsCharacterTable[b] != 0;

    internal static bool IsUtf8NCName(System.ReadOnlySpan<byte> utf8, bool fourthEdition)
    {
        if (utf8.IsEmpty) return false;
        int i = utf8.Length >= 8 && IsAsciiNcNameStartByte(utf8[0])
            ? 1 + CountAsciiNameChars(utf8[1..]) : 0;
        while (i < utf8.Length)
        {
            bool start = i == 0;
            byte b = utf8[i];
            if (b < 128)
            {
                if (b == (byte)':' || (start ? IsStartTable[b] == 0 : IsCharacterTable[b] == 0))
                    return false;
                i++;
            }
            else
            {
                if (System.Text.Rune.DecodeFromUtf8(utf8[i..], out System.Text.Rune rune, out int consumed) != System.Buffers.OperationStatus.Done)
                    return false;
                if (!(start ? IsStart(rune.Value, fourthEdition) : IsCharacter(rune.Value, fourthEdition)))
                    return false;
                i += consumed;
            }
        }
        return true;
    }

    internal static bool TryValidateUtf8QName(System.ReadOnlySpan<byte> utf8, bool fourthEdition, out int colonIndex)
    {
        colonIndex = -1;
        if (utf8.IsEmpty) return false;
        int colon = utf8.IndexOf((byte)':');
        if (colon < 0) return IsUtf8NCName(utf8, fourthEdition);
        if (colon == 0 || colon == utf8.Length - 1) return false;
        if (!IsUtf8NCName(utf8[..colon], fourthEdition) || !IsUtf8NCName(utf8[(colon + 1)..], fourthEdition))
            return false;
        colonIndex = colon;
        return true;
    }
}
