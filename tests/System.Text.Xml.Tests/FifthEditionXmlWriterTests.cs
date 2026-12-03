using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Internal.Writer;
using System.Xml;
using Xunit;
using TokenReader = System.Text.Xml.Utf8XmlReader;

namespace SystemTextXml.Tests;

public sealed class FifthEditionXmlWriterTests
{
    // Literal XML 1.0 Fifth Edition names, not names certified by native XmlConvert.
    [Theory]
    [InlineData("\u037F", "\u200C")]
    [InlineData("\u200C", "\u037F")]
    [InlineData("\U00010000", "\U000EFFFF")]
    [InlineData("\U000EFFFF", "\U00010000")]
    public void Literal_wire_and_both_readers_preserve_element_and_attribute_spelling(string element, string attribute)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new FifthEditionXmlWriter(sink);
        writer.WriteStartElement(null, element, null);
        writer.WriteStartAttribute(null, attribute, null);
        writer.WriteString("first");
        writer.WriteString("<&\"");
        writer.WriteEndAttribute();
        writer.WriteString("é😀<&>");
        writer.WriteStartElement(null, attribute, null);
        writer.WriteAttributeString(element, "second");
        writer.WriteFullEndElement();
        writer.WriteEndElement();
        writer.Flush();

        string literal = $"<{element} {attribute}=\"first&lt;&amp;&quot;\">é😀&lt;&amp;&gt;<{attribute} {element}=\"second\"></{attribute}></{element}>";
        byte[] bytes = sink.WrittenSpan.ToArray();
        Assert.Equal(Encoding.UTF8.GetBytes(literal), bytes);
        using var reader = new CandidateXmlReader(new StringReader(Encoding.UTF8.GetString(bytes)), bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(reader.Read());
        Assert.Equal(element, reader.Name);
        Assert.Equal("first<&\"", reader.GetAttribute(attribute));
        Assert.True(reader.Read());
        Assert.Equal("é😀<&>", reader.Value);
        Assert.True(reader.Read());
        Assert.Equal(attribute, reader.Name);
        Assert.Equal("second", reader.GetAttribute(element));
        Assert.False(reader.IsEmptyElement);
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
        Assert.Equal(attribute, reader.Name);
        Assert.True(reader.Read());
        Assert.Equal(element, reader.Name);
        Assert.False(reader.Read());

        // Every split includes splits inside four-byte name scalars.
        for (int split = 0; split <= bytes.Length; split++)
        {
            var tokens = new TokenReader();
            var actual = tokens.Feed(bytes.AsSpan(0, split), false, out int first).ToList();
            actual.AddRange(tokens.Feed(bytes.AsSpan(split), true, out int second));
            Assert.Equal(split, first);
            Assert.Equal(bytes.Length - split, second);
            Assert.Equal(new[] {
                new TokenReader.Token(TokenReader.TokenKind.StartElement, element, ""),
                new TokenReader.Token(TokenReader.TokenKind.Attribute, attribute, "first<&\""),
                new TokenReader.Token(TokenReader.TokenKind.Text, "", "é😀<&>"),
                new TokenReader.Token(TokenReader.TokenKind.StartElement, attribute, ""),
                new TokenReader.Token(TokenReader.TokenKind.Attribute, element, "second"),
                new TokenReader.Token(TokenReader.TokenKind.EndElement, attribute, ""),
                new TokenReader.Token(TokenReader.TokenKind.EndElement, element, "") }, actual.ToArray());
        }
    }

