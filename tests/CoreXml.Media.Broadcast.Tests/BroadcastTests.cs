using CoreXml.Media.Broadcast;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Media.Broadcast.Tests;

public sealed class BroadcastTests
{
    [Test]
    public void EbuCore_RoundTripsMetadata()
    {
        var doc = new EbuCoreDocument
        {
            Version = "1.10",
            Language = "en",
            CoreMetadata = new EbuCoreMetadata
            {
                Titles = [new EbuCoreText("Evening Broadcast", "en", "main")],
                Descriptions = [new EbuCoreText("Synthetic news summary", "en", "synopsis")],
                Identifiers = [new EbuCoreIdentifier("URN:EBU:TEST:001", "house", "ISAN")],
                Creators = [new EbuCoreEntity("Jane Doe", "Producer", "STX Media")],
                Languages = ["en"],
                Rights = ["Synthetic Test Rights"],
                DateCreated = "2026-01-01",
                Formats = [new EbuCoreFormat("fmt-hd", "00:30:00", "application/mxf", 1920, 1080, "25", "H.264", 2, 48000, "PCM")],
            },
        };

        byte[] utf8 = EbuCoreCodec.WriteToUtf8Bytes(doc);
        EbuCoreDocument back = EbuCoreCodec.Read(utf8);

        back.Version.ShouldBe("1.10");
        back.Language.ShouldBe("en");
        back.CoreMetadata.Titles.ShouldHaveSingleItem();
        back.CoreMetadata.Titles[0].Value.ShouldBe("Evening Broadcast");
        back.CoreMetadata.Titles[0].Language.ShouldBe("en");
        back.CoreMetadata.Identifiers[0].Value.ShouldBe("URN:EBU:TEST:001");
        back.CoreMetadata.Creators[0].Name.ShouldBe("Jane Doe");
        back.CoreMetadata.Formats[0].VideoWidth.ShouldBe(1920);
        back.CoreMetadata.Formats[0].AudioSampleRate.ShouldBe(48000);
        back.CoreMetadata.DateCreated.ShouldBe("2026-01-01");
        back.CoreMetadata.Rights[0].ShouldBe("Synthetic Test Rights");
    }

    [Test]
    public void Bxf_RoundTripsScheduleAndAsRun()
    {
        var msg = new BxfMessage
        {
            Id = "msg-1",
            MessageType = "Information",
            DateTime = new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero),
            Origin = "TrafficSys",
            Destination = "Playout1",
            UserName = "operator",
            Schedule = new BxfSchedule
            {
                ScheduleId = "sch-1",
                ChannelName = "CH1",
                StartDate = "2026-01-02",
                EndDate = "2026-01-03",
                Events =
                [
                    new BxfScheduledEvent("ev-1", "Primary", "Opening Feature", "HS-100", "Fixed", "12:00:00:00", "00:30:00:00"),
                ],
            },
            AsRunEvents =
            [
                new BxfAsRunEvent("ev-1", "Opening Feature", "Aired", "HS-100", "12:00:00:02", "00:30:00:00", "CH1"),
            ],
        };

        byte[] utf8 = BxfCodec.WriteToUtf8Bytes(msg);
        BxfMessage back = BxfCodec.Read(utf8);

