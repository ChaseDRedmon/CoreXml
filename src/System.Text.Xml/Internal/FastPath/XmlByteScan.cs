using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace System.Text.Xml.Internal;

/// <summary>Checks XML-specific byte restrictions. UTF-8 well-formedness is checked separately.</summary>
internal static class XmlByteScan
{
    // The three-byte sequences EF BF BE and EF BF BF are forbidden in XML 1.0.
    // Overlap consecutive blocks by two bytes so no such sequence can straddle
    // the checks. The last load is anchored to the end of the span.
    internal static bool HasNoForbiddenXmlBytes(ReadOnlySpan<byte> bytes)
    {
        ref byte start = ref MemoryMarshal.GetReference(bytes);
        if (Vector512.IsHardwareAccelerated && bytes.Length >= Vector512<byte>.Count)
        {
            nuint last = (nuint)(bytes.Length - Vector512<byte>.Count);
            for (nuint offset = 0; offset < last; offset += (nuint)(Vector512<byte>.Count - 2))
                if (!IsValidBlock(Vector512.LoadUnsafe(ref start, offset))) return false;
            return IsValidBlock(Vector512.LoadUnsafe(ref start, last));
        }
        if (Vector256.IsHardwareAccelerated && bytes.Length >= Vector256<byte>.Count)
        {
            nuint last = (nuint)(bytes.Length - Vector256<byte>.Count);
            for (nuint offset = 0; offset < last; offset += (nuint)(Vector256<byte>.Count - 2))
                if (!IsValidBlock(Vector256.LoadUnsafe(ref start, offset))) return false;
            return IsValidBlock(Vector256.LoadUnsafe(ref start, last));
        }
        if (Vector128.IsHardwareAccelerated && bytes.Length >= Vector128<byte>.Count)
        {
            nuint last = (nuint)(bytes.Length - Vector128<byte>.Count);
            for (nuint offset = 0; offset < last; offset += (nuint)(Vector128<byte>.Count - 2))
                if (!IsValidBlock(Vector128.LoadUnsafe(ref start, offset))) return false;
            return IsValidBlock(Vector128.LoadUnsafe(ref start, last));
        }
        if (Vector64.IsHardwareAccelerated && bytes.Length >= Vector64<byte>.Count)
        {
            nuint last = (nuint)(bytes.Length - Vector64<byte>.Count);
            for (nuint offset = 0; offset < last; offset += (nuint)(Vector64<byte>.Count - 2))
                if (!IsValidBlock(Vector64.LoadUnsafe(ref start, offset))) return false;
            return IsValidBlock(Vector64.LoadUnsafe(ref start, last));
        }

        // Short spans and platforms without vector acceleration.
        for (int i = 0; i < bytes.Length; i++)
        {
            if (!Utf8XmlPrimitives.IsLegalXmlByte(bytes[i])) return false;
            if (bytes[i] == 0xEF && i <= bytes.Length - 3 && bytes[i + 1] == 0xBF && bytes[i + 2] >= 0xBE)
                return false;
        }
        return true;
    }

