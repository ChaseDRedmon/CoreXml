using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Http.Tests;

public sealed partial class XmlContentEncodingTests
{
    private const int ChunkChars = 8192;
    [TestCase("utf-16",1200,"🚀")]
    [TestCase("utf-16le",1200,"🚀")]
    [TestCase("utf-16be",1201,"🚀")]
    [TestCase("us-ascii",20127,"A")]
    [TestCase("iso-8859-1",28591,"é")]
    [TestCase("windows-1252",1252,"€")]
    [TestCase("iso-2022-jp",50220,"日")]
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
        context.Calls.ShouldBe(1);
        sync.CanWrite.ShouldBeTrue();
        (sync.Writes > 1).ShouldBeTrue();
        sync.ToArray().ShouldBe(expected);

        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var asyncSink = new ProbeStream(asynchronous: true, resume: resume.Task);
        Task pending = content.CopyToAsync(asyncSink);
        pending.IsCompleted.ShouldBeFalse();
        resume.SetResult();
        await pending;
        context.Calls.ShouldBe(2);
        asyncSink.CanWrite.ShouldBeTrue();
        (asyncSink.Writes > 1).ShouldBeTrue();
        asyncSink.ToArray().ShouldBe(expected);
    }
    [TestCase("utf-16",0,1)]
    [TestCase("utf-16be",0,0)]
    [TestCase("iso-8859-1",0,0)]
    [TestCase("iso-8859-1",16383,1)]
    [TestCase("iso-8859-1",16384,1)]
    [TestCase("iso-8859-1",16385,3)]
    [TestCase("utf-16le",8192,1)]
    [TestCase("utf-16be",8193,2)]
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
            sink.Writes.ShouldBe(expectedWrites);
            sink.ToArray().ShouldBe(expected);
            context.Calls.ShouldBe(1);
        }
    }
    [TestCase("us-ascii",0x00E9)]
    [TestCase("iso-8859-1",0x20AC)]
    [TestCase("utf-16",0xD800)]
    [TestCase("utf-16le",0xD800)]
    [TestCase("utf-16be",0xD800)]
    public async Task Late_strict_encoding_failures_preserve_only_the_generic_preamble(string charset, int invalidCharacter)
    {
        string xml = "<r>" + new string('x', 3 * ChunkChars) + (char)invalidCharacter + "</r>";
        byte[] expected = string.Equals(charset, "utf-16", StringComparison.Ordinal) ? [0xFF, 0xFE] : [];
        foreach (bool asynchronous in new[] { false, true })
        {
            var context = new StringContext(xml);
            using var content = CreateContent(charset, context);
            using var sink = new ProbeStream(asynchronous);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<EncoderFallbackException>(() => Copy(content, sink, asynchronous, CancellationToken.None));
            context.Calls.ShouldBe(1);
            sink.ToArray().ShouldBe(expected);
            sink.CanWrite.ShouldBeTrue();
        }
    }
    [TestCase("utf-16")]
    [TestCase("utf-16le")]
    [TestCase("utf-16be")]
    [TestCase("iso-8859-1")]
    public async Task Write_failure_and_cancellation_leave_only_accepted_bytes_and_keep_destination_open(string charset)
    {
        string xml = "<r>" + new string('x', 3 * ChunkChars) + "</r>";
        byte[] wire = ExpectedWire(charset, xml);
        foreach (bool asynchronous in new[] { false, true })
        {
            var context = new StringContext(xml);
            using var content = CreateContent(charset, context);
            using var preCanceled = new ProbeStream(asynchronous);
            await Should.ThrowAsync<OperationCanceledException>(() =>
                Copy(content, preCanceled, asynchronous, new CancellationToken(canceled: true)));
            context.Calls.ShouldBe(0);
            preCanceled.Writes.ShouldBe(0);
            preCanceled.CanWrite.ShouldBeTrue();

            using var cancellation = new CancellationTokenSource();
            using var interrupted = new ProbeStream(asynchronous, cancelAfterWrite: cancellation);
            await Should.ThrowAsync<OperationCanceledException>(() =>
                Copy(content, interrupted, asynchronous, cancellation.Token));
            interrupted.Writes.ShouldBe(1);
            interrupted.CanWrite.ShouldBeTrue();
            int accepted = charset switch
            {
                "utf-16" => 2,
                "iso-8859-1" => ChunkChars,
                _ => 2 * ChunkChars,
            };
            interrupted.ToArray().ShouldBe(wire[..accepted]);

            using var failing = new ProbeStream(asynchronous, rejectWrite: 2);
            var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<HttpRequestException>(() =>
                Copy(content, failing, asynchronous, CancellationToken.None));
            error.InnerException.ShouldBeOfType<IOException>();
            failing.Writes.ShouldBe(2);
            failing.ToArray().ShouldBe(wire[..accepted]);
            failing.CanWrite.ShouldBeTrue();
        }
    }

    [Test]
    public async Task Cancellation_reaches_a_suspended_destination_before_it_accepts_a_chunk()
    {
        var context = new StringContext("<r>" + new string('é', 3 * ChunkChars) + "</r>");
        using var content = CreateContent("iso-8859-1", context);
        using var cancellation = new CancellationTokenSource();
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sink = new ProbeStream(asynchronous: true, resume: resume.Task);
        Task pending = content.CopyToAsync(sink, cancellation.Token);
        pending.IsCompleted.ShouldBeFalse();
        cancellation.Cancel();
        resume.SetResult();
        await Should.ThrowAsync<OperationCanceledException>(() => pending);
        sink.Writes.ShouldBe(0);
        sink.CanWrite.ShouldBeTrue();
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
            asynchronous.ShouldBeFalse();
            Accept(buffer);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            asynchronous.ShouldBeTrue();
            if (resume is null)
                await Task.Yield();
            else
                await resume.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Accept(buffer.Span);
        }

        private void Accept(ReadOnlySpan<byte> buffer)
        {
            buffer.Length.ShouldBeInRange(1,16 * 1024);
            if (++Writes == rejectWrite)
                throw new IOException("Destination rejected the write.");
            base.Write(buffer.ToArray(), 0, buffer.Length);
            cancelAfterWrite?.Cancel();
        }
    }

    [Test]
    public async Task M12_ExplicitUtf8Charset_MatchesRejectionAcrossFixedLengthAndChunked_ForAdditionalEncodingsProviderAndEbcdic()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        byte[] iso88592 = Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-2\"?><r/>");
        byte[] iso88591 = Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><r/>");
        byte[] ebcdic = Encoding.GetEncoding(37).GetBytes("<?xml version=\"1.0\" encoding=\"IBM037\"?><r/>");
        ebcdic[0].ShouldBe((byte)0x4C);

        var additionalOpts = new CoreXml.XmlSerializerOptions { AllowAdditionalEncodings = true };
        var providerAdditionalOpts = new CoreXml.XmlSerializerOptions
        {
            EncodingProvider = CodePagesEncodingProvider.Instance,
            AllowAdditionalEncodings = true,
        };
        var providerLatin1Opts = new CoreXml.XmlSerializerOptions
        {
            EncodingProvider = CodePagesEncodingProvider.Instance,
            AllowLatin1AndWindows1252 = true,
        };
        var defaultOpts = new CoreXml.XmlSerializerOptions();

        await AssertMatchesFixedAndChunkedRejectionAsync(iso88592, additionalOpts);
        await AssertMatchesFixedAndChunkedRejectionAsync(iso88591, providerAdditionalOpts);
        await AssertMatchesFixedAndChunkedRejectionAsync(iso88591, providerLatin1Opts);
        await AssertMatchesFixedAndChunkedRejectionAsync(ebcdic, defaultOpts);
        await AssertMatchesFixedAndChunkedRejectionAsync(ebcdic, additionalOpts);

        // Sanity check: valid UTF-8 with explicit charset=utf-8 still succeeds on both paths.
        byte[] validUtf8 = "<?xml version=\"1.0\" encoding=\"utf-8\"?><r/>"u8.ToArray();
        using var fixedValid = new ByteArrayContent(validUtf8);
        fixedValid.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        (await fixedValid.ReadFromXmlAsync<M12Root>(additionalOpts)).ShouldNotBeNull();

        using var chunkedValid = new ChunkedContent(validUtf8);
        chunkedValid.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        (await chunkedValid.ReadFromXmlAsync<M12Root>(additionalOpts)).ShouldNotBeNull();
    }

    private static async Task AssertMatchesFixedAndChunkedRejectionAsync(byte[] payload, CoreXml.XmlSerializerOptions options)
    {
        using var fixedContent = new ByteArrayContent(payload);
        fixedContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        Exception? fixedEx = await TestRecord.ExceptionAsync(() => fixedContent.ReadFromXmlAsync<M12Root>(options));

        using var chunkedContent = new ChunkedContent(payload);
        chunkedContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        Exception? chunkedEx = await TestRecord.ExceptionAsync(() => chunkedContent.ReadFromXmlAsync<M12Root>(options));

        fixedEx.ShouldNotBeNull();
        chunkedEx.ShouldNotBeNull();
        fixedEx.GetType().ShouldBe(chunkedEx.GetType());
    }

    [CoreXml.Serialization.XmlRoot("r")]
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
