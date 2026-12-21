using System.Text;
using System.Text.Xml.Geospatial.Gpx;
using System.Text.Xml.Nodes;
using Xunit;

namespace SystemTextXml.Geospatial.Gpx.Tests;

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

    [Fact]
    public void RoundTrip_PreservesMetadataPointsRoutesTracksAndExtensions()
    {
        GpxDocument original = GpxReader.Read(SampleGpx);
        Assert.Equal("1.1", original.Version);
        Assert.Equal("STX-Test", original.Creator);
        Assert.NotNull(original.Metadata);
        Assert.Equal("Synthetic Ridge Loop", original.Metadata!.Name);
        Assert.Equal("Survey Team", original.Metadata.AuthorName);
        Assert.Single(original.Metadata.Links);
        Assert.NotNull(original.Metadata.Bounds);
        Assert.Single(original.Waypoints);
        Assert.Equal(45.1234, original.Waypoints[0].Latitude, 6);
        Assert.Equal(-121.7567, original.Waypoints[0].Longitude, 6);
        Assert.Equal(1842.5, original.Waypoints[0].Elevation);
        Assert.Equal(9, original.Waypoints[0].Satellites);
        Assert.Single(original.Routes);
        Assert.Single(original.Routes[0].Points);
        Assert.Single(original.Tracks);
        Assert.Equal(2, original.Tracks[0].Segments[0].Points.Count);

        XmlElementNode? tpExt = original.Tracks[0].Segments[0].Points[0].Extensions;
        Assert.NotNull(tpExt);
        Assert.Equal("extensions", tpExt!.LocalName);
        Assert.NotNull(original.Extensions);

        byte[] written = GpxWriter.WriteToUtf8Bytes(original);
        GpxDocument roundTripped = GpxReader.Read(written);
        Assert.Equal(original.Creator, roundTripped.Creator);
        Assert.Equal(original.Metadata.Name, roundTripped.Metadata!.Name);
        Assert.Equal(original.Waypoints[0].Latitude, roundTripped.Waypoints[0].Latitude, 10);
        Assert.Equal(original.Waypoints[0].Longitude, roundTripped.Waypoints[0].Longitude, 10);
        Assert.Equal(original.Waypoints[0].Elevation, roundTripped.Waypoints[0].Elevation);
        Assert.NotNull(roundTripped.Tracks[0].Segments[0].Points[0].Extensions);
        string rtXml = Encoding.UTF8.GetString(written);
        Assert.Contains("gpxtpx:hr", rtXml, StringComparison.Ordinal);
        Assert.Contains(">148<", rtXml, StringComparison.Ordinal);
        Assert.Contains("source=\"synthetic\"", rtXml, StringComparison.Ordinal);
    }

    [Fact]
    public void Streaming_TryReadNext_ReadsAllTopLevelItems()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(SampleGpx);
        using var ms = new MemoryStream(bytes);
        using var reader = new GpxReader(ms);
        var kinds = new List<GpxItemKind>();
        while (reader.TryReadNext(out GpxItem item))
            kinds.Add(item.Kind);

        Assert.Equal([GpxItemKind.Metadata, GpxItemKind.Waypoint, GpxItemKind.Route, GpxItemKind.Track, GpxItemKind.Extensions], kinds);
        Assert.Equal(4, reader.PointCount);
    }

    [Theory]
    [InlineData(90.001, 0.0)]
    [InlineData(-90.001, 0.0)]
    [InlineData(0.0, 180.001)]
    [InlineData(0.0, -180.001)]
    [InlineData(double.NaN, 0.0)]
    [InlineData(0.0, double.PositiveInfinity)]
    public void Read_RejectsOutOfBoundsOrNonFiniteLatLon(double lat, double lon)
    {
        string xml = $"<gpx version=\"1.1\" creator=\"t\" xmlns=\"{GpxConstants.NamespaceUri}\"><wpt lat=\"{lat.ToString(System.Globalization.CultureInfo.InvariantCulture)}\" lon=\"{lon.ToString(System.Globalization.CultureInfo.InvariantCulture)}\"/></gpx>";
        GpxException ex = Assert.Throws<GpxException>(() => GpxReader.Read(xml));
        Assert.Equal(GpxFailureKind.InvalidCoordinate, ex.FailureKind);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("INF")]
    [InlineData("-Infinity")]
    public void Read_RejectsNonFiniteElevation(string ele)
    {
        string xml = $"<gpx version=\"1.1\" creator=\"t\" xmlns=\"{GpxConstants.NamespaceUri}\"><wpt lat=\"10\" lon=\"20\"><ele>{ele}</ele></wpt></gpx>";
        GpxException ex = Assert.Throws<GpxException>(() => GpxReader.Read(xml));
        Assert.Equal(GpxFailureKind.InvalidCoordinate, ex.FailureKind);
    }

    [Fact]
    public void Read_EnforcesConfiguredElevationBounds()
    {
        const string xml = "<gpx version=\"1.1\" creator=\"t\" xmlns=\"http://www.topografix.com/GPX/1/1\"><wpt lat=\"10\" lon=\"20\"><ele>9500</ele></wpt></gpx>";
        var options = new GpxOptions { MinElevation = -500, MaxElevation = 9000 };
        GpxException ex = Assert.Throws<GpxException>(() => GpxReader.Read(xml, options));
        Assert.Equal(GpxFailureKind.InvalidCoordinate, ex.FailureKind);
    }

    [Fact]
    public void Write_RejectsInvalidPoint()
    {
        var doc = new GpxDocument();
        doc.Waypoints.Add(new GpxPoint { Latitude = 95, Longitude = 0 });
        GpxException ex = Assert.Throws<GpxException>(() => GpxWriter.WriteToUtf8Bytes(doc));
        Assert.Equal(GpxFailureKind.InvalidCoordinate, ex.FailureKind);
    }

    [Fact]
    public void Read_RejectsDtdAndXxeFailClosed()
    {
        const string xxe = "<!DOCTYPE gpx [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><gpx version=\"1.1\" creator=\"&x;\" xmlns=\"http://www.topografix.com/GPX/1/1\"/>";
        GpxException ex = Assert.Throws<GpxException>(() => GpxReader.Read(xxe));
        Assert.Equal(GpxFailureKind.InvalidXml, ex.FailureKind);
    }

    [Fact]
    public void Read_RejectsWrongVersionAndMissingCreator()
    {
        const string badVer = "<gpx version=\"1.0\" creator=\"x\" xmlns=\"http://www.topografix.com/GPX/1/1\"/>";
        Assert.Equal(GpxFailureKind.InvalidStructure, Assert.Throws<GpxException>(() => GpxReader.Read(badVer)).FailureKind);

        const string noCreator = "<gpx version=\"1.1\" xmlns=\"http://www.topografix.com/GPX/1/1\"/>";
        Assert.Equal(GpxFailureKind.InvalidStructure, Assert.Throws<GpxException>(() => GpxReader.Read(noCreator)).FailureKind);
    }

    [Fact]
    public void Read_EnforcesMaxPointsLimit()
    {
        const string xml = "<gpx version=\"1.1\" creator=\"t\" xmlns=\"http://www.topografix.com/GPX/1/1\"><wpt lat=\"1\" lon=\"2\"/><wpt lat=\"3\" lon=\"4\"/></gpx>";
        GpxException ex = Assert.Throws<GpxException>(() => GpxReader.Read(xml, new GpxOptions { MaxPoints = 1 }));
        Assert.Equal(GpxFailureKind.LimitExceeded, ex.FailureKind);
    }

    [Fact]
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
        Assert.Equal(2, doc.Waypoints.Count);
        Assert.Equal("AfterUnknown", doc.Waypoints[0].Name);
        Assert.Equal("Second", doc.Waypoints[1].Name);
    }

    [Fact]
    public void RoundTrip_PreservesXmlEscapedText()
    {
        var doc = new GpxDocument { Creator = "A & B <\"C\">" };
        doc.Waypoints.Add(new GpxPoint { Latitude = 1, Longitude = 2, Name = "Tom & Jerry <Peak> \"1\"" });
        byte[] utf8 = GpxWriter.WriteToUtf8Bytes(doc);
        GpxDocument rt = GpxReader.Read(utf8);
        Assert.Equal(doc.Creator, rt.Creator);
        Assert.Equal(doc.Waypoints[0].Name, rt.Waypoints[0].Name);
    }

    [Fact]
    public void WriteMetadata_RejectsInvertedBounds()
    {
        var doc = new GpxDocument
        {
            Metadata = new GpxMetadata
            {
                Bounds = new GpxBounds { MinLatitude = 50, MaxLatitude = 40, MinLongitude = -10, MaxLongitude = 10 },
            },
        };
        GpxException ex = Assert.Throws<GpxException>(() => GpxWriter.WriteToUtf8Bytes(doc));
        Assert.Equal(GpxFailureKind.InvalidCoordinate, ex.FailureKind);
    }

    [Fact]
    public void Read_AllowsMaxDepthAbove64()
    {
        var sb = new StringBuilder();
        sb.Append("<gpx version=\"1.1\" creator=\"t\" xmlns=\"http://www.topografix.com/GPX/1/1\"><extensions>");
        for (int i = 0; i < 70; i++) sb.Append("<d>");
        sb.Append("deep");
        for (int i = 0; i < 70; i++) sb.Append("</d>");
        sb.Append("</extensions></gpx>");
        GpxDocument doc = GpxReader.Read(sb.ToString(), new GpxOptions { MaxDepth = 100 });
        Assert.NotNull(doc.Extensions);
    }

    [Fact]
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
            Assert.Equal(expectedUtc, doc.Metadata!.Time);
            Assert.Equal(TimeSpan.Zero, doc.Metadata.Time!.Value.Offset);
        }

        GpxDocument frac = GpxReader.Read("<gpx version=\"1.1\" creator=\"t\" xmlns=\"http://www.topografix.com/GPX/1/1\"><wpt lat=\"1\" lon=\"2\"><time>2026-05-01T08:00:00.1234567Z</time></wpt></gpx>");
        Assert.Equal(expectedUtc.AddTicks(1234567), frac.Waypoints[0].Time);

        // Zoneless boundary timestamps succeed deterministically regardless of host timezone.
        foreach ((string boundary, DateTimeOffset expectedBoundary) in new[]
        {
            ("0001-01-01T00:00:00", new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            ("9999-12-31T23:59:59", new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero)),
        })
        {
            string xml = $"<gpx version=\"1.1\" creator=\"t\" xmlns=\"http://www.topografix.com/GPX/1/1\"><metadata><time>{boundary}</time></metadata></gpx>";
            GpxDocument doc = GpxReader.Read(xml);
            Assert.Equal(expectedBoundary, doc.Metadata!.Time);
            Assert.Equal(TimeSpan.Zero, doc.Metadata.Time!.Value.Offset);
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
            Assert.Equal(GpxFailureKind.InvalidValue, Assert.Throws<GpxException>(() => GpxReader.Read(xml)).FailureKind);
        }
    }

    [Fact]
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
        Assert.True(expected.Length > 65536);

        using (var keepOpen = new MemoryStream())
        {
            GpxWriter.Write(keepOpen, doc, leaveOpen: true);
            Assert.True(keepOpen.CanWrite);
            Assert.Equal(expected, keepOpen.ToArray());
        }

        var autoClose = new MemoryStream();
        GpxWriter.Write(autoClose, doc, leaveOpen: false);
        Assert.False(autoClose.CanWrite);
        Assert.Throws<ObjectDisposedException>(() => autoClose.WriteByte(0));
    }
}
