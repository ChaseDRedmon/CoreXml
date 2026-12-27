using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlMarkupWhitespaceTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void PhysicalCoordinatesCountOnlyCrAndLfAndUseUtf16Columns(bool previousCr)
    {
        const string pattern = "é\r\n字\t\n\u0085<e/>\r\r\n\u2028😀";
        foreach (int prefix in new[] { 0, 1, 7, 8, 15, 16, 31, 32, 63, 129 })
        {
            string input = "\n" + new string('x', prefix) + string.Concat(Enumerable.Repeat(pattern, 17)) + "\r\nend😀";
            int lines = 0, column = 1;
            bool cr = previousCr;
            for (int length = 0; length <= input.Length; length++)
            {
                XmlBufferedScan.CountLineBreaks(input.AsSpan(0, length), previousCr, out int actual).ShouldBe(lines);
                actual.ShouldBe(column);
                if (length == input.Length) break;
                char c = input[length];
                if (c == '\r' || (c == '\n' && !cr)) { lines++; column = 1; }
                else if (c != '\n') column++;
                cr = c == '\r';
            }
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void CrLfPairsCountOnceAcrossEveryBlockAndTail(bool previousCr)
    {
        var data = new char[152];
        for (int start = 0; start < 8; start++)
        {
            Span<char> span = data.AsSpan(start, 144);
            for (int cr = 1; cr < span.Length - 1; cr++)
            {
                span.Fill(' ');
                span[0] = '\n';
                span[cr] = '\r';
                span[cr + 1] = '\n';
                for (int length = 1; length <= span.Length; length++)
                {
                    int lines = XmlBufferedScan.CountLineBreaks(span[..length], previousCr, out int column);
                    lines.ShouldBe((previousCr ? 0 : 1) + (length > cr ? 1 : 0));
                    column.ShouldBe(length <= cr ? length : Math.Max(1, length - cr - 1));
                }
            }
        }
    }
    [TestCase(1)]
    [TestCase(3)]
    [TestCase(7)]
    [TestCase(16)]
    [TestCase(31)]
    [TestCase(64)]
    [TestCase(513)]
    [TestCase(4096)]
    public void EachSkipMatchesScalarConsumptionIncludingTheNextCharacter(int size)
    {
        const string Pattern = "\n \r\r\t\n\r\n\r \n\n\t\r\n";
        string gap = string.Concat(Enumerable.Repeat(Pattern, 550));
        string xml = gap + "\r\n\u0085</r>";
        using var fast = new Utf16ParserInput(new StringReader(xml), bufferSize: size);
        using var scalar = new Utf16ParserInput(new StringReader(xml), bufferSize: size);
        while (fast.Peek() is ' ' or '\t' or '\r' or '\n')
        {
            int before = fast.BufferedCharacters;
            fast.TrySkipBufferedWhitespace().ShouldBeTrue();
            int advanced = before - fast.BufferedCharacters;
            advanced.ShouldBeInRange(1,before);
            for (int i = 0; i < advanced; i++) scalar.Read();
            fast.Location.ShouldBe(scalar.Location);
        }
        fast.Peek().ShouldBe('\u0085');
        fast.TrySkipBufferedWhitespace().ShouldBeFalse();
        fast.Read().ShouldBe(scalar.Read());
        fast.Location.ShouldBe(scalar.Location);
    }
    [TestCase(3,false)]
    [TestCase(7,true)]
    [TestCase(31,false)]
    [TestCase(65,true)]
    [TestCase(511,false)]
    [TestCase(4096,true)]
    public async Task BothEditionsPreserveAttributeAndNodeLocations(int size, bool asynchronous)
    {
        string gap = string.Concat(Enumerable.Repeat(" \r\n\t\r\n\n\r", 89));
        string xml = $"<r{gap}a{gap}={gap}'x'{gap}b='y'{gap}><n{gap}/></r{gap}>";
        foreach (bool fourth in new[] { true, false })
        {
            using var slow = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: 1, fourthEdition: fourth);
            using var fast = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: size,
                fourthEdition: fourth, documentLimit: xml.Length);
            while (true)
            {
                bool node = slow.Read();
                (asynchronous ? await fast.ReadAsync() : fast.Read()).ShouldBe(node);
                if (!node) break;
                ((fast.NodeType, fast.Name, fast.LineNumber, fast.LinePosition, fast.AttributeCount)).ShouldBe((slow.NodeType, slow.Name, slow.LineNumber, slow.LinePosition, slow.AttributeCount));
                for (int i = 0; i < slow.AttributeCount; i++)
                {
                    slow.MoveToAttribute(i);
                    fast.MoveToAttribute(i);
                    ((fast.Name, fast.Value, fast.LineNumber, fast.LinePosition)).ShouldBe((slow.Name, slow.Value, slow.LineNumber, slow.LinePosition));
                }
                fast.MoveToElement().ShouldBe(slow.MoveToElement());
            }
            fast.Input.Budget.DocumentCharacters.ShouldBe(xml.Length);
        }
    }
    [TestCase('\u000B')]
    [TestCase('\u0085')]
    [TestCase('\u00A0')]
    [TestCase('\u2028')]
    [TestCase('\u3000')]
    public void NonXmlWhitespaceStopsAtTheSameGrammarError(char stop)
    {
        string gap = string.Concat(Enumerable.Repeat("\r\n  \t\n\r", 111));
        string xml = $"<r{gap}a{gap}={gap}{stop}'value'/>";
        using var slow = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: 1);
        using var fast = new Utf16ConformanceXmlReader(new StringReader(xml));
        var expected = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => slow.Read());
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => fast.Read());
        ((error.Code, error.Location)).ShouldBe((expected.Code, expected.Location));
        fast.ReadState.ShouldBe(CoreXmlReadState.Error);
    }

    [Test]
    public void CaptureAndEntityBoundariesKeepTheirOwnLocationAndText()
    {
        using var input = new Utf16ParserInput(new StringReader("\r\n\t "));
        input.BeginCapture();
        input.Peek().ShouldBe('\r');
        input.TrySkipBufferedWhitespace().ShouldBeFalse();
        for (int i = 0; i < 4; i++) input.Read();
        input.EndCapture().ShouldBe("\n\t ");

        using var parent = new Utf16ParserInput(new StringReader(" "));
        parent.PushEntity(new EntityDefinition("e", false, "\r\n", Line: int.MaxValue));
        parent.TrySkipBufferedWhitespace().ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => parent.Read()).Code.ShouldBe(ParserErrorCode.LocationLimit);
        using var input11 = new Utf16ParserInput(new StringReader("\r\u0085"), xml11: true);
        input11.Peek().ShouldBe('\n');
        input11.TrySkipBufferedWhitespace().ShouldBeFalse();
    }
}
