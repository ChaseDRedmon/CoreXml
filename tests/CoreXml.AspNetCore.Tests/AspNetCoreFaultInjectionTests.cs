using System.Text;
using CoreXml.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.AspNetCore.Tests;

[TestFixture]
public sealed class AspNetCoreFaultInjectionTests
{
    public sealed class FaultPatientDto
    {
        public string? Name { get; set; }
        public string? Note { get; set; }
    }

    [Test]
    public async Task InputFormatter_MidStreamIoFaultAndCancellation_UnwindCleanlyWithoutLeakingModel()
    {
        var formatter = new CoreXmlInputFormatter();
        byte[] xml = Encoding.UTF8.GetBytes(
            "<FaultPatientDto><Name>SECRET_PHI_ALICE</Name><Note>" + new string('X', 512) + "</Note></FaultPatientDto>");

        // 1. Mid-stream IOException
        await using (var failStream = new FaultingStream(readData: xml, maxBytesPerRead: 24, failOnReadCall: 3))
        {
            var http = new DefaultHttpContext();
            http.Request.Body = failStream;
            http.Request.ContentType = "application/xml";

            var metadata = new EmptyModelMetadataProvider().GetMetadataForType(typeof(FaultPatientDto));
            var ctx = new InputFormatterContext(
                http,
                modelName: string.Empty,
                new ModelStateDictionary(),
                metadata,
                (_, _) => throw new InvalidOperationException("TextReader fallback should not be used."));

            await Should.ThrowAsync<IOException>(() => formatter.ReadRequestBodyAsync(ctx, Encoding.UTF8));
        }

        // 2. Mid-stream CancellationToken cancellation
        using var cts = new CancellationTokenSource();
        await using (var cancelStream = new FaultingStream(readData: xml, maxBytesPerRead: 24, cancelOnReadCts: cts, cancelAfterReadCall: 2))
        {
            var http = new DefaultHttpContext();
            http.Request.Body = cancelStream;
            http.Request.ContentType = "application/xml";
            http.RequestAborted = cts.Token;

            var metadata = new EmptyModelMetadataProvider().GetMetadataForType(typeof(FaultPatientDto));
            var ctx = new InputFormatterContext(
                http,
                modelName: string.Empty,
                new ModelStateDictionary(),
                metadata,
                (_, _) => throw new InvalidOperationException("TextReader fallback should not be used."));

            await Should.ThrowAsync<OperationCanceledException>(() => formatter.ReadRequestBodyAsync(ctx, Encoding.UTF8));
        }
    }

    [Test]
    public async Task OutputFormatter_FaultingResponseStreamAndCancellation_PropagateFaultAndPreserveAtomicity()
    {
        var formatter = new CoreXmlOutputFormatter();
        var model = new FaultPatientDto
        {
            Name = "SECRET_PHI_BOB",
            Note = new string('N', 4096),
        };

        // 1. Mid-write IOException on response body stream before response has started leaves zero partial bytes written.
        await using (var failBody = new FaultingStream(failAfterWriteBytes: 64))
        {
            var lifetime = new TrackingLifetimeFeature();
            var http = new DefaultHttpContext();
            http.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
            http.Response.Body = failBody;

            var ctx = new OutputFormatterWriteContext(
                http,
                (_, _) => throw new InvalidOperationException(),
                typeof(FaultPatientDto),
                model);

            await Should.ThrowAsync<IOException>(() => formatter.WriteResponseBodyAsync(ctx, Encoding.UTF8));
            failBody.BytesWritten.ShouldBe(0);
        }

        // 2. Mid-write IOException after response has started triggers RequestLifetime.Abort().
        await using (var startedBody = new FaultingStream(failAfterWriteBytes: 64))
        {
            var lifetime = new TrackingLifetimeFeature();
            var http = new DefaultHttpContext();
            http.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
            http.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());
            http.Response.Body = startedBody;

            var ctx = new OutputFormatterWriteContext(
                http,
                (_, _) => throw new InvalidOperationException(),
                typeof(FaultPatientDto),
                model);

            await Should.ThrowAsync<IOException>(() => formatter.WriteResponseBodyAsync(ctx, Encoding.UTF8));
            lifetime.AbortCalled.ShouldBeTrue();
        }

        // 3. Pre-canceled RequestAborted writes zero bytes for ProblemDetails
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await using (var body = new FaultingStream())
        {
            var http = new DefaultHttpContext();
            http.RequestAborted = cts.Token;
            http.Response.Body = body;

            var problem = new ProblemDetails { Title = "Bad Request", Status = 400 };
            var ctx = new OutputFormatterWriteContext(
                http,
                (_, _) => throw new InvalidOperationException(),
                typeof(ProblemDetails),
                problem);

            await Should.ThrowAsync<OperationCanceledException>(() => formatter.WriteResponseBodyAsync(ctx, Encoding.UTF8));
            body.BytesWritten.ShouldBe(0);
        }
    }

    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }

    private sealed class TrackingLifetimeFeature : IHttpRequestLifetimeFeature
    {
        public CancellationToken RequestAborted { get; set; }
        public bool AbortCalled { get; private set; }
        public void Abort() => AbortCalled = true;
    }
}
