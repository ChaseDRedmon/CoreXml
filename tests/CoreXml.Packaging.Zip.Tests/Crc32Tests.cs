using System.Text;
using CoreXml.Packaging.Zip;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Packaging.Zip.Tests;

public sealed class Crc32Tests
{
    [Test]
    public void KnownIeee8023Vectors_MatchAllPaths()
    {
        (byte[] Data, uint Expected)[] vectors =
        [
            ([], 0x00000000u),
            ("123456789"u8.ToArray(), 0xCBF43926u),
            ("a"u8.ToArray(), 0xE8B7BE43u),
            ("abc"u8.ToArray(), 0x352441C2u),
            ("The quick brown fox jumps over the lazy dog"u8.ToArray(), 0x414FA339u),
            (Encoding.ASCII.GetBytes(new string('A', 64)), Crc32Helper.UpdateScalar(0, Encoding.ASCII.GetBytes(new string('A', 64)))),
            (Encoding.ASCII.GetBytes(new string('B', 1024)), Crc32Helper.UpdateScalar(0, Encoding.ASCII.GetBytes(new string('B', 1024)))),
        ];

        foreach ((byte[] data, uint expected) in vectors)
        {
            Crc32Helper.UpdateScalar(0, data).ShouldBe(expected);
            Crc32Helper.UpdateSlicingBy8(0, data).ShouldBe(expected);
            Crc32Helper.Update(0, data).ShouldBe(expected);
            Crc32Helper.Compute(data).ShouldBe(expected);
        }
    }

    [Test]
    public void Scalar_SlicingBy8_And_Accelerated_MatchAcrossLengthsAndAlignments()
    {
        var rng = new Random(0x5A1B_C320);
        byte[] buffer = new byte[4128];
        rng.NextBytes(buffer);

        int[] specialLengths = [4096, 4097, 4111, 4112];
        for (int len = 0; len <= 520; len++)
        {
            VerifySlice(buffer.AsSpan(0, len));
        }

        // Unaligned offsets 1..15 across critical lengths around 8, 16, 64, 128, 1024.
        int[] criticalLengths = [0, 1, 7, 8, 9, 15, 16, 17, 63, 64, 65, 79, 80, 127, 128, 129, 255, 256, 1023, 1024, 1025, .. specialLengths];
        for (int offset = 1; offset <= 15; offset++)
        {
            foreach (int len in criticalLengths)
            {
                if (offset + len <= buffer.Length)
                    VerifySlice(buffer.AsSpan(offset, len));
            }
        }
    }

    [Test]
    public void IncrementalChunking_MatchesOneShot()
    {
        var rng = new Random(12345);
        byte[] data = new byte[10_000];
        rng.NextBytes(data);

        uint expected = Crc32Helper.UpdateScalar(0, data);
        Crc32Helper.Update(0, data).ShouldBe(expected);

        int[] chunkSizes = [1, 3, 7, 8, 13, 16, 63, 64, 65, 257, 1024];
        foreach (int chunkSize in chunkSizes)
        {
            uint crcAccel = 0;
            uint crcSlice = 0;
            uint crcScalar = 0;
            for (int i = 0; i < data.Length; i += chunkSize)
            {
                int n = Math.Min(chunkSize, data.Length - i);
                ReadOnlySpan<byte> slice = data.AsSpan(i, n);
                crcAccel = Crc32Helper.Update(crcAccel, slice);
                crcSlice = Crc32Helper.UpdateSlicingBy8(crcSlice, slice);
                crcScalar = Crc32Helper.UpdateScalar(crcScalar, slice);
            }

            crcScalar.ShouldBe(expected);
            crcSlice.ShouldBe(expected);
            crcAccel.ShouldBe(expected);
        }
    }

    [Test]
    public void LargeBuffer_64KiBAndOddTail_MatchesScalar()
    {
        var rng = new Random(99);
        byte[] data = new byte[65537];
        rng.NextBytes(data);

        uint expected = Crc32Helper.UpdateScalar(0x12345678u, data);
        Crc32Helper.UpdateSlicingBy8(0x12345678u, data).ShouldBe(expected);
        Crc32Helper.Update(0x12345678u, data).ShouldBe(expected);
    }

    private static void VerifySlice(ReadOnlySpan<byte> slice)
    {
        uint expected0 = Crc32Helper.UpdateScalar(0u, slice);
        Crc32Helper.UpdateSlicingBy8(0u, slice).ShouldBe(expected0);
        Crc32Helper.Update(0u, slice).ShouldBe(expected0);

        const uint seed = 0xDEADBEEFu;
        uint expectedSeed = Crc32Helper.UpdateScalar(seed, slice);
        Crc32Helper.UpdateSlicingBy8(seed, slice).ShouldBe(expectedSeed);
        Crc32Helper.Update(seed, slice).ShouldBe(expectedSeed);
    }
}
