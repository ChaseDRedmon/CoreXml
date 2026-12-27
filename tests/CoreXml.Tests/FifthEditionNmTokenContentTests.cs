using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Internal.Writer;
using System.Xml;
using System.Xml.Schema;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class FifthEditionNmTokenContentTests
{
    [Test]
    public void NmToken_switch_follows_binhex_and_is_an_optional_boolean_defaulting_to_false()
    {
        var option = typeof(CoreUtf8XmlWriter).GetConstructors().ShouldHaveSingleItem().GetParameters()[13];
        option.Name.ShouldBe("nmTokenContent");
        option.ParameterType.ShouldBe(typeof(bool));
        option.IsOptional.ShouldBeTrue();
        option.DefaultValue.ShouldBe(false);
    }
    [TestCase("0")]
    [TestCase("-name")]
    [TestCase(".name")]
    [TestCase("\u0300name")]
    [TestCase("\u00B7name")]
    [TestCase(":unbound::name:")]
    [TestCase("é_9")]
    public void Common_subset_matches_actual_native_lexical_writer_reader_and_schema_datatype(string token)
    {
        var sink = new Sink();
        using var writer = new CoreUtf8XmlWriter(sink, nmTokenContent: true);
        writer.WriteStartElement("r"); writer.WriteNmToken(token); writer.WriteEndElement();
        var text = new StringBuilder();
        using (var native = XmlWriter.Create(text, new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            native.WriteStartElement("r"); native.WriteNmToken(token); native.WriteEndElement();
        }
        text.ToString().ShouldBe("<r>" + token + "</r>");
        Wire(sink, text.ToString());
        using var reader = XmlReader.Create(new StringReader(Encoding.UTF8.GetString(sink.Buffer.WrittenSpan)),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        reader.MoveToContent();
        reader.ReadElementContentAsString().ShouldBe(token);
        reader.Read().ShouldBeFalse();
        // This is a real XSD datatype check, not a DTD-validity inference.
        var names = new NameTable();
        var datatype = XmlSchemaType.GetBuiltInSimpleType(XmlTypeCode.NmToken).Datatype!;
        datatype.ParseValue(token, names, new XmlNamespaceManager(names)).ShouldBeOfType<string>().ShouldBe(token);
    }

    public static IEnumerable<object[]> FifthEditionBoundaries()
    {
        // XML 1.0 Fifth Edition [4], [4a], [7]: every range endpoint, including continuation-only starts.
        int[] scalars = { ':', 'A', 'Z', '_', 'a', 'z', 0xC0, 0xD6, 0xD8, 0xF6, 0xF8, 0x2FF,
            0x370, 0x37D, 0x37F, 0x1FFF, 0x200C, 0x200D, 0x2070, 0x218F, 0x2C00, 0x2FEF,
            0x3001, 0xD7FF, 0xF900, 0xFDCF, 0xFDF0, 0xFFFD, 0x10000, 0xEFFFF,
            '-', '.', '0', '9', 0xB7, 0x300, 0x36F, 0x203F, 0x2040 };
        foreach (int scalar in scalars) yield return new object[] { char.ConvertFromUtf32(scalar) };
    }
    [TestCaseSource(nameof(FifthEditionBoundaries))]
    public void Edition_scoped_namechar_boundaries_are_literal_not_native_typed_claims(string token)
    {
        var sink = new Sink();
        using var writer = new CoreUtf8XmlWriter(sink, nmTokenContent: true);
        writer.WriteStartElement("r"); writer.WriteNmToken(token); writer.WriteEndElement();
        Wire(sink, "<r>" + token + "</r>");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Colons_are_literal_without_namespace_lookup_and_content_does_not_form_a_fence(bool namespaces)
    {
        var sink = new Sink();
        using var writer = new CoreUtf8XmlWriter(sink, namespaceAware: namespaces, nmTokenContent: true);
        writer.WriteStartElement("r"); writer.WriteNmToken(":missing::p:");
        writer.WriteState.ShouldBe(CoreXmlWriteState.Content);
        writer.WriteString(" "); writer.WriteStartElement("c"); writer.WriteEndElement();
        writer.WriteNmToken("9"); writer.WriteEndElement();
        Wire(sink, "<r>:missing::p: <c/>9</r>");
    }

    public static IEnumerable<object?[]> InvalidTokens()
    {
        foreach (string? value in new string?[] { null, "", " ", "\t", "\r", "\n", "a b", "a\tb", "a\nb",
            "\0", "a<", "a&", "a/" })
            yield return new object?[] { value };
        yield return new object?[] { new string('a', 255) + "!" };
        foreach (int scalar in new[] { 0xB6, 0xD7, 0xF7, 0x37E, 0x200B, 0x200E, 0x206F, 0x2190,
            0x2BFF, 0x2FF0, 0x3000, 0xF8FF, 0xFDD0, 0xFDEF, 0xFFFE, 0xFFFF, 0xF0000, 0x10FFFF })
            yield return new object?[] { "a" + char.ConvertFromUtf32(scalar) };
    }
    [TestCaseSource(nameof(InvalidTokens))]
    public void Entire_token_is_validated_before_start_commit_or_sink_access(string? token) => RejectToken(token);

    [Test]
    public void Malformed_utf16_is_rejected_before_start_commit()
    {
        // Keep ill-formed strings out of test-case serialization (U+FFFD is a valid NameChar).
        foreach (string token in new[] { "\uD800", "\uDC00", "a\uD800z", "\uDC00\uD800" }) RejectToken(token);
    }

    private static void RejectToken(string? token)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, nmTokenContent: true);
        writer.WriteStartElement("r");
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        TestRecord.Exception(() => writer.WriteNmToken(token!)).ShouldBeAssignableTo<ArgumentException>();
        Unchanged(sink, before, calls); Faulted(writer, sink);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Default_and_explicit_false_reject(bool explicitFalse)
    {
        var sink = new Sink();
        var writer = explicitFalse ? new CoreUtf8XmlWriter(sink, nmTokenContent: false) : new CoreUtf8XmlWriter(sink);
        writer.WriteStartElement("r");
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => writer.WriteNmToken("a"));
        Unchanged(sink, before, calls); Faulted(writer, sink);
    }
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void Requires_active_element_and_no_pending_attribute(int position)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, nmTokenContent: true);
        if (position != 0) writer.WriteStartElement("r");
        if (position == 1) writer.WriteStartAttribute("a");
        if (position == 2) writer.WriteEndElement();
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteNmToken("a"));
        Unchanged(sink, before, calls); Faulted(writer, sink);
    }

    [Test]
    public void Successful_token_commits_start_tag_and_seals_attributes()
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, nmTokenContent: true);
        writer.WriteStartElement("r"); writer.WriteNmToken("0");
        writer.WriteState.ShouldBe(CoreXmlWriteState.Content); Wire(sink, "<r>0");
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteStartAttribute("late"));
        Unchanged(sink, before, calls); Faulted(writer, sink);
    }
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(3)]
    public void Even_empty_or_complete_base64_sequences_fence_nmToken(int count)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, base64Content: true, nmTokenContent: true);
        writer.WriteStartElement("r"); writer.WriteBase64(new byte[] { 1, 2, 3 }, 0, count);
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteNmToken("a"));
        Unchanged(sink, before, calls); Faulted(writer, sink);
    }

    [Test]
    public void Name_bound_counts_utf16_units_while_document_bound_counts_utf8_bytes()
    {
        const string token = "\U00010000"; // two UTF-16 units, four UTF-8 bytes
        var sink = new Sink();
        using (var writer = new CoreUtf8XmlWriter(sink, maxNameLength: 2, maxDocumentBytes: 11, nmTokenContent: true))
        { writer.WriteStartElement("r"); writer.WriteNmToken(token); writer.WriteEndElement(); }
        Wire(sink, "<r>" + token + "</r>");
        var shortName = new Sink();
        var rejected = new CoreUtf8XmlWriter(shortName, maxNameLength: 1, nmTokenContent: true);
        rejected.WriteStartElement("r");
        byte[] before = shortName.Buffer.WrittenSpan.ToArray(); int calls = shortName.Calls;
        TestRecord.Exception(() => rejected.WriteNmToken(token)).ShouldBeAssignableTo<ArgumentException>();
        Unchanged(shortName, before, calls); Faulted(rejected, shortName);
        var shortBytes = new Sink();
        var limited = new CoreUtf8XmlWriter(shortBytes, maxNameLength: 2, maxDocumentBytes: 10, nmTokenContent: true);
        limited.WriteStartElement("r"); limited.WriteNmToken(token);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => limited.WriteEndElement());
        shortBytes.Buffer.WrittenCount.ShouldBeInRange(0,10); Faulted(limited, shortBytes);
        var contentBytes = new Sink();
        var contentLimited = new CoreUtf8XmlWriter(contentBytes, maxNameLength: 2, maxDocumentBytes: 6, nmTokenContent: true);
        contentLimited.WriteStartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => contentLimited.WriteNmToken(token));
        contentBytes.Buffer.WrittenCount.ShouldBeInRange(0,6); Faulted(contentLimited, contentBytes);
    }

    private static void Wire(Sink sink, string expected) =>
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes(expected));

    private static void Unchanged(Sink sink, byte[] before, int calls)
    {
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before); sink.Calls.ShouldBe(calls);
    }

    private static void Faulted(CoreUtf8XmlWriter writer, Sink sink)
    {
        writer.WriteState.ShouldBe(CoreXmlWriteState.Error);
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteNmToken("late"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Flush());
        writer.Close(); writer.Close();
        writer.WriteState.ShouldBe(CoreXmlWriteState.Closed); Unchanged(sink, before, calls);
        sink.Disposed.ShouldBeFalse();
    }

    private sealed class Sink : IBufferWriter<byte>, IDisposable
    {
        public ArrayBufferWriter<byte> Buffer { get; } = new();
        public int Calls { get; private set; }
        public bool Disposed { get; private set; }
        public void Advance(int count) { Calls++; Buffer.Advance(count); }
        public Memory<byte> GetMemory(int sizeHint = 0) { Calls++; return Buffer.GetMemory(sizeHint); }
        public Span<byte> GetSpan(int sizeHint = 0) { Calls++; return Buffer.GetSpan(sizeHint); }
        public void Dispose() => Disposed = true;
    }
}
