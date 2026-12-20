using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Xml.Geospatial.Gml;
using System.Text.Xml.Geospatial.Gpx;
using System.Text.Xml.Geospatial.Kml;
using System.Text.Xml.Geospatial.Metadata;
using BclXmlReader = System.Xml.XmlReader;
using BclXmlReaderSettings = System.Xml.XmlReaderSettings;
using BclXmlNodeType = System.Xml.XmlNodeType;
using BclDtdProcessing = System.Xml.DtdProcessing;

namespace SystemTextXml.Geospatial.Benchmarks;

internal static class Program
{
    private const string Iso19115Sample = """
        <mdb:MD_Metadata
          xmlns:mdb="https://schemas.isotc211.org/19115/-3/mdb/1.0"
          xmlns:mri="https://schemas.isotc211.org/19115/-3/mri/1.0"
          xmlns:cit="https://schemas.isotc211.org/19115/-3/cit/2.0"
          xmlns:mcc="https://schemas.isotc211.org/19115/-3/mcc/1.0"
          xmlns:gco="https://schemas.isotc211.org/19115/-3/gco/1.0"
          xmlns:gex="https://schemas.isotc211.org/19115/-3/gex/1.0">
          <mdb:metadataIdentifier><mcc:MD_Identifier><mcc:code><gco:CharacterString>bench-iso-001</gco:CharacterString></mcc:code></mcc:MD_Identifier></mdb:metadataIdentifier>
          <mdb:contact><cit:CI_Responsibility><cit:party><cit:CI_Organisation><cit:name><gco:CharacterString>Bench Geo</gco:CharacterString></cit:name></cit:CI_Organisation></cit:party></cit:CI_Responsibility></mdb:contact>
          <mdb:dateInfo><cit:CI_Date><cit:date><gco:DateTime>2026-05-01T12:00:00Z</gco:DateTime></cit:date></cit:CI_Date></mdb:dateInfo>
          <mdb:identificationInfo>
            <mri:MD_DataIdentification>
              <mri:citation><cit:CI_Citation><cit:title><gco:CharacterString>Benchmark Dataset</gco:CharacterString></cit:title></cit:CI_Citation></mri:citation>
              <mri:abstract><gco:CharacterString>Synthetic ISO 19115-3 benchmark fixture.</gco:CharacterString></mri:abstract>
              <mri:extent><gex:EX_Extent><gex:geographicElement><gex:EX_GeographicBoundingBox>
                <gex:westBoundLongitude><gco:Decimal>-10.5</gco:Decimal></gex:westBoundLongitude>
                <gex:eastBoundLongitude><gco:Decimal>20.5</gco:Decimal></gex:eastBoundLongitude>
                <gex:southBoundLatitude><gco:Decimal>40.0</gco:Decimal></gex:southBoundLatitude>
                <gex:northBoundLatitude><gco:Decimal>55.0</gco:Decimal></gex:northBoundLatitude>
              </gex:EX_GeographicBoundingBox></gex:geographicElement></gex:EX_Extent></mri:extent>
            </mri:MD_DataIdentification>
          </mdb:identificationInfo>
        </mdb:MD_Metadata>
        """;

    private sealed class SyntheticPosListStream : Stream
    {
        private static readonly byte[] Header = Encoding.UTF8.GetBytes("<gml:LineString xmlns:gml=\"http://www.opengis.net/gml/3.2\" srsName=\"EPSG:4326\" srsDimension=\"2\"><gml:posList>");
        private static readonly byte[] Block = BuildBlock();
        private static readonly byte[] Footer = Encoding.UTF8.GetBytes("</gml:posList></gml:LineString>");

        private readonly long _totalCoordBytes;
        private int _phase;
        private long _pos;

        public SyntheticPosListStream(int coordCount)
        {
            // Each block contains 100 coordinate pairs (200 doubles).
            _totalCoordBytes = ((long)coordCount / 100) * Block.Length;
            TotalBytes = Header.Length + _totalCoordBytes + Footer.Length;
        }

        public long TotalBytes { get; }

