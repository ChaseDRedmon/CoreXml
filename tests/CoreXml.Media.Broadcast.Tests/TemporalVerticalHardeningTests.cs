using CoreXml.Media.Broadcast;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Media.Broadcast.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [TestCase("2026-01-02")]
    [TestCase("2026-01-02T12:00:00z")]
    [TestCase("2026-01-02t12:00:00Z")]
    public void Broadcast_RejectsNonStrictTimestamps(string value)
    {
        BxfCodec.Read($"<BxfMessage xmlns=\"http://smpte-ra.org/schemas/2021/2008/BXF\" dateTime=\"{value}\"/>").DateTime.ShouldBeNull();
        Scte224Codec.Read($"<Media xmlns=\"https://www.scte.org/schemas/224\" id=\"m\" lastUpdated=\"{value}\"/>").LastUpdated.ShouldBeNull();
    }

    [Test]
    public void Broadcast_AcceptsStrictIsoTimestamp()
    {
        DateTimeOffset expected = new(2026, 1, 2, 10, 0, 0, TimeSpan.Zero);
        BxfCodec.Read("<BxfMessage xmlns=\"http://smpte-ra.org/schemas/2021/2008/BXF\" dateTime=\"2026-01-02T12:00:00+02:00\"/>").DateTime.ShouldBe(expected);
    }
}
