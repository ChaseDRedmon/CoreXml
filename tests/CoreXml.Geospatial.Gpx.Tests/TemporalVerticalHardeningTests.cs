using CoreXml.Geospatial.Gpx;
using Xunit;

namespace CoreXml.Geospatial.Gpx.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [Theory]
    [InlineData("2026-01-01")]
    [InlineData("2026-01-01 12:00:00Z")]
    [InlineData("2026-01-01T12:00:00z")]
    [InlineData("2026-01-01t12:00:00Z")]
    public void GpxReader_RejectsNonStrictTimestamps(string timeText)
    {
        string xml = $"""
            <gpx version="1.1" creator="test" xmlns="http://www.topografix.com/GPX/1/1">
              <metadata><time>{timeText}</time></metadata>
            </gpx>
            """;

        GpxException ex = Assert.Throws<GpxException>(() => GpxReader.Read(xml));
        Assert.Equal(GpxFailureKind.InvalidValue, ex.FailureKind);
    }

    [Fact]
    public void GpxReader_AcceptsStrictIsoTimestamp()
    {
        const string xml = """
            <gpx version="1.1" creator="test" xmlns="http://www.topografix.com/GPX/1/1">
              <metadata><time>2026-01-01T12:30:00+02:00</time></metadata>
            </gpx>
            """;

        GpxDocument doc = GpxReader.Read(xml);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 10, 30, 0, TimeSpan.Zero), doc.Metadata!.Time);
    }
}
