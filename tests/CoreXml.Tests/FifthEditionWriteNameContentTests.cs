using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Internal.Writer;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Finite lexical-content witnesses, not universal native parity or DTD validation.
public sealed class FifthEditionWriteNameContentTests
{
    [Test]
    public void Name_switch_is_optional_false_at_position_fourteen()
    {
        var option = typeof(CoreUtf8XmlWriter).GetConstructors().ShouldHaveSingleItem().GetParameters()[14];
        option.Name.ShouldBe("nameContent");
        option.ParameterType.ShouldBe(typeof(bool));
        option.IsOptional.ShouldBeTrue();
        option.DefaultValue.ShouldBe(false);
    }
    [TestCase("Name")]
    [TestCase("é_9")]
    [TestCase("missing:Name")]
    public void Common_standalone_and_unbound_names_match_native_lexical_content(string name)
    {
        var sink = new Sink();
        using (var w = new CoreUtf8XmlWriter(sink, nameContent: true))
        { w.WriteStartElement("r"); w.WriteName(name); w.WriteEndElement(); }
        var text = new StringBuilder();
        using (var native = XmlWriter.Create(text, new XmlWriterSettings { OmitXmlDeclaration = true }))
        { native.WriteStartElement("r"); native.WriteName(name); native.WriteEndElement(); }
        text.ToString().ShouldBe("<r>" + name + "</r>");
        Wire(sink, text.ToString());
        ReadContent(sink, name);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Fifth_edition_components_are_literal_content_without_namespace_resolution(bool aware)
    {
        foreach (string name in new[] { "\u037F", "\U00010000", "\u200C:a\u0300", "a:\U000EFFFF", "\U00010000:\u037F" })
        {
            var sink = new Sink();
            using (var w = new CoreUtf8XmlWriter(sink, namespaceAware: aware, nameContent: true))
            { w.WriteStartElement("r"); w.WriteName(name); w.WriteEndElement(); }
            Wire(sink, "<r>" + name + "</r>");
            // Native parsing of ordinary element names and text does not validate this text as a QName.
            ReadContent(sink, name);
        }
    }

    [Test]
    public void Bound_common_name_has_actual_native_typed_readback()
    {
        var sink = new Sink();
        using (var w = new CoreUtf8XmlWriter(sink, namespaceAware: true, nameContent: true))
        { w.WriteStartElement("p", "r", "urn:n"); w.WriteName("p:Value"); w.WriteEndElement(); }
        Wire(sink, "<p:r xmlns:p=\"urn:n\">p:Value</p:r>");
        using var reader = XmlReader.Create(new StringReader(Encoding.UTF8.GetString(sink.Buffer.WrittenSpan)));
        reader.MoveToContent(); reader.ReadStartElement();
        var context = new XmlNamespaceManager(reader.NameTable);
        var binding = reader.LookupNamespace("p");
        binding.ShouldBe("urn:n");
        context.AddNamespace("p", binding!);
        reader.ReadContentAs(typeof(XmlQualifiedName), context).ShouldBe(new XmlQualifiedName("Value", "urn:n"));
    }

    [Test]
    public void Name_is_not_nmToken_or_namespace_resolving_qualifiedName()
    {
        var sink = new Sink();
        using (var w = new CoreUtf8XmlWriter(sink, nmTokenContent: true, nameContent: true))
        { w.WriteStartElement("r"); w.WriteNmToken("9::tail:"); w.WriteName("missing:Value"); w.WriteEndElement(); }
        Wire(sink, "<r>9::tail:missing:Value</r>");
        Reject("9::tail:");
        var qualifiedSink = new Sink();
        var qualified = new CoreUtf8XmlWriter(qualifiedSink, namespaceAware: true, qualifiedNameContent: true);
        qualified.WriteStartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => qualified.WriteQualifiedName("Value", "urn:missing"));
        Faulted(qualified, qualifiedSink);
        var onlyName = new CoreUtf8XmlWriter(new Sink(), nameContent: true);
        onlyName.WriteStartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => onlyName.WriteNmToken("Value"));
        onlyName.Close();
        var onlyName2 = new CoreUtf8XmlWriter(new Sink(), namespaceAware: true, nameContent: true);
        onlyName2.WriteStartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => onlyName2.WriteQualifiedName("Value", ""));
        onlyName2.Close();
    }

    [Test]
    public void Invalid_components_and_late_invalid_scalars_preserve_pending_tag()
    {
        // Construct all malformed UTF-16 here, never in serialized theory metadata.
        foreach (string? name in new string?[] { null, "", ":", ":a", "a:", "a:b:c", "a::b", "1a", "a:1b",
            "-a", "a:.b", "\u0300a", "a:\u00B7b", "a b", "a&b", "a<b", new string('a', 255) + "!",
            "a\uD800", "\uDC00:a", "a:\uD800z", "a:\uDC00\uD800" })
            Reject(name);
        foreach (int scalar in new[] { 0, 0xD7, 0x37E, 0x200B, 0x2FF0, 0xFDD0, 0xFFFE, 0xF0000, 0x10FFFF })
        {
            string invalid = char.ConvertFromUtf32(scalar);
            Reject("a" + invalid); Reject("p:a" + invalid);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Default_and_explicit_false_are_terminal_without_sink_access(bool explicitFalse)
    {
        var sink = new Sink();
        var w = explicitFalse ? new CoreUtf8XmlWriter(sink, nameContent: false) : new CoreUtf8XmlWriter(sink);
        w.WriteStartElement("r");
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => w.WriteName("a"));
        Unchanged(sink, before, calls); Faulted(w, sink);
    }
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void Requires_active_element_without_pending_attribute_or_finished_document(int position)
    {
        var sink = new Sink();
        var w = new CoreUtf8XmlWriter(sink, documentOperations: true, nameContent: true);
        if (position != 0) w.WriteStartElement("r");
        if (position == 1) { w.WriteStartAttribute("a"); w.WriteString("staged"); }
        if (position >= 2) w.WriteEndElement();
        if (position == 3) w.WriteEndDocument();
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.WriteName("a"));
        Unchanged(sink, before, calls); Faulted(w, sink);
    }

    [Test]
    public void Successful_name_seals_attributes_but_allows_ordinary_mixed_content()
    {
        var sink = new Sink();
        using (var w = new CoreUtf8XmlWriter(sink, nameContent: true))
        {
            w.WriteStartElement("r"); w.WriteName("a"); w.WriteState.ShouldBe(CoreXmlWriteState.Content);
            w.WriteString(" "); w.WriteStartElement("c"); w.WriteEndElement(); w.WriteName("p:b"); w.WriteEndElement();
        }
        Wire(sink, "<r>a <c/>p:b</r>");
        var sealedSink = new Sink();
        var sealedWriter = new CoreUtf8XmlWriter(sealedSink, nameContent: true);
        sealedWriter.WriteStartElement("r"); sealedWriter.WriteName("a");
        byte[] before = sealedSink.Buffer.WrittenSpan.ToArray(); int calls = sealedSink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => sealedWriter.WriteStartAttribute("late"));
        Unchanged(sealedSink, before, calls); Faulted(sealedWriter, sealedSink);
    }
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(3)]
    public void Base64_sequence_fences_name_even_when_empty_or_complete(int count)
    {
        var sink = new Sink();
        var w = new CoreUtf8XmlWriter(sink, base64Content: true, nameContent: true);
        w.WriteStartElement("r"); w.WriteBase64(new byte[] { 1, 2, 3 }, 0, count);
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.WriteName("a"));
        Unchanged(sink, before, calls); Faulted(w, sink);
    }

    [Test]
    public void Name_quota_counts_total_utf16_including_colon_not_utf8_bytes()
    {
        const string name = "\U00010000:a"; // Four UTF-16 units, six UTF-8 bytes.
        var sink = new Sink();
        using (var w = new CoreUtf8XmlWriter(sink, maxNameLength: 4, maxDocumentBytes: 13, nameContent: true))
        { w.WriteStartElement("r"); w.WriteName(name); w.WriteEndElement(); }
        Wire(sink, "<r>" + name + "</r>");
        Reject(name, maxName: 3);
        var shortSink = new Sink();
        var shortWriter = new CoreUtf8XmlWriter(shortSink, maxNameLength: 4, maxDocumentBytes: 12, nameContent: true);
        shortWriter.WriteStartElement("r"); shortWriter.WriteName(name);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => shortWriter.WriteEndElement());
        shortSink.Buffer.WrittenCount.ShouldBeInRange(0,12); Faulted(shortWriter, shortSink);
        var contentSink = new Sink();
        var contentWriter = new CoreUtf8XmlWriter(contentSink, maxNameLength: 4, maxDocumentBytes: 8, nameContent: true);
        contentWriter.WriteStartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => contentWriter.WriteName(name));
        contentSink.Buffer.WrittenCount.ShouldBeInRange(0,8); Faulted(contentWriter, contentSink);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Swallowed_sink_reentry_from_name_is_sticky_and_sink_stays_borrowed(bool advance)
    {
        var sink = new Sink();
        var w = new CoreUtf8XmlWriter(sink, nameContent: true);
        w.WriteStartElement("r");
        sink.Callback = onAdvance =>
        { if (onAdvance == advance) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.WriteName("nested")); };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.WriteName("value"));
        Faulted(w, sink);
        sink.Callback = null;
        int length = sink.Buffer.WrittenCount;
        sink.GetSpan(1)[0] = 42; sink.Advance(1);
        sink.Buffer.WrittenCount.ShouldBe(length + 1);
    }

    private static void Reject(string? name, int maxName = 256)
    {
        var sink = new Sink();
        var w = new CoreUtf8XmlWriter(sink, maxNameLength: maxName, nameContent: true);
        w.WriteStartElement("r");
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        TestRecord.Exception(() => w.WriteName(name!)).ShouldBeAssignableTo<ArgumentException>();
        Unchanged(sink, before, calls); Faulted(w, sink);
    }

    private static void ReadContent(Sink sink, string expected)
    {
        using var reader = XmlReader.Create(new StringReader(Encoding.UTF8.GetString(sink.Buffer.WrittenSpan)),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        reader.MoveToContent(); reader.ReadElementContentAsString().ShouldBe(expected); reader.Read().ShouldBeFalse();
    }

    private static void Wire(Sink sink, string expected) =>
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes(expected));

    private static void Unchanged(Sink sink, byte[] before, int calls)
    { sink.Buffer.WrittenSpan.ToArray().ShouldBe(before); sink.Calls.ShouldBe(calls); }

    private static void Faulted(CoreUtf8XmlWriter w, Sink sink)
    {
        w.WriteState.ShouldBe(CoreXmlWriteState.Error);
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.WriteName("late"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.Flush());
        w.Close(); w.Close(); w.WriteState.ShouldBe(CoreXmlWriteState.Closed);
        Unchanged(sink, before, calls); sink.Disposed.ShouldBeFalse();
    }

    private sealed class Sink : IBufferWriter<byte>, IDisposable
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
