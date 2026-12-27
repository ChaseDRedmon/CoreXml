using System.Text;
using CoreXml.Geospatial.Gpx;
using CoreXml.Nodes;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Geospatial.Gpx.Tests;

public sealed class GpxReaderWriterTests
{
    private const string SampleGpx = """
        <?xml version="1.0" encoding="utf-8"?>
        <gpx version="1.1" creator="STX-Test" xmlns="http://www.topografix.com/GPX/1/1" xmlns:gpxtpx="http://www.garmin.com/xmlschemas/TrackPointExtension/v1">
          <metadata>
            <name>Synthetic Ridge Loop</name>
            <desc>Hand-authored GPX 1.1 fixture</desc>
            <author><name>Survey Team</name></author>
            <link href="https://example.invalid/ridge"><text>Notes</text><type>text/plain</type></link>
            <time>2026-05-01T08:00:00Z</time>
            <keywords>ridge,loop</keywords>
            <bounds minlat="45.0" minlon="-122.0" maxlat="45.5" maxlon="-121.5" />
          </metadata>
          <wpt lat="45.1234" lon="-121.7567">
            <ele>1842.5</ele>
            <time>2026-05-01T08:15:00Z</time>
            <name>Trailhead</name>
            <sym>Flag</sym>
            <fix>3d</fix>
            <sat>9</sat>
            <hdop>0.8</hdop>
          </wpt>
          <rte>
            <name>Main Route</name>
            <number>1</number>
            <rtept lat="45.15" lon="-121.70"><ele>1900</ele><name>R1</name></rtept>
          </rte>
          <trk>
            <name>Morning Track</name>
            <type>hiking</type>
            <trkseg>
              <trkpt lat="45.20" lon="-121.65">
                <ele>2012.25</ele>
                <time>2026-05-01T09:00:00Z</time>
                <extensions>
                  <gpxtpx:TrackPointExtension>
                    <gpxtpx:hr>148</gpxtpx:hr>
                    <gpxtpx:cad>84</gpxtpx:cad>
                  </gpxtpx:TrackPointExtension>
                </extensions>
              </trkpt>
              <trkpt lat="45.21" lon="-121.64"><ele>2030.0</ele></trkpt>
            </trkseg>
          </trk>
          <extensions>
            <custom source="synthetic">ok</custom>
          </extensions>
        </gpx>
        """;

