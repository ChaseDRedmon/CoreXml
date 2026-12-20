using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Xml.Linking;
using System.Text.Xml.Media.Dash;
using Xunit;

namespace SystemTextXml.Media.Dash.Tests;

public sealed class DashTests
{
    [Fact]
    public void DashDuration_PreservesSub100nsPrecision_AndExactMath()
    {
        DashDuration ns1 = DashDuration.Parse("PT1.000000001S");
        Assert.True(ns1.TryToExactNanoseconds(out Int128 nanos));
        Assert.Equal((Int128)1_000_000_001, nanos);
        Assert.Equal("PT1.000000001S", ns1.ToIso8601String());

        DashDuration ps = DashDuration.Parse("PT0.000000000001S");
        Assert.Equal(DashDuration.FromPicoseconds(1), ps);
        Assert.Equal("PT0.000000000001S", ps.ToIso8601String());
        Assert.Equal(TimeSpan.Zero, ps.ToTimeSpanTruncated());

        DashDuration sum = ns1 + DashDuration.Parse("PT0.999999999S");
        Assert.Equal(DashDuration.FromSeconds(2), sum);
        Assert.Equal("PT2S", sum.ToIso8601String());

        Assert.Throws<DashException>(() => DashDuration.Parse("P1Y2M"));
    }

    [Fact]
    public void DashMpd_ReaderWriter_RoundTripsDynamicLlDash()
    {
        const string xml = """
            <MPD xmlns="urn:mpeg:dash:schema:mpd:2011"
                 type="dynamic"
                 profiles="urn:mpeg:dash:profile:isoff-live:2011"
                 minimumUpdatePeriod="PT1S"
                 minBufferTime="PT1.500000001S"
                 publishTime="2026-01-01T00:00:10Z">
              <BaseURL>https://cdn.example.invalid/live/</BaseURL>
              <Period id="p1" start="PT0S" duration="PT60S">
                <AdaptationSet id="1" mimeType="video/mp4" contentType="video" segmentAlignment="true">
                  <SegmentTemplate timescale="90000" startNumber="10" availabilityTimeOffset="1.5" availabilityTimeComplete="false" media="seg-$Number$.m4s" initialization="init.mp4">
                    <SegmentTimeline>
                      <S t="0" d="180000" r="2"/>
                      <S d="90000"/>
                    </SegmentTimeline>
                  </SegmentTemplate>
                  <Representation id="v1" bandwidth="2500000" width="1920" height="1080" codecs="avc1.640028"/>
                </AdaptationSet>
              </Period>
            </MPD>
            """;

        DashMpd mpd = DashMpdReader.Read(xml);
        Assert.Equal("dynamic", mpd.Type);
        Assert.Equal(DashDuration.Parse("PT1.500000001S"), mpd.MinBufferTime);
        Assert.Single(mpd.Periods);
        DashSegmentTemplate st = mpd.Periods[0].AdaptationSets[0].SegmentTemplate!;
        Assert.Equal(1.5m, st.AvailabilityTimeOffset);
        Assert.False(st.AvailabilityTimeComplete);
        Assert.Equal(2, st.SegmentTimeline.Count);

        byte[] written = DashMpdWriter.WriteToUtf8Bytes(mpd);
        DashMpd back = DashMpdReader.Read(written);
        Assert.Equal(mpd.MinBufferTime, back.MinBufferTime);
        Assert.Equal(2, back.Periods[0].AdaptationSets[0].SegmentTemplate!.SegmentTimeline.Count);
        Assert.Equal(2500000, back.Periods[0].AdaptationSets[0].Representations[0].Bandwidth);
    }

    [Fact]
    public void SegmentTimelineExpander_CapsHugeAndNegativeRepeats()
    {
        var normal = SegmentTimelineExpander.Expand(
            [new DashSegmentTimelineEntry(0, 100, RepeatCount: 2), new DashSegmentTimelineEntry(null, 50)],
            timescale: 100,
            startNumber: 5);
        Assert.Equal(4, normal.Count);
        Assert.Equal(5, normal[0].Number);
        Assert.Equal(300, normal[3].StartTime);
        Assert.Equal(350, normal[3].EndTime);

        var negBound = SegmentTimelineExpander.Expand(
            [new DashSegmentTimelineEntry(0, 100, RepeatCount: -1)],
            timescale: 100,
            startNumber: 1,
            periodDuration: DashDuration.FromSeconds(5));
        Assert.Equal(5, negBound.Count);

        Assert.Equal("DASH_NEGATIVE_REPEAT_REJECTED",
            Assert.Throws<DashException>(() => SegmentTimelineExpander.Expand([new DashSegmentTimelineEntry(0, 100, RepeatCount: -2)])).ErrorCode);

        Assert.Equal("DASH_UNBOUNDED_NEGATIVE_REPEAT",
            Assert.Throws<DashException>(() => SegmentTimelineExpander.Expand([new DashSegmentTimelineEntry(0, 100, RepeatCount: -1)])).ErrorCode);

        Assert.Equal("DASH_LIMIT_REPEAT_COUNT",
            Assert.Throws<DashException>(() => SegmentTimelineExpander.Expand(
                [new DashSegmentTimelineEntry(0, 100, RepeatCount: 500)],
                limits: new DashLimits { MaxRepeatCountPerEntry = 100 })).ErrorCode);

        Assert.Equal("DASH_LIMIT_EXPANDED_SEGMENTS",
            Assert.Throws<DashException>(() => SegmentTimelineExpander.Expand(
                [new DashSegmentTimelineEntry(0, 100, RepeatCount: 60), new DashSegmentTimelineEntry(null, 100, RepeatCount: 60)],
                limits: new DashLimits { MaxRepeatCountPerEntry = 100, MaxExpandedSegments = 100 })).ErrorCode);
    }

