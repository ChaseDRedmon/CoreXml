using System.Text;
using System.Text.Xml;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

/// <summary>Independent byte-level #148 oracles on the production backend, not candidate parity.</summary>
public sealed class Utf8BomDeclarationTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData("iso-8859-1")]
    [InlineData("latin1")]
    [InlineData("ISO_8859-1")]
    [InlineData("us-ascii")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    public async Task Utf8_bom_rejects_incompatible_declaration_before_content(string encoding)
    {
        for (int route = 0; route < 4; route++)
        foreach (int chunk in new[] { 1, 2, 4096 })
        foreach (bool malformed in new[] { false, true })
        {
            // The same declaration failure must precede even deliberately invalid content.
            using var stream = new Input(Utf8(Declaration(encoding) + (malformed ? "<" : Body(route, "ok")), true), chunk, route >= 2);
            var error = route >= 2 && encoding != "utf-16"
                ? (Exception)await Assert.ThrowsAsync<XmlProcessingException>(() => Read(route, stream))
                : await Assert.ThrowsAsync<XmlException>(() => Read(route, stream));
            // Async serializer declaration checks are owned; native decoding can reject first.
            if (encoding == "iso-8859-1") Assert.Contains("UTF-8 byte order mark", error.Message, StringComparison.Ordinal);
            Assert.False(stream.Closed);
            if (route >= 2) Assert.True(stream.AsyncReads > 0);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("UTF-8")]
    [InlineData("utf-8")]
    [InlineData("uTf-8")]
    public async Task Utf8_bom_controls_preserve_non_ascii_content(string? encoding)
    {
        for (int route = 0; route < 4; route++)
        {
            using var stream = new Input(Utf8((encoding is null ? "" : Declaration(encoding)) + Body(route, "éΩ"), true), 1, route >= 2);
            Assert.Equal("éΩ", await Read(route, stream));
            Assert.False(stream.Closed);
        }
    }

    [Fact]
    public void Public_reader_rejects_canonical_latin1_before_exposing_declaration()
    {
        // Valid ASCII content rules out a later decoding/content error as the cause.
        using var stream = new Input(Utf8(Declaration("iso-8859-1") + "<String>ok</String>", true), 1, false);
        using var reader = new XmlSerializerOptions { UseNativeReader = true }.CreateReader(stream);
        var error = Assert.Throws<XmlException>(() => reader.Read());
        Assert.Contains("UTF-8 byte order mark", error.Message, StringComparison.Ordinal);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.False(stream.Closed);
    }

    [Theory]
    [InlineData("latin1")]
    [InlineData("ISO_8859-1")]
    public async Task Supported_latin1_aliases_without_bom_preserve_content(string encoding)
    {
        for (int route = 0; route < 4; route++)
        {
            using var stream = new Input(Encoding.Latin1.GetBytes(Declaration(encoding) + Body(route, "é")), 1, route >= 2);
            Assert.Equal("é", await Read(route, stream));
            Assert.False(stream.Closed);
        }
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("unicode-1-1-utf-8")]
    [InlineData("x-stx-unknown-encoding")]
    public async Task Other_names_match_native_on_identical_bytes(string encoding)
    {
        for (int route = 0; route < 4; route++)
        foreach (bool bom in new[] { false, true })
        {
            byte[] bytes = Utf8(Declaration(encoding) + Body(route, "éΩ"), bom);
            string? nativeValue = null;
            var nativeError = Xunit.Record.Exception(() =>
            {
                using var nativeStream = new MemoryStream(bytes);
                using var native = XmlReader.Create(nativeStream, new XmlReaderSettings { XmlResolver = null });
                native.MoveToContent();
                if (route == 3) { native.ReadStartElement("List"); native.MoveToContent(); }
                nativeValue = native.ReadElementContentAsString();
            });
            using var stream = new Input(bytes, 1, route >= 2);
            if (nativeError is null)
            {
                Assert.Equal("éΩ", nativeValue);
                Assert.Equal(nativeValue, await Read(route, stream));
            }
            else
            {
                var error = await Xunit.Record.ExceptionAsync(async () => { await Read(route, stream); });
                Assert.NotNull(error);
                Assert.Equal(nativeError.GetType(), error.GetType());
                Assert.Equal(nativeError.Message, error.Message);
            }
            Assert.False(stream.Closed);
        }
    }

    [Fact]
    public async Task No_bom_latin1_and_utf16_bom_remain_encoding_aware()
    {
        for (int route = 0; route < 4; route++)
        foreach (var encoding in new Encoding[] { Encoding.Latin1, Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            string name = encoding == Encoding.Latin1 ? "iso-8859-1" : "utf-16";
            byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes(Declaration(name) + Body(route, "é"))).ToArray();
            using var stream = new Input(bytes, 1, route >= 2);
            Assert.Equal("é", await Read(route, stream));
            Assert.False(stream.Closed);
        }
    }

    [Fact]
    public async Task Current_stream_position_is_the_logical_start()
    {
        for (int route = 0; route < 4; route++)
        foreach (bool incompatible in new[] { false, true })
        {
            byte[] payload = Utf8(Declaration(incompatible ? "iso-8859-1" : "utf-8") + Body(route, "é"), true);
            using var stream = new MemoryStream(new byte[] { 0, 255, 0, 255 }.Concat(payload).ToArray());
            stream.Position = 4;
            if (incompatible)
            {
                var error = route >= 2
                    ? (Exception)await Assert.ThrowsAsync<XmlProcessingException>(() => Read(route, stream))
                    : await Assert.ThrowsAsync<XmlException>(() => Read(route, stream));
                Assert.Contains("UTF-8 byte order mark", error.Message, StringComparison.Ordinal);
            }
            else Assert.Equal("é", await Read(route, stream));
            Assert.True(stream.CanRead);
        }
    }

    [Fact]
    public async Task Interior_bom_is_content_not_an_encoding_signal()
    {
        for (int route = 0; route < 4; route++)
        {
            // UTF8 bytes EF BB BF inside Latin1 content represent three ordinary characters.
            string text = Declaration("iso-8859-1") + Body(route, "ï»¿");
            using var stream = new Input(Encoding.Latin1.GetBytes(text), 1, route >= 2);
            Assert.Equal("ï»¿", await Read(route, stream));
        }
    }

    [Fact]
    public void TextReader_has_no_observable_byte_order_mark_or_original_encoding()
    {
        string xml = Declaration("iso-8859-1") + "<String>éΩ</String>";
        using var text = new StringReader(xml);
        using (var reader = new XmlSerializerOptions().CreateReader(text))
        {
            reader.MoveToContent();
            Assert.Equal("éΩ", reader.ReadElementContentAsString());
            Assert.False(reader.Read());
        }
        Assert.Equal(-1, text.Peek()); // Reader disposal must not close borrowed decoded input.
        Assert.Equal("éΩ", XmlSerializer.Deserialize<string>(xml));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Prefix_reads_propagate_transport_fault_and_cancellation_without_closing(int route)
    {
        var fault = new IOException("BOM prefix read failed");
        using (var stream = new Input(Utf8(Declaration("utf-8") + Body(route, "ok"), true), 1, true) { FaultAt = 2, Fault = fault })
        {
            Assert.Same(fault, await Assert.ThrowsAsync<IOException>(() => Read(route, stream)));
            Assert.False(stream.Closed);
        }
        using var cts = new CancellationTokenSource();
        using var canceled = new Input(Utf8(Declaration("utf-8") + Body(route, "ok"), true), 1, true)
        { FaultAt = 2, Cancel = cts };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read(route, canceled, cts.Token));
        Assert.True(canceled.LastToken.IsCancellationRequested);
        Assert.False(canceled.Closed);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Prefix_reads_reject_negative_transport_count_without_closing(int route)
    {
        using var stream = new Input(Utf8(Declaration("utf-8") + Body(route, "ok"), true), 1, true)
        { FaultAt = 2, InvalidCount = true };
        await Assert.ThrowsAsync<IOException>(() => Read(route, stream));
        Assert.False(stream.Closed);
    }

    private static string Declaration(string encoding) => $"<?xml version='1.0' encoding='{encoding}'?>";
    private static string Body(int route, string value) => route == 3 ? $"<List><Item>{value}</Item></List>" : $"<String>{value}</String>";
    private static byte[] Utf8(string xml, bool bom) => (bom ? new byte[] { 0xef, 0xbb, 0xbf } : Array.Empty<byte>()).Concat(Encoding.UTF8.GetBytes(xml)).ToArray();

    private static async Task<string?> Read(int route, Stream stream, CancellationToken token = default)
    {
        // Await settlement before callers dispose input; synchronous hangs need the external host bound.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(Limit);
        token = deadline.Token;
        var options = new XmlSerializerOptions { UseNativeReader = true };
        switch (route)
        {
            case 0:
                using (var reader = options.CreateReader(stream))
                {
                    reader.MoveToContent();
                    string value = reader.ReadElementContentAsString();
                    Assert.False(reader.Read());
                    return value;
                }
            case 1: return XmlSerializer.Deserialize<string>(stream, options);
            case 2: return await XmlSerializer.DeserializeAsync<string>(stream, options, token);
            default:
                await using (var iterator = XmlSerializer.DeserializeAsyncEnumerable<string>(stream, options, token).GetAsyncEnumerator())
                {
                    Assert.True(await iterator.MoveNextAsync());
                    string? value = iterator.Current;
                    Assert.False(await iterator.MoveNextAsync());
                    return value;
                }
        }
    }

    private sealed class Input(byte[] bytes, int chunk, bool asyncOnly) : Stream
    {
        private int offset;
        public bool Closed;
        public int AsyncReads;
        public int FaultAt = -1;
        public Exception? Fault;
        public bool InvalidCount;
        public CancellationTokenSource? Cancel;
        public CancellationToken LastToken { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int start, int count)
        {
            if (asyncOnly) throw new InvalidOperationException("Synchronous fallback");
            return Copy(buffer.AsSpan(start, count));
        }
        private int Copy(Span<byte> target)
        {
            int count = Math.Min(Math.Min(chunk, target.Length), bytes.Length - offset);
            bytes.AsSpan(offset, count).CopyTo(target);
            offset += count;
            return count;
        }
        public override Task<int> ReadAsync(byte[] buffer, int start, int count, CancellationToken token) => ReadAsync(buffer.AsMemory(start, count), token).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            AsyncReads++;
            LastToken = token;
            // Exercise suspension without queueing a scheduler turn for every fixture byte.
            if (AsyncReads == 1) await Task.Yield();
            if (offset == FaultAt)
            {
                if (Fault is not null) throw Fault;
                if (InvalidCount) return -1;
                Cancel?.Cancel();
            }
            token.ThrowIfCancellationRequested();
            return Copy(buffer.Span);
        }
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
