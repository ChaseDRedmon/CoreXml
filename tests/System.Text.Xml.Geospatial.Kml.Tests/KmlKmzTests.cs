using System.IO.Compression;
using System.Text;
using System.Text.Xml.Geospatial.Kml;
using System.Text.Xml.Linking;
using Xunit;

namespace SystemTextXml.Geospatial.Kml.Tests;

public sealed class KmlKmzTests
{
    private const string SampleKml = """
        <?xml version="1.0" encoding="utf-8"?>
        <kml xmlns="http://www.opengis.net/kml/2.2" xmlns:gx="http://www.google.com/kml/ext/2.2" hint="target=earth">
          <Document id="doc-1">
            <name>Synthetic KML</name>
            <Folder id="fld-1">
              <name>Layer</name>
              <Placemark id="pm-1">
                <name>Peak</name>
                <ExtendedData>
                  <Data name="elevation_class"><displayName>Class</displayName><value>alpine</value></Data>
                </ExtendedData>
                <Point><coordinates>-121.7567,45.1234,1842.5</coordinates></Point>
              </Placemark>
              <Placemark id="pm-2">
                <name>Poly</name>
                <Polygon>
                  <outerBoundaryIs>
                    <LinearRing><coordinates>-122,45 -121,45 -121,46 -122,46 -122,45</coordinates></LinearRing>
                  </outerBoundaryIs>
                </Polygon>
              </Placemark>
              <Placemark id="pm-3">
                <name>GxTrack</name>
                <gx:Track>
                  <gx:altitudeMode>clampToSeaFloor</gx:altitudeMode>
                  <when>2026-05-01T08:00:00Z</when>
                  <when>2026-05-01T08:05:00Z</when>
                  <gx:coord>-121.75 45.12 1800</gx:coord>
                  <gx:coord>-121.74 45.13 1850</gx:coord>
                </gx:Track>
              </Placemark>
            </Folder>
          </Document>
        </kml>
        """;

    [Fact]
    public void Kml_RoundTrip_PreservesFeaturesPolygonAndGxTrack()
    {
        KmlDocument doc = KmlReader.Read(SampleKml);
        Assert.Equal("target=earth", doc.Hint);
        KmlContainer root = Assert.IsType<KmlContainer>(doc.Feature);
        Assert.True(root.IsDocument);
        KmlContainer folder = Assert.IsType<KmlContainer>(root.Features[0]);
        Assert.Equal(3, folder.Features.Count);

        var pmTrack = Assert.IsType<KmlPlacemark>(folder.Features[2]);
        var gxTrack = Assert.IsType<KmlGxTrack>(pmTrack.Geometry);
        Assert.True(gxTrack.IsGxAltitudeMode);
        Assert.Equal("clampToSeaFloor", gxTrack.AltitudeMode);
        Assert.Equal(2, gxTrack.Coordinates.Count);

        byte[] written = KmlWriter.WriteToUtf8Bytes(doc);
        KmlDocument rt = KmlReader.Read(written);
        KmlContainer rtRoot = Assert.IsType<KmlContainer>(rt.Feature);
        var rtFolder = Assert.IsType<KmlContainer>(rtRoot.Features[0]);
        var rtPm1 = Assert.IsType<KmlPlacemark>(rtFolder.Features[0]);
        Assert.Equal("alpine", rtPm1.ExtendedData[0].Value);
        var rtPt = Assert.IsType<KmlPoint>(rtPm1.Geometry);
        Assert.Equal(-121.7567, rtPt.Coordinate.Longitude, 6);
        Assert.Equal(45.1234, rtPt.Coordinate.Latitude, 6);
        Assert.Equal(1842.5, rtPt.Coordinate.Altitude);
    }

    [Fact]
    public void NetworkLink_DeniedByDefault_PreventsSsrf()
    {
        const string ssrfKml = """
            <kml xmlns="http://www.opengis.net/kml/2.2">
              <NetworkLink>
                <name>Evil</name>
                <Link><href>http://169.254.169.254/latest/meta-data/</href></Link>
              </NetworkLink>
            </kml>
            """;

        KmlException ex = Assert.Throws<KmlException>(() => KmlReader.Read(ssrfKml));
        Assert.Equal(KmlFailureKind.NetworkLinkDenied, ex.FailureKind);
    }

