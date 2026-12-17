using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace System.Text.Xml.Internal;

/// <summary>Encodes uniform UTF-16 runs with two or three UTF-8 bytes per code unit.</summary>
internal static class XmlUtf8Transcoder
{
    // Consume a leading run with a fixed number of bytes per code unit.
    // Stop before any surrogate. The caller's encoder handles the entire suffix.
    // Prove capacity here, before the vector stores without bounds checks.
    internal static int EncodeUniformPrefix(ReadOnlySpan<char> value, Span<byte> destination, out int written)
    {
        written = 0;
        if (!BitConverter.IsLittleEndian || !Vector128.IsHardwareAccelerated || value.Length < 64)
            return 0;

        ReadOnlySpan<ushort> units = MemoryMarshal.Cast<char, ushort>(value);
        if (units[0] is >= 0x80 and < 0x800)
        {
            int count = units.IndexOfAnyExceptInRange((ushort)0x80, (ushort)0x7FF);
            if (count < 0) count = units.Length;
            if (count < 64 || count > destination.Length / 2) return 0;
            written = EncodeTwo(units[..count], destination);
            return count;
        }

        if (!(Ssse3.IsSupported || AdvSimd.Arm64.IsSupported)) return 0;
        int length;
        if (units[0] is >= 0x800 and <= 0xD7FF)
            length = units.IndexOfAnyExceptInRange((ushort)0x800, (ushort)0xD7FF);
        else if (units[0] is >= 0xE000 and <= 0xFFFD)
            length = units.IndexOfAnyExceptInRange((ushort)0xE000, (ushort)0xFFFD);
        else
            return 0;
        if (length < 0) length = units.Length;
        if (length < 64 || length > destination.Length / 3) return 0;
        written = EncodeThree(units[..length], destination);
        return length;
    }

    private static int EncodeTwo(ReadOnlySpan<ushort> units, Span<byte> destination)
    {
        // Pack 110xxxxx 10xxxxxx in each little-endian word.
        ref ushort source = ref MemoryMarshal.GetReference(units);
        ref byte target = ref MemoryMarshal.GetReference(destination);
        int i = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            var header = Vector512.Create((ushort)0x80C0);
            var lowMask = Vector512.Create((ushort)0x3F00);
            for (; i <= units.Length - Vector512<ushort>.Count; i += Vector512<ushort>.Count)
            {
                var c = Vector512.LoadUnsafe(ref source, (nuint)i);
                var bytes = header | (c >>> 6) | ((c << 8) & lowMask);
                bytes.AsByte().StoreUnsafe(ref target, (nuint)(2 * i));
            }
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            var header = Vector256.Create((ushort)0x80C0);
            var lowMask = Vector256.Create((ushort)0x3F00);
            for (; i <= units.Length - Vector256<ushort>.Count; i += Vector256<ushort>.Count)
            {
                var c = Vector256.LoadUnsafe(ref source, (nuint)i);
                var bytes = header | (c >>> 6) | ((c << 8) & lowMask);
                bytes.AsByte().StoreUnsafe(ref target, (nuint)(2 * i));
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            var header = Vector128.Create((ushort)0x80C0);
            var lowMask = Vector128.Create((ushort)0x3F00);
            for (; i <= units.Length - Vector128<ushort>.Count; i += Vector128<ushort>.Count)
            {
                var c = Vector128.LoadUnsafe(ref source, (nuint)i);
                var bytes = header | (c >>> 6) | ((c << 8) & lowMask);
                bytes.AsByte().StoreUnsafe(ref target, (nuint)(2 * i));
            }
        }
        else if (Vector64.IsHardwareAccelerated)
        {
            var header = Vector64.Create((ushort)0x80C0);
            var lowMask = Vector64.Create((ushort)0x3F00);
            for (; i <= units.Length - Vector64<ushort>.Count; i += Vector64<ushort>.Count)
            {
                var c = Vector64.LoadUnsafe(ref source, (nuint)i);
                var bytes = header | (c >>> 6) | ((c << 8) & lowMask);
                bytes.AsByte().StoreUnsafe(ref target, (nuint)(2 * i));
            }
        }
        for (; i < units.Length; i++)
        {
            destination[2 * i] = (byte)(0xC0 | (units[i] >> 6));
            destination[2 * i + 1] = (byte)(0x80 | (units[i] & 0x3F));
        }
        return 2 * i;
    }

