using CoreXml.Media.Broadcast;
using Xunit;

namespace CoreXml.Media.Broadcast.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [Theory]
    [InlineData("2026-01-02")]
    [InlineData("2026-01-02T12:00:00z")]
    [InlineData("2026-01-02t12:00:00Z")]
    public void Broadcast_RejectsNonStrictTimestamps(string value)
    {
        Assert.Null(BxfCodec.Read($"<BxfMessage xmlns=\"http://smpte-ra.org/schemas/2021/2008/BXF\" dateTime=\"{value}\"/>").DateTime);
        Assert.Null(Scte224Codec.Read($"<Media xmlns=\"https://www.scte.org/schemas/224\" id=\"m\" lastUpdated=\"{value}\"/>").LastUpdated);
    }

    [Fact]
    public void Broadcast_AcceptsStrictIsoTimestamp()
    {
        DateTimeOffset expected = new(2026, 1, 2, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, BxfCodec.Read("<BxfMessage xmlns=\"http://smpte-ra.org/schemas/2021/2008/BXF\" dateTime=\"2026-01-02T12:00:00+02:00\"/>").DateTime);
    }
}
