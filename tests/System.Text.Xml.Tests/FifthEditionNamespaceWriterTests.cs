using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Internal.Writer;
using System.Xml;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;

namespace SystemTextXml.Tests;

public sealed class FifthEditionNamespaceWriterTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";

    [Theory]
    [InlineData("\u037F", "\u200C")]
    [InlineData("\U00010000", "\U000EFFFF")]
    public void First_use_declares_fifth_edition_prefixes_and_names(string prefix, string local)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = new FifthEditionXmlWriter(sink, namespaceAware: true);
        w.WriteStartElement(prefix, local, "urn:e&x");
        w.WriteAttributeString("a", local, "urn:a", "é😀<&\"\r\n\t");
        w.WriteAttributeString("xml", "lang", Xml, "en");
        w.WriteString("value<&>");
        w.WriteEndElement(); w.Flush();
        AssertWire(sink, $"<{prefix}:{local} xmlns:{prefix}=\"urn:e&amp;x\" xmlns:a=\"urn:a\" a:{local}=\"é😀&lt;&amp;&quot;&#xD;&#xA;&#x9;\" xml:lang=\"en\">value&lt;&amp;&gt;</{prefix}:{local}>",
            $"E|{local}|urn:e&x|", $"A|{local}|urn:a|é😀<&\"\r\n\t", "A|lang|" + Xml + "|en", "T|||value<&>");
    }

    [Fact]
    public void Default_namespace_reset_and_restore_do_not_namespace_plain_attributes()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = new FifthEditionXmlWriter(sink, namespaceAware: true);
        w.WriteStartElement("", "r", "urn:d");
        Assert.Equal("", w.LookupPrefix("urn:d"));
        w.WriteAttributeString("a", "v");
        w.WriteStartElement("", "c", "");
        Assert.Equal("", w.LookupPrefix(""));
        w.WriteStartElement("", "d", "urn:inner"); w.WriteEndElement();
        w.WriteEndElement();
        Assert.Equal("", w.LookupPrefix("urn:d"));
        Assert.Null(w.LookupPrefix("urn:inner"));
        w.WriteStartElement("", "s", "urn:d"); w.WriteEndElement();
        w.WriteEndElement(); w.Flush();
        AssertWire(sink, "<r xmlns=\"urn:d\" a=\"v\"><c xmlns=\"\"><d xmlns=\"urn:inner\"/></c><s/></r>",
            "E|r|urn:d|", "A|a||v", "E|c||", "E|d|urn:inner|", "E|s|urn:d|");
    }

    [Fact]
    public void Inherited_bindings_child_shadow_and_alias_lookup_restore_on_pop()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = new FifthEditionXmlWriter(sink, namespaceAware: true);
        Assert.Equal("xml", w.LookupPrefix(Xml));
        Assert.Equal("", w.LookupPrefix(""));
        Assert.Null(w.LookupPrefix("urn:missing"));
        w.WriteStartElement("p", "r", "urn:outer");
        w.WriteAttributeString("q", "a", "urn:outer", "one");
        Assert.Contains(w.LookupPrefix("urn:outer"), new[] { "p", "q" }, StringComparer.Ordinal);
        w.WriteStartElement("p", "c", "urn:inner");
        Assert.Equal("p", w.LookupPrefix("urn:inner"));
        Assert.Equal("q", w.LookupPrefix("urn:outer"));
        w.WriteAttributeString("q", "a", "urn:outer", "two");
        w.WriteEndElement();
        Assert.Null(w.LookupPrefix("urn:inner"));
        Assert.Contains(w.LookupPrefix("urn:outer"), new[] { "p", "q" }, StringComparer.Ordinal);
        w.WriteStartElement("p", "s", "urn:outer"); w.WriteEndElement();
        w.WriteEndElement(); w.Flush();
        AssertWire(sink, "<p:r xmlns:p=\"urn:outer\" xmlns:q=\"urn:outer\" q:a=\"one\"><p:c xmlns:p=\"urn:inner\" q:a=\"two\"/><p:s/></p:r>",
            "E|r|urn:outer|", "A|a|urn:outer|one", "E|c|urn:inner|", "A|a|urn:outer|two", "E|s|urn:outer|");
    }

    [Theory]
    [InlineData("p", "")]
    [InlineData("xml", "urn:wrong")]
    [InlineData("p", Xml)]
    [InlineData("", Xml)]
    [InlineData("xmlns", "urn:n")]
    [InlineData("p", Xmlns)]
    public void Reserved_or_unbound_element_mappings_are_terminal(string prefix, string uri) =>
        Reject(w => w.WriteStartElement(prefix, "r", uri));

    [Fact]
    public void Attribute_conflicts_and_explicit_declarations_are_terminal()
    {
        Reject(w => { w.WriteStartElement("p", "r", "urn:one"); w.WriteAttributeString("p", "a", "urn:two", "v"); });
        // An inherited mapping used by this element is locked even without a new declaration.
        Reject(w => { w.WriteStartElement("p", "r", "urn:one"); w.WriteStartElement("p", "c", "urn:one"); w.WriteAttributeString("p", "a", "urn:two", "v"); }, priorWire: "<p:r xmlns:p=\"urn:one\">");
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("p", "a", "urn:one", "1"); w.WriteAttributeString("p", "b", "urn:two", "2"); });
        // Expanded-name aliases collide when Core commits the complete start tag.
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("p", "a", "urn:same", "1"); w.WriteAttributeString("q", "a", "urn:same", "2"); w.WriteEndElement(); });
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("xmlns", "urn:d"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("xmlns", "p", Xmlns, "urn:p"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("", "a", "urn:a", "v"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("p", "a", "", "v"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("xml", "lang", "urn:wrong", "en"); });
    }

    [Fact]
    public void Same_local_attributes_in_distinct_uris_are_accepted()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = new FifthEditionXmlWriter(sink, namespaceAware: true);
        w.WriteStartElement("r");
        w.WriteAttributeString("p", "a", "urn:p", "1");
        w.WriteAttributeString("q", "a", "urn:q", "2");
        w.WriteAttributeString("a", "3"); w.WriteEndElement(); w.Flush();
        AssertWire(sink, "<r xmlns:p=\"urn:p\" p:a=\"1\" xmlns:q=\"urn:q\" q:a=\"2\" a=\"3\"/>",
            "E|r||", "A|a|urn:p|1", "A|a|urn:q|2", "A|a||3");
    }

    [Fact]
    public void Attributes_keep_call_order_with_declarations_at_first_use()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = new FifthEditionXmlWriter(sink, namespaceAware: true);
        w.WriteStartElement("r");
        w.WriteAttributeString("first", "0");
        w.WriteAttributeString("p", "a", "urn:p", "1");
        w.WriteAttributeString("q", "b", "urn:q", "2");
        w.WriteAttributeString("p", "c", "urn:p", "3");
        Assert.Empty(sink.WrittenSpan.ToArray()); // Core still owns the uncommitted tag.
        w.WriteEndElement();
        AssertWire(sink, "<r first=\"0\" xmlns:p=\"urn:p\" p:a=\"1\" xmlns:q=\"urn:q\" q:b=\"2\" p:c=\"3\"/>",
            "E|r||", "A|first||0", "A|a|urn:p|1", "A|b|urn:q|2", "A|c|urn:p|3");
    }

    [Fact]
    public void Generated_declarations_count_toward_attribute_and_document_quotas()
    {
        const string literal = "<p:r xmlns:p=\"u\"/>";
        var sink = new ArrayBufferWriter<byte>();
        using (var w = new FifthEditionXmlWriter(sink, maxAttributes: 1, maxDocumentBytes: Encoding.UTF8.GetByteCount(literal), namespaceAware: true))
        { w.WriteStartElement("p", "r", "u"); w.WriteEndElement(); w.Flush(); }
        Assert.Equal(Encoding.UTF8.GetBytes(literal), sink.WrittenSpan.ToArray());
        Reject(w => { w.WriteStartElement("p", "r", "u"); w.WriteAttributeString("a", "v"); w.WriteEndElement(); w.Flush(); }, attributes: 1);
        Reject(w => { w.WriteStartElement("p", "r", "u"); w.WriteEndElement(); w.Flush(); }, bytes: Encoding.UTF8.GetByteCount(literal) - 1);
        Reject(w => { w.WriteStartElement("p", "r", "u"); w.WriteStartElement("c"); }, depth: 1);
        Reject(w => w.WriteStartElement("long", "r", "u"), name: 3);
        Reject(w => w.WriteStartElement("p", "long", "u"), name: 3);
    }

    [Fact]
    public void Child_generated_declaration_quota_failure_preserves_only_completed_parent_bytes()
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new FifthEditionXmlWriter(sink, maxAttributes: 1, namespaceAware: true);
        w.WriteStartElement("p", "r", "urn:parent");
        w.WriteString(""); // Commit the parent before staging the rejected child.
        byte[] before = sink.WrittenSpan.ToArray();
        Assert.Equal("<p:r xmlns:p=\"urn:parent\">"u8.ToArray(), before);
        w.WriteStartElement("q", "c", "urn:child"); // Generated xmlns:q uses the one slot.
        var error = Xunit.Record.Exception(() =>
        {
            w.WriteStartAttribute("a"); w.WriteString("staged"); w.WriteEndAttribute();
            w.WriteEndElement(); w.Flush();
        });
        Assert.True(error is ArgumentException or InvalidOperationException);
        Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
        Assert.Equal(before, sink.WrittenSpan.ToArray());
        Assert.Throws<InvalidOperationException>(() => w.WriteEndAttribute());
        w.Close(); w.Close();
        Assert.Equal(CoreXmlWriteState.Closed, w.WriteState);
        Assert.Equal(before, sink.WrittenSpan.ToArray());
    }

    [Theory]
    [InlineData(512, false)] // Four inherited uses exactly consume the work budget.
    [InlineData(511, true)] // The fourth use exceeds it by one character.
    [InlineData(512, true)] // The fifth use proves it is cumulative across siblings.
    public void Inherited_attribute_uri_hash_work_is_capped_even_for_identical_references(int budget, bool reject)
    {
        string uri = new string('u', 128);
        var sink = new ArrayBufferWriter<byte>();
        var w = new FifthEditionXmlWriter(sink, maxDocumentBytes: budget, namespaceAware: true);
        w.WriteStartElement("p", "r", uri);
        int accepted = budget / uri.Length;
        for (int i = 0; i < accepted; i++)
        {
            w.WriteStartElement("c");
            w.WriteAttributeString("p", "a", uri, "v"); // The very same string, no comparison charge.
            w.WriteEndElement();
        }
        string prior = "<p:r xmlns:p=\"" + uri + "\">" + string.Concat(Enumerable.Repeat("<c p:a=\"v\"/>", accepted));
        Assert.Equal(Encoding.UTF8.GetBytes(prior), sink.WrittenSpan.ToArray());
        Assert.True(Encoding.UTF8.GetByteCount(prior + "<c p:a=\"v\"/></p:r>") < budget);
        if (reject)
        {
            w.WriteStartElement("c");
            var error = Assert.Throws<InvalidOperationException>(() => w.WriteStartAttribute("p", "a", uri));
            Assert.Equal("Namespace work quota exceeded.", error.Message);
            Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
            Assert.Equal(Encoding.UTF8.GetBytes(prior), sink.WrittenSpan.ToArray());
            Assert.Throws<InvalidOperationException>(() => w.Flush());
            w.Close(); w.Close();
            Assert.Equal(CoreXmlWriteState.Closed, w.WriteState);
            Assert.Equal(Encoding.UTF8.GetBytes(prior), sink.WrittenSpan.ToArray());
        }
        else
        {
            w.WriteEndElement(); w.Flush(); w.Close();
            Assert.Equal(Encoding.UTF8.GetBytes(prior + "</p:r>"), sink.WrittenSpan.ToArray());
        }
    }

    [Fact]
    public void Namespace_free_default_and_explicit_false_keep_old_wire_and_rejections()
    {
        foreach (bool explicitFalse in new[] { false, true })
        {
            var sink = new ArrayBufferWriter<byte>();
            using var w = explicitFalse ? new FifthEditionXmlWriter(sink, namespaceAware: false) : new FifthEditionXmlWriter(sink);
            w.WriteStartElement("r"); w.WriteAttributeString("a", "<&"); w.WriteEndElement(); w.Flush();
            Assert.Equal("<r a=\"&lt;&amp;\"/>"u8.ToArray(), sink.WrittenSpan.ToArray());
            var rejectedSink = new ArrayBufferWriter<byte>();
            var rejected = explicitFalse ? new FifthEditionXmlWriter(rejectedSink, namespaceAware: false) : new FifthEditionXmlWriter(rejectedSink);
            Assert.Throws<NotSupportedException>(() => rejected.WriteStartElement("p", "r", "u"));
            Assert.Equal(CoreXmlWriteState.Error, rejected.WriteState); rejected.Close();
        }
    }

    private static void Reject(Action<FifthEditionXmlWriter> action, int attributes = 64, int bytes = 1048576, int depth = 64, int name = 256, string priorWire = "")
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new FifthEditionXmlWriter(sink, maxDepth: depth, maxNameLength: name, maxAttributes: attributes, maxDocumentBytes: bytes, namespaceAware: true);
        var error = Xunit.Record.Exception(() => action(w));
        Assert.True(error is ArgumentException or InvalidOperationException or NotSupportedException or FormatException,
            $"Expected contract rejection, got {error?.GetType().Name ?? "no exception"}");
        // Start tags, including generated declarations, must validate before any current-tag bytes.
        Assert.Equal(Encoding.UTF8.GetBytes(priorWire), sink.WrittenSpan.ToArray());
        Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
        Assert.Throws<InvalidOperationException>(() => w.WriteString("late"));
        Assert.Throws<InvalidOperationException>(() => w.Flush());
        w.Close(); w.Close();
        Assert.Equal(CoreXmlWriteState.Closed, w.WriteState);
        Assert.Equal(Encoding.UTF8.GetBytes(priorWire), sink.WrittenSpan.ToArray());
    }

    private static void AssertWire(ArrayBufferWriter<byte> sink, string literal, params string[] expected)
    {
        byte[] bytes = sink.WrittenSpan.ToArray();
        Assert.Equal(Encoding.UTF8.GetBytes(literal), bytes);
        using var reader = new CandidateXmlReader(new StringReader(Encoding.UTF8.GetString(bytes)), bufferSize: 1, historicalExperimentalSemantics: true);
        var trace = new List<string>();
        while (reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.Text) trace.Add("T|||" + reader.Value);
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
            Assert.Equal(expected, tokens.Where(t => t.Kind is R.TokenKind.StartElement or R.TokenKind.Attribute or R.TokenKind.Text)
                .Select(t => $"{(t.Kind == R.TokenKind.StartElement ? "E" : t.Kind == R.TokenKind.Attribute ? "A" : "T")}|{t.Name[(t.Name.IndexOf(':') + 1)..]}|{t.NamespaceUri}|{t.Value}"), StringComparer.Ordinal);
        }
    }
}
