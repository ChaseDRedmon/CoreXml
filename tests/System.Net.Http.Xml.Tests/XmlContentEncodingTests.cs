using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;

namespace System.Net.Http.Xml.Tests;

public sealed partial class XmlContentEncodingTests
{
    private const int ChunkChars = 8192;

    [Theory]
    [InlineData("utf-16", 1200, "🚀")]
    [InlineData("utf-16le", 1200, "🚀")]
    [InlineData("utf-16be", 1201, "🚀")]
    [InlineData("us-ascii", 20127, "A")]
    [InlineData("iso-8859-1", 28591, "é")]
    [InlineData("windows-1252", 1252, "€")]
    [InlineData("iso-2022-jp", 50220, "日")]
    public async Task Large_writes_preserve_encoder_state_and_custom_string_contract(string charset, int codePage, string marker)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding encoding = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        // Split the surrogate pair or keep a Japanese shift sequence active across the input boundary.
        const string start = "<r>";
        string xml = start + new string('a', ChunkChars - start.Length - 1) + marker
            + new string(string.Equals(marker, "日", StringComparison.Ordinal) ? '日' : 'z', 5 * ChunkChars) + "</r>";
        byte[] body = encoding.GetBytes(xml);
        byte[] expected = string.Equals(charset, "utf-16", StringComparison.Ordinal) ? [0xFF, 0xFE, .. body] : body;

