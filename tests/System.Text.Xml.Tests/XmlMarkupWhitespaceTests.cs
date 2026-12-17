using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlMarkupWhitespaceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
                Assert.Equal(lines, XmlBufferedScan.CountLineBreaks(input.AsSpan(0, length), previousCr, out int actual));
                Assert.Equal(column, actual);
                if (length == input.Length) break;
                char c = input[length];
                if (c == '\r' || (c == '\n' && !cr)) { lines++; column = 1; }
                else if (c != '\n') column++;
                cr = c == '\r';
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
                    Assert.Equal((previousCr ? 0 : 1) + (length > cr ? 1 : 0), lines);
                    Assert.Equal(length <= cr ? length : Math.Max(1, length - cr - 1), column);
                }
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(16)]
    [InlineData(31)]
    [InlineData(64)]
    [InlineData(513)]
    [InlineData(4096)]
    public void EachSkipMatchesScalarConsumptionIncludingTheNextCharacter(int size)
    {
        const string Pattern = "\n \r\r\t\n\r\n\r \n\n\t\r\n";
        string gap = string.Concat(Enumerable.Repeat(Pattern, 550));
        string xml = gap + "\r\n\u0085</r>";
        using var fast = new ParserInput(new StringReader(xml), bufferSize: size);
        using var scalar = new ParserInput(new StringReader(xml), bufferSize: size);
        while (fast.Peek() is ' ' or '\t' or '\r' or '\n')
        {
            int before = fast.BufferedCharacters;
            Assert.True(fast.TrySkipBufferedWhitespace());
            int advanced = before - fast.BufferedCharacters;
            Assert.InRange(advanced, 1, before);
            for (int i = 0; i < advanced; i++) scalar.Read();
            Assert.Equal(scalar.Location, fast.Location);
        }
        Assert.Equal('\u0085', fast.Peek());
        Assert.False(fast.TrySkipBufferedWhitespace());
        Assert.Equal(scalar.Read(), fast.Read());
        Assert.Equal(scalar.Location, fast.Location);
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(7, true)]
    [InlineData(31, false)]
    [InlineData(65, true)]
    [InlineData(511, false)]
    [InlineData(4096, true)]
    public async Task BothEditionsPreserveAttributeAndNodeLocations(int size, bool asynchronous)
    {
        string gap = string.Concat(Enumerable.Repeat(" \r\n\t\r\n\n\r", 89));
        string xml = $"<r{gap}a{gap}={gap}'x'{gap}b='y'{gap}><n{gap}/></r{gap}>";
        foreach (bool fourth in new[] { true, false })
        {
            using var slow = new StandardXmlReader(new StringReader(xml), bufferSize: 1, fourthEdition: fourth);
            using var fast = new StandardXmlReader(new StringReader(xml), bufferSize: size,
                fourthEdition: fourth, documentLimit: xml.Length);
            while (true)
            {
                bool node = slow.Read();
                Assert.Equal(node, asynchronous ? await fast.ReadAsync() : fast.Read());
                if (!node) break;
                Assert.Equal((slow.NodeType, slow.Name, slow.LineNumber, slow.LinePosition, slow.AttributeCount),
                    (fast.NodeType, fast.Name, fast.LineNumber, fast.LinePosition, fast.AttributeCount));
                for (int i = 0; i < slow.AttributeCount; i++)
                {
                    slow.MoveToAttribute(i);
                    fast.MoveToAttribute(i);
                    Assert.Equal((slow.Name, slow.Value, slow.LineNumber, slow.LinePosition),
                        (fast.Name, fast.Value, fast.LineNumber, fast.LinePosition));
                }
                Assert.Equal(slow.MoveToElement(), fast.MoveToElement());
            }
            Assert.Equal(xml.Length, fast.Input.Budget.DocumentCharacters);
        }
    }

    [Theory]
    [InlineData('\u000B')]
    [InlineData('\u0085')]
    [InlineData('\u00A0')]
    [InlineData('\u2028')]
    [InlineData('\u3000')]
    public void NonXmlWhitespaceStopsAtTheSameGrammarError(char stop)
    {
        string gap = string.Concat(Enumerable.Repeat("\r\n  \t\n\r", 111));
        string xml = $"<r{gap}a{gap}={gap}{stop}'value'/>";
        using var slow = new StandardXmlReader(new StringReader(xml), bufferSize: 1);
        using var fast = new StandardXmlReader(new StringReader(xml));
        var expected = Assert.Throws<ParserFailure>(() => slow.Read());
        var error = Assert.Throws<ParserFailure>(() => fast.Read());
        Assert.Equal((expected.Code, expected.Location), (error.Code, error.Location));
        Assert.Equal(CoreXmlReadState.Error, fast.ReadState);
    }

    [Fact]
    public void CaptureAndEntityBoundariesKeepTheirOwnLocationAndText()
    {
        using var input = new ParserInput(new StringReader("\r\n\t "));
        input.BeginCapture();
        Assert.Equal('\r', input.Peek());
        Assert.False(input.TrySkipBufferedWhitespace());
        for (int i = 0; i < 4; i++) input.Read();
        Assert.Equal("\n\t ", input.EndCapture());

        using var parent = new ParserInput(new StringReader(" "));
        parent.PushEntity(new EntityDefinition("e", false, "\r\n", Line: int.MaxValue));
        Assert.False(parent.TrySkipBufferedWhitespace());
        Assert.Equal(ParserErrorCode.LocationLimit, Assert.Throws<ParserFailure>(() => parent.Read()).Code);
        using var input11 = new ParserInput(new StringReader("\r\u0085"), xml11: true);
        Assert.Equal('\n', input11.Peek());
        Assert.False(input11.TrySkipBufferedWhitespace());
    }
}
