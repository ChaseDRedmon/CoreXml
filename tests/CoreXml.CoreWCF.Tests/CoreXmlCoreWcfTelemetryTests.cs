#nullable enable
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using CoreWCF.Channels;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Tests;

[TestFixture]
[NonParallelizable]
public sealed class CoreXmlCoreWcfTelemetryTests
{
    [TestCase(11, "soap11")]
    [TestCase(12, "soap12")]
    public async Task SoapOperations_EmitMetricsAndActivities_WithPrivacySafeTags(int soap, string expectedSoapVersion)
    {
        var activities = new ConcurrentQueue<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => string.Equals(source.Name, CoreXmlCoreWcfTelemetry.ActivitySourceName, StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => activities.Enqueue(activity),
        };
        ActivitySource.AddActivityListener(activityListener);

        var opCounts = new ConcurrentQueue<Dictionary<string, string?>>();
        var durations = new ConcurrentQueue<(double Ms, Dictionary<string, string?> Tags)>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (string.Equals(instrument.Meter.Name, CoreXmlCoreWcfTelemetry.MeterName, StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            if (string.Equals(instrument.Name, "corexml.corewcf.operations", StringComparison.Ordinal))
            {
                opCounts.Enqueue(CaptureTags(tags));
            }
        });
        meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            if (string.Equals(instrument.Name, "corexml.corewcf.duration", StringComparison.Ordinal))
            {
                durations.Enqueue((value, CaptureTags(tags)));
            }
        });
        meterListener.Start();

        var service = new InputService();
        await using var host = SoapInputHost.Create(soap, service);
        await host.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };

            // 1. Valid request + reply
            using (HttpRequestMessage req = SoapInputHost.Request(soap, "Read", SoapInputHost.Valid))
            using (HttpResponseMessage resp = await client.SendAsync(req))
            {
                resp.IsSuccessStatusCode.ShouldBeTrue();
            }

            // 2. Malformed request body -> client fault recorded as deserialize_body failure
            string invalid = SoapInputHost.Valid.Replace("<count>2", "<count>2147483648", StringComparison.Ordinal);
            using (HttpRequestMessage badReq = SoapInputHost.Request(soap, "Read", invalid))
            using (HttpResponseMessage badResp = await client.SendAsync(badReq))
            {
                badResp.IsSuccessStatusCode.ShouldBeFalse();
            }
        }
        finally
        {
            await host.StopAsync();
        }

        var opList = opCounts.ToArray();
        opList.ShouldContain(t =>
            string.Equals(t["corexml.operation"], "deserialize_body", StringComparison.Ordinal) &&
            string.Equals(t["corexml.direction"], "request", StringComparison.Ordinal) &&
            string.Equals(t["corexml.soap_version"], expectedSoapVersion, StringComparison.Ordinal) &&
            string.Equals(t["corexml.outcome"], "success", StringComparison.Ordinal));
        opList.ShouldContain(t =>
            string.Equals(t["corexml.operation"], "serialize_body", StringComparison.Ordinal) &&
            string.Equals(t["corexml.direction"], "reply", StringComparison.Ordinal) &&
            string.Equals(t["corexml.soap_version"], expectedSoapVersion, StringComparison.Ordinal) &&
            string.Equals(t["corexml.outcome"], "success", StringComparison.Ordinal));
        opList.ShouldContain(t =>
            string.Equals(t["corexml.operation"], "deserialize_body", StringComparison.Ordinal) &&
            string.Equals(t["corexml.direction"], "request", StringComparison.Ordinal) &&
            string.Equals(t["corexml.soap_version"], expectedSoapVersion, StringComparison.Ordinal) &&
            string.Equals(t["corexml.outcome"], "failure", StringComparison.Ordinal) &&
            t.ContainsKey("corexml.failure_kind"));

        durations.Count.ShouldBe(opList.Length);
        durations.ShouldAllBe(d => d.Ms >= 0.0);
        activities.Count.ShouldBe(opList.Length);

        // Privacy check: SOAP action URI and payload text must never appear in any tag
        foreach (Activity act in activities)
        {
            foreach (KeyValuePair<string, string?> tag in act.Tags)
            {
                (tag.Value ?? string.Empty).ShouldNotContain("urn:");
                (tag.Value ?? string.Empty).ShouldNotContain("2147483648");
            }
        }
        foreach (Dictionary<string, string?> tags in opList)
        {
            foreach (string? val in tags.Values)
            {
                (val ?? string.Empty).ShouldNotContain("urn:");
                (val ?? string.Empty).ShouldNotContain("2147483648");
            }
        }
    }

    [Test]
    public void TelemetryHelpers_WhenUnobserved_AllocateZeroBytes()
    {
        CoreXmlCoreWcfTelemetry.IsMetricsEnabled.ShouldBeFalse();

        // Warm up JIT
        using (Activity? a = CoreXmlCoreWcfTelemetry.StartSerializeBody())
        {
            long ts = CoreXmlCoreWcfTelemetry.GetStartTimestamp(a);
            CoreXmlCoreWcfTelemetry.Record(a, ts, "serialize_body", isRequest: false, MessageVersion.Soap12WSAddressing10, "success");
        }
        using (Activity? a = CoreXmlCoreWcfTelemetry.StartDeserializeBody())
        {
            long ts = CoreXmlCoreWcfTelemetry.GetStartTimestamp(a);
            CoreXmlCoreWcfTelemetry.Record(a, ts, "deserialize_body", isRequest: true, MessageVersion.Soap11, "failure", "max_depth_exceeded");
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            Activity? serAct = CoreXmlCoreWcfTelemetry.StartSerializeBody();
            long serTs = CoreXmlCoreWcfTelemetry.GetStartTimestamp(serAct);
            CoreXmlCoreWcfTelemetry.Record(serAct, serTs, "serialize_body", isRequest: false, MessageVersion.Soap12WSAddressing10, "success");

            Activity? deserAct = CoreXmlCoreWcfTelemetry.StartDeserializeBody();
            long deserTs = CoreXmlCoreWcfTelemetry.GetStartTimestamp(deserAct);
            CoreXmlCoreWcfTelemetry.Record(deserAct, deserTs, "deserialize_body", isRequest: true, MessageVersion.Soap11, "failure", "dtd_prohibited");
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
}