        var context = new StringContext(xml);
        using var content = CreateContent(charset, context);
        using var sync = new ProbeStream(asynchronous: false);
        content.CopyTo(sync, context: null, CancellationToken.None);
        Assert.Equal(1, context.Calls);
        Assert.True(sync.CanWrite);
        Assert.True(sync.Writes > 1);
        Assert.Equal(expected, sync.ToArray());

        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var asyncSink = new ProbeStream(asynchronous: true, resume: resume.Task);
        Task pending = content.CopyToAsync(asyncSink);
        Assert.False(pending.IsCompleted);
        resume.SetResult();
        await pending;
        Assert.Equal(2, context.Calls);
        Assert.True(asyncSink.CanWrite);
        Assert.True(asyncSink.Writes > 1);
        Assert.Equal(expected, asyncSink.ToArray());
    }

    [Theory]
    [InlineData("utf-16", 0, 1)]
    [InlineData("utf-16be", 0, 0)]
    [InlineData("iso-8859-1", 0, 0)]
    [InlineData("iso-8859-1", 16383, 1)]
    [InlineData("iso-8859-1", 16384, 1)]
    [InlineData("iso-8859-1", 16385, 3)]
    [InlineData("utf-16le", 8192, 1)]
    [InlineData("utf-16be", 8193, 2)]
    public async Task Single_buffer_cutoff_uses_encoded_bytes(string charset, int characters, int expectedWrites)
    {
        string xml = characters == 0 ? string.Empty : "<r>" + new string('é', characters - 7) + "</r>";
        byte[] expected = ExpectedWire(charset, xml);
        foreach (bool asynchronous in new[] { false, true })
        {
            var context = new StringContext(xml);
            using var content = CreateContent(charset, context);
            using var sink = new ProbeStream(asynchronous);
            await Copy(content, sink, asynchronous, CancellationToken.None);
            Assert.Equal(expectedWrites, sink.Writes);
            Assert.Equal(expected, sink.ToArray());
            Assert.Equal(1, context.Calls);
        }
    }

    [Theory]
    [InlineData("us-ascii", 0x00E9)]
    [InlineData("iso-8859-1", 0x20AC)]
    [InlineData("utf-16", 0xD800)]
    [InlineData("utf-16le", 0xD800)]
    [InlineData("utf-16be", 0xD800)]
    public async Task Late_strict_encoding_failures_preserve_only_the_generic_preamble(string charset, int invalidCharacter)
    {
        string xml = "<r>" + new string('x', 3 * ChunkChars) + (char)invalidCharacter + "</r>";
        byte[] expected = string.Equals(charset, "utf-16", StringComparison.Ordinal) ? [0xFF, 0xFE] : [];
        foreach (bool asynchronous in new[] { false, true })
        {
            var context = new StringContext(xml);
            using var content = CreateContent(charset, context);
            using var sink = new ProbeStream(asynchronous);
            await Assert.ThrowsAsync<EncoderFallbackException>(() => Copy(content, sink, asynchronous, CancellationToken.None));
            Assert.Equal(1, context.Calls);
            Assert.Equal(expected, sink.ToArray());
            Assert.True(sink.CanWrite);
        }
    }

    [Theory]
    [InlineData("utf-16")]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    [InlineData("iso-8859-1")]
    public async Task Write_failure_and_cancellation_leave_only_accepted_bytes_and_keep_destination_open(string charset)
    {
        string xml = "<r>" + new string('x', 3 * ChunkChars) + "</r>";
        byte[] wire = ExpectedWire(charset, xml);
        foreach (bool asynchronous in new[] { false, true })
        {
            var context = new StringContext(xml);
            using var content = CreateContent(charset, context);
            using var preCanceled = new ProbeStream(asynchronous);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Copy(content, preCanceled, asynchronous, new CancellationToken(canceled: true)));
            Assert.Equal(0, context.Calls);
            Assert.Equal(0, preCanceled.Writes);
            Assert.True(preCanceled.CanWrite);

            using var cancellation = new CancellationTokenSource();
            using var interrupted = new ProbeStream(asynchronous, cancelAfterWrite: cancellation);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Copy(content, interrupted, asynchronous, cancellation.Token));
            Assert.Equal(1, interrupted.Writes);
            Assert.True(interrupted.CanWrite);
            int accepted = charset switch
            {
                "utf-16" => 2,
                "iso-8859-1" => ChunkChars,
                _ => 2 * ChunkChars,
            };
            Assert.Equal(wire[..accepted], interrupted.ToArray());

            using var failing = new ProbeStream(asynchronous, rejectWrite: 2);
            var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
                Copy(content, failing, asynchronous, CancellationToken.None));
            Assert.IsType<IOException>(error.InnerException);
            Assert.Equal(2, failing.Writes);
            Assert.Equal(wire[..accepted], failing.ToArray());
            Assert.True(failing.CanWrite);
        }
    }

    [Fact]
    public async Task Cancellation_reaches_a_suspended_destination_before_it_accepts_a_chunk()
    {
        var context = new StringContext("<r>" + new string('é', 3 * ChunkChars) + "</r>");
        using var content = CreateContent("iso-8859-1", context);
        using var cancellation = new CancellationTokenSource();
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sink = new ProbeStream(asynchronous: true, resume: resume.Task);
        Task pending = content.CopyToAsync(sink, cancellation.Token);
        Assert.False(pending.IsCompleted);
        cancellation.Cancel();
        resume.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(0, sink.Writes);
        Assert.True(sink.CanWrite);
    }

    private static byte[] ExpectedWire(string charset, string xml) => charset switch
    {
        "utf-16" => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(xml)],
        "utf-16le" => Encoding.Unicode.GetBytes(xml),
        "utf-16be" => Encoding.BigEndianUnicode.GetBytes(xml),
        "iso-8859-1" => Encoding.Latin1.GetBytes(xml),
        _ => throw new ArgumentOutOfRangeException(nameof(charset)),
    };

    private static XmlContent CreateContent(string charset, StringContext context) =>
        XmlContent.Create(42, context, new MediaTypeHeaderValue("application/xml") { CharSet = charset });

    private static async Task Copy(XmlContent content, Stream sink, bool asynchronous, CancellationToken cancellationToken)
    {
        if (asynchronous)
            await content.CopyToAsync(sink, cancellationToken);
        else
            content.CopyTo(sink, context: null, cancellationToken);
    }

    private sealed class StringContext(string document) : XmlSerializerContext
    {
        public int Calls { get; private set; }
        public override XmlTypeInfo? GetTypeInfo(Type type) => throw new InvalidOperationException("Expected the string serializer.");

        public override bool TrySerializeToString(Type type, object? value, out string? xml)
        {
            Calls++;
            xml = document;
            return true;
        }
    }

    private sealed class ProbeStream(
        bool asynchronous,
        Task? resume = null,
        CancellationTokenSource? cancelAfterWrite = null,
        int rejectWrite = 0) : MemoryStream
    {
        public int Writes { get; private set; }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Assert.False(asynchronous);
            Accept(buffer);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Assert.True(asynchronous);
            if (resume is null)
                await Task.Yield();
            else
                await resume.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Accept(buffer.Span);
        }

        private void Accept(ReadOnlySpan<byte> buffer)
        {
            Assert.InRange(buffer.Length, 1, 16 * 1024);
            if (++Writes == rejectWrite)
                throw new IOException("Destination rejected the write.");
            base.Write(buffer.ToArray(), 0, buffer.Length);
            cancelAfterWrite?.Cancel();
        }
    }

    [Fact]
    public async Task M12_ExplicitUtf8Charset_MatchesRejectionAcrossFixedLengthAndChunked_ForAdditionalEncodingsProviderAndEbcdic()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        byte[] iso88592 = Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-2\"?><r/>");
        byte[] iso88591 = Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><r/>");
        byte[] ebcdic = Encoding.GetEncoding(37).GetBytes("<?xml version=\"1.0\" encoding=\"IBM037\"?><r/>");
        Assert.Equal(0x4C, ebcdic[0]);

        var additionalOpts = new System.Text.Xml.XmlSerializerOptions { AllowAdditionalEncodings = true };
        var providerAdditionalOpts = new System.Text.Xml.XmlSerializerOptions
        {
            EncodingProvider = CodePagesEncodingProvider.Instance,
            AllowAdditionalEncodings = true,
        };
        var providerLatin1Opts = new System.Text.Xml.XmlSerializerOptions
        {
            EncodingProvider = CodePagesEncodingProvider.Instance,
            AllowLatin1AndWindows1252 = true,
        };
        var defaultOpts = new System.Text.Xml.XmlSerializerOptions();

        await AssertMatchesFixedAndChunkedRejectionAsync(iso88592, additionalOpts);
        await AssertMatchesFixedAndChunkedRejectionAsync(iso88591, providerAdditionalOpts);
        await AssertMatchesFixedAndChunkedRejectionAsync(iso88591, providerLatin1Opts);
        await AssertMatchesFixedAndChunkedRejectionAsync(ebcdic, defaultOpts);
        await AssertMatchesFixedAndChunkedRejectionAsync(ebcdic, additionalOpts);

        // Sanity check: valid UTF-8 with explicit charset=utf-8 still succeeds on both paths.
        byte[] validUtf8 = "<?xml version=\"1.0\" encoding=\"utf-8\"?><r/>"u8.ToArray();
        using var fixedValid = new ByteArrayContent(validUtf8);
        fixedValid.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        Assert.NotNull(await fixedValid.ReadFromXmlAsync<M12Root>(additionalOpts));

        using var chunkedValid = new ChunkedContent(validUtf8);
        chunkedValid.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        Assert.NotNull(await chunkedValid.ReadFromXmlAsync<M12Root>(additionalOpts));
    }

    private static async Task AssertMatchesFixedAndChunkedRejectionAsync(byte[] payload, System.Text.Xml.XmlSerializerOptions options)
    {
        using var fixedContent = new ByteArrayContent(payload);
        fixedContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        Exception? fixedEx = await Record.ExceptionAsync(() => fixedContent.ReadFromXmlAsync<M12Root>(options));

        using var chunkedContent = new ChunkedContent(payload);
        chunkedContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        Exception? chunkedEx = await Record.ExceptionAsync(() => chunkedContent.ReadFromXmlAsync<M12Root>(options));

        Assert.NotNull(fixedEx);
        Assert.NotNull(chunkedEx);
        Assert.Equal(chunkedEx.GetType(), fixedEx.GetType());
    }

    [System.Text.Xml.Serialization.XmlRoot("r")]
    public sealed class M12Root;

    private sealed class ChunkedContent(byte[] data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(data, 0, data.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
