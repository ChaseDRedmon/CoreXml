using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Internal.Writer;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class FifthEditionBinHexContentTests
{
    [Test]
    public void Binhex_switch_retains_its_original_position_and_optional_false_default()
    {
        var parameters = typeof(CoreUtf8XmlWriter).GetConstructors().ShouldHaveSingleItem().GetParameters();
        var option = parameters[12];
        option.Name.ShouldBe("binHexContent");
        option.ParameterType.ShouldBe(typeof(bool));
        option.IsOptional.ShouldBeTrue();
        option.DefaultValue.ShouldBe(false);
    }

    [Test]
    public void All_small_three_way_splits_encode_independently_without_padding()
    {
        for (int length = 0; length <= 8; length++)
        for (int first = 0; first <= length; first++)
        for (int second = first; second <= length; second++)
        {
            byte[] bytes = Bytes(length);
            var sink = new Sink();
            var writer = new CoreUtf8XmlWriter(sink, binHexContent: true);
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
    [TestCase(1)]
    [TestCase(17)]
    [TestCase(2048)]
    [TestCase(2049)]
    [TestCase(180013)]
    public void Offset_slices_match_literal_hex_and_real_native_writer_and_reader(int length)
    {
        byte[] expected = Bytes(length);
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, binHexContent: true);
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
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(nativeStream.ToArray());
        sink.MaxHint.ShouldBeInRange(1,4096);
        AssertDecoded(sink, expected);
        AssertBorrowed(writer, sink);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Empty_slice_commits_start_and_matches_native_content_state(bool fullEnd)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, binHexContent: true);
        var text = new StringBuilder();
        using var native = XmlWriter.Create(text, new XmlWriterSettings { OmitXmlDeclaration = true });
        writer.WriteStartElement("r"); native.WriteStartElement("r");
        writer.WriteBinHex(Array.Empty<byte>(), 0, 0);
        native.WriteBinHex(Array.Empty<byte>(), 0, 0);
        writer.WriteState.ShouldBe(CoreXmlWriteState.Content);
        ((int)writer.WriteState).ShouldBe((int)native.WriteState);
        AssertWire(sink, "<r>");
        if (fullEnd) { writer.WriteFullEndElement(); native.WriteFullEndElement(); }
        else { writer.WriteEndElement(); native.WriteEndElement(); }
        native.Flush();
        AssertWire(sink, "<r></r>");
        // Both enter Content, but the native writer can still abbreviate the empty element.
        text.ToString().ShouldBe(fullEnd ? "<r></r>" : "<r />");
        AssertDecoded(sink, Array.Empty<byte>());
        AssertBorrowed(writer, sink);
    }

    [Test]
    public void Empty_slice_seals_attributes()
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, binHexContent: true);
        writer.WriteStartElement("r"); writer.WriteBinHex(Array.Empty<byte>(), 0, 0);
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteStartAttribute("late"));
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before); sink.Calls.ShouldBe(calls);
        AssertFaulted(writer, sink);
    }

    [Test]
    public void BinHex_is_not_a_sequence_fence_and_allows_normal_element_operations()
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, namespaceAware: true,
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
    [TestCase(false,0)]
    [TestCase(false,1)]
    [TestCase(true,0)]
    [TestCase(true,1)]
    public void Default_and_explicit_false_reject_even_empty_binhex(bool explicitFalse, int count)
    {
        var sink = new Sink();
        var writer = explicitFalse ? new CoreUtf8XmlWriter(sink, binHexContent: false) : new CoreUtf8XmlWriter(sink);
        writer.WriteStartElement("r");
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => writer.WriteBinHex(new byte[] { 1 }, 0, count));
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before); sink.Calls.ShouldBe(calls);
        AssertFaulted(writer, sink);
    }
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void Empty_slice_requires_active_element_without_pending_attribute(int position)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, binHexContent: true);
        if (position != 0) writer.WriteStartElement("r");
        if (position == 1) writer.WriteStartAttribute("a");
        if (position == 2) writer.WriteEndElement();
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteBinHex(Array.Empty<byte>(), 0, 0));
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before); sink.Calls.ShouldBe(calls);
        AssertFaulted(writer, sink);
    }
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    public void Entire_slice_is_validated_before_start_commit_or_sink_access(int invalid)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, binHexContent: true);
        writer.WriteStartElement("r");
        byte[]? bytes = invalid == 0 ? null : Bytes(4097);
        int index = invalid == 1 ? -1 : invalid == 3 ? 4098 : invalid == 4 ? int.MaxValue : 0;
        int count = invalid == 2 ? -1 : invalid == 5 ? 4098 : 1;
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        TestRecord.Exception(() => writer.WriteBinHex(bytes!, index, count)).ShouldBeAssignableTo<ArgumentException>();
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before); sink.Calls.ShouldBe(calls);
        AssertFaulted(writer, sink);
    }
    [TestCase(0,0)]
    [TestCase(0,1)]
    [TestCase(1,0)]
    [TestCase(1,1)]
    [TestCase(3,0)]
    [TestCase(3,1)]
    public void Active_base64_rejects_binhex_including_empty(int base64Count, int hexCount)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, base64Content: true, binHexContent: true);
        writer.WriteStartElement("r"); writer.WriteBase64(Bytes(3), 0, base64Count);
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteBinHex(Bytes(1), 0, hexCount));
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before); sink.Calls.ShouldBe(calls);
        AssertFaulted(writer, sink);
    }
    [TestCase(1)]
    [TestCase(2049)]
    public void Encoded_content_and_end_tag_count_toward_document_quota(int length)
    {
        byte[] bytes = Bytes(length);
        string wire = "<r>" + Convert.ToHexString(bytes) + "</r>";
        var exact = new Sink();
        var writer = new CoreUtf8XmlWriter(exact, maxDocumentBytes: wire.Length, binHexContent: true);
        writer.WriteStartElement("r"); writer.WriteBinHex(bytes, 0, length); writer.WriteEndElement();
        AssertWire(exact, wire); AssertDecoded(exact, bytes); AssertBorrowed(writer, exact);
        foreach (int budget in new[] { wire.Length - 1, 3 + length * 2 - 1 })
        {
            var sink = new Sink();
            var limited = new CoreUtf8XmlWriter(sink, maxDocumentBytes: budget, binHexContent: true);
            limited.WriteStartElement("r");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { limited.WriteBinHex(bytes, 0, length); limited.WriteEndElement(); });
            sink.Buffer.WrittenCount.ShouldBeInRange(0,budget);
            AssertFaulted(limited, sink);
        }
    }
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
    public void Sink_failure_or_caught_reentry_is_terminal(bool advance, bool reenter)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, binHexContent: true);
        writer.WriteStartElement("r");
        writer.WriteBinHex(Array.Empty<byte>(), 0, 0); // Exercise encoded output, not just tag commit.
        var primary = new IOException("binhex sink");
        sink.Callback = onAdvance =>
        {
            if (onAdvance != advance) return;
            if (reenter) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteBinHex(Array.Empty<byte>(), 0, 0));
            else throw primary;
        };
        var error = TestRecord.Exception(() => writer.WriteBinHex(Bytes(4097), 0, 4097));
        if (reenter) error.ShouldBeOfType<InvalidOperationException>(); else error.ShouldBeSameAs(primary);
        AssertFaulted(writer, sink);
    }

    private static byte[] Bytes(int length) => Enumerable.Range(0, length).Select(i => (byte)(i * 73 + 19)).ToArray();
    private static void AssertWire(Sink sink, string expected) =>
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes(expected));

    private static void AssertDecoded(Sink sink, byte[] expected)
    {
        using var stream = new MemoryStream(sink.Buffer.WrittenSpan.ToArray(), writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1048576
        });
        reader.MoveToContent().ShouldBe(XmlNodeType.Element);
        var decoded = new ArrayBufferWriter<byte>();
        byte[] block = new byte[137];
        int count;
        while ((count = reader.ReadElementContentAsBinHex(block, 0, block.Length)) != 0)
        {
            (decoded.WrittenCount + count <= expected.Length).ShouldBeTrue();
            block.AsSpan(0, count).CopyTo(decoded.GetSpan(count)); decoded.Advance(count);
        }
        decoded.WrittenSpan.ToArray().ShouldBe(expected);
        reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
    }

    private static void AssertFaulted(CoreUtf8XmlWriter writer, Sink sink)
    {
        writer.WriteState.ShouldBe(CoreXmlWriteState.Error);
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteBinHex(Array.Empty<byte>(), 0, 0));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteString("later"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Flush());
        writer.Close(); writer.Close();
        writer.WriteState.ShouldBe(CoreXmlWriteState.Closed);
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before); sink.Calls.ShouldBe(calls);
        sink.Disposed.ShouldBeFalse();
        sink.Callback = null; sink.GetSpan(1)[0] = 42; sink.Advance(1);
    }

    private static void AssertBorrowed(CoreUtf8XmlWriter writer, Sink sink)
    {
        byte[] before = sink.Buffer.WrittenSpan.ToArray(); int calls = sink.Calls;
        writer.Flush(); writer.Close(); writer.Close();
        writer.WriteState.ShouldBe(CoreXmlWriteState.Closed);
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before); sink.Calls.ShouldBe(calls);
        sink.Disposed.ShouldBeFalse();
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
            sizeHint.ShouldBeInRange(0,4096);
            (Buffer.WrittenCount + sizeHint <= 1048576).ShouldBeTrue();
        }
        public void Advance(int count) { Calls++; Callback?.Invoke(true); Buffer.Advance(count); }
        public void Dispose() => Disposed = true;
    }
}
