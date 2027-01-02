using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Json.AspNetCore.Tests;

public sealed class BridgeTests
{
    private const string Xml = "application/fhir+xml";
    private const string Json = "application/fhir+json";
    private const string ResourceXml = "<Location xmlns='http://hl7.org/fhir'><id value='a'/></Location>";
    private const string ResourceJson = """{"resourceType":"Location","id":"a"}""";
    [TestCase(Xml,"",Json,ResourceXml)]
    [TestCase(Xml,"*/*",Json,ResourceXml)]
    [TestCase(Xml + "; fhirVersion=\"4.0\"; charset=UTF-8",Json + ";q=0.5, */*;q=0",Json,ResourceXml)]
    [TestCase(Json,"application/*",Xml,ResourceJson)]
    [TestCase(Json,Xml + ";fhirVersion=4.0; q=1, application/*;q=0",Xml,ResourceJson)]
    [TestCase(Json,Xml + ";fhirVersion=4.0, " + Xml + ";q=0",Xml,ResourceJson)]
    public async Task Negotiates_opposite_format_over_request_and_response_pipes(
        string source, string accept, string expected, string resource)
    {
        var context = Create(source, accept, resource);
        context.Response.Headers.Vary = "Origin";
        await new FhirDirectoryBridge().TranscodeAsync(context);
        context.Response.StatusCode.ShouldBe(200);
        context.Response.ContentType.ShouldBe(expected + "; charset=utf-8; fhirVersion=4.0");
        context.Response.Headers.Vary.ToArray().Contains("Origin", StringComparer.Ordinal).ShouldBeTrue();
        context.Response.Headers.Vary.ToArray().Contains("Accept", StringComparer.Ordinal).ShouldBeTrue();
        var response = (MemoryStream)context.Response.Body;
        string body = Encoding.UTF8.GetString(response.ToArray());
        if (string.Equals(expected, Xml, StringComparison.Ordinal))
        {
            XNode.DeepEquals(XElement.Parse(ResourceXml), XElement.Parse(body)).ShouldBeTrue();
        }
        else
        {
            body.ShouldBe(ResourceJson);
            using var json = JsonDocument.Parse(body);
            json.RootElement.GetProperty("resourceType").GetString().ShouldBe("Location");
        }
        context.Request.Body.CanRead.ShouldBeTrue();
        response.CanWrite.ShouldBeTrue();
    }
    [TestCase("",Json,415)]
    [TestCase("application/xml",Json,415)]
    [TestCase(Xml + "; charset=iso-8859-1",Json,415)]
    [TestCase(Xml + "; fhirVersion=5.0",Json,415)]
    [TestCase(Xml + "; q=0.9",Json,415)]
    [TestCase(Xml,"application/json",406)]
    [TestCase(Xml,Xml,406)]
    [TestCase(Xml,Json + ";fhirVersion=5.0",406)]
    [TestCase(Xml,"application/*;q=0, */*",406)]
    [TestCase(Xml,Json + ";q=0, application/*",406)]
    [TestCase(Xml,Json + ";charset=utf-8;q=0, " + Json,406)]
    [TestCase(Xml,Json + ";q=2, */*",400)]
    [TestCase(Xml,Json + ";q=0.1234, */*",400)]
    [TestCase(Xml,Json + ";q=abc",400)]
    [TestCase(Xml,Json + ";q=1;q=0",400)]
    [TestCase(Xml,"invalid",400)]
    public async Task Unacceptable_headers_return_without_consuming_input(string source, string accept, int status)
    {
        var context = Create(source, accept, ResourceXml);
        await new FhirDirectoryBridge().TranscodeAsync(context);
        context.Response.StatusCode.ShouldBe(status);
        context.Request.Body.Position.ShouldBe(0);
        context.Response.ContentLength.ShouldBe(0L);
        ((MemoryStream)context.Response.Body).ToArray().ShouldBeEmpty();
    }

