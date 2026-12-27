using System.Text;
using CoreXml.Catalogs;
using CoreXml.Dom;
using CoreXml.Geospatial.Gml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Geospatial.Gml.Tests;

public sealed class GmlTests
{
    private sealed class ByteByByteStream(byte[] data, int maxChunk) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int rem = data.Length - _pos;
            if (rem <= 0)
                return 0;
            int n = Math.Min(Math.Min(rem, count), maxChunk);
            Array.Copy(data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class SyntheticPosListStream(int coordCount) : Stream
    {
        private static readonly byte[] Header = Encoding.UTF8.GetBytes("<gml:LineString xmlns:gml=\"http://www.opengis.net/gml/3.2\" srsName=\"EPSG:4326\" srsDimension=\"2\"><gml:posList>");
        private static readonly byte[] CoordBlock = BuildCoordBlock();
        private static readonly byte[] Footer = Encoding.UTF8.GetBytes("</gml:posList></gml:LineString>");

        private readonly long _totalCoordBytes = (long)coordCount * CoordBlock.Length / 100;
        private int _phase;
        private long _pos;

        private static byte[] BuildCoordBlock()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < 100; i++)
                sb.Append("45.123456 -121.654321 ");
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int written = 0;
            while (written < count && _phase < 3)
            {
                if (_phase == 0)
                {
                    int n = Math.Min(count - written, Header.Length - (int)_pos);
                    Buffer.BlockCopy(Header, (int)_pos, buffer, offset + written, n);
                    written += n;
                    _pos += n;
                    if (_pos == Header.Length) { _phase = 1; _pos = 0; }
                }
                else if (_phase == 1)
                {
                    long rem = _totalCoordBytes - _pos;
                    if (rem <= 0) { _phase = 2; _pos = 0; continue; }
                    int blockOffset = (int)(_pos % CoordBlock.Length);
                    int n = (int)Math.Min(Math.Min(count - written, rem), CoordBlock.Length - blockOffset);
                    Buffer.BlockCopy(CoordBlock, blockOffset, buffer, offset + written, n);
                    written += n;
                    _pos += n;
                }
                else
                {
                    int n = Math.Min(count - written, Footer.Length - (int)_pos);
                    Buffer.BlockCopy(Footer, (int)_pos, buffer, offset + written, n);
                    written += n;
                    _pos += n;
                    if (_pos == Footer.Length) { _phase = 3; _pos = 0; }
                }
            }
            return written;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    [TestCase(1)]
    [TestCase(3)]
    [TestCase(7)]
    public void ChunkDecoder_HandlesSplitTokensAcrossArbitraryBoundaries(int chunkSize)
    {
        byte[] raw = Encoding.UTF8.GetBytes("  -122.4194 37.7749 1.25e-4\t-3.5e+2\n0.0 90.0  ");
        double[] expected = [-122.4194, 37.7749, 1.25e-4, -3.5e+2, 0.0, 90.0];

        var decoder = new GmlPosListChunkDecoder();
        var actual = new List<double>();
        Span<double> dest = stackalloc double[16];
        int pos = 0;
        while (pos < raw.Length)
        {
            int len = Math.Min(chunkSize, raw.Length - pos);
            ReadOnlySpan<byte> slice = raw.AsSpan(pos, len);
            int offset = 0;
            while (offset < slice.Length)
            {
                decoder.Decode(slice[offset..], isFinalBlock: false, dest, out int consumed, out int wrote);
                for (int i = 0; i < wrote; i++)
                    actual.Add(dest[i]);
                offset += consumed;
                if (consumed == 0)
                    break;
            }
            pos += len;
        }

        if (decoder.TryFlushFinal(out double tail))
            actual.Add(tail);

        actual.Count.ShouldBe(expected.Length);
        for (int i = 0; i < expected.Length; i++)
            Math.Round(actual[i], 10, MidpointRounding.AwayFromZero).ShouldBe(Math.Round(expected[i], 10, MidpointRounding.AwayFromZero));
    }

    [Test]
    public void StreamReader_ParsesPosListAcrossSmallBufferRefills_AndValidatesSrsMetadata()
    {
        const string xml = """
            <gml:LineString xmlns:gml="http://www.opengis.net/gml/3.2" srsName="urn:ogc:def:crs:EPSG::4326" srsDimension="3" axisLabels="lat lon h" uomLabels="deg deg m">
              <gml:posList count="2">45.123456 -121.654321 1500.5 45.234567 -121.543210 1.6e3</gml:posList>
            </gml:LineString>
            """;

        using var stream = new ByteByByteStream(Encoding.UTF8.GetBytes(xml), maxChunk: 3);
        using var reader = new GmlCoordinateStreamReader(stream, bufferSize: 256);
        reader.MoveNextPosList().ShouldBeTrue();
        reader.CurrentSrs.SrsName.ShouldBe("urn:ogc:def:crs:EPSG::4326");
        reader.CurrentSrs.SrsDimension.ShouldBe(3);
        reader.CurrentSrs.AxisLabels.ShouldBe(["lat", "lon", "h"]);
        reader.CurrentSrs.UomLabels.ShouldBe(["deg", "deg", "m"]);
        reader.CurrentSrs.Count.ShouldBe(2);

        var values = new List<double>();
        Span<double> buf = stackalloc double[4];
        int n;
        while ((n = reader.ReadDoubles(buf)) > 0)
        {
            for (int i = 0; i < n; i++)
                values.Add(buf[i]);
        }

        values.ShouldBe([45.123456, -121.654321, 1500.5, 45.234567, -121.543210, 1600.0]);
        reader.MoveNextPosList().ShouldBeFalse();
        (reader.PeakRentedBytes <= 512).ShouldBeTrue();
    }

    [Test]
    public void StreamReader_StreamsOneMillionCoords_WithConstantHeapScratch()
    {
        const int coords = 1_000_000;
        using var stream = new SyntheticPosListStream(coords);
        using var reader = new GmlCoordinateStreamReader(stream);
        reader.MoveNextPosList().ShouldBeTrue();

        Span<double> buf = stackalloc double[1024];
        long total = 0;
        int n;
        while ((n = reader.ReadDoubles(buf)) > 0)
            total += n;

        total.ShouldBe(coords * 2L);
        reader.TotalDoublesRead.ShouldBe(coords * 2L);
        (reader.PeakRentedBytes <= 65536 + 256).ShouldBeTrue();
        reader.MoveNextPosList().ShouldBeFalse();
    }

    [Test]
    public void StreamReader_RejectsSrsDimensionMismatchNonFiniteAndMaxLimit()
    {
        const string badDim = "<gml:posList xmlns:gml=\"http://www.opengis.net/gml/3.2\" srsDimension=\"3\">1 2 3 4</gml:posList>";
        ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() => ReadAll(badDim)).FailureKind.ShouldBe(GmlFailureKind.InvalidCoordinate);

        const string badCount = "<gml:posList xmlns:gml=\"http://www.opengis.net/gml/3.2\" srsDimension=\"2\" count=\"3\">1 2 3 4</gml:posList>";
        ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() => ReadAll(badCount)).FailureKind.ShouldBe(GmlFailureKind.InvalidCoordinate);