        back.Id.ShouldBe("msg-1");
        back.Origin.ShouldBe("TrafficSys");
        back.Schedule.ShouldNotBeNull();
        back.Schedule!.Events.ShouldHaveSingleItem();
        back.Schedule.Events[0].Title.ShouldBe("Opening Feature");
        back.Schedule.Events[0].HouseNumber.ShouldBe("HS-100");
        back.AsRunEvents.ShouldHaveSingleItem();
        back.AsRunEvents[0].Status.ShouldBe("Aired");
    }

    [Test]
    public void Scte224_RoundTripsMediaPointsAudiencesAndPolicies()
    {
        var media = new Scte224Media
        {
            Id = "media-1",
            Description = "Live Sports Channel",
            LastUpdated = new DateTimeOffset(2026, 1, 3, 18, 0, 0, TimeSpan.Zero),
            MediaPoints =
            [
                new Scte224MediaPoint
                {
                    Id = "mp-1",
                    Description = "Regional Blackout",
                    Effective = new DateTimeOffset(2026, 1, 3, 19, 0, 0, TimeSpan.Zero),
                    Expires = new DateTimeOffset(2026, 1, 3, 22, 0, 0, TimeSpan.Zero),
                    Source = "urn:stx:source:ch1",
                    Order = 1,
                    AltIds = ["ALT-42"],
                    MatchSignal = new Scte224MatchSignal("ALL", ["urn:scte:assertion:1"], "urn:scte:schema:224"),
                    ApplyPolicies = ["pol-blackout"],
                },
            ],
            Audiences =
            [
                new Scte224Audience
                {
                    Id = "aud-zip",
                    Description = "Home Market",
                    Entries = [new Scte224AudienceEntry("Zip", "10001")],
                },
            ],
            Policies =
            [
                new Scte224Policy
                {
                    Id = "pol-blackout",
                    Description = "Switch to slate",
                    ViewingPolicies = [new Scte224ViewingPolicy("aud-zip", "Blackout", "urn:stx:slate")],
                },
            ],
        };

        byte[] utf8 = Scte224Codec.WriteToUtf8Bytes(media);
        Scte224Media back = Scte224Codec.Read(utf8);

        back.Id.ShouldBe("media-1");
        back.MediaPoints.ShouldHaveSingleItem();
        back.MediaPoints[0].Description.ShouldBe("Regional Blackout");
        back.MediaPoints[0].AltIds[0].ShouldBe("ALT-42");
        back.MediaPoints[0].MatchSignal!.Match.ShouldBe("ALL");
        back.MediaPoints[0].ApplyPolicies[0].ShouldBe("pol-blackout");
        back.Audiences.ShouldHaveSingleItem();
        back.Audiences[0].Entries[0].Type.ShouldBe("Zip");
        back.Audiences[0].Entries[0].Value.ShouldBe("10001");
        back.Policies.ShouldHaveSingleItem();
        back.Policies[0].ViewingPolicies[0].Action.ShouldBe("Blackout");
        back.Policies[0].ViewingPolicies[0].Content.ShouldBe("urn:stx:slate");
    }

    [Test]
    public void BroadcastCodecs_EnforceItemLimits_AndRejectInvalidRoots()
    {
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => EbuCoreCodec.Read("<wrong/>"));
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => BxfCodec.Read("<wrong/>"));
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => Scte224Codec.Read("<wrong/>"));

        var many = new Scte224Media
        {
            Id = "m",
            MediaPoints =
            [
                new Scte224MediaPoint { Id = "1" },
                new Scte224MediaPoint { Id = "2" },
            ],
        };
        byte[] xml = Scte224Codec.WriteToUtf8Bytes(many);
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => Scte224Codec.Read(xml, new BroadcastOptions { MaxItems = 1 })).ErrorCode.ShouldBe("SCTE224_LIMIT_ITEMS");
    }

    [Test]
    public void Regression_Broadcast_MaxItems_UnknownChildren_AndDtd()
    {
        // #8: EBUCore MaxItems enforced and unknown child inside <date> does not break out early.
        const string ebuMulti = """
            <ebuCoreMain xmlns="urn:ebu:metadata-schema:ebucore" xmlns:dc="http://purl.org/dc/elements/1.1/">
              <coreMetadata>
                <title><dc:title>One</dc:title></title>
                <title><dc:title>Two</dc:title></title>
                <date><ext>ignored</ext><created startDate="2026-02-02"/></date>
              </coreMetadata>
            </ebuCoreMain>
            """;
        EbuCoreDocument ebu = EbuCoreCodec.Read(ebuMulti);
        ebu.CoreMetadata.DateCreated.ShouldBe("2026-02-02");
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => EbuCoreCodec.Read(ebuMulti, new BroadcastOptions { MaxItems = 1 })).ErrorCode.ShouldBe("EBUCORE_LIMIT_ITEMS");

        // #8: SCTE 224 unknown children in MatchSignal/Apply + nested MaxItems.
        const string scteExt = """
            <Media xmlns="https://www.scte.org/schemas/224" xmlns:xlink="http://www.w3.org/1999/xlink" id="m">
              <MediaPoint id="mp1">
                <AltId>a1</AltId>
                <AltId>a2</AltId>
                <MatchSignal match="ALL"><Ext/><Assert>x1</Assert></MatchSignal>
                <Apply><Ext/><Policy xlink:href="p1"/></Apply>
              </MediaPoint>
            </Media>
            """;
        Scte224Media media = Scte224Codec.Read(scteExt);
        media.MediaPoints[0].MatchSignal!.Assertions.ShouldBe(["x1"]);
        media.MediaPoints[0].ApplyPolicies.ShouldBe(["p1"]);
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => Scte224Codec.Read(scteExt, new BroadcastOptions { MaxItems = 1 })).ErrorCode.ShouldBe("SCTE224_LIMIT_ITEMS");

        // #10: DTD/XXE refused fail-closed.
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => EbuCoreCodec.Read("<!DOCTYPE ebuCoreMain [<!ENTITY x \"1\">]><ebuCoreMain/>"));
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => BxfCodec.Read("<!DOCTYPE BxfMessage [<!ENTITY x \"1\">]><BxfMessage/>"));
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => Scte224Codec.Read("<!DOCTYPE Media [<!ENTITY x \"1\">]><Media/>"));
    }

    [Test]
    public void TimestampParsing_UsesStrictXsdRulesAndNormalizesToUtc()
    {
        var expectedUtc = new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);
        foreach (string valid in new[]
        {
            "2026-01-02T12:00:00Z",
            "2026-01-02T17:30:00+05:30",
            "2026-01-02T12:00:00",
            " 2026-01-02T12:00:00Z ",
        })
        {
            BxfMessage bxf = BxfCodec.Read($"<BxfMessage xmlns=\"http://smpte-ra.org/schemas/2021/2008/BXF\" dateTime=\"{valid}\"/>");
            bxf.DateTime.ShouldBe(expectedUtc);
            bxf.DateTime!.Value.Offset.ShouldBe(TimeSpan.Zero);

            Scte224Media media = Scte224Codec.Read($"<Media xmlns=\"https://www.scte.org/schemas/224\" id=\"m\" lastUpdated=\"{valid}\"/>");
            media.LastUpdated.ShouldBe(expectedUtc);
            media.LastUpdated!.Value.Offset.ShouldBe(TimeSpan.Zero);
        }

        BxfMessage frac = BxfCodec.Read("<BxfMessage xmlns=\"http://smpte-ra.org/schemas/2021/2008/BXF\" dateTime=\"2026-01-02T12:00:00.1234567Z\"/>");
        frac.DateTime.ShouldBe(expectedUtc.AddTicks(1234567));

        // Zoneless boundary timestamps succeed deterministically regardless of host timezone.
        foreach ((string boundary, DateTimeOffset expectedBoundary) in new[]
        {
            ("0001-01-01T00:00:00", new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            ("9999-12-31T23:59:59", new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero)),
        })
        {
            BxfMessage bxfBound = BxfCodec.Read($"<BxfMessage xmlns=\"http://smpte-ra.org/schemas/2021/2008/BXF\" dateTime=\"{boundary}\"/>");
            bxfBound.DateTime.ShouldBe(expectedBoundary);
            bxfBound.DateTime!.Value.Offset.ShouldBe(TimeSpan.Zero);

            Scte224Media mediaBound = Scte224Codec.Read($"<Media xmlns=\"https://www.scte.org/schemas/224\" id=\"m\" lastUpdated=\"{boundary}\"/>");
            mediaBound.LastUpdated.ShouldBe(expectedBoundary);
            mediaBound.LastUpdated!.Value.Offset.ShouldBe(TimeSpan.Zero);
        }

        foreach (string bad in new[]
        {
            "2024/01/02 12:00:00",
            "Jan 2, 2024",
            "2024-01-02 12:00:00",
            "2024-01-02 12:00:00Z",
            "02/01/2024",
            "Mon, 02 Jan 2024 12:00:00 GMT",
            "\u00A02026-01-02T12:00:00Z",
            "2026-01-02T12:00:00+00:60",
            "2026-01-02T12:00:00+12:99",
            "2026-01-02T12:00:00+14:01",
        })
        {
            BxfCodec.Read($"<BxfMessage xmlns=\"http://smpte-ra.org/schemas/2021/2008/BXF\" dateTime=\"{bad}\"/>").DateTime.ShouldBeNull();
            Scte224Codec.Read($"<Media xmlns=\"https://www.scte.org/schemas/224\" id=\"m\" lastUpdated=\"{bad}\"/>").LastUpdated.ShouldBeNull();
        }
    }
}
