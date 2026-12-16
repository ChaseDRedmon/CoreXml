using System.Buffers;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlUtf8TranscoderTests
{
    [Theory]
    [InlineData(0x80, 0x7FF, 2)]
    [InlineData(0x800, 0xD7FF, 3)]
    [InlineData(0xE000, 0xFFFD, 3)]
    public void EveryEligibleCodeUnit_MatchesUtf8WithExactStores(int start, int end, int width)
    {
        bool accelerated = BitConverter.IsLittleEndian && Vector128.IsHardwareAccelerated &&
            (width == 2 || Ssse3.IsSupported || AdvSimd.Arm64.IsSupported);
        // Odd offsets and varying lengths exercise the 64/128/256/512 remainders.
        for (int code = start, n = 0; code <= end; n++)
        {
            int length = 64 + (n % 65);
            char[] chars = new char[length + 1];
            for (int i = 1; i <= length; i++) chars[i] = (char)Math.Min(code++, end);
            var input = chars.AsSpan(1);
            byte[] expected = Encoding.UTF8.GetBytes(new string(input));
            Assert.Equal(length * width, expected.Length);
            byte[] bytes = new byte[expected.Length + 68];
            Array.Fill(bytes, (byte)0xCC);
            Span<byte> dest = bytes.AsSpan(3, expected.Length);

            Assert.Equal(0, XmlUtf8Transcoder.EncodeUniformPrefix(input, dest[..^1], out int shortWrite));
            Assert.Equal(0, shortWrite);
            Assert.False(bytes.AsSpan().ContainsAnyExcept((byte)0xCC));

            int consumed = XmlUtf8Transcoder.EncodeUniformPrefix(input, dest, out int written);
            Assert.Equal(accelerated ? length : 0, consumed);
            if (accelerated)
            {
                Assert.Equal(expected.Length, written);
                Assert.True(dest.SequenceEqual(expected));
                Assert.False(bytes.AsSpan(0, 3).ContainsAnyExcept((byte)0xCC));
                Assert.False(bytes.AsSpan(3 + written).ContainsAnyExcept((byte)0xCC));
            }
            else
            {
                Assert.Equal(0, written);
                Assert.False(bytes.AsSpan().ContainsAnyExcept((byte)0xCC));
            }
        }
    }

    [Theory]
    [InlineData(0x80)]
    [InlineData(0x7FF)]
    [InlineData(0x800)]
    [InlineData(0xD7FF)]
    [InlineData(0xE000)]
    [InlineData(0xFFFD)]
    public void MixedWidthsAndSurrogates_StopBeforeTheFirstChange(int code)
    {
        bool accelerated = BitConverter.IsLittleEndian && Vector128.IsHardwareAccelerated &&
            (code < 0x800 || Ssse3.IsSupported || AdvSimd.Arm64.IsSupported);
        char[] text = new string((char)code, 129).ToCharArray();
        byte[] output = new byte[text.Length * 3];
        Assert.Equal(0, XmlUtf8Transcoder.EncodeUniformPrefix(text.AsSpan(0, 63), output, out _));
        foreach (int index in new[] { 0, 15, 16, 31, 32, 63, 64, 65, 127, 128 })
        {
            foreach (char other in new[] { 'x', code < 0x800 ? '漢' : 'é', '\uD800', '\uDFFF',
                code >= 0xE000 ? '\uD7FF' : '\uE000', '\uFFFE', '\uFFFF' })
            {
                Array.Fill(output, (byte)0xCC);
                text[index] = other;
                int prefix = accelerated && index >= 64 ? index : 0;
                byte[] expected = Encoding.UTF8.GetBytes(new string(text, 0, prefix));
                int consumed = XmlUtf8Transcoder.EncodeUniformPrefix(text, output, out int written);
                Assert.Equal(prefix, consumed);
                Assert.Equal(expected.Length, written);
                Assert.True(output.AsSpan(0, written).SequenceEqual(expected));
                Assert.False(output.AsSpan(written).ContainsAnyExcept((byte)0xCC));
            }
            text[index] = (char)code;
        }
    }

    [Theory]
    [InlineData('漢')]
    [InlineData('ع')]
    [InlineData('अ')]
    [InlineData('\uE000')]
    public void Writers_PreserveUniformRunsMixedTailsAndBoundedWrites(char letter)
    {
        foreach (int length in new[] { 63, 64, 65, 79, 127, 255, 256, 257, 511, 1023, 1024, 1025, 4097 })
        {
            string body = new(letter, length);
            foreach (string value in new[] { body, body + "😀" + new string('x', 2048) + body })
            {
                byte[] expected = Encoding.UTF8.GetBytes(value);
                var text = new FastUtf8Buffer(new byte[expected.Length + 1024]);
                try
                {
                    FastXmlEscape.WriteText(ref text, value);
                    Assert.True(expected.AsSpan().SequenceEqual(text.WrittenSpan));
                    text.Length = 0;
                    FastXmlEscape.WriteAttribute(ref text, value);
                    Assert.True(expected.AsSpan().SequenceEqual(text.WrittenSpan));
                }
                finally { text.Dispose(); }

                var output = new ArrayBufferWriter<byte>();
                byte[] xml = Encoding.UTF8.GetBytes($"<e a=\"{value}\">{value}</e>");
                using var writer = new Utf8XmlWriter(output, 8, 64, 4, xml.Length);
                writer.StartElement("e");
                writer.Attribute("a", value);
                writer.Text(value);
                writer.EndElement();
                writer.Complete();
                Assert.True(xml.AsSpan().SequenceEqual(output.WrittenSpan));
            }
        }
    }
}