    [Fact]
    public void NetworkLink_AllowlistedPolicy_AllowsOnlyAllowlistedHost()
    {
        using var allowlist = new AllowlistedLinkResolverPolicy(allowedHosts: ["tiles.example.com"]);
        var options = new KmlOptions { LinkPolicy = new KmlLinkPolicy(allowlist) };

        const string allowedKml = """
            <kml xmlns="http://www.opengis.net/kml/2.2">
              <NetworkLink><Link><href>https://tiles.example.com/layer.kml</href></Link></NetworkLink>
            </kml>
            """;
        KmlDocument doc = KmlReader.Read(allowedKml, options);
        var net = Assert.IsType<KmlNetworkLink>(doc.Feature);
        Assert.Equal("https://tiles.example.com/layer.kml", net.Href);

        const string blockedMetadata = """
            <kml xmlns="http://www.opengis.net/kml/2.2">
              <NetworkLink><Link><href>http://127.0.0.1/admin</href></Link></NetworkLink>
            </kml>
            """;
        Assert.Equal(KmlFailureKind.NetworkLinkDenied, Assert.Throws<KmlException>(() => KmlReader.Read(blockedMetadata, options)).FailureKind);
    }

    [Fact]
    public void NetworkLink_AllowsSameDocumentFragment()
    {
        const string kml = """
            <kml xmlns="http://www.opengis.net/kml/2.2">
              <NetworkLink><Link><href>#local-layer</href></Link></NetworkLink>
            </kml>
            """;
        KmlDocument doc = KmlReader.Read(kml);
        Assert.Equal("#local-layer", Assert.IsType<KmlNetworkLink>(doc.Feature).Href);
    }

    [Fact]
    public void Kmz_RoundTrip_SelectsDocKmlAndResources()
    {
        KmlDocument doc = KmlReader.Read(SampleKml);
        byte[] iconBytes = [0x89, 0x50, 0x4E, 0x47, 0x01, 0x02];
        using var ms = new MemoryStream();
        using (KmzPackageWriter writer = KmzPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteMainKml(doc);
            writer.AddResource("files/icon.png", iconBytes);
            writer.Finish();
        }

        ms.Position = 0;
        using KmzPackageReader reader = KmzPackageReader.Open(ms, leaveOpen: true);
        Assert.Equal("doc.kml", reader.MainKmlEntryPath);
        KmlDocument readBack = reader.ReadMainKml();
        Assert.IsType<KmlContainer>(readBack.Feature);
        Assert.Equal(iconBytes, reader.TryReadResourceBytes("files/icon.png"));
    }

    [Fact]
    public void Kmz_RejectsZipSlipDuplicateSymlinkAndCompressionBomb()
    {
        // 1. ZIP-slip
        using (var slipStream = CreateZip(("doc.kml", Encoding.UTF8.GetBytes("<kml xmlns=\"http://www.opengis.net/kml/2.2\"/>"), 0), ("../evil.txt", "x"u8.ToArray(), 0)))
        {
            Assert.Equal(KmlFailureKind.InvalidArchive, Assert.Throws<KmlException>(() => KmzPackageReader.Open(slipStream)).FailureKind);
        }

        // 2. Duplicate entry
        using (var dupStream = CreateZip(("doc.kml", "<kml xmlns=\"http://www.opengis.net/kml/2.2\"/>"u8.ToArray(), 0), ("doc.kml", "<kml xmlns=\"http://www.opengis.net/kml/2.2\"/>"u8.ToArray(), 0)))
        {
            Assert.Equal(KmlFailureKind.InvalidArchive, Assert.Throws<KmlException>(() => KmzPackageReader.Open(dupStream)).FailureKind);
        }

        // 3. Symlink entry (Unix S_IFLNK = 0xA000 shifted by 16)
        const uint symlinkAttr = 0xA000u << 16;
        using (var symStream = CreateZip(("doc.kml", "<kml xmlns=\"http://www.opengis.net/kml/2.2\"/>"u8.ToArray(), 0), ("link", "/etc/passwd"u8.ToArray(), symlinkAttr)))
        {
            Assert.Equal(KmlFailureKind.InvalidArchive, Assert.Throws<KmlException>(() => KmzPackageReader.Open(symStream)).FailureKind);
        }

        // 4. Compression-ratio bomb
        byte[] zeros = new byte[256 * 1024];
        using (var bombStream = CreateZip(("doc.kml", zeros, 0)))
        {
            var opts = new KmzPackageOptions
            {
                ZipLimits = new System.Text.Xml.Packaging.Zip.XmlZipPackageLimits
                {
                    MaxCompressionRatio = 5.0,
                    MaxEntryBytes = 1024 * 1024,
                    MaxTotalBytes = 1024 * 1024,
                },
            };
            using KmzPackageReader kmz = KmzPackageReader.Open(bombStream, opts);
            Assert.Equal(KmlFailureKind.InvalidArchive, Assert.Throws<KmlException>(() => kmz.ReadMainKml()).FailureKind);
        }
    }

