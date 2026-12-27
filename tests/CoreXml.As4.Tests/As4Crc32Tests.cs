using System.Security.Cryptography;
using CoreXml.As4;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.As4.Tests;

public sealed class As4Crc32Tests
{
    [Test]
    public void Update_MatchesRfc1952CheckValue()
    {
        As4Crc32.Update(0u, "123456789"u8).ShouldBe(0xCBF43926u);
        As4Crc32.UpdateScalar(0u, "123456789"u8).ShouldBe(0xCBF43926u);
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
    public void Update_MatchesScalarAcrossLengthsAndChunkedUpdates(int length)
    {
        byte[] data = RandomNumberGenerator.GetBytes(length);
        uint expected = As4Crc32.UpdateScalar(0u, data);
        uint actual = As4Crc32.Update(0u, data);
        actual.ShouldBe(expected);

        if (length > 0)
        {
            uint chunked = 0u;
            int offset = 0;
            while (offset < data.Length)
            {
                int step = Math.Min(37, data.Length - offset);
                chunked = As4Crc32.Update(chunked, data.AsSpan(offset, step));
                offset += step;
            }
            chunked.ShouldBe(expected);
        }
    }
}
