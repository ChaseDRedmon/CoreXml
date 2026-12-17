using System.Buffers;
using System.Text;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlFragmentScanTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InnerAndOuterPreserveFragmentEscapesAndNextElement(bool outer, bool asynchronous)
    {
        foreach (int offset in new[] { 0, 7, 15, 16, 31, 32, 63, 64, 65, 511, 4096 })
        {
            string a = new('漢', offset);
            string z = new('z', 96);
            const string entities = "&apos;&quot;&amp;&lt;&gt;&#xD;&#xA;&#x9;";
            string value = a + entities + z + entities;
            string xml = $"<doc><r><n x='{value}'>{value}</n></r><after/></doc>";
            using var source = new StringReader(xml);
            using var reader = new XmlSerializerOptions().CreateReader(source);
            Assert.True(reader.Read());
            Assert.True(reader.Read());
            string fragment = asynchronous
                ? await (outer ? reader.ReadOuterXmlAsync() : reader.ReadInnerXmlAsync())
                : outer ? reader.ReadOuterXml() : reader.ReadInnerXml();

            const string attribute = "'&quot;&amp;&lt;&gt;&#xD;&#xA;\t";
            const string text = "'\"&amp;&lt;&gt;\r\n\t";
            string expected = $"<n x=\"{a}{attribute}{z}{attribute}\">{a}{text}{z}{text}</n>";
            Assert.Equal(outer ? "<r>" + expected + "</r>" : expected, fragment);
            Assert.Equal("after", reader.Name);
        }
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\r\r\n\n\r")]
    public void RawContentPreservesPhysicalCoordinatesAndEscapedNamespace(string newline)
    {
        foreach (int n in new[] { 0, 15, 31, 32, 63, 64, 4095, 4096 })
        {
            string pad = new('a', n);
            string uri = "urn:" + pad + "&<>\"\r\n\t😀";
            string content = $"{pad}{newline}😀<p:x/>{newline}{pad}{newline}";
            var output = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(output, 32, 256, 64, 1_048_576, namespaceMode: true, lexicalMode: true);
            writer.StartElement("r");
            writer.Attribute("xmlns:p", uri);
            writer.ElementContentFragment(content);
            writer.EndElement();
            writer.Complete();
            string escapedUri = "urn:" + pad + "&amp;&lt;&gt;&quot;&#xD;&#xA;&#x9;😀";
            Assert.Equal($"<r xmlns:p=\"{escapedUri}\">{content}</r>", Encoding.UTF8.GetString(output.WrittenSpan));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r\n")]
    [InlineData("\r\r\n")]
    [InlineData("\n\n")]
    public void AFragmentCannotCloseAndReopenItsWrapper(string newline)
    {
        var validator = new RawXmlFragmentValidator();
        var scope = new Utf8XmlNamespaceScope();
        string value = new string('a', 4096) + newline + "</r><r>";
        Assert.Throws<XmlProcessingException>(() => validator.Validate(value, scope, 0, 16, 128, 16, false));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(63)]
    [InlineData(64)]
    public void DenseAndSparseEscapesKeepFragmentSpellingAcrossSearchRestarts(int gap)
    {
        string pad = new('漢', gap);
        string part = pad + "&#x9;&amp;&#13;&lt;&apos;&gt;&quot;&#10;";
        string content = string.Concat(Enumerable.Repeat(part, 12)) + pad;
        using var source = new StringReader($"<r><n x=\"{content}\">{content}</n></r>");
        using var reader = new XmlSerializerOptions().CreateReader(source);
        Assert.True(reader.Read());
        string attr = string.Concat(Enumerable.Repeat(pad + "\t&amp;&#xD;&lt;'&gt;&quot;&#xA;", 12)) + pad;
        string text = string.Concat(Enumerable.Repeat(pad + "\t&amp;\r&lt;'&gt;\"\n", 12)) + pad;
        Assert.Equal($"<n x=\"{attr}\">{text}</n>", reader.ReadInnerXml());
        Assert.True(reader.EOF);
    }

    [Fact]
    public void DenseEscapesCanEndImmediatelyBeforeALongPlainRun()
    {
        string plain = new('漢', 513);
        string dense = string.Concat(Enumerable.Repeat("&amp;&lt;&gt;&amp;", 8));
        string value = dense + plain + "&#x9;&#13;&quot;&lt;" + plain + dense;
        using var source = new StringReader($"<r><n x=\"{value}\">{value}</n></r>");
        using var reader = new XmlSerializerOptions().CreateReader(source);
        Assert.True(reader.Read());
        string attr = dense + plain + "\t&#xD;&quot;&lt;" + plain + dense;
        string text = dense + plain + "\t\r\"&lt;" + plain + dense;
        Assert.Equal($"<n x=\"{attr}\">{text}</n>", reader.ReadInnerXml());
        Assert.True(reader.EOF);
    }

    [Fact]
    public void NoLineBreakCountsBothCodeUnitsOfASurrogatePair()
    {
        string value = new string('漢', 65) + "😀";
        int lines = System.Text.Xml.Internal.Reader.XmlBufferedScan.CountLineBreaks(value, previousCr: false, out int column);
        Assert.Equal(0, lines);
        Assert.Equal(value.Length + 1, column);
        new RawXmlFragmentValidator().Validate(value, new Utf8XmlNamespaceScope(), 0, 16, 128, 16, false);
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n\r\r\n")]
    [InlineData("\r😀<n/>\n\u0085\u2028")]
    public void LongMultilineFragmentsCannotImpersonateTheSyntheticEnd(string group)
    {
        var scope = new Utf8XmlNamespaceScope();
        foreach (int size in new[] { 0, 7, 15, 31, 63, 4095 })
        {
            string value = new string('x', size) + string.Concat(Enumerable.Repeat(group, 1025)) + "漢😀";
            var validator = new RawXmlFragmentValidator();
            validator.Validate(value, scope, 0, 16, 128, 16, false);
            Assert.Throws<XmlProcessingException>(() => validator.Validate(
                value + "</r><r>", scope, 0, 16, 128, 16, false));
        }
    }

    [Fact]
    public void EscapedNamespaceQuotaIncludesBothWrapperTagsAndPrecedingBrackets()
    {
        const string wrapper = "<r xmlns:p=\"\" xmlns=\"\" xmlns:xml=\"http://www.w3.org/XML/1998/namespace\">]]</r>";
        const string escaped = "&amp;&lt;&gt;&quot;&#xD;&#xA;&#x9;";
        int length = RawXmlFragmentValidator.MaxContextLength - wrapper.Length - escaped.Length;
        var scope = new Utf8XmlNamespaceScope();
        scope.PushValidated("r", [new("xmlns:p", new string('x', length) + "&<>\"\r\n\t")]);
        var validator = new RawXmlFragmentValidator();
        validator.Validate("x", scope, 2, 16, 128, 16, false);
        scope.PushValidated("r", [new("xmlns:p", new string('x', length + 1) + "&<>\"\r\n\t")]);
        var error = Assert.Throws<InvalidOperationException>(() => validator.Validate("x", scope, 2, 16, 128, 16, false));
        Assert.Contains("escaped namespace context", error.Message, StringComparison.Ordinal);
    }
}
