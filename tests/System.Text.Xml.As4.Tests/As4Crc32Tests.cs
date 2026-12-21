using System.Security.Cryptography;
using System.Text.Xml.As4;
using Xunit;

namespace SystemTextXml.As4.Tests;

public sealed class As4Crc32Tests
{
    [Fact]
    public void Update_MatchesRfc1952CheckValue()
    {
        Assert.Equal(0xCBF43926u, As4Crc32.Update(0u, "123456789"u8));
        Assert.Equal(0xCBF43926u, As4Crc32.UpdateScalar(0u, "123456789"u8));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(128)]
    [InlineData(1024)]
    [InlineData(65536)]
    public void Update_MatchesScalarAcrossLengthsAndChunkedUpdates(int length)
    {
        byte[] data = RandomNumberGenerator.GetBytes(length);
        uint expected = As4Crc32.UpdateScalar(0u, data);
        uint actual = As4Crc32.Update(0u, data);
        Assert.Equal(expected, actual);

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
            Assert.Equal(expected, chunked);
        }
    }
}