    // Most runs contain neither controls nor an EF lead. The shifted masks
    // line up all three bytes at the position of each possible lead.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsValidBlock(Vector512<byte> bytes)
    {
        var controls = Vector512.LessThan(bytes, Vector512.Create((byte)0x20));
        var lead = Vector512.Equals(bytes, Vector512.Create((byte)0xEF));
        if ((controls | lead) == Vector512<byte>.Zero) return true;
        if (controls != Vector512<byte>.Zero)
        {
            var allowed = Vector512.LessThanOrEqual(bytes - Vector512.Create((byte)9), Vector512<byte>.One) |
                Vector512.Equals(bytes, Vector512.Create((byte)13));
            if ((controls & ~allowed) != Vector512<byte>.Zero) return false;
            if (lead == Vector512<byte>.Zero) return true;
        }
        var middle = Vector512.Equals(bytes, Vector512.Create((byte)0xBF)).ExtractMostSignificantBits();
        var last = Vector512.GreaterThanOrEqual(bytes, Vector512.Create((byte)0xBE)).ExtractMostSignificantBits();
        return (lead.ExtractMostSignificantBits() & (middle >> 1) & (last >> 2)) == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsValidBlock(Vector256<byte> bytes)
    {
        var controls = Vector256.LessThan(bytes, Vector256.Create((byte)0x20));
        var lead = Vector256.Equals(bytes, Vector256.Create((byte)0xEF));
        if ((controls | lead) == Vector256<byte>.Zero) return true;
        if (controls != Vector256<byte>.Zero)
        {
            var allowed = Vector256.LessThanOrEqual(bytes - Vector256.Create((byte)9), Vector256<byte>.One) |
                Vector256.Equals(bytes, Vector256.Create((byte)13));
            if ((controls & ~allowed) != Vector256<byte>.Zero) return false;
            if (lead == Vector256<byte>.Zero) return true;
        }
        var middle = Vector256.Equals(bytes, Vector256.Create((byte)0xBF)).ExtractMostSignificantBits();
        var last = Vector256.GreaterThanOrEqual(bytes, Vector256.Create((byte)0xBE)).ExtractMostSignificantBits();
        return (lead.ExtractMostSignificantBits() & (middle >> 1) & (last >> 2)) == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsValidBlock(Vector128<byte> bytes)
    {
        var controls = Vector128.LessThan(bytes, Vector128.Create((byte)0x20));
        var lead = Vector128.Equals(bytes, Vector128.Create((byte)0xEF));
        if ((controls | lead) == Vector128<byte>.Zero) return true;
        if (controls != Vector128<byte>.Zero)
        {
            var allowed = Vector128.LessThanOrEqual(bytes - Vector128.Create((byte)9), Vector128<byte>.One) |
                Vector128.Equals(bytes, Vector128.Create((byte)13));
            if ((controls & ~allowed) != Vector128<byte>.Zero) return false;
            if (lead == Vector128<byte>.Zero) return true;
        }
        var middle = Vector128.Equals(bytes, Vector128.Create((byte)0xBF)).ExtractMostSignificantBits();
        var last = Vector128.GreaterThanOrEqual(bytes, Vector128.Create((byte)0xBE)).ExtractMostSignificantBits();
        return (lead.ExtractMostSignificantBits() & (middle >> 1) & (last >> 2)) == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsValidBlock(Vector64<byte> bytes)
    {
        var controls = Vector64.LessThan(bytes, Vector64.Create((byte)0x20));
        var lead = Vector64.Equals(bytes, Vector64.Create((byte)0xEF));
        if ((controls | lead) == Vector64<byte>.Zero) return true;
        if (controls != Vector64<byte>.Zero)
        {
            var allowed = Vector64.LessThanOrEqual(bytes - Vector64.Create((byte)9), Vector64<byte>.One) |
                Vector64.Equals(bytes, Vector64.Create((byte)13));
            if ((controls & ~allowed) != Vector64<byte>.Zero) return false;
            if (lead == Vector64<byte>.Zero) return true;
        }
        var middle = Vector64.Equals(bytes, Vector64.Create((byte)0xBF)).ExtractMostSignificantBits();
        var last = Vector64.GreaterThanOrEqual(bytes, Vector64.Create((byte)0xBE)).ExtractMostSignificantBits();
        return (lead.ExtractMostSignificantBits() & (middle >> 1) & (last >> 2)) == 0;
    }

    private static class NameBoundaries
    {
        internal static readonly SearchValues<byte> Attribute = SearchValues.Create(" \t\r\n="u8);
        internal static readonly SearchValues<byte> OpenTag = SearchValues.Create(" \t\r\n/>"u8);
        internal static readonly SearchValues<byte> Token = SearchValues.Create(" \t\r\n/>=?"u8);
    }

    private enum NameKind { OpenTag, Token, Attribute }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfAttributeNameEnd(ReadOnlySpan<byte> value) =>
        Vector512.IsHardwareAccelerated && Avx512BW.IsSupported && value.Length >= Vector512<byte>.Count
            ? NameEnd512(value, NameKind.Attribute)
            : value.IndexOfAny(NameBoundaries.Attribute);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfOpenNameEnd(ReadOnlySpan<byte> value) =>
        Vector512.IsHardwareAccelerated && Avx512BW.IsSupported && value.Length >= Vector512<byte>.Count
            ? NameEnd512(value, NameKind.OpenTag)
            : value.IndexOfAny(NameBoundaries.OpenTag);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfTokenNameEnd(ReadOnlySpan<byte> value) =>
        Vector512.IsHardwareAccelerated && Avx512BW.IsSupported && value.Length >= Vector512<byte>.Count
            ? NameEnd512(value, NameKind.Token)
            : value.IndexOfAny(NameBoundaries.Token);

    private static int NameEnd512(ReadOnlySpan<byte> value, NameKind kind)
    {
        // Each opening-tag delimiter has a different low nibble. An attribute
        // name ends only at XML whitespace or '='. Leave malformed '/' and '>'
        // in the name for validation. '=' and '?' collide with CR and '/'.
        var row = Vector128.Create((byte)' ', 255, 255, 255, 255, 255, 255, 255,
            255, (byte)'\t', (byte)'\n', 255, 255, (byte)'\r', (byte)'>', (byte)'/');
        if (kind == NameKind.Attribute)
            row = row.WithElement(14, (byte)255).WithElement(15, (byte)255);
        var pair = Vector256.Create(row, row);
        var table = Vector512.Create(pair, pair);
        ref byte first = ref MemoryMarshal.GetReference(value);
        int last = value.Length - Vector512<byte>.Count;
        int offset = 0;
        while (true)
        {
            var block = Vector512.LoadUnsafe(ref first, (nuint)offset);
            var hits = Vector512.Equals(block, Avx512BW.Shuffle(table, block));
            if (kind != NameKind.OpenTag)
                hits |= Vector512.Equals(block, Vector512.Create((byte)'='));
            if (kind == NameKind.Token)
                hits |= Vector512.Equals(block, Vector512.Create((byte)'?'));
            if (hits != Vector512<byte>.Zero)
                return offset + BitOperations.TrailingZeroCount(hits.ExtractMostSignificantBits());
            if (offset == last) return -1;
            offset = Math.Min(offset + Vector512<byte>.Count, last);
        }
    }

    // Four-value ASCII searches currently use at most 256 bits on x64. Use
    // wider blocks when enabled, and retain SearchValues for shorter inputs.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfSpace(ReadOnlySpan<byte> value) =>
        Vector512.IsHardwareAccelerated && value.Length >= Vector512<byte>.Count
            ? Find512(value, (byte)' ', except: false)
            : value.IndexOfAny(Utf8XmlPrimitives.XmlWhitespaceBytes);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfAttributeSpecial(ReadOnlySpan<byte> value) =>
        Vector512.IsHardwareAccelerated && value.Length >= Vector512<byte>.Count
            ? Find512(value, (byte)'&', except: false)
            : value.IndexOfAny(Utf8XmlPrimitives.AttrSpecialBytes);

    internal static int IndexOfNonSpace(ReadOnlySpan<byte> value)
    {
        if (value.Length < 8)
        {
            for (int i = 0; i < value.Length; i++)
                if (!Utf8XmlPrimitives.IsXmlSpace(value[i])) return i;
            return -1;
        }
        // XML S has four distinct low nibbles. PSHUFB / ARM64 TBL picks the one possible
        // match per byte. High-bit bytes yield zero, so even 0xFF cannot match an unused
        // slot. Compare the whole byte after lookup.
        var row = Vector128.Create((byte)' ', 255, 255, 255, 255, 255, 255, 255,
            255, (byte)'\t', (byte)'\n', 255, 255, (byte)'\r', 255, 255);
        ref byte first = ref MemoryMarshal.GetReference(value);
        if (Vector512.IsHardwareAccelerated && value.Length >= Vector512<byte>.Count)
        {
            if (Avx512BW.IsSupported)
            {
                var pair = Vector256.Create(row, row);
                var table512 = Vector512.Create(pair, pair);
                int last = value.Length - Vector512<byte>.Count;
                int pos = 0;
                while (true)
                {
                    var block = Vector512.LoadUnsafe(ref first, (nuint)pos);
                    ulong miss = ~Vector512.Equals(block, Avx512BW.Shuffle(table512, block)).ExtractMostSignificantBits();
                    if (miss != 0) return pos + BitOperations.TrailingZeroCount(miss);
                    if (pos == last) return -1;
                    pos = Math.Min(pos + Vector512<byte>.Count, last);
                }
            }
            return Find512(value, (byte)' ', except: true);
        }
        if (!Vector128.IsHardwareAccelerated || !(Ssse3.IsSupported || AdvSimd.Arm64.IsSupported))
            return value.IndexOfAnyExcept(Utf8XmlPrimitives.XmlWhitespaceBytes);

        int offset = 0;
        if (Vector256.IsHardwareAccelerated && Avx2.IsSupported)
        {
            var table = Vector256.Create(row, row);
            while (offset <= value.Length - Vector256<byte>.Count)
            {
                var block = Vector256.LoadUnsafe(ref first, (nuint)offset);
                uint miss = ~Vector256.Equals(block, Avx2.Shuffle(table, block)).ExtractMostSignificantBits();
                if (miss != 0) return offset + BitOperations.TrailingZeroCount(miss);
                offset += Vector256<byte>.Count;
            }
        }
        while (offset <= value.Length - Vector128<byte>.Count)
        {
            var block = Vector128.LoadUnsafe(ref first, (nuint)offset);
            var matched = Ssse3.IsSupported
                ? Ssse3.Shuffle(row, block)
                : AdvSimd.Arm64.VectorTableLookup(row, block & Vector128.Create((byte)0x8F));
            uint miss = ~Vector128.Equals(block, matched).ExtractMostSignificantBits() & 0xFFFF;
            if (miss != 0) return offset + BitOperations.TrailingZeroCount(miss);
            offset += Vector128<byte>.Count;
        }
        for (; offset < value.Length; offset++)
            if (!Utf8XmlPrimitives.IsXmlSpace(value[offset])) return offset;
        return -1;
    }

    // TAB, LF, CR and either space (markup) or ampersand (attribute input).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Match512(Vector512<byte> block, byte fourth)
    {
        var hits = Vector512.LessThanOrEqual(block - Vector512.Create((byte)'\t'), Vector512<byte>.One) |
            Vector512.Equals(block, Vector512.Create((byte)'\r')) | Vector512.Equals(block, Vector512.Create(fourth));
        return hits.ExtractMostSignificantBits();
    }

    private static int Find512(ReadOnlySpan<byte> value, byte fourth, bool except)
    {
        ref byte first = ref MemoryMarshal.GetReference(value);
        ulong flip = except ? ulong.MaxValue : 0;
        int last = value.Length - Vector512<byte>.Count;
        int offset = 0;
        while (true)
        {
            ulong mask = Match512(Vector512.LoadUnsafe(ref first, (nuint)offset), fourth) ^ flip;
            if (mask != 0) return offset + BitOperations.TrailingZeroCount(mask);
            if (offset == last) return -1;
            offset = Math.Min(offset + Vector512<byte>.Count, last);
        }
    }

    internal static int LastIndexOfNonSpace(ReadOnlySpan<byte> value)
    {
        if (Vector512.IsHardwareAccelerated && value.Length >= Vector512<byte>.Count)
        {
            ref byte first = ref MemoryMarshal.GetReference(value);
            int offset = value.Length - Vector512<byte>.Count;
            while (true)
            {
                ulong mask = ~Match512(Vector512.LoadUnsafe(ref first, (nuint)offset), (byte)' ');
                if (mask != 0) return offset + Vector512<byte>.Count - 1 - BitOperations.LeadingZeroCount(mask);
                if (offset == 0) return -1;
                offset = Math.Max(0, offset - Vector512<byte>.Count);
            }
        }
        return value.LastIndexOfAnyExcept(Utf8XmlPrimitives.XmlWhitespaceBytes);
    }
}
