using System.Text;
using CoreXml;
using CoreXml.Internal;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlSpacedBase64Tests
{
    private static readonly XmlSerializerOptions Options = new();

    private static SegmentedBinaryMessage Decode(string body, bool generated)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<SegmentedBinaryMessage><Data>" + body +
            "</Data><Tail>73</Tail></SegmentedBinaryMessage>");
        byte[] copy = (byte[])xml.Clone();
        var value = generated
            ? Serializer.Deserialize<SegmentedBinaryMessage>(xml, SegmentedBinaryContext.Default)
            : Serializer.Deserialize<SegmentedBinaryMessage>(xml, Options);
        xml.ShouldBe(copy);
        value.ShouldNotBeNull();
        value.Tail.ShouldBe(73);
        return value;
    }
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(47)]
    [TestCase(48)]
    [TestCase(49)]
    [TestCase(1534)]
    [TestCase(1535)]
    [TestCase(1536)]
    [TestCase(1537)]
    [TestCase(3073)]
    [TestCase(8192)]
    public void SpacingPreservesEveryGroupAndResultOwnership(int size)
    {
        byte[] expected = new byte[size];
        for (int i = 0; i < size; i++) expected[i] = (byte)(i * 13 + 29);
        string raw = Convert.ToBase64String(expected);
        string wrapped = Convert.ToBase64String(expected, Base64FormattingOptions.InsertLineBreaks);
        string tight = string.Join(" ", raw.ToCharArray());
        foreach (bool generated in new[] { false, true })
        {
            byte[]? prior = null;
            foreach (string body in new[] { raw, " \r\n" + raw + "\t ", wrapped, tight,
                raw.Insert(1, " \t\r\n"), raw.Insert(raw.Length - 1, new string(' ', 4097)),
                raw.Insert(2, "&#x9;"), "<![CDATA[" + raw + "]]>" })
            {
                var bytes = Decode(body, generated).Data;
                bytes.ShouldBe(expected);
                bytes.ShouldNotBeSameAs(prior);
                prior = bytes;
            }
        }
    }
    [TestCase(2045)]
    [TestCase(2046)]
    [TestCase(2047)]
    [TestCase(2048)]
    [TestCase(2049)]
    public void GroupAndPaddingCanStraddleTheScratchBoundary(int at)
    {
        byte[] expected = new byte[3073];
        new Random(42).NextBytes(expected);
        string raw = Convert.ToBase64String(expected);
        foreach (bool generated in new[] { false, true })
        foreach (int length in new[] { 1, 2, 3, 4, 63, 64, 65 })
        {
            string body = raw.Insert(raw.Length - 1, "\t").Insert(at, new string(' ', length));
            Decode(body, generated).Data.ShouldBe(expected);
        }
    }
    [TestCase("A  ")]
    [TestCase("A A=A")]
    [TestCase("TQ== \r\n TWE=")]
    [TestCase("T W E = A A = =")]
    [TestCase("T Q == \tA")]
    [TestCase("A?\rAA")]
    [TestCase("A\u00A0AA=")]
    public void InvalidGroupsAndInteriorPaddingStillFail(string suffix)
    {
        foreach (bool generated in new[] { false, true })
        foreach (int length in new[] { 0, 2044, 2048, 4096 })
        {
            string text = new string('A', length) + suffix;
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Decode(text, generated));
        }
    }

    [Test]
    public void FastReaderFinishesLargeSpacedValuesWithoutFallingBack()
    {
        byte[] expected = new byte[8194];
        new Random(123).NextBytes(expected);
        string raw = Convert.ToBase64String(expected);
        string body = raw.Insert(raw.Length - 1, "\t").Insert(2043, " \r\n\t");
        var reader = new FastXmlReader(Encoding.UTF8.GetBytes("<r><data>" + body + "</data><n>73</n></r>"));
        reader.SkipRootOpenTag().SequenceEqual("r"u8).ShouldBeTrue();
        reader.NextTag(out var name).ShouldBeTrue();
        name.SequenceEqual("data"u8).ShouldBeTrue();
        reader.TryReadBase64(out var decoded).ShouldBeTrue();
        decoded.ShouldBe(expected);
        reader.NextTag(out name).ShouldBeTrue();
        name.SequenceEqual("n"u8).ShouldBeTrue();
        reader.ReadText().ShouldBe("73");
        reader.NextTag(out _).ShouldBeFalse();
        reader.AtDocumentEnd().ShouldBeTrue();

        var bad = new FastXmlReader(Encoding.UTF8.GetBytes("<r><data>" + body + " AAAA</data></r>"));
        _ = bad.SkipRootOpenTag();
        bad.NextTag(out _).ShouldBeTrue();
        bad.TryReadBase64(out var partial).ShouldBeFalse();
        partial.ShouldBeEmpty();
        bad.StructuralError.ShouldBeTrue();
    }

    [Test]
    public void MasksKeepNonWhitespaceBytesInOrderAcrossUnalignedLanes()
    {
        byte[] input = new byte[144];
        byte[] output = new byte[150];
        byte[] expected = new byte[144];
        // Every 16-bit mask, then every 8-bit mask at each wider lane position.
        foreach (int width in new[] { 16, 32, 64, 129 })
        {
            Span<byte> span = input.AsSpan(5, width);
            Span<byte> dest = output.AsSpan(7, width);
            int patterns = width == 16 ? 65536 : 256;
            for (int bits = 0; bits < patterns; bits++)
            {
                for (int start = 0; start < width; start += width == 16 ? 16 : 8)
                {
                    int keep = 0;
                    for (int i = 0; i < width; i++)
                    {
                        bool remove = i >= start && i < start + 16 && (bits & (1 << (i - start))) != 0;
                        byte value = remove ? (byte)" \t\r\n"[i & 3] : (byte)(i + 35);
                        span[i] = value;
                        if (!remove) expected[keep++] = value;
                    }
                    output.AsSpan().Fill(0xFF);
                    XmlBase64Whitespace.WhitespaceCount(span).ShouldBe(width - keep);
                    XmlBase64Whitespace.RemoveSpacing(span, dest).ShouldBe(keep);
                    dest[..keep].SequenceEqual(expected.AsSpan(0, keep)).ShouldBeTrue();
                    output[6].ShouldBe((byte)0xFF);
                    output[7 + width].ShouldBe((byte)0xFF);
                }
            }
        }
    }

    [Test]
    public void OnlyFourXmlSpaceBytesAreRemoved()
    {
        byte[] raw = new byte[133];
        byte[] dest = new byte[133];
        foreach (int offset in new[] { 0, 7, 8, 15, 16, 31, 32, 63, 64, 126, 132 })
        {
            Array.Fill(raw, (byte)'A');
            for (int code = 0; code < 256; code++)
            {
                raw[offset] = (byte)code;
                int count = code is 9 or 10 or 13 or 32 ? 1 : 0;
                XmlBase64Whitespace.WhitespaceCount(raw).ShouldBe(count);
                XmlBase64Whitespace.RemoveSpacing(raw, dest).ShouldBe(raw.Length - count);
                if (count == 0) dest.ShouldBe(raw);
                else dest.AsSpan(0, dest.Length - 1).IndexOfAnyExcept((byte)'A').ShouldBe(-1);
            }
        }
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlBase64Whitespace.RemoveSpacing(raw, new byte[132]));

        // In-place compaction (overlapOffset == 0) must succeed across all widths.
        byte[] inplace = Encoding.ASCII.GetBytes(" A B\tC\rD\nE F G H I J K L M N O P Q R S T U V W X Y Z 0 1 2 3 4 5 6 7 8 9 + / = ");
        int kept = XmlBase64Whitespace.RemoveSpacing(inplace, inplace);
        Encoding.ASCII.GetString(inplace, 0, kept).ShouldBe("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+/=");

        // Positive-offset overlap must be rejected cleanly.
        byte[] overlapBuf = new byte[128];
        var ex = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlBase64Whitespace.RemoveSpacing(overlapBuf.AsSpan(0, 64), overlapBuf.AsSpan(1, 64)));
        ex.ParamName.ShouldBe("destination");
    }
}
