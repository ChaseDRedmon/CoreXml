using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Internal.Writer;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;

namespace SystemTextXml.Tests;

public sealed class FifthEditionGeneratedPrefixTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";

    [Fact]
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

    [Fact]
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
        Assert.Equal("p1", w.LookupPrefix("outer"));
        Assert.Null(w.LookupPrefix("inner"));
        w.WriteStartElement("s");
        w.WriteAttributeString("", "a", "outer", "3");
        w.WriteEndElement(); w.WriteEndElement();
        Wire(sink, "<p1:r xmlns:p1=\"outer\" xmlns:p2=\"other\" p2:a=\"0\"><c xmlns:p3=\"new\" p3:a=\"1\"/><p1:shadow xmlns:p1=\"inner\" p1:a=\"2\"/><s p1:a=\"3\"/></p1:r>",
            "E|r|outer|", "A|a|other|0", "E|c||", "A|a|new|1", "E|shadow|inner|", "A|a|inner|2", "E|s||", "A|a|outer|3");
    }

    [Fact]
    public void Implicit_xml_prefix_sets_and_restores_context()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = Create(sink);
        w.WriteStartElement("r");
        w.WriteAttributeString("", "lang", Xml, "en");
        w.WriteAttributeString("", "space", Xml, "preserve");
        Assert.Equal("en", w.XmlLang); Assert.Equal(CoreXmlSpace.Preserve, w.XmlSpace);
        w.WriteStartElement("c");
        w.WriteAttributeString("", "lang", Xml, "fr");
        w.WriteAttributeString("", "space", Xml, "default");
        Assert.Equal("fr", w.XmlLang); Assert.Equal(CoreXmlSpace.Default, w.XmlSpace);
        w.WriteEndElement();
        Assert.Equal("en", w.XmlLang); Assert.Equal(CoreXmlSpace.Preserve, w.XmlSpace);
        w.WriteEndElement();
        Wire(sink, "<r xml:lang=\"en\" xml:space=\"preserve\"><c xml:lang=\"fr\" xml:space=\"default\"/></r>",
            "E|r||", "A|lang|" + Xml + "|en", "A|space|" + Xml + "|preserve", "E|c||", "A|lang|" + Xml + "|fr", "A|space|" + Xml + "|default");
    }

    [Fact]
    public void Actual_xelement_without_prefix_declaration_dispatches_namespaced_attribute()
    {
        var tree = new XElement("r", new XAttribute(XNamespace.Get("u") + "a", "<&"));
        Assert.DoesNotContain(tree.Attributes(), a => a.IsNamespaceDeclaration);
        var sink = new ArrayBufferWriter<byte>();
        using (var w = Create(sink)) tree.WriteTo(new CoreXmlFrameworkWriter(w));
        Wire(sink, "<r xmlns:p1=\"u\" p1:a=\"&lt;&amp;\"/>", "E|r||", "A|a|u|<&");
    }

    [Theory]
    [InlineData("", "xmlns", "")]
    [InlineData("xmlns", "p", Xmlns)]
    [InlineData("", "a", Xmlns)]
    public void Explicit_declarations_remain_denied(string prefix, string local, string uri) =>
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString(prefix, local, uri, "v"); });

    [Fact]
    public void Duplicate_expanded_names_reject_before_any_tag_bytes() => Reject(w =>
    {
        w.WriteStartElement("r");
        w.WriteAttributeString("", "a", "u", "1");
        w.WriteAttributeString("q", "a", "u", "2");
        w.WriteEndElement();
    });

    [Fact]
    public void Generated_declarations_and_qnames_charge_budgets()
    {
        const string literal = "<r xmlns:p1=\"u\" p1:a=\"v\"/>";
        var sink = new ArrayBufferWriter<byte>();
        using (var w = Create(sink, attributes: 2, bytes: Encoding.UTF8.GetByteCount(literal), name: 8))
        { w.WriteStartElement("r"); w.WriteAttributeString("", "a", "u", "v"); w.WriteEndElement(); }
        Wire(sink, literal, "E|r||", "A|a|u|v");
        Action<FifthEditionXmlWriter> write = w => { w.WriteStartElement("r"); w.WriteAttributeString("", "a", "u", "v"); w.WriteEndElement(); };
        Reject(write, attributes: 1);
        Reject(write, bytes: Encoding.UTF8.GetByteCount(literal) - 1);
        Reject(write, name: 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Old_modes_still_reject_prefixless_namespaced_attributes(bool namespaceAware)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = new FifthEditionXmlWriter(sink, namespaceAware: namespaceAware);
        w.WriteStartElement("r");
        byte[] prefix = sink.WrittenSpan.ToArray(); // Namespace-free mode already emitted <r.
        Assert.NotNull(Xunit.Record.Exception(() => w.WriteAttributeString("", "a", "u", "v")));
        Assert.Equal(prefix, sink.WrittenSpan.ToArray());
        Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
    }

    [Fact]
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
            failure = Xunit.Record.Exception(() =>
            {
                w.WriteStartElement("c");
                w.WriteAttributeString("", "a", uri, "v");
                w.WriteEndElement();
            });
            if (failure is not null) break;
        }
        Assert.IsType<InvalidOperationException>(failure);
        Assert.Equal(before, sink.WrittenSpan.ToArray());
        Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
        Assert.Throws<InvalidOperationException>(() => w.Flush());
        w.Close(); w.Close();
        Assert.Equal(before, sink.WrittenSpan.ToArray());
    }

    private static FifthEditionXmlWriter Create(ArrayBufferWriter<byte> sink, int attributes = 64, int bytes = 1048576, int name = 256) =>
        new(sink, maxAttributes: attributes, maxDocumentBytes: bytes, maxNameLength: name, namespaceAware: true, autoAttributePrefixes: true);

    private static void Reject(Action<FifthEditionXmlWriter> action, int attributes = 64, int bytes = 1048576, int name = 256)
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = Create(sink, attributes, bytes, name);
        var error = Xunit.Record.Exception(() => action(w));
        Assert.True(error is ArgumentException or InvalidOperationException or NotSupportedException or FormatException, error?.ToString());
        Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
        Assert.Empty(sink.WrittenSpan.ToArray());
        Assert.Throws<InvalidOperationException>(() => w.Flush());
        w.Close(); w.Close();
        Assert.Empty(sink.WrittenSpan.ToArray());
    }

    private static void Wire(ArrayBufferWriter<byte> sink, string literal, params string[] expected)
    {
        byte[] bytes = sink.WrittenSpan.ToArray();
        Assert.Equal(Encoding.UTF8.GetBytes(literal), bytes);
        using var reader = new CandidateXmlReader(new StringReader(Encoding.UTF8.GetString(bytes)), bufferSize: 1, historicalExperimentalSemantics: true);
        var trace = new List<string>();
        while (reader.Read())
        {
            if (reader.NodeType != CoreXmlNodeType.Element) continue;
            trace.Add($"E|{reader.LocalName}|{reader.NamespaceURI}|");
            while (reader.MoveToNextAttribute())
                if (!string.Equals(reader.NamespaceURI, Xmlns, StringComparison.Ordinal)) trace.Add($"A|{reader.LocalName}|{reader.NamespaceURI}|{reader.Value}");
            reader.MoveToElement();
        }
        Assert.Equal(expected, trace, StringComparer.Ordinal);
        for (int split = 0; split <= bytes.Length; split++)
        {
            var r = new R(namespaceAware: true);
            var tokens = r.Feed(bytes.AsSpan(0, split), false, out int first).ToList();
            tokens.AddRange(r.Feed(bytes.AsSpan(split), true, out int second));
            Assert.Equal(split, first); Assert.Equal(bytes.Length - split, second);
            Assert.Equal(expected, tokens.Where(t => t.Kind is R.TokenKind.StartElement or R.TokenKind.Attribute)
                .Select(t => $"{(t.Kind == R.TokenKind.StartElement ? "E" : "A")}|{t.Name[(t.Name.IndexOf(':') + 1)..]}|{t.NamespaceUri}|{t.Value}"), StringComparer.Ordinal);
        }
    }
}
