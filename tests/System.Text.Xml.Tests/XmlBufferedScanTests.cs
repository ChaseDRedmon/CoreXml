using System.Text.Xml;
using System.Text.Xml.Internal;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlBufferedScanTests
{
    [Fact]
    public void EveryCodeUnit_MatchesXmlTextAndAsciiNamePredicates()
    {
        char[] chars = new string('x', 172).ToCharArray();
        Span<char> input = chars.AsSpan(3, 159);
        for (int code = 0; code <= char.MaxValue; code++)
        {
            int offset = code % input.Length;
            input[offset] = (char)code;
            bool text = code is >= 0x20 and <= 0xD7FF and not ('<' or '>' or ']' or '&');
            bool name = code < 128 && code != ':' && XmlNameCharacters.IsCharacter(code, fourthEdition: false);
            Assert.Equal(text ? input.Length : offset, XmlBufferedScan.CountText(input));
            Assert.Equal(name ? input.Length : offset, XmlBufferedScan.CountName(input));
            input[offset] = 'x';
        }
    }

    [Theory]
    [InlineData('<')]
    [InlineData('>')]
    [InlineData(']')]
    [InlineData('&')]
    [InlineData('\r')]
    [InlineData('\n')]
    [InlineData('\t')]
    public void Delimiters_RespectTheSliceAndTheFirstHit(char delimiter)
    {
        char[] chars = new string('a', 170).ToCharArray();
        chars[164] = delimiter;
        for (int n = 0; n <= 163; n++)
        {
            Span<char> input = chars.AsSpan(164 - n, n);
            Assert.Equal(n, XmlBufferedScan.CountText(input));
            Assert.Equal(n, XmlBufferedScan.CountName(input));
            if (n == 0) continue;
            input[^1] = delimiter;
            Assert.Equal(n - 1, XmlBufferedScan.CountText(input));
            Assert.Equal(n - 1, XmlBufferedScan.CountName(input));
            input[n / 2] = delimiter;
            Assert.Equal(n / 2, XmlBufferedScan.CountText(input));
            Assert.Equal(n / 2, XmlBufferedScan.CountName(input));
            input[^1] = input[n / 2] = 'a';
        }
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth, false)]
    [InlineData(Xml10Edition.Fourth, true)]
    [InlineData(Xml10Edition.Fifth, false)]
    [InlineData(Xml10Edition.Fifth, true)]
    public async Task BufferedRuns_PreserveNamesValuesAndLocationsAcrossRefills(Xml10Edition edition, bool asynchronous)
    {
        string name = "item_" + new string('A', 96) + "-.9";
        string text = new string('漢', 4097) + "\u007F\u0085\u009F\u2028\uD7FF\uE000😀";
        string xml = $"<{name} xmlns:p='urn:p' {name}='v'>{text}\r\n&amp;]λ]><p:t/></{name}>";
        var options = new XmlSerializerOptions { XmlEdition = edition, MaxCharactersInDocument = xml.Length };
        using var reference = options.CreateReader(new SingleCharacterReader(xml));
        using var actual = options.CreateReader(new StringReader(xml));
        bool foundText = false;
        while (reference.Read())
        {
            Assert.True(asynchronous ? await actual.ReadAsync() : actual.Read());
            Assert.Equal(reference.NodeType, actual.NodeType);
            Assert.Equal(reference.Name, actual.Name);
            Assert.Equal(reference.NamespaceURI, actual.NamespaceURI);
            Assert.Equal(reference.LineNumber, actual.LineNumber);
            Assert.Equal(reference.LinePosition, actual.LinePosition);
            Assert.Equal(reference.Value, actual.Value);
            Assert.Equal(reference.AttributeCount, actual.AttributeCount);
            if (actual.NodeType == CoreXmlNodeType.Text)
            {
                Assert.Equal(text + "\n&]λ]>", actual.Value);
                foundText = true;
            }
            if (string.Equals(actual.Name, name, StringComparison.Ordinal) && actual.AttributeCount != 0)
                Assert.Equal("v", actual.GetAttribute(name));
        }
        Assert.True(foundText);
        Assert.False(asynchronous ? await actual.ReadAsync() : actual.Read());
    }

    [Theory]
    [InlineData("]]>")]
    [InlineData("\u0001")]
    [InlineData("\uFFFE")]
    [InlineData("\uFFFF")]
    [InlineData("&missing;")]
    public void BufferedText_StopsAtTheFirstGrammarOrCharacterError(string bad)
    {
        foreach (int length in new[] { 15, 16, 31, 32, 63, 64, 4091, 4092 })
        {
            string xml = $"<r>{new string('λ', length)}{bad}</r>";
            var expected = Assert.Throws<XmlProcessingException>(() => Parse(new SingleCharacterReader(xml)));
            var actual = Assert.Throws<XmlProcessingException>(() => Parse(new StringReader(xml)));
            Assert.Equal(expected.Message, actual.Message);
            Assert.Equal(expected.LineNumber, actual.LineNumber);
            Assert.Equal(expected.LinePosition, actual.LinePosition);
        }

        static void Parse(TextReader input)
        {
            using var reader = new XmlSerializerOptions().CreateReader(input);
            while (reader.Read()) { }
        }
    }

    private sealed class SingleCharacterReader(string source) : StringReader(source)
    {
        public override int Read(Span<char> buffer) => base.Read(buffer[..Math.Min(1, buffer.Length)]);

        public override int Read(char[] buffer, int index, int count) => base.Read(buffer, index, Math.Min(count, 1));
    }
}
