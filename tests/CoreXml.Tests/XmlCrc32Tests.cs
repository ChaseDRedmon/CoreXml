using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class XmlCrc32Tests
{
    [Test]
    public void KnownIeee8023AndRfc1952Vectors_MatchAllPaths()
    {
        (byte[] Data, uint Expected)[] vectors =
        [
            ([], 0x00000000u),
            ("123456789"u8.ToArray(), 0xCBF43926u),
            ("a"u8.ToArray(), 0xE8B7BE43u),
            ("abc"u8.ToArray(), 0x352441C2u),
            ("The quick brown fox jumps over the lazy dog"u8.ToArray(), 0x414FA339u),
        ];

        foreach ((byte[] data, uint expected) in vectors)
        {
            XmlCrc32.Compute(data).ShouldBe(expected);
            XmlCrc32.Update(0u, data).ShouldBe(expected);
            XmlCrc32.UpdateSlicingBy8(0u, data).ShouldBe(expected);
            XmlCrc32.UpdateScalar(0u, data).ShouldBe(expected);
        }
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(7)]
    [TestCase(15)]
    [TestCase(16)]
    [TestCase(63)]
    [TestCase(64)]
    [TestCase(65)]
    [TestCase(128)]
    [TestCase(1024)]
    [TestCase(65536)]
    public void UpdateAndCompute_MatchScalarAndSlicingBy8AcrossLengthsAndSplits(int length)
    {
        byte[] data = RandomNumberGenerator.GetBytes(length);
        uint expected = XmlCrc32.UpdateScalar(0u, data);

        XmlCrc32.UpdateSlicingBy8(0u, data).ShouldBe(expected);
        XmlCrc32.Update(0u, data).ShouldBe(expected);
        XmlCrc32.Compute(data).ShouldBe(expected);

        const uint seed = 0x12345678u;
        uint expectedSeed = XmlCrc32.UpdateScalar(seed, data);
        XmlCrc32.UpdateSlicingBy8(seed, data).ShouldBe(expectedSeed);
        XmlCrc32.Update(seed, data).ShouldBe(expectedSeed);

        if (length > 0)
        {
            foreach (int chunkSize in new[] { 1, 7, 37, 64, 257 })
            {
                uint chunked = 0u;
                for (int offset = 0; offset < data.Length; offset += chunkSize)
                {
                    int step = Math.Min(chunkSize, data.Length - offset);
                    chunked = XmlCrc32.Update(chunked, data.AsSpan(offset, step));
                }
                chunked.ShouldBe(expected);
            }
        }
    }

    [Test]
    public void UnalignedOffsets_MatchScalar()
    {
        byte[] buffer = Encoding.ASCII.GetBytes(new string('A', 2048));
        RandomNumberGenerator.Fill(buffer);
        int[] lengths = [0, 1, 7, 8, 15, 16, 63, 64, 65, 127, 128, 129, 1024];

        for (int offset = 1; offset <= 15; offset++)
        {
            foreach (int len in lengths)
            {
                ReadOnlySpan<byte> slice = buffer.AsSpan(offset, len);
                uint expected = XmlCrc32.UpdateScalar(0xDEADBEEFu, slice);
                XmlCrc32.UpdateSlicingBy8(0xDEADBEEFu, slice).ShouldBe(expected);
                XmlCrc32.Update(0xDEADBEEFu, slice).ShouldBe(expected);
            }
        }
    }
}
