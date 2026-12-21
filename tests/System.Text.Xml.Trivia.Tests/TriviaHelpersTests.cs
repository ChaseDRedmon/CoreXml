using System.Text.Xml.Trivia;
using Xunit;

namespace SystemTextXml.Trivia.Tests;

public sealed class TriviaHelpersTests
{
    [Fact]
    public void DetectNewline_DistinguishesCrLfLfAndSingleLine()
    {
        Assert.Equal("\r\n", XmlTriviaDocument.Parse("<r>\r\n  <a/>\r\n</r>").DetectNewline());
        Assert.Equal("\n", XmlTriviaDocument.Parse("<r>\n  <a/>\n</r>").DetectNewline());
        Assert.Equal("\n", XmlTriviaDocument.Parse("<r><a/></r>").DetectNewline());
    }

    [Fact]
    public void LookupNamespace_AndNamespaceUri_WalkAncestorsAndRespectUndeclaration()
    {
        const string xml = """
            <p:root xmlns="urn:default" xmlns:p="urn:p" xmlns:q="urn:q">
              <child>
                <p:nested xmlns:p="urn:p-shadow">
                  <bare xmlns=""/>
                </p:nested>
              </child>
            </p:root>
            """;

        XmlTriviaDocument doc = XmlTriviaDocument.Parse(xml);
        XmlTriviaElement root = doc.Root;
        XmlTriviaElement child = root.ElementByLocalName("child")!;
        XmlTriviaElement nested = child.ElementByLocalName("nested")!;
        XmlTriviaElement bare = nested.ElementByLocalName("bare")!;

        Assert.Equal("urn:p", root.NamespaceUri);
        Assert.Equal("urn:default", child.NamespaceUri);
        Assert.Equal("urn:q", child.LookupNamespace("q"));
        Assert.Equal("urn:p-shadow", nested.NamespaceUri);
        Assert.Equal("urn:p", child.LookupNamespace("p"));
        Assert.Equal(string.Empty, bare.NamespaceUri);
        Assert.Equal("urn:q", bare.LookupNamespace("q"));
        Assert.Equal("http://www.w3.org/XML/1998/namespace", bare.LookupNamespace("xml"));
        Assert.Equal("http://www.w3.org/2000/xmlns/", bare.LookupNamespace("xmlns"));
        Assert.Equal(string.Empty, bare.LookupNamespace("missing"));
        Assert.Null(bare.ElementByLocalName("none"));
    }

    [Fact]
    public void ElementByLocalName_MatchesPrefixedAndUnprefixedDirectChildrenOnly()
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<r xmlns:a=\"urn:a\"><deep><item/></deep><a:item id=\"1\"/></r>");
        XmlTriviaElement? found = doc.Root.ElementByLocalName("item");
        Assert.NotNull(found);
        Assert.Equal("a:item", found.Name);
        Assert.Equal("1", found.GetAttribute("id")?.DecodedValue);
    }

    [Fact]
    public void DetectLeadingIndent_HandlesLineBreaksInlineWhitespaceAndRootFallback()
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<r>\n    <a/>\n  <b/>  <c/>\n<d/></r>");
        Assert.Equal("  ", doc.Root.DetectLeadingIndent());
        Assert.Equal("    ", doc.Root.Element("a")!.DetectLeadingIndent("  ", requireLineBreak: true));
        Assert.Equal("  ", doc.Root.Element("b")!.DetectLeadingIndent("    ", requireLineBreak: true));
        Assert.Equal("  ", doc.Root.Element("c")!.DetectLeadingIndent("    ", requireLineBreak: false));
        Assert.Equal("    ", doc.Root.Element("c")!.DetectLeadingIndent("    ", requireLineBreak: true));
        Assert.Equal(string.Empty, doc.Root.Element("d")!.DetectLeadingIndent("  ", requireLineBreak: true));
    }
}
