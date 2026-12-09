using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Internal.Writer;
using System.Xml;
using System.Xml.Serialization;
using Xunit;
using FrameworkSerializer = System.Xml.Serialization.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class FifthEditionBase64ContentTests
{
    [XmlRoot("binary")]
    public sealed class BinaryModel
    {
        [XmlElement("data", DataType = "base64Binary")]
        public byte[] Data { get; set; } = Array.Empty<byte>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void All_small_three_way_splits_match_the_framework_conversion(bool fullEnd)
    {
        for (int length = 0; length <= 12; length++)
        for (int first = 0; first <= length; first++)
        for (int second = first; second <= length; second++)
        {
            byte[] bytes = Bytes(length);
            var sink = new Sink();
            var writer = new FifthEditionXmlWriter(sink, base64Content: true);
            writer.WriteStartElement("r");
            writer.WriteBase64(bytes, 0, first);
            writer.Flush();
            writer.WriteBase64(bytes, first, second - first);
            writer.WriteBase64(bytes, second, length - second);
            if (fullEnd) writer.WriteFullEndElement(); else writer.WriteEndElement();
            AssertWire(sink, "<r>" + Convert.ToBase64String(bytes) + "</r>");
            AssertBorrowed(writer, sink);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Flush_and_lookup_do_not_finalize_pending_tail(int tail)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, namespaceAware: true, base64Content: true);
        writer.WriteStartElement("p", "r", "urn:test");
        byte[] bytes = Bytes(6 + tail);
        writer.WriteBase64(bytes, 0, tail);
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        int calls = sink.Calls;
        writer.Flush(); writer.Flush();
        Assert.Equal("p", writer.LookupPrefix("urn:test"));
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        Assert.Equal(calls, sink.Calls);
        writer.WriteBase64(bytes, tail, 6);
        writer.WriteEndElement();
        AssertWire(sink, "<p:r xmlns:p=\"urn:test\">" + Convert.ToBase64String(bytes) + "</p:r>");
        AssertBorrowed(writer, sink);
    }

    [Fact]
    public void Large_offset_slices_are_consumed_before_return_and_use_bounded_sink_blocks()
    {
        byte[] expected = Bytes(180013);
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, base64Content: true);
        writer.WriteStartElement("r");
        int offset = 0;
        foreach (int size in new[] { 1, 2, 32771, 65537, 81702 })
        {
            byte[] slice = new byte[size + 17];
            expected.AsSpan(offset, size).CopyTo(slice.AsSpan(7));
            writer.WriteBase64(slice, 7, size);
            Array.Fill(slice, (byte)255);
            offset += size;
        }
        Assert.Equal(expected.Length, offset);
        writer.WriteEndElement();
        AssertWire(sink, "<r>" + Convert.ToBase64String(expected) + "</r>");
        // A full-input encoding would request hundreds of KB from this sink.
        Assert.InRange(sink.MaxHint, 1, 4096);
        AssertBorrowed(writer, sink);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Closing_an_active_sequence_never_emits_the_tail(bool dispose)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, base64Content: true);
        writer.WriteStartElement("r"); writer.WriteBase64(new byte[] { 1 }, 0, 1);
        var before = sink.Buffer.WrittenSpan.ToArray();
        Assert.Throws<InvalidOperationException>(() => { if (dispose) writer.Dispose(); else writer.Close(); });
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        Assert.Equal(CoreXmlWriteState.Closed, writer.WriteState);
        writer.Close(); Assert.False(sink.Disposed);
    }

    [Theory]
    [InlineData("<s/>", false)]
    [InlineData("<s x='1'/>", true)]
    public void Inherited_copy_only_reaches_the_fence_if_it_dispatches_a_write(string xml, bool writes)
    {
        using var source = new CandidateXmlReader(new StringReader(xml), historicalExperimentalSemantics: true);
        source.MoveToContent();
        var sink = new Sink();
        using var writer = new FifthEditionXmlWriter(sink, base64Content: true);
        writer.WriteStartElement("r"); writer.WriteBase64(new byte[] { 1 }, 0, 1);
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        if (writes)
        {
            Assert.Throws<InvalidOperationException>(() => writer.WriteAttributes(source, false));
            Assert.Equal(CoreXmlWriteState.Error, writer.WriteState);
            Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        }
        else
        {
            writer.WriteAttributes(source, false);
            Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
            writer.WriteEndElement(); AssertWire(sink, "<r>AQ==</r>");
        }
    }

    [Fact]
    public void Binary_suffix_after_text_and_child_markup_has_its_own_padding()
    {
        var sink = new Sink();
        using var writer = new FifthEditionXmlWriter(sink, base64Content: true);
        writer.WriteStartElement("r"); writer.WriteString("before"); writer.WriteStartElement("c"); writer.WriteEndElement();
        writer.WriteBase64(new byte[] { 1 }, 0, 1);
        writer.WriteEndElement();
        AssertWire(sink, "<r>before<c/>AQ==</r>");
    }

    [Fact]
    public void Ending_an_element_finalizes_only_its_own_sequence()
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, base64Content: true);
        writer.WriteStartElement("r");
        writer.WriteStartElement("a");
        writer.WriteBase64(new byte[] { 1 }, 0, 1);
        writer.WriteEndElement();
        writer.WriteStartElement("b");
        writer.WriteBase64(new byte[] { 2, 3 }, 0, 2);
        writer.WriteFullEndElement();
        writer.WriteString("after");
        writer.WriteEndElement();
        AssertWire(sink, "<r><a>AQ==</a><b>AgM=</b>after</r>");
        AssertBorrowed(writer, sink);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Default_and_explicit_false_refuse_nonempty_base64(bool explicitFalse)
    {
        var sink = new Sink();
        var writer = explicitFalse ? new FifthEditionXmlWriter(sink, base64Content: false)
            : new FifthEditionXmlWriter(sink);
        writer.WriteStartElement("r");
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        int calls = sink.Calls;
        Assert.Throws<NotSupportedException>(() => writer.WriteBase64(new byte[] { 1 }, 0, 1));
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        Assert.Equal(calls, sink.Calls);
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(0)] // Before root.
    [InlineData(1)] // Attribute.
    [InlineData(2)] // After root.
    public void Even_zero_count_requires_element_content(int position)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, base64Content: true);
        if (position != 0) writer.WriteStartElement("r");
        if (position == 1) writer.WriteStartAttribute("a");
        if (position == 2) writer.WriteEndElement();
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        int calls = sink.Calls;
        Assert.Throws<InvalidOperationException>(() => writer.WriteBase64(Array.Empty<byte>(), 0, 0));
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        Assert.Equal(calls, sink.Calls);
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Sequence_started_even_by_zero_rejects_other_data_and_markup(int count)
    {
        Action<FifthEditionXmlWriter>[] forbidden =
        {
            w => w.WriteString(""), w => w.WriteString("text"),
            w => w.WriteWhitespace(" "), w => w.WriteChars(new[] { 'x' }, 0, 1),
            w => w.WriteRaw("42"), w => w.WriteCData("x"),
            w => w.WriteComment("x"), w => w.WriteProcessingInstruction("p", "x"),
            w => w.WriteStartElement("child"), w => w.WriteStartAttribute("a"),
            w => w.WriteCharEntity('x'), w => w.WriteEntityRef("amp"),
            w => w.WriteQualifiedName("x", ""), w => w.WriteEndDocument()
        };
        foreach (var operation in forbidden)
        {
            var sink = new Sink();
            var writer = new FifthEditionXmlWriter(sink, namespaceAware: true,
                documentOperations: true, scalarRawText: true, qualifiedNameContent: true, base64Content: true);
            writer.WriteStartElement("r");
            writer.WriteBase64(new byte[] { 1, 2 }, 0, count);
            byte[] before = sink.Buffer.WrittenSpan.ToArray();
            int calls = sink.Calls;
            Assert.NotNull(Xunit.Record.Exception(() => operation(writer)));
            Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
            Assert.Equal(calls, sink.Calls);
            AssertFaulted(writer, sink);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Invalid_segments_fault_before_output_or_sink_access(int invalid)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, base64Content: true);
        writer.WriteStartElement("r");
        writer.WriteBase64(new byte[] { 42 }, 0, 1);
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        int calls = sink.Calls;
        byte[]? bytes = invalid == 0 ? null : new byte[3];
        int index = invalid == 1 ? -1 : invalid == 3 ? 4 : invalid == 4 ? int.MaxValue : 0;
        int count = invalid == 2 ? -1 : 1;
        Assert.IsAssignableFrom<ArgumentException>(Xunit.Record.Exception(() => writer.WriteBase64(bytes!, index, count)));
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        Assert.Equal(calls, sink.Calls);
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Encoded_bytes_and_final_tail_count_toward_document_quota(int length)
    {
        byte[] bytes = Bytes(length);
        string wire = "<r>" + Convert.ToBase64String(bytes) + "</r>";
        var exact = new Sink();
        var writer = new FifthEditionXmlWriter(exact, maxDocumentBytes: wire.Length, base64Content: true);
        writer.WriteStartElement("r");
        writer.WriteBase64(bytes, 0, length);
        writer.WriteEndElement();
        AssertWire(exact, wire);
        AssertBorrowed(writer, exact);

        // Leave room for complete triplets but not for padding a pending tail.
        int budget = 3 + (length / 3) * 4 + (length % 3 == 0 ? 3 : 0);
        var limited = new Sink();
        var rejected = new FifthEditionXmlWriter(limited, maxDocumentBytes: budget, base64Content: true);
        rejected.WriteStartElement("r");
        rejected.WriteBase64(bytes, 0, length);
        Assert.Throws<InvalidOperationException>(() => rejected.WriteEndElement());
        Assert.True(limited.Buffer.WrittenCount <= budget);
        AssertFaulted(rejected, limited);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sink_reentry_is_sticky_even_if_callback_catches_it(bool advance)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, base64Content: true);
        writer.WriteStartElement("r");
        sink.Callback = onAdvance =>
        {
            if (onAdvance == advance)
                Assert.Throws<InvalidOperationException>(() => writer.WriteBase64(new byte[] { 1 }, 0, 1));
        };
        Assert.Throws<InvalidOperationException>(() => writer.WriteBase64(Bytes(600), 0, 600));
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sink_failure_preserves_primary_exception(bool advance)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, base64Content: true);
        writer.WriteStartElement("r");
        var primary = new IOException("base64 sink");
        sink.Callback = onAdvance => { if (onAdvance == advance) throw primary; };
        Assert.Same(primary, Xunit.Record.Exception(() => writer.WriteBase64(Bytes(600), 0, 600)));
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4097)]
    public void Real_framework_serializer_writes_byte_property_and_reads_back_typed_bytes(int length)
    {
        byte[] bytes = Bytes(length);
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, namespaceAware: true, documentOperations: true,
            scalarRawText: true, explicitNamespaceDeclarations: true, base64Content: true);
        var serializer = new FrameworkSerializer(typeof(BinaryModel));
        serializer.Serialize(new CoreXmlFrameworkWriter(writer), new BinaryModel { Data = bytes }, EmptyNamespaces());
        writer.WriteEndDocument();
        const string declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>";
        string body = "<binary><data>" + Convert.ToBase64String(bytes) + "</data></binary>";
        // Framework serializer implementations may skip WriteBase64 for an empty array.
        if (length == 0)
            Assert.Contains(Encoding.UTF8.GetString(sink.Buffer.WrittenSpan),
                new[] { declaration + body, declaration + "<binary><data/></binary>" }, StringComparer.Ordinal);
        else
            AssertWire(sink, declaration + body);
        using var input = new MemoryStream(sink.Buffer.WrittenSpan.ToArray());
        var read = Assert.IsType<BinaryModel>(serializer.Deserialize(input));
        Assert.Equal(bytes, read.Data);
        AssertBorrowed(writer, sink);
    }

    [Fact]
    public void Real_framework_serializer_refuses_nonempty_byte_property_without_opt_in()
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, namespaceAware: true, documentOperations: true,
            scalarRawText: true, explicitNamespaceDeclarations: true);
        var error = Assert.Throws<InvalidOperationException>(() =>
            new FrameworkSerializer(typeof(BinaryModel)).Serialize(new CoreXmlFrameworkWriter(writer),
                new BinaryModel { Data = Bytes(7) }, EmptyNamespaces()));
        Assert.IsType<NotSupportedException>(error.InnerException);
        Assert.DoesNotContain(Convert.ToBase64String(Bytes(7)), Encoding.UTF8.GetString(sink.Buffer.WrittenSpan));
        AssertFaulted(writer, sink);
    }

    private static byte[] Bytes(int length) => Enumerable.Range(0, length).Select(i => (byte)(i * 73 + 19)).ToArray();

    private static XmlSerializerNamespaces EmptyNamespaces()
    {
        var namespaces = new XmlSerializerNamespaces();
        namespaces.Add("", "");
        return namespaces;
    }

    private static void AssertWire(Sink sink, string expected) =>
        Assert.Equal(Encoding.UTF8.GetBytes(expected), sink.Buffer.WrittenSpan.ToArray());

    private static void AssertFaulted(FifthEditionXmlWriter writer, Sink sink)
    {
        Assert.Equal(CoreXmlWriteState.Error, writer.WriteState);
        int calls = sink.Calls;
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        Assert.Throws<InvalidOperationException>(() => writer.WriteBase64(Array.Empty<byte>(), 0, 0));
        Assert.Throws<InvalidOperationException>(() => writer.Flush());
        writer.Close(); writer.Close();
        Assert.Equal(CoreXmlWriteState.Closed, writer.WriteState);
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        Assert.Equal(calls, sink.Calls);
        Assert.False(sink.Disposed);
        sink.Callback = null;
        sink.GetSpan(1)[0] = 42; sink.Advance(1);
        Assert.Equal(before.Length + 1, sink.Buffer.WrittenCount);
    }

    private static void AssertBorrowed(FifthEditionXmlWriter writer, Sink sink)
    {
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        int calls = sink.Calls;
        writer.Flush(); writer.Close(); writer.Close();
        Assert.Equal(CoreXmlWriteState.Closed, writer.WriteState);
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        Assert.Equal(calls, sink.Calls);
        Assert.False(sink.Disposed);
        sink.GetSpan(1)[0] = 42; sink.Advance(1);
        Assert.Equal(before.Length + 1, sink.Buffer.WrittenCount);
    }

    private sealed class Sink : IBufferWriter<byte>, IDisposable
    {
        internal readonly ArrayBufferWriter<byte> Buffer = new();
        internal Action<bool>? Callback;
        internal int Calls, MaxHint;
        internal bool Disposed;
        public Span<byte> GetSpan(int sizeHint = 0)
        {
            Calls++; MaxHint = Math.Max(MaxHint, sizeHint); Callback?.Invoke(false);
            return Buffer.GetSpan(sizeHint);
        }
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            Calls++; MaxHint = Math.Max(MaxHint, sizeHint); Callback?.Invoke(false);
            return Buffer.GetMemory(sizeHint);
        }
        public void Advance(int count)
        {
            Calls++; Callback?.Invoke(true); Buffer.Advance(count);
        }
        public void Dispose() => Disposed = true;
    }
}
