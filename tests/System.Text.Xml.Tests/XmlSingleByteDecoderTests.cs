using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlSingleByteDecoderTests
{
    private static Encoding Decoder(bool windows) => windows
        ? CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!
        : Encoding.Latin1;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryByteMatchesTheSelectedDecoderInEveryLane(bool windows)
    {
        Encoding reference = Decoder(windows);
        byte[] bytes = new byte[160];
        char[] expected = new char[160];
        char[] actual = new char[160];
        Array.Fill(bytes, (byte)'x');
        Array.Fill(expected, '#');
        Span<byte> input = bytes.AsSpan(3, 137);
        for (int offset = 0; offset < input.Length; offset++)
        {
            for (int value = 0; value <= 255; value++)
            {
                input[offset] = (byte)value;
                Array.Fill(actual, '#');
                Assert.Equal(input.Length, reference.GetChars(input, expected.AsSpan(7, input.Length)));
                Assert.Equal(input.Length, XmlSingleByteDecoder.Decode(input, actual.AsSpan(7, input.Length), windows));
                Assert.True(actual.AsSpan().SequenceEqual(expected));
            }
            input[offset] = (byte)'x';
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DenseHighBytesPreserveSliceBoundsAcrossAllTailSizes(bool windows)
    {
        Encoding reference = Decoder(windows);
        byte[] raw = new byte[273];
        char[] output = new char[280];
        for (int i = 0; i < raw.Length; i++) raw[i] = (byte)(0x80 + i % 32);
        for (int n = 0; n <= 257; n++)
        {
            Array.Fill(output, '#');
            var input = raw.AsSpan(n % 11, n);
            Assert.Equal(n, XmlSingleByteDecoder.Decode(input, output.AsSpan(1, n), windows));
            Assert.Equal(reference.GetString(input), new string(output, 1, n));
            Assert.Equal('#', output[0]);
            Assert.Equal('#', output[n + 1]);
        }
        var shortEx = Assert.Throws<ArgumentOutOfRangeException>(() => XmlSingleByteDecoder.Decode(raw.AsSpan(0, 3), new char[2], windows));
        Assert.Equal("destination", shortEx.ParamName);
        var longEx = Assert.Throws<ArgumentOutOfRangeException>(() => XmlSingleByteDecoder.Decode(raw, new char[raw.Length - 1], windows));
        Assert.Equal("destination", longEx.ParamName);

        // Overlapping buffer must produce identical result to the reference decoder.
        char[] overlapChars = new char[40];
        Span<byte> overlapBytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(overlapChars.AsSpan());
        raw.AsSpan(0, 36).CopyTo(overlapBytes[..36]);
        string expectedOverlap = reference.GetString(raw.AsSpan(0, 36));
        Assert.Equal(36, XmlSingleByteDecoder.Decode(overlapBytes[..36], overlapChars.AsSpan(0, 36), windows));
        Assert.Equal(expectedOverlap, new string(overlapChars, 0, 36));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ByteOrderConversionPreservesAllUtf16UnitsIncludingSurrogates(bool bigEndian)
    {
        byte[] bytes = new byte[1 + 65536 * 2];
        for (int i = 0; i < 65536; i++)
        {
            bytes[1 + i * 2] = (byte)(bigEndian ? i >> 8 : i & 255);
            bytes[2 + i * 2] = (byte)(bigEndian ? i & 255 : i >> 8);
        }
        char[] units = new char[65538];
        foreach (int length in Enumerable.Range(0, 142).Append(65536))
        {
            units[0] = units[length + 1] = '#';
            XmlStreamTextReader.CopyUtf16(bytes.AsSpan(1, 2 * length), units.AsSpan(1, length), bigEndian);
            for (int i = 0; i < length; i++) Assert.Equal((char)i, units[1 + i]);
            Assert.Equal('#', units[0]);
            Assert.Equal('#', units[length + 1]);
        }
        var shortEx = Assert.Throws<ArgumentOutOfRangeException>(() => XmlStreamTextReader.CopyUtf16(bytes.AsSpan(1, 6), units.AsSpan(0, 2), bigEndian));
        Assert.Equal("dest", shortEx.ParamName);
        var longEx = Assert.Throws<ArgumentOutOfRangeException>(() => XmlStreamTextReader.CopyUtf16(bytes.AsSpan(1), units.AsSpan(0, 65535), bigEndian));
        Assert.Equal("dest", longEx.ParamName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OptedInReaderKeepsExactCodePointsAcrossRefills(bool windows)
    {
        Encoding encoding = Decoder(windows);
        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
        byte[] payload = new byte[8195];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(128 + i % 128);
        byte[] wire = [.. Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{encoding.WebName}'?><m>"), .. payload, .. "</m>"u8];
        using var stream = new MemoryStream(wire, writable: false);
        using var reader = options.CreateReader(stream);
        var value = new StringBuilder();
        while (reader.Read())
            if (reader.NodeType == CoreXmlNodeType.Text) value.Append(reader.Value);
        Assert.True(reader.EOF);
        Assert.Equal(encoding.GetString(payload), value.ToString());
    }
}
