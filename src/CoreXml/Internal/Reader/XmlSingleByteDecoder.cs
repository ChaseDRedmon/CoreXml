using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using System.Text;

namespace CoreXml.Internal.Reader;

/// <summary>Widens the two optional single-byte input encodings into the reader's character buffer.</summary>
internal static class XmlSingleByteDecoder
{
    // Declarations, transport encoding selection and XML character validation
    // remain with their existing owners. Latin-1 delegates directly to .NET's
    // vectorized Encoding.Latin1.GetChars; Windows-1252 uses SIMD when buffers
    // are disjoint on little-endian SSSE3/Arm64 hosts and falls back safely otherwise.
    internal static int Decode(ReadOnlySpan<byte> source, Span<char> destination, bool windows1252)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(destination.Length, source.Length, nameof(destination));

        if (source.Overlaps(MemoryMarshal.AsBytes(destination)))
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(source.Length);
            try
            {
                source.CopyTo(rented);
                return Decode(rented.AsSpan(0, source.Length), destination, windows1252);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        if (!windows1252)
        {
            return Encoding.Latin1.GetChars(source, destination);
        }

        if (!BitConverter.IsLittleEndian ||
            !Vector128.IsHardwareAccelerated ||
            source.Length < Vector128<byte>.Count ||
            !(Ssse3.IsSupported || AdvSimd.Arm64.IsSupported) ||
            !Windows.CanWiden)
        {
            return XmlTranscodingReadStream.Windows1252.GetChars(source, destination);
        }

        ref byte first = ref MemoryMarshal.GetReference(source);
        ref ushort target = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(destination));
        int i = 0;
        if (Vector512.IsHardwareAccelerated && Avx512BW.IsSupported)
        {
            for (; i <= source.Length - Vector256<byte>.Count; i += Vector256<byte>.Count)
            {
                var block = Vector256.LoadUnsafe(ref first, (nuint)i);
                var words = Avx512BW.ConvertToVector512Int16(block).AsUInt16();
                MapWindows(words).StoreUnsafe(ref target, (nuint)i);
            }
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector256<byte>.Count; i += Vector256<byte>.Count)
            {
                var block = Vector256.LoadUnsafe(ref first, (nuint)i);
                // CP1252 differs from Latin-1 only in 80..9F. Use lane-local
                // lookups only when the block actually contains such bytes.
                if (Vector256.EqualsAny(block & Vector256.Create((byte)0xE0), Vector256.Create((byte)0x80)))
                {
                    if (Avx2.IsSupported)
                    {
                        MapWindows256(block, ref target, (nuint)i);
                    }
                    else
                    {
                        MapWindows(block.GetLower(), ref target, (nuint)i);
                        MapWindows(block.GetUpper(), ref target, (nuint)(i + 16));
                    }
                }
                else
                {
                    var (lo, hi) = Vector256.Widen(block);
                    lo.StoreUnsafe(ref target, (nuint)i);
                    hi.StoreUnsafe(ref target, (nuint)(i + 16));
                }
            }
        }

        // An overlapping final load stays inside both spans, including a
        // short last read after a full 32-byte block.
        while (i < source.Length)
        {
            i = Math.Min(i, source.Length - Vector128<byte>.Count);
            var block = Vector128.LoadUnsafe(ref first, (nuint)i);
            MapWindows(block, ref target, (nuint)i);
            i += Vector128<byte>.Count;
        }
        return source.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<ushort> MapWindows(Vector512<ushort> bytes)
    {
        // VPERMW uses the bottom five bits to select one of 32 UTF-16 units.
        var special = Vector512.Equals(bytes & Vector512.Create((ushort)0xE0), Vector512.Create((ushort)0x80));
        return Vector512.ConditionalSelect(special, Avx512BW.PermuteVar32x16(Windows.Characters, bytes), bytes);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MapWindows256(Vector256<byte> value, ref ushort target, nuint offset)
    {
        var first = value - Vector256.Create((byte)0x80);
        var second = value - Vector256.Create((byte)0x90);
        var in0 = Vector256.LessThan(first, Vector256.Create((byte)16));
        var in1 = Vector256.LessThan(second, Vector256.Create((byte)16));
        // Set bit 7 for out-of-range lanes so VPSHUFB outputs zero.
        var idx0 = first | ~in0;
        var idx1 = second | ~in1;
        var special = in0 | in1;
        var low = Avx2.Shuffle(Windows.Low0_256, idx0) | Avx2.Shuffle(Windows.Low1_256, idx1) | (value & ~special);
        var high = Avx2.Shuffle(Windows.High0_256, idx0) | Avx2.Shuffle(Windows.High1_256, idx1);
        var unpackLo = Avx2.UnpackLow(low, high).AsUInt16();
        var unpackHi = Avx2.UnpackHigh(low, high).AsUInt16();
        Avx2.Permute2x128(unpackLo, unpackHi, 0x20).StoreUnsafe(ref target, offset);
        Avx2.Permute2x128(unpackLo, unpackHi, 0x31).StoreUnsafe(ref target, offset + 16);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MapWindows(Vector128<byte> value, ref ushort target, nuint offset)
    {
        // Shuffle zeroes out-of-range indexes. The two halves select only
        // 80..8F and 90..9F, with the original byte retained everywhere else.
        var first = value - Vector128.Create((byte)0x80);
        var second = value - Vector128.Create((byte)0x90);
        var special = Vector128.LessThan(first, Vector128.Create((byte)32));
        var low = Vector128.Shuffle(Windows.Low0, first) | Vector128.Shuffle(Windows.Low1, second) | (value & ~special);
        var high = Vector128.Shuffle(Windows.High0, first) | Vector128.Shuffle(Windows.High1, second);
        if (Sse2.IsSupported)
        {
            Sse2.UnpackLow(low, high).AsUInt16().StoreUnsafe(ref target, offset);
            Sse2.UnpackHigh(low, high).AsUInt16().StoreUnsafe(ref target, offset + 8);
        }
        else
        {
            AdvSimd.Arm64.ZipLow(low, high).AsUInt16().StoreUnsafe(ref target, offset);
            AdvSimd.Arm64.ZipHigh(low, high).AsUInt16().StoreUnsafe(ref target, offset + 8);
        }
    }

    // The code page is fixed by the caller. Derive its tables once from that
    // same strict decoder, including the five CP1252 control-code mappings.
    // If a runtime does not provide this one-to-one mapping, leave every
    // byte to the decoder so it can report errors at the original location.
    private static class Windows
    {
        private readonly struct Tables
        {
            internal readonly bool CanWiden;
            internal readonly Vector512<ushort> Characters;
            internal readonly Vector128<byte> Low0, Low1, High0, High1;
            internal readonly Vector256<byte> Low0_256, Low1_256, High0_256, High1_256;

            internal Tables(
                bool canWiden,
                Vector512<ushort> characters,
                Vector128<byte> low0, Vector128<byte> low1, Vector128<byte> high0, Vector128<byte> high1,
                Vector256<byte> low0_256, Vector256<byte> low1_256, Vector256<byte> high0_256, Vector256<byte> high1_256)
            {
                CanWiden = canWiden;
                Characters = characters;
                Low0 = low0;
                Low1 = low1;
                High0 = high0;
                High1 = high1;
                Low0_256 = low0_256;
                Low1_256 = low1_256;
                High0_256 = high0_256;
                High1_256 = high1_256;
            }
        }

        private static readonly Tables s_tables = BuildTables();

        internal static readonly bool CanWiden = s_tables.CanWiden;
        internal static readonly Vector512<ushort> Characters = s_tables.Characters;
        internal static readonly Vector128<byte> Low0 = s_tables.Low0;
        internal static readonly Vector128<byte> Low1 = s_tables.Low1;
        internal static readonly Vector128<byte> High0 = s_tables.High0;
        internal static readonly Vector128<byte> High1 = s_tables.High1;
        internal static readonly Vector256<byte> Low0_256 = s_tables.Low0_256;
        internal static readonly Vector256<byte> Low1_256 = s_tables.Low1_256;
        internal static readonly Vector256<byte> High0_256 = s_tables.High0_256;
        internal static readonly Vector256<byte> High1_256 = s_tables.High1_256;

        private static Tables BuildTables()
        {
            StackBuffer256<byte> bytesStorage = default;
            StackBuffer256<char> charsStorage = default;
            Span<byte> bytes = bytesStorage.AsSpan();
            Span<char> chars = charsStorage.AsSpan();
            for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)i;
            try
            {
                if (XmlTranscodingReadStream.Windows1252.GetChars(bytes, chars) != bytes.Length) return default;
            }
            catch (DecoderFallbackException)
            {
                return default;
            }
            for (int i = 0; i < bytes.Length; i++)
                if ((uint)(i - 0x80) >= 32 && chars[i] != i) return default;

            var characters = Vector512.Create<ushort>(MemoryMarshal.Cast<char, ushort>(chars.Slice(0x80, 32)));
            for (int i = 0; i < 32; i++)
            {
                int c = chars[0x80 + i];
                bytes[i] = (byte)c;
                bytes[32 + i] = (byte)(c >> 8);
            }
            var low0 = Vector128.Create<byte>(bytes[..16]);
            var low1 = Vector128.Create<byte>(bytes.Slice(16, 16));
            var high0 = Vector128.Create<byte>(bytes.Slice(32, 16));
            var high1 = Vector128.Create<byte>(bytes.Slice(48, 16));
            return new Tables(
                canWiden: true,
                characters,
                low0, low1, high0, high1,
                Vector256.Create(low0, low0),
                Vector256.Create(low1, low1),
                Vector256.Create(high0, high0),
                Vector256.Create(high1, high1));
        }
    }
}