    [Theory]
    [InlineData("\u037F")]
    [InlineData("\U00010000")]
    public void Native_metadata_rejects_names_that_token_routes_preserve(string name)
    {
        Assert.Throws<System.Xml.XmlException>(() => System.Xml.XmlConvert.VerifyNCName(name));
        var metadata = new System.Text.Xml.Serialization.Metadata.XmlTypeInfo(
            typeof(object), name, () => new object(), []);
        Assert.Equal(name, metadata.RootName.Name);
        foreach (var kind in new[] { System.Text.Xml.Serialization.Metadata.XmlMemberKind.Element,
            System.Text.Xml.Serialization.Metadata.XmlMemberKind.Attribute })
        {
            var property = new System.Text.Xml.Serialization.Metadata.XmlPropertyInfo(
                name, typeof(int), _ => 1, null, kind);
            Assert.Equal(name, property.Name);
            Assert.Equal(kind, property.Kind);
        }

        using (var native = XmlWriter.Create(new StringBuilder(), new XmlWriterSettings { OmitXmlDeclaration = true }))
            Assert.ThrowsAny<ArgumentException>(() => native.WriteStartElement(name));
        using (var native = XmlWriter.Create(new StringBuilder(), new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            native.WriteStartElement("r");
            Assert.ThrowsAny<ArgumentException>(() => native.WriteStartAttribute(name));
        }

        // Same literal names, no native validation/normalization as the positive oracle.
        Literal_wire_and_both_readers_preserve_element_and_attribute_spelling(name, name);
    }

    [Fact]
    public void Native_rejection_is_a_negative_control_not_the_name_oracle()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var candidate = new FifthEditionXmlWriter(sink);
        candidate.WriteStartElement("\U00010000");
        candidate.WriteAttributeString("\U00010001", "v");
        candidate.WriteEndElement();
        candidate.Flush();
        Assert.Equal(Encoding.UTF8.GetBytes("<\U00010000 \U00010001=\"v\"/>"), sink.WrittenSpan.ToArray());
        using var native = XmlWriter.Create(new StringBuilder(), new XmlWriterSettings { OmitXmlDeclaration = true });
        Assert.ThrowsAny<ArgumentException>(() => native.WriteStartElement("\U00010000"));
    }

