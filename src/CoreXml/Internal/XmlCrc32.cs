using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace CoreXml.Internal;

/// <summary>
/// Zero-dependency, NativeAOT-safe IEEE 802.3 CRC-32 (RFC 1952 / ZIP) using ARM CRC32,
/// x86 PCLMULQDQ+SSE4.1, and Slicing-by-8 fallback.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class XmlCrc32
{
    private const uint Polynomial = 0xEDB88320u;
    private static readonly uint[] s_tables = BuildSlicingBy8Tables();

    private static uint[] BuildSlicingBy8Tables()
    {
        uint[] tables = new uint[8 * 256];
        for (uint i = 0; i < 256; i++)
        {
            uint crc = i;
            for (int j = 0; j < 8; j++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ Polynomial : crc >> 1;
            tables[i] = crc;
        }

        for (int t = 1; t < 8; t++)
        {
            int prevOffset = (t - 1) * 256;
            int curOffset = t * 256;
            for (int i = 0; i < 256; i++)
            {
                uint prev = tables[prevOffset + i];
                tables[curOffset + i] = (prev >> 8) ^ tables[prev & 0xFF];
            }
        }

        return tables;
    }

    /// <summary>Computes the IEEE 802.3 CRC-32 checksum of <paramref name="data"/>.</summary>
    public static uint Compute(ReadOnlySpan<byte> data) => Update(0u, data);

    /// <summary>Incrementally updates an IEEE 802.3 CRC-32 checksum with <paramref name="data"/>.</summary>
    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return crc;

        if (Crc32.IsSupported)
            return UpdateArmCrc32(crc, data);

        if (BitConverter.IsLittleEndian && Pclmulqdq.IsSupported && Sse41.IsSupported && data.Length >= 64)
            return UpdatePclmulqdq(crc, data);

        return UpdateSlicingBy8(crc, data);
    }

    internal static uint UpdateScalar(uint crc, ReadOnlySpan<byte> data)
    {
        uint[] table = s_tables;
        uint c = ~crc;
        for (int i = 0; i < data.Length; i++)
            c = table[(c ^ data[i]) & 0xFF] ^ (c >> 8);
        return ~c;
    }

    internal static uint UpdateSlicingBy8(uint crc, ReadOnlySpan<byte> data)
    {
        uint[] t = s_tables;
        uint c = ~crc;
        int offset = 0;
        int length = data.Length;

        while (length - offset >= 8)
        {
            uint d0 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4)) ^ c;
            uint d1 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
            c = t[(7 * 256) + (byte)d0]
                ^ t[(6 * 256) + (byte)(d0 >> 8)]
                ^ t[(5 * 256) + (byte)(d0 >> 16)]
                ^ t[(4 * 256) + (d0 >> 24)]
                ^ t[(3 * 256) + (byte)d1]
                ^ t[(2 * 256) + (byte)(d1 >> 8)]
                ^ t[(1 * 256) + (byte)(d1 >> 16)]
                ^ t[d1 >> 24];
            offset += 8;
        }

        while (offset < length)
        {
            c = t[(c ^ data[offset]) & 0xFF] ^ (c >> 8);
            offset++;
        }

        return ~c;
    }

    private static uint UpdateArmCrc32(uint crc, ReadOnlySpan<byte> data)
    {
        uint c = ~crc;
        int offset = 0;
        int length = data.Length;

        if (Crc32.Arm64.IsSupported)
        {
            while (length - offset >= 8)
            {
                c = Crc32.Arm64.ComputeCrc32(c, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(offset, 8)));
                offset += 8;
            }
        }

        while (length - offset >= 4)
        {
            c = Crc32.ComputeCrc32(c, BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4)));
            offset += 4;
        }

        if (length - offset >= 2)
        {
            c = Crc32.ComputeCrc32(c, BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2)));
            offset += 2;
        }

        if (offset < length)
            c = Crc32.ComputeCrc32(c, data[offset]);

        return ~c;
    }

    // IEEE 802.3 reflected CRC-32 folding using PCLMULQDQ (Intel whitepaper algorithm).
    // Requires data.Length >= 64 and little-endian byte order.
    private static uint UpdatePclmulqdq(uint crc, ReadOnlySpan<byte> data)
    {
        Vector128<ulong> k1k2 = Vector128.Create(0x0000000154442BD4UL, 0x00000001C6E41596UL);
        Vector128<ulong> k3k4 = Vector128.Create(0x00000001751997D0UL, 0x00000000CCAA009EUL);
        Vector128<ulong> k5k0 = Vector128.Create(0x0000000163CD6124UL, 0x0000000000000000UL);
        Vector128<ulong> poly = Vector128.Create(0x00000001DB710641UL, 0x00000001F7011641UL);
        Vector128<ulong> mask32 = Vector128.Create(0x00000000FFFFFFFFUL, 0x0000000000000000UL);

        Vector128<ulong> x0 = Vector128.Create(data).AsUInt64();
        Vector128<ulong> x1 = Vector128.Create(data[16..]).AsUInt64();
        Vector128<ulong> x2 = Vector128.Create(data[32..]).AsUInt64();
        Vector128<ulong> x3 = Vector128.Create(data[48..]).AsUInt64();
        x0 ^= Vector128.CreateScalar(~crc).AsUInt64();

        int offset = 64;
        while (data.Length - offset >= 64)
        {
            x0 = FoldVec(x0, Vector128.Create(data[offset..]).AsUInt64(), k1k2);
            x1 = FoldVec(x1, Vector128.Create(data[(offset + 16)..]).AsUInt64(), k1k2);
            x2 = FoldVec(x2, Vector128.Create(data[(offset + 32)..]).AsUInt64(), k1k2);
            x3 = FoldVec(x3, Vector128.Create(data[(offset + 48)..]).AsUInt64(), k1k2);
            offset += 64;
        }

        // Fold 4 vectors (512 bits) down to 1 vector (128 bits).
        x1 ^= Fold(x0, k3k4);
        x2 ^= Fold(x1, k3k4);
        x3 ^= Fold(x2, k3k4);
        Vector128<ulong> acc = x3;

        while (data.Length - offset >= 16)
        {
            acc = FoldVec(acc, Vector128.Create(data[offset..]).AsUInt64(), k3k4);
            offset += 16;
        }

        // Reduce 128 bits -> 64 bits.
        Vector128<ulong> r = Pclmulqdq.CarrylessMultiply(acc, k3k4, 0x10);
        acc = Sse2.ShiftRightLogical128BitLane(acc.AsByte(), 8).AsUInt64() ^ r;

        Vector128<ulong> t1 = acc & mask32;
        Vector128<ulong> t2 = Sse2.ShiftRightLogical128BitLane(acc.AsByte(), 4).AsUInt64();
        acc = t2 ^ Pclmulqdq.CarrylessMultiply(t1, k5k0, 0x00);

        // Barrett reduction 64 bits -> 32 bits.
        t1 = Pclmulqdq.CarrylessMultiply(acc & mask32, poly, 0x10);
        t1 = Pclmulqdq.CarrylessMultiply(t1 & mask32, poly, 0x00);
        uint c = Sse41.Extract((acc ^ t1).AsUInt32(), 1);

        if (offset < data.Length)
            return UpdateSlicingBy8(~c, data[offset..]);

        return ~c;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ulong> Fold(Vector128<ulong> value, Vector128<ulong> constants) =>
        Pclmulqdq.CarrylessMultiply(value, constants, 0x00)
        ^ Pclmulqdq.CarrylessMultiply(value, constants, 0x11);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ulong> FoldVec(Vector128<ulong> state, Vector128<ulong> next, Vector128<ulong> constants) =>
        Fold(state, constants) ^ next;
}