        const string nanXml = "<gml:posList xmlns:gml=\"http://www.opengis.net/gml/3.2\" srsDimension=\"2\">1 NaN</gml:posList>";
        ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() => ReadAll(nanXml)).FailureKind.ShouldBe(GmlFailureKind.InvalidCoordinate);

        const string infXml = "<gml:posList xmlns:gml=\"http://www.opengis.net/gml/3.2\" srsDimension=\"2\">1 Infinity</gml:posList>";
        ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() => ReadAll(infXml)).FailureKind.ShouldBe(GmlFailureKind.InvalidCoordinate);

        const string tooMany = "<gml:posList xmlns:gml=\"http://www.opengis.net/gml/3.2\" srsDimension=\"2\">1 2 3 4 5 6</gml:posList>";
        ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() => ReadAll(tooMany, new GmlCoordinateOptions { MaxCoordinateCount = 4 })).FailureKind.ShouldBe(GmlFailureKind.LimitExceeded);

        const string hugeCount = "<gml:posList xmlns:gml=\"http://www.opengis.net/gml/3.2\" srsDimension=\"2\" count=\"9223372036854775807\">1 2</gml:posList>";
        ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() => ReadAll(hugeCount)).FailureKind.ShouldBe(GmlFailureKind.InvalidCoordinate);

        const string dtd = "<!DOCTYPE gml:posList><gml:posList xmlns:gml=\"http://www.opengis.net/gml/3.2\">1 2</gml:posList>";
        ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() => ReadAll(dtd)).FailureKind.ShouldBe(GmlFailureKind.InvalidXml);
    }

    [Test]
    public void ChunkDecoder_ZeroLengthDestination_DoesNotDuplicateCarryBytes()
    {
        var decoder = new GmlPosListChunkDecoder();
        Span<double> dest = stackalloc double[4];
        decoder.Decode("12."u8, isFinalBlock: false, dest, out int c1, out int w1);
        c1.ShouldBe(3);
        w1.ShouldBe(0);

        decoder.Decode("34 56"u8, isFinalBlock: false, Span<double>.Empty, out int c2, out int w2);
        c2.ShouldBe(0);
        w2.ShouldBe(0);

        decoder.Decode("34 56"u8, isFinalBlock: true, dest, out _, out int w3);
        w3.ShouldBe(2);
        Math.Round(dest[0], 10, MidpointRounding.AwayFromZero).ShouldBe(Math.Round(12.34, 10, MidpointRounding.AwayFromZero));
        Math.Round(dest[1], 10, MidpointRounding.AwayFromZero).ShouldBe(Math.Round(56.0, 10, MidpointRounding.AwayFromZero));
    }

    [Test]
    public void ChunkDecoder_RejectsTokenExceedingMaxTokenBytes()
    {
        var decoder = new GmlPosListChunkDecoder(new GmlCoordinateOptions { MaxTokenBytes = 16 });
        byte[] longToken = Encoding.UTF8.GetBytes("12345678901234567890 ");
        GmlException ex = ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() =>
        {
            Span<double> dest = stackalloc double[2];
            decoder.Decode(longToken, isFinalBlock: false, dest, out _, out _);
        });
        ex.FailureKind.ShouldBe(GmlFailureKind.LimitExceeded);
    }

    [Test]
    public void StreamReader_DecodesXmlEntityReferencesAndClearsIncompatibleInheritedLabels()
    {
        const string xml = """
            <gml:LineString xmlns:gml="http://www.opengis.net/gml/3.2" srsDimension="3" axisLabels="x y z" uomLabels="m m m">
              <gml:posList srsDimension="2">1.5&#32;2.5&#10;3.5&#9;4.5</gml:posList>
            </gml:LineString>
            """;
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var reader = new GmlCoordinateStreamReader(ms);
        reader.MoveNextPosList().ShouldBeTrue();
        reader.CurrentSrs.SrsDimension.ShouldBe(2);
        reader.CurrentSrs.AxisLabels.ShouldBeEmpty();
        reader.CurrentSrs.UomLabels.ShouldBeEmpty();

        Span<double> buf = stackalloc double[8];
        int n = reader.ReadDoubles(buf);
        n.ShouldBe(4);
        buf[..n].ToArray().ShouldBe([1.5, 2.5, 3.5, 4.5]);
    }

    [Test]
    public void ReferenceResolver_DoesNotDoubleVisitForwardSibling()
    {
        const string xml = """
            <root xmlns:gml="http://www.opengis.net/gml/3.2" xmlns:xlink="http://www.w3.org/1999/xlink">
              <a gml:id="a">
                <ref xlink:href="#b"/>
                <child gml:id="b"/>
              </a>
            </root>
            """;
        using XmlDocument doc = XmlDocument.Parse(xml);
        var resolver = new GmlReferenceResolver(doc);
        GmlTraversalResult res = resolver.Traverse(resolver.IdIndex.Resolve("#a"));
        res.VisitedElements.Count.ShouldBe(2);
        res.ExpandedReferences.ShouldBe(1);
    }

    [Test]
    public void ReferenceResolver_DetectsCycle_AllowsDiamondDag_AndUsesOfflineCatalog()
    {
        const string cycleXml = """
            <root xmlns:gml="http://www.opengis.net/gml/3.2" xmlns:xlink="http://www.w3.org/1999/xlink">
              <a gml:id="a"><ref xlink:href="#b"/></a>
              <b gml:id="b"><ref xlink:href="#a"/></b>
            </root>
            """;
        using (XmlDocument cycleDoc = XmlDocument.Parse(cycleXml))
        {
            var resolver = new GmlReferenceResolver(cycleDoc);
            GmlException ex = ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() => resolver.Traverse(resolver.IdIndex.Resolve("#a")));
            ex.FailureKind.ShouldBe(GmlFailureKind.CycleDetected);
        }

        const string validDiamondXml = """
            <root xmlns:gml="http://www.opengis.net/gml/3.2" xmlns:xlink="http://www.w3.org/1999/xlink">
              <a gml:id="a"><ref xlink:href="#b"/><ref xlink:href="#c"/></a>
              <b gml:id="b"><ref xlink:href="#d"/></b>
              <c gml:id="c"><ref xlink:href="#d"/></c>
              <d gml:id="d"/>
            </root>
            """;
        using (XmlDocument diamondDoc = XmlDocument.Parse(validDiamondXml))
        {
            var resolver = new GmlReferenceResolver(diamondDoc);
            GmlTraversalResult res = resolver.Traverse(resolver.IdIndex.Resolve("#a"));
            res.SharedDagHits.ShouldBe(1);
            res.ExpandedReferences.ShouldBe(4);
        }

        const string catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/gml/feature.xml" uri="offline/feature.xml"/>
              <system systemId="http://example.invalid/gml/sys-feature.xml" uri="offline/feature.xml"/>
              <uri name="http://example.invalid/gml/missing-uri.xml" uri="offline/missing.xml"/>
              <system systemId="http://example.invalid/gml/missing-uri.xml" uri="offline/feature.xml"/>
            </catalog>
            """;
        XmlCatalog catalog = XmlCatalog.Parse(catalogXml);
        byte[] payload = "<ok/>"u8.ToArray();
        var requested = new List<string>();
        var restricted = new CatalogRestrictedResolver(catalog, key =>
        {
            requested.Add(key);
            return string.Equals(key, "offline/feature.xml", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)payload : null;
        });
        using (XmlDocument doc = XmlDocument.Parse("<root xmlns:gml=\"http://www.opengis.net/gml/3.2\"/>"))
        {
            var resolver = new GmlReferenceResolver(doc, new GmlReferenceOptions { CatalogResolver = restricted });
            resolver.TryResolveOfflineResource("http://example.invalid/gml/feature.xml", out ReadOnlyMemory<byte> resolved, out _).ShouldBeTrue();
            resolved.ToArray().ShouldBe(payload);
            resolver.TryResolveOfflineResource("http://example.invalid/gml/sys-feature.xml", out ReadOnlyMemory<byte> sysResolved, out _).ShouldBeTrue();
            sysResolved.ToArray().ShouldBe(payload);
            requested.Clear();
            resolver.TryResolveOfflineResource("http://example.invalid/gml/missing-uri.xml", out _, out _).ShouldBeFalse();
            requested.ShouldBe(["offline/missing.xml"]);
            resolver.TryResolveOfflineResource("http://evil.invalid/fetch.xml", out _, out _).ShouldBeFalse();
        }
    }

    [Test]
    public void CityGmlAndOwsBindings_ParseSyntheticPayloads()
    {
        const string cityXml = """
            <core:CityModel xmlns:core="http://www.opengis.net/citygml/2.0" xmlns:bldg="http://www.opengis.net/citygml/building/2.0" xmlns:gml="http://www.opengis.net/gml">
              <gml:name>Synthetic District</gml:name>
              <core:cityObjectMember>
                <bldg:Building gml:id="BLDG-1">
                  <gml:name>Town Hall</gml:name>
                  <gml:boundedBy><gml:Envelope srsName="EPSG:25832" srsDimension="3"><gml:lowerCorner>0 0 0</gml:lowerCorner><gml:upperCorner>10 20 30</gml:upperCorner></gml:Envelope></gml:boundedBy>
                  <bldg:measuredHeight>24.5</bldg:measuredHeight>
                  <bldg:storeysAboveGround>6</bldg:storeysAboveGround>
                </bldg:Building>
              </core:cityObjectMember>
            </core:CityModel>
            """;
        using (XmlDocument doc = XmlDocument.Parse(cityXml))
        {
            CityGmlModel model = CityGmlOwsBindings.ReadCityModel(doc);
            model.Name.ShouldBe("Synthetic District");
            model.Buildings.ShouldHaveSingleItem();
            model.Buildings[0].GmlId.ShouldBe("BLDG-1");
            model.Buildings[0].MeasuredHeight.ShouldBe(24.5);
            model.Buildings[0].StoreysAboveGround.ShouldBe(6);
            (model.Buildings[0].SrsMetadata?.SrsName).ShouldBe("EPSG:25832");
        }

        const string owsXml = """
            <ows:ExceptionReport xmlns:ows="http://www.opengis.net/ows/2.0" version="2.0.0">
              <ows:Exception exceptionCode="InvalidParameterValue" locator="srsName">
                <ows:ExceptionText>Unsupported CRS</ows:ExceptionText>
              </ows:Exception>
            </ows:ExceptionReport>
            """;
        using (XmlDocument owsDoc = XmlDocument.Parse(owsXml))
        {
            OwsExceptionReport report = CityGmlOwsBindings.ReadOwsExceptionReport(owsDoc);
            report.Version.ShouldBe("2.0.0");
            report.Exceptions.ShouldHaveSingleItem();
            report.Exceptions[0].ExceptionCode.ShouldBe("InvalidParameterValue");
        }
    }

    private static void ReadAll(string xml, GmlCoordinateOptions? options = null)
    {
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var reader = new GmlCoordinateStreamReader(ms, options);
        Span<double> buf = stackalloc double[64];
        while (reader.MoveNextPosList())
        {
            while (reader.ReadDoubles(buf) > 0)
            {
            }
        }
    }
}
