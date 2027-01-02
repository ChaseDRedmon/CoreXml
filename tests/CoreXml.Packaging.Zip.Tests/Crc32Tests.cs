using System.Text;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Packaging.Zip.Tests;

[TestFixture]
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
            (Encoding.ASCII.GetBytes(new string('A', 64)), ComputeReferenceScalar(0, Encoding.ASCII.GetBytes(new string('A', 64)))),
            (Encoding.ASCII.GetBytes(new string('B', 1024)), ComputeReferenceScalar(0, Encoding.ASCII.GetBytes(new string('B', 1024)))),
        ];

        foreach ((byte[] data, uint expected) in vectors)
        {
            XmlCrc32.Update(0, data).ShouldBe(expected);
            XmlCrc32.Compute(data).ShouldBe(expected);
        }
    }

    [Test]
    public void Accelerated_MatchesScalarAcrossLengthsAndAlignments()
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

        uint expected = ComputeReferenceScalar(0, data);
        XmlCrc32.Update(0, data).ShouldBe(expected);

        int[] chunkSizes = [1, 3, 7, 8, 13, 16, 63, 64, 65, 257, 1024];
        foreach (int chunkSize in chunkSizes)
        {
            uint crcAccel = 0;
            for (int i = 0; i < data.Length; i += chunkSize)
            {
                int n = Math.Min(chunkSize, data.Length - i);
                crcAccel = XmlCrc32.Update(crcAccel, data.AsSpan(i, n));
            }

            crcAccel.ShouldBe(expected);
        }
    }

    [Test]
    public void LargeBuffer_64KiBAndOddTail_MatchesScalar()
    {
        var rng = new Random(99);
        byte[] data = new byte[65537];
        rng.NextBytes(data);

        uint expected = ComputeReferenceScalar(0x12345678u, data);
        XmlCrc32.Update(0x12345678u, data).ShouldBe(expected);
    }

    private static void VerifySlice(ReadOnlySpan<byte> slice)
    {
        uint expected0 = ComputeReferenceScalar(0u, slice);
        XmlCrc32.Update(0u, slice).ShouldBe(expected0);

        const uint seed = 0xDEADBEEFu;
        uint expectedSeed = ComputeReferenceScalar(seed, slice);
        XmlCrc32.Update(seed, slice).ShouldBe(expectedSeed);
    }

    private static uint ComputeReferenceScalar(uint crc, ReadOnlySpan<byte> data)
    {
        uint c = ~crc;
        for (int i = 0; i < data.Length; i++)
        {
            c ^= data[i];
            for (int b = 0; b < 8; b++)
                c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320u : c >> 1;
        }
        return ~c;
    }
}
