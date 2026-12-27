using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlClosingMarkTests
{
    [Test]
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
            XmlBufferedScan.CountTextWithClosingMarks(run).ShouldBe(expected);
            run[at] = 'x';
        }
    }

    [Test]
    public void RunsLeaveTheClosingDelimiterOrItsPossiblePrefixForTheLexer()
    {
        Span<char> run = stackalloc char[520];
        run.Fill('>');
        for (int i = 0; i <= run.Length - 3; i++)
        {
            run[i] = run[i + 1] = ']';
            XmlBufferedScan.CountTextWithClosingMarks(run).ShouldBe(Math.Min(i, 512));
            if (i >= 4 && i <= 510)
            {
                XmlBufferedScan.CountTextWithClosingMarks(run[..(i + 1)]).ShouldBe(i);
                XmlBufferedScan.CountTextWithClosingMarks(run[..(i + 2)]).ShouldBe(i);
            }
            run[i] = run[i + 1] = '>';
        }
        XmlBufferedScan.CountTextWithClosingMarks("]>]]x>").ShouldBe(6);
        XmlBufferedScan.CountTextWithClosingMarks("]]]]]>").ShouldBe(3);
    }

    [Test]
    public void APreviousBracketOrCapturedInputPreventsSkippingClosingMarks()
    {
        const string raw = ">]plain<x/>";
        using var input = new Utf16ParserInput(new StringReader(raw));
        input.Peek().ShouldBe((int)'>');
        var start = input.Location;
        input.TryReadBufferedPrintableText(false, out _, out _).ShouldBeFalse();
        input.BeginCapture();
        input.TryReadBufferedPrintableText(true, out _, out _).ShouldBeFalse();
        input.EndCapture().ShouldBeEmpty();
        input.Location.ShouldBe(start);
        input.TryReadBufferedPrintableText(true, out var text, out bool beforeMarkup).ShouldBeTrue();
        text.ToString().ShouldBe(">]plain");
        beforeMarkup.ShouldBeTrue();
        input.Location.Column.ShouldBe(start.Column + text.Length);
        input.Peek().ShouldBe((int)'<');

        foreach (string isolated in new[] { "]\txyz", "]<n/>", "]&amp;", ">\nxyz", "><n/>", ">&amp;", ">😀x", ">]x" })
        {
            using var single = new Utf16ParserInput(new StringReader(isolated));
            single.Peek().ShouldBe((int)isolated[0]);
            var origin = single.Location;
            single.TryReadBufferedPrintableText(true, out _, out _).ShouldBeFalse();
            single.Location.ShouldBe(origin);
            single.Peek().ShouldBe((int)isolated[0]);
        }
    }

    [Test]
    public async Task ReadsLiteralAndReferencedClosingMarksAcrossRefills()
    {
        string value = string.Concat(Enumerable.Repeat(">]x]]a>]", 170));
        string xml = "<r>" + value + "]]&gt;&#93;]>]]\r\n>😀\t&gt;<tail/></r>";
        string expected = value + "]]>]]>]]\n>😀\t>";
        foreach (bool fourth in new[] { false, true })
        foreach (int cap in new[] { 1, 2, 3, 7, 16, 31, 57, 511, 512, 513, 4096 })
        {
            using var source = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: 1,
                allowDtd: true, fourthEdition: fourth);
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: cap,
                documentLimit: xml.Length, fourthEdition: fourth);
            int nodes = 0;
            while (true)
            {
                bool more = source.Read();
                (await reader.ReadAsync()).ShouldBe(more);
                if (!more) break;
                ((reader.NodeType, reader.Name, reader.Value, reader.LineNumber, reader.LinePosition)).ShouldBe((source.NodeType, source.Name, source.Value, source.LineNumber, source.LinePosition));
                if (reader.NodeType == CoreXmlNodeType.Text)
                {
                    reader.Value.ShouldBe(expected);
                    nodes++;
                }
            }
            nodes.ShouldBe(1);
            reader.Input.Budget.DocumentCharacters.ShouldBe(xml.Length);
        }
    }

    [Test]
    public async Task AForbiddenDelimiterSplitAtEitherBracketKeepsItsErrorLocation()
    {
        foreach (int n in new[] { 1, 4, 13, 31, 127, 509, 510, 511, 512, 513, 1023 })
        foreach (string suffix in new[] { "]]>", "]]]]>", "\u0001", "\uD800", "\uFFFE", "&unknown;" })
        {
            string prefix = "<r>line\r\n" + new string('>', n);
            string xml = prefix + suffix + "]>more text</r>";
            using var source = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: 1);
            source.Read().ShouldBeTrue();
            var expected = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => source.Read());
            foreach (int cap in new[] { prefix.Length, prefix.Length + 1, prefix.Length + 2, xml.Length })
            {
                using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: cap);
                (await reader.ReadAsync()).ShouldBeTrue();
                var actual = await ShouldlyTestExtensions.ShouldThrowExactAsync<ParserFailure>(async () => { await reader.ReadAsync(); });
                ((actual.Code, actual.Location, actual.Message)).ShouldBe((expected.Code, expected.Location, expected.Message));
                reader.ReadState.ShouldBe(CoreXmlReadState.Error);
            }
        }
    }
}
