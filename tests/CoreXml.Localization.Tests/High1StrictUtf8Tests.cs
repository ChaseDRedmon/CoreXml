using CoreXml.Localization;
using Xunit;

namespace CoreXml.Localization.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void LocalizationEditors_UnpairedSurrogateInRawXml_ThrowXmlProcessingException()
    {
        const string xliff12 = """
            <xliff version="1.2" xmlns="urn:oasis:names:tc:xliff:document:1.2">
              <file original="a.txt" source-language="en" datatype="plaintext">
                <body><trans-unit id="u1"><source>Hello</source></trans-unit></body>
              </file>
            </xliff>
            """;
        Xliff12Document d12 = Xliff12Document.Parse(xliff12);
        Assert.Throws<XmlProcessingException>(() => d12.SetTargetRawXml("u1", "bad\uD800text"));

        const string xliff2 = """
            <xliff version="2.0" srcLang="en" xmlns="urn:oasis:names:tc:xliff:document:2.0">
              <file id="f1"><unit id="u1"><segment id="s1"><source>Hello</source></segment></unit></file>
            </xliff>
            """;
        Xliff2Document d2 = Xliff2Document.Parse(xliff2);
        Assert.Throws<XmlProcessingException>(() => d2.SetTargetRawXml("u1", "s1", "bad\uDC00text", state: "translated"));
        Assert.DoesNotContain("translated", d2.ToXmlString(), StringComparison.Ordinal);

        const string android = "<resources><string name=\"hello\">Hello</string></resources>";
        AndroidResourceXmlEditor editor = AndroidResourceXmlEditor.Parse(android);
        Assert.Throws<XmlProcessingException>(() => editor.SetStringWithPlaceholders("hello", "bad\uD800text"));
    }
}
