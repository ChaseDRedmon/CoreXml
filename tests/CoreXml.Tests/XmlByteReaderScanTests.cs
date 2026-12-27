using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlByteReaderScanTests
{
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(7)]
    [TestCase(8)]
    [TestCase(15)]
    [TestCase(16)]
    [TestCase(17)]
    [TestCase(31)]
    [TestCase(32)]
    [TestCase(33)]
    [TestCase(63)]
    [TestCase(64)]
    [TestCase(65)]
    [TestCase(127)]
    [TestCase(128)]
    [TestCase(129)]
    [TestCase(4097)]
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
            using var standard = new Utf16ConformanceXmlReader(stream, bufferSize: 7, fourthEdition: false);
            using var reader = new Utf8CoreXmlReader(bytes);
            standard.Read().ShouldBeTrue();
            reader.Read().ShouldBeTrue();
            reader.GetAttribute("a").ShouldBe(standard.GetAttribute("a"));
            reader.GetAttribute("b").ShouldBe(standard.GetAttribute("b"));
            reader.ReadElementContentAsString().ShouldBe(standard.ReadElementContentAsString());
            standard.EOF.ShouldBeTrue();
            reader.EOF.ShouldBeTrue();
        }
    }
    [TestCase(true)]
    [TestCase(false)]
    public void Long_runs_preserve_first_reference_failure_and_reader_state(bool attribute)
    {
        string start = attribute ? "<r a='" : "<r>";
        string xml = start + new string('z', 1025) + "&amp;&#x;" + (attribute ? "<'/>" : "]]></r>");
        using var reader = new Utf8CoreXmlReader(Encoding.UTF8.GetBytes(xml));
        if (!attribute) reader.Read().ShouldBeTrue();

        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
        error.Code.ShouldBe(ParserErrorCode.MalformedSubset);
        error.RawMessage.ShouldContain("requires digits",Shouldly.Case.Sensitive);
        reader.RequiresFallback.ShouldBeFalse();
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.Read().ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(reader.ThrowIfFailed).ShouldBeSameAs(error);
    }
    [TestCase("<r a='","<&#x;'/><!-- -->","'<' is not permitted")]
    [TestCase("<r a=\"","&unknown;\"/>","Named entity")]
    [TestCase("<r>","]]></r>","forbidden")]
    [TestCase("<r>","&unknown;</r>","Named entity")]
    [TestCase("","&amp;<r/>","outside the document")]
    public void Special_characters_still_require_fallback(string start, string tail, string message)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(start + new string(' ', 513) + tail);
        using var reader = new Utf8CoreXmlReader(bytes);
        if (start is "<r>") reader.Read().ShouldBeTrue();
        var error = ShouldlyTestExtensions.ShouldThrowExact<Utf8CoreXmlReaderFallbackException>(() => reader.Read());
        error.Message.ShouldContain(message,Shouldly.Case.Sensitive);
        reader.RequiresFallback.ShouldBeTrue();
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
    }
    [TestCase("<r a='",'x',"'/>")]
    [TestCase("<r a=\"",'x',"\"/>")]
    [TestCase("<r",' ',"/>")]
    public void Attribute_and_spacing_scans_ignore_unused_array_capacity(string start, char fill, string suffix)
    {
        string input = start + new string(fill, 1024);
        byte[] bytes = Encoding.UTF8.GetBytes(input + suffix);
        using var reader = new Utf8CoreXmlReader(bytes, input.Length, new XmlSerializerOptions());
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read()).Code.ShouldBe(ParserErrorCode.TruncatedToken);
    }
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    [TestCase(64)]
    public void DenseReferencesAndLongRuns_SwitchWithoutLosingNormalization(int gap)
    {
        string pad = new('x', gap);
        string middle = new('z', 1024);
        string input = string.Concat(Enumerable.Repeat($"&amp;{pad}&#65;", 16)) + middle + "\r\n&#xD;&lt;";
        string result = string.Concat(Enumerable.Repeat($"&{pad}A", 16)) + middle;
        using var reader = new Utf8CoreXmlReader(Encoding.UTF8.GetBytes($"<e a='{input}'>{input}</e>"));
        reader.Read().ShouldBeTrue();
        reader.GetAttribute("a").ShouldBe(result + " \r<");
        reader.ReadElementContentAsString().ShouldBe(result + "\n\r<");
        reader.EOF.ShouldBeTrue();
    }

    [Test]
    public void Text_scan_stops_at_logical_length_even_if_the_backing_array_continues()
    {
        string text = new string('a', 511) + "Ω😀";
        string input = "<r>" + text;
        byte[] bytes = Encoding.UTF8.GetBytes(input + "&unknown;</r>");
        using var reader = new Utf8CoreXmlReader(bytes, Encoding.UTF8.GetByteCount(input), new XmlSerializerOptions());
        reader.Read().ShouldBeTrue();
        reader.Read().ShouldBeTrue();
        reader.Value.ShouldBe(text);
        var failure = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
        failure.Code.ShouldBe(ParserErrorCode.MalformedDocument);
        failure.RawMessage.ShouldContain("Unexpected end",Shouldly.Case.Sensitive);
    }
    [TestCase("amp",'&')]
    [TestCase("lt",'<')]
    [TestCase("gt",'>')]
    [TestCase("quot",'"')]
    [TestCase("apos",'\'')]
    public void PredefinedEntity_RequiresTheCompleteSpellingWithinTheInput(string name, char expected)
    {
        string entity = $"&{name};";
        string lead = new string('x', 64) + "&amp;xxxx&amp;" + new string('y', 131);
        string decoded = lead.Replace("&amp;", "&", StringComparison.Ordinal) + expected;
        string body = lead + entity;
        using var valid = new Utf8CoreXmlReader(Encoding.UTF8.GetBytes($"<r a='{body}'>{body}</r>"));
        valid.Read().ShouldBeTrue();
        valid.GetAttribute("a").ShouldBe(decoded);
        valid.ReadElementContentAsString().ShouldBe(decoded);
        valid.EOF.ShouldBeTrue();

        foreach (bool attribute in new[] { false, true })
        {
            string prefix = (attribute ? "<r a='" : "<r>") + lead;
            string end = attribute ? "'/>" : "</r>";
            byte[] bytes = Encoding.UTF8.GetBytes(prefix + entity + end);
            for (int count = 1; count < entity.Length; count++)
            {
                using var cut = new Utf8CoreXmlReader(bytes, prefix.Length + count, new XmlSerializerOptions());
                if (!attribute) cut.Read().ShouldBeTrue();
                ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => cut.Read()).Code.ShouldBe(ParserErrorCode.MalformedSubset);
                cut.RequiresFallback.ShouldBeFalse();
            }
            foreach (string other in new[] { name + "x", name.ToUpperInvariant() })
            {
                using var unknown = new Utf8CoreXmlReader(Encoding.UTF8.GetBytes($"{prefix}&{other};{end}"));
                if (!attribute) unknown.Read().ShouldBeTrue();
                var failure = ShouldlyTestExtensions.ShouldThrowExact<Utf8CoreXmlReaderFallbackException>(() => unknown.Read());
                failure.Message.ShouldContain($"&{other};",Shouldly.Case.Sensitive);
                unknown.RequiresFallback.ShouldBeTrue();
            }
        }
    }
}
