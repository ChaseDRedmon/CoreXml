using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Json.AspNetCore.Tests;

public sealed class FhirBridgeFailurePathTests
{
    private const string FhirXml = "application/fhir+xml";
    private const string FhirJson = "application/fhir+json";
    private const string SentinelPhi = "PHI-PATIENT-999-88-7777";

    [Test]
    public async Task PreFlushFault_LeavesResponseBodyAndContentTypeUntouched_WithoutCallingAbort()
    {
        var bridge = new FhirDirectoryBridge();

        // XML -> JSON: valid prefix emits tokens before trailing syntax fault.
        {
            string badXml = $"<Organization xmlns='http://hl7.org/fhir'><id value='{SentinelPhi}'/><name value='clinic'/><broken";
            var lifetime = new TrackingLifetimeFeature();
            DefaultHttpContext ctx = CreateContext(FhirXml, FhirJson, Encoding.UTF8.GetBytes(badXml), lifetime);

            InvalidDataException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(
                () => bridge.TranscodeAsync(ctx));

            ex.InnerException.ShouldBeNull();
            ex.Message.ShouldNotContain(SentinelPhi, Case.Insensitive);
            ((MemoryStream)ctx.Response.Body).Length.ShouldBe(0L);
            ctx.Response.ContentType.ShouldBeNull();
            ctx.Response.HasStarted.ShouldBeFalse();
            lifetime.AbortCalled.ShouldBeFalse();
        }

        // JSON -> XML: valid prefix + malformed JSON token later in payload.
        {
            string badJson = $"{{\"resourceType\":\"Organization\",\"id\":\"{SentinelPhi}\",\"name\":\"clinic\" INVALID}}";
            var lifetime = new TrackingLifetimeFeature();
            DefaultHttpContext ctx = CreateContext(FhirJson, FhirXml, Encoding.UTF8.GetBytes(badJson), lifetime);

            InvalidDataException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(
                () => bridge.TranscodeAsync(ctx));

            ex.InnerException.ShouldBeNull();
            ex.Message.ShouldNotContain(SentinelPhi, Case.Insensitive);
            ((MemoryStream)ctx.Response.Body).Length.ShouldBe(0L);
            ctx.Response.ContentType.ShouldBeNull();
            ctx.Response.HasStarted.ShouldBeFalse();
            lifetime.AbortCalled.ShouldBeFalse();
        }
    }

    [Test]
    public async Task Kestrel_PreFlushFault_ErrorMiddlewareReceivesCleanBodyWithoutPrependedFhirBytes()
    {
        var bridge = new FhirDirectoryBridge();
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");

        await using WebApplication app = builder.Build();
        app.MapPost("/fhir/transcode", async context =>
        {
            try
            {
                await bridge.TranscodeAsync(context);
            }
            catch (InvalidDataException) when (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync("CLEAN_400_ERROR");
            }
        });
        await app.StartAsync();

        string address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single();

        using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(15) };
        string badXml = $"<Organization xmlns='http://hl7.org/fhir'><id value='{SentinelPhi}'/><name value='clinic'/><broken";
        using var request = new HttpRequestMessage(HttpMethod.Post, "/fhir/transcode")
        {
            Content = new StringContent(badXml, Encoding.UTF8, FhirXml)
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(FhirJson));

        using HttpResponseMessage response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string body = await response.Content.ReadAsStringAsync();
        body.ShouldBe("CLEAN_400_ERROR");
        body.ShouldNotContain(SentinelPhi);

