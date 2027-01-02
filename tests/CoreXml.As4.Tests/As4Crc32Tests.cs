using System.Security.Cryptography;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.As4.Tests;

[TestFixture]
public sealed class As4Crc32Tests
{
    [Test]
    public void Update_MatchesRfc1952CheckValue()
    {
        XmlCrc32.Update(0u, "123456789"u8).ShouldBe(0xCBF43926u);
        XmlCrc32.Compute("123456789"u8).ShouldBe(0xCBF43926u);
        XmlCrc32.Compute([]).ShouldBe(0u);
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
    public void Update_MatchesChunkedAndScalarAcrossLengths(int length)
    {
        byte[] data = RandomNumberGenerator.GetBytes(length);
        uint expected = ComputeReferenceScalar(0u, data);
        uint actual = XmlCrc32.Update(0u, data);
        actual.ShouldBe(expected);
        XmlCrc32.Compute(data).ShouldBe(expected);

        if (length > 0)
        {
            uint chunked = 0u;
            int offset = 0;
            while (offset < data.Length)
            {
                int step = Math.Min(37, data.Length - offset);
                chunked = XmlCrc32.Update(chunked, data.AsSpan(offset, step));
                offset += step;
            }
            chunked.ShouldBe(expected);
        }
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
