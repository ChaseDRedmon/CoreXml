using System.Buffers;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class XmlUtf8TranscoderTests
{
    [TestCase(0x80,0x7FF,2)]
    [TestCase(0x800,0xD7FF,3)]
    [TestCase(0xE000,0xFFFD,3)]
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
            expected.Length.ShouldBe(length * width);
            byte[] bytes = new byte[expected.Length + 68];
            Array.Fill(bytes, (byte)0xCC);
            Span<byte> dest = bytes.AsSpan(3, expected.Length);

            XmlUtf8Transcoder.EncodeUniformPrefix(input, dest[..^1], out int shortWrite).ShouldBe(0);
            shortWrite.ShouldBe(0);
            bytes.AsSpan().ContainsAnyExcept((byte)0xCC).ShouldBeFalse();

            int consumed = XmlUtf8Transcoder.EncodeUniformPrefix(input, dest, out int written);
            consumed.ShouldBe(accelerated ? length : 0);
            if (accelerated)
            {
                written.ShouldBe(expected.Length);
                dest.SequenceEqual(expected).ShouldBeTrue();
                bytes.AsSpan(0, 3).ContainsAnyExcept((byte)0xCC).ShouldBeFalse();
                bytes.AsSpan(3 + written).ContainsAnyExcept((byte)0xCC).ShouldBeFalse();
            }
            else
            {
                written.ShouldBe(0);
                bytes.AsSpan().ContainsAnyExcept((byte)0xCC).ShouldBeFalse();
            }
        }
    }
    [TestCase(0x80)]
    [TestCase(0x7FF)]
    [TestCase(0x800)]
    [TestCase(0xD7FF)]
    [TestCase(0xE000)]
    [TestCase(0xFFFD)]
    public void MixedWidthsAndSurrogates_StopBeforeTheFirstChange(int code)
    {
        bool accelerated = BitConverter.IsLittleEndian && Vector128.IsHardwareAccelerated &&
            (code < 0x800 || Ssse3.IsSupported || AdvSimd.Arm64.IsSupported);
        char[] text = new string((char)code, 129).ToCharArray();
        byte[] output = new byte[text.Length * 3];
        XmlUtf8Transcoder.EncodeUniformPrefix(text.AsSpan(0, 63), output, out _).ShouldBe(0);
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
                consumed.ShouldBe(prefix);
                written.ShouldBe(expected.Length);
                output.AsSpan(0, written).SequenceEqual(expected).ShouldBeTrue();
                output.AsSpan(written).ContainsAnyExcept((byte)0xCC).ShouldBeFalse();
            }
            text[index] = (char)code;
        }
    }
    [TestCase('漢')]
    [TestCase('ع')]
    [TestCase('अ')]
    [TestCase('\uE000')]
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
                    expected.AsSpan().SequenceEqual(text.WrittenSpan).ShouldBeTrue();
                    text.Length = 0;
                    FastXmlEscape.WriteAttribute(ref text, value);
                    expected.AsSpan().SequenceEqual(text.WrittenSpan).ShouldBeTrue();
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
                xml.AsSpan().SequenceEqual(output.WrittenSpan).ShouldBeTrue();
            }
        }
    }
    [TestCase(false,255)]
    [TestCase(false,256)]
    [TestCase(false,257)]
    [TestCase(true,255)]
    [TestCase(true,256)]
    [TestCase(true,257)]
    public void UnescapedRuns_AroundEntityRespectExactBufferBoundary(bool attribute, int length)
    {
        string left = new string('漢', length - 2) + "😀";
        string right = new string('é', length - 1) + "x";
        string value = left + (attribute ? "\"" : "&") + right;
        byte[] expected = Encoding.UTF8.GetBytes("!" + left + (attribute ? "&quot;" : "&amp;") + right);

        foreach (int capacity in new[] { expected.Length - 1, expected.Length, expected.Length + 3 * length })
        {
            byte[] storage = new byte[capacity + 2];
            Array.Fill(storage, (byte)0xCC);
            var buffer = new FastUtf8Buffer(storage.AsSpan(1, capacity));
            try
            {
                buffer.WriteByte((byte)'!');
                if (attribute) FastXmlEscape.WriteAttribute(ref buffer, value);
                else FastXmlEscape.WriteText(ref buffer, value);

                expected.AsSpan().SequenceEqual(buffer.WrittenSpan).ShouldBeTrue();
                // Long runs request their exact byte count, even after an entity.
                if (length > 256 && capacity >= expected.Length)
                    buffer.WrittenSpan.Overlaps(storage.AsSpan()).ShouldBeTrue();
                storage[0].ShouldBe((byte)0xCC);
                storage[^1].ShouldBe((byte)0xCC);
            }
            finally { buffer.Dispose(); }
        }
    }
}
