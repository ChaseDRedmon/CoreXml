using System.Buffers;
using System.Text;
using System.Text.Xml.Dom;
using System.Text.Xml.Internal;
using Xunit;

namespace System.Text.Xml.Tests;

public sealed class P22CoreSimdTests
{
    [Fact]
    public void XmlAsciiWrite_AllLengths0To257_PlainAsciiMatchesByteForByte()
    {
        for (int len = 0; len <= 257; len++)
        {
            char[] chars = new char[len];
            byte[] expected = new byte[len];
            for (int i = 0; i < len; i++)
            {
                // Valid printable ASCII excluding '"', '&', '<', '>'
                char c = (char)('a' + (i % 26));
                chars[i] = c;
                expected[i] = (byte)c;
            }

            byte[] dstText = new byte[len];
            int textWritten = XmlAsciiWrite.ValidateAndNarrowPlainText(chars, dstText);
            if (len < 16)
            {
                Assert.Equal(0, textWritten);
            }
            else
            {
                Assert.Equal(len, textWritten);
                Assert.Equal(expected, dstText);
            }

            byte[] dstAttr = new byte[len];
            int attrWritten = XmlAsciiWrite.ValidateAndNarrowPlainAttribute(chars, dstAttr);
            if (len < 16)
            {
                Assert.Equal(0, attrWritten);
            }
            else
            {
                Assert.Equal(len, attrWritten);
                Assert.Equal(expected, dstAttr);
            }
        }
    }

