using System.Diagnostics.Metrics;
using System.Text;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Json.AspNetCore.Tests;

[NonParallelizable]
public sealed class FhirDirectoryAuditTests
{
    private const string SentinelPhi = "PHI-PATIENT-999-88-7777";

    [Test]
    public async Task Bridge_EmitsPrivacySafeAuditAndTelemetry_AcrossSuccessRejectionsAndErrors()
    {
        var events = new List<FhirDirectoryAuditEvent>();
        long requestMetricCount = 0;
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (inst, listener) =>
        {
            if (string.Equals(inst.Meter.Name, FhirDirectoryTelemetry.MeterName, StringComparison.Ordinal) &&
                string.Equals(inst.Name, "corexml.fhir_bridge.requests", StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(inst);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((_, val, _, _) => Interlocked.Add(ref requestMetricCount, val));
        meterListener.Start();

        var bridge = new FhirDirectoryBridge(new() { MaxDocumentBytes = 256 }, events.Add);

        string resourceXml = $"<Location xmlns='http://hl7.org/fhir'><id value='{SentinelPhi}'/></Location>";
        DefaultHttpContext okCtx = CreateContext("/fhir/convert", "application/fhir+xml", "application/fhir+json", resourceXml);
        await bridge.TranscodeAsync(okCtx);
        okCtx.Response.StatusCode.ShouldBe(200);

        DefaultHttpContext rej415 = CreateContext("/fhir/convert", "application/xml", "application/fhir+json", resourceXml);
        await bridge.TranscodeAsync(rej415);
        rej415.Response.StatusCode.ShouldBe(415);

        DefaultHttpContext badCtx = CreateContext("/fhir/convert", "application/fhir+xml", "application/fhir+json", "<broken");
        await Should.ThrowAsync<Exception>(() => bridge.TranscodeAsync(badCtx));

        events.Count.ShouldBe(3);
        events[0].Succeeded.ShouldBeTrue();
        events[0].Direction.ShouldBe("xml-to-json");
        events[0].StatusCode.ShouldBe(200);
        events[0].EndpointPath.ShouldBe("/fhir/convert");
        events[0].TraceId.ShouldBe("fhir-trace-1");

        events[1].Succeeded.ShouldBeFalse();
        events[1].Direction.ShouldBe("rejected");
        events[1].StatusCode.ShouldBe(415);
        events[1].FailureCode.ShouldBe("FHIR_BRIDGE_UNSUPPORTED_MEDIA_TYPE");

        events[2].Succeeded.ShouldBeFalse();
        events[2].Direction.ShouldBe("xml-to-json");
        events[2].FailureCode.ShouldBe("FHIR_BRIDGE_TRANSCODE_FAILED");

        foreach (FhirDirectoryAuditEvent ev in events)
        {
            ev.EndpointPath.ShouldNotContain(SentinelPhi);
            (ev.FailureCode ?? string.Empty).ShouldNotContain(SentinelPhi);
        }

        Interlocked.Read(ref requestMetricCount).ShouldBeGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task Bridge_WithoutCallbackOrListeners_TranscodesXmlAndJsonWithConstantContentTypes()
    {
        var bridge = new FhirDirectoryBridge(new() { MaxDocumentBytes = 2048 });

        string resourceXml = "<Location xmlns='http://hl7.org/fhir'><id value='loc-1'/></Location>";
        DefaultHttpContext xmlToJson = CreateContext("/fhir/convert", "application/fhir+xml", "application/fhir+json", resourceXml);
        await bridge.TranscodeAsync(xmlToJson);
        xmlToJson.Response.StatusCode.ShouldBe(200);
        xmlToJson.Response.ContentType.ShouldBe("application/fhir+json; charset=utf-8; fhirVersion=4.0");
        xmlToJson.Response.Body.Position = 0;
        string jsonText = await new StreamReader(xmlToJson.Response.Body).ReadToEndAsync();
        jsonText.ShouldContain("\"resourceType\":\"Location\"");

        DefaultHttpContext jsonToXml = CreateContext("/fhir/convert", "application/fhir+json", "application/fhir+xml", jsonText);
        await bridge.TranscodeAsync(jsonToXml);
        jsonToXml.Response.StatusCode.ShouldBe(200);
        jsonToXml.Response.ContentType.ShouldBe("application/fhir+xml; charset=utf-8; fhirVersion=4.0");
    }

    private static DefaultHttpContext CreateContext(string path, string contentType, string accept, string body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        var ctx = new DefaultHttpContext();
        ctx.Request.Path = path;
        ctx.Request.QueryString = new QueryString($"?patient={SentinelPhi}");
        ctx.Request.ContentType = contentType;
        ctx.Request.Headers.Accept = accept;
        ctx.Request.Body = new MemoryStream(bytes);
        ctx.Request.ContentLength = bytes.Length;
        ctx.Response.Body = new MemoryStream();
        ctx.TraceIdentifier = "fhir-trace-1";
        return ctx;
    }
}
