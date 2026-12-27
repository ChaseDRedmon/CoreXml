using CoreXml.Geospatial.Gpx;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Geospatial.Gpx.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [TestCase("2026-01-01")]
    [TestCase("2026-01-01 12:00:00Z")]
    [TestCase("2026-01-01T12:00:00z")]
    [TestCase("2026-01-01t12:00:00Z")]
    public void GpxReader_RejectsNonStrictTimestamps(string timeText)
    {
        string xml = $"""
            <gpx version="1.1" creator="test" xmlns="http://www.topografix.com/GPX/1/1">
              <metadata><time>{timeText}</time></metadata>
            </gpx>
            """;

        GpxException ex = ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(xml));
        ex.FailureKind.ShouldBe(GpxFailureKind.InvalidValue);
    }

    [Test]
    public void GpxReader_AcceptsStrictIsoTimestamp()
    {
        const string xml = """
            <gpx version="1.1" creator="test" xmlns="http://www.topografix.com/GPX/1/1">
              <metadata><time>2026-01-01T12:30:00+02:00</time></metadata>
            </gpx>
            """;

        GpxDocument doc = GpxReader.Read(xml);
        doc.Metadata!.Time.ShouldBe(new DateTimeOffset(2026, 1, 1, 10, 30, 0, TimeSpan.Zero));
    }
}
