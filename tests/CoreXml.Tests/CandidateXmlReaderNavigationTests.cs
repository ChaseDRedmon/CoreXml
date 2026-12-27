using CoreXml;
using CoreXml.Internal.Reader;
using System.Xml;
using System.Xml.Linq;
using XmlTools.Shared;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class CandidateXmlReaderNavigationTests
{
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(7)]
    [TestCase(64)]
    public void Attribute_value_navigation_matches_native(int buffer)
    {
        const string xml = "<r a='one&amp;two' b=\"x\"><e/></r>";
        using var candidate = Candidate(xml, buffer);
        using var native = Native(xml);
        candidate.Read().ShouldBeTrue();
        candidate.IsEmptyElement.ShouldBeFalse();
        candidate.MoveToFirstAttribute().ShouldBeTrue();
        candidate.IsEmptyElement.ShouldBeFalse();
        candidate.QuoteChar.ShouldBe('\'');
        candidate.NodeType.ShouldBe(CoreXmlNodeType.Attribute);
        candidate.ReadAttributeValue().ShouldBeTrue();
        candidate.NodeType.ShouldBe(CoreXmlNodeType.Text);
        candidate.Name.ShouldBe(string.Empty);
        candidate.Depth.ShouldBe(2);
        candidate.Value.ShouldBe("one&two");
        candidate.ReadAttributeValue().ShouldBeFalse();
        candidate.NodeType.ShouldBe(CoreXmlNodeType.Text);
        candidate.MoveToNextAttribute().ShouldBeTrue();
        candidate.QuoteChar.ShouldBe('"');
        candidate.Value.ShouldBe("x");
        candidate.MoveToNextAttribute().ShouldBeFalse();
        candidate.MoveToElement().ShouldBeTrue();
        candidate.NodeType.ShouldBe(CoreXmlNodeType.Element);
        candidate.Read().ShouldBeTrue();
        candidate.IsEmptyElement.ShouldBeTrue();
        candidate.NodeType.ShouldBe(CoreXmlNodeType.Element);

        native.Read().ShouldBeTrue();
        native.IsEmptyElement.ShouldBeFalse();
        native.MoveToFirstAttribute().ShouldBeTrue();
        native.IsEmptyElement.ShouldBeFalse();
        native.QuoteChar.ShouldBe('\'');
        native.NodeType.ShouldBe(XmlNodeType.Attribute);
        native.ReadAttributeValue().ShouldBeTrue();
        native.NodeType.ShouldBe(XmlNodeType.Text);
        native.Name.ShouldBe(string.Empty);
        native.Depth.ShouldBe(2);
        native.Value.ShouldBe("one&two");
        native.ReadAttributeValue().ShouldBeFalse();
        native.NodeType.ShouldBe(XmlNodeType.Text);
        native.MoveToNextAttribute().ShouldBeTrue();
        native.QuoteChar.ShouldBe('"');
        native.Value.ShouldBe("x");
        native.MoveToNextAttribute().ShouldBeFalse();
        native.MoveToElement().ShouldBeTrue();
        native.NodeType.ShouldBe(XmlNodeType.Element);
        native.Read().ShouldBeTrue();
        native.IsEmptyElement.ShouldBeTrue();
        native.NodeType.ShouldBe(XmlNodeType.Element);
    }

    [Test]
    public void Attribute_quote_default_and_declaration_values_are_exposed()
    {
        const string xml = "<?xml version='1.0' encoding=\"utf-8\" standalone='yes' ?>"
            + "<!DOCTYPE r [<!ATTLIST r mode NMTOKENS '  a   b  '>]>"
            + "<r value='say \"hi\"'/>";
        using var reader = Candidate(xml, allowDtd: true, buffer: 2);
        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
        reader.Value.ShouldBe("version='1.0' encoding=\"utf-8\" standalone='yes'");
        reader.MoveToFirstAttribute().ShouldBeTrue();
        reader.Name.ShouldBe("version");
        reader.QuoteChar.ShouldBe('\'');
        reader.MoveToNextAttribute().ShouldBeTrue();
        reader.QuoteChar.ShouldBe('"');
        reader.MoveToNextAttribute().ShouldBeTrue();
        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
        reader.Read().ShouldBeTrue();
        reader.MoveToAttribute("value").ShouldBeTrue();
        reader.QuoteChar.ShouldBe('\'');
        reader.IsDefault.ShouldBeFalse();
        reader.Value.ShouldBe("say \"hi\"");
        reader.MoveToElement().ShouldBeTrue();
        reader.MoveToAttribute("mode").ShouldBeTrue();
        reader.IsDefault.ShouldBeTrue();
        reader.QuoteChar.ShouldBe('\0');
        reader.Value.ShouldBe("a b");
        reader.ReadAttributeValue().ShouldBeTrue();
        reader.IsDefault.ShouldBeFalse();
        reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
        reader.ReadAttributeValue().ShouldBeFalse();
    }
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(7)]
    [TestCase(64)]
    public void Namespaces_inheritance_and_attribute_value_navigation_match_native(int buffer)
    {
        const string xml = "<p:r xmlns:p='urn:p' xml:lang='  en  ' xml:space='preserve' data=' padded '><p:c xml:lang='fr'/></p:r>";
        using var candidate = Candidate(xml, buffer);
        using var native = Native(xml);
        candidate.Read().ShouldBeTrue();
        candidate.LookupNamespace("p").ShouldBe("urn:p");
        candidate.NameTable.Get(candidate.Name).ShouldBeSameAs(candidate.Name);
        candidate.XmlLang.ShouldBe("  en  ");
        candidate.XmlSpace.ShouldBe(CoreXmlSpace.Preserve);
        candidate.MoveToAttribute("data").ShouldBeTrue();
        candidate.ReadAttributeValue().ShouldBeTrue();
        candidate.Value.ShouldBe(" padded ");
        candidate.MoveToElement().ShouldBeTrue();
        candidate.MoveToAttribute("xml:space").ShouldBeTrue();
        candidate.Value.ShouldBe("preserve");
        candidate.Read().ShouldBeTrue();
        candidate.XmlLang.ShouldBe("fr");
        candidate.XmlSpace.ShouldBe(CoreXmlSpace.Preserve);
        candidate.NamespaceURI.ShouldBe("urn:p");

        native.Read().ShouldBeTrue();
        native.LookupNamespace("p").ShouldBe("urn:p");
        native.NameTable.Get(native.Name).ShouldBeSameAs(native.Name);
        native.XmlLang.ShouldBe("  en  ");
        native.XmlSpace.ShouldBe(XmlSpace.Preserve);
        native.MoveToAttribute("data").ShouldBeTrue();
        native.ReadAttributeValue().ShouldBeTrue();
        native.Value.ShouldBe(" padded ");
        native.MoveToElement().ShouldBeTrue();
        native.MoveToAttribute("xml:space").ShouldBeTrue();
        native.Value.ShouldBe("preserve");
        native.Read().ShouldBeTrue();
        native.XmlLang.ShouldBe("fr");
        native.XmlSpace.ShouldBe(XmlSpace.Preserve);
        native.NamespaceURI.ShouldBe("urn:p");
    }

    [Test]
    public void Inherited_skip_subtree_and_element_content_helpers_keep_cursor_semantics()
    {
        const string xml = "<r><skip><x/></skip><a>text<![CDATA[cdata]]><!--comment--><?pi data?>tail</a><empty/></r>";
        using var reader = Candidate(xml, buffer: 1);
        reader.Read().ShouldBeTrue();
        reader.Read().ShouldBeTrue();
        reader.MoveToFirstAttribute().ShouldBeFalse();
        reader.Skip();
        reader.Name.ShouldBe("a");
        reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        reader.ReadElementContentAsString().ShouldBe("textcdatatail");
        reader.Name.ShouldBe("empty");
        reader.ReadElementContentAsString().ShouldBe(string.Empty);
        reader.Name.ShouldBe("r");
        reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
        reader.Read().ShouldBeFalse();
    }

    [Test]
    public void Inherited_skip_on_attribute_and_subtree_readers_preserve_parent_cursor()
    {
        using var reader = Candidate("<r a='v'><sub>text</sub><empty/></r>");
        reader.Read().ShouldBeTrue();
        reader.MoveToAttribute("a").ShouldBeTrue();
        reader.Skip();
        reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        reader.Read().ShouldBeFalse();

        using var tree = Candidate("<r><sub>text</sub><empty/></r>");
        tree.Read().ShouldBeTrue();
        tree.Read().ShouldBeTrue();
        using (var subtree = tree.ReadSubtree())
        {
            subtree.ReadState.ShouldBe(CoreXmlReadState.Initial);
            subtree.Read().ShouldBeTrue();
            subtree.ReadElementContentAsString().ShouldBe("text");
            subtree.Read().ShouldBeFalse();
        }
        tree.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
        tree.Read().ShouldBeTrue();
        tree.Name.ShouldBe("empty");
        using (var subtree = tree.ReadSubtree())
        {
            subtree.Read().ShouldBeTrue();
            subtree.IsEmptyElement.ShouldBeTrue();
            subtree.Read().ShouldBeFalse();
        }
        tree.NodeType.ShouldBe(CoreXmlNodeType.Element);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Dom_loaders_accept_bounded_internal_dtd_and_mixed_namespaced_content(bool xmlDocument)
    {
        const string xml = "<!DOCTYPE p:r [<!ENTITY e 'E'><!ATTLIST p:r tokens NMTOKENS ' a   b '>] >"
            + "<p:r xmlns:p='urn:p' p:id='v'>&e;<![CDATA[C]]><p:c q='x'>T</p:c><!--m--></p:r>";
        using var candidate = Candidate(xml, allowDtd: true, buffer: 2);
        using var native = Native(xml);
        if (xmlDocument)
        {
            var actual = new XmlDocument(); actual.Load(new CoreXmlFrameworkReader(candidate));
            var expected = new XmlDocument(); expected.Load(native);
            actual.DocumentElement!.OuterXml.ShouldBe(expected.DocumentElement!.OuterXml);
        }
        else
        {
            var actual = XDocument.Load(new CoreXmlFrameworkReader(candidate));
            var expected = XDocument.Load(native);
            actual.ToString(SaveOptions.DisableFormatting).ShouldBe(expected.ToString(SaveOptions.DisableFormatting));
        }
    }

    private static StandardXmlReader Candidate(string xml, int buffer = 4096, bool allowDtd = false) =>
        new(new StringReader(xml), allowDtd: allowDtd, bufferSize: buffer, historicalExperimentalSemantics: true);

    private static XmlReader Native(string xml) => XmlReader.Create(new StringReader(xml),
        new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
}
