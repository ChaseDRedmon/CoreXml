using CoreXml.Media.Dash;
using Xunit;

namespace CoreXml.Media.Dash.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [Theory]
    [InlineData("+PT1S")]
    [InlineData("P1D1W")]
    [InlineData("P2W1D")]
    [InlineData("PT1M1H")]
    [InlineData("PT1S1M")]
    [InlineData("PT1S1H")]
    public void DashDuration_RejectsLeadingPlusAndOutOfOrderUnits(string value)
    {
        Assert.False(DashDuration.TryParse(value, out _));
    }

    [Fact]
    public void DashDuration_Int128MinValue_SafeFormatting_CheckedNegation_AndGcd()
    {
        DashDuration min = DashDuration.FromRational(Int128.MinValue, 1);
        string formatted = min.ToIso8601String();
        Assert.StartsWith("-P", formatted, StringComparison.Ordinal);

        Assert.Throws<OverflowException>(() => -min);
        Assert.Throws<OverflowException>(() => DashDuration.FromRational(Int128.MinValue, Int128.MinValue));
        Assert.Equal((Int128)3, DashDuration.FromRational(Int128.MinValue, 3).SecondsDenominator);
    }

    [Fact]
    public void DashMpdReader_RejectsNonStrictTimestampsNegativeDurationsAndBadAto()
    {
        foreach (string badTs in new[] { "2026-01-01", "2026-01-01 12:00:00Z", "2026-01-01T12:00:00z" })
        {
            string xml = $"<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" publishTime=\"{badTs}\"/>";
            Assert.Equal("DASH_INVALID_ATTR", Assert.Throws<DashException>(() => DashMpdReader.Read(xml)).ErrorCode);
        }

        const string negDur = "<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" mediaPresentationDuration=\"-PT10S\"/>";
        Assert.Equal("DASH_INVALID_DURATION", Assert.Throws<DashException>(() => DashMpdReader.Read(negDur)).ErrorCode);

        const string negPeriodDur = "<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\"><Period id=\"p1\" duration=\"-PT5S\"/></MPD>";
        Assert.Equal("DASH_INVALID_DURATION", Assert.Throws<DashException>(() => DashMpdReader.Read(negPeriodDur)).ErrorCode);

        const string commaAto = """
            <MPD xmlns="urn:mpeg:dash:schema:mpd:2011">
              <Period id="p1">
                <AdaptationSet id="1">
                  <SegmentTemplate timescale="1000" availabilityTimeOffset="1,000"/>
                </AdaptationSet>
              </Period>
            </MPD>
            """;
        Assert.Equal("DASH_INVALID_ATTR", Assert.Throws<DashException>(() => DashMpdReader.Read(commaAto)).ErrorCode);

        string negAto = commaAto.Replace("1,000", "-1.5", StringComparison.Ordinal);
        Assert.Equal("DASH_INVALID_ATTR", Assert.Throws<DashException>(() => DashMpdReader.Read(negAto)).ErrorCode);
    }

    [Fact]
    public void DashMpdPatcher_RejectsNegativeDurationAndNonStrictPublishTime()
    {
        const string mpdXml = "<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" type=\"dynamic\" publishTime=\"2026-01-01T00:00:00Z\"/>";
        DashMpd mpd = DashMpdReader.Read(mpdXml);

        byte[] badPatchDur = System.Text.Encoding.UTF8.GetBytes("""
            <Patch xmlns="urn:mpeg:dash:schema:mpd-patch:2020">
              <replace sel="/MPD/@mediaPresentationDuration">-PT1S</replace>
            </Patch>
            """);
        DashPatchDocument patch = DashMpdPatcher.ParsePatch(badPatchDur);
        Assert.Equal("DASH_INVALID_DURATION", Assert.Throws<DashException>(() => DashMpdPatcher.ApplyPatch(mpd, patch)).ErrorCode);
    }

    [Fact]
    public void SegmentTimelineExpander_WrapsOverflowAsDashException()
    {
        var entries = new List<DashSegmentTimelineEntry>
        {
            new(StartTime: long.MaxValue - 1, Duration: 10, RepeatCount: 1),
        };
        DashException ex = Assert.Throws<DashException>(() => SegmentTimelineExpander.Expand(entries, timescale: 1));
        Assert.Equal("DASH_TIMELINE_OVERFLOW", ex.ErrorCode);
    }

    [Theory]
    [InlineData(0L, 8L, "DASH_LIMIT_REPEAT_COUNT")]
    [InlineData(0L, 2L, "DASH_LIMIT_REPEAT_COUNT")]
    [InlineData(long.MinValue, 1L, "DASH_TIMELINE_OVERFLOW")]
    public void SegmentTimelineExpander_RejectsInt128MaxNegativeRepeatOverflow(long startTime, long duration, string expectedCode)
    {
        DashDuration maxPeriod = DashDuration.Parse("PT170141183460469231731687303715884105727S");
        var entries = new List<DashSegmentTimelineEntry>
        {
            new(StartTime: startTime, Duration: duration, RepeatCount: -1),
        };
        DashException ex = Assert.Throws<DashException>(() => SegmentTimelineExpander.Expand(entries, timescale: 1, periodDuration: maxPeriod));
        Assert.Equal(expectedCode, ex.ErrorCode);
    }
}
