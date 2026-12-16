using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace System.Text.Xml.Internal;

/// <summary>Finds the first character that needs escaping in XML text or an attribute.</summary>
internal static class XmlEscapeScan
{
    private static class Chars
    {
        internal static readonly SearchValues<char> Text = SearchValues.Create("&<>\r");
        internal static readonly SearchValues<char> Attribute = SearchValues.Create("&<>\r\"\n\t");
    }

    private static class Bytes
    {
        internal static readonly SearchValues<byte> Text = SearchValues.Create("&<>\r"u8);
        internal static readonly SearchValues<byte> Attribute = SearchValues.Create("&<>\r\"\n\t"u8);
        internal static readonly SearchValues<byte> PlainAttributeAscii = CreatePlainAttributeAscii();

        private static SearchValues<byte> CreatePlainAttributeAscii()
        {
            Span<byte> plain = stackalloc byte[0x80 - 0x20 - 4];
            int n = 0;
            for (int b = 0x20; b <= 0x7F; b++)
                if (b is not ('"' or '&' or '<' or '>'))
                    plain[n++] = (byte)b;
            return SearchValues.Create(plain);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOf(ReadOnlySpan<char> value, bool attribute)
    {
        if (Vector512.IsHardwareAccelerated && Avx512BW.IsSupported && value.Length >= Vector512<byte>.Count)
            return IndexOf512(value, attribute);
        return value.IndexOfAny(attribute ? Chars.Attribute : Chars.Text);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOf(ReadOnlySpan<byte> value, bool attribute)
    {
        if (Vector512.IsHardwareAccelerated && Avx512BW.IsSupported && value.Length >= Vector512<byte>.Count)
            return IndexOf512(value, attribute);
        return value.IndexOfAny(attribute ? Bytes.Attribute : Bytes.Text);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfNonPlainAttributeAscii(ReadOnlySpan<byte> value)
    {
        if (Vector512.IsHardwareAccelerated && Avx512BW.IsSupported && value.Length >= Vector512<byte>.Count)
            return FirstAttributeSpecial512(value);
        return value.IndexOfAnyExcept(Bytes.PlainAttributeAscii);
    }

    // A byte in a multi-byte scalar always has its high bit set, so a plain
    // ASCII suffix cannot contain part of a well-formed UTF-8 scalar.
    internal static ReadOnlySpan<byte> TrimPlainAttributeSuffix(ReadOnlySpan<byte> value)
    {
        if (!Vector512.IsHardwareAccelerated || !Avx512BW.IsSupported || value.Length < Vector512<byte>.Count)
            return value[..(value.LastIndexOfAnyExcept(Bytes.PlainAttributeAscii) + 1)];

        var lookup = Lookup(attribute: true);
        ref byte start = ref MemoryMarshal.GetReference(value);
        int offset = value.Length - Vector512<byte>.Count;
        while (true)
        {
            var hits = AttributeSpecials(Vector512.LoadUnsafe(ref start, (nuint)offset), lookup);
            if (hits != Vector512<byte>.Zero)
                return value[..(offset + BitOperations.Log2(hits.ExtractMostSignificantBits()) + 1)];
            if (offset == 0) return value[..0];
            offset = Math.Max(0, offset - Vector512<byte>.Count);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<byte> AttributeSpecials(Vector512<byte> block, Vector512<byte> lookup)
    {
        var exceptional = Vector512.GreaterThan(block - Vector512.Create((byte)' '), Vector512.Create((byte)0x5F));
        return exceptional | Vector512.Equals(block, Avx512BW.Shuffle(lookup, block));
    }

    // Non-ASCII and control bytes need validation even if they are not escapes.
    private static int FirstAttributeSpecial512(ReadOnlySpan<byte> value)
    {
        var lookup = Lookup(attribute: true);
        ref byte start = ref MemoryMarshal.GetReference(value);
        nuint last = (nuint)(value.Length - Vector512<byte>.Count);
        nuint offset = 0;
        while (true)
        {
            var hits = AttributeSpecials(Vector512.LoadUnsafe(ref start, offset), lookup);
            if (hits != Vector512<byte>.Zero)
                return (int)offset + BitOperations.TrailingZeroCount(hits.ExtractMostSignificantBits());
            if (offset == last) return -1;
            offset = Math.Min(offset + (nuint)Vector512<byte>.Count, last);
        }
    }

    // Each escapable has a distinct low nibble. Unused slots must differ from their
    // own index, including slot zero. PSHUFB returns zero for high-bit bytes.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> LookupLane(bool attribute) =>
        attribute
            ? Vector128.Create((byte)255, 0, (byte)'"', 0, 0, 0, (byte)'&', 0, 0, (byte)'\t', (byte)'\n', 0, (byte)'<', (byte)'\r', (byte)'>', 0)
            : Vector128.Create((byte)255, 0, 0, 0, 0, 0, (byte)'&', 0, 0, 0, 0, 0, (byte)'<', (byte)'\r', (byte)'>', 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<byte> Lookup(bool attribute)
    {
        var lane = LookupLane(attribute);
        var pair = Vector256.Create(lane, lane);
        return Vector512.Create(pair, pair);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<byte> Pack(ref ushort start, nuint offset)
    {
        var first = Vector512.LoadUnsafe(ref start, offset);
        var second = Vector512.LoadUnsafe(ref start, offset + (nuint)Vector512<ushort>.Count);
        // Saturation maps out-of-range UTF-16 units to 0 or 255. Neither can match.
        return Avx512BW.PackUnsignedSaturate(first.AsInt16(), second.AsInt16());
    }

    // Each escaped character already accounts for one UTF-8 byte in the caller.
    // The low nibble indexes the same table as the first-match search. Compare
    // against the character table before counting, since many bytes share a nibble.
    private static Vector128<byte> ExtraBytesLane =>
        Vector128.Create((byte)0, 0, 5, 0, 0, 0, 4, 0, 0, 4, 4, 0, 3, 4, 3, 0);

    internal static bool CanVectorizeAttributeExpansion =>
        (Vector128.IsHardwareAccelerated && (Ssse3.IsSupported || AdvSimd.Arm64.IsSupported)) ||
        (Vector256.IsHardwareAccelerated && Avx2.IsSupported) ||
        (Vector512.IsHardwareAccelerated && Avx512BW.IsSupported);

    internal static long AttributeExpansion(ReadOnlySpan<char> value) => CountExtraBytes(value);
    internal static long AttributeExpansion(ReadOnlySpan<byte> value) => CountExtraBytes(value);

    // The JIT specializes the loop for bytes or UTF-16 code units. In the latter
    // case two loads cover exactly one packed block. Lane order does not affect a sum.
    private static long CountExtraBytes<T>(ReadOnlySpan<T> value) where T : unmanaged
    {
        bool utf16 = typeof(T) == typeof(char);
        ref T start = ref MemoryMarshal.GetReference(value);
        ref byte bytes = ref Unsafe.As<T, byte>(ref start);
        ref ushort chars = ref Unsafe.As<T, ushort>(ref start);
        int i = 0;
        long total = 0;
        if (Vector512.IsHardwareAccelerated && Avx512BW.IsSupported && value.Length >= Vector512<byte>.Count)
        {
            var table = Lookup(attribute: true);
            var pair = Vector256.Create(ExtraBytesLane, ExtraBytesLane);
            var costs = Vector512.Create(pair, pair);
            var sum = Vector512<ulong>.Zero;
            for (; i <= value.Length - Vector512<byte>.Count; i += Vector512<byte>.Count)
            {
                var block = utf16 ? Pack(ref chars, (nuint)i) : Vector512.LoadUnsafe(ref bytes, (nuint)i);
                var matches = Vector512.Equals(block, Avx512BW.Shuffle(table, block));
                var extra = matches & Avx512BW.Shuffle(costs, block);
                // PSADBW produces a sum per eight bytes in separate 64-bit lanes.
                sum += Avx512BW.SumAbsoluteDifferences(extra, Vector512<byte>.Zero).AsUInt64();
            }
            total = (long)Vector512.Sum(sum);
        }
        if (Vector256.IsHardwareAccelerated && Avx2.IsSupported && i <= value.Length - Vector256<byte>.Count)
        {
            var lane = LookupLane(attribute: true);
            var table = Vector256.Create(lane, lane);
            var costs = Vector256.Create(ExtraBytesLane, ExtraBytesLane);
            var sum = Vector256<ulong>.Zero;
            for (; i <= value.Length - Vector256<byte>.Count; i += Vector256<byte>.Count)
            {
                var block = utf16
                    ? Avx2.PackUnsignedSaturate(Vector256.LoadUnsafe(ref chars, (nuint)i).AsInt16(),
                        Vector256.LoadUnsafe(ref chars, (nuint)(i + Vector256<ushort>.Count)).AsInt16())
                    : Vector256.LoadUnsafe(ref bytes, (nuint)i);
                var matches = Vector256.Equals(block, Avx2.Shuffle(table, block));
                var extra = matches & Avx2.Shuffle(costs, block);
                sum += Avx2.SumAbsoluteDifferences(extra, Vector256<byte>.Zero).AsUInt64();
            }
            total += (long)Vector256.Sum(sum);
        }
        if (Vector128.IsHardwareAccelerated && (Ssse3.IsSupported || AdvSimd.Arm64.IsSupported))
        {
            for (; i <= value.Length - Vector128<byte>.Count; i += Vector128<byte>.Count)
            {
                var block = utf16
                    ? Vector128.NarrowWithSaturation(Vector128.LoadUnsafe(ref chars, (nuint)i),
                        Vector128.LoadUnsafe(ref chars, (nuint)(i + Vector128<ushort>.Count)))
                    : Vector128.LoadUnsafe(ref bytes, (nuint)i);
                var indices = block & Vector128.Create((byte)15);
                var matches = Vector128.Equals(block, Vector128.Shuffle(LookupLane(attribute: true), indices));
                // At most 16 * 5 extra bytes, so a byte sum is sufficient.
                total += Vector128.Sum(matches & Vector128.Shuffle(ExtraBytesLane, indices));
            }
        }
        for (; i < value.Length; i++)
        {
            int c = utf16 ? Unsafe.Add(ref chars, i) : Unsafe.Add(ref bytes, i);
            total += c switch
            {
                '"' => 5,
                '&' or '\t' or '\n' or '\r' => 4,
                '<' or '>' => 3,
                _ => 0
            };
        }
        return total;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FirstMatch(Vector512<byte> block, Vector512<byte> lookup, bool packed)
    {
        var expected = Avx512BW.Shuffle(lookup, block);
        if (!Vector512.EqualsAny(block, expected)) return -1;
        var hits = Vector512.Equals(block, expected);
        if (packed)
        {
            // PACKUSWB interleaves groups of eight from each input. Restore source
            // order only on a hit so that an earlier escape always wins.
            hits = Vector512.Shuffle(hits.AsUInt64(), Vector512.Create(0UL, 2UL, 4UL, 6UL, 1UL, 3UL, 5UL, 7UL)).AsByte();
        }
        return BitOperations.TrailingZeroCount(hits.ExtractMostSignificantBits());
    }

    // Both callers prove there are at least 64 elements. Overlap the last full
    // block with an already searched prefix to stay within the input span.
    private static int IndexOf512(ReadOnlySpan<char> value, bool attribute)
    {
        var lookup = Lookup(attribute);
        ref ushort start = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(value));
        nuint last = (nuint)(value.Length - Vector512<byte>.Count);
        for (nuint offset = 0; offset < last; offset += (nuint)Vector512<byte>.Count)
        {
            int index = FirstMatch(Pack(ref start, offset), lookup, packed: true);
            if (index >= 0) return (int)offset + index;
        }
        int tail = FirstMatch(Pack(ref start, last), lookup, packed: true);
        return tail < 0 ? -1 : (int)last + tail;
    }

    private static int IndexOf512(ReadOnlySpan<byte> value, bool attribute)
    {
        var lookup = Lookup(attribute);
        ref byte start = ref MemoryMarshal.GetReference(value);
        nuint last = (nuint)(value.Length - Vector512<byte>.Count);
        for (nuint offset = 0; offset < last; offset += (nuint)Vector512<byte>.Count)
        {
            int index = FirstMatch(Vector512.LoadUnsafe(ref start, offset), lookup, packed: false);
            if (index >= 0) return (int)offset + index;
        }
        int tail = FirstMatch(Vector512.LoadUnsafe(ref start, last), lookup, packed: false);
        return tail < 0 ? -1 : (int)last + tail;
    }
}
