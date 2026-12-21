using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Internal.Writer;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class FifthEditionWriterCopyTests
{
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    private const string Xml = "http://www.w3.org/XML/1998/namespace";

    [Theory]
    [InlineData("\u037F", "\u200C")]
    [InlineData("\U00010000", "\U000EFFFF")]
    public void Real_WriteNode_copies_original_attributed_names_and_restores_sibling_scopes(string p, string a)
    {
        string source = $"<{p}:root xmlns:{p}=\"urn:p\" xmlns:{a}=\"urn:a\" xmlns:unused=\"urn:unused\" xmlns=\"urn:d\" {a}:id=\"é&amp;&quot;&#xD;&#xA;&#x9;\" plain=\"v\"><child xmlns=\"\" {p}:id=\"1\"><{p}:inner xmlns:{p}=\"urn:inner\" {p}:id=\"2\"/></child><sibling {p}:id=\"3\">text&lt;&amp;</sibling></{p}:root>";
        var sink = new ArrayBufferWriter<byte>();
        // No DOM reconstruction or manual event replay: owned WriteNode consumes the original XML.
        using (var reader = new StandardXmlReader(new StringReader(source), bufferSize: 1, historicalExperimentalSemantics: true))
        using (CoreXmlWriter writer = New(sink))
        {
            Assert.True(reader.Read());
            writer.WriteNode(reader, false);
            Assert.True(reader.EOF);
        }
        string output = Encoding.UTF8.GetString(sink.WrittenSpan);
        Assert.Equal(Trace(source, spelling: true), Trace(output, spelling: true));
        Assert.Contains($"xmlns:{a}=\"urn:a\"", output);
        Assert.Contains("xmlns:unused=\"urn:unused\"", output);
        Assert.Contains("xmlns=\"\"", output);
        Assert.Equal(1, Count(output, $"xmlns:{p}=\"urn:p\""));
        Assert.Contains($"{a}:id=\"é&amp;&quot;&#xD;&#xA;&#x9;\"", output);
    }

    [Fact]
    public void Copy_has_known_literal_wire_with_unused_alias_and_coalesced_element_binding()
    {
        const string source = "<p:r xmlns:p=\"u\" xmlns:q=\"unused\" p:a=\"&amp;\"><c xmlns=\"d\"><n xmlns=\"\"/></c><p:s/></p:r>";
        var sink = new ArrayBufferWriter<byte>();
        using (var reader = new StandardXmlReader(new StringReader(source), bufferSize: 1, historicalExperimentalSemantics: true))
        using (CoreXmlWriter writer = New(sink))
        {
            Assert.True(reader.Read());
            writer.WriteNode(reader, false);
        }
        Assert.Equal(Encoding.UTF8.GetBytes(source), sink.WrittenSpan.ToArray());
        Assert.Equal(Trace(source, true), Trace(Encoding.UTF8.GetString(sink.WrittenSpan), true));
    }

    [Theory]
    [InlineData(true, "<p:item xmlns:p=\"urn:p\" xmlns:q=\"urn:q\" kind=\"q:T\" flag=\"on\"/>")]
    [InlineData(false, "<p:item xmlns:p=\"urn:p\" xmlns:q=\"urn:q\" kind=\"q:T\"/>")]
    public void Copy_consumes_one_subtree_and_honors_default_attribute_selection(bool defaults, string expected)
    {
        const string source = "<!DOCTYPE r [<!ATTLIST p:item flag CDATA 'on'>]><r xmlns:p='urn:p'><p:item xmlns:q='urn:q' kind='q:T'/><next/></r>";
        using var reader = new StandardXmlReader(new StringReader(source), allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(reader.ReadToFollowing("item", "urn:p"));
        var sink = new ArrayBufferWriter<byte>();
        using (var writer = New(sink)) writer.WriteNode(reader, defaults);
        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        Assert.Equal("next", reader.LocalName);
        Assert.Equal(Encoding.UTF8.GetBytes(expected), sink.WrittenSpan.ToArray());
    }

    [Fact]
    public void Explicit_alias_fragments_are_visible_and_attribute_auto_binding_coalesces()
    {
        var sink = new ArrayBufferWriter<byte>();
        using (var w = New(sink))
        {
            w.WriteStartElement("r");
            w.WriteAttributeString("p", "a", "u", "v");
            Declare(w, "p", "u");
            w.WriteStartAttribute("xmlns", "unused", Xmlns);
            w.WriteString("urn:"); w.WriteChars(new[] { 'x', '&', 'y' }, 0, 3);
            w.WriteEndAttribute();
            Assert.Equal("unused", w.LookupPrefix("urn:x&y"));
            w.WriteStartElement("p", "c", "u"); w.WriteEndElement();
            w.WriteEndElement();
        }
        const string literal = "<r xmlns:p=\"u\" p:a=\"v\" xmlns:unused=\"urn:x&amp;y\"><p:c/></r>";
        Assert.Equal(Encoding.UTF8.GetBytes(literal), sink.WrittenSpan.ToArray());
        Assert.Equal(Trace(literal, true), Trace(Encoding.UTF8.GetString(sink.WrittenSpan), true));
    }

    [Fact]
    public void Expanded_name_equivalence_is_not_exact_prefix_or_declaration_spelling()
    {
        const string left = "<p:r xmlns:p=\"u\" xmlns:unused=\"x\" p:a=\"v\"/>";
        const string right = "<q:r xmlns:q=\"u\" q:a=\"v\"/>";
        Assert.Equal(Trace(left, false), Trace(right, false));
        Assert.False(Trace(left, true).SequenceEqual(Trace(right, true)));
        Assert.NotEqual(left, right, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("p", "u")]
    [InlineData("p", "other")]
    [InlineData("", "")]
    public void Two_explicit_declarations_of_one_prefix_reject_even_when_values_match(string prefix, string second)
    {
        Reject(w => { w.WriteStartElement("r"); Declare(w, prefix, prefix.Length == 0 ? "" : "u"); Declare(w, prefix, second); });
    }

    [Theory]
    [InlineData("p", "u", "other")]
    [InlineData("", "u", "other")]
    [InlineData("", "", "u")]
    public void Explicit_declaration_cannot_contradict_element_use(string prefix, string uri, string declared) =>
        Reject(w => { w.WriteStartElement(prefix, "r", uri); Declare(w, prefix, declared); });

    [Theory]
    [InlineData("p", "")]
    [InlineData("xml", "wrong")]
    [InlineData("xmlns", "u")]
    [InlineData("p", Xml)]
    [InlineData("", Xml)]
    [InlineData("p", Xmlns)]
    [InlineData("", Xmlns)]
    public void Reserved_and_empty_named_declarations_reject(string prefix, string uri) =>
        Reject(w => { w.WriteStartElement("r"); Declare(w, prefix, uri); });

    [Fact]
    public void Attribute_binding_conflicts_and_declaration_shape_misuse_reject()
    {
        Reject(w => { w.WriteStartElement("r"); Declare(w, "p", "u"); w.WriteAttributeString("p", "a", "other", "v"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("p", "a", "u", "v"); Declare(w, "p", "other"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("xmlns", "p", "wrong", "u"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("q", "p", Xmlns, "u"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("", "a", "u", "v"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteStartAttribute("a"); Declare(w, "p", "u"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteString("text"); Declare(w, "p", "u"); }, prior: "<r>text");
        Reject(w => { w.WriteStartElement("r"); w.WriteRaw("xmlns:p=\"u\""); });
    }

    [Fact]
    public void Explicit_unused_and_coalesced_declarations_consume_serialized_count_and_byte_budgets()
    {
        const string literal = "<p:r xmlns:p=\"u\" xmlns:q=\"é&amp;\"/>";
        int bytes = Encoding.UTF8.GetByteCount(literal);
        void Write(CoreUtf8XmlWriter w)
        {
            w.WriteStartElement("p", "r", "u");
            Declare(w, "p", "u"); // Coalesces with auto binding: one serialized slot, not two.
            Declare(w, "q", "é&");
            w.WriteEndElement();
        }
        var sink = new ArrayBufferWriter<byte>();
        using (var w = New(sink, attributes: 2, bytes: bytes)) Write(w);
        Assert.Equal(Encoding.UTF8.GetBytes(literal), sink.WrittenSpan.ToArray());
        Reject(Write, attributes: 1);
        Reject(Write, bytes: bytes - 1);
    }

    [Fact]
    public void Failed_child_declaration_preserves_completed_parent_without_invalid_tag_bytes()
    {
        Reject(w =>
        {
            w.WriteStartElement("r"); w.WriteString("");
            w.WriteStartElement("p", "c", "u"); Declare(w, "p", "other");
        }, prior: "<r>");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Older_modes_keep_declaration_rejection_and_wire(bool namespaceAware)
    {
        var sink = new ArrayBufferWriter<byte>();
        using (var w = new CoreUtf8XmlWriter(sink, namespaceAware: namespaceAware))
        { w.WriteStartElement("r"); w.WriteAttributeString("a", "<&"); w.WriteEndElement(); }
        Assert.Equal("<r a=\"&lt;&amp;\"/>"u8.ToArray(), sink.WrittenSpan.ToArray());
        sink = new ArrayBufferWriter<byte>();
        using var rejected = new CoreUtf8XmlWriter(sink, namespaceAware: namespaceAware, explicitNamespaceDeclarations: false);
        rejected.WriteStartElement("r");
        Assert.NotNull(Xunit.Record.Exception(() => Declare(rejected, "p", "u")));
        Assert.Equal(CoreXmlWriteState.Error, rejected.WriteState);
        Assert.Equal(namespaceAware ? Array.Empty<byte>() : "<r"u8.ToArray(), sink.WrittenSpan.ToArray());
    }

    private static CoreUtf8XmlWriter New(ArrayBufferWriter<byte> sink, int attributes = 64, int bytes = 1048576) =>
        new(sink, maxAttributes: attributes, maxDocumentBytes: bytes, namespaceAware: true, explicitNamespaceDeclarations: true);

    private static void Declare(CoreXmlWriter w, string prefix, string uri) =>
        w.WriteAttributeString(prefix.Length == 0 ? "" : "xmlns", prefix.Length == 0 ? "xmlns" : prefix, Xmlns, uri);

    private static void Reject(Action<CoreUtf8XmlWriter> action, int attributes = 64, int bytes = 1048576, string prior = "")
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = New(sink, attributes, bytes);
        var error = Xunit.Record.Exception(() => { action(w); w.Flush(); });
        Assert.True(error is ArgumentException or InvalidOperationException or NotSupportedException or FormatException or XmlProcessingException,
            $"Expected rejection, got {error?.GetType().Name ?? "no exception"}");
        Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
        Assert.Equal(Encoding.UTF8.GetBytes(prior), sink.WrittenSpan.ToArray());
        Assert.Throws<InvalidOperationException>(() => w.Flush());
        w.Close(); w.Close();
        Assert.Equal(CoreXmlWriteState.Closed, w.WriteState);
        Assert.Equal(Encoding.UTF8.GetBytes(prior), sink.WrittenSpan.ToArray());
    }

    private static string[] Trace(string xml, bool spelling)
    {
        using var r = new StandardXmlReader(new StringReader(xml), bufferSize: 1, historicalExperimentalSemantics: true);
        var result = new List<string>();
        while (r.Read())
        {
            if (r.NodeType == CoreXmlNodeType.Text) result.Add("T|" + r.Value);
            if (r.NodeType != CoreXmlNodeType.Element) continue;
            result.Add($"E|{(spelling ? r.Name : r.LocalName)}|{r.NamespaceURI}");
            var attributes = new List<string>();
            while (r.MoveToNextAttribute())
                if (spelling || !string.Equals(r.NamespaceURI, Xmlns, StringComparison.Ordinal))
                    attributes.Add($"A|{(spelling ? r.Name : r.LocalName)}|{r.NamespaceURI}|{r.Value}");
            result.AddRange(attributes.OrderBy(x => x, StringComparer.Ordinal));
            r.MoveToElement();
        }
        return result.ToArray();
    }

    private static int Count(string text, string token) => (text.Length - text.Replace(token, "", StringComparison.Ordinal).Length) / token.Length;
}
