using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlClosingMarkTests
{
    [Fact]
    public void RunsStopBeforeControlsReferencesAndUnvalidatedScalars()
    {
        Span<char> run = stackalloc char[73];
        run.Fill('x');
        run[0] = '>';
        for (int code = 0; code <= char.MaxValue; code++)
        {
            int at = 1 + code % (run.Length - 2);
            run[at] = (char)code;
            int expected = code is >= ' ' and <= 0xD7FF and not ('<' or '&') ? run.Length : at;
            Assert.Equal(expected, XmlBufferedScan.CountTextWithClosingMarks(run));
            run[at] = 'x';
        }
    }

    [Fact]
    public void RunsLeaveTheClosingDelimiterOrItsPossiblePrefixForTheLexer()
    {
        Span<char> run = stackalloc char[520];
        run.Fill('>');
        for (int i = 0; i <= run.Length - 3; i++)
        {
            run[i] = run[i + 1] = ']';
            Assert.Equal(Math.Min(i, 512), XmlBufferedScan.CountTextWithClosingMarks(run));
            if (i >= 4 && i <= 510)
            {
                Assert.Equal(i, XmlBufferedScan.CountTextWithClosingMarks(run[..(i + 1)]));
                Assert.Equal(i, XmlBufferedScan.CountTextWithClosingMarks(run[..(i + 2)]));
            }
            run[i] = run[i + 1] = '>';
        }
        Assert.Equal(6, XmlBufferedScan.CountTextWithClosingMarks("]>]]x>"));
        Assert.Equal(3, XmlBufferedScan.CountTextWithClosingMarks("]]]]]>"));
    }

    [Fact]
    public void APreviousBracketOrCapturedInputPreventsSkippingClosingMarks()
    {
        const string raw = ">]plain<x/>";
        using var input = new ParserInput(new StringReader(raw));
        Assert.Equal((int)'>', input.Peek());
        var start = input.Location;
        Assert.False(input.TryReadBufferedPrintableText(false, out _, out _));
        input.BeginCapture();
        Assert.False(input.TryReadBufferedPrintableText(true, out _, out _));
        Assert.Empty(input.EndCapture());
        Assert.Equal(start, input.Location);
        Assert.True(input.TryReadBufferedPrintableText(true, out var text, out bool beforeMarkup));
        Assert.Equal(">]plain", text.ToString());
        Assert.True(beforeMarkup);
        Assert.Equal(start.Column + text.Length, input.Location.Column);
        Assert.Equal((int)'<', input.Peek());

        foreach (string isolated in new[] { "]\txyz", "]<n/>", "]&amp;", ">\nxyz", "><n/>", ">&amp;", ">😀x", ">]x" })
        {
            using var single = new ParserInput(new StringReader(isolated));
            Assert.Equal((int)isolated[0], single.Peek());
            var origin = single.Location;
            Assert.False(single.TryReadBufferedPrintableText(true, out _, out _));
            Assert.Equal(origin, single.Location);
            Assert.Equal((int)isolated[0], single.Peek());
        }
    }

    [Fact]
    public async Task ReadsLiteralAndReferencedClosingMarksAcrossRefills()
    {
        string value = string.Concat(Enumerable.Repeat(">]x]]a>]", 170));
        string xml = "<r>" + value + "]]&gt;&#93;]>]]\r\n>😀\t&gt;<tail/></r>";
        string expected = value + "]]>]]>]]\n>😀\t>";
        foreach (bool fourth in new[] { false, true })
        foreach (int cap in new[] { 1, 2, 3, 7, 16, 31, 57, 511, 512, 513, 4096 })
        {
            using var source = new StandardXmlReader(new StringReader(xml), bufferSize: 1,
                allowDtd: true, fourthEdition: fourth);
            using var reader = new StandardXmlReader(new StringReader(xml), bufferSize: cap,
                documentLimit: xml.Length, fourthEdition: fourth);
            int nodes = 0;
            while (true)
            {
                bool more = source.Read();
                Assert.Equal(more, await reader.ReadAsync());
                if (!more) break;
                Assert.Equal((source.NodeType, source.Name, source.Value, source.LineNumber, source.LinePosition),
                    (reader.NodeType, reader.Name, reader.Value, reader.LineNumber, reader.LinePosition));
                if (reader.NodeType == CoreXmlNodeType.Text)
                {
                    Assert.Equal(expected, reader.Value);
                    nodes++;
                }
            }
            Assert.Equal(1, nodes);
            Assert.Equal(xml.Length, reader.Input.Budget.DocumentCharacters);
        }
    }

    [Fact]
    public async Task AForbiddenDelimiterSplitAtEitherBracketKeepsItsErrorLocation()
    {
        foreach (int n in new[] { 1, 4, 13, 31, 127, 509, 510, 511, 512, 513, 1023 })
        foreach (string suffix in new[] { "]]>", "]]]]>", "\u0001", "\uD800", "\uFFFE", "&unknown;" })
        {
            string prefix = "<r>line\r\n" + new string('>', n);
            string xml = prefix + suffix + "]>more text</r>";
            using var source = new StandardXmlReader(new StringReader(xml), bufferSize: 1);
            Assert.True(source.Read());
            var expected = Assert.Throws<ParserFailure>(() => source.Read());
            foreach (int cap in new[] { prefix.Length, prefix.Length + 1, prefix.Length + 2, xml.Length })
            {
                using var reader = new StandardXmlReader(new StringReader(xml), bufferSize: cap);
                Assert.True(await reader.ReadAsync());
                var actual = await Assert.ThrowsAsync<ParserFailure>(async () => { await reader.ReadAsync(); });
                Assert.Equal((expected.Code, expected.Location, expected.Message), (actual.Code, actual.Location, actual.Message));
                Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            }
        }
    }
}