        private static byte[] BuildBlock()
        {
            var sb = new StringBuilder(2400);
            for (int i = 0; i < 100; i++)
                sb.Append("45.123456 -121.654321 ");
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        public void ResetStream()
        {
            _phase = 0;
            _pos = 0;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => TotalBytes;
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
                    int blockOffset = (int)(_pos % Block.Length);
                    int n = (int)Math.Min(Math.Min(count - written, rem), Block.Length - blockOffset);
                    Buffer.BlockCopy(Block, blockOffset, buffer, offset + written, n);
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

    private static int Main(string[] args)
    {
        bool verifyOnly = args.Length == 1 && string.Equals(args[0], "--verify", StringComparison.Ordinal);
        bool runFull = args.Length == 0 || string.Equals(args[0], "--run", StringComparison.Ordinal);
        if (!verifyOnly && !runFull)
        {
            Console.Error.WriteLine("Usage: System.Text.Xml.Geospatial.Benchmarks [--verify|--run]");
            return 2;
        }

        byte[] gpxBytes = BuildGpxFixture(2000);
        byte[] kmzBytes = BuildKmzFixture(2000);
        byte[] isoBytes = Encoding.UTF8.GetBytes(Iso19115Sample);

        // Pre-timing equivalence verification
        VerifyGml(10_000);
        VerifyGpx(gpxBytes);
        VerifyKmz(kmzBytes);
        VerifyIso(isoBytes);

        if (verifyOnly)
            return 0;

        Console.WriteLine($"RUNTIME {Environment.Version} OS={Environment.OSVersion}");
        Console.WriteLine("# Note: peak_rss_mb reports cumulative process-wide Process.PeakWorkingSet64; peak_rented_bytes reports GmlCoordinateStreamReader scratch.");
        Console.WriteLine("scenario,bench,coords_per_s,mib_per_s,p50_ms,p95_ms,alloc_B_per_op,gen0,gen1,gen2,peak_rss_mb,peak_rented_bytes");

        // 1. GML posList streaming: 10k, 1M, 10M coordinates (streamed synthetically, zero giant array!)
        int[] gmlSizes = [10_000, 1_000_000, 10_000_000];
        foreach (int coords in gmlSizes)
        {
            var synth = new SyntheticPosListStream(coords);
            string label = coords == 10_000 ? "gml_10k" : coords == 1_000_000 ? "gml_1M" : "gml_10M";
            int iters = coords <= 10_000 ? 20 : coords <= 1_000_000 ? 3 : 1;
            int peakRented = 0;

            RunScenario(label, "stx_gml_stream", coords, synth.TotalBytes, iters, () =>
            {
                synth.ResetStream();
                (double sum, int rented) = ReadGmlStx(synth);
                if (rented > peakRented) peakRented = rented;
                return sum;
            }, () => peakRented);

            // Baseline native XmlReader + string.Split / double.Parse (run 10k and 1M; skip 10M string.Split to avoid OOM of multi-GiB single string!)
            if (coords <= 1_000_000)
            {
                RunScenario(label, "bcl_xmlreader_split", coords, synth.TotalBytes, iters, () =>
                {
                    synth.ResetStream();
                    return ReadGmlBcl(synth);
                }, static () => 0);
            }
        }

        // 2. GPX read/write vs System.Xml.XmlReader
        RunScenario("gpx_2k", "stx_gpx_read", 2000, gpxBytes.Length, 30, () =>
        {
            GpxDocument doc = GpxReader.Read(gpxBytes);
            return doc.Tracks[0].Segments[0].Points.Count;
        }, static () => 0);

        RunScenario("gpx_2k", "bcl_xmlreader_gpx", 2000, gpxBytes.Length, 30, () => ReadGpxBcl(gpxBytes), static () => 0);

        GpxDocument gpxSample = GpxReader.Read(gpxBytes);
        RunScenario("gpx_2k", "stx_gpx_write", 2000, gpxBytes.Length, 30, () => GpxWriter.WriteToUtf8Bytes(gpxSample).Length, static () => 0);

        // 3. KMZ read vs ZipArchive + System.Xml.XmlReader
        RunScenario("kmz_2k", "stx_kmz_read", 2000, kmzBytes.Length, 30, () =>
        {
            using var ms = new MemoryStream(kmzBytes, writable: false);
            using KmzPackageReader kmz = KmzPackageReader.Open(ms);
            KmlDocument doc = kmz.ReadMainKml();
            return doc.Feature is KmlPlacemark p && p.Geometry is KmlLineString l ? l.Coordinates.Count : 0;
        }, static () => 0);

        RunScenario("kmz_2k", "bcl_zip_xmlreader_kmz", 2000, kmzBytes.Length, 30, () => ReadKmzBcl(kmzBytes), static () => 0);

        // 4. ISO 19115-3 validation (with built-in INSPIRE Schematron xpath2)
        RunScenario("iso19115_3", "stx_validate_inspire_xpath2", 1, isoBytes.Length, 40, () =>
        {
            Iso19115ValidationResult res = Iso19115MetadataValidator.Validate(isoBytes);
            return res.IsValid ? 1 : 0;
        }, static () => 0);

        return 0;
    }

    private static void VerifyGml(int coords)
    {
        var s = new SyntheticPosListStream(coords);
        (double stxSum, int rented) = ReadGmlStx(s);
        s.ResetStream();
        double bclSum = ReadGmlBcl(s);
        if (Math.Abs(stxSum - bclSum) > 1e-4)
            throw new InvalidOperationException($"GML sum mismatch: stx={stxSum} bcl={bclSum}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY gml_{coords} sum={stxSum:F2} peakRentedBytes={rented}"));
    }

    private static void VerifyGpx(byte[] gpxBytes)
    {
        GpxDocument stxDoc = GpxReader.Read(gpxBytes);
        int stxCount = stxDoc.Tracks[0].Segments[0].Points.Count;
        int bclCount = ReadGpxBcl(gpxBytes);
        if (stxCount != bclCount)
            throw new InvalidOperationException($"GPX count mismatch: stx={stxCount} bcl={bclCount}");
        byte[] rt = GpxWriter.WriteToUtf8Bytes(stxDoc);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY gpx_2k points={stxCount} bytes={gpxBytes.Length} rtBytes={rt.Length}"));
    }

    private static void VerifyKmz(byte[] kmzBytes)
    {
        int stxCount;
        using (var ms = new MemoryStream(kmzBytes, writable: false))
        using (KmzPackageReader kmz = KmzPackageReader.Open(ms))
        {
            KmlDocument doc = kmz.ReadMainKml();
            stxCount = ((KmlLineString)((KmlPlacemark)doc.Feature!).Geometry!).Coordinates.Count;
        }
        int bclCount = ReadKmzBcl(kmzBytes);
        if (stxCount != bclCount)
            throw new InvalidOperationException($"KMZ coord count mismatch: stx={stxCount} bcl={bclCount}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY kmz_2k coords={stxCount} zipBytes={kmzBytes.Length}"));
    }