    [Fact]
    public void Kml_RejectsDtdAndOutOfBoundsCoordinates()
    {
        const string dtd = "<!DOCTYPE kml><kml xmlns=\"http://www.opengis.net/kml/2.2\"/>";
        Assert.Equal(KmlFailureKind.InvalidXml, Assert.Throws<KmlException>(() => KmlReader.Read(dtd)).FailureKind);

        const string badCoord = "<kml xmlns=\"http://www.opengis.net/kml/2.2\"><Placemark><Point><coordinates>190,10</coordinates></Point></Placemark></kml>";
        Assert.Equal(KmlFailureKind.InvalidCoordinate, Assert.Throws<KmlException>(() => KmlReader.Read(badCoord)).FailureKind);
    }

    [Fact]
    public void NetworkLink_RejectsDuplicateLinkHrefAndWhitespaceOnlyHref()
    {
        const string dupLink = """
            <kml xmlns="http://www.opengis.net/kml/2.2">
              <NetworkLink>
                <Link><href>http://169.254.169.254/latest/meta-data/</href></Link>
                <Link><href>#local</href></Link>
              </NetworkLink>
            </kml>
            """;
        Assert.Equal(KmlFailureKind.NetworkLinkDenied, Assert.Throws<KmlException>(() => KmlReader.Read(dupLink)).FailureKind);

        const string dupHref = """
            <kml xmlns="http://www.opengis.net/kml/2.2">
              <NetworkLink>
                <Link>
                  <href>http://169.254.169.254/</href>
                  <href>#local</href>
                </Link>
              </NetworkLink>
            </kml>
            """;
        Assert.Equal(KmlFailureKind.NetworkLinkDenied, Assert.Throws<KmlException>(() => KmlReader.Read(dupHref)).FailureKind);

        const string dupAllowedLinks = """
            <kml xmlns="http://www.opengis.net/kml/2.2">
              <NetworkLink>
                <Link><href>#a</href></Link>
                <Link><href>#b</href></Link>
              </NetworkLink>
            </kml>
            """;
        Assert.Equal(KmlFailureKind.InvalidStructure, Assert.Throws<KmlException>(() => KmlReader.Read(dupAllowedLinks)).FailureKind);

        const string wsHref = """
            <kml xmlns="http://www.opengis.net/kml/2.2">
              <NetworkLink><Link><href>   </href></Link></NetworkLink>
            </kml>
            """;
        Assert.Equal(KmlFailureKind.InvalidStructure, Assert.Throws<KmlException>(() => KmlReader.Read(wsHref)).FailureKind);
    }

    private sealed class StubLinkResolver : IXmlLinkResolver
    {
        public bool TryResolve(XmlLinkRequest request, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out XmlLinkResource? resource)
        {
            resource = null;
            return false;
        }

        public ValueTask<XmlLinkResource?> ResolveAsync(XmlLinkRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<XmlLinkResource?>(null);
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("data:text/xml,<kml/>")]
    [InlineData("javascript:alert(1)")]
    public void NetworkLink_RejectsProhibitedSchemesEvenWithCustomResolver(string href)
    {
        var policy = new KmlLinkPolicy(new StubLinkResolver());
        Assert.False(policy.Evaluate(href).IsAllowed);
        string kml = $"<kml xmlns=\"http://www.opengis.net/kml/2.2\"><NetworkLink><Link><href>{href.Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal)}</href></Link></NetworkLink></kml>";
        Assert.Equal(KmlFailureKind.NetworkLinkDenied, Assert.Throws<KmlException>(() => KmlReader.Read(kml, new KmlOptions { LinkPolicy = policy })).FailureKind);
    }

