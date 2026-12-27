using CoreXml.Trivia;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Trivia.Tests;

public sealed class TriviaHelpersTests
{
    [Test]
    public void DetectNewline_DistinguishesCrLfLfAndSingleLine()
    {
        XmlTriviaDocument.Parse("<r>\r\n  <a/>\r\n</r>").DetectNewline().ShouldBe("\r\n");
        XmlTriviaDocument.Parse("<r>\n  <a/>\n</r>").DetectNewline().ShouldBe("\n");
        XmlTriviaDocument.Parse("<r><a/></r>").DetectNewline().ShouldBe("\n");
    }

    [Test]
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

        root.NamespaceUri.ShouldBe("urn:p");
        child.NamespaceUri.ShouldBe("urn:default");
        child.LookupNamespace("q").ShouldBe("urn:q");
        nested.NamespaceUri.ShouldBe("urn:p-shadow");
        child.LookupNamespace("p").ShouldBe("urn:p");
        bare.NamespaceUri.ShouldBe(string.Empty);
        bare.LookupNamespace("q").ShouldBe("urn:q");
        bare.LookupNamespace("xml").ShouldBe("http://www.w3.org/XML/1998/namespace");
        bare.LookupNamespace("xmlns").ShouldBe("http://www.w3.org/2000/xmlns/");
        bare.LookupNamespace("missing").ShouldBe(string.Empty);
        bare.ElementByLocalName("none").ShouldBeNull();
    }

    [Test]
    public void ElementByLocalName_MatchesPrefixedAndUnprefixedDirectChildrenOnly()
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<r xmlns:a=\"urn:a\"><deep><item/></deep><a:item id=\"1\"/></r>");
        XmlTriviaElement? found = doc.Root.ElementByLocalName("item");
        found.ShouldNotBeNull();
        found.Name.ShouldBe("a:item");
        (found.GetAttribute("id")?.DecodedValue).ShouldBe("1");
    }

    [Test]
    public void DetectLeadingIndent_HandlesLineBreaksInlineWhitespaceAndRootFallback()
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<r>\n    <a/>\n  <b/>  <c/>\n<d/></r>");
        doc.Root.DetectLeadingIndent().ShouldBe("  ");
        doc.Root.Element("a")!.DetectLeadingIndent("  ", requireLineBreak: true).ShouldBe("    ");
        doc.Root.Element("b")!.DetectLeadingIndent("    ", requireLineBreak: true).ShouldBe("  ");
        doc.Root.Element("c")!.DetectLeadingIndent("    ", requireLineBreak: false).ShouldBe("  ");
        doc.Root.Element("c")!.DetectLeadingIndent("    ", requireLineBreak: true).ShouldBe("    ");
        doc.Root.Element("d")!.DetectLeadingIndent("  ", requireLineBreak: true).ShouldBe(string.Empty);
    }
}
