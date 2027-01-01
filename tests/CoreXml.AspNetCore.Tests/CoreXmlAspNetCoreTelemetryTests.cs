using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.AspNetCore.Tests;

[TestFixture]
[NonParallelizable]
public sealed class CoreXmlAspNetCoreTelemetryTests
{
    public sealed class TelemetryDto
    {
        public string Name { get; set; } = string.Empty;
    }

    [Test]
    public async Task Formatters_EmitMetricsAndActivities_WithPrivacySafeTags()
    {
        var activities = new ConcurrentQueue<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => string.Equals(source.Name, CoreXmlAspNetCoreTelemetry.ActivitySourceName, StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => activities.Enqueue(activity),
        };
        ActivitySource.AddActivityListener(activityListener);

        var opCounts = new ConcurrentQueue<Dictionary<string, string?>>();
        var durations = new ConcurrentQueue<(double Ms, Dictionary<string, string?> Tags)>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (string.Equals(instrument.Meter.Name, CoreXmlAspNetCoreTelemetry.MeterName, StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            if (string.Equals(instrument.Name, "corexml.aspnetcore.operations", StringComparison.Ordinal))
            {
                opCounts.Enqueue(CaptureTags(tags));
            }
        });
        meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            if (string.Equals(instrument.Name, "corexml.aspnetcore.duration", StringComparison.Ordinal))
            {
                durations.Enqueue((value, CaptureTags(tags)));
            }
        });
        meterListener.Start();

        // 1. Write success
        var outputFormatter = new CoreXmlOutputFormatter();
        var responseBody = new MemoryStream();
        var writeHttp = new DefaultHttpContext();
        writeHttp.Request.Path = "/patients/secret-ssn-999-00-1234";
        writeHttp.Response.Body = responseBody;
        var writeCtx = new OutputFormatterWriteContext(writeHttp, (_, _) => new StringWriter(), typeof(TelemetryDto), new TelemetryDto { Name = "SENSITIVE_PHI_NAME" });
        await outputFormatter.WriteResponseBodyAsync(writeCtx, Encoding.UTF8);

        // 2. Read success
        var inputFormatter = new CoreXmlInputFormatter();
        byte[] validXml = Encoding.UTF8.GetBytes("<TelemetryDto><Name>SENSITIVE_PHI_NAME</Name></TelemetryDto>");
        InputFormatterResult okResult = await inputFormatter.ReadRequestBodyAsync(CreateInputContext(typeof(TelemetryDto), validXml), Encoding.UTF8);
        okResult.HasError.ShouldBeFalse();

        // 3. Read DTD quota failure
        byte[] dtdXml = Encoding.UTF8.GetBytes("<!DOCTYPE TelemetryDto><TelemetryDto><Name>SENSITIVE_PHI_NAME</Name></TelemetryDto>");
        InputFormatterResult failResult = await inputFormatter.ReadRequestBodyAsync(CreateInputContext(typeof(TelemetryDto), dtdXml), Encoding.UTF8);
        failResult.HasError.ShouldBeTrue();

        opCounts.Count.ShouldBe(3);
        durations.Count.ShouldBe(3);
        activities.Count.ShouldBe(3);

        var opList = opCounts.ToArray();
        opList.ShouldContain(t => string.Equals(t["corexml.operation"], "write", StringComparison.Ordinal) && string.Equals(t["corexml.outcome"], "success", StringComparison.Ordinal));
        opList.ShouldContain(t => string.Equals(t["corexml.operation"], "read", StringComparison.Ordinal) && string.Equals(t["corexml.outcome"], "success", StringComparison.Ordinal));
        opList.ShouldContain(t =>
            string.Equals(t["corexml.operation"], "read", StringComparison.Ordinal) &&
            string.Equals(t["corexml.outcome"], "failure", StringComparison.Ordinal) &&
            string.Equals(t["corexml.failure_kind"], "dtd_prohibited", StringComparison.Ordinal));

        durations.ShouldAllBe(d => d.Ms >= 0.0);

        // Privacy check: no URL path or PHI payload appears in any activity or metric tag
        foreach (Activity act in activities)
        {
            foreach (KeyValuePair<string, string?> tag in act.Tags)
            {
                (tag.Value ?? string.Empty).ShouldNotContain("SENSITIVE_PHI_NAME");
                (tag.Value ?? string.Empty).ShouldNotContain("secret-ssn");
            }
        }
        foreach (Dictionary<string, string?> tags in opList)
        {
            foreach (string? val in tags.Values)
            {
                (val ?? string.Empty).ShouldNotContain("SENSITIVE_PHI_NAME");
                (val ?? string.Empty).ShouldNotContain("secret-ssn");
            }
        }
    }

    [Test]
    public void TelemetryHelpers_WhenUnobserved_AllocateZeroBytes()
    {
        CoreXmlAspNetCoreTelemetry.IsMetricsEnabled.ShouldBeFalse();

        // Warm up JIT
        using (Activity? a = CoreXmlAspNetCoreTelemetry.StartRead())
        {
            long ts = CoreXmlAspNetCoreTelemetry.GetStartTimestamp(a);
            CoreXmlAspNetCoreTelemetry.Record(a, ts, "read", "success");
        }
        using (Activity? a = CoreXmlAspNetCoreTelemetry.StartWrite())
        {
            long ts = CoreXmlAspNetCoreTelemetry.GetStartTimestamp(a);
            CoreXmlAspNetCoreTelemetry.Record(a, ts, "write", "failure", "dtd_prohibited");
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            Activity? readAct = CoreXmlAspNetCoreTelemetry.StartRead();
            long readTs = CoreXmlAspNetCoreTelemetry.GetStartTimestamp(readAct);
            CoreXmlAspNetCoreTelemetry.Record(readAct, readTs, "read", "success");

            Activity? writeAct = CoreXmlAspNetCoreTelemetry.StartWrite();
            long writeTs = CoreXmlAspNetCoreTelemetry.GetStartTimestamp(writeAct);
            CoreXmlAspNetCoreTelemetry.Record(writeAct, writeTs, "write", "failure", "max_depth_exceeded");
        }
        long after = GC.GetAllocatedBytesForCurrentThread();

        (after - before).ShouldBe(0L);
    }

    private static Dictionary<string, string?> CaptureTags(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var dict = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> kv in tags)
        {
            dict[kv.Key] = kv.Value as string;
        }
        return dict;
    }

    private static InputFormatterContext CreateInputContext(Type modelType, byte[] bodyBytes)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/patients/secret-ssn-999-00-1234";
        httpContext.Request.ContentType = "application/xml";
        httpContext.Request.Body = new MemoryStream(bodyBytes);
        var provider = new EmptyModelMetadataProvider();
        ModelMetadata metadata = provider.GetMetadataForType(modelType);
        return new InputFormatterContext(
            httpContext,
            string.Empty,
            new ModelStateDictionary(),
            metadata,
            (s, e) => new StreamReader(s, e));
    }
}