    [Fact]
    public void Kml_SkipsUnknownElementsWithoutTruncatingFeatures()
    {
        const string kml = """
            <kml xmlns="http://www.opengis.net/kml/2.2">
              <Document>
                <UnknownTag><Inner/></UnknownTag>
                <Placemark><name>First</name><Point><coordinates>1,2</coordinates></Point></Placemark>
                <Placemark><name>Second</name><Point><coordinates>3,4</coordinates></Point></Placemark>
              </Document>
            </kml>
            """;
        KmlDocument doc = KmlReader.Read(kml);
        KmlContainer root = Assert.IsType<KmlContainer>(doc.Feature);
        Assert.Equal(2, root.Features.Count);
        Assert.Equal("Second", root.Features[1].Name);
    }

    [Fact]
    public void KmlWriter_LargeOutput_FlushesCorrectlyAndRespectsLeaveOpen()
    {
        var root = new KmlContainer(isDocument: true) { Name = "LargeKml" };
        for (int i = 0; i < 700; i++)
        {
            root.Features.Add(new KmlPlacemark
            {
                Id = $"pm-{i:D4}",
                Name = $"Point & Label {i:D4}",
                Geometry = new KmlPoint { Coordinate = new KmlCoordinate(-120.0 + (i * 0.1), -40.0 + (i * 0.05), 10.25 + i) },
            });
        }

        var doc = new KmlDocument { Feature = root };
        byte[] expected = KmlWriter.WriteToUtf8Bytes(doc);
        Assert.True(expected.Length > 65536);

        using (var keepOpen = new MemoryStream())
        {
            KmlWriter.Write(keepOpen, doc, leaveOpen: true);
            Assert.True(keepOpen.CanWrite);
            Assert.Equal(expected, keepOpen.ToArray());
        }

        var autoClose = new MemoryStream();
        KmlWriter.Write(autoClose, doc, leaveOpen: false);
        Assert.False(autoClose.CanWrite);
        Assert.Throws<ObjectDisposedException>(() => autoClose.WriteByte(0));
    }

    [Fact]
    public void KmlReader_ReadSpanAndString_MatchStreamParityAndLimits()
    {
        string escapedKml = SampleKml.Replace("Peak", "Peak &amp; &lt;Summit&gt;", StringComparison.Ordinal);
        byte[] utf8 = Encoding.UTF8.GetBytes(escapedKml);

        using var ms = new MemoryStream(utf8, writable: false);
        KmlDocument fromStream = KmlReader.Read(ms);
        KmlDocument fromSpan = KmlReader.Read(utf8.AsSpan());
        KmlDocument fromString = KmlReader.Read(escapedKml);

        foreach (KmlDocument doc in new[] { fromSpan, fromString })
        {
            Assert.Equal(fromStream.Hint, doc.Hint);
            var root = Assert.IsType<KmlContainer>(doc.Feature);
            var folder = Assert.IsType<KmlContainer>(root.Features[0]);
            var pm1 = Assert.IsType<KmlPlacemark>(folder.Features[0]);
            Assert.Equal("Peak & <Summit>", pm1.Name);
            Assert.Equal("alpine", pm1.ExtendedData[0].Value);
            var pt = Assert.IsType<KmlPoint>(pm1.Geometry);
            Assert.Equal(-121.7567, pt.Coordinate.Longitude, 6);
            var track = Assert.IsType<KmlGxTrack>(Assert.IsType<KmlPlacemark>(folder.Features[2]).Geometry);
            Assert.Equal(2, track.Coordinates.Count);
        }

        byte[] dtdUtf8 = Encoding.UTF8.GetBytes("<!DOCTYPE kml><kml xmlns=\"http://www.opengis.net/kml/2.2\"/>");
        Assert.Equal(KmlFailureKind.InvalidXml, Assert.Throws<KmlException>(() => KmlReader.Read(dtdUtf8.AsSpan())).FailureKind);
        Assert.Equal(KmlFailureKind.InvalidXml, Assert.Throws<KmlException>(() => KmlReader.Read(Encoding.UTF8.GetString(dtdUtf8))).FailureKind);

        Assert.Equal(KmlFailureKind.InvalidXml, Assert.Throws<KmlException>(() => KmlReader.Read(utf8.AsSpan(), new KmlOptions { MaxDepth = 2 })).FailureKind);
        Assert.Equal(KmlFailureKind.LimitExceeded, Assert.Throws<KmlException>(() => KmlReader.Read(utf8.AsSpan(), new KmlOptions { MaxFeatures = 2 })).FailureKind);
        Assert.Equal(KmlFailureKind.LimitExceeded, Assert.Throws<KmlException>(() => KmlReader.Read(utf8.AsSpan(), new KmlOptions { MaxCoordinates = 2 })).FailureKind);
        Assert.Equal(KmlFailureKind.InvalidXml, Assert.Throws<KmlException>(() => KmlReader.Read(ReadOnlySpan<byte>.Empty)).FailureKind);
        Assert.Equal(KmlFailureKind.InvalidXml, Assert.Throws<KmlException>(() => KmlReader.Read(string.Empty)).FailureKind);
    }

