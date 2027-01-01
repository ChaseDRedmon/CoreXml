using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.AspNetCore.Tests;

public sealed class AspNetCoreFailurePathTests
{
    private const string ProblemType = "application/problem+xml";
    private const string SentinelPhi = "PHI-SSN-999-88-7777";

    [TestCase(true)]
    [TestCase(false)]
    public async Task ProblemXml_InvalidStatusExtensionsAndNullValidationEntries_WriteZeroBytesToResponseBody(bool utf16)
    {
        var formatter = new CoreXmlOutputFormatter();
        Encoding encoding = utf16 ? Encoding.BigEndianUnicode : Encoding.UTF8;

        // 1. Out-of-range status (after Title/Type would already have been written on unbuffered stream).
        await AssertZeroBytesWrittenAsync<InvalidOperationException>(formatter, encoding, new ProblemDetails
        {
            Type = "https://example.org/err",
            Title = "Header written before status",
            Status = 999
        });

        // 2. Shadowed extension key.
        var shadowed = new ProblemDetails { Title = "Already valid", Status = 400 };
        shadowed.Extensions["title"] = "shadow";
        await AssertZeroBytesWrittenAsync<NotSupportedException>(formatter, encoding, shadowed);

        // 3. Invalid NCName extension key.
        var badKey = new ProblemDetails { Title = "Already valid", Status = 400 };
        badKey.Extensions["not valid"] = "x";
        await AssertZeroBytesWrittenAsync<NotSupportedException>(formatter, encoding, badKey);

        // 4. Non-finite double.
        var nonFinite = new ProblemDetails { Title = "Already valid", Status = 400 };
        nonFinite.Extensions["ratio"] = double.NaN;
        await AssertZeroBytesWrittenAsync<NotSupportedException>(formatter, encoding, nonFinite);

        // 5. Cyclic extension exceeding depth limit.
        var cyclic = new ProblemDetails { Title = "Already valid", Status = 400 };
        var loop = new List<object>();
        loop.Add(loop);
        cyclic.Extensions["cycle"] = loop;
        await AssertZeroBytesWrittenAsync<XmlProcessingException>(formatter, encoding, cyclic);

        // 6. Null validation error array.
        var nullArray = new HttpValidationProblemDetails(new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["field"] = null!
        }) { Title = "Validation", Status = 400 };
        await AssertZeroBytesWrittenAsync<InvalidOperationException>(formatter, encoding, nullArray);

