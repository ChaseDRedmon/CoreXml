using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Internal.Writer;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Acceptance tests for the opt-in contract; deliberately independent of implementation helpers.
public sealed class FifthEditionQualifiedNameContentTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";

    [Test]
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

    [Test]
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

    [Test]
    public void Explicit_alias_survives_shadowing_without_a_content_declaration()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = new CoreUtf8XmlWriter(sink, namespaceAware: true,
            explicitNamespaceDeclarations: true, qualifiedNameContent: true);
        w.WriteStartElement("p", "r", "urn:outer");
        w.WriteAttributeString("xmlns", "q", Xmlns, "urn:outer");
        w.WriteStartElement("p", "c", "urn:inner");
        w.WriteQualifiedName("Value", "urn:outer");
        w.WriteEndElement(); w.WriteEndElement();
        Wire(sink, "<p:r xmlns:p=\"urn:outer\" xmlns:q=\"urn:outer\"><p:c xmlns:p=\"urn:inner\">q:Value</p:c></p:r>");
        TypedReadback(sink, new XmlQualifiedName("Value", "urn:outer"));
    }

    [Test]
    public void Fifth_edition_only_names_use_experimental_not_native_readback()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = Create(sink);
        w.WriteStartElement("\u037F", "r", "urn:n");
        w.WriteQualifiedName("\U00010000", "urn:n"); w.WriteEndElement();
        Wire(sink, "<\u037F:r xmlns:\u037F=\"urn:n\">\u037F:\U00010000</\u037F:r>");
        using var reader = new StandardXmlReader(new StringReader(Encoding.UTF8.GetString(sink.WrittenSpan)), bufferSize: 1, historicalExperimentalSemantics: true);
        reader.Read().ShouldBeTrue();
        reader.LookupNamespace("\u037F").ShouldBe("urn:n");
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
        reader.Value.ShouldBe("\u037F:\U00010000");
        reader.LookupNamespace("\u037F").ShouldBe("urn:n");
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
        reader.Read().ShouldBeFalse();
    }
    [TestCase("")]
    [TestCase(null)]
    [TestCase("urn:unbound")]
    public void Nonempty_default_cannot_silently_change_requested_namespace(string? uri) =>
        Reject(w => w.WriteStartElement("", "r", "urn:d"), w => w.WriteQualifiedName("Value", uri));
    [TestCase(null)]
    [TestCase("")]
    [TestCase("a:b")]
    [TestCase("1bad")]
    [TestCase("a b")]
    [TestCase("<evil/>")]
    [TestCase("a&b")]
    [TestCase("\u0001")]
    public void Invalid_local_names_are_terminal_without_committing_tag(string? local) =>
        Reject(w => w.WriteStartElement("p", "r", "urn:n"), w => w.WriteQualifiedName(local!, "urn:n"));
    [TestCase(Xmlns)]
    [TestCase("urn:missing")]
    [TestCase("urn:\u0001")]
    public void Invalid_or_unbound_namespace_never_creates_a_binding(string uri) =>
        Reject(w => w.WriteStartElement("r"), w => w.WriteQualifiedName("Value", uri));

    [Test]
    public void Unpaired_surrogates_are_constructed_without_attribute_metadata_transcoding()
    {
        string invalid = new((char)0xd800, 1);
        Reject(w => w.WriteStartElement("r"), w => w.WriteQualifiedName(invalid, ""));
        Reject(w => w.WriteStartElement("r"), w => w.WriteQualifiedName("Value", "urn:" + invalid));
    }

    [Test]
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

    [Test]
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

    [Test]
    public void Opt_in_does_not_enable_raw_or_declarations()
    {
        Reject(w => w.WriteStartElement("r"), w => w.WriteRaw("<injected/>"));
        Reject(w => w.WriteStartElement("r"), w => w.WriteAttributeString("xmlns", "p", Xmlns, "u"));
    }

    [Test]
    public void Default_off_and_namespace_prerequisite_are_preserved()
    {
        var sink = new ArrayBufferWriter<byte>();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new CoreUtf8XmlWriter(sink, qualifiedNameContent: true));
        sink.WrittenSpan.ToArray().ShouldBeEmpty();
        foreach (bool aware in new[] { false, true })
        {
            using var w = new CoreUtf8XmlWriter(sink, namespaceAware: aware);
            w.WriteStartElement("r");
            byte[] before = sink.WrittenSpan.ToArray();
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => w.WriteQualifiedName("Value", ""));
            w.WriteState.ShouldBe(CoreXmlWriteState.Error);
            sink.WrittenSpan.ToArray().ShouldBe(before);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Qualified_name_sink_reentry_is_sticky_and_sink_remains_borrowed(bool advance)
    {
        var sink = new CallbackSink();
        var w = new CoreUtf8XmlWriter(sink, namespaceAware: true, qualifiedNameContent: true);
        w.WriteStartElement("p", "r", "u");
        sink.Callback = onAdvance =>
        {
            if (onAdvance == advance)
                ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.WriteQualifiedName("Nested", "u"));
        };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.WriteQualifiedName("Value", "u"));
        w.WriteState.ShouldBe(CoreXmlWriteState.Error);
        int calls = sink.Calls;
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.WriteQualifiedName("Late", "u"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.Flush());
        w.Close(); w.Close();
        sink.Calls.ShouldBe(calls); sink.Buffer.WrittenSpan.ToArray().ShouldBe(before);
        sink.Disposed.ShouldBeFalse();
        sink.Callback = null; sink.GetSpan(1)[0] = 42; sink.Advance(1);
        sink.Buffer.WrittenCount.ShouldBe(before.Length + 1);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Sink_primary_failure_during_qualified_name_is_preserved(bool advance)
    {
        var sink = new CallbackSink();
        var w = new CoreUtf8XmlWriter(sink, namespaceAware: true, qualifiedNameContent: true);
        w.WriteStartElement("r");
        var primary = new IOException("QName sink failure");
        sink.Callback = onAdvance => { if (onAdvance == advance) throw primary; };
        TestRecord.Exception(() => w.WriteQualifiedName("Value", "")).ShouldBeSameAs(primary);
        w.WriteState.ShouldBe(CoreXmlWriteState.Error);
        int calls = sink.Calls;
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.WriteQualifiedName("Late", ""));
        w.Close(); w.Close();
        sink.Calls.ShouldBe(calls); sink.Buffer.WrittenSpan.ToArray().ShouldBe(before);
        sink.Disposed.ShouldBeFalse();
    }

    [Test]
    public void Successful_content_consumes_byte_quota_and_close_borrows_sink()
    {
        const string literal = "<r>Value</r>";
        var sink = new CallbackSink();
        var w = new CoreUtf8XmlWriter(sink, maxDocumentBytes: Encoding.UTF8.GetByteCount(literal),
            namespaceAware: true, qualifiedNameContent: true);
        w.WriteStartElement("r"); w.WriteQualifiedName("Value", ""); w.WriteEndElement(); w.Close();
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes(literal));
        sink.Disposed.ShouldBeFalse();
        int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.WriteQualifiedName("Late", ""));
        sink.Calls.ShouldBe(calls);
        var limited = new ArrayBufferWriter<byte>();
        var rejected = new CoreUtf8XmlWriter(limited, maxDocumentBytes: 8,
            namespaceAware: true, qualifiedNameContent: true);
        rejected.WriteStartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => rejected.WriteQualifiedName(new string('x', 8), ""));
        rejected.WriteState.ShouldBe(CoreXmlWriteState.Error);
        byte[] before = limited.WrittenSpan.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => rejected.WriteQualifiedName("Late", ""));
        rejected.Close(); limited.WrittenSpan.ToArray().ShouldBe(before);
    }

    [Test]
    public void Hidden_binding_cannot_qualify_content() =>
        Reject(w => { w.WriteStartElement("p", "r", "urn:old"); w.WriteStartElement("p", "s", "urn:new"); },
            w => w.WriteQualifiedName("v", "urn:old"));

    [Test]
    public void Repeated_inherited_name_values_charge_shadowed_mapping_visits()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = new CoreUtf8XmlWriter(sink, namespaceAware: true, qualifiedNameContent: true, maxDocumentBytes: 128);
        w.WriteStartElement("p", "root", "u");
        for (int i = 0; i < 7; i++) w.WriteStartElement("r");
        w.WriteQualifiedName("v", "u");
        var failure = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
        {
            for (int i = 0; i < 32; i++) w.WriteQualifiedName("v", "u");
        });
        failure.Message.ShouldContain("Namespace work quota",Shouldly.Case.Sensitive);
        (sink.WrittenCount < 128).ShouldBeTrue();
        w.WriteState.ShouldBe(CoreXmlWriteState.Error);
    }

    [Test]
    public void Multi_byte_value_respects_exact_wire_budget()
    {
        var sink = new ArrayBufferWriter<byte>();
        using (var w = new CoreUtf8XmlWriter(sink, namespaceAware: true, qualifiedNameContent: true, maxDocumentBytes: 9))
        { w.WriteStartElement("r"); w.WriteQualifiedName("é", ""); w.WriteEndElement(); }
        Wire(sink, "<r>é</r>");
        using var shortWriter = new CoreUtf8XmlWriter(new ArrayBufferWriter<byte>(), namespaceAware: true, qualifiedNameContent: true, maxDocumentBytes: 8);
        shortWriter.WriteStartElement("r"); shortWriter.WriteQualifiedName("é", "");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => shortWriter.WriteEndElement());
    }

    private static CoreUtf8XmlWriter Create(ArrayBufferWriter<byte> sink, int name = 256) =>
        new(sink, maxNameLength: name, namespaceAware: true, qualifiedNameContent: true);

    private static void Reject(Action<CoreUtf8XmlWriter> setup, Action<CoreUtf8XmlWriter> action,
        int name = 256, int bytes = 1048576, bool document = false)
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new CoreUtf8XmlWriter(sink, maxNameLength: name, maxDocumentBytes: bytes,
            namespaceAware: true, documentOperations: document, qualifiedNameContent: true);
        setup(w);
        byte[] before = sink.WrittenSpan.ToArray();
        var error = TestRecord.Exception(() => action(w));
        (error is ArgumentException or InvalidOperationException or NotSupportedException or FormatException).ShouldBeTrue(            error?.ToString() ?? "Expected rejection");
        sink.WrittenSpan.ToArray().ShouldBe(before);
        w.WriteState.ShouldBe(CoreXmlWriteState.Error);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.WriteQualifiedName("Late", ""));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.Flush());
        w.Close(); w.Close(); w.WriteState.ShouldBe(CoreXmlWriteState.Closed);
        sink.WrittenSpan.ToArray().ShouldBe(before);
    }

    private static void Wire(ArrayBufferWriter<byte> sink, string expected) =>
        sink.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes(expected));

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
        actual.ShouldBe(expected);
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