    private sealed class FaultingWriteStream(bool throwOnWrite = false, bool throwOnFlush = false) : Stream
    {
        public int WriteCalls { get; private set; }
        public int FlushCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public bool Disposed => DisposeCalls > 0;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !Disposed;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
            FlushCalls++;
            if (throwOnFlush)
                throw new IOException("Simulated flush failure.");
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            WriteCalls++;
            if (throwOnWrite)
                throw new IOException("Simulated write failure.");
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                DisposeCalls++;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void KmlWriter_InvalidOptionsAndFaultingFlushOrWrite_CleansUpStreamAndIsIdempotent()
    {
        using (var stream = new FaultingWriteStream())
        {
            Assert.Throws<InvalidOperationException>(() => new KmlWriter(stream, new KmlOptions { MaxDepth = 0 }, leaveOpen: false));
            Assert.Throws<InvalidOperationException>(() => new KmlWriter(stream, new KmlOptions { MaxDocumentBytes = 0 }, leaveOpen: false));
            Assert.Equal(0, stream.WriteCalls);
            Assert.Equal(0, stream.FlushCalls);
            Assert.False(stream.Disposed);
        }

        var doc = new KmlDocument
        {
            Feature = new KmlPlacemark
            {
                Name = "FaultTest",
                Geometry = new KmlPoint { Coordinate = new KmlCoordinate(-122.0, 45.0) },
            },
        };

        // Flush throws IOException with leaveOpen: false -> closes stream and double-dispose is idempotent.
        using (var ownedFlush = new FaultingWriteStream(throwOnFlush: true))
        {
            var writer = new KmlWriter(ownedFlush, leaveOpen: false);
            Assert.Throws<IOException>(() => writer.WriteDocument(doc));
            writer.Dispose();
            Assert.True(ownedFlush.Disposed);
            Assert.Equal(1, ownedFlush.DisposeCalls);
            writer.Dispose();
            Assert.Equal(1, ownedFlush.DisposeCalls);
        }

        using (var staticFlush = new FaultingWriteStream(throwOnFlush: true))
        {
            Assert.Throws<IOException>(() => KmlWriter.Write(staticFlush, doc, leaveOpen: false));
            Assert.True(staticFlush.Disposed);
            Assert.Equal(1, staticFlush.DisposeCalls);
        }

        using (var borrowedFlush = new FaultingWriteStream(throwOnFlush: true))
        {
            Assert.Throws<IOException>(() => KmlWriter.Write(borrowedFlush, doc, leaveOpen: true));
            Assert.False(borrowedFlush.Disposed);
            Assert.Equal(0, borrowedFlush.DisposeCalls);
        }

        // Write throws IOException with leaveOpen: false -> still returns pooled buffer and closes stream.
        using (var ownedWrite = new FaultingWriteStream(throwOnWrite: true))
        {
            var writer = new KmlWriter(ownedWrite, leaveOpen: false);
            Assert.Throws<IOException>(() => writer.WriteDocument(doc));
            Assert.Throws<IOException>(() => writer.Dispose());
            Assert.True(ownedWrite.Disposed);
            Assert.Equal(1, ownedWrite.DisposeCalls);
            writer.Dispose();
            Assert.Equal(1, ownedWrite.DisposeCalls);
        }

        using (var borrowedWrite = new FaultingWriteStream(throwOnWrite: true))
        {
            Assert.Throws<IOException>(() => KmlWriter.Write(borrowedWrite, doc, leaveOpen: true));
            Assert.False(borrowedWrite.Disposed);
            Assert.Equal(0, borrowedWrite.DisposeCalls);
        }
    }