    [Fact]
    public void DashMpdPatcher_AppliesLiveUpdates_AndValidatesPublishTime()
    {
        const string mpdXml = """
            <MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="dynamic" publishTime="2026-01-01T00:00:10Z">
              <Period id="p1">
                <AdaptationSet id="a1">
                  <SegmentTemplate timescale="1000" startNumber="1">
                    <SegmentTimeline>
                      <S t="0" d="2000"/>
                    </SegmentTimeline>
                  </SegmentTemplate>
                </AdaptationSet>
              </Period>
            </MPD>
            """;

        const string patchXml = """
            <Patch xmlns="urn:mpeg:dash:schema:mpd-patch:2020" originalPublishTime="2026-01-01T00:00:10Z">
              <replace sel="/MPD/@publishTime">2026-01-01T00:00:12Z</replace>
              <add sel="/MPD/Period[@id='p1']/AdaptationSet[@id='a1']/SegmentTemplate/SegmentTimeline" pos="append"><S d="2000" r="1"/></add>
            </Patch>
            """;

        byte[] updated = DashMpdPatcher.ApplyPatch(Encoding.UTF8.GetBytes(mpdXml), Encoding.UTF8.GetBytes(patchXml));
        DashMpd mpd = DashMpdReader.Read(updated);
        Assert.Equal(DateTimeOffset.Parse("2026-01-01T00:00:12Z", System.Globalization.CultureInfo.InvariantCulture), mpd.PublishTime);
        Assert.Equal(2, mpd.Periods[0].AdaptationSets[0].SegmentTemplate!.SegmentTimeline.Count);

        const string badPatch = """
            <Patch xmlns="urn:mpeg:dash:schema:mpd-patch:2020" originalPublishTime="2026-01-01T00:00:99Z"/>
            """;
        Assert.Throws<DashException>(() => DashMpdPatcher.ApplyPatch(Encoding.UTF8.GetBytes(mpdXml), Encoding.UTF8.GetBytes(badPatch.Replace("99", "59", StringComparison.Ordinal))));
    }

    [Fact]
    public void DashXLinkPolicy_DeniesByDefault_BlocksCycles_AndEnforcesSsrf()
    {
        var mpd = new DashMpd
        {
            Periods = [new DashPeriod { Id = "p1", XLinkHref = "https://cdn.example.invalid/periodA.xml", XLinkActuate = "onLoad" }],
        };

        XmlLinkingException denied = Assert.Throws<XmlLinkingException>(() => DashXLinkPolicy.DenyAll.ResolvePeriodXLinks(mpd));
        Assert.Equal(XmlLinkingFailureKind.ExternalLinkDenied, denied.FailureKind);

        // Cyclic A -> B -> A
        var cyclicResolver = new DictionaryLinkResolver(new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["https://cdn.example.invalid/periodA.xml"] = Encoding.UTF8.GetBytes("<Period xmlns:xlink=\"http://www.w3.org/1999/xlink\" id=\"a\" xlink:href=\"https://cdn.example.invalid/periodB.xml\"/>"),
            ["https://cdn.example.invalid/periodB.xml"] = Encoding.UTF8.GetBytes("<Period xmlns:xlink=\"http://www.w3.org/1999/xlink\" id=\"b\" xlink:href=\"https://cdn.example.invalid/periodA.xml\"/>"),
        });
        var policy = new DashXLinkPolicy(cyclicResolver, allowExternalLinks: true, maxDepth: 4);
        XmlLinkingException cycle = Assert.Throws<XmlLinkingException>(() => policy.ResolvePeriodXLinks(mpd));
        Assert.Equal(XmlLinkingFailureKind.CycleDetected, cycle.FailureKind);

        // SSRF check via AllowlistedLinkResolverPolicy
        using var ssrfInner = new AllowlistedLinkResolverPolicy(allowedHosts: ["cdn.example.invalid"]);
        var ssrfPolicy = new DashXLinkPolicy(ssrfInner, allowExternalLinks: true);
        var ssrfMpd = new DashMpd { Periods = [new DashPeriod { XLinkHref = "http://169.254.169.254/latest/meta-data/" }] };
        Assert.Equal(XmlLinkingFailureKind.ExternalLinkDenied,
            Assert.Throws<XmlLinkingException>(() => ssrfPolicy.ResolvePeriodXLinks(ssrfMpd)).FailureKind);

        // Non-cyclic valid resolution
        var validResolver = new DictionaryLinkResolver(new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["https://cdn.example.invalid/periodA.xml"] = Encoding.UTF8.GetBytes("<Period id=\"resolved-a\" duration=\"PT10S\"/>"),
        });
        DashMpd resolved = new DashXLinkPolicy(validResolver, allowExternalLinks: true).ResolvePeriodXLinks(mpd);
        Assert.Single(resolved.Periods);
        Assert.Equal("resolved-a", resolved.Periods[0].Id);
        Assert.Null(resolved.Periods[0].XLinkHref);
    }

    private sealed class DictionaryLinkResolver(Dictionary<string, byte[]> items) : IXmlLinkResolver
    {
        public bool TryResolve(XmlLinkRequest request, [NotNullWhen(true)] out XmlLinkResource? resource)
        {
            if (items.TryGetValue(request.Uri.AbsoluteUri, out byte[]? data))
            {
                resource = new XmlLinkResource(request.Uri, data, "application/dash+xml");
                return true;
            }
            resource = null;
            return false;
        }

        public ValueTask<XmlLinkResource?> ResolveAsync(XmlLinkRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(TryResolve(request, out XmlLinkResource? res) ? res : null);
    }
}
