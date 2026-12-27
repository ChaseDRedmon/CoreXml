using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Trivia;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Trivia.Tests;

public sealed class Low2TriviaCarriageReturnTests
{
    [TestCase("before\rafter","before&#xD;after")]
    [TestCase("line1\r\nline2","line1&#xD;\nline2")]
    [TestCase("\r","&#xD;")]
    [TestCase("a\r\rb & <c>","a&#xD;&#xD;b &amp; &lt;c&gt;")]
    public void ReplaceElementText_EscapesCarriageReturn_AndRoundTripsLosslessly(string inputText, string expectedRawEscaped)
    {
        // Normal element
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<root><item>old</item></root>");
        byte[] patched = new XmlSpanPatcher(doc)
            .ReplaceElementText(doc.Root.Element("item")!, inputText)
            .ToUtf8Bytes();

        string xml = Encoding.UTF8.GetString(patched);
        xml.ShouldBe($"<root><item>{expectedRawEscaped}</item></root>");

        // Re-read with XmlTriviaDocument and Utf8XmlReader — '\r' must NOT normalize to '\n'.
        XmlTriviaDocument reparsed = XmlTriviaDocument.Parse(patched);
        reparsed.Root.Element("item")!.GetInnerText().ShouldBe(inputText);

        // Self-closing element expansion path
        XmlTriviaDocument selfClosing = XmlTriviaDocument.Parse("<root><item/></root>");
        byte[] expanded = new XmlSpanPatcher(selfClosing)
            .ReplaceElementText(selfClosing.Root.Element("item")!, inputText)
            .ToUtf8Bytes();
        Encoding.UTF8.GetString(expanded).ShouldBe($"<root><item>{expectedRawEscaped}</item></root>");
        XmlTriviaDocument.Parse(expanded).Root.Element("item")!.GetInnerText().ShouldBe(inputText);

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
        xml.ShouldBe(Encoding.UTF8.GetString(writerBuf.WrittenSpan));
    }

    [Test]
    public void ReplaceAttributeValue_AndSetAttribute_EscapeCarriageReturn_AndRoundTripLosslessly()
    {
        const string attrVal = "a\rb\r\nc\td";
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<root a='old'/>");
        byte[] patched = new XmlSpanPatcher(doc)
            .ReplaceAttributeValue(doc.Root.GetAttribute("a")!, attrVal)
            .SetAttribute(doc.Root, "b", attrVal)
            .ToUtf8Bytes();

        string xml = Encoding.UTF8.GetString(patched);
        xml.ShouldContain("a='a&#xD;b&#xD;&#xA;c&#x9;d'",Shouldly.Case.Sensitive);
        xml.ShouldContain("b=\"a&#xD;b&#xD;&#xA;c&#x9;d\"",Shouldly.Case.Sensitive);

        XmlTriviaDocument reparsed = XmlTriviaDocument.Parse(patched);
        reparsed.Root.GetAttribute("a")!.DecodedValue.ShouldBe(attrVal);
        reparsed.Root.GetAttribute("b")!.DecodedValue.ShouldBe(attrVal);
    }

    [Test]
    public void ReplaceElementText_Xml11_AlsoEscapesCarriageReturnAndNel()
    {
        var opts = new XmlTriviaOptions { XmlVersion = XmlVersion.Xml11 };
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<?xml version=\"1.1\"?><r><t>old</t></r>", opts);
        const string text = "a\rb\u0085c";
        byte[] patched = new XmlSpanPatcher(doc)
            .ReplaceElementText(doc.Root.Element("t")!, text)
            .ToUtf8Bytes();

        string xml = Encoding.UTF8.GetString(patched);
        xml.ShouldContain("<t>a&#xD;b&#x85;c</t>",Shouldly.Case.Sensitive);
        XmlTriviaDocument.Parse(patched, opts).Root.Element("t")!.GetInnerText().ShouldBe(text);
    }
}