    [Fact]
    public void KmlReader_SpanAndStream_EnforceMaxSingleTokenBytesParity()
    {
        const int maxTokenBytes = 16 * 1024 * 1024;
        const string rootSelfClosing = "<kml xmlns=\"http://www.opengis.net/kml/2.2\"/>";

        static byte[] BuildPayload(ReadOnlySpan<byte> prefix, byte fill, int fillCount, ReadOnlySpan<byte> suffix)
        {
            byte[] data = new byte[prefix.Length + fillCount + suffix.Length];
            prefix.CopyTo(data);
            data.AsSpan(prefix.Length, fillCount).Fill(fill);
            suffix.CopyTo(data.AsSpan(prefix.Length + fillCount));
            return data;
        }

        static void AssertSpanAndStreamRejectLimit(byte[] payload)
        {
            KmlException spanEx = Assert.Throws<KmlException>(() => KmlReader.Read(payload.AsSpan()));
            Assert.Equal(KmlFailureKind.LimitExceeded, spanEx.FailureKind);

            using var ms = new MemoryStream(payload, writable: false);
            KmlException streamEx = Assert.Throws<KmlException>(() => KmlReader.Read(ms));
            Assert.Equal(KmlFailureKind.LimitExceeded, streamEx.FailureKind);
        }

        // 1. Oversized comment (> 16 MiB)
        AssertSpanAndStreamRejectLimit(BuildPayload("<!--"u8, (byte)'c', maxTokenBytes, Encoding.UTF8.GetBytes("-->" + rootSelfClosing)));

        // 2. Oversized processing instruction (> 16 MiB)
        AssertSpanAndStreamRejectLimit(BuildPayload("<?pi "u8, (byte)'p', maxTokenBytes, Encoding.UTF8.GetBytes("?>" + rootSelfClosing)));

        // 3. Multi-attribute start tag where value length <= 16 MiB but full attribute token exceeds 16 MiB
        AssertSpanAndStreamRejectLimit(BuildPayload("<kml xmlns=\"http://www.opengis.net/kml/2.2\" a=\""u8, (byte)'v', maxTokenBytes - 2, "\" b=\"2\"/>"u8));

        // 4. Multi-attribute start tag with > 16 MiB inter-attribute whitespace (tiny attribute names/values)
        AssertSpanAndStreamRejectLimit(BuildPayload("<kml xmlns=\"http://www.opengis.net/kml/2.2\" a=\"1\""u8, (byte)' ', maxTokenBytes, "b=\"2\"/>"u8));

        // 5. Two consecutive 9 MiB comments (each <= 16 MiB, combined 18 MiB) must succeed on both span and stream paths
        const int nineMiB = 9 * 1024 * 1024;
        byte[] twoComments = new byte[4 + nineMiB + 3 + 4 + nineMiB + 3 + rootSelfClosing.Length];
        int pos = 0;
        "<!--"u8.CopyTo(twoComments.AsSpan(pos)); pos += 4;
        twoComments.AsSpan(pos, nineMiB).Fill((byte)'a'); pos += nineMiB;
        "-->"u8.CopyTo(twoComments.AsSpan(pos)); pos += 3;
        "<!--"u8.CopyTo(twoComments.AsSpan(pos)); pos += 4;
        twoComments.AsSpan(pos, nineMiB).Fill((byte)'b'); pos += nineMiB;
        "-->"u8.CopyTo(twoComments.AsSpan(pos)); pos += 3;
        Encoding.UTF8.GetBytes(rootSelfClosing).CopyTo(twoComments.AsSpan(pos));

        Assert.NotNull(KmlReader.Read(twoComments.AsSpan()));
        using var twoCommentsStream = new MemoryStream(twoComments, writable: false);
        Assert.NotNull(KmlReader.Read(twoCommentsStream));
    }

    private static MemoryStream CreateZip(params (string Name, byte[] Data, uint ExternalAttributes)[] entries)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] data, uint attrs) in entries)
            {
                ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.SmallestSize);
                if (attrs != 0)
                    entry.ExternalAttributes = unchecked((int)attrs);
                using Stream s = entry.Open();
                s.Write(data);
            }
        }
        ms.Position = 0;
        return ms;
    }
}
