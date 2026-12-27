using System.Diagnostics.CodeAnalysis;
using System.Text;
using CoreXml.Linking;
using CoreXml.Media.Dash;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Media.Dash.Tests;

public sealed class DashTests
{
    [Test]
    public void DashDuration_PreservesSub100nsPrecision_AndExactMath()
    {
        DashDuration ns1 = DashDuration.Parse("PT1.000000001S");
        ns1.TryToExactNanoseconds(out Int128 nanos).ShouldBeTrue();
        nanos.ShouldBe((Int128)1_000_000_001);
        ns1.ToIso8601String().ShouldBe("PT1.000000001S");

        DashDuration ps = DashDuration.Parse("PT0.000000000001S");
        ps.ShouldBe(DashDuration.FromPicoseconds(1));
        ps.ToIso8601String().ShouldBe("PT0.000000000001S");
        ps.ToTimeSpanTruncated().ShouldBe(TimeSpan.Zero);

        DashDuration sum = ns1 + DashDuration.Parse("PT0.999999999S");
        sum.ShouldBe(DashDuration.FromSeconds(2));
        sum.ToIso8601String().ShouldBe("PT2S");

        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashDuration.Parse("P1Y2M"));
    }

    [Test]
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
        mpd.Type.ShouldBe("dynamic");
        mpd.MinBufferTime.ShouldBe(DashDuration.Parse("PT1.500000001S"));
        mpd.Periods.ShouldHaveSingleItem();
        DashSegmentTemplate st = mpd.Periods[0].AdaptationSets[0].SegmentTemplate!;
        st.AvailabilityTimeOffset.ShouldBe(1.5m);
        st.AvailabilityTimeComplete.ShouldBe(false);
        st.SegmentTimeline.Count.ShouldBe(2);

        byte[] written = DashMpdWriter.WriteToUtf8Bytes(mpd);
        DashMpd back = DashMpdReader.Read(written);
        back.MinBufferTime.ShouldBe(mpd.MinBufferTime);
        back.Periods[0].AdaptationSets[0].SegmentTemplate!.SegmentTimeline.Count.ShouldBe(2);
        back.Periods[0].AdaptationSets[0].Representations[0].Bandwidth.ShouldBe(2500000);
    }

    [Test]
    public void SegmentTimelineExpander_CapsHugeAndNegativeRepeats()
    {
        var normal = SegmentTimelineExpander.Expand(
            [new DashSegmentTimelineEntry(0, 100, RepeatCount: 2), new DashSegmentTimelineEntry(null, 50)],
            timescale: 100,
            startNumber: 5);
        normal.Count.ShouldBe(4);
        normal[0].Number.ShouldBe(5);
        normal[3].StartTime.ShouldBe(300);
        normal[3].EndTime.ShouldBe(350);

        var negBound = SegmentTimelineExpander.Expand(
            [new DashSegmentTimelineEntry(0, 100, RepeatCount: -1)],
            timescale: 100,
            startNumber: 1,
            periodDuration: DashDuration.FromSeconds(5));
        negBound.Count.ShouldBe(5);

        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => SegmentTimelineExpander.Expand([new DashSegmentTimelineEntry(0, 100, RepeatCount: -2)])).ErrorCode.ShouldBe("DASH_NEGATIVE_REPEAT_REJECTED");

        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => SegmentTimelineExpander.Expand([new DashSegmentTimelineEntry(0, 100, RepeatCount: -1)])).ErrorCode.ShouldBe("DASH_UNBOUNDED_NEGATIVE_REPEAT");

        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => SegmentTimelineExpander.Expand(
                [new DashSegmentTimelineEntry(0, 100, RepeatCount: 500)],
                limits: new DashLimits { MaxRepeatCountPerEntry = 100 })).ErrorCode.ShouldBe("DASH_LIMIT_REPEAT_COUNT");

        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => SegmentTimelineExpander.Expand(
                [new DashSegmentTimelineEntry(0, 100, RepeatCount: 60), new DashSegmentTimelineEntry(null, 100, RepeatCount: 60)],
                limits: new DashLimits { MaxRepeatCountPerEntry = 100, MaxExpandedSegments = 100 })).ErrorCode.ShouldBe("DASH_LIMIT_EXPANDED_SEGMENTS");
    }

    [Test]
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
        mpd.PublishTime.ShouldBe(DateTimeOffset.Parse("2026-01-01T00:00:12Z", System.Globalization.CultureInfo.InvariantCulture));
        mpd.Periods[0].AdaptationSets[0].SegmentTemplate!.SegmentTimeline.Count.ShouldBe(2);

        const string badPatch = """
            <Patch xmlns="urn:mpeg:dash:schema:mpd-patch:2020" originalPublishTime="2026-01-01T00:00:99Z"/>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashMpdPatcher.ApplyPatch(Encoding.UTF8.GetBytes(mpdXml), Encoding.UTF8.GetBytes(badPatch.Replace("99", "59", StringComparison.Ordinal))));
    }

    [Test]
    public void DashXLinkPolicy_DeniesByDefault_BlocksCycles_AndEnforcesSsrf()
    {
        var mpd = new DashMpd
        {
            Periods = [new DashPeriod { Id = "p1", XLinkHref = "https://cdn.example.invalid/periodA.xml", XLinkActuate = "onLoad" }],
        };

        XmlLinkingException denied = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() => DashXLinkPolicy.DenyAll.ResolvePeriodXLinks(mpd));
        denied.FailureKind.ShouldBe(XmlLinkingFailureKind.ExternalLinkDenied);

        // Cyclic A -> B -> A
        var cyclicResolver = new DictionaryLinkResolver(new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["https://cdn.example.invalid/periodA.xml"] = Encoding.UTF8.GetBytes("<Period xmlns:xlink=\"http://www.w3.org/1999/xlink\" id=\"a\" xlink:href=\"https://cdn.example.invalid/periodB.xml\"/>"),
            ["https://cdn.example.invalid/periodB.xml"] = Encoding.UTF8.GetBytes("<Period xmlns:xlink=\"http://www.w3.org/1999/xlink\" id=\"b\" xlink:href=\"https://cdn.example.invalid/periodA.xml\"/>"),
        });
        var policy = new DashXLinkPolicy(cyclicResolver, allowExternalLinks: true, maxDepth: 4);
        XmlLinkingException cycle = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() => policy.ResolvePeriodXLinks(mpd));
        cycle.FailureKind.ShouldBe(XmlLinkingFailureKind.CycleDetected);

        // SSRF check via AllowlistedLinkResolverPolicy
        using var ssrfInner = new AllowlistedLinkResolverPolicy(allowedHosts: ["cdn.example.invalid"]);
        var ssrfPolicy = new DashXLinkPolicy(ssrfInner, allowExternalLinks: true);
        var ssrfMpd = new DashMpd { Periods = [new DashPeriod { XLinkHref = "http://169.254.169.254/latest/meta-data/" }] };
        ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() => ssrfPolicy.ResolvePeriodXLinks(ssrfMpd)).FailureKind.ShouldBe(XmlLinkingFailureKind.ExternalLinkDenied);

        // Non-cyclic valid resolution
        var validResolver = new DictionaryLinkResolver(new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["https://cdn.example.invalid/periodA.xml"] = Encoding.UTF8.GetBytes("<Period id=\"resolved-a\" duration=\"PT10S\"/>"),
        });
        DashMpd resolved = new DashXLinkPolicy(validResolver, allowExternalLinks: true).ResolvePeriodXLinks(mpd);
        resolved.Periods.ShouldHaveSingleItem();
        resolved.Periods[0].Id.ShouldBe("resolved-a");
        resolved.Periods[0].XLinkHref.ShouldBeNull();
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

    [Test]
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
        resolved.Periods.ShouldHaveSingleItem();
        resolved.Periods[0].Id.ShouldBe("p-prolog");

        var badMpd = new DashMpd { Periods = [new DashPeriod { XLinkHref = "https://cdn.example.invalid/bad.xml" }] };
        ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() => policy.ResolvePeriodXLinks(badMpd)).FailureKind.ShouldBe(XmlLinkingFailureKind.InvalidDocument);

        // #4 & #9: DashDuration overflow, CompareTo, and duplicate units.
        string huge = "PT" + new string('9', 45) + "S";
        DashDuration.TryParse(huge, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashDuration.Parse(huge)).ErrorCode.ShouldBe("DASH_DURATION_OVERFLOW");
        (DashDuration.FromRational(Int128.MaxValue, 3) < DashDuration.FromRational(Int128.MaxValue, 2)).ShouldBeTrue();
        DashDuration.TryParse("PT1S2S", out _).ShouldBeFalse();
        DashDuration.TryParse("P1D2D", out _).ShouldBeFalse();

        // #9: Patcher guards (null publishTime mismatch, step boundary, multi-<S>, invalid publishTime) & Writer xmlns:xlink from ExtraAttributes.
        var nullPublishMpd = new DashMpd
        {
            Periods = [new DashPeriod { Id = "p1", AdaptationSets = [new DashAdaptationSet { Id = "a1", SegmentTemplate = new DashSegmentTemplate { Timescale = 1000 } }] }],
        };
        byte[] mismatchPatch = Encoding.UTF8.GetBytes("<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\" originalPublishTime=\"2026-01-01T00:00:10Z\"/>");
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashMpdPatcher.ApplyPatch(nullPublishMpd, DashMpdPatcher.ParsePatch(mismatchPatch))).ErrorCode.ShouldBe("DASH_PATCH_PUBLISH_TIME_MISMATCH");

        byte[] badStepPatch = Encoding.UTF8.GetBytes("<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\"><replace sel=\"/MPD/PeriodFoo/@id\">x</replace></Patch>");
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashMpdPatcher.ApplyPatch(nullPublishMpd, DashMpdPatcher.ParsePatch(badStepPatch))).ErrorCode.ShouldBe("DASH_PATCH_SELECTOR_UNSUPPORTED");

        byte[] multiSPatch = Encoding.UTF8.GetBytes("<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\"><add sel=\"/MPD/Period[@id='p1']/AdaptationSet[@id='a1']/SegmentTemplate/SegmentTimeline\" pos=\"append\"><S t=\"0\" d=\"100\"/><S d=\"200\"/></add></Patch>");
        DashMpd afterMulti = DashMpdPatcher.ApplyPatch(nullPublishMpd, DashMpdPatcher.ParsePatch(multiSPatch));
        afterMulti.Periods[0].AdaptationSets[0].SegmentTemplate!.SegmentTimeline.Count.ShouldBe(2);

        byte[] badDatePatch = Encoding.UTF8.GetBytes("<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\"><replace sel=\"/MPD/@publishTime\">not-a-date</replace></Patch>");
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashMpdPatcher.ApplyPatch(nullPublishMpd, DashMpdPatcher.ParsePatch(badDatePatch))).ErrorCode.ShouldBe("DASH_INVALID_PATCH_ATTR");

        var extraXLinkMpd = new DashMpd();
        extraXLinkMpd.ExtraAttributes["xlink:title"] = "demo";
        string serialized = DashMpdWriter.WriteToString(extraXLinkMpd);
        serialized.ShouldContain("xmlns:xlink=\"http://www.w3.org/1999/xlink\"",Shouldly.Case.Sensitive);

        // #10: DTD/XXE refused fail-closed.
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashMpdReader.Read("<!DOCTYPE MPD [<!ENTITY e \"x\">]><MPD/>"));
    }

    [Test]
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
            mpd.AvailabilityStartTime.ShouldBe(expectedUtc);
            mpd.AvailabilityStartTime!.Value.Offset.ShouldBe(TimeSpan.Zero);
            mpd.PublishTime.ShouldBe(expectedUtc);
            mpd.PublishTime!.Value.Offset.ShouldBe(TimeSpan.Zero);

            DashPatchDocument patch = DashMpdPatcher.ParsePatch(Encoding.UTF8.GetBytes($"<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\" originalPublishTime=\"{valid}\"><replace sel=\"/MPD/@publishTime\">{valid}</replace></Patch>"));
            patch.OriginalPublishTime.ShouldBe(expectedUtc);
            patch.OriginalPublishTime!.Value.Offset.ShouldBe(TimeSpan.Zero);

            DashMpd patched = DashMpdPatcher.ApplyPatch(mpd, patch);
            patched.PublishTime.ShouldBe(expectedUtc);
            patched.PublishTime!.Value.Offset.ShouldBe(TimeSpan.Zero);
        }

        DashMpd frac = DashMpdReader.Read("<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" publishTime=\"2026-01-01T00:00:10.1234567Z\"/>");
        frac.PublishTime.ShouldBe(new DateTimeOffset(2026, 1, 1, 0, 0, 10, TimeSpan.Zero).AddTicks(1234567));

        // Zoneless boundary timestamps succeed deterministically regardless of host timezone.
        foreach ((string boundary, DateTimeOffset expectedBoundary) in new[]
        {
            ("0001-01-01T00:00:00", new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            ("9999-12-31T23:59:59", new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero)),
        })
        {
            DashMpd boundMpd = DashMpdReader.Read($"<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" availabilityStartTime=\"{boundary}\" publishTime=\"{boundary}\"/>");
            boundMpd.AvailabilityStartTime.ShouldBe(expectedBoundary);
            boundMpd.AvailabilityStartTime!.Value.Offset.ShouldBe(TimeSpan.Zero);
            boundMpd.PublishTime.ShouldBe(expectedBoundary);
            boundMpd.PublishTime!.Value.Offset.ShouldBe(TimeSpan.Zero);

            DashPatchDocument boundPatch = DashMpdPatcher.ParsePatch(Encoding.UTF8.GetBytes($"<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\" originalPublishTime=\"{boundary}\"><replace sel=\"/MPD/@publishTime\">{boundary}</replace></Patch>"));
            boundPatch.OriginalPublishTime.ShouldBe(expectedBoundary);
            boundPatch.OriginalPublishTime!.Value.Offset.ShouldBe(TimeSpan.Zero);

            DashMpd boundPatched = DashMpdPatcher.ApplyPatch(boundMpd, boundPatch);
            boundPatched.PublishTime.ShouldBe(expectedBoundary);
            boundPatched.PublishTime!.Value.Offset.ShouldBe(TimeSpan.Zero);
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
            ShouldlyTestExtensions.ShouldThrowExact<DashException>(() =>
                DashMpdReader.Read($"<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" publishTime=\"{bad}\"/>")).ErrorCode.ShouldBe("DASH_INVALID_ATTR");
            ShouldlyTestExtensions.ShouldThrowExact<DashException>(() =>
                DashMpdReader.Read($"<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" availabilityStartTime=\"{bad}\"/>")).ErrorCode.ShouldBe("DASH_INVALID_ATTR");
            ShouldlyTestExtensions.ShouldThrowExact<DashException>(() =>
                DashMpdPatcher.ParsePatch(Encoding.UTF8.GetBytes($"<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\" originalPublishTime=\"{bad}\"/>"))).ErrorCode.ShouldBe("DASH_INVALID_PATCH_ATTR");

            DashPatchDocument badReplace = DashMpdPatcher.ParsePatch(Encoding.UTF8.GetBytes($"<Patch xmlns=\"urn:mpeg:dash:schema:mpd-patch:2020\"><replace sel=\"/MPD/@publishTime\">{bad}</replace></Patch>"));
            ShouldlyTestExtensions.ShouldThrowExact<DashException>(() =>
                DashMpdPatcher.ApplyPatch(baseMpd, badReplace)).ErrorCode.ShouldBe("DASH_INVALID_PATCH_ATTR");
        }
    }
}
