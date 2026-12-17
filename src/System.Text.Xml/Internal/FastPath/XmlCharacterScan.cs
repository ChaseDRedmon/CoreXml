using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace System.Text.Xml.Internal;

/// <summary>Shared accelerated scans for XML character validation and UTF-8 reader quotas.</summary>
internal static class XmlCharacterScan
{
    // Unsigned subtraction folds both ends of a character range into one comparison.
    private const ushort Space = 0x20;
    private const ushort LastLegal = 0xFFFD - Space;
    private const ushort Tab = 9;
    private const ushort Cr = 13;
    private const ushort SurrogateStart = 0xD800;
    private const ushort SurrogateMask = 0xF800;
    private const ushort HighTag = SurrogateStart >> 10;
    private const ushort LowTag = 0xDC00 >> 10;

    // Everything before the returned offset is valid and ends at a scalar boundary.
    // The caller handles any unproven suffix, including the first invalid character.
    internal static int ValidPrefixLength(ReadOnlySpan<char> text)
    {
        if (!Vector128.IsHardwareAccelerated && !Vector64.IsHardwareAccelerated) return 0;
        ReadOnlySpan<ushort> units = MemoryMarshal.Cast<char, ushort>(text);
        int offset = 0;
        if (units.Length >= 64)
        {
            // The runtime can skip a printable run without inspecting surrogate or whitespace masks.
            offset = units.IndexOfAnyExceptInRange(Space, (ushort)0xD7FF);
            if (offset < 0) return text.Length;
        }

        // Keep the next address independent of the masks on the normal full-block path.
        // A final high surrogate is the only lane that can need a second look.
        ref ushort start = ref MemoryMarshal.GetReference(units);
        if (Vector512.IsHardwareAccelerated)
        {
            for (; units.Length - offset >= Vector512<ushort>.Count; offset += Vector512<ushort>.Count)
            {
                int count = ValidLength(Vector512.LoadUnsafe(ref start, (nuint)offset));
                if (count != Vector512<ushort>.Count)
                {
                    if (count == 0) return offset;
                    offset--;
                }
            }
        }
        if (Vector256.IsHardwareAccelerated)
        {
            for (; units.Length - offset >= Vector256<ushort>.Count; offset += Vector256<ushort>.Count)
            {
                int count = ValidLength(Vector256.LoadUnsafe(ref start, (nuint)offset));
                if (count != Vector256<ushort>.Count)
                {
                    if (count == 0) return offset;
                    offset--;
                }
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            for (; units.Length - offset >= Vector128<ushort>.Count; offset += Vector128<ushort>.Count)
            {
                int count = ValidLength(Vector128.LoadUnsafe(ref start, (nuint)offset));
                if (count != Vector128<ushort>.Count)
                {
                    if (count == 0) return offset;
                    offset--;
                }
            }
        }
        if (Vector64.IsHardwareAccelerated)
        {
            for (; units.Length - offset >= Vector64<ushort>.Count; offset += Vector64<ushort>.Count)
            {
                int count = ValidLength(Vector64.LoadUnsafe(ref start, (nuint)offset));
                if (count != Vector64<ushort>.Count)
                {
                    if (count == 0) return offset;
                    offset--;
                }
            }
        }

        while (offset < text.Length && (text[offset] is '\t' or '\n' or '\r' or >= ' ' and <= '\uD7FF' or >= '\uE000' and <= '\uFFFD'))
            offset++;
        return offset;
    }

    // A low surrogate must immediately follow a high surrogate. Leave a high in the last
    // lane for the next block (or the scalar suffix), so a pair is never split at handoff.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int PairedLength(int width, ulong high, ulong low)
    {
        ulong lanes = (1UL << width) - 1;
        if (((high << 1) & lanes) != low) return 0;
        return width - (int)(high >> (width - 1));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int ValidLength(Vector512<ushort> units)
    {
        var shifted = units - Vector512.Create(Space);
        var forbidden = Vector512.GreaterThan(shifted, Vector512.Create(LastLegal));
        if (forbidden != Vector512<ushort>.Zero)
        {
            var allowed = Vector512.LessThanOrEqual(units - Vector512.Create(Tab), Vector512<ushort>.One) |
                Vector512.Equals(units, Vector512.Create(Cr));
            if ((forbidden & ~allowed) != Vector512<ushort>.Zero) return 0;
        }
        if (!Vector512.EqualsAny(units & Vector512.Create(SurrogateMask), Vector512.Create(SurrogateStart))) return Vector512<ushort>.Count;
        var tags = units >>> 10;
        return PairedLength(Vector512<ushort>.Count,
            Vector512.Equals(tags, Vector512.Create(HighTag)).ExtractMostSignificantBits(),
            Vector512.Equals(tags, Vector512.Create(LowTag)).ExtractMostSignificantBits());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int ValidLength(Vector256<ushort> units)
    {
        var shifted = units - Vector256.Create(Space);
        var forbidden = Vector256.GreaterThan(shifted, Vector256.Create(LastLegal));
        if (forbidden != Vector256<ushort>.Zero)
        {
            var allowed = Vector256.LessThanOrEqual(units - Vector256.Create(Tab), Vector256<ushort>.One) |
                Vector256.Equals(units, Vector256.Create(Cr));
            if ((forbidden & ~allowed) != Vector256<ushort>.Zero) return 0;
        }
        if (!Vector256.EqualsAny(units & Vector256.Create(SurrogateMask), Vector256.Create(SurrogateStart))) return Vector256<ushort>.Count;
        var tags = units >>> 10;
        return PairedLength(Vector256<ushort>.Count,
            Vector256.Equals(tags, Vector256.Create(HighTag)).ExtractMostSignificantBits(),
            Vector256.Equals(tags, Vector256.Create(LowTag)).ExtractMostSignificantBits());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int ValidLength(Vector128<ushort> units)
    {
        var shifted = units - Vector128.Create(Space);
        var forbidden = Vector128.GreaterThan(shifted, Vector128.Create(LastLegal));
        if (forbidden != Vector128<ushort>.Zero)
        {
            var allowed = Vector128.LessThanOrEqual(units - Vector128.Create(Tab), Vector128<ushort>.One) |
                Vector128.Equals(units, Vector128.Create(Cr));
            if ((forbidden & ~allowed) != Vector128<ushort>.Zero) return 0;
        }
        if (!Vector128.EqualsAny(units & Vector128.Create(SurrogateMask), Vector128.Create(SurrogateStart))) return Vector128<ushort>.Count;
        var tags = units >>> 10;
        return PairedLength(Vector128<ushort>.Count,
            Vector128.Equals(tags, Vector128.Create(HighTag)).ExtractMostSignificantBits(),
            Vector128.Equals(tags, Vector128.Create(LowTag)).ExtractMostSignificantBits());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int ValidLength(Vector64<ushort> units)
    {
        var shifted = units - Vector64.Create(Space);
        var forbidden = Vector64.GreaterThan(shifted, Vector64.Create(LastLegal));
        if (forbidden != Vector64<ushort>.Zero)
        {
            var allowed = Vector64.LessThanOrEqual(units - Vector64.Create(Tab), Vector64<ushort>.One) |
                Vector64.Equals(units, Vector64.Create(Cr));
            if ((forbidden & ~allowed) != Vector64<ushort>.Zero) return 0;
        }
        if (!Vector64.EqualsAny(units & Vector64.Create(SurrogateMask), Vector64.Create(SurrogateStart))) return Vector64<ushort>.Count;
        var tags = units >>> 10;
        return PairedLength(Vector64<ushort>.Count,
            Vector64.Equals(tags, Vector64.Create(HighTag)).ExtractMostSignificantBits(),
            Vector64.Equals(tags, Vector64.Create(LowTag)).ExtractMostSignificantBits());
    }

    // For already validated UTF-8, count each leading byte once, and four-byte leads twice.
    // The caller starts from the byte length. Each block contributes independently.
    // Widen before subtracting so a negative adjustment needs no extra sign extension.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long Utf16Adjustment(Vector512<byte> bytes) =>
        (long)Vector512.Count(bytes & Vector512.Create((byte)0xF0), (byte)0xF0) -
        Vector512.Count(bytes & Vector512.Create((byte)0xC0), (byte)0x80);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long Utf16Adjustment(Vector256<byte> bytes) =>
        (long)Vector256.Count(bytes & Vector256.Create((byte)0xF0), (byte)0xF0) -
        Vector256.Count(bytes & Vector256.Create((byte)0xC0), (byte)0x80);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long Utf16Adjustment(Vector128<byte> bytes) =>
        (long)Vector128.Count(bytes & Vector128.Create((byte)0xF0), (byte)0xF0) -
        Vector128.Count(bytes & Vector128.Create((byte)0xC0), (byte)0x80);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long Utf16Adjustment(Vector64<byte> bytes) =>
        (long)Vector64.Count(bytes & Vector64.Create((byte)0xF0), (byte)0xF0) -
        Vector64.Count(bytes & Vector64.Create((byte)0xC0), (byte)0x80);

    // Count adjacent CR/LF pairs using a single vector load per block and a
    // one-bit trailing-CR carry so pairs crossing lane boundaries are counted once.
    internal static int CountCrLf(ReadOnlySpan<char> value)
    {
        ref ushort first = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(value));
        int i = 0, count = 0;
        uint prevCr = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i <= value.Length - Vector512<ushort>.Count; i += Vector512<ushort>.Count)
            {
                var block = Vector512.LoadUnsafe(ref first, (nuint)i);
                uint cr = (uint)Vector512.Equals(block, Vector512.Create((ushort)'\r')).ExtractMostSignificantBits();
                uint lf = (uint)Vector512.Equals(block, Vector512.Create((ushort)'\n')).ExtractMostSignificantBits();
                count += BitOperations.PopCount(((cr << 1) | prevCr) & lf);
                prevCr = cr >>> 31;
            }
        }
        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= value.Length - Vector256<ushort>.Count; i += Vector256<ushort>.Count)
            {
                var block = Vector256.LoadUnsafe(ref first, (nuint)i);
                uint cr = Vector256.Equals(block, Vector256.Create((ushort)'\r')).ExtractMostSignificantBits();
                uint lf = Vector256.Equals(block, Vector256.Create((ushort)'\n')).ExtractMostSignificantBits();
                count += BitOperations.PopCount(((cr << 1) | prevCr) & lf);
                prevCr = (cr >>> 15) & 1u;
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= value.Length - Vector128<ushort>.Count; i += Vector128<ushort>.Count)
            {
                var block = Vector128.LoadUnsafe(ref first, (nuint)i);
                uint cr = Vector128.Equals(block, Vector128.Create((ushort)'\r')).ExtractMostSignificantBits();
                uint lf = Vector128.Equals(block, Vector128.Create((ushort)'\n')).ExtractMostSignificantBits();
                count += BitOperations.PopCount(((cr << 1) | prevCr) & lf);
                prevCr = (cr >>> 7) & 1u;
            }
        }
        if (Vector64.IsHardwareAccelerated)
        {
            for (; i <= value.Length - Vector64<ushort>.Count; i += Vector64<ushort>.Count)
            {
                var block = Vector64.LoadUnsafe(ref first, (nuint)i);
                uint cr = Vector64.Equals(block, Vector64.Create((ushort)'\r')).ExtractMostSignificantBits();
                uint lf = Vector64.Equals(block, Vector64.Create((ushort)'\n')).ExtractMostSignificantBits();
                count += BitOperations.PopCount(((cr << 1) | prevCr) & lf);
                prevCr = (cr >>> 3) & 1u;
            }
        }
        for (; i < value.Length; i++)
        {
            char c = value[i];
            if (prevCr != 0 && c == '\n') count++;
            prevCr = c == '\r' ? 1u : 0u;
        }
        return count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfSpace(ReadOnlySpan<char> value) =>
        Vector512.IsHardwareAccelerated && value.Length >= Vector512<ushort>.Count
            ? FindSpace512(value, except: false)
            : value.IndexOfAny(Utf8XmlPrimitives.XmlWhitespaceChars);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfNonSpace(ReadOnlySpan<char> value)
    {
        // Short indentation strings often contain only one line break and a few spaces.
        if (value.Length < Vector128<ushort>.Count)
        {
            for (int i = 0; i < value.Length; i++)
                if (!Utf8XmlPrimitives.IsXmlSpace(value[i])) return i;
            return -1;
        }
        return Vector512.IsHardwareAccelerated && value.Length >= Vector512<ushort>.Count
            ? FindSpace512(value, except: true)
            : value.IndexOfAnyExcept(Utf8XmlPrimitives.XmlWhitespaceChars);
    }

    // XML S is TAB, LF, CR and space. NEL and other Unicode whitespace are text.
    private static int FindSpace512(ReadOnlySpan<char> value, bool except)
    {
        ref ushort first = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(value));
        uint flip = except ? uint.MaxValue : 0;
        int last = value.Length - Vector512<ushort>.Count;
        int offset = 0;
        while (true)
        {
            var block = Vector512.LoadUnsafe(ref first, (nuint)offset);
            var hits = Vector512.LessThanOrEqual(block - Vector512.Create((ushort)'\t'), Vector512<ushort>.One) |
                Vector512.Equals(block, Vector512.Create((ushort)'\r')) | Vector512.Equals(block, Vector512.Create((ushort)' '));
            uint mask = (uint)hits.ExtractMostSignificantBits() ^ flip;
            if (mask != 0) return offset + BitOperations.TrailingZeroCount(mask);
            if (offset == last) return -1;
            offset = Math.Min(offset + Vector512<ushort>.Count, last);
        }
    }
}
