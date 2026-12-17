using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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
        Assert.Equal(copy, xml);
        Assert.NotNull(value);
        Assert.Equal(73, value.Tail);
        return value;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(47)]
    [InlineData(48)]
    [InlineData(49)]
    [InlineData(1534)]
    [InlineData(1535)]
    [InlineData(1536)]
    [InlineData(1537)]
    [InlineData(3073)]
    [InlineData(8192)]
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
                Assert.Equal(expected, bytes);
                Assert.NotSame(prior, bytes);
                prior = bytes;
            }
        }
    }

    [Theory]
    [InlineData(2045)]
    [InlineData(2046)]
    [InlineData(2047)]
    [InlineData(2048)]
    [InlineData(2049)]
    public void GroupAndPaddingCanStraddleTheScratchBoundary(int at)
    {
        byte[] expected = new byte[3073];
        new Random(42).NextBytes(expected);
        string raw = Convert.ToBase64String(expected);
        foreach (bool generated in new[] { false, true })
        foreach (int length in new[] { 1, 2, 3, 4, 63, 64, 65 })
        {
            string body = raw.Insert(raw.Length - 1, "\t").Insert(at, new string(' ', length));
            Assert.Equal(expected, Decode(body, generated).Data);
        }
    }

    [Theory]
    [InlineData("A  ")]
    [InlineData("A A=A")]
    [InlineData("TQ== \r\n TWE=")]
    [InlineData("T W E = A A = =")]
    [InlineData("T Q == \tA")]
    [InlineData("A?\rAA")]
    [InlineData("A\u00A0AA=")]
    public void InvalidGroupsAndInteriorPaddingStillFail(string suffix)
    {
        foreach (bool generated in new[] { false, true })
        foreach (int length in new[] { 0, 2044, 2048, 4096 })
        {
            string text = new string('A', length) + suffix;
            Assert.Throws<FormatException>(() => Decode(text, generated));
        }
    }

    [Fact]
    public void FastReaderFinishesLargeSpacedValuesWithoutFallingBack()
    {
        byte[] expected = new byte[8194];
        new Random(123).NextBytes(expected);
        string raw = Convert.ToBase64String(expected);
        string body = raw.Insert(raw.Length - 1, "\t").Insert(2043, " \r\n\t");
        var reader = new FastXmlReader(Encoding.UTF8.GetBytes("<r><data>" + body + "</data><n>73</n></r>"));
        Assert.True(reader.SkipRootOpenTag().SequenceEqual("r"u8));
        Assert.True(reader.NextTag(out var name));
        Assert.True(name.SequenceEqual("data"u8));
        Assert.True(reader.TryReadBase64(out var decoded));
        Assert.Equal(expected, decoded);
        Assert.True(reader.NextTag(out name));
        Assert.True(name.SequenceEqual("n"u8));
        Assert.Equal("73", reader.ReadText());
        Assert.False(reader.NextTag(out _));
        Assert.True(reader.AtDocumentEnd());

        var bad = new FastXmlReader(Encoding.UTF8.GetBytes("<r><data>" + body + " AAAA</data></r>"));
        _ = bad.SkipRootOpenTag();
        Assert.True(bad.NextTag(out _));
        Assert.False(bad.TryReadBase64(out var partial));
        Assert.Empty(partial);
        Assert.True(bad.StructuralError);
    }

    [Fact]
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
                    Assert.Equal(width - keep, XmlBase64Whitespace.WhitespaceCount(span));
                    Assert.Equal(keep, XmlBase64Whitespace.RemoveSpacing(span, dest));
                    Assert.True(dest[..keep].SequenceEqual(expected.AsSpan(0, keep)));
                    Assert.Equal(0xFF, output[6]);
                    Assert.Equal(0xFF, output[7 + width]);
                }
            }
        }
    }

    [Fact]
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
                Assert.Equal(count, XmlBase64Whitespace.WhitespaceCount(raw));
                Assert.Equal(raw.Length - count, XmlBase64Whitespace.RemoveSpacing(raw, dest));
                if (count == 0) Assert.Equal(raw, dest);
                else Assert.Equal(-1, dest.AsSpan(0, dest.Length - 1).IndexOfAnyExcept((byte)'A'));
            }
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlBase64Whitespace.RemoveSpacing(raw, new byte[132]));

        // In-place compaction (overlapOffset == 0) must succeed across all widths.
        byte[] inplace = Encoding.ASCII.GetBytes(" A B\tC\rD\nE F G H I J K L M N O P Q R S T U V W X Y Z 0 1 2 3 4 5 6 7 8 9 + / = ");
        int kept = XmlBase64Whitespace.RemoveSpacing(inplace, inplace);
        Assert.Equal("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+/=", Encoding.ASCII.GetString(inplace, 0, kept));

        // Positive-offset overlap must be rejected cleanly.
        byte[] overlapBuf = new byte[128];
        var ex = Assert.Throws<ArgumentException>(() => XmlBase64Whitespace.RemoveSpacing(overlapBuf.AsSpan(0, 64), overlapBuf.AsSpan(1, 64)));
        Assert.Equal("destination", ex.ParamName);
    }
}
