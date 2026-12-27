using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlNormalizationScanTests
{
    [Test]
    public void SpaceAndAttributeSearches_MatchOnlyTheXmlSets()
    {
        byte[] bytes = new byte[177];
        byte[] pad = new byte[179];
        Array.Fill(bytes, (byte)'x');
        Array.Fill(pad, (byte)' ');
        var text = bytes.AsSpan(5, 159);
        var white = pad.AsSpan(7, 159);
        var chars = new string('x', 170).ToCharArray().AsSpan(3, 159);
        var spaces = new string('\t', 170).ToCharArray().AsSpan(9, 159);
        for (int code = 0; code <= char.MaxValue; code++)
        {
            bool ws = code is 9 or 10 or 13 or 32;
            int i = code % chars.Length;
            chars[i] = spaces[i] = (char)code;
            XmlCharacterScan.IndexOfSpace(chars).ShouldBe(ws ? i : -1);
            XmlCharacterScan.IndexOfNonSpace(spaces).ShouldBe(ws ? -1 : i);
            chars[i] = 'x';
            spaces[i] = '\t';

            if (code > 255) continue;
            int expected = code is 9 or 10 or 13 or 38 ? i : -1;
            text[i] = white[i] = (byte)code;
            XmlByteScan.IndexOfAttributeSpecial(text).ShouldBe(expected);
            XmlByteScan.IndexOfSpace(text).ShouldBe(ws ? i : -1);
            XmlByteScan.IndexOfNonSpace(white).ShouldBe(ws ? -1 : i);
            XmlByteScan.LastIndexOfNonSpace(white).ShouldBe(ws ? -1 : i);
            text[i] = (byte)'x';
            white[i] = (byte)' ';
        }
    }
    [TestCase('\r')]
    [TestCase('\n')]
    [TestCase('\t')]
    [TestCase(' ')]
    public void SpaceRuns_DoNotCrossTheSpanBoundary(char space)
    {
        for (int i = 0; i <= 161; i++)
        {
            string pad = new(space, i);
            byte[] data = Encoding.UTF8.GetBytes("!" + pad + "élève" + pad + "?");
            ReadOnlySpan<byte> slice = data.AsSpan(1, data.Length - 2);
            "élève"u8.SequenceEqual(Utf8XmlPrimitives.TrimXmlSpace(slice)).ShouldBeTrue();
            slice[..(i + 7)].SequenceEqual(Utf8XmlPrimitives.TrimEndXmlSpace(slice)).ShouldBeTrue();
            Utf8XmlPrimitives.TrimXmlSpace(slice[..i]).IsEmpty.ShouldBeTrue();
            XmlByteScan.IndexOfNonSpace(slice[..i]).ShouldBe(-1);
            XmlByteScan.LastIndexOfNonSpace(slice[..i]).ShouldBe(-1);
            XmlByteScan.IndexOfNonSpace(slice).ShouldBe(i);
            XmlByteScan.LastIndexOfNonSpace(slice).ShouldBe(i + 6);
            XmlCharacterScan.IndexOfNonSpace(pad).ShouldBe(-1);
            Utf8XmlPrimitives.IsAllXmlSpace(pad).ShouldBe(i != 0);
        }
    }

    [Test]
    public void Xml10Normalization_OnlyChangesCrAndCrLf()
    {
        const string other = "é\n\u0085\u2028\u2029😀";
        Utf8XmlPrimitives.NormalizeLineEndings(other).ShouldBeSameAs(other);
        for (int i = 0; i <= 161; i++)
        {
            string prefix = new('λ', i);
            foreach (string suffix in new[] { "\r", "\r\n", "\r\r\n", "\n\r\n\r", "\r" + other + "\r\n" })
            {
                string input = prefix + suffix + prefix + "\r\n";
                string pairsRemoved = input.Replace("\r\n", "\n", StringComparison.Ordinal);
                XmlCharacterScan.CountCrLf(input).ShouldBe(input.Length - pairsRemoved.Length);
                Utf8XmlPrimitives.NormalizeLineEndings(input).ShouldBe(pairsRemoved.Replace('\r', '\n'));
            }
        }
        string dense = string.Concat(Enumerable.Repeat("\r\n\r\r\n\u0085", 2049));
        XmlCharacterScan.CountCrLf(dense).ShouldBe(4098);
        Utf8XmlPrimitives.NormalizeLineEndings(dense).ShouldBe(string.Concat(Enumerable.Repeat("\n\n\n\u0085", 2049)));
    }
    [TestCase(true,true)]
    [TestCase(true,false)]
    [TestCase(false,true)]
    [TestCase(false,false)]
    public void Normalization_HandlesDenseEntitiesSparseUnicodeAndInPlaceCopies(bool expand, bool attribute)
    {
        const string encoded = "&amp;&lt;&quot;&apos;&gt;&#x1F600;&#65;&#xD;&amp;lt;";
        string decoded = expand ? "&<\"'>😀A\r&lt;" : encoded;
        foreach (int n in new[] { 0, 1, 3, 4, 7, 8, 12, 15, 16, 31, 32, 63, 64, 65, 129, 2049 })
        {
            string run = new string('a', n) + "漢😀";
            string raw = string.Concat(Enumerable.Repeat(run + "\r\n\n\t" + encoded + run + "\r", 3)) + run;
            string expected = string.Concat(Enumerable.Repeat(run + (attribute ? "   " : "\n\n\t") +
                decoded + run + (attribute ? " " : "\n"), 3)) + run;
            byte[] input = Encoding.UTF8.GetBytes(raw);
            byte[] output = Encoding.UTF8.GetBytes(expected);
            byte[] buffer = new byte[input.Length + 18];
            foreach (bool inPlace in new[] { false, true })
            {
                Array.Fill(buffer, (byte)0xCD);
                Span<byte> body = buffer.AsSpan(7, input.Length);
                if (inPlace) input.CopyTo(body);
                ReadOnlySpan<byte> source = inPlace ? body : input;
                int written = Utf8XmlPrimitives.UnescapeToUtf8(source, expand, attribute, body[..output.Length]);
                written.ShouldBe(output.Length);
                output.AsSpan().SequenceEqual(body[..written]).ShouldBeTrue();
                buffer.AsSpan(0, 7).ContainsAnyExcept((byte)0xCD).ShouldBeFalse();
                if (inPlace) body[written..].SequenceEqual(input.AsSpan(written)).ShouldBeTrue();
                else body[written..].ContainsAnyExcept((byte)0xCD).ShouldBeFalse();
                buffer.AsSpan(7 + body.Length).ContainsAnyExcept((byte)0xCD).ShouldBeFalse();
            }
        }
    }
    [TestCase(1)]
    [TestCase(15)]
    [TestCase(16)]
    [TestCase(31)]
    [TestCase(32)]
    [TestCase(64)]
    [TestCase(257)]
    [TestCase(4097)]
    public void Writer_PreservesLiteralXmlSpaceAndRejectsOtherSeparators(int length)
    {
        string pad = new string(' ', length) + "\t\r\n";
        byte[] expected = Encoding.UTF8.GetBytes(pad + "<e>" + pad + "</e>" + pad);
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, 8, 64, 16, expected.Length, false, true);
        writer.DocumentWhitespace(pad);
        writer.StartElement("e");
        writer.LiteralElementWhitespace(pad);
        writer.EndElement();
        writer.DocumentWhitespace(pad);
        writer.Complete();
        expected.AsSpan().SequenceEqual(sink.WrittenSpan).ShouldBeTrue();

        foreach (char other in new[] { '\u0085', '\u2028', '\u00A0', '\v', 'x' })
        {
            var rejected = new ArrayBufferWriter<byte>();
            using var invalid = new Utf8XmlWriter(rejected, 8, 64, 16, expected.Length, false, true);
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => invalid.DocumentWhitespace(pad + other));
            rejected.WrittenCount.ShouldBe(0);
        }
    }
}
