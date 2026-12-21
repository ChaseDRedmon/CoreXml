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

    [Fact]
    public void Regression_XLinkProlog_DurationOverflowDup_PatchGuards_XLinkNs_AndDtd()
    {
        // #3: Remote <Period> with XML declaration resolves cleanly even at exact MaxDocumentBytes, and malformed wraps as XmlLinkingException.
        byte[] remotePeriod = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><!-- prolog --><Period id=\"p-prolog\" duration=\"PT10S\"/>");
        var resolver = new DictionaryLinkResolver(new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["https://cdn.example.invalid/prolog.xml"] = remotePeriod,
            ["https://cdn.example.invalid/bad.xml"] = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Period duration=\"NOT_A_DURATION\"/>"),
        });
        var policy = new DashXLinkPolicy(resolver, allowExternalLinks: true);
        var mpd = new DashMpd { Periods = [new DashPeriod { XLinkHref = "https://cdn.example.invalid/prolog.xml" }] };
        DashMpd resolved = policy.ResolvePeriodXLinks(mpd, limits: new DashLimits { MaxDocumentBytes = remotePeriod.Length });
        Assert.Single(resolved.Periods);
        Assert.Equal("p-prolog", resolved.Periods[0].Id);

        var badMpd = new DashMpd { Periods = [new DashPeriod { XLinkHref = "https://cdn.example.invalid/bad.xml" }] };
        Assert.Equal(XmlLinkingFailureKind.InvalidDocument,
            Assert.Throws<XmlLinkingException>(() => policy.ResolvePeriodXLinks(badMpd)).FailureKind);

        // #4 & #9: DashDuration overflow, CompareTo, and duplicate units.
        string huge = "PT" + new string('9', 45) + "S";
        Assert.False(DashDuration.TryParse(huge, out _));
        Assert.Equal("DASH_DURATION_OVERFLOW", Assert.Throws<DashException>(() => DashDuration.Parse(huge)).ErrorCode);
        Assert.True(DashDuration.FromRational(Int128.MaxValue, 3) < DashDuration.FromRational(Int128.MaxValue, 2));
        Assert.False(DashDuration.TryParse("PT1S2S", out _));
        Assert.False(DashDuration.TryParse("P1D2D", out _));

        // #9: Patcher guards (null publishTime mismatch, step boundary, multi-<S>, invalid publishTime) & Writer xmlns:xlink from ExtraAttributes.
        var nullPublishMpd = new DashMpd
        {
            Periods = [new DashPeriod { Id = "p1", AdaptationSets = [new DashAdaptationSet { Id = "a1", SegmentTemplate = new DashSegmentTemplate { Timescale = 1000 } }] }],
        };
        byte[] mismatchPatch = Encoding.UTF8.GetBytes("<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\" originalPublishTime=\"2026-01-01T00:00:10Z\"/>");
        Assert.Equal("DASH_PATCH_PUBLISH_TIME_MISMATCH",
            Assert.Throws<DashException>(() => DashMpdPatcher.ApplyPatch(nullPublishMpd, DashMpdPatcher.ParsePatch(mismatchPatch))).ErrorCode);

        byte[] badStepPatch = Encoding.UTF8.GetBytes("<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\"><replace sel=\"/MPD/PeriodFoo/@id\">x</replace></Patch>");
        Assert.Equal("DASH_PATCH_SELECTOR_UNSUPPORTED",
            Assert.Throws<DashException>(() => DashMpdPatcher.ApplyPatch(nullPublishMpd, DashMpdPatcher.ParsePatch(badStepPatch))).ErrorCode);

        byte[] multiSPatch = Encoding.UTF8.GetBytes("<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\"><add sel=\"/MPD/Period[@id='p1']/AdaptationSet[@id='a1']/SegmentTemplate/SegmentTimeline\" pos=\"append\"><S t=\"0\" d=\"100\"/><S d=\"200\"/></add></Patch>");
        DashMpd afterMulti = DashMpdPatcher.ApplyPatch(nullPublishMpd, DashMpdPatcher.ParsePatch(multiSPatch));
        Assert.Equal(2, afterMulti.Periods[0].AdaptationSets[0].SegmentTemplate!.SegmentTimeline.Count);

        byte[] badDatePatch = Encoding.UTF8.GetBytes("<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\"><replace sel=\"/MPD/@publishTime\">not-a-date</replace></Patch>");
        Assert.Equal("DASH_INVALID_PATCH_ATTR",
            Assert.Throws<DashException>(() => DashMpdPatcher.ApplyPatch(nullPublishMpd, DashMpdPatcher.ParsePatch(badDatePatch))).ErrorCode);

        var extraXLinkMpd = new DashMpd();
        extraXLinkMpd.ExtraAttributes["xlink:title"] = "demo";
        string serialized = DashMpdWriter.WriteToString(extraXLinkMpd);
        Assert.Contains("xmlns:xlink=\"http://www.w3.org/1999/xlink\"", serialized, StringComparison.Ordinal);

        // #10: DTD/XXE refused fail-closed.
        Assert.Throws<DashException>(() => DashMpdReader.Read("<!DOCTYPE MPD [<!ENTITY e \"x\">]><MPD/>"));
    }

    [Fact]
    public void TimestampParsing_UsesStrictXsdRulesAndNormalizesToUtc()
    {
        var expectedUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 10, TimeSpan.Zero);

        foreach (string valid in new[]
        {
            "2026-01-01T00:00:10Z",
            "2026-01-01T02:00:10+02:00",
            "2026-01-01T00:00:10",
            " 2026-01-01T00:00:10Z ",
        })
        {
            DashMpd mpd = DashMpdReader.Read($"<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" availabilityStartTime=\"{valid}\" publishTime=\"{valid}\"/>");
            Assert.Equal(expectedUtc, mpd.AvailabilityStartTime);
            Assert.Equal(TimeSpan.Zero, mpd.AvailabilityStartTime!.Value.Offset);
            Assert.Equal(expectedUtc, mpd.PublishTime);
            Assert.Equal(TimeSpan.Zero, mpd.PublishTime!.Value.Offset);

            DashPatchDocument patch = DashMpdPatcher.ParsePatch(Encoding.UTF8.GetBytes($"<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\" originalPublishTime=\"{valid}\"><replace sel=\"/MPD/@publishTime\">{valid}</replace></Patch>"));
            Assert.Equal(expectedUtc, patch.OriginalPublishTime);
            Assert.Equal(TimeSpan.Zero, patch.OriginalPublishTime!.Value.Offset);

            DashMpd patched = DashMpdPatcher.ApplyPatch(mpd, patch);
            Assert.Equal(expectedUtc, patched.PublishTime);
            Assert.Equal(TimeSpan.Zero, patched.PublishTime!.Value.Offset);
        }

        DashMpd frac = DashMpdReader.Read("<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" publishTime=\"2026-01-01T00:00:10.1234567Z\"/>");
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 10, TimeSpan.Zero).AddTicks(1234567), frac.PublishTime);

        // Zoneless boundary timestamps succeed deterministically regardless of host timezone.
        foreach ((string boundary, DateTimeOffset expectedBoundary) in new[]
        {
            ("0001-01-01T00:00:00", new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            ("9999-12-31T23:59:59", new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero)),
        })
        {
            DashMpd boundMpd = DashMpdReader.Read($"<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" availabilityStartTime=\"{boundary}\" publishTime=\"{boundary}\"/>");
            Assert.Equal(expectedBoundary, boundMpd.AvailabilityStartTime);
            Assert.Equal(TimeSpan.Zero, boundMpd.AvailabilityStartTime!.Value.Offset);
            Assert.Equal(expectedBoundary, boundMpd.PublishTime);
            Assert.Equal(TimeSpan.Zero, boundMpd.PublishTime!.Value.Offset);

            DashPatchDocument boundPatch = DashMpdPatcher.ParsePatch(Encoding.UTF8.GetBytes($"<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\" originalPublishTime=\"{boundary}\"><replace sel=\"/MPD/@publishTime\">{boundary}</replace></Patch>"));
            Assert.Equal(expectedBoundary, boundPatch.OriginalPublishTime);
            Assert.Equal(TimeSpan.Zero, boundPatch.OriginalPublishTime!.Value.Offset);

            DashMpd boundPatched = DashMpdPatcher.ApplyPatch(boundMpd, boundPatch);
            Assert.Equal(expectedBoundary, boundPatched.PublishTime);
            Assert.Equal(TimeSpan.Zero, boundPatched.PublishTime!.Value.Offset);
        }

        string[] invalid =
        [
            "2024/01/02 12:00:00",
            "Jan 2, 2024",
            "2024-01-02 12:00:00",
            "2024-01-02 12:00:00Z",
            "02/01/2024",
            "Mon, 02 Jan 2024 12:00:00 GMT",
            "\u00A02026-01-01T00:00:10Z",
            "2026-01-01T00:00:10+00:60",
            "2026-01-01T00:00:10-00:60",
            "2026-01-01T00:00:10+12:99",
            "2026-01-01T00:00:10+14:01",
        ];

        var baseMpd = new DashMpd();
        foreach (string bad in invalid)
        {
            Assert.Equal("DASH_INVALID_ATTR", Assert.Throws<DashException>(() =>
                DashMpdReader.Read($"<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" publishTime=\"{bad}\"/>")).ErrorCode);
            Assert.Equal("DASH_INVALID_ATTR", Assert.Throws<DashException>(() =>
                DashMpdReader.Read($"<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" availabilityStartTime=\"{bad}\"/>")).ErrorCode);
            Assert.Equal("DASH_INVALID_PATCH_ATTR", Assert.Throws<DashException>(() =>
                DashMpdPatcher.ParsePatch(Encoding.UTF8.GetBytes($"<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\" originalPublishTime=\"{bad}\"/>"))).ErrorCode);

            DashPatchDocument badReplace = DashMpdPatcher.ParsePatch(Encoding.UTF8.GetBytes($"<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\"><replace sel=\"/MPD/@publishTime\">{bad}</replace></Patch>"));
            Assert.Equal("DASH_INVALID_PATCH_ATTR", Assert.Throws<DashException>(() =>
                DashMpdPatcher.ApplyPatch(baseMpd, badReplace)).ErrorCode);
        }
    }
}
