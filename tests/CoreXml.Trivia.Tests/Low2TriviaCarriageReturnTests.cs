using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Trivia;
using Xunit;

namespace CoreXml.Trivia.Tests;

public sealed class Low2TriviaCarriageReturnTests
{
    [Theory]
    [InlineData("before\rafter", "before&#xD;after")]
    [InlineData("line1\r\nline2", "line1&#xD;\nline2")]
    [InlineData("\r", "&#xD;")]
    [InlineData("a\r\rb & <c>", "a&#xD;&#xD;b &amp; &lt;c&gt;")]
    public void ReplaceElementText_EscapesCarriageReturn_AndRoundTripsLosslessly(string inputText, string expectedRawEscaped)
    {
        // Normal element
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<root><item>old</item></root>");
        byte[] patched = new XmlSpanPatcher(doc)
            .ReplaceElementText(doc.Root.Element("item")!, inputText)
            .ToUtf8Bytes();

        string xml = Encoding.UTF8.GetString(patched);
        Assert.Equal($"<root><item>{expectedRawEscaped}</item></root>", xml);

        // Re-read with XmlTriviaDocument and Utf8XmlReader — '\r' must NOT normalize to '\n'.
        XmlTriviaDocument reparsed = XmlTriviaDocument.Parse(patched);
        Assert.Equal(inputText, reparsed.Root.Element("item")!.GetInnerText());

        // Self-closing element expansion path
        XmlTriviaDocument selfClosing = XmlTriviaDocument.Parse("<root><item/></root>");
        byte[] expanded = new XmlSpanPatcher(selfClosing)
            .ReplaceElementText(selfClosing.Root.Element("item")!, inputText)
            .ToUtf8Bytes();
        Assert.Equal($"<root><item>{expectedRawEscaped}</item></root>", Encoding.UTF8.GetString(expanded));
        Assert.Equal(inputText, XmlTriviaDocument.Parse(expanded).Root.Element("item")!.GetInnerText());

        // Parity with Utf8XmlWriter
        var writerBuf = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(writerBuf, new XmlWriterOptions { LexicalMode = true }))
        {
            writer.StartElement("root");
            writer.StartElement("item");
            writer.Text(inputText);
            writer.EndElement();
            writer.EndElement();
            writer.Complete();
        }
        Assert.Equal(Encoding.UTF8.GetString(writerBuf.WrittenSpan), xml);
    }

    [Fact]
    public void ReplaceAttributeValue_AndSetAttribute_EscapeCarriageReturn_AndRoundTripLosslessly()
    {
        const string attrVal = "a\rb\r\nc\td";
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<root a='old'/>");
        byte[] patched = new XmlSpanPatcher(doc)
            .ReplaceAttributeValue(doc.Root.GetAttribute("a")!, attrVal)
            .SetAttribute(doc.Root, "b", attrVal)
            .ToUtf8Bytes();

        string xml = Encoding.UTF8.GetString(patched);
        Assert.Contains("a='a&#xD;b&#xD;&#xA;c&#x9;d'", xml, StringComparison.Ordinal);
        Assert.Contains("b=\"a&#xD;b&#xD;&#xA;c&#x9;d\"", xml, StringComparison.Ordinal);

        XmlTriviaDocument reparsed = XmlTriviaDocument.Parse(patched);
        Assert.Equal(attrVal, reparsed.Root.GetAttribute("a")!.DecodedValue);
        Assert.Equal(attrVal, reparsed.Root.GetAttribute("b")!.DecodedValue);
    }

    [Fact]
    public void ReplaceElementText_Xml11_AlsoEscapesCarriageReturnAndNel()
    {
        var opts = new XmlTriviaOptions { XmlVersion = XmlVersion.Xml11 };
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<?xml version=\"1.1\"?><r><t>old</t></r>", opts);
        const string text = "a\rb\u0085c";
        byte[] patched = new XmlSpanPatcher(doc)
            .ReplaceElementText(doc.Root.Element("t")!, text)
            .ToUtf8Bytes();

        string xml = Encoding.UTF8.GetString(patched);
        Assert.Contains("<t>a&#xD;b&#x85;c</t>", xml, StringComparison.Ordinal);
        Assert.Equal(text, XmlTriviaDocument.Parse(patched, opts).Root.Element("t")!.GetInnerText());
    }
}