    [Test]
    public void RoundTrip_PreservesMetadataPointsRoutesTracksAndExtensions()
    {
        GpxDocument original = GpxReader.Read(SampleGpx);
        original.Version.ShouldBe("1.1");
        original.Creator.ShouldBe("STX-Test");
        original.Metadata.ShouldNotBeNull();
        original.Metadata!.Name.ShouldBe("Synthetic Ridge Loop");
        original.Metadata.AuthorName.ShouldBe("Survey Team");
        original.Metadata.Links.ShouldHaveSingleItem();
        original.Metadata.Bounds.ShouldNotBeNull();
        original.Waypoints.ShouldHaveSingleItem();
        Math.Round(original.Waypoints[0].Latitude, 6, MidpointRounding.AwayFromZero).ShouldBe(Math.Round(45.1234, 6, MidpointRounding.AwayFromZero));
        Math.Round(original.Waypoints[0].Longitude, 6, MidpointRounding.AwayFromZero).ShouldBe(Math.Round(-121.7567, 6, MidpointRounding.AwayFromZero));
        original.Waypoints[0].Elevation.ShouldBe(1842.5);
        original.Waypoints[0].Satellites.ShouldBe(9);
        original.Routes.ShouldHaveSingleItem();
        original.Routes[0].Points.ShouldHaveSingleItem();
        original.Tracks.ShouldHaveSingleItem();
        original.Tracks[0].Segments[0].Points.Count.ShouldBe(2);

        XmlElementNode? tpExt = original.Tracks[0].Segments[0].Points[0].Extensions;
        tpExt.ShouldNotBeNull();
        tpExt!.LocalName.ShouldBe("extensions");
        original.Extensions.ShouldNotBeNull();

        byte[] written = GpxWriter.WriteToUtf8Bytes(original);
        GpxDocument roundTripped = GpxReader.Read(written);
        roundTripped.Creator.ShouldBe(original.Creator);
        roundTripped.Metadata!.Name.ShouldBe(original.Metadata.Name);
        Math.Round(roundTripped.Waypoints[0].Latitude, 10, MidpointRounding.AwayFromZero).ShouldBe(Math.Round(original.Waypoints[0].Latitude, 10, MidpointRounding.AwayFromZero));
        Math.Round(roundTripped.Waypoints[0].Longitude, 10, MidpointRounding.AwayFromZero).ShouldBe(Math.Round(original.Waypoints[0].Longitude, 10, MidpointRounding.AwayFromZero));
        roundTripped.Waypoints[0].Elevation.ShouldBe(original.Waypoints[0].Elevation);
        roundTripped.Tracks[0].Segments[0].Points[0].Extensions.ShouldNotBeNull();
        string rtXml = Encoding.UTF8.GetString(written);
        rtXml.ShouldContain("gpxtpx:hr",Shouldly.Case.Sensitive);
        rtXml.ShouldContain(">148<",Shouldly.Case.Sensitive);
        rtXml.ShouldContain("source=\"synthetic\"",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Streaming_TryReadNext_ReadsAllTopLevelItems()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(SampleGpx);
        using var ms = new MemoryStream(bytes);
        using var reader = new GpxReader(ms);
        var kinds = new List<GpxItemKind>();
        while (reader.TryReadNext(out GpxItem item))
            kinds.Add(item.Kind);

        kinds.ShouldBe([GpxItemKind.Metadata, GpxItemKind.Waypoint, GpxItemKind.Route, GpxItemKind.Track, GpxItemKind.Extensions]);
        reader.PointCount.ShouldBe(4);
    }
    [TestCase(90.001,0.0)]
    [TestCase(-90.001,0.0)]
    [TestCase(0.0,180.001)]
    [TestCase(0.0,-180.001)]
    [TestCase(double.NaN,0.0)]
    [TestCase(0.0,double.PositiveInfinity)]
    public void Read_RejectsOutOfBoundsOrNonFiniteLatLon(double lat, double lon)
    {
        string xml = $"<gpx version=\"1.1\" creator=\"t\" xmlns=\"{GpxConstants.NamespaceUri}\"><wpt lat=\"{lat.ToString(System.Globalization.CultureInfo.InvariantCulture)}\" lon=\"{lon.ToString(System.Globalization.CultureInfo.InvariantCulture)}\"/></gpx>";
        GpxException ex = ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(xml));
        ex.FailureKind.ShouldBe(GpxFailureKind.InvalidCoordinate);
    }
    [TestCase("NaN")]
    [TestCase("INF")]
    [TestCase("-Infinity")]
    public void Read_RejectsNonFiniteElevation(string ele)
    {
        string xml = $"<gpx version=\"1.1\" creator=\"t\" xmlns=\"{GpxConstants.NamespaceUri}\"><wpt lat=\"10\" lon=\"20\"><ele>{ele}</ele></wpt></gpx>";
        GpxException ex = ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(xml));
        ex.FailureKind.ShouldBe(GpxFailureKind.InvalidCoordinate);
    }

    [Test]
    public void Read_EnforcesConfiguredElevationBounds()
    {
        const string xml = "<gpx version=\"1.1\" creator=\"t\" xmlns=\"http://www.topografix.com/GPX/1/1\"><wpt lat=\"10\" lon=\"20\"><ele>9500</ele></wpt></gpx>";
        var options = new GpxOptions { MinElevation = -500, MaxElevation = 9000 };
        GpxException ex = ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(xml, options));
        ex.FailureKind.ShouldBe(GpxFailureKind.InvalidCoordinate);
    }

    [Test]
    public void Write_RejectsInvalidPoint()
    {
        var doc = new GpxDocument();
        doc.Waypoints.Add(new GpxPoint { Latitude = 95, Longitude = 0 });
        GpxException ex = ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxWriter.WriteToUtf8Bytes(doc));
        ex.FailureKind.ShouldBe(GpxFailureKind.InvalidCoordinate);
    }

    [Test]
    public void Read_RejectsDtdAndXxeFailClosed()
    {
        const string xxe = "<!DOCTYPE gpx [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><gpx version=\"1.1\" creator=\"&x;\" xmlns=\"http://www.topografix.com/GPX/1/1\"/>";
        GpxException ex = ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(xxe));
        ex.FailureKind.ShouldBe(GpxFailureKind.InvalidXml);
    }

    [Test]
    public void Read_RejectsWrongVersionAndMissingCreator()
    {
        const string badVer = "<gpx version=\"1.0\" creator=\"x\" xmlns=\"http://www.topografix.com/GPX/1/1\"/>";
        ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(badVer)).FailureKind.ShouldBe(GpxFailureKind.InvalidStructure);

        const string noCreator = "<gpx version=\"1.1\" xmlns=\"http://www.topografix.com/GPX/1/1\"/>";
        ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(noCreator)).FailureKind.ShouldBe(GpxFailureKind.InvalidStructure);
    }

    [Test]
    public void Read_EnforcesMaxPointsLimit()
    {
        const string xml = "<gpx version=\"1.1\" creator=\"t\" xmlns=\"http://www.topografix.com/GPX/1/1\"><wpt lat=\"1\" lon=\"2\"/><wpt lat=\"3\" lon=\"4\"/></gpx>";
        GpxException ex = ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(xml, new GpxOptions { MaxPoints = 1 }));
        ex.FailureKind.ShouldBe(GpxFailureKind.LimitExceeded);
    }

    [Test]
    public void Read_SkipsUnknownElementsWithoutTruncatingFollowingSiblings()
    {
        const string xml = """
            <gpx version="1.1" creator="t" xmlns="http://www.topografix.com/GPX/1/1">
              <unknown><nested/></unknown>
              <wpt lat="10" lon="20"><unknownField>x</unknownField><name>AfterUnknown</name></wpt>
              <wpt lat="11" lon="21"><name>Second</name></wpt>
            </gpx>
            """;
        GpxDocument doc = GpxReader.Read(xml);
        doc.Waypoints.Count.ShouldBe(2);
        doc.Waypoints[0].Name.ShouldBe("AfterUnknown");
        doc.Waypoints[1].Name.ShouldBe("Second");
    }

    [Test]
    public void RoundTrip_PreservesXmlEscapedText()
    {
        var doc = new GpxDocument { Creator = "A & B <\"C\">" };
        doc.Waypoints.Add(new GpxPoint { Latitude = 1, Longitude = 2, Name = "Tom & Jerry <Peak> \"1\"" });
        byte[] utf8 = GpxWriter.WriteToUtf8Bytes(doc);
        GpxDocument rt = GpxReader.Read(utf8);
        rt.Creator.ShouldBe(doc.Creator);
        rt.Waypoints[0].Name.ShouldBe(doc.Waypoints[0].Name);
    }

    [Test]
    public void WriteMetadata_RejectsInvertedBounds()
    {
        var doc = new GpxDocument
        {
            Metadata = new GpxMetadata
            {
                Bounds = new GpxBounds { MinLatitude = 50, MaxLatitude = 40, MinLongitude = -10, MaxLongitude = 10 },
            },
        };
        GpxException ex = ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxWriter.WriteToUtf8Bytes(doc));
        ex.FailureKind.ShouldBe(GpxFailureKind.InvalidCoordinate);
    }

    [Test]
    public void Read_AllowsMaxDepthAbove64()
    {
        var sb = new StringBuilder();
        sb.Append("<gpx version=\"1.1\" creator=\"t\" xmlns=\"http://www.topografix.com/GPX/1/1\"><extensions>");
        for (int i = 0; i < 70; i++) sb.Append("<d>");
        sb.Append("deep");
        for (int i = 0; i < 70; i++) sb.Append("</d>");
        sb.Append("</extensions></gpx>");
        GpxDocument doc = GpxReader.Read(sb.ToString(), new GpxOptions { MaxDepth = 100 });
        doc.Extensions.ShouldNotBeNull();
    }

    [Test]
    public void Read_TimestampParsing_UsesStrictXsdRulesAndNormalizesToUtc()
    {
        var expectedUtc = new DateTimeOffset(2026, 5, 1, 8, 0, 0, TimeSpan.Zero);
        foreach (string valid in new[]
        {
            "2026-05-01T08:00:00Z",
            "2026-05-01T10:00:00+02:00",
            "2026-05-01T08:00:00",
            " 2026-05-01T08:00:00Z ",
        })
        {
            string xml = $"<gpx version=\"1.1\" creator=\"t\" xmlns=\"http://www.topografix.com/GPX/1/1\"><metadata><time>{valid}</time></metadata></gpx>";
            GpxDocument doc = GpxReader.Read(xml);
            doc.Metadata!.Time.ShouldBe(expectedUtc);
            doc.Metadata.Time!.Value.Offset.ShouldBe(TimeSpan.Zero);
        }

        GpxDocument frac = GpxReader.Read("<gpx version=\"1.1\" creator=\"t\" xmlns=\"http://www.topografix.com/GPX/1/1\"><wpt lat=\"1\" lon=\"2\"><time>2026-05-01T08:00:00.1234567Z</time></wpt></gpx>");
        frac.Waypoints[0].Time.ShouldBe(expectedUtc.AddTicks(1234567));

        // Zoneless boundary timestamps succeed deterministically regardless of host timezone.
        foreach ((string boundary, DateTimeOffset expectedBoundary) in new[]
        {
            ("0001-01-01T00:00:00", new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            ("9999-12-31T23:59:59", new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero)),
        })
        {
            string xml = $"<gpx version=\"1.1\" creator=\"t\" xmlns=\"http://www.topografix.com/GPX/1/1\"><metadata><time>{boundary}</time></metadata></gpx>";
            GpxDocument doc = GpxReader.Read(xml);
            doc.Metadata!.Time.ShouldBe(expectedBoundary);
            doc.Metadata.Time!.Value.Offset.ShouldBe(TimeSpan.Zero);
        }

        foreach (string bad in new[]
        {
            "2024/01/02 12:00:00",
            "Jan 2, 2024",
            "2024-01-02 12:00:00",
            "2024-01-02 12:00:00Z",
            "02/01/2024",
            "Mon, 02 Jan 2024 12:00:00 GMT",
            "\u00A02026-05-01T08:00:00Z",
            "2026-05-01T08:00:00Z\u00A0",
            "2026-05-01T08:00:00+00:60",
            "2026-05-01T08:00:00+12:99",
            "2026-05-01T08:00:00+14:01",
        })
        {
            string xml = $"<gpx version=\"1.1\" creator=\"t\" xmlns=\"http://www.topografix.com/GPX/1/1\"><wpt lat=\"1\" lon=\"2\"><time>{bad}</time></wpt></gpx>";
            ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(xml)).FailureKind.ShouldBe(GpxFailureKind.InvalidValue);
        }
    }

    [Test]
    public void Write_LargeOutput_FlushesCorrectlyAndRespectsLeaveOpen()
    {
        var doc = new GpxDocument { Creator = "LargeTest" };
        for (int i = 0; i < 1200; i++)
        {
            doc.Waypoints.Add(new GpxPoint
            {
                Latitude = -45.0 + (i * 0.05),
                Longitude = -120.0 + (i * 0.1),
                Elevation = 100.5 + i,
                Name = $"Waypoint-{i:D4}",
            });
        }

        byte[] expected = GpxWriter.WriteToUtf8Bytes(doc);
        (expected.Length > 65536).ShouldBeTrue();

        using (var keepOpen = new MemoryStream())
        {
            GpxWriter.Write(keepOpen, doc, leaveOpen: true);
            keepOpen.CanWrite.ShouldBeTrue();
            keepOpen.ToArray().ShouldBe(expected);
        }

        var autoClose = new MemoryStream();
        GpxWriter.Write(autoClose, doc, leaveOpen: false);
        autoClose.CanWrite.ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => autoClose.WriteByte(0));
    }
}