    private static void VerifyIso(byte[] isoBytes)
    {
        Iso19115ValidationResult res = Iso19115MetadataValidator.Validate(isoBytes);
        if (!res.IsValid)
            throw new InvalidOperationException("ISO 19115-3 validation failed.");
        Console.WriteLine($"VERIFY iso19115_3 profile={res.Profile} id={res.Record.FileIdentifier} valid={res.IsValid}");
    }

    private static (double Sum, int PeakRented) ReadGmlStx(Stream stream)
    {
        using var reader = new GmlCoordinateStreamReader(stream, leaveOpen: true);
        double sum = 0;
        Span<double> buf = stackalloc double[1024];
        while (reader.MoveNextPosList())
        {
            int n;
            while ((n = reader.ReadDoubles(buf)) > 0)
            {
                for (int i = 0; i < n; i++)
                    sum += buf[i];
            }
        }
        return (sum, reader.PeakRentedBytes);
    }

    private static double ReadGmlBcl(Stream stream)
    {
        var settings = new BclXmlReaderSettings { DtdProcessing = BclDtdProcessing.Prohibit, IgnoreComments = true, IgnoreWhitespace = true };
        using BclXmlReader reader = BclXmlReader.Create(stream, settings);
        double sum = 0;
        while (reader.Read())
        {
            if (reader.NodeType == BclXmlNodeType.Element && string.Equals(reader.LocalName, "posList", StringComparison.Ordinal))
            {
                string content = reader.ReadElementContentAsString();
                string[] parts = content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                    sum += double.Parse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }
        return sum;
    }

    private static int ReadGpxBcl(byte[] gpxBytes)
    {
        using var ms = new MemoryStream(gpxBytes, writable: false);
        var settings = new BclXmlReaderSettings { DtdProcessing = BclDtdProcessing.Prohibit, IgnoreComments = true, IgnoreWhitespace = true };
        using BclXmlReader reader = BclXmlReader.Create(ms, settings);
        int count = 0;
        while (reader.Read())
        {
            if (reader.NodeType == BclXmlNodeType.Element && string.Equals(reader.LocalName, "trkpt", StringComparison.Ordinal))
            {
                _ = double.Parse(reader.GetAttribute("lat")!, NumberStyles.Float, CultureInfo.InvariantCulture);
                _ = double.Parse(reader.GetAttribute("lon")!, NumberStyles.Float, CultureInfo.InvariantCulture);
                count++;
            }
        }
        return count;
    }

    private static int ReadKmzBcl(byte[] kmzBytes)
    {
        using var ms = new MemoryStream(kmzBytes, writable: false);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
        ZipArchiveEntry entry = zip.GetEntry("doc.kml")!;
        using Stream es = entry.Open();
        var settings = new BclXmlReaderSettings { DtdProcessing = BclDtdProcessing.Prohibit, IgnoreComments = true, IgnoreWhitespace = true };
        using BclXmlReader reader = BclXmlReader.Create(es, settings);
        int count = 0;
        while (reader.Read())
        {
            if (reader.NodeType == BclXmlNodeType.Element && string.Equals(reader.LocalName, "coordinates", StringComparison.Ordinal))
            {
                string content = reader.ReadElementContentAsString();
                count += content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            }
        }
        return count;
    }

    private static void RunScenario<T>(string scenario, string bench, long coords, long bytes, int iterations, Func<T> action, Func<int> rentedProvider)
    {
        // Tier-1 / PGO warmup
        _ = action();
        if (iterations > 1)
            _ = action();

        const int trials = 3;
        var coordsPerSec = new double[trials];
        var mibPerSec = new double[trials];
        var p50Ms = new double[trials];
        var p95Ms = new double[trials];
        var allocPerOp = new double[trials];
        var gen0 = new int[trials];
        var gen1 = new int[trials];
        var gen2 = new int[trials];
        var latencies = new double[iterations];

        for (int t = 0; t < trials; t++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            int g0 = GC.CollectionCount(0);
            int g1 = GC.CollectionCount(1);
            int g2 = GC.CollectionCount(2);
            long allocStart = GC.GetTotalAllocatedBytes(precise: true);
            long trialStart = Stopwatch.GetTimestamp();

            for (int i = 0; i < iterations; i++)
            {
                long opStart = Stopwatch.GetTimestamp();
                _ = action();
                latencies[i] = Stopwatch.GetElapsedTime(opStart).TotalMilliseconds;
            }

            double sec = Stopwatch.GetElapsedTime(trialStart).TotalSeconds;
            long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - allocStart;

            Array.Sort(latencies);
            coordsPerSec[t] = (coords * iterations) / sec;
            mibPerSec[t] = ((bytes * iterations) / (1024.0 * 1024.0)) / sec;
            p50Ms[t] = Percentile(latencies, 0.50);
            p95Ms[t] = Percentile(latencies, 0.95);
            allocPerOp[t] = (double)allocDelta / iterations;
            gen0[t] = GC.CollectionCount(0) - g0;
            gen1[t] = GC.CollectionCount(1) - g1;
            gen2[t] = GC.CollectionCount(2) - g2;
        }

        double peakRssMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{scenario},{bench},{Median(coordsPerSec):F0},{Median(mibPerSec):F2},{Median(p50Ms):F3},{Median(p95Ms):F3},{Median(allocPerOp):F0},{MedianInt(gen0)},{MedianInt(gen1)},{MedianInt(gen2)},{peakRssMb:F1},{rentedProvider()}"));
    }

    private static double Percentile(double[] sorted, double p)
    {
        int idx = (int)Math.Clamp(Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1);
        return sorted[idx];
    }

    private static double Median(double[] values)
    {
        Array.Sort(values);
        return values[values.Length / 2];
    }

    private static int MedianInt(int[] values)
    {
        Array.Sort(values);
        return values[values.Length / 2];
    }

    private static byte[] BuildGpxFixture(int points)
    {
        var doc = new GpxDocument { Creator = "Bench" };
        var seg = new GpxTrackSegment();
        for (int i = 0; i < points; i++)
        {
            seg.Points.Add(new GpxPoint
            {
                Latitude = 45.0 + (i % 1000) * 0.0001,
                Longitude = -121.5 - (i % 1000) * 0.0001,
                Elevation = 1200.0 + (i % 50),
            });
        }
        var trk = new GpxTrack { Name = "BenchTrack" };
        trk.Segments.Add(seg);
        doc.Tracks.Add(trk);
        return GpxWriter.WriteToUtf8Bytes(doc);
    }

    private static byte[] BuildKmzFixture(int coords)
    {
        var line = new KmlLineString();
        for (int i = 0; i < coords; i++)
            line.Coordinates.Add(new KmlCoordinate(-121.5 - (i % 1000) * 0.0001, 45.0 + (i % 1000) * 0.0001, 1000.0));
        var kml = new KmlDocument { Feature = new KmlPlacemark { Name = "BenchLine", Geometry = line } };
        using var ms = new MemoryStream();
        using (KmzPackageWriter writer = KmzPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteMainKml(kml, CompressionLevel.Fastest);
            writer.Finish();
        }
        return ms.ToArray();
    }
}
