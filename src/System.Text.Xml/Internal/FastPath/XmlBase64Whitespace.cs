using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace System.Text.Xml.Internal;

/// <summary>Scans UTF-8 Base64 values for markup and removes only XML whitespace.</summary>
internal static class XmlBase64Whitespace
{
    // A Base64 symbol is always above '&'. A low byte can instead be
    // whitespace, a reference or invalid input. Leave validation to the caller.
    internal static int FindMarkup(ReadOnlySpan<byte> value, out int firstSpecial)
    {
        if (!Vector128.IsHardwareAccelerated && !Vector64.IsHardwareAccelerated)
        {
            int end = value.IndexOf((byte)'<');
            firstSpecial = end <= 0 ? -1 : value[..end].IndexOfAnyInRange((byte)0, (byte)'&');
            return end;
        }

        int index = IndexOfMarker(value);
        firstSpecial = -1;
        if (index < 0 || value[index] == (byte)'<') return index;

        int tail = value[(index + 1)..].IndexOf((byte)'<');
        if (tail < 0) return -1;
        firstSpecial = index;
        return index + 1 + tail;
    }

    // Retained over SearchValues<byte>: 2x-unrolled Min(a, b) <= '&' || == '<'
    // measured ~1.55x faster on AVX2 for 4-16 KiB Base64 payloads.
    private static int IndexOfMarker(ReadOnlySpan<byte> value)
    {
        // Compare one minimum per lane to rule out low bytes in both blocks.
        // A hit must be located in input order, not from the combined mask.
        if (Vector512.IsHardwareAccelerated)
        {
            if (value.Length < Vector512<byte>.Count)
                return IndexOfMarkerScalar(value);

            ref byte first = ref MemoryMarshal.GetReference(value);
            var amp = Vector512.Create((byte)'&');
            var lt = Vector512.Create((byte)'<');
            int i = 0;
            while (i <= value.Length - 2 * Vector512<byte>.Count)
            {
                var a = Vector512.LoadUnsafe(ref first, (nuint)i);
                var b = Vector512.LoadUnsafe(ref first, (nuint)(i + Vector512<byte>.Count));
                var hits = Vector512.LessThanOrEqual(Vector512.Min(a, b), amp) |
                    Vector512.Equals(a, lt) | Vector512.Equals(b, lt);
                if (hits != Vector512<byte>.Zero) break;
                i += 2 * Vector512<byte>.Count;
            }
            int last = value.Length - Vector512<byte>.Count;
            for (; i < last; i += Vector512<byte>.Count)
            {
                var block = Vector512.LoadUnsafe(ref first, (nuint)i);
                var hits = Vector512.LessThanOrEqual(block, amp) | Vector512.Equals(block, lt);
                if (hits != Vector512<byte>.Zero)
                    return i + BitOperations.TrailingZeroCount(hits.ExtractMostSignificantBits());
            }
            var tail = Vector512.LoadUnsafe(ref first, (nuint)last);
            var tailHits = Vector512.LessThanOrEqual(tail, amp) | Vector512.Equals(tail, lt);
            return tailHits != Vector512<byte>.Zero
                ? last + BitOperations.TrailingZeroCount(tailHits.ExtractMostSignificantBits())
                : -1;
        }
        if (Vector256.IsHardwareAccelerated)
        {
            if (value.Length < Vector256<byte>.Count)
                return IndexOfMarkerScalar(value);

            ref byte first = ref MemoryMarshal.GetReference(value);
            var amp = Vector256.Create((byte)'&');
            var lt = Vector256.Create((byte)'<');
            int i = 0;
            while (i <= value.Length - 2 * Vector256<byte>.Count)
            {
                var a = Vector256.LoadUnsafe(ref first, (nuint)i);
                var b = Vector256.LoadUnsafe(ref first, (nuint)(i + Vector256<byte>.Count));
                var hits = Vector256.LessThanOrEqual(Vector256.Min(a, b), amp) |
                    Vector256.Equals(a, lt) | Vector256.Equals(b, lt);
                if (hits != Vector256<byte>.Zero) break;
                i += 2 * Vector256<byte>.Count;
            }
            int last = value.Length - Vector256<byte>.Count;
            for (; i < last; i += Vector256<byte>.Count)
            {
                var block = Vector256.LoadUnsafe(ref first, (nuint)i);
                var hits = Vector256.LessThanOrEqual(block, amp) | Vector256.Equals(block, lt);
                if (hits != Vector256<byte>.Zero)
                    return i + BitOperations.TrailingZeroCount(hits.ExtractMostSignificantBits());
            }
            var tail = Vector256.LoadUnsafe(ref first, (nuint)last);
            var tailHits = Vector256.LessThanOrEqual(tail, amp) | Vector256.Equals(tail, lt);
            return tailHits != Vector256<byte>.Zero
                ? last + BitOperations.TrailingZeroCount(tailHits.ExtractMostSignificantBits())
                : -1;
        }
        if (Vector128.IsHardwareAccelerated)
        {
            if (value.Length < Vector128<byte>.Count)
                return IndexOfMarkerScalar(value);

            ref byte first = ref MemoryMarshal.GetReference(value);
            var amp = Vector128.Create((byte)'&');
            var lt = Vector128.Create((byte)'<');
            int i = 0;
            while (i <= value.Length - 2 * Vector128<byte>.Count)
            {
                var a = Vector128.LoadUnsafe(ref first, (nuint)i);
                var b = Vector128.LoadUnsafe(ref first, (nuint)(i + Vector128<byte>.Count));
                var hits = Vector128.LessThanOrEqual(Vector128.Min(a, b), amp) |
                    Vector128.Equals(a, lt) | Vector128.Equals(b, lt);
                if (hits != Vector128<byte>.Zero) break;
                i += 2 * Vector128<byte>.Count;
            }
            int last = value.Length - Vector128<byte>.Count;
            for (; i < last; i += Vector128<byte>.Count)
            {
                var block = Vector128.LoadUnsafe(ref first, (nuint)i);
                var hits = Vector128.LessThanOrEqual(block, amp) | Vector128.Equals(block, lt);
                if (hits != Vector128<byte>.Zero)
                    return i + BitOperations.TrailingZeroCount(hits.ExtractMostSignificantBits());
            }
            var tail = Vector128.LoadUnsafe(ref first, (nuint)last);
            var tailHits = Vector128.LessThanOrEqual(tail, amp) | Vector128.Equals(tail, lt);
            return tailHits != Vector128<byte>.Zero
                ? last + BitOperations.TrailingZeroCount(tailHits.ExtractMostSignificantBits())
                : -1;
        }
        if (Vector64.IsHardwareAccelerated)
        {
            if (value.Length < Vector64<byte>.Count)
                return IndexOfMarkerScalar(value);

            ref byte first = ref MemoryMarshal.GetReference(value);
            var amp = Vector64.Create((byte)'&');
            var lt = Vector64.Create((byte)'<');
            int i = 0;
            while (i <= value.Length - 2 * Vector64<byte>.Count)
            {
                var a = Vector64.LoadUnsafe(ref first, (nuint)i);
                var b = Vector64.LoadUnsafe(ref first, (nuint)(i + Vector64<byte>.Count));
                var hits = Vector64.LessThanOrEqual(Vector64.Min(a, b), amp) |
                    Vector64.Equals(a, lt) | Vector64.Equals(b, lt);
                if (hits != Vector64<byte>.Zero) break;
                i += 2 * Vector64<byte>.Count;
            }
            int last = value.Length - Vector64<byte>.Count;
            for (; i < last; i += Vector64<byte>.Count)
            {
                var block = Vector64.LoadUnsafe(ref first, (nuint)i);
                var hits = Vector64.LessThanOrEqual(block, amp) | Vector64.Equals(block, lt);
                if (hits != Vector64<byte>.Zero)
                    return i + BitOperations.TrailingZeroCount(hits.ExtractMostSignificantBits());
            }
            var tail = Vector64.LoadUnsafe(ref first, (nuint)last);
            var tailHits = Vector64.LessThanOrEqual(tail, amp) | Vector64.Equals(tail, lt);
            return tailHits != Vector64<byte>.Zero
                ? last + BitOperations.TrailingZeroCount(tailHits.ExtractMostSignificantBits())
                : -1;
        }
        return IndexOfMarkerScalar(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int IndexOfMarkerScalar(ReadOnlySpan<byte> value)
    {
        for (int i = 0; i < value.Length; i++)
            if (value[i] <= (byte)'&' || value[i] == (byte)'<') return i;
        return -1;
    }

    // Only TAB and LF are adjacent. Other controls, including VT and FF,
    // must reach the Base64 decoder so malformed inputs stay invalid.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<byte> SpaceMask(Vector512<byte> value) =>
        Vector512.LessThanOrEqual(value - Vector512.Create((byte)'\t'), Vector512<byte>.One) |
        Vector512.Equals(value, Vector512.Create((byte)'\r')) | Vector512.Equals(value, Vector512.Create((byte)' '));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<byte> SpaceMask(Vector256<byte> value) =>
        Vector256.LessThanOrEqual(value - Vector256.Create((byte)'\t'), Vector256<byte>.One) |
        Vector256.Equals(value, Vector256.Create((byte)'\r')) | Vector256.Equals(value, Vector256.Create((byte)' '));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> SpaceMask(Vector128<byte> value) =>
        Vector128.LessThanOrEqual(value - Vector128.Create((byte)'\t'), Vector128<byte>.One) |
        Vector128.Equals(value, Vector128.Create((byte)'\r')) | Vector128.Equals(value, Vector128.Create((byte)' '));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector64<byte> SpaceMask(Vector64<byte> value) =>
        Vector64.LessThanOrEqual(value - Vector64.Create((byte)'\t'), Vector64<byte>.One) |
        Vector64.Equals(value, Vector64.Create((byte)'\r')) | Vector64.Equals(value, Vector64.Create((byte)' '));

    // Retained over MemoryExtensions.CountAny(SearchValues<byte>): lane-popcount
    // measured 3x-16x faster on AVX2 across 64 B-16 KiB spans.
    internal static int WhitespaceCount(ReadOnlySpan<byte> value)
    {
        int i = 0;
        int count = 0;
        if (Vector512.IsHardwareAccelerated && value.Length - i >= Vector512<byte>.Count)
        {
            ref byte first = ref MemoryMarshal.GetReference(value);
            for (; i <= value.Length - Vector512<byte>.Count; i += Vector512<byte>.Count)
            {
                var block = Vector512.LoadUnsafe(ref first, (nuint)i);
                count += BitOperations.PopCount(SpaceMask(block).ExtractMostSignificantBits());
            }
        }
        if (Vector256.IsHardwareAccelerated && value.Length - i >= Vector256<byte>.Count)
        {
            ref byte first = ref MemoryMarshal.GetReference(value);
            for (; i <= value.Length - Vector256<byte>.Count; i += Vector256<byte>.Count)
            {
                var block = Vector256.LoadUnsafe(ref first, (nuint)i);
                count += BitOperations.PopCount(SpaceMask(block).ExtractMostSignificantBits());
            }
        }
        if (Vector128.IsHardwareAccelerated && value.Length - i >= Vector128<byte>.Count)
        {
            ref byte first = ref MemoryMarshal.GetReference(value);
            for (; i <= value.Length - Vector128<byte>.Count; i += Vector128<byte>.Count)
            {
                var block = Vector128.LoadUnsafe(ref first, (nuint)i);
                count += BitOperations.PopCount(SpaceMask(block).ExtractMostSignificantBits());
            }
        }
        if (Vector64.IsHardwareAccelerated && value.Length - i >= Vector64<byte>.Count)
        {
            ref byte first = ref MemoryMarshal.GetReference(value);
            for (; i <= value.Length - Vector64<byte>.Count; i += Vector64<byte>.Count)
            {
                var block = Vector64.LoadUnsafe(ref first, (nuint)i);
                count += BitOperations.PopCount(SpaceMask(block).ExtractMostSignificantBits());
            }
        }
        for (; i < value.Length; i++)
            if (Utf8XmlPrimitives.IsXmlSpace(value[i])) count++;
        return count;
    }

    // Scratch covers all raw bytes. Each store writes at most one input block,
    // starting at or before its original offset. Ignore any bytes past 'written'.
    internal static int RemoveSpacing(ReadOnlySpan<byte> span, Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(destination.Length, span.Length, nameof(destination));
        if (span.Overlaps(destination, out int overlapOffset) && overlapOffset > 0)
            ThrowHelper.ThrowArgumentException("Destination cannot overlap source at a positive offset.", nameof(destination));

        int written = 0;
        if (BitConverter.IsLittleEndian)
        {
            ref byte target = ref MemoryMarshal.GetReference(destination);
            if (Vector512.IsHardwareAccelerated && Avx512BW.IsSupported)
            {
                while (span.Length >= Vector512<byte>.Count)
                {
                    var block = Vector512.Create(span);
                    var spaces = SpaceMask(block);
                    ulong mask = spaces.ExtractMostSignificantBits();
                    if (mask == 0)
                    {
                        block.StoreUnsafe(ref target, (nuint)written);
                        written += Vector512<byte>.Count;
                    }
                    else if (mask != ulong.MaxValue)
                    {
                        if (Avx512Vbmi2.IsSupported)
                        {
                            var packed = Avx512Vbmi2.Compress(Vector512<byte>.Zero, ~spaces, block);
                            packed.StoreUnsafe(ref target, (nuint)written);
                            written += Vector512<byte>.Count - BitOperations.PopCount(mask);
                        }
                        else
                        {
                            var indices = Vector512.Create(Indices32((uint)mask), Indices32((uint)(mask >> 32)));
                            var packed = Avx512BW.Shuffle(block, indices);
                            written += Store32(packed.GetLower(), (uint)mask, ref target, (nuint)written);
                            written += Store32(packed.GetUpper(), (uint)(mask >> 32), ref target, (nuint)written);
                        }
                    }
                    span = span[Vector512<byte>.Count..];
                }
            }
            if (Vector256.IsHardwareAccelerated && (Avx2.IsSupported || Avx512Vbmi2.VL.IsSupported))
            {
                while (span.Length >= Vector256<byte>.Count)
                {
                    var block = Vector256.Create(span);
                    var spaces = SpaceMask(block);
                    uint mask = spaces.ExtractMostSignificantBits();
                    if (mask == 0)
                    {
                        block.StoreUnsafe(ref target, (nuint)written);
                        written += Vector256<byte>.Count;
                    }
                    else if (mask != uint.MaxValue)
                    {
                        if (Avx512Vbmi2.VL.IsSupported)
                        {
                            var packed = Avx512Vbmi2.VL.Compress(Vector256<byte>.Zero, ~spaces, block);
                            packed.StoreUnsafe(ref target, (nuint)written);
                            written += Vector256<byte>.Count - BitOperations.PopCount(mask);
                        }
                        else
                        {
                            uint loMask = (ushort)mask;
                            if (loMask == 0)
                            {
                                block.GetLower().StoreUnsafe(ref target, (nuint)written);
                                written += Vector128<byte>.Count;
                            }
                            else if (loMask != ushort.MaxValue)
                            {
                                var loPacked = Vector128.Shuffle(block.GetLower(), Indices16(loMask));
                                loPacked.GetLower().StoreUnsafe(ref target, (nuint)written);
                                loPacked.GetUpper().StoreUnsafe(ref target, (nuint)(written + 8 - BitOperations.PopCount(loMask & 255)));
                                written += Vector128<byte>.Count - BitOperations.PopCount(loMask);
                            }

                            uint hiMask = mask >> 16;
                            if (hiMask == 0)
                            {
                                block.GetUpper().StoreUnsafe(ref target, (nuint)written);
                                written += Vector128<byte>.Count;
                            }
                            else if (hiMask != ushort.MaxValue)
                            {
                                var hiPacked = Vector128.Shuffle(block.GetUpper(), Indices16(hiMask));
                                hiPacked.GetLower().StoreUnsafe(ref target, (nuint)written);
                                hiPacked.GetUpper().StoreUnsafe(ref target, (nuint)(written + 8 - BitOperations.PopCount(hiMask & 255)));
                                written += Vector128<byte>.Count - BitOperations.PopCount(hiMask);
                            }
                        }
                    }
                    span = span[Vector256<byte>.Count..];
                }
            }
            if (Vector128.IsHardwareAccelerated && (Ssse3.IsSupported || AdvSimd.Arm64.IsSupported || Avx512Vbmi2.VL.IsSupported))
            {
                while (span.Length >= Vector128<byte>.Count)
                {
                    var block = Vector128.Create(span);
                    var spaces = SpaceMask(block);
                    uint mask = spaces.ExtractMostSignificantBits();
                    if (mask == 0)
                    {
                        block.StoreUnsafe(ref target, (nuint)written);
                        written += Vector128<byte>.Count;
                    }
                    else if (mask != ushort.MaxValue)
                    {
                        if (Avx512Vbmi2.VL.IsSupported)
                        {
                            var packed = Avx512Vbmi2.VL.Compress(Vector128<byte>.Zero, ~spaces, block);
                            packed.StoreUnsafe(ref target, (nuint)written);
                            written += Vector128<byte>.Count - BitOperations.PopCount(mask);
                        }
                        else
                        {
                            var packed = Vector128.Shuffle(block, Indices16(mask));
                            packed.GetLower().StoreUnsafe(ref target, (nuint)written);
                            packed.GetUpper().StoreUnsafe(ref target, (nuint)(written + 8 - BitOperations.PopCount(mask & 255)));
                            written += Vector128<byte>.Count - BitOperations.PopCount(mask);
                        }
                    }
                    span = span[Vector128<byte>.Count..];
                }
            }
        }
        for (int i = 0; i < span.Length; i++)
            if (!Utf8XmlPrimitives.IsXmlSpace(span[i])) destination[written++] = span[i];
        return written;
    }

    // PSHUFB acts independently on 16-byte lanes. The low and high eight
    // bytes of each lane are compacted separately, then stored back to back.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Indices16(uint mask)
    {
        ulong[] codes = Shuffle.Indices;
        return Vector128.Create(codes[(byte)mask], codes[(byte)(mask >> 8)] + 0x0808080808080808UL).AsByte();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<byte> Indices32(uint mask) =>
        Vector256.Create(Indices16(mask), Indices16(mask >> 16));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Store32(Vector256<byte> packed, uint mask, ref byte target, nuint offset)
    {
        Vector128<byte> lo = packed.GetLower();
        lo.GetLower().StoreUnsafe(ref target, offset);
        lo.GetUpper().StoreUnsafe(ref target, offset + (nuint)(8 - BitOperations.PopCount(mask & 0xFF)));
        Vector128<byte> hi = packed.GetUpper();
        hi.GetLower().StoreUnsafe(ref target, offset + (nuint)(16 - BitOperations.PopCount(mask & 0xFFFF)));
        hi.GetUpper().StoreUnsafe(ref target, offset + (nuint)(24 - BitOperations.PopCount(mask & 0xFFFFFF)));
        return Vector256<byte>.Count - BitOperations.PopCount(mask);
    }

    private static class Shuffle
    {
        // One shared 2 KiB lookup for all shuffle widths. Each entry lists
        // the original indices of the non-space bytes in increasing order.
        internal static readonly ulong[] Indices = Create();

        private static ulong[] Create()
        {
            var result = new ulong[256];
            for (int mask = 0; mask < result.Length; mask++)
            {
                int shift = 0;
                for (int i = 0; i < 8; i++)
                {
                    if ((mask & (1 << i)) != 0) continue;
                    result[mask] |= (ulong)i << shift;
                    shift += 8;
                }
            }
            return result;
        }
    }
}