    [Fact]
    public void Empty_and_full_end_elements_have_distinct_literal_bytes()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new FifthEditionXmlWriter(sink);
        Assert.Equal(CoreXmlWriteState.Start, writer.WriteState);
        writer.WriteStartElement("r");
        Assert.Equal(CoreXmlWriteState.Element, writer.WriteState);
        writer.WriteStartElement("empty"); writer.WriteEndElement();
        writer.WriteStartElement("full"); writer.WriteFullEndElement();
        writer.WriteEndElement(); writer.Flush();
        Assert.Equal("<r><empty/><full></full></r>"u8.ToArray(), sink.WrittenSpan.ToArray());
    }

    [Fact]
    public void Attribute_fragments_and_text_preserve_XML_values()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new FifthEditionXmlWriter(sink);
        writer.WriteStartElement("r");
        writer.WriteStartAttribute("a");
        Assert.Equal(CoreXmlWriteState.Attribute, writer.WriteState);
        writer.WriteString("\r\n"); writer.WriteString("\t<&\"é😀"); writer.WriteEndAttribute();
        writer.WriteString("\r\n\t<&>é😀"); writer.WriteFullEndElement(); writer.Flush();
        Assert.Equal(Encoding.UTF8.GetBytes("<r a=\"&#xD;&#xA;&#x9;&lt;&amp;&quot;é😀\">&#xD;\n\t&lt;&amp;&gt;é😀</r>"), sink.WrittenSpan.ToArray());
        using var reader = new CandidateXmlReader(new StringReader(Encoding.UTF8.GetString(sink.WrittenSpan)), bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(reader.Read()); Assert.Equal("\r\n\t<&\"é😀", reader.GetAttribute("a"));
        Assert.True(reader.Read()); Assert.Equal("\r\n\t<&>é😀", reader.Value);
    }

    [Theory]
    [InlineData("1bad")]
    [InlineData("a:b")]
    [InlineData("")]
    [InlineData("\u037E")]
    [InlineData("\U000F0000")]
    public void Invalid_element_and_attribute_names_fail(string name)
    {
        Reject(w => w.WriteStartElement(name));
        Reject(w => { w.WriteStartElement("r"); w.WriteStartAttribute(name); });
    }

    [Fact]
    public void Invalid_UTF16_and_XML_values_fail()
    {
        foreach (string value in new[] { "\0", "\u0001", "\uFFFE", new string('\uD800', 1), new string('\uDC00', 1) })
        {
            Reject(w => w.WriteStartElement(value));
            Reject(w => { w.WriteStartElement("r"); w.WriteString(value); });
            Reject(w => { w.WriteStartElement("r"); w.WriteStartAttribute("a"); w.WriteString(value); w.WriteEndAttribute(); });
        }
    }

    [Fact]
    public void Namespace_and_qualified_name_misuse_and_raw_are_rejected()
    {
        Reject(w => w.WriteStartElement("p", "r", ""));
        Reject(w => w.WriteStartElement("", "r", "urn:n"));
        Reject(w => { w.WriteStartElement("r"); w.WriteStartAttribute("p", "a", ""); });
        Reject(w => { w.WriteStartElement("r"); w.WriteStartAttribute("", "a", "urn:n"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("xmlns", "urn:n"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteQualifiedName("a", "urn:n"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteRaw("<escape/>"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteRaw("<escape/>".ToCharArray(), 0, 9); });
    }

    [Fact]
    public void Structural_errors_are_terminal()
    {
        Reject(w => w.WriteEndElement());
        Reject(w => w.WriteStartAttribute("a"));
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("a", "1"); w.WriteAttributeString("a", "2"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteString("text"); w.WriteStartAttribute("a"); });
        Reject(w => { w.WriteStartElement("r"); w.WriteEndElement(); w.WriteStartElement("second"); });
    }

    [Fact]
    public void Exact_budgets_accept_and_one_over_fails()
    {
        var sink = new ArrayBufferWriter<byte>();
        using (var writer = new FifthEditionXmlWriter(sink, maxDepth: 1, maxNameLength: 2, maxAttributes: 1, maxDocumentBytes: 12))
        {
            writer.WriteStartElement("éa"); writer.WriteAttributeString("a", "v"); writer.WriteEndElement(); writer.Flush();
        }
        Assert.Equal(Encoding.UTF8.GetBytes("<éa a=\"v\"/>"), sink.WrittenSpan.ToArray());
        Reject(w => { w.WriteStartElement("r"); w.WriteStartElement("c"); }, depth: 1);
        Reject(w => w.WriteStartElement("abc"), name: 2);
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("abc", "v"); }, name: 2);
        Reject(w => { w.WriteStartElement("r"); w.WriteAttributeString("a", "1"); w.WriteAttributeString("b", "2"); }, attributes: 1);
        Reject(w => { w.WriteStartElement("éa"); w.WriteAttributeString("a", "v"); w.WriteEndElement(); w.Flush(); }, bytes: 11);
    }

    [Fact]
    public void Constructor_rejects_null_and_nonpositive_budgets()
    {
        Assert.Throws<ArgumentNullException>(() => new FifthEditionXmlWriter(null!));
        var sink = new ArrayBufferWriter<byte>();
        foreach (int invalid in new[] { 0, -1 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new FifthEditionXmlWriter(sink, maxDepth: invalid));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FifthEditionXmlWriter(sink, maxNameLength: invalid));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FifthEditionXmlWriter(sink, maxAttributes: invalid));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FifthEditionXmlWriter(sink, maxDocumentBytes: invalid));
        }
        Assert.Empty(sink.WrittenSpan.ToArray());
    }

    [Fact]
    public void Close_and_flush_leave_the_borrowed_sink_usable()
    {
        var sink = new BorrowedSink();
        var writer = new FifthEditionXmlWriter(sink);
        writer.WriteStartElement("r"); writer.WriteString("v"); writer.WriteEndElement();
        writer.Flush();
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        writer.Flush(); Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        writer.Close(); writer.Close();
        Assert.Equal(CoreXmlWriteState.Closed, writer.WriteState);
        Assert.False(sink.Disposed);
        Assert.Throws<InvalidOperationException>(() => writer.WriteStartElement("late"));
        sink.GetSpan(1)[0] = (byte)'!'; sink.Advance(1);
        Assert.Equal("<r>v</r>!"u8.ToArray(), sink.Buffer.WrittenSpan.ToArray());
    }

    private static void Reject(Action<FifthEditionXmlWriter> operation, int depth = 64, int name = 256, int attributes = 64, int bytes = 1048576)
    {
        var sink = new ArrayBufferWriter<byte>();
        var writer = new FifthEditionXmlWriter(sink, depth, name, attributes, bytes);
        // Error categories differ between unsupported, argument and structural failures.
        var error = Xunit.Record.Exception(() => operation(writer));
        Assert.True(error is ArgumentException or InvalidOperationException or NotSupportedException or FormatException,
            $"Expected a contract rejection, got {error?.GetType().FullName ?? "no exception"}.");
        Assert.Equal(CoreXmlWriteState.Error, writer.WriteState);
        byte[] before = sink.WrittenSpan.ToArray();
        Assert.Throws<InvalidOperationException>(() => writer.WriteStartElement("after"));
        Assert.Equal(before, sink.WrittenSpan.ToArray());
        writer.Close();
        Assert.Equal(CoreXmlWriteState.Closed, writer.WriteState);
    }

    private sealed class BorrowedSink : IBufferWriter<byte>, IDisposable
    {
        public ArrayBufferWriter<byte> Buffer { get; } = new();
        public bool Disposed { get; private set; }
        public void Advance(int count) => Buffer.Advance(count);
        public Memory<byte> GetMemory(int sizeHint = 0) => Buffer.GetMemory(sizeHint);
        public Span<byte> GetSpan(int sizeHint = 0) => Buffer.GetSpan(sizeHint);
        public void Dispose() => Disposed = true;
    }
}
