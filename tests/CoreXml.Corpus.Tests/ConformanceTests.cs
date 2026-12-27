using System.Text;
using CoreXml;
using System.Xml;
using System.Xml.Linq;
using XmlConformance;
using XmlTools.Shared.HistoricalNativeReader;
using XmlTools.Shared;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ConformanceTests
{
    [Test]
    public void Reader_factory_freezes_options_preserves_nodes_and_leaves_inputs_open()
    {
        var options = new XmlSerializerOptions();
        using var text = new StringReader("<r><!--comment--><?pi data?><x/></r>");
        using (var reader = options.CreateReader(text))
        {
            var nodes = new List<CoreXmlNodeType>();
            while (reader.Read()) nodes.Add(reader.NodeType);
            nodes.ShouldContain(CoreXmlNodeType.Comment);
            nodes.ShouldContain(CoreXmlNodeType.ProcessingInstruction);
        }
        options.IsReadOnly.ShouldBeTrue();
        text.Read().ShouldBe(-1);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("<r><x/></r>"));
        using (var reader = new XmlSerializerOptions { MaxDepth = 1 }.CreateReader(stream))
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (reader.Read()) { } });
        stream.CanRead.ShouldBeTrue();
    }
    [TestCase("<r/>")]
    [TestCase("<TESTSUITE/>")]
    [TestCase("<TESTSUITE><TEST TYPE='valid' URI='x'/></TESTSUITE>")]
    [TestCase("<TESTSUITE><TEST ID='x' TYPE='valid'/></TESTSUITE>")]
    [TestCase("<TESTSUITE><TEST ID='x' TYPE='valid' URI=' '/></TESTSUITE>")]
    [TestCase("<TESTSUITE><TEST ID='x' URI='x'/></TESTSUITE>")]
    [TestCase("<TESTSUITE><TEST ID='x' TYPE='maybe' URI='x'/></TESTSUITE>")]
    public void Broken_catalogs_are_not_successful_empty_runs(string xml) =>
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Catalog.Validate(XDocument.Parse(xml)));
    [TestCase("valid","XML1.0","1.0","5","yes","none",false)]
    [TestCase("invalid","XML1.0","1.0","","yes","none",false)]
    [TestCase("not-wf","NS1.0","1.0","5","yes","none",false)]
    [TestCase("not-wf","NS1.0","1.0","3","yes","none",true)]
    [TestCase("valid","NS1.0","1.0","1 2 3 4 5","yes","none",false)]
    [TestCase("valid","XML1.1","1.1","","yes","none",true)]
    [TestCase("valid","NS1.1","1.0","","yes","none",true)]
    [TestCase("valid","XML1.0","1.0","","no","none",true)]
    [TestCase("valid","XML1.0","1.0","","yes","general",true)]
    [TestCase("error","XML1.0","1.0","","yes","none",true)]
    public void Manifest_selection_distinguishes_version_edition_policy_and_expectation(
        string kind, string recommendation, string version, string edition, string namespaces, string entities, bool skip) =>
        (Selection.SkipReason(kind, recommendation, version, edition, namespaces, entities) is not null).ShouldBe(skip);

    [Test]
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
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => { using var reader = HistoricalNativeReaderFactory.CreateReader(text, options); while (reader.Read()) { } });
            Selection.PolicyReason(error).ShouldBe("resource-limit-policy");
        }
        using var malformed = new StringReader("<r></x>");
        var syntax = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { using var reader = new XmlSerializerOptions().CreateReader(malformed); while (reader.Read()) { } });
        Selection.PolicyReason(syntax).ShouldBeNull();
    }
    [TestCase("https://example.invalid/x")]
    [TestCase("file:///outside-corpus")]
    public void Catalog_resolver_refuses_network_and_parent_escape(string uri)
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "no-such-corpus-root"));
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => LocalCatalogResolver.CheckedPath(root, new Uri(uri)));
    }

    [Test]
    public void Public_reader_boundary_preserves_internal_dtd_defaults_and_expansion_in_both_native_doms()
    {
        const string xml = "<!DOCTYPE r [<!ELEMENT r (#PCDATA)><!ATTLIST r a NMTOKENS '  foo   bar  '><!ENTITY e 'content'>]><r>&e;</r>";
        using var first = new StringReader(xml);
        using var linqReader = new XmlSerializerOptions { AllowDtd = true }.CreateReader(first);
        var linq = XDocument.Load(new CoreXmlFrameworkReader(linqReader));
        linq.Root!.Attribute("a")!.Value.ShouldBe("foo bar");
        linq.Root.Value.ShouldBe("content");

        using var second = new StringReader(xml);
        using var domReader = new XmlSerializerOptions { AllowDtd = true }.CreateReader(second);
        var dom = new XmlDocument();
        dom.Load(new CoreXmlFrameworkReader(domReader));
        dom.DocumentElement!.GetAttribute("a").ShouldBe("foo bar");
        dom.DocumentElement.InnerText.ShouldBe("content");
    }

    [Test]
    public void Reader_interoperates_with_native_dom_without_reimplementing_xml_nodes()
    {
        using var text = new StringReader("<r xmlns='u'>before<x a='v'/>after</r>");
        using var reader = new XmlSerializerOptions().CreateReader(text);
        var doc = XDocument.Load(new CoreXmlFrameworkReader(reader), LoadOptions.PreserveWhitespace);
        doc.Root!.Value.ShouldBe("beforeafter");
        doc.Root.Element(XName.Get("x", "u"))!.Attribute("a")!.Value.ShouldBe("v");
    }

    [Test]
    public void Explicit_native_reader_preserves_internal_dtd_defaults_and_expansion_in_both_native_doms()
    {
        const string xml = "<!DOCTYPE r [<!ELEMENT r (#PCDATA)><!ATTLIST r a NMTOKENS '  foo   bar  '><!ENTITY e 'content'>]><r>&e;</r>";
        using var first = new StringReader(xml);
        using var linqReader = HistoricalNativeReaderFactory.CreateReader(first, new XmlSerializerOptions { AllowDtd = true });
        var linq = XDocument.Load(new CoreXmlFrameworkReader(linqReader));
        linq.Root!.Attribute("a")!.Value.ShouldBe("foo bar");
        linq.Root.Value.ShouldBe("content");

        using var second = new StringReader(xml);
        using var domReader = HistoricalNativeReaderFactory.CreateReader(second, new XmlSerializerOptions { AllowDtd = true });
        var dom = new XmlDocument();
        dom.Load(new CoreXmlFrameworkReader(domReader));
        dom.DocumentElement!.GetAttribute("a").ShouldBe("foo bar");
        dom.DocumentElement.InnerText.ShouldBe("content");
    }

    [Test]
    public void Explicit_native_reader_interoperates_with_native_dom_without_reimplementing_xml_nodes()
    {
        using var text = new StringReader("<r xmlns='u'>before<x a='v'/>after</r>");
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        var doc = XDocument.Load(new CoreXmlFrameworkReader(reader), LoadOptions.PreserveWhitespace);
        doc.Root!.Value.ShouldBe("beforeafter");
        doc.Root.Element(XName.Get("x", "u"))!.Attribute("a")!.Value.ShouldBe("v");
    }
}
