using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Xml;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;
using W = System.Text.Xml.Utf8XmlWriter;

namespace SystemTextXml.Tests;

// Finite API checks only: not backend adoption, package verification or corpus execution.
public sealed class P3TokenClosureTests
{
    private static W Writer(IBufferWriter<byte> sink, bool ns = false, bool lexical = false, long quota = 65536) =>
        new(sink, 8, 64, 16, quota, ns, lexical);
    private static Utf8XmlStreamWriter StreamWriter(Stream sink, int stage = 16384, bool ns = false,
        bool lexical = false, long quota = 65536) => new(sink, 8, 64, 16, quota, stage, ns, lexical);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Utf8_values_match_string_escaping_and_native_values(bool ns)
    {
        const string attribute = "\r\n\t<&\"'>é😀\uFEFF";
        string text = new string('x', 1022) + "😀\r<&>\uFEFF";
        var expected = new ArrayBufferWriter<byte>();
        var strings = Writer(expected, ns);
        strings.StartElement("r"); strings.Attribute("a", attribute);
        strings.Text(text); strings.Text("]]"); strings.Text(">"); strings.EndElement(); strings.Complete();
        var actual = new ArrayBufferWriter<byte>();
        var utf8 = Writer(actual, ns);
        utf8.StartElement("r"); utf8.AttributeUtf8("a", Encoding.UTF8.GetBytes(attribute));
        utf8.TextUtf8(Encoding.UTF8.GetBytes(text)); utf8.TextUtf8("]]"u8); utf8.TextUtf8(">"u8);
        utf8.EndElement(); utf8.Complete();
        Assert.Equal(expected.WrittenSpan.ToArray(), actual.WrittenSpan.ToArray());
        Assert.Equal((long)actual.WrittenCount, utf8.BytesWritten);
        using var output = new MemoryStream();
        var asynchronous = StreamWriter(output, ns: ns);
        await asynchronous.StartElementAsync("r");
        await asynchronous.AttributeUtf8Async("a", Encoding.UTF8.GetBytes(attribute));
        await asynchronous.TextUtf8Async(Encoding.UTF8.GetBytes(text));
        await asynchronous.TextUtf8Async("]]"u8.ToArray()); await asynchronous.TextUtf8Async(">"u8.ToArray());
        await asynchronous.EndElementAsync(); await asynchronous.CompleteAsync();
        Assert.Equal(expected.WrittenSpan.ToArray(), output.ToArray());
        Assert.Equal(output.Length, asynchronous.BytesWritten);
        Assert.Equal(output.Length, asynchronous.CompletedWriteBytes);
        using var native = Native(output.ToArray());
        Assert.Equal(XmlNodeType.Element, native.MoveToContent());
        Assert.Equal(attribute, native.GetAttribute("a"));
        Assert.Equal(text + "]]>", native.ReadElementContentAsString());
        Assert.False(native.Read()); Assert.True(native.EOF);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Invalid_utf8_values_do_not_commit_a_pending_namespace_tag(bool attribute)
    {
        foreach (byte[] value in new[] { new byte[] { 0xC0 }, new byte[] { 0xE2, 0x82 }, new byte[] { 0 } })
        {
            var sink = new ArrayBufferWriter<byte>();
            var writer = Writer(sink, ns: true);
            writer.StartElement("r");
            Assert.ThrowsAny<ArgumentException>(() =>
            {
                if (attribute) writer.AttributeUtf8("a", value); else writer.TextUtf8(value);
            });
            Assert.Equal(0L, writer.BytesWritten); Assert.Equal(0, sink.WrittenCount);
            Assert.Throws<InvalidOperationException>(() => writer.EndElement());
        }
    }

    [Fact]
    public async Task Text_range_ignores_outside_surrogates_but_not_split_pairs()
    {
        const string value = "\uD800é😀<&\r\uDC00";
        var sink = new ArrayBufferWriter<byte>();
        var writer = Writer(sink);
        writer.StartElement("r"); writer.Text(value, 1, value.Length - 2); writer.EndElement(); writer.Complete();
        byte[] expected = "<r>é😀&lt;&amp;&#xD;</r>"u8.ToArray();
        Assert.Equal(expected, sink.WrittenSpan.ToArray());
        using var stream = new MemoryStream();
        var asyncWriter = StreamWriter(stream);
        await asyncWriter.StartElementAsync("r"); await asyncWriter.TextAsync(value, 1, value.Length - 2);
        await asyncWriter.EndElementAsync(); await asyncWriter.CompleteAsync();
        Assert.Equal(expected, stream.ToArray());
        foreach ((int index, int count) in new[] { (-1, 1), (0, -1), (int.MaxValue, 1), (1, int.MaxValue) })
        {
            var invalid = Writer(new ArrayBufferWriter<byte>()); invalid.StartElement("r");
            Assert.Throws<ArgumentOutOfRangeException>(() => invalid.Text(value, index, count));
        }
        foreach ((int index, int count) in new[] { (2, 1), (3, 1) })
        {
            var invalid = Writer(new ArrayBufferWriter<byte>()); invalid.StartElement("r");
            Assert.Throws<ArgumentException>(() => invalid.Text(value, index, count));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(511)]
    [InlineData(512)]
    [InlineData(513)]
    [InlineData(767)]
    [InlineData(768)]
    [InlineData(769)]
    [InlineData(2047)]
    [InlineData(2048)]
    [InlineData(2049)]
    [InlineData(3071)]
    [InlineData(3072)]
    [InlineData(3073)]
    public async Task Binary_values_have_standard_encoding_across_internal_chunks(int length)
    {
        byte[] source = Enumerable.Range(0, length + 2).Select(i => (byte)(i % 256)).ToArray();
        byte[] value = source.AsSpan(1, length).ToArray();
        foreach (bool base64 in new[] { false, true })
        {
            string encoded = base64 ? Convert.ToBase64String(value) : Convert.ToHexString(value);
            byte[] expected = Encoding.UTF8.GetBytes("<r>" + encoded + "</r>");
            var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink);
            writer.StartElement("r");
            if (base64) writer.Base64Value(source.AsSpan(1, length)); else writer.BinHex(source.AsSpan(1, length));
            writer.EndElement(); writer.Complete();
            Assert.Equal(expected, sink.WrittenSpan.ToArray());
            Assert.Equal((long)expected.Length, writer.BytesWritten);
            using var stream = new MemoryStream(); var asynchronous = StreamWriter(stream);
            await asynchronous.StartElementAsync("r");
            if (base64) await asynchronous.Base64ValueAsync(source.AsMemory(1, length));
            else await asynchronous.BinHexAsync(source.AsMemory(1, length));
            await asynchronous.EndElementAsync(); await asynchronous.CompleteAsync();
            Assert.Equal(expected, stream.ToArray());
            Assert.Equal(stream.Length, asynchronous.CompletedWriteBytes);
            using var native = Native(expected); native.MoveToContent();
            Assert.Equal(encoded, native.ReadElementContentAsString()); Assert.False(native.Read()); Assert.True(native.EOF);
        }
    }

    [Fact]
    public async Task Core_base64_values_do_not_carry_between_calls_and_empty_values_seal_tags()
    {
        using var sink = new MemoryStream(); var writer = StreamWriter(sink);
        await writer.StartElementAsync("r");
        await writer.Base64ValueAsync(new byte[] { 1 }); await writer.Base64ValueAsync(new byte[] { 2, 3 });
        await writer.EndElementAsync(); await writer.CompleteAsync();
        Assert.Equal("<r>AQ==AgM=</r>"u8.ToArray(), sink.ToArray());
        foreach (bool base64 in new[] { false, true })
        {
            var buffer = new ArrayBufferWriter<byte>(); var empty = Writer(buffer); empty.StartElement("r");
            if (base64) empty.Base64Value([]); else empty.BinHex([]);
            empty.EndElement(); empty.Complete();
            Assert.Equal("<r></r>"u8.ToArray(), buffer.WrittenSpan.ToArray());
        }
    }

    [Theory]
    [InlineData(false, 3, 1)]
    [InlineData(false, 4, 2)]
    [InlineData(false, 5, 2)]
    [InlineData(true, 3, 0)]
    [InlineData(true, 4, 3)]
    [InlineData(true, 7, 3)]
    [InlineData(true, 8, 6)]
    public async Task Binary_stage_capacity_checks_raw_length_before_borrowing_memory(bool base64, int capacity, int fits)
    {
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, capacity);
        await writer.StartElementAsync("r"); await writer.TextAsync(""); // Exclude pending markup from the value stage.
        byte[] value = Enumerable.Range(0, fits).Select(i => (byte)i).ToArray();
        if (base64) await writer.Base64ValueAsync(value); else await writer.BinHexAsync(value);
        Assert.Equal(3 + (base64 ? 4 * ((fits + 2) / 3) : 2 * fits), stream.Length);
        Assert.Equal(stream.Length, writer.BytesWritten); Assert.Equal(stream.Length, writer.CompletedWriteBytes);
        using var refusedStream = new MemoryStream(); var refused = StreamWriter(refusedStream, capacity);
        using var memory = new UnreadableMemory(fits + 1);
        // No element is open: the raw staging preflight must still win before GetSpan or model state.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            if (base64) await refused.Base64ValueAsync(memory.Borrowed); else await refused.BinHexAsync(memory.Borrowed);
        });
        Assert.Contains("staging budget", error.Message);
        Assert.Equal(0, memory.Reads); Assert.Equal(0L, refused.BytesWritten);
        Assert.Equal(0L, refused.CompletedWriteBytes); Assert.Empty(refusedStream.ToArray());
        await Assert.ThrowsAsync<InvalidOperationException>(() => refused.StartElementAsync("r").AsTask());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Utf8_stage_preflight_does_not_touch_oversized_memory(bool attribute)
    {
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, 4);
        using var memory = new UnreadableMemory(5);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            if (attribute) await writer.AttributeUtf8Async("a", memory.Borrowed);
            else await writer.TextUtf8Async(memory.Borrowed);
        });
        Assert.Contains("staging budget", error.Message); Assert.Equal(0, memory.Reads);
        Assert.Equal(0L, writer.BytesWritten); Assert.Equal(0L, writer.CompletedWriteBytes); Assert.Empty(stream.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Exact_raw_utf8_length_does_not_bypass_escaping_or_markup_budget(bool attribute)
    {
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, 4);
        await writer.StartElementAsync("r");
        byte[] before = stream.ToArray(); long completed = writer.CompletedWriteBytes;
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            if (attribute) await writer.AttributeUtf8Async("a", "&&&&"u8.ToArray());
            else await writer.TextUtf8Async("&&&&"u8.ToArray());
        });
        Assert.Equal(before, stream.ToArray()); Assert.Equal(completed, writer.CompletedWriteBytes);
        Assert.True(writer.BytesWritten >= completed); // Private staging may have a partial model prefix.
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.EndElementAsync().AsTask());
    }

    [Fact]
    public async Task Exact_ascii_stage_succeeds_but_pending_markup_still_counts_for_binary()
    {
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, 4);
        await writer.StartElementAsync("r"); await writer.TextAsync("");
        await writer.TextUtf8Async("abcd"u8.ToArray()); await writer.EndElementAsync(); await writer.CompleteAsync();
        Assert.Equal("<r>abcd</r>"u8.ToArray(), stream.ToArray());
        Assert.Equal(stream.Length, writer.BytesWritten); Assert.Equal(stream.Length, writer.CompletedWriteBytes);
        using var pending = new MemoryStream(); var binary = StreamWriter(pending, 4);
        await binary.StartElementAsync("r");
        await Assert.ThrowsAsync<InvalidOperationException>(() => binary.Base64ValueAsync(new byte[] { 1, 2, 3 }).AsTask());
        Assert.Equal("<r"u8.ToArray(), pending.ToArray());
        Assert.Equal(2L, binary.CompletedWriteBytes); Assert.Equal(3L, binary.BytesWritten);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Completed_writes_exclude_pending_bytes_but_include_success_before_cancellation(bool cancelAfterWrite)
    {
        using var cancellation = new CancellationTokenSource();
        using var stream = new PendingWrite(cancelAfterWrite ? () => cancellation.Cancel() : () => { });
        var writer = StreamWriter(stream, 8);
        Task operation = writer.StartElementAsync("r", cancellation.Token).AsTask();
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(operation.IsCompleted); Assert.Equal(0L, writer.CompletedWriteBytes);
            using var canceled = new CancellationTokenSource(); canceled.Cancel();
            using var memory = new UnreadableMemory(9);
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.TextUtf8Async(memory.Borrowed, canceled.Token).AsTask());
            Assert.Equal(0, memory.Reads); // Busy wins over pre-cancel and raw-length preflight.
        }
        finally
        {
            stream.Release.TrySetResult(true);
            try { await operation.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch { } // Settle the finite transport before preserving the assertion or checking its result below.
        }
        if (cancelAfterWrite)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation.WaitAsync(TimeSpan.FromSeconds(10)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.EndElementAsync().AsTask());
            Assert.Equal("<r"u8.ToArray(), stream.ToArray());
            Assert.Equal(2L, writer.BytesWritten); Assert.Equal(2L, writer.CompletedWriteBytes);
        }
        else
        {
            await operation.WaitAsync(TimeSpan.FromSeconds(10));
            await writer.EndElementAsync(); await writer.CompleteAsync();
            Assert.Equal("<r/>"u8.ToArray(), stream.ToArray());
            Assert.Equal(4L, writer.BytesWritten); Assert.Equal(4L, writer.CompletedWriteBytes);
        }
    }

    [Fact]
    public async Task Precancelled_utf8_operation_does_not_borrow_memory_or_emit_bytes()
    {
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, 4);
        using var memory = new UnreadableMemory(5);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.TextUtf8Async(memory.Borrowed, cancellation.Token).AsTask());
        Assert.Equal(0, memory.Reads); Assert.Equal(0L, writer.BytesWritten); Assert.Equal(0L, writer.CompletedWriteBytes);
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.StartElementAsync("r").AsTask());
        Assert.Empty(stream.ToArray());
    }

    [Theory]
    [InlineData(7, 7, true)]
    [InlineData(6, 7, false)]
    [InlineData(7, 6, false)]
    public async Task Namespace_full_end_reserves_whole_wire_before_transport(int stage, int quota, bool fits)
    {
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, stage, ns: true, quota: quota);
        await writer.StartElementAsync("r");
        Assert.Empty(stream.ToArray()); Assert.Equal(0L, writer.CompletedWriteBytes);
        if (fits)
        {
            await writer.FullEndElementAsync(); await writer.CompleteAsync();
            Assert.Equal("<r></r>"u8.ToArray(), stream.ToArray());
            Assert.Equal(7L, writer.BytesWritten); Assert.Equal(7L, writer.CompletedWriteBytes);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.FullEndElementAsync().AsTask());
            Assert.Empty(stream.ToArray()); Assert.Equal(0L, writer.BytesWritten); Assert.Equal(0L, writer.CompletedWriteBytes);
        }
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.00")]
    [InlineData("1.7")]
    [InlineData("1.1")]
    public async Task Preamble_version_and_document_whitespace_have_exact_wire_and_admitted_counts(string version)
    {
        string declaration = "<?xml version=\"" + version + "\" encoding=\"UTF-8\" standalone=\"no\"?>";
        byte[] expected = Encoding.UTF8.GetBytes("\uFEFF" + declaration + "\r\n<r></r>\t");
        var sink = new ArrayBufferWriter<byte>(); var sync = Writer(sink, lexical: true);
        sync.Utf8Preamble(); sync.Xml10Declaration(version, true, false); sync.DocumentWhitespace("\r\n");
        sync.StartElement("r"); sync.FullEndElement(); sync.DocumentWhitespace("\t"); sync.Complete();
        Assert.Equal(expected, sink.WrittenSpan.ToArray());
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, lexical: true);
        await writer.Utf8PreambleAsync(); await writer.Xml10DeclarationAsync(version, true, false);
        await writer.DocumentWhitespaceAsync("\r\n"); await writer.StartElementAsync("r");
        await writer.FullEndElementAsync(); await writer.DocumentWhitespaceAsync("\t"); await writer.CompleteAsync();
        Assert.Equal(expected, stream.ToArray()); Assert.Equal(stream.Length, writer.CompletedWriteBytes);
        var reader = new R(null, false, true, true, true);
        var tokens = reader.Feed(expected, true, out int consumed);
        Assert.Equal(expected.Length, consumed); Assert.Equal((long)expected.Length, reader.BytesProcessed);
        Assert.True(reader.HasUtf8Preamble);
        Assert.Equal(new[] { R.TokenKind.XmlDeclaration, R.TokenKind.DocumentWhitespace, R.TokenKind.StartElement,
            R.TokenKind.EndElement, R.TokenKind.DocumentWhitespace }, tokens.Select(t => t.Kind));
        Assert.Equal("\n", tokens[1].Value); Assert.Equal("\t", tokens[^1].Value);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task Preamble_stage_boundary_and_repeated_operation_are_terminal(int stage, bool fits)
    {
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, stage, lexical: true);
        if (!fits)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.Utf8PreambleAsync().AsTask());
            Assert.Empty(stream.ToArray()); Assert.Equal(0L, writer.CompletedWriteBytes);
        }
        else
        {
            await writer.Utf8PreambleAsync(); Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, stream.ToArray());
            Assert.Equal(3L, writer.BytesWritten); Assert.Equal(3L, writer.CompletedWriteBytes);
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.Utf8PreambleAsync().AsTask());
            Assert.Equal(3L, stream.Length);
        }
    }

    [Fact]
    public void Physical_preamble_observation_changes_only_on_admitted_prefix_bytes()
    {
        var reader = new R(); Assert.Null(reader.HasUtf8Preamble);
        reader.Feed(new byte[] { 0xEF }, false, out _); Assert.Null(reader.HasUtf8Preamble);
        reader.Feed(new byte[] { 0xBB }, false, out _); Assert.Null(reader.HasUtf8Preamble);
        reader.Feed(new byte[] { 0xBF }, false, out _); Assert.True(reader.HasUtf8Preamble);
        reader.Feed("<r>\uFEFF</r>"u8, true, out _); Assert.True(reader.HasUtf8Preamble);
        var limited = new R(new(MaxDocumentBytes: 2));
        Assert.Throws<R.PolicyException>(() => limited.Feed(new byte[] { 0xEF, 0xBB, 0xBF }, false, out _));
        Assert.Equal(2L, limited.BytesProcessed); Assert.Null(limited.HasUtf8Preamble);
        var mismatch = new R();
        Assert.Throws<FormatException>(() => mismatch.Feed(new byte[] { 0xFF }, false, out _));
        Assert.False(mismatch.HasUtf8Preamble); Assert.Equal(1L, mismatch.BytesProcessed);
    }

    [Fact]
    public async Task Sync_and_async_short_reads_share_namespaces_preamble_and_eof()
    {
        byte[] bytes = "\uFEFF<r xmlns='u' xmlns:p='v'><p:c a='é😀'/><c/></r>"u8.ToArray();
        var expected = new R(namespaceAware: true).Feed(bytes, true, out _);
        using var stream = new ShortReads(bytes);
        using var reader = new Utf8XmlStreamReader(stream, 7, new(MaxDocumentBytes: bytes.Length), true, false, false, false, true);
        var actual = new List<R.Token>(); bool eof = false;
        for (int call = 0; call <= bytes.Length + 1; call++)
        {
            var batch = call % 2 == 0 ? reader.Read() : await reader.ReadAsync();
            if (batch is null) { eof = true; break; }
            actual.AddRange(batch);
        }
        Assert.True(eof); Assert.Equal(expected, actual.ToArray());
        Assert.Equal((long)bytes.Length, reader.BytesProcessed); Assert.Equal((ulong)bytes.Length, reader.CompletedReadBytes);
        Assert.True(reader.HasUtf8Preamble); int reads = stream.Requests.Count;
        Assert.Null(reader.Read()); Assert.Null(await reader.ReadAsync()); Assert.Equal(reads, stream.Requests.Count);
        Assert.True(stream.SyncReads > 0); Assert.True(stream.AsyncReads > 0);
        Assert.Equal(Enumerable.Range(0, bytes.Length + 1).Select(i => Math.Min(7, bytes.Length - i + 1)), stream.Requests);
        Assert.True(actual.Single(t => t.Kind == R.TokenKind.StartElement && string.Equals(t.Name, "p:c", StringComparison.Ordinal)).HasExpandedName("c", "v"));
        Assert.True(actual.Last().HasExpandedName("r", "u"));
    }

    [Fact]
    public async Task Completed_reads_distinguish_transport_read_ahead_from_scalar_detection_and_quota_admission()
    {
        byte[] original = [60, 114, 62, 0xED, 0xA0, 0x80];
        foreach (bool asynchronous in new[] { false, true })
        {
            using var stream = new MemoryStream(original, writable: false);
            using var reader = new Utf8XmlStreamReader(stream, 16);
            if (asynchronous) await Assert.ThrowsAsync<FormatException>(() => reader.ReadAsync().AsTask());
            else Assert.Throws<FormatException>(() => reader.Read());
            Assert.Equal(6UL, reader.CompletedReadBytes); Assert.Equal(5L, reader.BytesProcessed);
            Assert.True(stream.CanRead);
        }
        using var quotaStream = new MemoryStream("<r/> "u8.ToArray(), writable: false);
        using var quotaReader = new Utf8XmlStreamReader(quotaStream, 16, new(MaxDocumentBytes: 4), false, false, false, false, true);
        var error = Assert.Throws<R.PolicyException>(() => quotaReader.Read());
        Assert.Equal(R.FailureKind.ResourceLimit, error.Kind);
        Assert.Equal(5UL, quotaReader.CompletedReadBytes); Assert.Equal(4L, quotaReader.BytesProcessed);
        Assert.Throws<InvalidOperationException>(() => quotaReader.Read());
    }

    [Fact]
    public void Supplementary_names_and_nested_prefix_rebinding_restore_parent_identity()
    {
        var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink, ns: true);
        writer.StartElement("p:\U00010000"); writer.Attribute("xmlns:p", "u");
        writer.StartElement("p:c"); writer.Attribute("xmlns:p", "v"); writer.FullEndElement();
        writer.StartElement("p:d"); writer.EndElement(); writer.FullEndElement(); writer.Complete();
        byte[] expected = "<p:\U00010000 xmlns:p=\"u\"><p:c xmlns:p=\"v\"></p:c><p:d/></p:\U00010000>"u8.ToArray();
        Assert.Equal(expected, sink.WrittenSpan.ToArray());
        var tokens = new R(namespaceAware: true).Feed(expected, true, out int consumed);
        Assert.Equal(expected.Length, consumed);
        var elements = tokens.Where(t => t.Kind is R.TokenKind.StartElement or R.TokenKind.EndElement).ToArray();
        Assert.Equal(new[] { "p:\U00010000", "p:c", "p:c", "p:d", "p:d", "p:\U00010000" }, elements.Select(t => t.Name), StringComparer.Ordinal);
        Assert.Equal(new[] { "u", "v", "v", "u", "u", "u" }, elements.Select(t => t.NamespaceUri), StringComparer.Ordinal);
        Assert.True(elements[0].HasExpandedName("\U00010000", "u"));
        Assert.True(elements[1].HasExpandedName("c", "v")); // Stored identity survives the subsequent pop.
        Assert.True(elements[^1].HasExpandedName("\U00010000", "u"));
    }

    [Theory]
    [InlineData("StartElement", "p:c", "c", "u", true)]
    [InlineData("Attribute", "a", "a", "", true)]
    [InlineData("NamespaceDeclaration", "xmlns:p", "p", "http://www.w3.org/2000/xmlns/", true)]
    [InlineData("ProcessingInstruction", "p", "p", "", false)]
    [InlineData("XmlDeclaration", "xml", "xml", "", false)]
    [InlineData("StartElement", "a:b:c", "c", "u", false)]
    [InlineData("StartElement", ":c", "c", "u", false)]
    public void Expanded_name_matching_uses_stored_identity_not_lexical_prefix(string kind, string name, string local, string uri, bool matches)
    {
        var token = new R.Token(Enum.Parse<R.TokenKind>(kind), name, "") { NamespaceUri = uri };
        Assert.Equal(matches, token.HasExpandedName(("!" + local + "!").AsSpan(1, local.Length), uri));
        Assert.False(token.HasExpandedName("", uri)); Assert.False(token.HasExpandedName(local, uri + "x"));
        Assert.Equal(token, token with { });
    }

    [Fact]
    public void Predefined_references_and_split_cdata_preserve_native_text_without_raw_markup()
    {
        var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink, lexical: true);
        writer.StartElement("r");
        foreach (string name in new[] { "lt", "gt", "amp", "apos", "quot" }) writer.PredefinedEntityReference(name);
        writer.CDataSections("x]]>y]]>z"); writer.EndElement(); writer.Complete();
        Assert.Equal("<r>&lt;&gt;&amp;&apos;&quot;<![CDATA[x]]]]><![CDATA[>y]]]]><![CDATA[>z]]></r>"u8.ToArray(), sink.WrittenSpan.ToArray());
        using var native = Native(sink.WrittenSpan.ToArray()); native.MoveToContent();
        Assert.Equal("<>&'\"x]]>y]]>z", native.ReadElementContentAsString()); Assert.False(native.Read());
    }

    [Theory]
    [InlineData("lt", "&lt;", "<")]
    [InlineData("gt", "&gt;", ">")]
    [InlineData("amp", "&amp;", "&")]
    [InlineData("apos", "&apos;", "'")]
    [InlineData("quot", "&quot;", "\"")]
    public async Task Each_predefined_reference_has_literal_wire_and_native_typed_readback(string name, string wire, string value)
    {
        byte[] expected = Encoding.UTF8.GetBytes("<r>" + wire + "</r>");
        foreach (bool ns in new[] { false, true })
        {
            var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink, ns, lexical: true);
            writer.StartElement("r"); writer.PredefinedEntityReference(name); writer.EndElement(); writer.Complete();
            Assert.Equal(expected, sink.WrittenSpan.ToArray());
            using var stream = new MemoryStream(); var asynchronous = StreamWriter(stream, ns: ns, lexical: true);
            await asynchronous.StartElementAsync("r"); await asynchronous.PredefinedEntityReferenceAsync(name);
            await asynchronous.EndElementAsync(); await asynchronous.CompleteAsync();
            Assert.Equal(expected, stream.ToArray()); Assert.Equal(stream.Length, asynchronous.CompletedWriteBytes);
            using var native = Native(stream.ToArray()); native.MoveToContent();
            Assert.Equal(value, Assert.IsType<string>(native.ReadElementContentAs(typeof(string), null!)));
            Assert.True(native.EOF);
        }
    }

    [Theory]
    [InlineData("", "<![CDATA[]]>")]
    [InlineData("a<&é", "<![CDATA[a<&é]]>")]
    [InlineData("a]]>b]]>c", "<![CDATA[a]]]]><![CDATA[>b]]]]><![CDATA[>c]]>")]
    public async Task Split_cdata_retains_lexical_sections_and_concatenated_content(string value, string wire)
    {
        byte[] expected = Encoding.UTF8.GetBytes("<r>" + wire + "</r>");
        var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink, lexical: true);
        writer.StartElement("r"); writer.CDataSections(value); writer.EndElement(); writer.Complete();
        Assert.Equal(expected, sink.WrittenSpan.ToArray());
        using var stream = new MemoryStream(); var asynchronous = StreamWriter(stream, lexical: true);
        await asynchronous.StartElementAsync("r"); await asynchronous.CDataSectionsAsync(value);
        await asynchronous.EndElementAsync(); await asynchronous.CompleteAsync();
        Assert.Equal(expected, stream.ToArray());
        var tokens = new R(lexicalMode: true).Feed(expected, true, out int consumed);
        Assert.Equal(expected.Length, consumed);
        Assert.Equal(R.TokenKind.StartElement, tokens[0].Kind); Assert.Equal(R.TokenKind.EndElement, tokens[^1].Kind);
        Assert.All(tokens[1..^1], token => Assert.Equal(R.TokenKind.CData, token.Kind));
        string[] sections = string.Equals(value, "a]]>b]]>c", StringComparison.Ordinal) ? new[] { "a]]", ">b]]", ">c" } : new[] { value };
        Assert.Equal(sections, tokens[1..^1].Select(token => token.Value), StringComparer.Ordinal);
        using var native = Native(expected); native.MoveToContent();
        Assert.Equal(value, native.ReadElementContentAsString()); Assert.True(native.EOF);
    }

    [Fact]
    public async Task Document_xml_s_is_literal_on_wire_and_normalized_only_when_preserved()
    {
        const string prolog = " \t\r\n\r", epilog = "\r\n\t ";
        byte[] expected = Encoding.UTF8.GetBytes(prolog + "<r/>" + epilog);
        var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink, lexical: true);
        writer.DocumentWhitespace(prolog); writer.StartElement("r"); writer.EndElement();
        writer.DocumentWhitespace(epilog); writer.Complete();
        Assert.Equal(expected, sink.WrittenSpan.ToArray());
        using var output = new MemoryStream(); var asynchronous = StreamWriter(output, lexical: true);
        await asynchronous.DocumentWhitespaceAsync(prolog); await asynchronous.StartElementAsync("r");
        await asynchronous.EndElementAsync(); await asynchronous.DocumentWhitespaceAsync(epilog); await asynchronous.CompleteAsync();
        Assert.Equal(expected, output.ToArray());
        var reader = new R(null, false, true, false, true);
        var tokens = new List<R.Token>();
        for (int i = 0; i < expected.Length; i++)
        {
            tokens.AddRange(reader.Feed(expected.AsSpan(i, 1), i == expected.Length - 1, out int consumed));
            Assert.Equal(1, consumed);
        }
        Assert.Equal(new[] { R.TokenKind.DocumentWhitespace, R.TokenKind.StartElement,
            R.TokenKind.EndElement, R.TokenKind.DocumentWhitespace }, tokens.Select(token => token.Kind));
        Assert.Equal(" \t\n\n", tokens[0].Value); Assert.Equal("\n\t ", tokens[^1].Value);
        Assert.All(tokens.Where(token => token.Kind == R.TokenKind.DocumentWhitespace), token =>
        { Assert.Equal("", token.Name); Assert.Equal("", token.NamespaceUri); });
        Assert.Equal((long)expected.Length, reader.BytesProcessed);
        Assert.Equal(new[] { R.TokenKind.StartElement, R.TokenKind.EndElement },
            new R(lexicalMode: true).Feed(expected, true, out _).Select(token => token.Kind));
        Assert.Equal(9, (int)R.TokenKind.DocumentWhitespace);
        Assert.Throws<ArgumentException>(() => new R(null, false, false, false, true));
        var constructor = typeof(R).GetConstructor(new[] { typeof(R.Limits), typeof(bool), typeof(bool), typeof(bool), typeof(bool) });
        Assert.NotNull(constructor); Assert.All(constructor!.GetParameters(), parameter => Assert.False(parameter.IsOptional));
        using var input = new ShortReads(expected);
        using (var streamed = new Utf8XmlStreamReader(input, 7, null, false, true, false, true))
        {
            var actual = new List<R.Token>(); R.Token[]? last = null;
            while (await streamed.ReadAsync() is { } batch) { last = batch; actual.AddRange(batch); }
            Assert.Equal(tokens.ToArray(), actual.ToArray());
            Assert.NotNull(last); Assert.Equal(R.TokenKind.DocumentWhitespace, last![^1].Kind);
            Assert.Null(streamed.Read()); Assert.Equal((long)expected.Length, streamed.BytesProcessed);
        }
        Assert.True(input.CanRead);
    }

    [Fact]
    public void Namespace_aliases_default_attributes_and_delayed_tokens_keep_owned_identity()
    {
        var reader = new R(namespaceAware: true);
        Assert.Empty(reader.Feed("<p:r a='v' q:id='7' xmlns='d' xmlns:p='u'"u8, false, out _));
        var first = reader.Feed(" xmlns:q='u'>"u8, false, out _);
        var rest = reader.Feed("<q:c xmlns:q='v'/><q:c/></p:r>"u8, true, out _);
        Assert.Equal(new[] { R.TokenKind.StartElement, R.TokenKind.Attribute, R.TokenKind.Attribute,
            R.TokenKind.NamespaceDeclaration, R.TokenKind.NamespaceDeclaration, R.TokenKind.NamespaceDeclaration }, first.Select(token => token.Kind));
        Assert.True(first[0].HasExpandedName("r", "u"));
        Assert.True(first[1].HasExpandedName("a", "")); Assert.False(first[1].HasExpandedName("a", "d"));
        Assert.True(first[2].HasExpandedName("id", "u"));
        Assert.True(first[3].HasExpandedName("xmlns", "http://www.w3.org/2000/xmlns/"));
        Assert.True(first[4].HasExpandedName("p", "http://www.w3.org/2000/xmlns/"));
        Assert.True(first[5].HasExpandedName("q", "http://www.w3.org/2000/xmlns/"));
        Assert.Equal(new[] { "v", "v", "u", "u", "u" },
            rest.Where(token => token.Kind is R.TokenKind.StartElement or R.TokenKind.EndElement).Select(token => token.NamespaceUri), StringComparer.Ordinal);
        Assert.True(first[2].HasExpandedName("!id!".AsSpan(1, 2), "!u!".AsSpan(1, 1)));
        Assert.False(first[2].HasExpandedName("ID", "u")); Assert.False(first[2].HasExpandedName("id", "U"));
    }

    [Theory]
    [InlineData("<!DOCTYPE r><r/>", true)]
    [InlineData("<r><!DOCTYPE c></r>", false)]
    [InlineData("<r/><!DOCTYPE r>", false)]
    public void Normal_doctype_placement_distinguishes_prolog_policy_from_document_grammar(string xml, bool prolog)
    {
        var reader = new R(lexicalMode: true);
        if (prolog)
        {
            var error = Assert.Throws<R.PolicyException>(() => reader.Feed(Encoding.UTF8.GetBytes(xml), true, out _));
            Assert.Equal(R.FailureKind.Unsupported, error.Kind);
        }
        else Assert.Throws<FormatException>(() => reader.Feed(Encoding.UTF8.GetBytes(xml), true, out _));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Ordinary_short_reads_preserve_legacy_requests_and_optional_quota_eof_probe(bool asynchronous, bool limited)
    {
        byte[] bytes = "<r/>"u8.ToArray();
        using var stream = new ShortReads(bytes);
        using (var reader = new Utf8XmlStreamReader(stream, 7, new(MaxDocumentBytes: bytes.Length), false, false, false, false, limited))
        {
            var tokens = new List<R.Token>();
            while ((asynchronous ? await reader.ReadAsync() : reader.Read()) is { } batch) tokens.AddRange(batch);
            Assert.Equal(new[] { R.TokenKind.StartElement, R.TokenKind.EndElement }, tokens.Select(token => token.Kind));
            Assert.Equal(limited ? new[] { 5, 4, 3, 2, 1 } : new[] { 7, 7, 7, 7, 7 }, stream.Requests);
            Assert.Equal(4L, reader.BytesProcessed); Assert.Equal(4UL, reader.CompletedReadBytes);
            int reads = stream.Requests.Count;
            Assert.Null(reader.Read()); Assert.Null(await reader.ReadAsync()); Assert.Equal(reads, stream.Requests.Count);
        }
        Assert.True(stream.CanRead);
    }

    private static XmlReader Native(byte[] bytes) => XmlReader.Create(new MemoryStream(bytes, writable: false),
        new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true });

    private sealed class UnreadableMemory(int length) : MemoryManager<byte>
    {
        public int Reads;
        public Memory<byte> Borrowed => CreateMemory(length);
        public override Span<byte> GetSpan() { Reads++; throw new InvalidOperationException("GetSpan must not run"); }
        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }

    private sealed class PendingWrite(Action afterWrite) : MemoryStream
    {
        public readonly TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult(true);
            await Release.Task;
            base.Write(buffer.Span);
            afterWrite(); // A successful transport return must count even if it makes cancellation visible.
        }
    }

    private sealed class ShortReads(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public readonly List<int> Requests = new();
        public int SyncReads, AsyncReads;
        public override int Read(byte[] buffer, int offset, int count)
        {
            SyncReads++; Requests.Add(count); return base.Read(buffer, offset, Math.Min(count, 1));
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested(); AsyncReads++; Requests.Add(buffer.Length);
            byte[] one = new byte[1];
            int count = base.Read(one, 0, Math.Min(buffer.Length, 1));
            if (count != 0) buffer.Span[0] = one[0];
            return ValueTask.FromResult(count);
        }
    }
}
