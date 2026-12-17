using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlByteReaderScanTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(129)]
    [InlineData(4097)]
    public void Values_match_standard_reader_across_delimiter_boundaries(int prefix)
    {
        string pad = new('a', prefix);
        string gap = new string(' ', prefix) + "\t\r\n";
        foreach (string suffix in new[] { "", "\r", "\r\n\t\n", "Ω😀雪", "&amp;&#65;&#x1F600;", "&#xD;\r\n&amp;\t" })
        {
            string body = pad + suffix;
            string xml = $"<r{gap}a{gap}={gap}'{body}\"'{gap}b=\"{body}'\"{gap}>{body}z</r{gap}>";
            byte[] bytes = Encoding.UTF8.GetBytes(xml);
            using var stream = new MemoryStream(bytes);
            using var standard = new StandardXmlReader(stream, bufferSize: 7, fourthEdition: false);
            using var reader = new XmlByteReader(bytes);
            Assert.True(standard.Read());
            Assert.True(reader.Read());
            Assert.Equal(standard.GetAttribute("a"), reader.GetAttribute("a"));
            Assert.Equal(standard.GetAttribute("b"), reader.GetAttribute("b"));
            Assert.Equal(standard.ReadElementContentAsString(), reader.ReadElementContentAsString());
            Assert.True(standard.EOF);
            Assert.True(reader.EOF);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Long_runs_preserve_first_reference_failure_and_reader_state(bool attribute)
    {
        string start = attribute ? "<r a='" : "<r>";
        string xml = start + new string('z', 1025) + "&amp;&#x;" + (attribute ? "<'/>" : "]]></r>");
        using var reader = new XmlByteReader(Encoding.UTF8.GetBytes(xml));
        if (!attribute) Assert.True(reader.Read());

        var error = Assert.Throws<ParserFailure>(() => reader.Read());
        Assert.Equal(ParserErrorCode.MalformedSubset, error.Code);
        Assert.Contains("requires digits", error.RawMessage);
        Assert.False(reader.RequiresFallback);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.False(reader.Read());
        Assert.Same(error, Assert.Throws<ParserFailure>(reader.ThrowIfFailed));
    }

    [Theory]
    [InlineData("<r a='", "<&#x;'/><!-- -->", "'<' is not permitted")]
    [InlineData("<r a=\"", "&unknown;\"/>", "Named entity")]
    [InlineData("<r>", "]]></r>", "forbidden")]
    [InlineData("<r>", "&unknown;</r>", "Named entity")]
    [InlineData("", "&amp;<r/>", "outside the document")]
    public void Special_characters_still_require_fallback(string start, string tail, string message)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(start + new string(' ', 513) + tail);
        using var reader = new XmlByteReader(bytes);
        if (start is "<r>") Assert.True(reader.Read());
        var error = Assert.Throws<XmlByteReaderFallbackException>(() => reader.Read());
        Assert.Contains(message, error.Message);
        Assert.True(reader.RequiresFallback);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
    }

    [Theory]
    [InlineData("<r a='", 'x', "'/>")]
    [InlineData("<r a=\"", 'x', "\"/>")]
    [InlineData("<r", ' ', "/>")]
    public void Attribute_and_spacing_scans_ignore_unused_array_capacity(string start, char fill, string suffix)
    {
        string input = start + new string(fill, 1024);
        byte[] bytes = Encoding.UTF8.GetBytes(input + suffix);
        using var reader = new XmlByteReader(bytes, input.Length, new XmlSerializerOptions());
        Assert.Equal(ParserErrorCode.TruncatedToken, Assert.Throws<ParserFailure>(() => reader.Read()).Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(64)]
    public void DenseReferencesAndLongRuns_SwitchWithoutLosingNormalization(int gap)
    {
        string pad = new('x', gap);
        string middle = new('z', 1024);
        string input = string.Concat(Enumerable.Repeat($"&amp;{pad}&#65;", 16)) + middle + "\r\n&#xD;&lt;";
        string result = string.Concat(Enumerable.Repeat($"&{pad}A", 16)) + middle;
        using var reader = new XmlByteReader(Encoding.UTF8.GetBytes($"<e a='{input}'>{input}</e>"));
        Assert.True(reader.Read());
        Assert.Equal(result + " \r<", reader.GetAttribute("a"));
        Assert.Equal(result + "\n\r<", reader.ReadElementContentAsString());
        Assert.True(reader.EOF);
    }

    [Fact]
    public void Text_scan_stops_at_logical_length_even_if_the_backing_array_continues()
    {
        string text = new string('a', 511) + "Ω😀";
        string input = "<r>" + text;
        byte[] bytes = Encoding.UTF8.GetBytes(input + "&unknown;</r>");
        using var reader = new XmlByteReader(bytes, Encoding.UTF8.GetByteCount(input), new XmlSerializerOptions());
        Assert.True(reader.Read());
        Assert.True(reader.Read());
        Assert.Equal(text, reader.Value);
        var failure = Assert.Throws<ParserFailure>(() => reader.Read());
        Assert.Equal(ParserErrorCode.MalformedDocument, failure.Code);
        Assert.Contains("Unexpected end", failure.RawMessage);
    }

    [Theory]
    [InlineData("amp", '&')]
    [InlineData("lt", '<')]
    [InlineData("gt", '>')]
    [InlineData("quot", '"')]
    [InlineData("apos", '\'')]
    public void PredefinedEntity_RequiresTheCompleteSpellingWithinTheInput(string name, char expected)
    {
        string entity = $"&{name};";
        string lead = new string('x', 64) + "&amp;xxxx&amp;" + new string('y', 131);
        string decoded = lead.Replace("&amp;", "&", StringComparison.Ordinal) + expected;
        string body = lead + entity;
        using var valid = new XmlByteReader(Encoding.UTF8.GetBytes($"<r a='{body}'>{body}</r>"));
        Assert.True(valid.Read());
        Assert.Equal(decoded, valid.GetAttribute("a"));
        Assert.Equal(decoded, valid.ReadElementContentAsString());
        Assert.True(valid.EOF);

        foreach (bool attribute in new[] { false, true })
        {
            string prefix = (attribute ? "<r a='" : "<r>") + lead;
            string end = attribute ? "'/>" : "</r>";
            byte[] bytes = Encoding.UTF8.GetBytes(prefix + entity + end);
            for (int count = 1; count < entity.Length; count++)
            {
                using var cut = new XmlByteReader(bytes, prefix.Length + count, new XmlSerializerOptions());
                if (!attribute) Assert.True(cut.Read());
                Assert.Equal(ParserErrorCode.MalformedSubset, Assert.Throws<ParserFailure>(() => cut.Read()).Code);
                Assert.False(cut.RequiresFallback);
            }
            foreach (string other in new[] { name + "x", name.ToUpperInvariant() })
            {
                using var unknown = new XmlByteReader(Encoding.UTF8.GetBytes($"{prefix}&{other};{end}"));
                if (!attribute) Assert.True(unknown.Read());
                var failure = Assert.Throws<XmlByteReaderFallbackException>(() => unknown.Read());
                Assert.Contains($"&{other};", failure.Message);
                Assert.True(unknown.RequiresFallback);
            }
        }
    }
}
