using CoreXml.Media.Dash;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Media.Dash.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [TestCase("+PT1S")]
    [TestCase("P1D1W")]
    [TestCase("P2W1D")]
    [TestCase("PT1M1H")]
    [TestCase("PT1S1M")]
    [TestCase("PT1S1H")]
    public void DashDuration_RejectsLeadingPlusAndOutOfOrderUnits(string value)
    {
        DashDuration.TryParse(value, out _).ShouldBeFalse();
    }

    [Test]
    public void DashDuration_Int128MinValue_SafeFormatting_CheckedNegation_AndGcd()
    {
        DashDuration min = DashDuration.FromRational(Int128.MinValue, 1);
        string formatted = min.ToIso8601String();
        formatted.ShouldStartWith("-P",Shouldly.Case.Sensitive);

        ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => _=-min);
        ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => DashDuration.FromRational(Int128.MinValue, Int128.MinValue));
        DashDuration.FromRational(Int128.MinValue, 3).SecondsDenominator.ShouldBe((Int128)3);
    }

    [Test]
    public void DashMpdReader_RejectsNonStrictTimestampsNegativeDurationsAndBadAto()
    {
        foreach (string badTs in new[] { "2026-01-01", "2026-01-01 12:00:00Z", "2026-01-01T12:00:00z" })
        {
            string xml = $"<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" publishTime=\"{badTs}\"/>";
            ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashMpdReader.Read(xml)).ErrorCode.ShouldBe("DASH_INVALID_ATTR");
        }

        const string negDur = "<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" mediaPresentationDuration=\"-PT10S\"/>";
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashMpdReader.Read(negDur)).ErrorCode.ShouldBe("DASH_INVALID_DURATION");

        const string negPeriodDur = "<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\"><Period id=\"p1\" duration=\"-PT5S\"/></MPD>";
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashMpdReader.Read(negPeriodDur)).ErrorCode.ShouldBe("DASH_INVALID_DURATION");

        const string commaAto = """
            <MPD xmlns="urn:mpeg:dash:schema:mpd:2011">
              <Period id="p1">
                <AdaptationSet id="1">
                  <SegmentTemplate timescale="1000" availabilityTimeOffset="1,000"/>
                </AdaptationSet>
              </Period>
            </MPD>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashMpdReader.Read(commaAto)).ErrorCode.ShouldBe("DASH_INVALID_ATTR");

        string negAto = commaAto.Replace("1,000", "-1.5", StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashMpdReader.Read(negAto)).ErrorCode.ShouldBe("DASH_INVALID_ATTR");
    }

    [Test]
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
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashMpdPatcher.ApplyPatch(mpd, patch)).ErrorCode.ShouldBe("DASH_INVALID_DURATION");
    }

    [Test]
    public void SegmentTimelineExpander_WrapsOverflowAsDashException()
    {
        var entries = new List<DashSegmentTimelineEntry>
        {
            new(StartTime: long.MaxValue - 1, Duration: 10, RepeatCount: 1),
        };
        DashException ex = ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => SegmentTimelineExpander.Expand(entries, timescale: 1));
        ex.ErrorCode.ShouldBe("DASH_TIMELINE_OVERFLOW");
    }
    [TestCase(0L,8L,"DASH_LIMIT_REPEAT_COUNT")]
    [TestCase(0L,2L,"DASH_LIMIT_REPEAT_COUNT")]
    [TestCase(long.MinValue,1L,"DASH_TIMELINE_OVERFLOW")]
    public void SegmentTimelineExpander_RejectsInt128MaxNegativeRepeatOverflow(long startTime, long duration, string expectedCode)
    {
        DashDuration maxPeriod = DashDuration.Parse("PT170141183460469231731687303715884105727S");
        var entries = new List<DashSegmentTimelineEntry>
        {
            new(StartTime: startTime, Duration: duration, RepeatCount: -1),
        };
        DashException ex = ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => SegmentTimelineExpander.Expand(entries, timescale: 1, periodDuration: maxPeriod));
        ex.ErrorCode.ShouldBe(expectedCode);
    }
}
