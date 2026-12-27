using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Internal.Writer;
using System.Xml;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class FifthEditionGeneratedPrefixTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";

    [Test]
    public void Allocation_is_deterministic_and_reuses_nonempty_alias_not_default()
    {
        for (int repeat = 0; repeat < 2; repeat++)
        {
            var sink = new ArrayBufferWriter<byte>();
            using var w = Create(sink);
            w.WriteStartElement("", "r", "u");
            w.WriteAttributeString("", "a", "u", "<&");
            w.WriteAttributeString("", "b", "v", "2");
            w.WriteAttributeString("", "c", "u", "3");
            w.WriteAttributeString("plain", "4");
            w.WriteEndElement();
            Wire(sink, "<r xmlns=\"u\" xmlns:p1=\"u\" p1:a=\"&lt;&amp;\" xmlns:p2=\"v\" p2:b=\"2\" p1:c=\"3\" plain=\"4\"/>",
                "E|r|u|", "A|a|u|<&", "A|b|v|2", "A|c|u|3", "A|plain||4");
        }
    }

    [Test]
    public void Inherited_active_names_are_skipped_and_child_shadow_is_restored()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = Create(sink);
        w.WriteStartElement("p1", "r", "outer");
        w.WriteAttributeString("p2", "a", "other", "0");
        w.WriteStartElement("c");
        w.WriteAttributeString("", "a", "new", "1");
        w.WriteEndElement();
        w.WriteStartElement("p1", "shadow", "inner");
        w.WriteAttributeString("", "a", "inner", "2");
        w.WriteEndElement();
        w.LookupPrefix("outer").ShouldBe("p1");
        w.LookupPrefix("inner").ShouldBeNull();
        w.WriteStartElement("s");
        w.WriteAttributeString("", "a", "outer", "3");
        w.WriteEndElement(); w.WriteEndElement();
        Wire(sink, "<p1:r xmlns:p1=\"outer\" xmlns:p2=\"other\" p2:a=\"0\"><c xmlns:p3=\"new\" p3:a=\"1\"/><p1:shadow xmlns:p1=\"inner\" p1:a=\"2\"/><s p1:a=\"3\"/></p1:r>",
            "E|r|outer|", "A|a|other|0", "E|c||", "A|a|new|1", "E|shadow|inner|", "A|a|inner|2", "E|s||", "A|a|outer|3");
    }

    [Test]
    public void Implicit_xml_prefix_sets_and_restores_context()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = Create(sink);
        w.WriteStartElement("r");
        w.WriteAttributeString("", "lang", Xml, "en");
        w.WriteAttributeString("", "space", Xml, "preserve");
        w.XmlLang.ShouldBe("en"); w.XmlSpace.ShouldBe(CoreXmlSpace.Preserve);
        w.WriteStartElement("c");
        w.WriteAttributeString("", "lang", Xml, "fr");
        w.WriteAttributeString("", "space", Xml, "default");
        w.XmlLang.ShouldBe("fr"); w.XmlSpace.ShouldBe(CoreXmlSpace.Default);
        w.WriteEndElement();
        w.XmlLang.ShouldBe("en"); w.XmlSpace.ShouldBe(CoreXmlSpace.Preserve);
        w.WriteEndElement();
        Wire(sink, "<r xml:lang=\"en\" xml:space=\"preserve\"><c xml:lang=\"fr\" xml:space=\"default\"/></r>",
            "E|r||", "A|lang|" + Xml + "|en", "A|space|" + Xml + "|preserve", "E|c||", "A|lang|" + Xml + "|fr", "A|space|" + Xml + "|default");
    }

    [Test]
    public void Actual_xelement_without_prefix_declaration_dispatches_namespaced_attribute()
    {
        var tree = new XElement("r", new XAttribute(XNamespace.Get("u") + "a", "<&"));
        tree.Attributes().Any(a => a.IsNamespaceDeclaration).ShouldBeFalse();
        var sink = new ArrayBufferWriter<byte>();
        using (var w = Create(sink)) tree.WriteTo(new CoreXmlFrameworkWriter(w));
        Wire(sink, "<r xmlns:p1=\"u\" p1:a=\"&lt;&amp;\"/>", "E|r||", "A|a|u|<&");
    }
    [TestCase("","xmlns","")]
    [TestCase("xmlns","p",Xmlns)]
    [TestCase("","a",Xmlns)]
    public void Explicit_declarations_remain_denied(string prefix, string local, string uri) =>
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString(prefix, local, uri, "v"); });

    [Test]
    public void Duplicate_expanded_names_reject_before_any_tag_bytes() => Reject(w =>
    {
        w.WriteStartElement("r");
        w.WriteAttributeString("", "a", "u", "1");
        w.WriteAttributeString("q", "a", "u", "2");
        w.WriteEndElement();
    });

    [Test]
    public void Generated_declarations_and_qnames_charge_budgets()
    {
        const string literal = "<r xmlns:p1=\"u\" p1:a=\"v\"/>";
        var sink = new ArrayBufferWriter<byte>();
        using (var w = Create(sink, attributes: 2, bytes: Encoding.UTF8.GetByteCount(literal), name: 8))
        { w.WriteStartElement("r"); w.WriteAttributeString("", "a", "u", "v"); w.WriteEndElement(); }
        Wire(sink, literal, "E|r||", "A|a|u|v");
        Action<CoreUtf8XmlWriter> write = w => { w.WriteStartElement("r"); w.WriteAttributeString("", "a", "u", "v"); w.WriteEndElement(); };
        Reject(write, attributes: 1);
        Reject(write, bytes: Encoding.UTF8.GetByteCount(literal) - 1);
        Reject(write, name: 3);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Old_modes_still_reject_prefixless_namespaced_attributes(bool namespaceAware)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = new CoreUtf8XmlWriter(sink, namespaceAware: namespaceAware);
        w.WriteStartElement("r");
        byte[] prefix = sink.WrittenSpan.ToArray(); // Namespace-free mode already emitted <r.
        TestRecord.Exception(() => w.WriteAttributeString("", "a", "u", "v")).ShouldNotBeNull();
        sink.WrittenSpan.ToArray().ShouldBe(prefix);
        w.WriteState.ShouldBe(CoreXmlWriteState.Error);
    }

    [Test]
    public void Reused_alias_uri_work_is_cumulative_and_rejected_child_emits_nothing()
    {
        string uri = new('u', 128);
        var sink = new ArrayBufferWriter<byte>();
        var w = Create(sink, bytes: 512);
        w.WriteStartElement("p", "r", uri);
        w.WriteString("");
        // Serialized bytes for the parent plus five tiny children fit below 512;
        // five supplied 128-character attribute URIs cannot fit the work budget.
        byte[] before = sink.WrittenSpan.ToArray();
        Exception? failure = null;
        for (int i = 0; i < 5; i++)
        {
            before = sink.WrittenSpan.ToArray();
            failure = TestRecord.Exception(() =>
            {
                w.WriteStartElement("c");
                w.WriteAttributeString("", "a", uri, "v");
                w.WriteEndElement();
            });
            if (failure is not null) break;
        }
        failure.ShouldBeOfType<InvalidOperationException>();
        sink.WrittenSpan.ToArray().ShouldBe(before);
        w.WriteState.ShouldBe(CoreXmlWriteState.Error);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.Flush());
        w.Close(); w.Close();
        sink.WrittenSpan.ToArray().ShouldBe(before);
    }

    private static CoreUtf8XmlWriter Create(ArrayBufferWriter<byte> sink, int attributes = 64, int bytes = 1048576, int name = 256) =>
        new(sink, maxAttributes: attributes, maxDocumentBytes: bytes, maxNameLength: name, namespaceAware: true, autoAttributePrefixes: true);

    private static void Reject(Action<CoreUtf8XmlWriter> action, int attributes = 64, int bytes = 1048576, int name = 256)
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = Create(sink, attributes, bytes, name);
        var error = TestRecord.Exception(() => action(w));
        (error is ArgumentException or InvalidOperationException or NotSupportedException or FormatException or XmlProcessingException).ShouldBeTrue(error?.ToString());
        w.WriteState.ShouldBe(CoreXmlWriteState.Error);
        sink.WrittenSpan.ToArray().ShouldBeEmpty();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.Flush());
        w.Close(); w.Close();
        sink.WrittenSpan.ToArray().ShouldBeEmpty();
    }

    private static void Wire(ArrayBufferWriter<byte> sink, string literal, params string[] expected)
    {
        byte[] bytes = sink.WrittenSpan.ToArray();
        bytes.ShouldBe(Encoding.UTF8.GetBytes(literal));
        using var reader = new StandardXmlReader(new StringReader(Encoding.UTF8.GetString(bytes)), bufferSize: 1, historicalExperimentalSemantics: true);
        var trace = new List<string>();
        while (reader.Read())
        {
            if (reader.NodeType != CoreXmlNodeType.Element) continue;
            trace.Add($"E|{reader.LocalName}|{reader.NamespaceURI}|");
            while (reader.MoveToNextAttribute())
                if (!string.Equals(reader.NamespaceURI, Xmlns, StringComparison.Ordinal)) trace.Add($"A|{reader.LocalName}|{reader.NamespaceURI}|{reader.Value}");
            reader.MoveToElement();
        }
        NUnit.Framework.Assert.That(trace, Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        for (int split = 0; split <= bytes.Length; split++)
        {
            var tokens = PullTokenTestHelper.ReadSplit(bytes, split);
            NUnit.Framework.Assert.That(tokens.Where(t => t.Kind is PullTokenKind.StartElement or PullTokenKind.Attribute)
                .Select(t => $"{(t.Kind == PullTokenKind.StartElement ? "E" : "A")}|{t.Name[(t.Name.IndexOf(':') + 1)..]}|{t.NamespaceUri}|{t.Value}"), Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
    }
}
