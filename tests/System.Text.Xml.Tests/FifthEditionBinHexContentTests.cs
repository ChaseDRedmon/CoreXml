using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Experimental.Writer;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class FifthEditionBinHexContentTests
{
    [Fact]
    public void Binhex_switch_retains_its_original_position_and_optional_false_default()
    {
        var parameters = Assert.Single(typeof(FifthEditionXmlWriter).GetConstructors()).GetParameters();
        var option = parameters[12];
        Assert.Equal("binHexContent", option.Name);
        Assert.Equal(typeof(bool), option.ParameterType);
        Assert.True(option.IsOptional);
        Assert.Equal(false, option.DefaultValue);
    }

    [Fact]
    public void All_small_three_way_splits_encode_independently_without_padding()
    {
        for (int length = 0; length <= 8; length++)
        for (int first = 0; first <= length; first++)
        for (int second = first; second <= length; second++)
        {
            byte[] bytes = Bytes(length);
            var sink = new Sink();
            var writer = new FifthEditionXmlWriter(sink, binHexContent: true);
            writer.WriteStartElement("r");
            writer.WriteBinHex(bytes, 0, first);
            writer.WriteBinHex(bytes, first, second - first);
            writer.WriteBinHex(bytes, second, length - second);
            writer.WriteEndElement();
            AssertWire(sink, "<r>" + Convert.ToHexString(bytes) + "</r>");
            AssertDecoded(sink, bytes);
            AssertBorrowed(writer, sink);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(17)]
    [InlineData(2048)]
    [InlineData(2049)]
    [InlineData(180013)]
    public void Offset_slices_match_literal_hex_and_real_native_writer_and_reader(int length)
    {
        byte[] expected = Bytes(length);
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, binHexContent: true);
        writer.WriteStartElement("r");
        using var nativeStream = new MemoryStream();
        using (var native = XmlWriter.Create(nativeStream, new XmlWriterSettings
        {
            OmitXmlDeclaration = true, Encoding = new UTF8Encoding(false), CloseOutput = false
        }))
        {
            native.WriteStartElement("r");
            for (int offset = 0; offset < length;)
            {
                int size = Math.Min(8197, length - offset);
                byte[] slice = new byte[size + 11];
                expected.AsSpan(offset, size).CopyTo(slice.AsSpan(7));
                writer.WriteBinHex(slice, 7, size);
                native.WriteBinHex(slice, 7, size);
                Array.Fill(slice, (byte)255); // Neither writer may retain the caller's slice.
                offset += size;
                writer.Flush();
            }
            writer.WriteEndElement();
            native.WriteEndElement();
        }
        AssertWire(sink, "<r>" + Convert.ToHexString(expected) + "</r>");
        Assert.Equal(nativeStream.ToArray(), sink.Buffer.WrittenSpan.ToArray());
        Assert.InRange(sink.MaxHint, 1, 4096);
        AssertDecoded(sink, expected);
        AssertBorrowed(writer, sink);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Empty_slice_commits_start_and_matches_native_content_state(bool fullEnd)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, binHexContent: true);
        var text = new StringBuilder();
        using var native = XmlWriter.Create(text, new XmlWriterSettings { OmitXmlDeclaration = true });
        writer.WriteStartElement("r"); native.WriteStartElement("r");
        writer.WriteBinHex(Array.Empty<byte>(), 0, 0);
        native.WriteBinHex(Array.Empty<byte>(), 0, 0);
        Assert.Equal(CoreXmlWriteState.Content, writer.WriteState);
        Assert.Equal((int)native.WriteState, (int)writer.WriteState);
        AssertWire(sink, "<r>");
        if (fullEnd) { writer.WriteFullEndElement(); native.WriteFullEndElement(); }
        else { writer.WriteEndElement(); native.WriteEndElement(); }
        native.Flush();
        AssertWire(sink, "<r></r>");
        // Both enter Content, but the native writer can still abbreviate the empty element.
        Assert.Equal(fullEnd ? "<r></r>" : "<r />", text.ToString());
        AssertDecoded(sink, Array.Empty<byte>());
        AssertBorrowed(writer, sink);
    }

    [Fact]
    public void Empty_slice_seals_attributes()
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, binHexContent: true);
        writer.WriteStartElement("r"); writer.WriteBinHex(Array.Empty<byte>(), 0, 0);
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        int calls = sink.Calls;
        Assert.Throws<InvalidOperationException>(() => writer.WriteStartAttribute("late"));
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray()); Assert.Equal(calls, sink.Calls);
        AssertFaulted(writer, sink);
    }

    [Fact]
    public void BinHex_is_not_a_sequence_fence_and_allows_normal_element_operations()
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, namespaceAware: true,
            qualifiedNameContent: true, binHexContent: true);
        writer.WriteStartElement("r"); writer.WriteString("before");
        writer.WriteBinHex(new byte[] { 0, 171, 255 }, 0, 3);
        writer.WriteString("after"); writer.WriteWhitespace(" ");
        writer.WriteChars(new[] { 'x' }, 0, 1); writer.WriteCData("data");
        writer.WriteComment("note"); writer.WriteProcessingInstruction("p", "v");
        writer.WriteQualifiedName("name", "");
        writer.WriteStartElement("c"); writer.WriteAttributeString("a", "v");
        writer.WriteBinHex(new byte[] { 16 }, 0, 1); writer.WriteFullEndElement();
        writer.WriteBinHex(new byte[] { 254 }, 0, 1); writer.WriteEndElement();
        AssertWire(sink, "<r>before00ABFFafter x<![CDATA[data]]><!--note--><?p v?>name<c a=\"v\">10</c>FE</r>");
        AssertBorrowed(writer, sink);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public void Default_and_explicit_false_reject_even_empty_binhex(bool explicitFalse, int count)
    {
        var sink = new Sink();
        var writer = explicitFalse ? new FifthEditionXmlWriter(sink, binHexContent: false) : new FifthEditionXmlWriter(sink);
        writer.WriteStartElement("r");
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        Assert.Throws<NotSupportedException>(() => writer.WriteBinHex(new byte[] { 1 }, 0, count));
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray()); Assert.Equal(calls, sink.Calls);
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Empty_slice_requires_active_element_without_pending_attribute(int position)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, binHexContent: true);
        if (position != 0) writer.WriteStartElement("r");
        if (position == 1) writer.WriteStartAttribute("a");
        if (position == 2) writer.WriteEndElement();
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        Assert.Throws<InvalidOperationException>(() => writer.WriteBinHex(Array.Empty<byte>(), 0, 0));
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray()); Assert.Equal(calls, sink.Calls);
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Entire_slice_is_validated_before_start_commit_or_sink_access(int invalid)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, binHexContent: true);
        writer.WriteStartElement("r");
        byte[]? bytes = invalid == 0 ? null : Bytes(4097);
        int index = invalid == 1 ? -1 : invalid == 3 ? 4098 : invalid == 4 ? int.MaxValue : 0;
        int count = invalid == 2 ? -1 : invalid == 5 ? 4098 : 1;
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        Assert.IsAssignableFrom<ArgumentException>(Xunit.Record.Exception(() => writer.WriteBinHex(bytes!, index, count)));
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray()); Assert.Equal(calls, sink.Calls);
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(3, 0)]
    [InlineData(3, 1)]
    public void Active_base64_rejects_binhex_including_empty(int base64Count, int hexCount)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, base64Content: true, binHexContent: true);
        writer.WriteStartElement("r"); writer.WriteBase64(Bytes(3), 0, base64Count);
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        Assert.Throws<InvalidOperationException>(() => writer.WriteBinHex(Bytes(1), 0, hexCount));
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray()); Assert.Equal(calls, sink.Calls);
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2049)]
    public void Encoded_content_and_end_tag_count_toward_document_quota(int length)
    {
        byte[] bytes = Bytes(length);
        string wire = "<r>" + Convert.ToHexString(bytes) + "</r>";
        var exact = new Sink();
        var writer = new FifthEditionXmlWriter(exact, maxDocumentBytes: wire.Length, binHexContent: true);
        writer.WriteStartElement("r"); writer.WriteBinHex(bytes, 0, length); writer.WriteEndElement();
        AssertWire(exact, wire); AssertDecoded(exact, bytes); AssertBorrowed(writer, exact);
        foreach (int budget in new[] { wire.Length - 1, 3 + length * 2 - 1 })
        {
            var sink = new Sink();
            var limited = new FifthEditionXmlWriter(sink, maxDocumentBytes: budget, binHexContent: true);
            limited.WriteStartElement("r");
            Assert.Throws<InvalidOperationException>(() => { limited.WriteBinHex(bytes, 0, length); limited.WriteEndElement(); });
            Assert.InRange(sink.Buffer.WrittenCount, 0, budget);
            AssertFaulted(limited, sink);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Sink_failure_or_caught_reentry_is_terminal(bool advance, bool reenter)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, binHexContent: true);
        writer.WriteStartElement("r");
        writer.WriteBinHex(Array.Empty<byte>(), 0, 0); // Exercise encoded output, not just tag commit.
        var primary = new IOException("binhex sink");
        sink.Callback = onAdvance =>
        {
            if (onAdvance != advance) return;
            if (reenter) Assert.Throws<InvalidOperationException>(() => writer.WriteBinHex(Array.Empty<byte>(), 0, 0));
            else throw primary;
        };
        var error = Xunit.Record.Exception(() => writer.WriteBinHex(Bytes(4097), 0, 4097));
        if (reenter) Assert.IsType<InvalidOperationException>(error); else Assert.Same(primary, error);
        AssertFaulted(writer, sink);
    }

    private static byte[] Bytes(int length) => Enumerable.Range(0, length).Select(i => (byte)(i * 73 + 19)).ToArray();
    private static void AssertWire(Sink sink, string expected) =>
        Assert.Equal(Encoding.UTF8.GetBytes(expected), sink.Buffer.WrittenSpan.ToArray());

    private static void AssertDecoded(Sink sink, byte[] expected)
    {
        using var stream = new MemoryStream(sink.Buffer.WrittenSpan.ToArray(), writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1048576
        });
        Assert.Equal(XmlNodeType.Element, reader.MoveToContent());
        var decoded = new ArrayBufferWriter<byte>();
        byte[] block = new byte[137];
        int count;
        while ((count = reader.ReadElementContentAsBinHex(block, 0, block.Length)) != 0)
        {
            Assert.True(decoded.WrittenCount + count <= expected.Length);
            block.AsSpan(0, count).CopyTo(decoded.GetSpan(count)); decoded.Advance(count);
        }
        Assert.Equal(expected, decoded.WrittenSpan.ToArray());
        Assert.False(reader.Read()); Assert.True(reader.EOF);
    }

    private static void AssertFaulted(FifthEditionXmlWriter writer, Sink sink)
    {
        Assert.Equal(CoreXmlWriteState.Error, writer.WriteState);
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        Assert.Throws<InvalidOperationException>(() => writer.WriteBinHex(Array.Empty<byte>(), 0, 0));
        Assert.Throws<InvalidOperationException>(() => writer.WriteString("later"));
        Assert.Throws<InvalidOperationException>(() => writer.Flush());
        writer.Close(); writer.Close();
        Assert.Equal(CoreXmlWriteState.Closed, writer.WriteState);
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray()); Assert.Equal(calls, sink.Calls);
        Assert.False(sink.Disposed);
        sink.Callback = null; sink.GetSpan(1)[0] = 42; sink.Advance(1);
    }

    private static void AssertBorrowed(FifthEditionXmlWriter writer, Sink sink)
    {
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        writer.Flush(); writer.Close(); writer.Close();
        Assert.Equal(CoreXmlWriteState.Closed, writer.WriteState);
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray()); Assert.Equal(calls, sink.Calls);
        Assert.False(sink.Disposed);
        sink.GetSpan(1)[0] = 42; sink.Advance(1);
    }

    private sealed class Sink : IBufferWriter<byte>, IDisposable
    {
        internal readonly ArrayBufferWriter<byte> Buffer = new();
        internal Action<bool>? Callback;
        internal int Calls, MaxHint;
        internal bool Disposed;
        public Span<byte> GetSpan(int sizeHint = 0)
        {
            Check(sizeHint); Callback?.Invoke(false); return Buffer.GetSpan(sizeHint);
        }
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            Check(sizeHint); Callback?.Invoke(false); return Buffer.GetMemory(sizeHint);
        }
        private void Check(int sizeHint)
        {
            Calls++; MaxHint = Math.Max(MaxHint, sizeHint);
            Assert.InRange(sizeHint, 0, 4096);
            Assert.True(Buffer.WrittenCount + sizeHint <= 1048576);
        }
        public void Advance(int count) { Calls++; Callback?.Invoke(true); Buffer.Advance(count); }
        public void Dispose() => Disposed = true;
    }
}