        // 7. Null validation error message.
        var nullMsg = new HttpValidationProblemDetails(new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["field"] = ["ok", null!]
        }) { Title = "Validation", Status = 400 };
        await AssertZeroBytesWrittenAsync<InvalidOperationException>(formatter, encoding, nullMsg);
    }

    [Test]
    public async Task OutputFormatter_NonUtf8_SmallFaultStagedWithZeroBytes_LargePostSpillFaultCallsAbort()
    {
        var formatter = new CoreXmlOutputFormatter();

        // Small model (< 64 KiB) whose second property throws: ZERO bytes (not even UTF-16 BOM!) reach Response.Body and Abort is not called.
        {
            using var body = new MemoryStream();
            var lifetime = new TrackingLifetimeFeature();
            var http = new DefaultHttpContext();
            http.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
            http.Response.Body = body;

            var model = new ThrowingModel { Prefix = "short-prefix", ShouldThrow = true };
            var ctx = new OutputFormatterWriteContext(http, (_, _) => throw new InvalidOperationException(), typeof(ThrowingModel), model);

            var ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<System.Reflection.TargetInvocationException>(
                () => formatter.WriteResponseBodyAsync(ctx, Encoding.Unicode));
            ex.InnerException.ShouldBeOfType<InvalidOperationException>();

            body.Length.ShouldBe(0L);
            lifetime.AbortCalled.ShouldBeFalse();
        }

        // Large model (> 64 KiB UTF-16, spills StagingResponseStream) whose second property throws: Abort IS called.
        {
            using var body = new MemoryStream();
            var lifetime = new TrackingLifetimeFeature();
            var http = new DefaultHttpContext();
            http.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
            http.Response.Body = body;

            var model = new ThrowingModel { Prefix = new string('A', 40_000), ShouldThrow = true };
            var ctx = new OutputFormatterWriteContext(http, (_, _) => throw new InvalidOperationException(), typeof(ThrowingModel), model);

            var ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<System.Reflection.TargetInvocationException>(
                () => formatter.WriteResponseBodyAsync(ctx, Encoding.Unicode));
            ex.InnerException.ShouldBeOfType<InvalidOperationException>();

            (body.Length > 0).ShouldBeTrue();
            lifetime.AbortCalled.ShouldBeTrue();
        }
    }

    [Test]
    public async Task OutputFormatter_Utf8_PostStartFault_CallsAbort()
    {
        var formatter = new CoreXmlOutputFormatter();
        var lifetime = new TrackingLifetimeFeature();
        var http = new DefaultHttpContext();
        http.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
        http.Features.Set<IHttpResponseFeature>(new StartedResponseFeature(new MemoryStream()));

        var model = new ThrowingModel { Prefix = "ok", ShouldThrow = true };
        var ctx = new OutputFormatterWriteContext(http, (_, _) => throw new InvalidOperationException(), typeof(ThrowingModel), model);

        var ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<System.Reflection.TargetInvocationException>(
            () => formatter.WriteResponseBodyAsync(ctx, Encoding.UTF8));
        ex.InnerException.ShouldBeOfType<InvalidOperationException>();

        lifetime.AbortCalled.ShouldBeTrue();
    }

    [Test]
    public async Task InputFormatter_CatchesInvalidDataException_ReturnsScrubbedFailureByDefaultAndDetailedOnOptIn()
    {
        // Default (scrubbed): InvalidDataException from body stream maps to ModelState failure without leaking PHI.
        {
            var formatter = new CoreXmlInputFormatter();
            var ctx = CreateInputContext(typeof(string), new ThrowingInvalidDataStream($"Corrupt frame containing {SentinelPhi}"));
            InputFormatterResult result = await formatter.ReadRequestBodyAsync(ctx, Encoding.UTF8);

            result.HasError.ShouldBeTrue();
            result.IsModelSet.ShouldBeFalse();
            ModelError err = ctx.ModelState[string.Empty]!.Errors.ShouldHaveSingleItem();
            err.Exception.ShouldBeNull();
            err.ErrorMessage.ShouldBe("The XML request body could not be parsed or deserialized.");
            err.ErrorMessage.ShouldNotContain(SentinelPhi);
        }

        // Detailed opt-in: InvalidDataException still maps to ModelState failure (HTTP 400) rather than unhandled HTTP 500.
        {
            var formatter = new CoreXmlInputFormatter(new CoreXmlOptions { IncludeDetailedErrorMessages = true });
            var ctx = CreateInputContext(typeof(string), new ThrowingInvalidDataStream("Invalid compressed frame"));
            InputFormatterResult result = await formatter.ReadRequestBodyAsync(ctx, Encoding.UTF8);

            result.HasError.ShouldBeTrue();
            result.IsModelSet.ShouldBeFalse();
            ModelError err = ctx.ModelState[string.Empty]!.Errors.ShouldHaveSingleItem();
            err.Exception.ShouldBeOfType<InvalidDataException>();
        }
    }

    private static async Task AssertZeroBytesWrittenAsync<TException>(
        CoreXmlOutputFormatter formatter,
        Encoding encoding,
        ProblemDetails problem)
        where TException : Exception
    {
        using var body = new MemoryStream();
        var lifetime = new TrackingLifetimeFeature();
        var http = new DefaultHttpContext();
        http.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
        http.Response.Body = body;

        var ctx = new OutputFormatterWriteContext(http, (_, _) => throw new InvalidOperationException(), typeof(ProblemDetails), problem)
        {
            ContentType = ProblemType
        };

        await ShouldlyTestExtensions.ShouldThrowExactAsync<TException>(
            () => formatter.WriteResponseBodyAsync(ctx, encoding));

        body.Length.ShouldBe(0L);
        body.CanWrite.ShouldBeTrue();
        lifetime.AbortCalled.ShouldBeFalse();
    }

    private static InputFormatterContext CreateInputContext(Type modelType, Stream body)
    {
        var http = new DefaultHttpContext();
        http.Request.ContentType = "application/xml";
        http.Request.Body = body;
        var provider = new EmptyModelMetadataProvider();
        return new InputFormatterContext(
            http,
            string.Empty,
            new ModelStateDictionary(),
            provider.GetMetadataForType(modelType),
            (s, e) => new StreamReader(s, e));
    }

    public sealed class ThrowingModel
    {
        public string Prefix { get; set; } = string.Empty;
        public bool ShouldThrow { get; set; }
        public string Explode => ShouldThrow ? throw new InvalidOperationException("getter-failed") : "ok";
    }

    private sealed class TrackingLifetimeFeature : IHttpRequestLifetimeFeature
    {
        public CancellationToken RequestAborted { get; set; }
        internal bool AbortCalled { get; private set; }
        public void Abort() => AbortCalled = true;
    }

    private sealed class StartedResponseFeature(Stream body) : IHttpResponseFeature
    {
        public int StatusCode { get; set; } = StatusCodes.Status200OK;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = body;
        public bool HasStarted => true;
        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
    }

    private sealed class ThrowingInvalidDataStream(string message) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidDataException(message);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new InvalidDataException(message);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            throw new InvalidDataException(message);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
