using System.Text.Xml.Experimental.Reader;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateXmlReaderNavigationTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(64)]
    public void Attribute_value_navigation_matches_native(int buffer)
    {
        const string xml = "<r a='one&amp;two' b=\"x\"><e/></r>";
        using var candidate = Candidate(xml, buffer);
        using var native = Native(xml);
        foreach (XmlReader reader in new XmlReader[] { candidate, native })
        {
            Assert.True(reader.Read());
            Assert.False(reader.IsEmptyElement);
            Assert.True(reader.MoveToFirstAttribute());
            Assert.False(reader.IsEmptyElement);
            Assert.Equal('\'', reader.QuoteChar);
            Assert.Equal(XmlNodeType.Attribute, reader.NodeType);
            Assert.True(reader.ReadAttributeValue());
            Assert.Equal(XmlNodeType.Text, reader.NodeType);
            Assert.Equal(string.Empty, reader.Name);
            Assert.Equal(2, reader.Depth);
            Assert.Equal("one&two", reader.Value);
            Assert.False(reader.ReadAttributeValue());
            Assert.Equal(XmlNodeType.Text, reader.NodeType);
            Assert.True(reader.MoveToNextAttribute());
            Assert.Equal('"', reader.QuoteChar);
            Assert.Equal("x", reader.Value);
            Assert.False(reader.MoveToNextAttribute());
            Assert.True(reader.MoveToElement());
            Assert.Equal(XmlNodeType.Element, reader.NodeType);
            Assert.True(reader.Read());
            Assert.True(reader.IsEmptyElement);
            Assert.Equal(XmlNodeType.Element, reader.NodeType);
        }
    }

    [Fact]
    public void Attribute_quote_default_and_declaration_values_are_exposed()
    {
        const string xml = "<?xml version='1.0' encoding=\"utf-8\" standalone='yes' ?>"
            + "<!DOCTYPE r [<!ATTLIST r mode NMTOKENS '  a   b  '>]>"
            + "<r value='say \"hi\"'/>";
        using var reader = Candidate(xml, allowDtd: true, buffer: 2);
        Assert.True(reader.Read());
        Assert.Equal(XmlNodeType.XmlDeclaration, reader.NodeType);
        Assert.Equal("version='1.0' encoding=\"utf-8\" standalone='yes'", reader.Value);
        Assert.True(reader.MoveToFirstAttribute());
        Assert.Equal("version", reader.Name);
        Assert.Equal('\'', reader.QuoteChar);
        Assert.True(reader.MoveToNextAttribute());
        Assert.Equal('"', reader.QuoteChar);
        Assert.True(reader.MoveToNextAttribute());
        Assert.True(reader.Read());
        Assert.Equal(XmlNodeType.DocumentType, reader.NodeType);
        Assert.True(reader.Read());
        Assert.True(reader.MoveToAttribute("value"));
        Assert.Equal('\'', reader.QuoteChar);
        Assert.False(reader.IsDefault);
        Assert.Equal("say \"hi\"", reader.Value);
        Assert.True(reader.MoveToElement());
        Assert.True(reader.MoveToAttribute("mode"));
        Assert.True(reader.IsDefault);
        Assert.Equal('\0', reader.QuoteChar);
        Assert.Equal("a b", reader.Value);
        Assert.True(reader.ReadAttributeValue());
        Assert.False(reader.IsDefault);
        Assert.Equal(XmlNodeType.Text, reader.NodeType);
        Assert.False(reader.ReadAttributeValue());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(64)]
    public void Namespaces_inheritance_and_attribute_value_navigation_match_native(int buffer)
    {
        const string xml = "<p:r xmlns:p='urn:p' xml:lang='  en  ' xml:space='preserve' data=' padded '><p:c xml:lang='fr'/></p:r>";
        using var candidate = Candidate(xml, buffer);
        using var native = Native(xml);
        foreach (XmlReader reader in new XmlReader[] { candidate, native })
        {
            Assert.True(reader.Read());
            Assert.Equal("urn:p", reader.LookupNamespace("p"));
            Assert.Same(reader.Name, reader.NameTable.Get(reader.Name));
            Assert.Equal("  en  ", reader.XmlLang);
            Assert.Equal(XmlSpace.Preserve, reader.XmlSpace);
            Assert.True(reader.MoveToAttribute("data"));
            Assert.True(reader.ReadAttributeValue());
            Assert.Equal(" padded ", reader.Value);
            Assert.True(reader.MoveToElement());
            Assert.True(reader.MoveToAttribute("xml:space"));
            Assert.Equal("preserve", reader.Value);
            Assert.True(reader.Read());
            Assert.Equal("fr", reader.XmlLang);
            Assert.Equal(XmlSpace.Preserve, reader.XmlSpace);
            Assert.Equal("urn:p", reader.NamespaceURI);
        }
    }

    [Fact]
    public void Inherited_skip_subtree_and_element_content_helpers_keep_cursor_semantics()
    {
        const string xml = "<r><skip><x/></skip><a>text<![CDATA[cdata]]><!--comment--><?pi data?>tail</a><empty/></r>";
        using var reader = Candidate(xml, buffer: 1);
        Assert.True(reader.Read());
        Assert.True(reader.Read());
        Assert.False(reader.MoveToFirstAttribute());
        reader.Skip();
        Assert.Equal("a", reader.Name);
        Assert.Equal(XmlNodeType.Element, reader.NodeType);
        Assert.Equal("textcdatatail", reader.ReadElementContentAsString());
        Assert.Equal("empty", reader.Name);
        Assert.Equal(string.Empty, reader.ReadElementContentAsString());
        Assert.Equal("r", reader.Name);
        Assert.Equal(XmlNodeType.EndElement, reader.NodeType);
        Assert.False(reader.Read());
    }

    [Fact]
    public void Inherited_skip_on_attribute_and_subtree_readers_preserve_parent_cursor()
    {
        using var reader = Candidate("<r a='v'><sub>text</sub><empty/></r>");
        Assert.True(reader.Read());
        Assert.True(reader.MoveToAttribute("a"));
        reader.Skip();
        Assert.Equal(ReadState.EndOfFile, reader.ReadState);
        Assert.False(reader.Read());

        using var tree = Candidate("<r><sub>text</sub><empty/></r>");
        Assert.True(tree.Read());
        Assert.True(tree.Read());
        using (var subtree = tree.ReadSubtree())
        {
            Assert.Equal(ReadState.Initial, subtree.ReadState);
            Assert.True(subtree.Read());
            Assert.Equal("text", subtree.ReadElementContentAsString());
            Assert.False(subtree.Read());
        }
        Assert.Equal(XmlNodeType.EndElement, tree.NodeType);
        Assert.True(tree.Read());
        Assert.Equal("empty", tree.Name);
        using (var subtree = tree.ReadSubtree())
        {
            Assert.True(subtree.Read());
            Assert.True(subtree.IsEmptyElement);
            Assert.False(subtree.Read());
        }
        Assert.Equal(XmlNodeType.Element, tree.NodeType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dom_loaders_accept_bounded_internal_dtd_and_mixed_namespaced_content(bool xmlDocument)
    {
        const string xml = "<!DOCTYPE p:r [<!ENTITY e 'E'><!ATTLIST p:r tokens NMTOKENS ' a   b '>] >"
            + "<p:r xmlns:p='urn:p' p:id='v'>&e;<![CDATA[C]]><p:c q='x'>T</p:c><!--m--></p:r>";
        using var candidate = Candidate(xml, allowDtd: true, buffer: 2);
        using var native = Native(xml);
        if (xmlDocument)
        {
            var actual = new XmlDocument(); actual.Load(candidate);
            var expected = new XmlDocument(); expected.Load(native);
            Assert.Equal(expected.DocumentElement!.OuterXml, actual.DocumentElement!.OuterXml);
        }
        else
        {
            var actual = XDocument.Load(candidate);
            var expected = XDocument.Load(native);
            Assert.Equal(expected.ToString(SaveOptions.DisableFormatting), actual.ToString(SaveOptions.DisableFormatting));
        }
    }

    private static CandidateXmlReader Candidate(string xml, int buffer = 4096, bool allowDtd = false) =>
        new(new StringReader(xml), allowDtd: allowDtd, bufferSize: buffer);

    private static XmlReader Native(string xml) => XmlReader.Create(new StringReader(xml),
        new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
}