    // Build one padded triple per 32-bit lane. VBMI can drop all padding with
    // one permutation. Otherwise shuffle within each 128-bit lane and then
    // concatenate the three occupied words from each lane. Store exactly 3/4
    // of the vector so the final block never touches a following XML token.
    private static int EncodeThree(ReadOnlySpan<ushort> units, Span<byte> destination)
    {
        ref ushort source = ref MemoryMarshal.GetReference(units);
        ref byte target = ref MemoryMarshal.GetReference(destination);
        var indices = Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 255, 255, 255, 255);
        int i = 0;
        if (Vector512.IsHardwareAccelerated && Avx512BW.IsSupported)
        {
            var header = Vector512.Create(0x008080E0u);
            var midMask = Vector512.Create(0x3F00u);
            var hiMask = Vector512.Create(0x3F0000u);
            var pair = Vector256.Create(indices, indices);
            var shuffleTable = Vector512.Create(pair, pair);
            var permuteLanes = Vector512.Create(0u, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 0, 0, 0, 0);
            var order = Vector512.Create(TripleIndices);
            for (; i <= units.Length - Vector256<ushort>.Count; i += Vector256<ushort>.Count)
            {
                var input = Vector256.LoadUnsafe(ref source, (nuint)i);
                var c = Avx512F.ConvertToVector512UInt32(input);
                var words = header | (c >>> 12) | ((c << 2) & midMask) | ((c << 16) & hiMask);
                var packed = Avx512Vbmi.IsSupported
                    ? Avx512Vbmi.PermuteVar64x8(words.AsByte(), order)
                    : Avx512F.PermuteVar16x32(Avx512BW.Shuffle(words.AsByte(), shuffleTable).AsUInt32(), permuteLanes).AsByte();
                packed.GetLower().StoreUnsafe(ref target, (nuint)(3 * i));
                packed.GetUpper().GetLower().StoreUnsafe(ref target, (nuint)(3 * i + 32));
            }
        }
        else if (Vector256.IsHardwareAccelerated && Avx2.IsSupported)
        {
            var header = Vector256.Create(0x008080E0u);
            var midMask = Vector256.Create(0x3F00u);
            var hiMask = Vector256.Create(0x3F0000u);
            var shuffleTable = Vector256.Create(indices, indices);
            var permuteLanes = Vector256.Create(0u, 1, 2, 4, 5, 6, 0, 0);
            var order = Vector256.Create(TripleIndices);
            for (; i <= units.Length - Vector128<ushort>.Count; i += Vector128<ushort>.Count)
            {
                var input = Vector128.LoadUnsafe(ref source, (nuint)i);
                var c = Avx2.ConvertToVector256Int32(input).AsUInt32();
                var words = header | (c >>> 12) | ((c << 2) & midMask) | ((c << 16) & hiMask);
                var packed = Avx512Vbmi.VL.IsSupported
                    ? Avx512Vbmi.VL.PermuteVar32x8(words.AsByte(), order)
                    : Avx2.PermuteVar8x32(Avx2.Shuffle(words.AsByte(), shuffleTable).AsUInt32(), permuteLanes).AsByte();
                packed.GetLower().StoreUnsafe(ref target, (nuint)(3 * i));
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref target, 3 * i + 16), packed.AsUInt64().GetElement(2));
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            var header = Vector128.Create(0x008080E0u);
            var midMask = Vector128.Create(0x3F00u);
            var hiMask = Vector128.Create(0x3F0000u);
            for (; i <= units.Length - Vector64<ushort>.Count; i += Vector64<ushort>.Count)
            {
                var input = Vector64.LoadUnsafe(ref source, (nuint)i);
                var c = Vector128.WidenLower(Vector128.CreateScalar(input.AsUInt64().ToScalar()).AsUInt16());
                var words = header | (c >>> 12) | ((c << 2) & midMask) | ((c << 16) & hiMask);
                var packed = Vector128.Shuffle(words.AsByte(), indices);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref target, 3 * i), packed.AsUInt64().ToScalar());
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref target, 3 * i + 8), packed.AsUInt32().GetElement(2));
            }
        }
        for (; i < units.Length; i++)
        {
            destination[3 * i] = (byte)(0xE0 | (units[i] >> 12));
            destination[3 * i + 1] = (byte)(0x80 | ((units[i] >> 6) & 0x3F));
            destination[3 * i + 2] = (byte)(0x80 | (units[i] & 0x3F));
        }
        return 3 * i;
    }

    // Index the three low bytes of each 32-bit lane. Only the first 24 or 48
    // bytes are stored. This span is backed by constant data in the assembly.
    private static ReadOnlySpan<byte> TripleIndices =>
    [
        0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 16, 17, 18, 20,
        21, 22, 24, 25, 26, 28, 29, 30, 32, 33, 34, 36, 37, 38, 40, 41,
        42, 44, 45, 46, 48, 49, 50, 52, 53, 54, 56, 57, 58, 60, 61, 62,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
    ];
}
