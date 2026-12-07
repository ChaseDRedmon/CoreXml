using System.Text;
using System.Text.Xml;
using System.Xml;
using System.Xml.Linq;
using XmlConformance;
using XmlTools.Shared.HistoricalNativeReader;
using Xunit;
using XmlTools.Shared;

namespace SystemTextXml.Tests;

public sealed class ConformanceTests
{
    [Fact]
    public void Reader_factory_freezes_options_preserves_nodes_and_leaves_inputs_open()
    {
        var options = new XmlSerializerOptions();
        using var text = new StringReader("<r><!--comment--><?pi data?><x/></r>");
        using (var reader = options.CreateReader(text))
        {
            var nodes = new List<CoreXmlNodeType>();
            while (reader.Read()) nodes.Add(reader.NodeType);
            Assert.Contains(CoreXmlNodeType.Comment, nodes);
            Assert.Contains(CoreXmlNodeType.ProcessingInstruction, nodes);
        }
        Assert.True(options.IsReadOnly);
        Assert.Equal(-1, text.Read());
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("<r><x/></r>"));
        using (var reader = new XmlSerializerOptions { MaxDepth = 1 }.CreateReader(stream))
            Assert.Throws<XmlProcessingException>(() => { while (reader.Read()) { } });
        Assert.True(stream.CanRead);
    }

    [Theory]
    [InlineData("<r/>")]
    [InlineData("<TESTSUITE/>")]
    [InlineData("<TESTSUITE><TEST TYPE='valid' URI='x'/></TESTSUITE>")]
    [InlineData("<TESTSUITE><TEST ID='x' TYPE='valid'/></TESTSUITE>")]
    [InlineData("<TESTSUITE><TEST ID='x' TYPE='valid' URI=' '/></TESTSUITE>")]
    [InlineData("<TESTSUITE><TEST ID='x' URI='x'/></TESTSUITE>")]
    [InlineData("<TESTSUITE><TEST ID='x' TYPE='maybe' URI='x'/></TESTSUITE>")]
    public void Broken_catalogs_are_not_successful_empty_runs(string xml) =>
        Assert.Throws<InvalidDataException>(() => Catalog.Validate(XDocument.Parse(xml)));

    [Theory]
    [InlineData("valid", "XML1.0", "1.0", "5", "yes", "none", false)]
    [InlineData("invalid", "XML1.0", "1.0", "", "yes", "none", false)]
    [InlineData("not-wf", "NS1.0", "1.0", "5", "yes", "none", false)]
    [InlineData("not-wf", "NS1.0", "1.0", "3", "yes", "none", true)]
    [InlineData("valid", "NS1.0", "1.0", "1 2 3 4 5", "yes", "none", false)]
    [InlineData("valid", "XML1.1", "1.1", "", "yes", "none", true)]
    [InlineData("valid", "NS1.1", "1.0", "", "yes", "none", true)]
    [InlineData("valid", "XML1.0", "1.0", "", "no", "none", true)]
    [InlineData("valid", "XML1.0", "1.0", "", "yes", "general", true)]
    [InlineData("error", "XML1.0", "1.0", "", "yes", "none", true)]
    public void Manifest_selection_distinguishes_version_edition_policy_and_expectation(
        string kind, string recommendation, string version, string edition, string namespaces, string entities, bool skip) =>
        Assert.Equal(skip, Selection.SkipReason(kind, recommendation, version, edition, namespaces, entities) is not null);

    [Fact]
    public void Policy_rejections_are_never_negative_conformance_passes()
    {
        var inputs = new (string Xml, XmlSerializerOptions Options)[]
        {
            ("<r><a><b/></a></r><", new() { MaxDepth = 2 }),
            ("<r>abcdefghij</r><", new() { MaxCharactersInDocument = 5 }),
            ("<!DOCTYPE r [<!ENTITY e 'abcdefgh'>]><r>&e;</r><", new() { AllowDtd = true, MaxCharactersFromEntities = 2 })
        };
        foreach (var (xml, options) in inputs)
        {
            using var text = new StringReader(xml);
            var error = Assert.Throws<XmlException>(() => { using var reader = HistoricalNativeReaderFactory.CreateReader(text, options); while (reader.Read()) { } });
            Assert.Equal("resource-limit-policy", Selection.PolicyReason(error));
        }
        using var malformed = new StringReader("<r></x>");
        var syntax = Assert.Throws<XmlProcessingException>(() => { using var reader = new XmlSerializerOptions().CreateReader(malformed); while (reader.Read()) { } });
        Assert.Null(Selection.PolicyReason(syntax));
    }

    [Theory]
    [InlineData("https://example.invalid/x")]
    [InlineData("file:///outside-corpus")]
    public void Catalog_resolver_refuses_network_and_parent_escape(string uri)
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "no-such-corpus-root"));
        Assert.Throws<IOException>(() => LocalCatalogResolver.CheckedPath(root, new Uri(uri)));
    }

    [Fact]
    public void Public_reader_boundary_preserves_internal_dtd_defaults_and_expansion_in_both_native_doms()
    {
        const string xml = "<!DOCTYPE r [<!ELEMENT r (#PCDATA)><!ATTLIST r a NMTOKENS '  foo   bar  '><!ENTITY e 'content'>]><r>&e;</r>";
        using var first = new StringReader(xml);
        using var linqReader = new XmlSerializerOptions { AllowDtd = true }.CreateReader(first);
        var linq = XDocument.Load(new CoreXmlFrameworkReader(linqReader));
        Assert.Equal("foo bar", linq.Root!.Attribute("a")!.Value);
        Assert.Equal("content", linq.Root.Value);

        using var second = new StringReader(xml);
        using var domReader = new XmlSerializerOptions { AllowDtd = true }.CreateReader(second);
        var dom = new XmlDocument();
        dom.Load(new CoreXmlFrameworkReader(domReader));
        Assert.Equal("foo bar", dom.DocumentElement!.GetAttribute("a"));
        Assert.Equal("content", dom.DocumentElement.InnerText);
    }

    [Fact]
    public void Reader_interoperates_with_native_dom_without_reimplementing_xml_nodes()
    {
        using var text = new StringReader("<r xmlns='u'>before<x a='v'/>after</r>");
        using var reader = new XmlSerializerOptions().CreateReader(text);
        var doc = XDocument.Load(new CoreXmlFrameworkReader(reader), LoadOptions.PreserveWhitespace);
        Assert.Equal("beforeafter", doc.Root!.Value);
        Assert.Equal("v", doc.Root.Element(XName.Get("x", "u"))!.Attribute("a")!.Value);
    }

    [Fact]
    public void Explicit_native_reader_preserves_internal_dtd_defaults_and_expansion_in_both_native_doms()
    {
        const string xml = "<!DOCTYPE r [<!ELEMENT r (#PCDATA)><!ATTLIST r a NMTOKENS '  foo   bar  '><!ENTITY e 'content'>]><r>&e;</r>";
        using var first = new StringReader(xml);
        using var linqReader = HistoricalNativeReaderFactory.CreateReader(first, new XmlSerializerOptions { AllowDtd = true });
        var linq = XDocument.Load(new CoreXmlFrameworkReader(linqReader));
        Assert.Equal("foo bar", linq.Root!.Attribute("a")!.Value);
        Assert.Equal("content", linq.Root.Value);

        using var second = new StringReader(xml);
        using var domReader = HistoricalNativeReaderFactory.CreateReader(second, new XmlSerializerOptions { AllowDtd = true });
        var dom = new XmlDocument();
        dom.Load(new CoreXmlFrameworkReader(domReader));
        Assert.Equal("foo bar", dom.DocumentElement!.GetAttribute("a"));
        Assert.Equal("content", dom.DocumentElement.InnerText);
    }

    [Fact]
    public void Explicit_native_reader_interoperates_with_native_dom_without_reimplementing_xml_nodes()
    {
        using var text = new StringReader("<r xmlns='u'>before<x a='v'/>after</r>");
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        var doc = XDocument.Load(new CoreXmlFrameworkReader(reader), LoadOptions.PreserveWhitespace);
        Assert.Equal("beforeafter", doc.Root!.Value);
        Assert.Equal("v", doc.Root.Element(XName.Get("x", "u"))!.Attribute("a")!.Value);
    }
}
