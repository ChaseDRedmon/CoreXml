using CoreXml;
using CoreXml.Internal;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlBufferedScanTests
{
    [Test]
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
            XmlBufferedScan.CountText(input).ShouldBe(text ? input.Length : offset);
            XmlBufferedScan.CountName(input).ShouldBe(name ? input.Length : offset);
            input[offset] = 'x';
        }
    }
    [TestCase('<')]
    [TestCase('>')]
    [TestCase(']')]
    [TestCase('&')]
    [TestCase('\r')]
    [TestCase('\n')]
    [TestCase('\t')]
    public void Delimiters_RespectTheSliceAndTheFirstHit(char delimiter)
    {
        char[] chars = new string('a', 170).ToCharArray();
        chars[164] = delimiter;
        for (int n = 0; n <= 163; n++)
        {
            Span<char> input = chars.AsSpan(164 - n, n);
            XmlBufferedScan.CountText(input).ShouldBe(n);
            XmlBufferedScan.CountName(input).ShouldBe(n);
            if (n == 0) continue;
            input[^1] = delimiter;
            XmlBufferedScan.CountText(input).ShouldBe(n - 1);
            XmlBufferedScan.CountName(input).ShouldBe(n - 1);
            input[n / 2] = delimiter;
            XmlBufferedScan.CountText(input).ShouldBe(n / 2);
            XmlBufferedScan.CountName(input).ShouldBe(n / 2);
            input[^1] = input[n / 2] = 'a';
        }
    }
    [TestCase(Xml10Edition.Fourth,false)]
    [TestCase(Xml10Edition.Fourth,true)]
    [TestCase(Xml10Edition.Fifth,false)]
    [TestCase(Xml10Edition.Fifth,true)]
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
            (asynchronous ? await actual.ReadAsync() : actual.Read()).ShouldBeTrue();
            actual.NodeType.ShouldBe(reference.NodeType);
            actual.Name.ShouldBe(reference.Name);
            actual.NamespaceURI.ShouldBe(reference.NamespaceURI);
            actual.LineNumber.ShouldBe(reference.LineNumber);
            actual.LinePosition.ShouldBe(reference.LinePosition);
            actual.Value.ShouldBe(reference.Value);
            actual.AttributeCount.ShouldBe(reference.AttributeCount);
            if (actual.NodeType == CoreXmlNodeType.Text)
            {
                actual.Value.ShouldBe(text + "\n&]λ]>");
                foundText = true;
            }
            if (string.Equals(actual.Name, name, StringComparison.Ordinal) && actual.AttributeCount != 0)
                actual.GetAttribute(name).ShouldBe("v");
        }
        foundText.ShouldBeTrue();
        (asynchronous ? await actual.ReadAsync() : actual.Read()).ShouldBeFalse();
    }
    [TestCase("]]>")]
    [TestCase("\u0001")]
    [TestCase("\uFFFE")]
    [TestCase("\uFFFF")]
    [TestCase("&missing;")]
    public void BufferedText_StopsAtTheFirstGrammarOrCharacterError(string bad)
    {
        foreach (int length in new[] { 15, 16, 31, 32, 63, 64, 4091, 4092 })
        {
            string xml = $"<r>{new string('λ', length)}{bad}</r>";
            var expected = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Parse(new SingleCharacterReader(xml)));
            var actual = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Parse(new StringReader(xml)));
            actual.Message.ShouldBe(expected.Message);
            actual.LineNumber.ShouldBe(expected.LineNumber);
            actual.LinePosition.ShouldBe(expected.LinePosition);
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
