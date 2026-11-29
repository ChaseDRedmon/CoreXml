using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Experimental.Writer;
using System.Xml;
using System.Xml.Schema;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class FifthEditionNmTokenContentTests
{
    [Fact]
    public void NmToken_switch_follows_binhex_and_is_an_optional_boolean_defaulting_to_false()
    {
        var option = Assert.Single(typeof(FifthEditionXmlWriter).GetConstructors()).GetParameters()[13];
        Assert.Equal("nmTokenContent", option.Name);
        Assert.Equal(typeof(bool), option.ParameterType);
        Assert.True(option.IsOptional);
        Assert.Equal(false, option.DefaultValue);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-name")]
    [InlineData(".name")]
    [InlineData("\u0300name")]
    [InlineData("\u00B7name")]
    [InlineData(":unbound::name:")]
    [InlineData("é_9")]
    public void Common_subset_matches_actual_native_lexical_writer_reader_and_schema_datatype(string token)
    {
        var sink = new Sink();
        using var writer = new FifthEditionXmlWriter(sink, nmTokenContent: true);
        writer.WriteStartElement("r"); writer.WriteNmToken(token); writer.WriteEndElement();
        var text = new StringBuilder();
        using (var native = XmlWriter.Create(text, new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            native.WriteStartElement("r"); native.WriteNmToken(token); native.WriteEndElement();
        }
        Assert.Equal("<r>" + token + "</r>", text.ToString());
        Wire(sink, text.ToString());
        using var reader = XmlReader.Create(new StringReader(Encoding.UTF8.GetString(sink.Buffer.WrittenSpan)),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        reader.MoveToContent();
        Assert.Equal(token, reader.ReadElementContentAsString());
        Assert.False(reader.Read());
        // This is a real XSD datatype check, not a DTD-validity inference.
        var names = new NameTable();
        var datatype = XmlSchemaType.GetBuiltInSimpleType(XmlTypeCode.NmToken).Datatype!;
        Assert.Equal(token, Assert.IsType<string>(datatype.ParseValue(token, names, new XmlNamespaceManager(names))));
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

    [Theory]
    [MemberData(nameof(FifthEditionBoundaries))]
    public void Edition_scoped_namechar_boundaries_are_literal_not_native_typed_claims(string token)
    {
        var sink = new Sink();
        using var writer = new FifthEditionXmlWriter(sink, nmTokenContent: true);
        writer.WriteStartElement("r"); writer.WriteNmToken(token); writer.WriteEndElement();
        Wire(sink, "<r>" + token + "</r>");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Colons_are_literal_without_namespace_lookup_and_content_does_not_form_a_fence(bool namespaces)
    {
        var sink = new Sink();
        using var writer = new FifthEditionXmlWriter(sink, namespaceAware: namespaces, nmTokenContent: true);
        writer.WriteStartElement("r"); writer.WriteNmToken(":missing::p:");
        Assert.Equal(CoreXmlWriteState.Content, writer.WriteState);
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

    [Theory]
    [MemberData(nameof(InvalidTokens))]
    public void Entire_token_is_validated_before_start_commit_or_sink_access(string? token) => RejectToken(token);

    [Fact]
    public void Malformed_utf16_is_rejected_before_start_commit()
    {
        // Keep ill-formed strings out of test-case serialization (U+FFFD is a valid NameChar).
        foreach (string token in new[] { "\uD800", "\uDC00", "a\uD800z", "\uDC00\uD800" }) RejectToken(token);
    }

    private static void RejectToken(string? token)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, nmTokenContent: true);
        writer.WriteStartElement("r");
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        Assert.IsAssignableFrom<ArgumentException>(Xunit.Record.Exception(() => writer.WriteNmToken(token!)));
        Unchanged(sink, before, calls); Faulted(writer, sink);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Default_and_explicit_false_reject(bool explicitFalse)
    {
        var sink = new Sink();
        var writer = explicitFalse ? new FifthEditionXmlWriter(sink, nmTokenContent: false) : new FifthEditionXmlWriter(sink);
        writer.WriteStartElement("r");
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        Assert.Throws<NotSupportedException>(() => writer.WriteNmToken("a"));
        Unchanged(sink, before, calls); Faulted(writer, sink);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Requires_active_element_and_no_pending_attribute(int position)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, nmTokenContent: true);
        if (position != 0) writer.WriteStartElement("r");
        if (position == 1) writer.WriteStartAttribute("a");
        if (position == 2) writer.WriteEndElement();
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        Assert.Throws<InvalidOperationException>(() => writer.WriteNmToken("a"));
        Unchanged(sink, before, calls); Faulted(writer, sink);
    }

    [Fact]
    public void Successful_token_commits_start_tag_and_seals_attributes()
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, nmTokenContent: true);
        writer.WriteStartElement("r"); writer.WriteNmToken("0");
        Assert.Equal(CoreXmlWriteState.Content, writer.WriteState); Wire(sink, "<r>0");
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        Assert.Throws<InvalidOperationException>(() => writer.WriteStartAttribute("late"));
        Unchanged(sink, before, calls); Faulted(writer, sink);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void Even_empty_or_complete_base64_sequences_fence_nmToken(int count)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, base64Content: true, nmTokenContent: true);
        writer.WriteStartElement("r"); writer.WriteBase64(new byte[] { 1, 2, 3 }, 0, count);
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        Assert.Throws<InvalidOperationException>(() => writer.WriteNmToken("a"));
        Unchanged(sink, before, calls); Faulted(writer, sink);
    }

    [Fact]
    public void Name_bound_counts_utf16_units_while_document_bound_counts_utf8_bytes()
    {
        const string token = "\U00010000"; // two UTF-16 units, four UTF-8 bytes
        var sink = new Sink();
        using (var writer = new FifthEditionXmlWriter(sink, maxNameLength: 2, maxDocumentBytes: 11, nmTokenContent: true))
        { writer.WriteStartElement("r"); writer.WriteNmToken(token); writer.WriteEndElement(); }
        Wire(sink, "<r>" + token + "</r>");
        var shortName = new Sink();
        var rejected = new FifthEditionXmlWriter(shortName, maxNameLength: 1, nmTokenContent: true);
        rejected.WriteStartElement("r");
        byte[] before = shortName.Buffer.WrittenSpan.ToArray(); int calls = shortName.Calls;
        Assert.IsAssignableFrom<ArgumentException>(Xunit.Record.Exception(() => rejected.WriteNmToken(token)));
        Unchanged(shortName, before, calls); Faulted(rejected, shortName);
        var shortBytes = new Sink();
        var limited = new FifthEditionXmlWriter(shortBytes, maxNameLength: 2, maxDocumentBytes: 10, nmTokenContent: true);
        limited.WriteStartElement("r"); limited.WriteNmToken(token);
        Assert.Throws<InvalidOperationException>(() => limited.WriteEndElement());
        Assert.InRange(shortBytes.Buffer.WrittenCount, 0, 10); Faulted(limited, shortBytes);
        var contentBytes = new Sink();
        var contentLimited = new FifthEditionXmlWriter(contentBytes, maxNameLength: 2, maxDocumentBytes: 6, nmTokenContent: true);
        contentLimited.WriteStartElement("r");
        Assert.Throws<InvalidOperationException>(() => contentLimited.WriteNmToken(token));
        Assert.InRange(contentBytes.Buffer.WrittenCount, 0, 6); Faulted(contentLimited, contentBytes);
    }

    private static void Wire(Sink sink, string expected) =>
        Assert.Equal(Encoding.UTF8.GetBytes(expected), sink.Buffer.WrittenSpan.ToArray());

    private static void Unchanged(Sink sink, byte[] before, int calls)
    {
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray()); Assert.Equal(calls, sink.Calls);
    }

    private static void Faulted(FifthEditionXmlWriter writer, Sink sink)
    {
        Assert.Equal(CoreXmlWriteState.Error, writer.WriteState);
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        Assert.Throws<InvalidOperationException>(() => writer.WriteNmToken("late"));
        Assert.Throws<InvalidOperationException>(() => writer.Flush());
        writer.Close(); writer.Close();
        Assert.Equal(CoreXmlWriteState.Closed, writer.WriteState); Unchanged(sink, before, calls);
        Assert.False(sink.Disposed);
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
