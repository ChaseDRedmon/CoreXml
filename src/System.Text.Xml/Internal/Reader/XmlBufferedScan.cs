using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace System.Text.Xml.Internal.Reader;

/// <summary>Scans physical XML 1.0 input and tracks UTF-16 source coordinates.</summary>
internal static class XmlBufferedScan
{
    // The XML 1.0 editions share the same ASCII NCName continuation set.
    // A colon, non-ASCII character or unwitnessed delimiter stays with the QName reader.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int CountName(ReadOnlySpan<char> value)
    {
        // Most names are short even when the input buffer is full.
        int limit = Math.Min(value.Length, 8);
        for (int i = 0; i < limit; i++)
        {
            char c = value[i];
            if (c > 0x7F || !XmlNameCharacters.IsAsciiNcNameCharacterByte((byte)c)) return i;
        }
        if (limit == value.Length) return limit;
        return XmlNameCharacters.CountAsciiNameChars(value);
    }

    internal static int CountHorizontalWhitespace(ReadOnlySpan<char> value)
    {
        int end = value.IndexOfAnyExcept(' ', '\t');
        return end < 0 ? value.Length : end;
    }

    // Count XML 1.0 physical line endings and report the one-based UTF-16
    // column after the last break, relative to the start if none is present.
    // A CR at the end of a block (or a previous refill) owns the next LF.
    internal static int CountLineBreaks(ReadOnlySpan<char> text, bool previousCr, out int column)
    {
        int offset = 0, lines = 0, last = -1;
        uint carry = previousCr ? 1u : 0u;
        ref ushort first = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(text));
        if (Vector512.IsHardwareAccelerated)
        {
            for (; offset <= text.Length - Vector512<ushort>.Count; offset += Vector512<ushort>.Count)
            {
                var block = Vector512.LoadUnsafe(ref first, (nuint)offset);
                var cr = Vector512.Equals(block, Vector512.Create((ushort)'\r')).ExtractMostSignificantBits();
                var lf = Vector512.Equals(block, Vector512.Create((ushort)'\n')).ExtractMostSignificantBits();
                AddLines((uint)cr, (uint)lf, offset, Vector512<ushort>.Count, ref carry, ref lines, ref last);
            }
        }
        if (Vector256.IsHardwareAccelerated)
        {
            for (; offset <= text.Length - Vector256<ushort>.Count; offset += Vector256<ushort>.Count)
            {
                var block = Vector256.LoadUnsafe(ref first, (nuint)offset);
                var cr = Vector256.Equals(block, Vector256.Create((ushort)'\r')).ExtractMostSignificantBits();
                var lf = Vector256.Equals(block, Vector256.Create((ushort)'\n')).ExtractMostSignificantBits();
                AddLines(cr, lf, offset, Vector256<ushort>.Count, ref carry, ref lines, ref last);
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            for (; offset <= text.Length - Vector128<ushort>.Count; offset += Vector128<ushort>.Count)
            {
                var block = Vector128.LoadUnsafe(ref first, (nuint)offset);
                var cr = Vector128.Equals(block, Vector128.Create((ushort)'\r')).ExtractMostSignificantBits();
                var lf = Vector128.Equals(block, Vector128.Create((ushort)'\n')).ExtractMostSignificantBits();
                AddLines(cr, lf, offset, Vector128<ushort>.Count, ref carry, ref lines, ref last);
            }
        }
        if (Vector64.IsHardwareAccelerated)
        {
            for (; offset <= text.Length - Vector64<ushort>.Count; offset += Vector64<ushort>.Count)
            {
                var block = Vector64.LoadUnsafe(ref first, (nuint)offset);
                var cr = Vector64.Equals(block, Vector64.Create((ushort)'\r')).ExtractMostSignificantBits();
                var lf = Vector64.Equals(block, Vector64.Create((ushort)'\n')).ExtractMostSignificantBits();
                AddLines(cr, lf, offset, Vector64<ushort>.Count, ref carry, ref lines, ref last);
            }
        }
        for (; offset < text.Length; offset++)
        {
            char c = text[offset];
            if (c is '\r' or '\n')
            {
                if (c == '\r' || carry == 0) lines++;
                last = offset;
            }
            carry = c == '\r' ? 1u : 0u;
        }
        column = text.Length - last;
        return lines;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddLines(uint cr, uint lf, int offset, int width, ref uint carry, ref int lines, ref int last)
    {
        // Each UTF-16 lane supplies one bit. Suppress only LFs preceded by CR.
        // The column restarts after the last physical code unit of a CRLF pair.
        lines += BitOperations.PopCount(cr | (lf & ~((cr << 1) | carry)));
        if ((cr | lf) != 0) last = offset + BitOperations.Log2(cr | lf);
        carry = cr >> (width - 1);
    }

    // A run that starts above the normal printable range contains no XML
    // punctuation. Only take complete, validated scalars in this physical frame.
    internal static int CountHighText(ReadOnlySpan<char> value)
    {
        if (value.Length < 4) return 0;
        int end = value.IndexOfAnyExceptInRange('\uD800', '\uFFFD');
        if (end >= 0) value = value[..end];
        int count = XmlCharacterScan.ValidPrefixLength(value);
        // Finish on a scalar boundary. Without hardware acceleration the
        // validated prefix is empty and this loop handles the whole run.
        while (count < value.Length)
        {
            char ch = value[count];
            if (ch >= '\uE000') count++;
            else if (count + 1 < value.Length && char.IsSurrogatePair(ch, value[count + 1])) count += 2;
            else break;
        }
        return count;
    }

    // CDATA, PI and comments have one potential delimiter each. Attribute
    // values additionally stop at markup, references and literal whitespace
    // requiring normalization. The caller handles the delimiter itself.
    internal static int CountLiteral(ReadOnlySpan<char> value, char delimiter)
    {
        if (value.IsEmpty) return 0;
        bool attribute = delimiter is '"' or '\'';
        if (value[0] < ' ')
            return !attribute && value[0] == '\t' ? CountHorizontalWhitespace(value) : 0;
        if (value[0] >= '\uD800') return CountHighText(value);

        // Bound the work of either search if the other finds a short prefix.
        value = value[..Math.Min(value.Length, 512)];
        int end = attribute ? value.IndexOfAny(delimiter, '<', '&') : value.IndexOf(delimiter);
        if (end >= 0) value = value[..end];
        int special = value.IndexOfAnyExceptInRange(' ', '\uD7FF');
        return special < 0 ? value.Length : special;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsText(char c) =>
        c is >= ' ' and <= '\uD7FF' and not ('<' or '>' or '&' or ']');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int CountText(ReadOnlySpan<char> value)
    {
        int limit = Math.Min(value.Length, 4);
        for (int i = 0; i < limit; i++)
            if (!IsText(value[i])) return i;
        return limit == value.Length ? limit : CountTextBlocks(value);
    }

    // Start only when there is no pending ']' from an earlier frame.
    // This less common path can include literal '>' and ']' in the same
    // run. Bound all three searches even when one finds an early stop.
    internal static int CountTextWithClosingMarks(ReadOnlySpan<char> value)
    {
        if (value.Length < 4) return 0;
        value = value[..Math.Min(value.Length, 512)];
        int end = value.IndexOfAny('<', '&');
        if (end >= 0) value = value[..end];
        end = value.IndexOfAnyExceptInRange(' ', '\uD7FF');
        if (end >= 0) value = value[..end];

        // Leave the entire forbidden delimiter for the lexer's error at
        // '>'. Also leave a possible start of it across either boundary.
        end = value.IndexOf("]]>");
        if (end >= 0) return end;
        int count = value.Length;
        if (count > 0 && value[count - 1] == ']')
        {
            count--;
            if (count > 0 && value[count - 1] == ']') count--;
        }
        return count;
    }

    // The unsigned range excludes controls, surrogates and the high BMP. The
    // other masks leave markup, references and the forbidden ]]> sequence to
    // the existing reader. Setting bit 1 maps exactly '<' and '>' to '>'.
    private static int CountTextBlocks(ReadOnlySpan<char> value)
    {
        ref ushort first = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(value));
        int offset = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            for (; offset <= value.Length - Vector512<ushort>.Count; offset += Vector512<ushort>.Count)
            {
                var block = Vector512.LoadUnsafe(ref first, (nuint)offset);
                var special = Vector512.GreaterThan(block - Vector512.Create((ushort)' '), Vector512.Create((ushort)0xD7DF)) |
                    Vector512.Equals(block, Vector512.Create((ushort)'&')) | Vector512.Equals(block, Vector512.Create((ushort)']')) |
                    Vector512.Equals(block | Vector512.Create((ushort)2), Vector512.Create((ushort)'>'));
                if (special != Vector512<ushort>.Zero)
                    return offset + BitOperations.TrailingZeroCount(special.ExtractMostSignificantBits());
            }
        }
        if (Vector256.IsHardwareAccelerated)
        {
            for (; offset <= value.Length - Vector256<ushort>.Count; offset += Vector256<ushort>.Count)
            {
                var block = Vector256.LoadUnsafe(ref first, (nuint)offset);
                var special = Vector256.GreaterThan(block - Vector256.Create((ushort)' '), Vector256.Create((ushort)0xD7DF)) |
                    Vector256.Equals(block, Vector256.Create((ushort)'&')) | Vector256.Equals(block, Vector256.Create((ushort)']')) |
                    Vector256.Equals(block | Vector256.Create((ushort)2), Vector256.Create((ushort)'>'));
                if (special != Vector256<ushort>.Zero)
                    return offset + BitOperations.TrailingZeroCount(special.ExtractMostSignificantBits());
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            for (; offset <= value.Length - Vector128<ushort>.Count; offset += Vector128<ushort>.Count)
            {
                var block = Vector128.LoadUnsafe(ref first, (nuint)offset);
                var special = Vector128.GreaterThan(block - Vector128.Create((ushort)' '), Vector128.Create((ushort)0xD7DF)) |
                    Vector128.Equals(block, Vector128.Create((ushort)'&')) | Vector128.Equals(block, Vector128.Create((ushort)']')) |
                    Vector128.Equals(block | Vector128.Create((ushort)2), Vector128.Create((ushort)'>'));
                if (special != Vector128<ushort>.Zero)
                    return offset + BitOperations.TrailingZeroCount(special.ExtractMostSignificantBits());
            }
        }
        if (Vector64.IsHardwareAccelerated)
        {
            for (; offset <= value.Length - Vector64<ushort>.Count; offset += Vector64<ushort>.Count)
            {
                var block = Vector64.LoadUnsafe(ref first, (nuint)offset);
                var special = Vector64.GreaterThan(block - Vector64.Create((ushort)' '), Vector64.Create((ushort)0xD7DF)) |
                    Vector64.Equals(block, Vector64.Create((ushort)'&')) | Vector64.Equals(block, Vector64.Create((ushort)']')) |
                    Vector64.Equals(block | Vector64.Create((ushort)2), Vector64.Create((ushort)'>'));
                if (special != Vector64<ushort>.Zero)
                    return offset + BitOperations.TrailingZeroCount(special.ExtractMostSignificantBits());
            }
        }
        while (offset < value.Length && IsText(value[offset])) offset++;
        return offset;
    }
}