        await app.StopAsync();
    }

    [Test]
    public async Task PostCommitFault_CallsHttpContextAbort()
    {
        var bridge = new FhirDirectoryBridge(new XmlJsonTranscodeOptions { MaxBufferedBytes = 128 });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var reqPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 64, resumeWriterThreshold: 32, useSynchronizationContext: false));
        var respPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 64, resumeWriterThreshold: 32, useSynchronizationContext: false));
        var lifetime = new TrackingLifetimeFeature();

        var ctx = new DefaultHttpContext();
        ctx.Request.ContentType = FhirXml;
        ctx.Request.Headers.Accept = FhirJson;
        ctx.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
        ctx.Features.Set<IRequestBodyPipeFeature>(new PipeRequestBodyFeature(reqPipe.Reader));
        ctx.Features.Set<IHttpResponseBodyFeature>(new PipeResponseBodyFeature(respPipe.Writer));

        Task transcode = bridge.TranscodeAsync(ctx);

        // Chunk 1 commits valid streamed JSON to response pipe.
        await reqPipe.Writer.WriteAsync(
            "<Bundle xmlns='http://hl7.org/fhir'><type value='searchset'/><entry><resource><Organization><id value='o1'/></Organization></resource></entry>"u8.ToArray(),
            timeout.Token);

        ReadResult first = await respPipe.Reader.ReadAsync(timeout.Token);
        (first.Buffer.Length > 0).ShouldBeTrue();
        respPipe.Reader.AdvanceTo(first.Buffer.End);

        // Chunk 2 introduces malformed XML after response commit.
        await reqPipe.Writer.WriteAsync("<broken"u8.ToArray(), timeout.Token);
        await reqPipe.Writer.CompleteAsync();

        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => transcode.WaitAsync(timeout.Token));
        lifetime.AbortCalled.ShouldBeTrue();

        await reqPipe.Reader.CompleteAsync();
        await respPipe.Writer.CompleteAsync();
        await respPipe.Reader.CompleteAsync();
    }

    [Test]
    public async Task Cancellation_EmitsCanceledAuditStatus499_AndCallsAbortWhenCommitted()
    {
        var events = new List<FhirDirectoryAuditEvent>();
        var bridge = new FhirDirectoryBridge(new XmlJsonTranscodeOptions { MaxBufferedBytes = 128 }, events.Add);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var abortCts = new CancellationTokenSource();
        var reqPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 64, resumeWriterThreshold: 32, useSynchronizationContext: false));
        var respPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 64, resumeWriterThreshold: 32, useSynchronizationContext: false));
        var lifetime = new TrackingLifetimeFeature(abortCts.Token);

        var ctx = new DefaultHttpContext();
        ctx.Request.ContentType = FhirXml;
        ctx.Request.Headers.Accept = FhirJson;
        ctx.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
        ctx.Features.Set<IRequestBodyPipeFeature>(new PipeRequestBodyFeature(reqPipe.Reader));
        ctx.Features.Set<IHttpResponseBodyFeature>(new PipeResponseBodyFeature(respPipe.Writer));

        Task transcode = bridge.TranscodeAsync(ctx);

        await reqPipe.Writer.WriteAsync(
            "<Bundle xmlns='http://hl7.org/fhir'><type value='searchset'/><entry><resource><Organization><id value='o1'/></Organization></resource></entry>"u8.ToArray(),
            timeout.Token);

        ReadResult first = await respPipe.Reader.ReadAsync(timeout.Token);
        (first.Buffer.Length > 0).ShouldBeTrue();
        respPipe.Reader.AdvanceTo(first.Buffer.End);

        abortCts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => transcode.WaitAsync(timeout.Token));

        lifetime.AbortCalled.ShouldBeTrue();
        FhirDirectoryAuditEvent ev = events.ShouldHaveSingleItem();
        ev.Succeeded.ShouldBeFalse();
        ev.StatusCode.ShouldBe(499);
        ev.FailureCode.ShouldBe("FHIR_BRIDGE_CANCELED");

        await reqPipe.Writer.CompleteAsync();
        await reqPipe.Reader.CompleteAsync();
        await respPipe.Writer.CompleteAsync();
        await respPipe.Reader.CompleteAsync();
    }

    [Test]
    public async Task ThrowingAuditCallback_InsideFaultCatch_NeverMasksPrimaryException()
    {
        var bridge = new FhirDirectoryBridge(
            new XmlJsonTranscodeOptions(),
            auditCallback: _ => throw new InvalidOperationException("audit-sink-down"));

        // Malformed input fault must propagate InvalidDataException, not audit-sink-down.
        DefaultHttpContext badCtx = CreateContext(FhirXml, FhirJson, Encoding.UTF8.GetBytes("<Organization xmlns='http://hl7.org/fhir'><broken"), new TrackingLifetimeFeature());
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => bridge.TranscodeAsync(badCtx));

        // Mid-read cancellation must propagate OperationCanceledException, not audit-sink-down.
        using var cts = new CancellationTokenSource();
        var cancelReader = new CancelOnReadPipeReader(cts);
        var ctx = new DefaultHttpContext();
        ctx.Request.ContentType = FhirXml;
        ctx.Request.Headers.Accept = FhirJson;
        ctx.RequestAborted = cts.Token;
        ctx.Features.Set<IRequestBodyPipeFeature>(new PipeRequestBodyFeature(cancelReader));
        ctx.Response.Body = new MemoryStream();

        await Should.ThrowAsync<OperationCanceledException>(() => bridge.TranscodeAsync(ctx));
    }

    [Test]
    public async Task ThrowingAuditCallback_OnSuccessPath_DoesNotAbortCompletedResponseOrEmitSecondFailureEvent()
    {
        var seen = new List<FhirDirectoryAuditEvent>();
        var bridge = new FhirDirectoryBridge(
            new XmlJsonTranscodeOptions(),
            auditCallback: ev =>
            {
                seen.Add(ev);
                throw new InvalidOperationException("audit-sink-down");
            });

        var lifetime = new TrackingLifetimeFeature();
        DefaultHttpContext ctx = CreateContext(
            FhirXml,
            FhirJson,
            "<Location xmlns='http://hl7.org/fhir'><id value='loc-1'/></Location>"u8.ToArray(),
            lifetime);

        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => bridge.TranscodeAsync(ctx));

        lifetime.AbortCalled.ShouldBeFalse();
        FhirDirectoryAuditEvent ev = seen.ShouldHaveSingleItem();
        ev.Succeeded.ShouldBeTrue();
        ev.FailureCode.ShouldBeNull();
        Encoding.UTF8.GetString(((MemoryStream)ctx.Response.Body).ToArray()).ShouldContain("\"resourceType\":\"Location\"");
    }

    private static DefaultHttpContext CreateContext(string contentType, string accept, byte[] body, TrackingLifetimeFeature lifetime)
    {
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
        context.Request.ContentType = contentType;
        context.Request.Headers.Accept = accept;
        context.Request.Body = new MemoryStream(body);
        context.Response.Body = new MemoryStream();
        return context;
    }

    private sealed class TrackingLifetimeFeature(CancellationToken requestAborted = default) : IHttpRequestLifetimeFeature
    {
        public CancellationToken RequestAborted { get; set; } = requestAborted;
        internal bool AbortCalled { get; private set; }
        public void Abort() => AbortCalled = true;
    }

    private sealed class PipeRequestBodyFeature(PipeReader reader) : IRequestBodyPipeFeature
    {
        public PipeReader Reader => reader;
    }

    private sealed class PipeResponseBodyFeature(PipeWriter writer) : IHttpResponseBodyFeature
    {
        public Stream Stream => throw new NotSupportedException();
        public PipeWriter Writer => writer;
        public Task CompleteAsync() => writer.CompleteAsync().AsTask();
        public void DisableBuffering() { }
        public Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class CancelOnReadPipeReader(CancellationTokenSource cts) : PipeReader
    {
        public override void AdvanceTo(SequencePosition consumed) { }
        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined) { }
        public override void CancelPendingRead() { }
        public override void Complete(Exception? exception = null) { }
        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
        {
            cts.Cancel();
            return ValueTask.FromCanceled<ReadResult>(cts.Token);
        }
        public override bool TryRead(out ReadResult result)
        {
            result = default;
            return false;
        }
    }
}
