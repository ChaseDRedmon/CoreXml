using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Internal.Writer;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

// Acceptance tests for the opt-in contract; deliberately independent of implementation helpers.
public sealed class FifthEditionQualifiedNameContentTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";

    [Fact]
    public void Inherited_binding_shadow_and_restoration_have_typed_native_readback()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = Create(sink);
        w.WriteStartElement("p", "r", "urn:outer");
        w.WriteStartElement("a"); w.WriteQualifiedName("First", "urn:outer"); w.WriteEndElement();
        w.WriteStartElement("p", "b", "urn:inner"); w.WriteQualifiedName("Second", "urn:inner"); w.WriteEndElement();
        w.WriteStartElement("c"); w.WriteQualifiedName("Third", "urn:outer"); w.WriteEndElement();
        w.WriteEndElement(); w.Flush();
        Wire(sink, "<p:r xmlns:p=\"urn:outer\"><a>p:First</a><p:b xmlns:p=\"urn:inner\">p:Second</p:b><c>p:Third</c></p:r>");
        TypedReadback(sink, new("First", "urn:outer"), new("Second", "urn:inner"), new("Third", "urn:outer"));
    }

    [Fact]
    public void Default_empty_reset_and_builtin_xml_are_qname_namespaces()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = Create(sink);
        w.WriteStartElement("", "r", "urn:d");
        w.WriteStartElement("", "a", "urn:d"); w.WriteQualifiedName("Default", "urn:d"); w.WriteEndElement();
        w.WriteStartElement("", "b", ""); w.WriteQualifiedName("Empty", null); w.WriteEndElement();
        w.WriteStartElement("", "c", ""); w.WriteQualifiedName("Empty2", ""); w.WriteEndElement();
        w.WriteStartElement("", "d", "urn:d"); w.WriteQualifiedName("lang", Xml); w.WriteEndElement();
        w.WriteEndElement();
        Wire(sink, "<r xmlns=\"urn:d\"><a>Default</a><b xmlns=\"\">Empty</b><c xmlns=\"\">Empty2</c><d>xml:lang</d></r>");
        TypedReadback(sink, new("Default", "urn:d"), new("Empty", ""), new("Empty2", ""), new("lang", Xml));
    }

    [Fact]
    public void Explicit_alias_survives_shadowing_without_a_content_declaration()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = new FifthEditionXmlWriter(sink, namespaceAware: true,
            explicitNamespaceDeclarations: true, qualifiedNameContent: true);
        w.WriteStartElement("p", "r", "urn:outer");
        w.WriteAttributeString("xmlns", "q", Xmlns, "urn:outer");
        w.WriteStartElement("p", "c", "urn:inner");
        w.WriteQualifiedName("Value", "urn:outer");
        w.WriteEndElement(); w.WriteEndElement();
        Wire(sink, "<p:r xmlns:p=\"urn:outer\" xmlns:q=\"urn:outer\"><p:c xmlns:p=\"urn:inner\">q:Value</p:c></p:r>");
        TypedReadback(sink, new XmlQualifiedName("Value", "urn:outer"));
    }

    [Fact]
    public void Fifth_edition_only_names_use_experimental_not_native_readback()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = Create(sink);
        w.WriteStartElement("\u037F", "r", "urn:n");
        w.WriteQualifiedName("\U00010000", "urn:n"); w.WriteEndElement();
        Wire(sink, "<\u037F:r xmlns:\u037F=\"urn:n\">\u037F:\U00010000</\u037F:r>");
        using var reader = new CandidateXmlReader(new StringReader(Encoding.UTF8.GetString(sink.WrittenSpan)), bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(reader.Read());
        Assert.Equal("urn:n", reader.LookupNamespace("\u037F"));
        Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
        Assert.Equal("\u037F:\U00010000", reader.Value);
        Assert.Equal("urn:n", reader.LookupNamespace("\u037F"));
        Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
        Assert.False(reader.Read());
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("urn:unbound")]
    public void Nonempty_default_cannot_silently_change_requested_namespace(string? uri) =>
        Reject(w => w.WriteStartElement("", "r", "urn:d"), w => w.WriteQualifiedName("Value", uri));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a:b")]
    [InlineData("1bad")]
    [InlineData("a b")]
    [InlineData("<evil/>")]
    [InlineData("a&b")]
    [InlineData("\u0001")]
    public void Invalid_local_names_are_terminal_without_committing_tag(string? local) =>
        Reject(w => w.WriteStartElement("p", "r", "urn:n"), w => w.WriteQualifiedName(local!, "urn:n"));

    [Theory]
    [InlineData(Xmlns)]
    [InlineData("urn:missing")]
    [InlineData("urn:\u0001")]
    public void Invalid_or_unbound_namespace_never_creates_a_binding(string uri) =>
        Reject(w => w.WriteStartElement("r"), w => w.WriteQualifiedName("Value", uri));

    [Fact]
    public void Unpaired_surrogates_are_constructed_without_attribute_metadata_transcoding()
    {
        string invalid = new((char)0xd800, 1);
        Reject(w => w.WriteStartElement("r"), w => w.WriteQualifiedName(invalid, ""));
        Reject(w => w.WriteStartElement("r"), w => w.WriteQualifiedName("Value", "urn:" + invalid));
    }

    [Fact]
    public void Quota_counts_complete_lexical_qname_not_only_local_name()
    {
        var sink = new ArrayBufferWriter<byte>();
        using (var w = Create(sink, name: 7))
        { w.WriteStartElement("p", "r", "u"); w.WriteQualifiedName("abcde", "u"); w.WriteEndElement(); }
        Wire(sink, "<p:r xmlns:p=\"u\">p:abcde</p:r>");
        Reject(w => w.WriteStartElement("p", "r", "u"), w => w.WriteQualifiedName("abcdef", "u"), name: 7);
        Reject(w => w.WriteStartElement("r"), w => w.WriteQualifiedName("abcde", ""), name: 4);
        Reject(w => w.WriteStartElement("r"), w => w.WriteQualifiedName("v", new string('u', 129)), bytes: 128);
    }

    [Fact]
    public void Only_element_content_is_admitted_and_attributes_are_not_value_channels()
    {
        Reject(_ => { }, w => w.WriteQualifiedName("Value", ""));
        Reject(w => w.WriteComment("prolog"), w => w.WriteQualifiedName("Value", ""));
        Reject(w => { w.WriteStartElement("r"); w.WriteEndElement(); }, w => w.WriteQualifiedName("Value", ""));
        Reject(w => { w.WriteStartElement("r"); w.WriteStartAttribute("a"); w.WriteString("staged"); },
            w => w.WriteQualifiedName("Value", ""));
        Reject(w => { w.WriteStartElement("r"); w.WriteEndElement(); w.WriteEndDocument(); },
            w => w.WriteQualifiedName("Value", ""), document: true);
    }

    [Fact]
    public void Opt_in_does_not_enable_raw_or_declarations()
    {
        Reject(w => w.WriteStartElement("r"), w => w.WriteRaw("<injected/>"));
        Reject(w => w.WriteStartElement("r"), w => w.WriteAttributeString("xmlns", "p", Xmlns, "u"));
    }

    [Fact]
    public void Default_off_and_namespace_prerequisite_are_preserved()
    {
        var sink = new ArrayBufferWriter<byte>();
        Assert.Throws<ArgumentException>(() => new FifthEditionXmlWriter(sink, qualifiedNameContent: true));
        Assert.Empty(sink.WrittenSpan.ToArray());
        foreach (bool aware in new[] { false, true })
        {
            using var w = new FifthEditionXmlWriter(sink, namespaceAware: aware);
            w.WriteStartElement("r");
            byte[] before = sink.WrittenSpan.ToArray();
            Assert.Throws<NotSupportedException>(() => w.WriteQualifiedName("Value", ""));
            Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
            Assert.Equal(before, sink.WrittenSpan.ToArray());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Qualified_name_sink_reentry_is_sticky_and_sink_remains_borrowed(bool advance)
    {
        var sink = new CallbackSink();
        var w = new FifthEditionXmlWriter(sink, namespaceAware: true, qualifiedNameContent: true);
        w.WriteStartElement("p", "r", "u");
        sink.Callback = onAdvance =>
        {
            if (onAdvance == advance)
                Assert.Throws<InvalidOperationException>(() => w.WriteQualifiedName("Nested", "u"));
        };
        Assert.Throws<InvalidOperationException>(() => w.WriteQualifiedName("Value", "u"));
        Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
        int calls = sink.Calls;
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        Assert.Throws<InvalidOperationException>(() => w.WriteQualifiedName("Late", "u"));
        Assert.Throws<InvalidOperationException>(() => w.Flush());
        w.Close(); w.Close();
        Assert.Equal(calls, sink.Calls); Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        Assert.False(sink.Disposed);
        sink.Callback = null; sink.GetSpan(1)[0] = 42; sink.Advance(1);
        Assert.Equal(before.Length + 1, sink.Buffer.WrittenCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sink_primary_failure_during_qualified_name_is_preserved(bool advance)
    {
        var sink = new CallbackSink();
        var w = new FifthEditionXmlWriter(sink, namespaceAware: true, qualifiedNameContent: true);
        w.WriteStartElement("r");
        var primary = new IOException("QName sink failure");
        sink.Callback = onAdvance => { if (onAdvance == advance) throw primary; };
        Assert.Same(primary, Xunit.Record.Exception(() => w.WriteQualifiedName("Value", "")));
        Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
        int calls = sink.Calls;
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        Assert.Throws<InvalidOperationException>(() => w.WriteQualifiedName("Late", ""));
        w.Close(); w.Close();
        Assert.Equal(calls, sink.Calls); Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        Assert.False(sink.Disposed);
    }

    [Fact]
    public void Successful_content_consumes_byte_quota_and_close_borrows_sink()
    {
        const string literal = "<r>Value</r>";
        var sink = new CallbackSink();
        var w = new FifthEditionXmlWriter(sink, maxDocumentBytes: Encoding.UTF8.GetByteCount(literal),
            namespaceAware: true, qualifiedNameContent: true);
        w.WriteStartElement("r"); w.WriteQualifiedName("Value", ""); w.WriteEndElement(); w.Close();
        Assert.Equal(Encoding.UTF8.GetBytes(literal), sink.Buffer.WrittenSpan.ToArray());
        Assert.False(sink.Disposed);
        int calls = sink.Calls;
        Assert.Throws<InvalidOperationException>(() => w.WriteQualifiedName("Late", ""));
        Assert.Equal(calls, sink.Calls);
        var limited = new ArrayBufferWriter<byte>();
        var rejected = new FifthEditionXmlWriter(limited, maxDocumentBytes: 8,
            namespaceAware: true, qualifiedNameContent: true);
        rejected.WriteStartElement("r");
        Assert.Throws<InvalidOperationException>(() => rejected.WriteQualifiedName(new string('x', 8), ""));
        Assert.Equal(CoreXmlWriteState.Error, rejected.WriteState);
        byte[] before = limited.WrittenSpan.ToArray();
        Assert.Throws<InvalidOperationException>(() => rejected.WriteQualifiedName("Late", ""));
        rejected.Close(); Assert.Equal(before, limited.WrittenSpan.ToArray());
    }

    [Fact]
    public void Hidden_binding_cannot_qualify_content() =>
        Reject(w => { w.WriteStartElement("p", "r", "urn:old"); w.WriteStartElement("p", "s", "urn:new"); },
            w => w.WriteQualifiedName("v", "urn:old"));

    [Fact]
    public void Repeated_inherited_name_values_charge_shadowed_mapping_visits()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = new FifthEditionXmlWriter(sink, namespaceAware: true, qualifiedNameContent: true, maxDocumentBytes: 128);
        w.WriteStartElement("p", "root", "u");
        for (int i = 0; i < 7; i++) w.WriteStartElement("r");
        w.WriteQualifiedName("v", "u");
        var failure = Assert.Throws<InvalidOperationException>(() =>
        {
            for (int i = 0; i < 32; i++) w.WriteQualifiedName("v", "u");
        });
        Assert.Contains("Namespace work quota", failure.Message);
        Assert.True(sink.WrittenCount < 128);
        Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
    }

    [Fact]
    public void Multi_byte_value_respects_exact_wire_budget()
    {
        var sink = new ArrayBufferWriter<byte>();
        using (var w = new FifthEditionXmlWriter(sink, namespaceAware: true, qualifiedNameContent: true, maxDocumentBytes: 9))
        { w.WriteStartElement("r"); w.WriteQualifiedName("é", ""); w.WriteEndElement(); }
        Wire(sink, "<r>é</r>");
        using var shortWriter = new FifthEditionXmlWriter(new ArrayBufferWriter<byte>(), namespaceAware: true, qualifiedNameContent: true, maxDocumentBytes: 8);
        shortWriter.WriteStartElement("r"); shortWriter.WriteQualifiedName("é", "");
        Assert.Throws<InvalidOperationException>(() => shortWriter.WriteEndElement());
    }

    private static FifthEditionXmlWriter Create(ArrayBufferWriter<byte> sink, int name = 256) =>
        new(sink, maxNameLength: name, namespaceAware: true, qualifiedNameContent: true);

    private static void Reject(Action<FifthEditionXmlWriter> setup, Action<FifthEditionXmlWriter> action,
        int name = 256, int bytes = 1048576, bool document = false)
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new FifthEditionXmlWriter(sink, maxNameLength: name, maxDocumentBytes: bytes,
            namespaceAware: true, documentOperations: document, qualifiedNameContent: true);
        setup(w);
        byte[] before = sink.WrittenSpan.ToArray();
        var error = Xunit.Record.Exception(() => action(w));
        Assert.True(error is ArgumentException or InvalidOperationException or NotSupportedException or FormatException,
            error?.ToString() ?? "Expected rejection");
        Assert.Equal(before, sink.WrittenSpan.ToArray());
        Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
        Assert.Throws<InvalidOperationException>(() => w.WriteQualifiedName("Late", ""));
        Assert.Throws<InvalidOperationException>(() => w.Flush());
        w.Close(); w.Close(); Assert.Equal(CoreXmlWriteState.Closed, w.WriteState);
        Assert.Equal(before, sink.WrittenSpan.ToArray());
    }

    private static void Wire(ArrayBufferWriter<byte> sink, string expected) =>
        Assert.Equal(Encoding.UTF8.GetBytes(expected), sink.WrittenSpan.ToArray());

    private static void TypedReadback(ArrayBufferWriter<byte> sink, params XmlQualifiedName[] expected)
    {
        using var reader = XmlReader.Create(new StringReader(Encoding.UTF8.GetString(sink.WrittenSpan)),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var actual = new List<XmlQualifiedName>();
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Text) continue;
            // Snapshot BEFORE conversion advances the reader out of the element's scope.
            var context = new XmlNamespaceManager(reader.NameTable);
            foreach (var binding in ((IXmlNamespaceResolver)reader).GetNamespacesInScope(XmlNamespaceScope.All))
                context.AddNamespace(binding.Key, binding.Value);
            actual.Add((XmlQualifiedName)reader.ReadContentAs(typeof(XmlQualifiedName), context));
        }
        Assert.Equal(expected, actual);
    }

    private sealed class CallbackSink : IBufferWriter<byte>, IDisposable
    {
        internal readonly ArrayBufferWriter<byte> Buffer = new();
        internal Action<bool>? Callback;
        internal int Calls;
        internal bool Disposed;
        public Span<byte> GetSpan(int sizeHint = 0)
        { Calls++; Callback?.Invoke(false); return Buffer.GetSpan(sizeHint); }
        public Memory<byte> GetMemory(int sizeHint = 0)
        { Calls++; Callback?.Invoke(false); return Buffer.GetMemory(sizeHint); }
        public void Advance(int count)
        { Calls++; Buffer.Advance(count); Callback?.Invoke(true); }
        public void Dispose() => Disposed = true;
    }
}
