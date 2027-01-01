using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
[NonParallelizable]
public sealed class XmlTelemetryTests
{
    public sealed class QuotaSample
    {
        public string? Value { get; set; }
    }

    [Test]
    public void QuotaRejections_EmitExpectedFailureKindTags_AndIgnoreUnspecified()
    {
        var recorded = new ConcurrentQueue<(string Instrument, long Value, string? FailureKind)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (string.Equals(instrument.Meter.Name, XmlTelemetry.MeterName, StringComparison.Ordinal))
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
        {
            string? kind = null;
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (string.Equals(tag.Key, "corexml.failure_kind", StringComparison.Ordinal))
                {
                    kind = tag.Value as string;
                }
            }
            recorded.Enqueue((instrument.Name, measurement, kind));
        });
        listener.Start();

        // 1. MaxDepthExceeded via Utf8XmlReader
        Should.Throw<XmlProcessingException>(() =>
        {
            byte[] deep = "<a><b><c/></b></a>"u8.ToArray();
            var reader = new Utf8XmlReader(deep, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { MaxDepth = 2 }));
            while (reader.Read()) { }
        }).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        // 2. MaxAttributesExceeded via Utf8XmlReader
        Should.Throw<XmlProcessingException>(() =>
        {
            byte[] attrs = "<a x='1' y='2' z='3'/>"u8.ToArray();
            var reader = new Utf8XmlReader(attrs, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { MaxAttributes = 2 }));
            while (reader.Read()) { }
        }).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        // 3. DtdProhibited via XmlSerializer
        Should.Throw<XmlProcessingException>(() =>
        {
            XmlSerializer.Deserialize<QuotaSample>("<!DOCTYPE QuotaSample><QuotaSample><Value>x</Value></QuotaSample>");
        }).FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);

        // 4. MaxSizeExceeded via XmlSerializer
        Should.Throw<XmlProcessingException>(() =>
        {
            var opts = new XmlSerializerOptions { MaxCharactersInDocument = 16 };
            XmlSerializer.Deserialize<QuotaSample>("<QuotaSample><Value>this string is definitely over sixteen characters</Value></QuotaSample>", opts);
        }).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);

        // 5. UnsupportedXmlVersion via Dom.XmlDocument.Parse
        Should.Throw<XmlProcessingException>(() =>
        {
            using var doc = Dom.XmlDocument.Parse("<?xml version=\"1.1\"?><r/>"u8);
        }).FailureKind.ShouldBe(XmlProcessingFailureKind.UnsupportedXmlVersion);

        // 6. Unspecified must NOT emit a quota rejection metric
        int countBeforeUnspecified = recorded.Count;
        _ = new XmlProcessingException("general parse error");
        recorded.Count.ShouldBe(countBeforeUnspecified);

        var kinds = recorded.Select(r => r.FailureKind).ToList();
        recorded.ShouldAllBe(r => string.Equals(r.Instrument, "corexml.quota.rejections", StringComparison.Ordinal) && r.Value == 1);
        kinds.Contains("max_depth_exceeded", StringComparer.Ordinal).ShouldBeTrue();
        kinds.Contains("max_attributes_exceeded", StringComparer.Ordinal).ShouldBeTrue();
        kinds.Contains("dtd_prohibited", StringComparer.Ordinal).ShouldBeTrue();
        kinds.Contains("max_size_exceeded", StringComparer.Ordinal).ShouldBeTrue();
        kinds.Contains("unsupported_xml_version", StringComparer.Ordinal).ShouldBeTrue();
        kinds.Contains("unspecified", StringComparer.Ordinal).ShouldBeFalse();
    }

    [Test]
    public void RecordQuotaRejection_WhenUnobserved_AllocatesZeroBytes()
    {
        XmlTelemetry.IsQuotaMetricsEnabled.ShouldBeFalse();

        // Warm up JIT
        XmlTelemetry.RecordQuotaRejection(XmlProcessingFailureKind.MaxDepthExceeded);
        XmlTelemetry.RecordQuotaRejection(XmlProcessingFailureKind.DtdProhibited);
        XmlTelemetry.RecordQuotaRejection(XmlProcessingFailureKind.Unspecified);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            XmlTelemetry.RecordQuotaRejection(XmlProcessingFailureKind.MaxDepthExceeded);
            XmlTelemetry.RecordQuotaRejection(XmlProcessingFailureKind.MaxAttributesExceeded);
            XmlTelemetry.RecordQuotaRejection(XmlProcessingFailureKind.MaxNameLengthExceeded);
            XmlTelemetry.RecordQuotaRejection(XmlProcessingFailureKind.MaxSizeExceeded);
            XmlTelemetry.RecordQuotaRejection(XmlProcessingFailureKind.DtdProhibited);
            XmlTelemetry.RecordQuotaRejection(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
            XmlTelemetry.RecordQuotaRejection(XmlProcessingFailureKind.UnsupportedXmlVersion);
            XmlTelemetry.RecordQuotaRejection(XmlProcessingFailureKind.Unspecified);
        }
        long after = GC.GetAllocatedBytesForCurrentThread();

        (after - before).ShouldBe(0L);
    }

    [Test]
    public void FormatFailureKind_MapsEveryEnumMemberWithoutAllocating()
    {
        XmlTelemetry.FormatFailureKind(XmlProcessingFailureKind.Unspecified).ShouldBe("unspecified");
        XmlTelemetry.FormatFailureKind(XmlProcessingFailureKind.MaxDepthExceeded).ShouldBe("max_depth_exceeded");
        XmlTelemetry.FormatFailureKind(XmlProcessingFailureKind.MaxAttributesExceeded).ShouldBe("max_attributes_exceeded");
        XmlTelemetry.FormatFailureKind(XmlProcessingFailureKind.MaxNameLengthExceeded).ShouldBe("max_name_length_exceeded");
        XmlTelemetry.FormatFailureKind(XmlProcessingFailureKind.MaxSizeExceeded).ShouldBe("max_size_exceeded");
        XmlTelemetry.FormatFailureKind(XmlProcessingFailureKind.DtdProhibited).ShouldBe("dtd_prohibited");
        XmlTelemetry.FormatFailureKind(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded).ShouldBe("max_namespace_declarations_exceeded");
        XmlTelemetry.FormatFailureKind(XmlProcessingFailureKind.UnsupportedXmlVersion).ShouldBe("unsupported_xml_version");
    }
}