    [Fact]
    public void XmlAsciiWrite_SpecialCharAtEveryPosition0To128_StopsAtExactIndex()
    {
        char[] textStopChars = ['&', '<', '>', '\r', '\0', '\u0008', '\u000B', '\u001F', '\u0080', 'é', '€', '\uD800', '\uFFFE', '\uFFFF'];
        char[] textAllowChars = ['\t', '\n', '"', ' ', '\u007F'];
        char[] attrStopChars = ['"', '&', '<', '>', '\t', '\n', '\r', '\0', '\u001F', '\u0080', 'é', '€', '\uD800', '\uFFFE', '\uFFFF'];

        char[] src = new char[129];
        byte[] dst = new byte[129];

        foreach (char stop in textStopChars)
        {
            for (int pos = 0; pos < src.Length; pos++)
            {
                Array.Fill(src, 'x');
                src[pos] = stop;
                int written = XmlAsciiWrite.ValidateAndNarrowPlainText(src, dst);
                Assert.Equal(pos, written);
                for (int j = 0; j < pos; j++) Assert.Equal((byte)'x', dst[j]);
            }
        }

        foreach (char allow in textAllowChars)
        {
            for (int pos = 0; pos < src.Length; pos++)
            {
                Array.Fill(src, 'x');
                src[pos] = allow;
                int written = XmlAsciiWrite.ValidateAndNarrowPlainText(src, dst);
                Assert.Equal(src.Length, written);
                Assert.Equal((byte)allow, dst[pos]);
            }
        }

        foreach (char stop in attrStopChars)
        {
            for (int pos = 0; pos < src.Length; pos++)
            {
                Array.Fill(src, 'x');
                src[pos] = stop;
                int written = XmlAsciiWrite.ValidateAndNarrowPlainAttribute(src, dst);
                Assert.Equal(pos, written);
                for (int j = 0; j < pos; j++) Assert.Equal((byte)'x', dst[j]);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(31)]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(129)]
    [InlineData(512)]
    [InlineData(1024)]
    [InlineData(1025)]
    [InlineData(4096)]
    [InlineData(16384)]
    public void Utf8XmlWriter_And_FastXmlEscape_Lengths0To16KiB_ProduceIdenticalOutput(int length)
    {
        string plain = new string('A', length);
        string withEscape = length == 0 ? string.Empty : new string('B', length / 2) + "&<>\"\t\n\r" + new string('C', length - (length / 2));
        string withUnicode = length == 0 ? string.Empty : new string('D', length / 2) + "é€😀" + new string('E', length - (length / 2));

        foreach (string sample in new[] { plain, withEscape, withUnicode })
        {
            // Utf8XmlWriter text
            var wBuf = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8XmlWriter(wBuf))
            {
                writer.StartElement("Root");
                writer.Attribute("a", sample);
                writer.Text(sample);
                writer.EndElement();
                writer.Complete();
            }

            // FastXmlEscape text & attribute
            var fastBuf = new FastUtf8Buffer();
            try
            {
                fastBuf.Write("<Root a=\""u8);
                FastXmlEscape.WriteAttribute(ref fastBuf, sample);
                fastBuf.Write("\">"u8);
                FastXmlEscape.WriteText(ref fastBuf, sample);
                fastBuf.Write("</Root>"u8);

                Assert.Equal(wBuf.WrittenSpan.ToArray(), fastBuf.WrittenSpan.ToArray());
            }
            finally
            {
                fastBuf.Dispose();
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(64)]
    [InlineData(200)]
    [InlineData(1023)]
    [InlineData(2048)]
    public void Utf8XmlWriter_Text_InvalidCharactersRejectAtomicallyWithoutCorruptingOutput(int badIndex)
    {
        char[] chars = new char[badIndex + 20];
        Array.Fill(chars, 'a');
        chars[badIndex] = '\u000B';
        string invalid = new(chars);

        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink);
        writer.StartElement("Root");
        int bytesBeforeText = sink.WrittenCount;

        Assert.Throws<ArgumentException>(() => writer.Text(invalid));
        Assert.Equal(bytesBeforeText, sink.WrittenCount);
    }

    [Fact]
    public void Utf8XmlWriter_MaxDocumentBytes_EnforcedOnFusedLongAsciiText()
    {
        var sink1 = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(sink1, new XmlWriterOptions { MaxDocumentBytes = 300 }))
        {
            writer.StartElement("Root");
            Assert.Throws<InvalidOperationException>(() => writer.Text(new string('x', 500)));
        }

        // Also cover WriteEscaped multi-chunk fused path (> 1024 chars).
        var sink2 = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(sink2, new XmlWriterOptions { MaxDocumentBytes = 1500 }))
        {
            writer.StartElement("Root");
            Assert.Throws<InvalidOperationException>(() => writer.Text(new string('x', 2000)));
        }
    }

    [Fact]
    public void Utf8XmlReader_TryReadScalarElement_HandlesUnicodeCrAndBracketsAndRejectsInvalid()
    {
        XmlScalarElement name = new("Name");
        string longUnicode = string.Concat(Enumerable.Repeat("José García 日本語 😀 ", 5));
        string xml = $"<Root><Name>José</Name><Name>{longUnicode}</Name><Name>a\r\nb</Name><Name>x]y]]z</Name></Root>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        var reader = new Utf8XmlReader(utf8);
        Assert.True(reader.Read()); // <Root>

        Assert.True(reader.TryReadScalarElement(name, out ReadOnlySpan<byte> r1, out bool e1));
        Assert.False(e1);
        Assert.Equal("José", Encoding.UTF8.GetString(r1));

        Assert.True(reader.TryReadScalarElement(name, out ReadOnlySpan<byte> r2, out bool e2));
        Assert.False(e2);
        Assert.Equal(longUnicode, Encoding.UTF8.GetString(r2));

        Assert.True(reader.TryReadScalarElement(name, out ReadOnlySpan<byte> r3, out bool e3));
        Assert.True(e3);
        Assert.Equal("a\r\nb", Encoding.UTF8.GetString(r3));

        Assert.True(reader.TryReadScalarElement(name, out ReadOnlySpan<byte> r4, out bool e4));
        Assert.False(e4);
        Assert.Equal("x]y]]z", Encoding.UTF8.GetString(r4));

        Assert.True(reader.Read()); // </Root>
        Assert.Equal(XmlTokenType.EndElement, reader.TokenType);

        // Forbidden ']]>' must return false without advancing, then normal Read throws FormatException.
        byte[] badCdataEnd = "<Root><Name>abc]]>def</Name></Root>"u8.ToArray();
        var badReader = new Utf8XmlReader(badCdataEnd);
        Assert.True(badReader.Read());
        long before = badReader.BytesConsumed;
        Assert.False(badReader.TryReadScalarElement(name, out _, out _));
        Assert.Equal(before, badReader.BytesConsumed);
        Assert.True(badReader.Read()); // <Name>
        Assert.Throws<FormatException>(() =>
        {
            var r = new Utf8XmlReader(badCdataEnd);
            while (r.Read()) { }
        });

        // Forbidden U+FFFE (EF BF BE) must return false without advancing.
        byte[] badNonChar = [.. "<Root><Name>hello"u8, 0xEF, 0xBF, 0xBE, .. "world</Name></Root>"u8];
        var badReader2 = new Utf8XmlReader(badNonChar);
        Assert.True(badReader2.Read());
        long before2 = badReader2.BytesConsumed;
        Assert.False(badReader2.TryReadScalarElement(name, out _, out _));
        Assert.Equal(before2, badReader2.BytesConsumed);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(17)]
    [InlineData(32)]
    public void Utf8XmlReader_MultiSegmentUnreadSpanScanning_MatchesSingleSegmentExactly(int chunkSize)
    {
        string longName = "VeryLongHealthcareElementName" + new string('X', 50);
        string longAttr = "veryLongAttributeName" + new string('Y', 50);
        string longPiTarget = "customPiTarget" + new string('Z', 50);
        string ws = new string(' ', 40) + "\r\n\t" + new string(' ', 30);
        string xml =
            ws +
            $"<?{longPiTarget}{ws}payload é€😀 data?>" +
            ws +
            $"<{longName}{ws}{longAttr}  =  \"attr é€😀 &amp; value\"  short='1'>" +
            $"<!-- comment é€😀 {new string('-', 1)} body -->" +
            "<![CDATA[cdata é€😀 ] body]]>" +
            $"text é€😀 &lt;ok&gt; {new string('A', 80)}" +
            $"</{longName}{ws}>" +
            ws;

        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        List<(XmlTokenType Type, string Name, string Value, bool Escaped)> expected = ReadAllTokens(new ReadOnlySequence<byte>(utf8));
        List<(XmlTokenType Type, string Name, string Value, bool Escaped)> actual = ReadAllTokens(CreateChunkedSequence(utf8, chunkSize));

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Utf8XmlReader_MultiSegment_RejectsSplitForbiddenNonCharacters(int chunkSize)
    {
        byte[] badDoc = [.. "<Root>"u8, .. Encoding.UTF8.GetBytes(new string('a', 20)), 0xEF, 0xBF, 0xBE, .. Encoding.UTF8.GetBytes(new string('b', 20)), .. "</Root>"u8];
        ReadOnlySequence<byte> seq = CreateChunkedSequence(badDoc, chunkSize);

        Assert.Throws<FormatException>(() =>
        {
            var reader = new Utf8XmlReader(seq, isFinalBlock: true);
            while (reader.Read()) { }
        });
    }

    [Fact]
    public void XmlDocument_AsciiEqualsAndEditionQNameValidation_WorksForAsciiAndUnicode()
    {
        string xml = "<ns:Root xmlns:ns=\"urn:example:é€\" attr=\"plainValue\" uni=\"café😀\">" +
                     "<ns:Item>café😀</ns:Item>" +
                     "<ns:Ascii>plainAsciiToken1234567890</ns:Ascii>" +
                     "</ns:Root>";

        using XmlDocument doc = XmlDocument.Parse(xml);
        XmlElementView root = doc.RootElement;

        Assert.True(root.LocalNameEquals("Root"));
        Assert.False(root.LocalNameEquals("Rooo"));
        Assert.True(root.NamespaceUriEquals("urn:example:é€"));
        Assert.True(root.NamespaceUriEquals("urn:example:é€"u8));
        Assert.False(root.NamespaceUriEquals("urn:example:XXXX"u8));
        Assert.False(root.NamespaceUriEquals("urn:example:é"u8));

        Assert.True(root.TryGetAttribute("attr", out string? attrVal));
        Assert.Equal("plainValue", attrVal);
        Assert.True(root.TryGetAttribute("uni", out string? uniVal));
        Assert.Equal("café😀", uniVal);

        // Verify attribute ValueEquals across ASCII & non-ASCII & length-equal mismatches
        foreach (XmlAttributeView attr in root.EnumerateAttributes())
        {
            if (attr.LocalNameEquals("attr"u8))
            {
                Assert.True(attr.ValueEquals("plainValue"));
                Assert.False(attr.ValueEquals("plainValuX"));
                Assert.False(attr.ValueEquals("plain"));
            }
            else if (attr.LocalNameEquals("uni"u8))
            {
                Assert.True(attr.ValueEquals("café😀"));
                Assert.False(attr.ValueEquals("caféXXXX")); // 8 chars vs 9 UTF-8 bytes
                Assert.False(attr.ValueEquals("123456789")); // 9 ASCII chars vs 9 UTF-8 bytes!
            }
        }

        // Verify Fourth Edition QName rules are still enforced by Utf8XmlReader during XmlDocument.Parse
        // U+037F (Greek Capital Letter Yot) is allowed in Fifth Edition NameStartChar, disallowed in Fourth Edition.
        string fifthOnly = "<\u037F/>";
        using (XmlDocument fifthDoc = XmlDocument.Parse(fifthOnly, new Utf8XmlReaderOptions { Edition = Xml10Edition.Fifth }))
        {
            Assert.Equal("\u037F", fifthDoc.RootElement.LocalName);
        }
        Assert.Throws<FormatException>(() =>
            XmlDocument.Parse(fifthOnly, new Utf8XmlReaderOptions { Edition = Xml10Edition.Fourth }));
    }

    private static List<(XmlTokenType Type, string Name, string Value, bool Escaped)> ReadAllTokens(ReadOnlySequence<byte> seq)
    {
        var list = new List<(XmlTokenType, string, string, bool)>();
        var reader = new Utf8XmlReader(seq, isFinalBlock: true);
        while (reader.Read())
        {
            string name = reader.TokenType is XmlTokenType.StartElement or XmlTokenType.EndElement or XmlTokenType.Attribute or XmlTokenType.ProcessingInstruction
                ? reader.GetName()
                : string.Empty;
            string value = reader.TokenType is XmlTokenType.Attribute or XmlTokenType.Text or XmlTokenType.Whitespace or XmlTokenType.Comment or XmlTokenType.CData or XmlTokenType.ProcessingInstruction
                ? reader.GetString()
                : string.Empty;
            list.Add((reader.TokenType, name, value, reader.ValueIsEscaped));
        }
        return list;
    }

    private static ReadOnlySequence<byte> CreateChunkedSequence(byte[] data, int chunkSize)
    {
        if (data.Length == 0)
            return ReadOnlySequence<byte>.Empty;

        TestSegment? first = null;
        TestSegment? last = null;
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            int len = Math.Min(chunkSize, data.Length - offset);
            byte[] copy = new byte[len];
            Buffer.BlockCopy(data, offset, copy, 0, len);
            if (first is null)
            {
                first = last = new TestSegment(copy);
            }
            else
            {
                last = last!.Append(copy);
            }
        }
        return new ReadOnlySequence<byte>(first!, 0, last!, last!.Memory.Length);
    }

    private sealed class TestSegment : ReadOnlySequenceSegment<byte>
    {
        public TestSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public TestSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new TestSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