    [Test]
    public async Task Request_limits_encoding_and_abort_apply_before_conversion()
    {
        var bridge = new FhirDirectoryBridge(new() { MaxDocumentBytes = 128 });
        var context = Create(Json, Xml, ResourceJson);
        context.Request.Headers.ContentEncoding = "gzip";
        await bridge.TranscodeAsync(context);
        context.Response.StatusCode.ShouldBe(415);
        context = Create(Json, Xml, ResourceJson);
        context.Request.ContentLength = 129;
        await bridge.TranscodeAsync(context);
        context.Response.StatusCode.ShouldBe(413);
        context = Create(Xml, Json, new string(' ', 150) + ResourceXml);
        context.Request.ContentLength = null;
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => bridge.TranscodeAsync(context));
        context = Create(Xml, Json, ResourceXml);
        context.RequestAborted = new CancellationToken(canceled: true);
        await Should.ThrowAsync<OperationCanceledException>(() => bridge.TranscodeAsync(context));
        context.Request.Body.Position.ShouldBe(0);
    }

    [TestCase(Xml, Json, Json, ResourceXml)]
    [TestCase(Xml + "; charset=utf-8", Json + "; charset=utf-8", Json, ResourceXml)]
    [TestCase(Xml + "; fhirVersion=4.0", Json + "; fhirVersion=4.0", Json, ResourceXml)]
    [TestCase(Xml + "; charset=utf-8; fhirVersion=4.0", Json + "; charset=utf-8; fhirVersion=4.0", Json, ResourceXml)]
    [TestCase("APPLICATION/FHIR+XML; CHARSET=UTF-8; FHIRVERSION=4.0", "APPLICATION/FHIR+JSON; CHARSET=UTF-8; FHIRVERSION=4.0", Json, ResourceXml)]
    [TestCase(Json, Xml, Xml, ResourceJson)]
    [TestCase(Json + "; charset=utf-8", Xml + "; charset=utf-8", Xml, ResourceJson)]
    [TestCase(Json + "; fhirVersion=4.0", Xml + "; fhirVersion=4.0", Xml, ResourceJson)]
    [TestCase(Json + "; charset=utf-8; fhirVersion=4.0", "APPLICATION/*", Xml, ResourceJson)]
    [TestCase(Xml, "*/*", Json, ResourceXml)]
    public async Task Canonical_fast_path_content_type_and_accept_headers_succeed(
        string source, string accept, string expected, string resource)
    {
        var context = Create(source, accept, resource);
        await new FhirDirectoryBridge().TranscodeAsync(context);
        context.Response.StatusCode.ShouldBe(200);
        context.Response.ContentType.ShouldBe(expected + "; charset=utf-8; fhirVersion=4.0");
        context.Response.Headers.Vary.ToArray().Contains("Accept", StringComparer.Ordinal).ShouldBeTrue();
    }

    [Test]
    public async Task Slow_path_headers_and_vary_emission_preserve_rfc9110_semantics()
    {
        var bridge = new FhirDirectoryBridge(new() { MaxDocumentBytes = 128 });

        var quoted = Create(Xml + "; charset=\"utf-8\"; fhirVersion=\"4.0\"", Json + "; charset=\"utf-8\"", ResourceXml);
        await bridge.TranscodeAsync(quoted);
        quoted.Response.StatusCode.ShouldBe(200);
        quoted.Response.Headers.Vary.ToArray().Contains("Accept", StringComparer.Ordinal).ShouldBeTrue();

        foreach (string excluded in new[] { Json + ";q=0", "*/*;q=0", "application/*;q=0" })
        {
            var ctx = Create(Xml, excluded, ResourceXml);
            await bridge.TranscodeAsync(ctx);
            ctx.Response.StatusCode.ShouldBe(406);
            ctx.Response.Headers.Vary.ToArray().Contains("Accept", StringComparer.Ordinal).ShouldBeTrue();
        }

        var invalidQ = Create(Xml, Json + ";q=1.5", ResourceXml);
        await bridge.TranscodeAsync(invalidQ);
        invalidQ.Response.StatusCode.ShouldBe(400);
        invalidQ.Response.Headers.Vary.ToArray().Contains("Accept", StringComparer.Ordinal).ShouldBeTrue();

        var identity = Create(Xml, Json, ResourceXml);
        identity.Request.Headers.ContentEncoding = "IDENTITY";
        await bridge.TranscodeAsync(identity);
        identity.Response.StatusCode.ShouldBe(200);

        var multiEncoding = Create(Xml, Json, ResourceXml);
        multiEncoding.Request.Headers.ContentEncoding = new Microsoft.Extensions.Primitives.StringValues(["identity", "gzip"]);
        await bridge.TranscodeAsync(multiEncoding);
        multiEncoding.Response.StatusCode.ShouldBe(415);
        multiEncoding.Response.Headers.Vary.ToArray().Contains("Accept", StringComparer.Ordinal).ShouldBeFalse();

        var tooLarge = Create(Xml, Json, ResourceXml);
        tooLarge.Request.ContentLength = 129;
        await bridge.TranscodeAsync(tooLarge);
        tooLarge.Response.StatusCode.ShouldBe(413);
        tooLarge.Response.Headers.Vary.ToArray().Contains("Accept", StringComparer.Ordinal).ShouldBeFalse();
    }

    [TestCase(4096)]
    [TestCase(512)]
    public async Task Staging_pipe_writer_flushes_large_payload_in_natural_destination_slabs(int slabSize)
    {
        string description = new('x', 20_000);
        string inputJson = $$"""{"resourceType":"Location","id":"a","description":"{{description}}"}""";
        var observer = new SlabObservingPipeWriter(slabSize);
        var context = Create(Json, Xml, inputJson);
        context.Features.Set<IHttpResponseBodyFeature>(new ObservingResponseBodyFeature(observer));

        await new FhirDirectoryBridge().TranscodeAsync(context);

        context.Response.StatusCode.ShouldBe(200);
        observer.MaxObservedSizeHint.ShouldBe(0);
        observer.WrittenBytes.Length.ShouldBeGreaterThan(16 * 1024);

        XElement parsed = XElement.Parse(Encoding.UTF8.GetString(observer.WrittenBytes));
        XNamespace fhir = "http://hl7.org/fhir";
        parsed.Element(fhir + "description")!.Attribute("value")!.Value.ShouldBe(description);
    }

    private sealed class SlabObservingPipeWriter(int slabSize) : PipeWriter
    {
        private readonly System.Buffers.ArrayBufferWriter<byte> _output = new();
        private byte[] _current = [];

        public int MaxObservedSizeHint { get; private set; }
        public byte[] WrittenBytes => _output.WrittenSpan.ToArray();

        public override void Advance(int bytes)
        {
            _current.AsSpan(0, bytes).CopyTo(_output.GetSpan(bytes));
            _output.Advance(bytes);
        }

        public override Memory<byte> GetMemory(int sizeHint = 0)
        {
            MaxObservedSizeHint = Math.Max(MaxObservedSizeHint, sizeHint);
            _current = new byte[Math.Max(slabSize, sizeHint)];
            return _current;
        }

        public override Span<byte> GetSpan(int sizeHint = 0)
        {
            MaxObservedSizeHint = Math.Max(MaxObservedSizeHint, sizeHint);
            _current = new byte[Math.Max(slabSize, sizeHint)];
            return _current;
        }

        public override void CancelPendingFlush() { }
        public override void Complete(Exception? exception = null) { }

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default) =>
            new(new FlushResult(isCanceled: cancellationToken.IsCancellationRequested, isCompleted: false));
    }

    private sealed class ObservingResponseBodyFeature(PipeWriter writer) : IHttpResponseBodyFeature
    {
        public Stream Stream => Stream.Null;
        public PipeWriter Writer => writer;
        public void DisableBuffering() { }
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CompleteAsync() => Task.CompletedTask;
    }

    private static DefaultHttpContext Create(string source, string accept, string body)
    {
        var context = new DefaultHttpContext();
        context.Request.ContentType = source;
        context.Request.Headers.Accept = accept;
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Response.Body = new MemoryStream();
        return context;
    }
}
