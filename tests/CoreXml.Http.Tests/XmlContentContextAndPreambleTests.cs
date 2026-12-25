using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;

namespace CoreXml.Http.Tests;

[XmlSerializable(typeof(ContextHttpPayload))]
public sealed partial class SourceGenHttpPayloadContext : XmlSerializerContext;

[XmlRoot("Payload", Namespace = "urn:stx:http:p29")]
public sealed class ContextHttpPayload
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("Text", Namespace = "urn:stx:http:p29")]
    public string Text { get; set; } = string.Empty;
}

[Collection(SequentialAllocationCollection.Name)]
public sealed class XmlContentContextAndPreambleTests
{
    static XmlContentContextAndPreambleTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static TheoryData<string, int, string, bool> CharsetMatrix() => new()
    {
        { "utf-8", 65001, "Café 🚀 €", false },
        { "utf-16", 1200, "Café 🚀 €", true },
        { "utf-16le", 1200, "Café 🚀 €", false },
        { "utf-16be", 1201, "Café 🚀 €", false },
        { "iso-8859-1", 28591, "Café", false },
        { "windows-1252", 1252, "Café €", false },
    };

    [Theory]
    [MemberData(nameof(CharsetMatrix))]
    public async Task SourceGen_context_preserves_exact_bytes_sync_and_async_across_charsets(
        string charset,
        int codePage,
        string text,
        bool expectUtf16LeBom)
    {
        var payload = new ContextHttpPayload { Id = 7, Text = text };
        byte[] utf8 = CoreXml.XmlSerializer.SerializeToUtf8Bytes(payload, SourceGenHttpPayloadContext.Default);
        Encoding encoding = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        byte[] body = codePage == 65001 ? utf8 : encoding.GetBytes(Encoding.UTF8.GetString(utf8));
        byte[] expected = expectUtf16LeBom ? [0xFF, 0xFE, .. body] : body;

        foreach (bool asynchronous in new[] { false, true })
        {
            using XmlContent content = XmlContent.Create(
                payload,
                SourceGenHttpPayloadContext.Default,
                new MediaTypeHeaderValue("application/xml") { CharSet = charset });

            using var sink = new MemoryStream();
            if (asynchronous)
            {
                await content.CopyToAsync(sink);
            }
            else
            {
                content.CopyTo(sink, context: null, CancellationToken.None);
            }

            Assert.Equal(expected, sink.ToArray());

            using var readBack = new ByteArrayContent(sink.ToArray());
            readBack.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = charset };
            ContextHttpPayload? roundTrip = await readBack.ReadFromXmlAsync<ContextHttpPayload>(SourceGenHttpPayloadContext.Default);
            Assert.NotNull(roundTrip);
            Assert.Equal(payload.Id, roundTrip.Id);
            Assert.Equal(payload.Text, roundTrip.Text);
        }
    }

    [Theory]
    [MemberData(nameof(CharsetMatrix))]
    public async Task Sync_and_async_writes_preserve_context_without_reflection_fallback(
        string charset,
        int codePage,
        string text,
        bool expectUtf16LeBom)
    {
        var line = new HttpOrderLineDto { Sequence = 9, Sku = text, Price = 12.50m };
        byte[] utf8 = CoreXml.XmlSerializer.SerializeToUtf8Bytes(line, ExtensibleOrderContext.Default);
        Encoding encoding = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        byte[] body = codePage == 65001 ? utf8 : encoding.GetBytes(Encoding.UTF8.GetString(utf8));
        byte[] expected = expectUtf16LeBom ? [0xFF, 0xFE, .. body] : body;

        foreach (bool asynchronous in new[] { false, true })
        {
            var trackingContext = new TrackingOrderContext();
            using XmlContent content = XmlContent.Create(
                line,
                trackingContext,
                new MediaTypeHeaderValue("application/xml") { CharSet = charset });

            using var sink = new MemoryStream();
            if (asynchronous)
            {
                await content.CopyToAsync(sink);
            }
            else
            {
                content.CopyTo(sink, context: null, CancellationToken.None);
            }

            Assert.Equal(expected, sink.ToArray());
            Assert.Equal(codePage == 65001 ? 0 : 1, trackingContext.StringCalls);
            if (asynchronous)
            {
                Assert.Equal(1, trackingContext.GetTypeInfoCalls);
            }
            else
            {
                Assert.Equal(1, trackingContext.StreamSerializeCalls);
                Assert.Equal(0, trackingContext.GetTypeInfoCalls);
            }
        }
    }

    [Theory]
    [MemberData(nameof(CharsetMatrix))]
    public async Task Pure_string_only_context_writes_sync_and_async_across_charsets(
        string charset,
        int codePage,
        string text,
        bool expectUtf16LeBom)
    {
        string xml = $"<PureString>{text}</PureString>";
        Encoding encoding = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        byte[] expected = codePage == 65001
            ? "<Int32>42</Int32>"u8.ToArray()
            : expectUtf16LeBom
                ? [0xFF, 0xFE, .. encoding.GetBytes(xml)]
                : encoding.GetBytes(xml);

        foreach (bool asynchronous in new[] { false, true })
        {
            var context = new PureStringOnlyContext(xml);
            using XmlContent content = XmlContent.Create(
                42,
                context,
                new MediaTypeHeaderValue("application/xml") { CharSet = charset });

            using var sink = new MemoryStream();
            if (asynchronous)
            {
                await content.CopyToAsync(sink);
            }
            else
            {
                content.CopyTo(sink, context: null, CancellationToken.None);
            }

            Assert.Equal(expected, sink.ToArray());
            Assert.Equal(0, context.GetTypeInfoCalls);
            Assert.Equal(codePage == 65001 ? 0 : 1, context.StringCalls);
        }
    }

    [Theory]
    [MemberData(nameof(CharsetMatrix))]
    public async Task Handwritten_string_only_context_writes_sync_and_async_across_charsets(
        string charset,
        int codePage,
        string text,
        bool expectUtf16LeBom)
    {
        string xml = $"<Custom>{text}</Custom>";
        Encoding encoding = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        byte[] body = encoding.GetBytes(xml);
        byte[] expected = expectUtf16LeBom ? [0xFF, 0xFE, .. body] : body;

        foreach (bool asynchronous in new[] { false, true })
        {
            var context = new HandwrittenStringContext(xml);
            using XmlContent content = XmlContent.Create(
                42,
                context,
                new MediaTypeHeaderValue("application/xml") { CharSet = charset });

            using var sink = new MemoryStream();
            if (asynchronous)
            {
                await content.CopyToAsync(sink);
            }
            else
            {
                content.CopyTo(sink, context: null, CancellationToken.None);
            }

            Assert.Equal(expected, sink.ToArray());
            Assert.Equal(0, context.GetTypeInfoCalls);
            if (codePage == 65001)
            {
                Assert.Equal(0, context.StringCalls);
                Assert.Equal(1, context.StreamCalls + context.PipeCalls);
            }
            else
            {
                Assert.Equal(1, context.StringCalls);
                Assert.Equal(0, context.StreamCalls);
                Assert.Equal(0, context.PipeCalls);
            }
        }
    }

    [Fact]
    public async Task WriteEncodedAsync_utf16_preamble_has_zero_heap_allocation()
    {
        const string xml = "<Custom>Café</Custom>";
        byte[] expectedBody = Encoding.Unicode.GetBytes(xml);
        byte[] expectedWithBom = [0xFF, 0xFE, .. expectedBody];

        using XmlContent contentWithBom = XmlContent.Create(
            42,
            new HandwrittenStringContext(xml),
            new MediaTypeHeaderValue("application/xml") { CharSet = "utf-16" });
        using XmlContent contentNoBom = XmlContent.Create(
            42,
            new HandwrittenStringContext(xml),
            new MediaTypeHeaderValue("application/xml") { CharSet = "utf-16le" });

        using var sink = new NonAllocatingWriteStream(1024);

        // Warm up JIT, cached encoding resolution, and ArrayPool<byte>.Shared.
        await contentWithBom.CopyToAsync(sink);
        Assert.Equal(expectedWithBom, sink.WrittenSpan.ToArray());
        sink.Reset();

        await contentNoBom.CopyToAsync(sink);
        Assert.Equal(expectedBody, sink.WrittenSpan.ToArray());
        sink.Reset();

        long bomBefore = GC.GetAllocatedBytesForCurrentThread();
        await contentWithBom.CopyToAsync(sink);
        long bomAllocated = GC.GetAllocatedBytesForCurrentThread() - bomBefore;
        Assert.Equal(expectedWithBom, sink.WrittenSpan.ToArray());
        sink.Reset();

        long noBomBefore = GC.GetAllocatedBytesForCurrentThread();
        await contentNoBom.CopyToAsync(sink);
        long noBomAllocated = GC.GetAllocatedBytesForCurrentThread() - noBomBefore;
        Assert.Equal(expectedBody, sink.WrittenSpan.ToArray());

        // The UTF-16 preamble write must allocate zero additional bytes compared to preamble-free UTF-16LE.
        Assert.Equal(noBomAllocated, bomAllocated);

        DebuggableAttribute? debuggable = typeof(XmlContent).Assembly.GetCustomAttribute<DebuggableAttribute>();
        if (debuggable is not { IsJITOptimizerDisabled: true })
        {
            Assert.Equal(0, bomAllocated);
        }
    }

    private sealed class TrackingOrderContext : ExtensibleOrderContext
    {
        public int GetTypeInfoCalls { get; private set; }
        public int StreamSerializeCalls { get; private set; }
        public int PipeSerializeAsyncCalls { get; private set; }
        public int StringCalls { get; private set; }

        public override XmlTypeInfo? GetTypeInfo(Type type)
        {
            GetTypeInfoCalls++;
            return base.GetTypeInfo(type);
        }

        public override bool TrySerializeToString(Type type, object? value, out string? xml)
        {
            StringCalls++;
            xml = null;
            return false;
        }

        public override bool TrySerialize(Type type, object? value, Stream destination)
        {
            StreamSerializeCalls++;
            return base.TrySerialize(type, value, destination);
        }

        public override bool TrySerializeAsync(
            Type type,
            object? value,
            PipeWriter destination,
            CancellationToken cancellationToken,
            out Task? task)
        {
            PipeSerializeAsyncCalls++;
            return base.TrySerializeAsync(type, value, destination, cancellationToken, out task);
        }
    }

    private sealed class PureStringOnlyContext(string document) : XmlSerializerContext
    {
        public int GetTypeInfoCalls { get; private set; }
        public int StringCalls { get; private set; }

        public override XmlTypeInfo? GetTypeInfo(Type type)
        {
            GetTypeInfoCalls++;
            throw new InvalidOperationException("Expected the string serializer or built-in scalar contract.");
        }

        public override bool TrySerializeToString(Type type, object? value, out string? xml)
        {
            StringCalls++;
            xml = document;
            return true;
        }
    }

    private sealed class HandwrittenStringContext(string document) : XmlSerializerContext
    {
        public int GetTypeInfoCalls { get; private set; }
        public int StringCalls { get; private set; }
        public int StreamCalls { get; private set; }
        public int PipeCalls { get; private set; }

        public override XmlTypeInfo? GetTypeInfo(Type type)
        {
            GetTypeInfoCalls++;
            throw new InvalidOperationException("Reflection metadata lookup must not run for handwritten string context.");
        }

        public override bool TrySerializeToString(Type type, object? value, out string? xml)
        {
            StringCalls++;
            xml = document;
            return true;
        }

        public override bool TrySerialize(Type type, object? value, Stream destination)
        {
            StreamCalls++;
            byte[] utf8 = Encoding.UTF8.GetBytes(document);
            destination.Write(utf8, 0, utf8.Length);
            return true;
        }

        public override bool TrySerializeAsync(
            Type type,
            object? value,
            PipeWriter destination,
            CancellationToken cancellationToken,
            out Task? task)
        {
            PipeCalls++;
            byte[] utf8 = Encoding.UTF8.GetBytes(document);
            Span<byte> span = destination.GetSpan(utf8.Length);
            utf8.CopyTo(span);
            destination.Advance(utf8.Length);
            task = Task.CompletedTask;
            return true;
        }
    }

    private sealed class NonAllocatingWriteStream(int capacity) : Stream
    {
        private readonly byte[] _buffer = new byte[capacity];
        private int _length;

        public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _length);

        public void Reset() => _length = 0;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _length;
        public override long Position { get => _length; set => throw new NotSupportedException(); }

        public override void Flush() { }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            buffer.CopyTo(_buffer.AsSpan(_length));
            _length += buffer.Length;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }
    }
}
