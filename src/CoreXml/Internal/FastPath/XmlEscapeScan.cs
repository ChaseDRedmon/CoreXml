using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace CoreXml.Internal;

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
        internal static readonly SearchValues<byte> PlainTextAscii = CreatePlainTextAscii();
        internal static readonly SearchValues<byte> PlainAttributeAscii = CreatePlainAttributeAscii();

        private static SearchValues<byte> CreatePlainTextAscii()
        {
            StackBuffer128<byte> plainStorage = default;
            Span<byte> plain = plainStorage.AsSpan(2 + 0x80 - 0x20 - 3);
            plain[0] = (byte)'\t';
            plain[1] = (byte)'\n';
            int n = 2;
            for (int b = 0x20; b <= 0x7F; b++)
                if (b is not ('&' or '<' or '>'))
                    plain[n++] = (byte)b;
            return SearchValues.Create(plain);
        }

        private static SearchValues<byte> CreatePlainAttributeAscii()
        {
            StackBuffer128<byte> plainStorage = default;
            Span<byte> plain = plainStorage.AsSpan(0x80 - 0x20 - 4);
            int n = 0;
            for (int b = 0x20; b <= 0x7F; b++)
                if (b is not ('"' or '&' or '<' or '>'))
                    plain[n++] = (byte)b;
            return SearchValues.Create(plain);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOf(ReadOnlySpan<char> value, bool attribute) =>
        value.IndexOfAny(attribute ? Chars.Attribute : Chars.Text);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOf(ReadOnlySpan<byte> value, bool attribute) =>
        value.IndexOfAny(attribute ? Bytes.Attribute : Bytes.Text);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfNonPlainTextAscii(ReadOnlySpan<byte> value) =>
        value.IndexOfAnyExcept(Bytes.PlainTextAscii);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfNonPlainAttributeAscii(ReadOnlySpan<byte> value) =>
        value.IndexOfAnyExcept(Bytes.PlainAttributeAscii);

    // A byte in a multi-byte scalar always has its high bit set, so a plain
    // ASCII suffix cannot contain part of a well-formed UTF-8 scalar.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ReadOnlySpan<byte> TrimPlainAttributeSuffix(ReadOnlySpan<byte> value) =>
        value[..(value.LastIndexOfAnyExcept(Bytes.PlainAttributeAscii) + 1)];

    // Each attribute escapable has a distinct low nibble. Unused slots must differ from their
    // own index, including slot zero. PSHUFB returns zero for high-bit bytes.
    private static Vector128<byte> AttributeLookupLane =>
        Vector128.Create(255, 0, (byte)'"', 0, 0, 0, (byte)'&', 0, 0, (byte)'\t', (byte)'\n', 0, (byte)'<', (byte)'\r', (byte)'>', 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<byte> Pack(ReadOnlySpan<ushort> units, int offset)
    {
        var first = Vector512.Create(units[offset..]);
        var second = Vector512.Create(units[(offset + Vector512<ushort>.Count)..]);
        // Saturation maps out-of-range UTF-16 units to 0 or 255. Neither can match.
        return Avx512BW.PackUnsignedSaturate(first.AsInt16(), second.AsInt16());
    }

    // Each escaped character already accounts for one UTF-8 byte in the caller.
    // The low nibble indexes AttributeLookupLane. Compare against the character table
    // before counting, since many bytes share a nibble.
    private static Vector128<byte> ExtraBytesLane =>
        Vector128.Create((byte)0, 0, 5, 0, 0, 0, 4, 0, 0, 4, 4, 0, 3, 4, 3, 0);

    internal static bool CanVectorizeAttributeExpansion =>
        (Vector128.IsHardwareAccelerated && (Ssse3.IsSupported || AdvSimd.Arm64.IsSupported)) ||
        (Vector256.IsHardwareAccelerated && Avx2.IsSupported) ||
        (Vector512.IsHardwareAccelerated && Avx512BW.IsSupported);

    // Two UTF-16 loads cover one packed byte block. Lane order does not affect a sum.
    internal static long AttributeExpansion(ReadOnlySpan<char> value)
    {
        ReadOnlySpan<ushort> units = MemoryMarshal.Cast<char, ushort>(value);
        int i = 0;
        long total = 0;
        if (Vector512.IsHardwareAccelerated && Avx512BW.IsSupported)
        {
            if (units.Length >= Vector512<byte>.Count)
            {
                var lookupPair = Vector256.Create(AttributeLookupLane, AttributeLookupLane);
                var table = Vector512.Create(lookupPair, lookupPair);
                var pair = Vector256.Create(ExtraBytesLane, ExtraBytesLane);
                var costs = Vector512.Create(pair, pair);
                var sum = Vector512<ulong>.Zero;
                for (; i <= units.Length - Vector512<byte>.Count; i += Vector512<byte>.Count)
                {
                    var block = Pack(units, i);
                    var matches = Vector512.Equals(block, Avx512BW.Shuffle(table, block));
                    var extra = matches & Avx512BW.Shuffle(costs, block);
                    // PSADBW produces a sum per eight bytes in separate 64-bit lanes.
                    sum += Avx512BW.SumAbsoluteDifferences(extra, Vector512<byte>.Zero).AsUInt64();
                }
                total = (long)Vector512.Sum(sum);
            }
        }
        else if (Vector256.IsHardwareAccelerated && Avx2.IsSupported)
        {
            if (units.Length >= Vector256<byte>.Count)
            {
                var table = Vector256.Create(AttributeLookupLane, AttributeLookupLane);
                var costs = Vector256.Create(ExtraBytesLane, ExtraBytesLane);
                var sum = Vector256<ulong>.Zero;
                for (; i <= units.Length - Vector256<byte>.Count; i += Vector256<byte>.Count)
                {
                    var block = Avx2.PackUnsignedSaturate(
                        Vector256.Create(units[i..]).AsInt16(),
                        Vector256.Create(units[(i + Vector256<ushort>.Count)..]).AsInt16());
                    var matches = Vector256.Equals(block, Avx2.Shuffle(table, block));
                    var extra = matches & Avx2.Shuffle(costs, block);
                    sum += Avx2.SumAbsoluteDifferences(extra, Vector256<byte>.Zero).AsUInt64();
                }
                total = (long)Vector256.Sum(sum);
            }
        }
        else if (Vector128.IsHardwareAccelerated && (Ssse3.IsSupported || AdvSimd.Arm64.IsSupported))
        {
            if (units.Length >= Vector128<byte>.Count)
            {
                var lookup = AttributeLookupLane;
                var costs = ExtraBytesLane;
                var nibbleMask = Vector128.Create((byte)15);
                for (; i <= units.Length - Vector128<byte>.Count; i += Vector128<byte>.Count)
                {
                    var block = Vector128.NarrowWithSaturation(
                        Vector128.Create(units[i..]),
                        Vector128.Create(units[(i + Vector128<ushort>.Count)..]));
                    var indices = block & nibbleMask;
                    var matches = Vector128.Equals(block, Vector128.Shuffle(lookup, indices));
                    // At most 16 * 5 extra bytes, so a byte sum is sufficient.
                    total += Vector128.Sum(matches & Vector128.Shuffle(costs, indices));
                }
            }
        }
        for (; i < value.Length; i++)
        {
            total += ExtraBytesFor(value[i]);
        }
        return total;
    }

    internal static long AttributeExpansion(ReadOnlySpan<byte> value)
    {
        int i = 0;
        long total = 0;
        if (Vector512.IsHardwareAccelerated && Avx512BW.IsSupported)
        {
            if (value.Length >= Vector512<byte>.Count)
            {
                var lookupPair = Vector256.Create(AttributeLookupLane, AttributeLookupLane);
                var table = Vector512.Create(lookupPair, lookupPair);
                var pair = Vector256.Create(ExtraBytesLane, ExtraBytesLane);
                var costs = Vector512.Create(pair, pair);
                var sum = Vector512<ulong>.Zero;
                for (; i <= value.Length - Vector512<byte>.Count; i += Vector512<byte>.Count)
                {
                    var block = Vector512.Create(value[i..]);
                    var matches = Vector512.Equals(block, Avx512BW.Shuffle(table, block));
                    var extra = matches & Avx512BW.Shuffle(costs, block);
                    // PSADBW produces a sum per eight bytes in separate 64-bit lanes.
                    sum += Avx512BW.SumAbsoluteDifferences(extra, Vector512<byte>.Zero).AsUInt64();
                }
                total = (long)Vector512.Sum(sum);
            }
        }
        else if (Vector256.IsHardwareAccelerated && Avx2.IsSupported)
        {
            if (value.Length >= Vector256<byte>.Count)
            {
                var table = Vector256.Create(AttributeLookupLane, AttributeLookupLane);
                var costs = Vector256.Create(ExtraBytesLane, ExtraBytesLane);
                var sum = Vector256<ulong>.Zero;
                for (; i <= value.Length - Vector256<byte>.Count; i += Vector256<byte>.Count)
                {
                    var block = Vector256.Create(value[i..]);
                    var matches = Vector256.Equals(block, Avx2.Shuffle(table, block));
                    var extra = matches & Avx2.Shuffle(costs, block);
                    sum += Avx2.SumAbsoluteDifferences(extra, Vector256<byte>.Zero).AsUInt64();
                }
                total = (long)Vector256.Sum(sum);
            }
        }
        else if (Vector128.IsHardwareAccelerated && (Ssse3.IsSupported || AdvSimd.Arm64.IsSupported))
        {
            if (value.Length >= Vector128<byte>.Count)
            {
                var lookup = AttributeLookupLane;
                var costs = ExtraBytesLane;
                var nibbleMask = Vector128.Create((byte)15);
                for (; i <= value.Length - Vector128<byte>.Count; i += Vector128<byte>.Count)
                {
                    var block = Vector128.Create(value[i..]);
                    var indices = block & nibbleMask;
                    var matches = Vector128.Equals(block, Vector128.Shuffle(lookup, indices));
                    // At most 16 * 5 extra bytes, so a byte sum is sufficient.
                    total += Vector128.Sum(matches & Vector128.Shuffle(costs, indices));
                }
            }
        }
        for (; i < value.Length; i++)
        {
            total += ExtraBytesFor(value[i]);
        }
        return total;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ExtraBytesFor(int c) => c switch
    {
        '"' => 5,
        '&' or '\t' or '\n' or '\r' => 4,
        '<' or '>' => 3,
        _ => 0
    };
}
