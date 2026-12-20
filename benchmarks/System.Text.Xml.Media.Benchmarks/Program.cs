using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Media.Broadcast;
using System.Text.Xml.Media.Dash;
using System.Text.Xml.Media.Imf;
using System.Text.Xml.Media.TimedText;
using System.Xml;
using System.Xml.Linq;

namespace SystemTextXml.Media.Benchmarks;

internal static class Program
{
    private const long ImfDummySizeBytes = 2L * 1024 * 1024 * 1024; // 2 GiB streaming dummy MXF

    private static readonly XmlReaderSettings s_safeReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true,
    };

    private static int Main(string[] args)
    {
        bool verifyOnly = args.Length == 1 && string.Equals(args[0], "--verify", StringComparison.Ordinal);
        bool runFull = args.Length == 0 || string.Equals(args[0], "--run", StringComparison.Ordinal);
        if (!verifyOnly && !runFull)
        {
            Console.Error.WriteLine("Usage: System.Text.Xml.Media.Benchmarks [--verify|--run]");
            return 2;
        }

        byte[] dashSmall = BuildDashMpd("small", timelineEntries: 8);
        byte[] dashMedium = BuildDashMpd("medium", timelineEntries: 120);
        byte[] dashLarge = BuildDashMpd("large", timelineEntries: 2_000);
        byte[] dashPatch = BuildDashPatch(120);
        byte[] ttml1k = BuildTtml(1_000);
        byte[] ttml50k = BuildTtml(50_000);

        // Pre-timing verification vs BCL System.Xml.XmlReader / XDocument baselines
        VerifyDash("small", dashSmall, 8);
        VerifyDash("medium", dashMedium, 120);
        VerifyDash("large", dashLarge, 2_000);
        VerifyDashPatch(dashMedium, dashPatch, 121);
        VerifyTtml("1k", ttml1k, 1_000);
        VerifyTtml("50k", ttml50k, 50_000);
        VerifyImfFixity();
        VerifyBroadcast();

        if (verifyOnly)
            return 0;

        Console.WriteLine($"RUNTIME {Environment.Version} OS={Environment.OSVersion}");
        Console.WriteLine("# Note: peak_rss_mb reports cumulative process-wide Process.PeakWorkingSet64.");

        Console.WriteLine("=== DASH LL-DASH MPD + Patch ===");
        Console.WriteLine("case,impl,bytes,us_per_op,mib_per_s,p50_ms,p95_ms,alloc_B_per_op,gen0,gen1,gen2,peak_rss_mb");
        BenchDash("small", dashSmall, iters: 400);
        BenchDash("medium", dashMedium, iters: 100);
        BenchDash("large", dashLarge, iters: 20);
        BenchDashPatch("medium_patch", dashMedium, dashPatch, iters: 100);

        Console.WriteLine("=== IMF Streaming Multi-GiB Fixity Hashing (O(1) heap) ===");
        Console.WriteLine("case,impl,gib,gib_per_s,mib_per_s,p50_ms,p95_ms,alloc_B_per_op,gen0,gen1,gen2,peak_rss_mb");
        BenchImfFixity(ImfDummySizeBytes);

        Console.WriteLine("=== TTML / IMSC / EBU-TT-D ===");
        Console.WriteLine("case,impl,cues,bytes,cues_per_s,b_per_cue,mib_per_s,p50_ms,p95_ms,gen0,gen1,gen2,peak_rss_mb");
        BenchTtml("1k", ttml1k, 1_000, iters: 30);
        BenchTtml("50k", ttml50k, 50_000, iters: 3);

        return 0;
    }

    private static void VerifyDash(string label, byte[] utf8, int expectedTimeline)
    {
        DashMpd mpd = DashMpdReader.Read(utf8);
        int stxCount = mpd.Periods[0].AdaptationSets[0].SegmentTemplate!.SegmentTimeline.Count;
        int bclCount = CountElementsWithXmlReader(utf8, "S");
        int xdocCount = CountElementsWithXDocument(utf8, "S");
        if (stxCount != expectedTimeline || bclCount != expectedTimeline || xdocCount != expectedTimeline)
            throw new InvalidOperationException($"DASH {label} mismatch: stx={stxCount}, xmlReader={bclCount}, xdoc={xdocCount}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY dash_{label} bytes={utf8.Length} segments={stxCount}"));
    }

    private static void VerifyDashPatch(byte[] mpdUtf8, byte[] patchUtf8, int expectedAfter)
    {
        byte[] updated = DashMpdPatcher.ApplyPatch(mpdUtf8, patchUtf8);
        DashMpd mpd = DashMpdReader.Read(updated);
        int count = mpd.Periods[0].AdaptationSets[0].SegmentTemplate!.SegmentTimeline.Count;
        if (count != expectedAfter)
            throw new InvalidOperationException($"DASH patch mismatch: expected {expectedAfter}, got {count}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY dash_patch bytes={updated.Length} segments={count}"));
    }

    private static void VerifyTtml(string label, byte[] utf8, int expectedCues)
    {
        TtmlDocument doc = TtmlDocument.Parse(utf8);
        int bclCount = CountElementsWithXmlReader(utf8, "p");
        int xdocCount = CountElementsWithXDocument(utf8, "p");
        TtmlValidationResult ebu = EbuTtdValidator.Validate(doc);
        if (doc.Cues.Count != expectedCues || bclCount != expectedCues || xdocCount != expectedCues || !ebu.IsValid)
            throw new InvalidOperationException($"TTML {label} mismatch: stx={doc.Cues.Count}, xmlReader={bclCount}, xdoc={xdocCount}, ebuValid={ebu.IsValid}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY ttml_{label} bytes={utf8.Length} cues={doc.Cues.Count} ebuValid={ebu.IsValid}"));
    }

    private static void VerifyImfFixity()
    {
        const long checkSize = 4L * 1024 * 1024;
        using var s1 = new DummyMxfStream(checkSize);
        using var s2 = new DummyMxfStream(checkSize);
        ImfDigestResult stx = ImfIntegrityVerifier.ComputeAssetDigest(s1, ImfHashAlgorithm.Sha256);
        byte[] bcl = SHA256.HashData(s2);
        if (!stx.Digest.Span.SequenceEqual(bcl))
            throw new InvalidOperationException("IMF SHA-256 mismatch against BCL SHA256.HashData");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY imf_fixity bytes={stx.BytesHashed} sha256={stx.Base64Digest[..12]}..."));
    }

    private static void VerifyBroadcast()
    {
        var ebu = new EbuCoreDocument { CoreMetadata = new EbuCoreMetadata { Titles = [new EbuCoreText("Bench")] } };
        byte[] ebuBytes = EbuCoreCodec.WriteToUtf8Bytes(ebu);
        if (!string.Equals(EbuCoreCodec.Read(ebuBytes).CoreMetadata.Titles[0].Value, "Bench", StringComparison.Ordinal))
            throw new InvalidOperationException("EBUCore round-trip mismatch");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY broadcast_ebucore bytes={ebuBytes.Length}"));
    }

    private static void BenchDash(string label, byte[] utf8, int iters)
    {
        MeasureDashCase(label, "stx_dash_reader", utf8, iters, b => DashMpdReader.Read(b));
        MeasureDashCase(label, "bcl_xml_reader", utf8, iters, b => CountElementsWithXmlReader(b, "S"));
        MeasureDashCase(label, "bcl_xdocument", utf8, iters, b => CountElementsWithXDocument(b, "S"));
    }

    private static void BenchDashPatch(string label, byte[] mpdUtf8, byte[] patchUtf8, int iters)
    {
        DashMpd parsed = DashMpdReader.Read(mpdUtf8);
        DashPatchDocument patch = DashMpdPatcher.ParsePatch(patchUtf8);
        MeasureDashCase(label, "stx_patch_model", patchUtf8, iters, _ => DashMpdPatcher.ApplyPatch(parsed, patch));
        MeasureDashCase(label, "stx_patch_utf8", mpdUtf8, iters, b => DashMpdPatcher.ApplyPatch(b, patchUtf8));
    }

    private static void MeasureDashCase<T>(string label, string impl, byte[] data, int iters, Func<byte[], T> op)
    {
        // Tier-1/PGO warmup
        for (int w = 0; w < 5; w++) _ = op(data);

        const int trials = 3;
        var usArr = new double[trials];
        var mibArr = new double[trials];
        var p50Arr = new double[trials];
        var p95Arr = new double[trials];
        var allocArr = new double[trials];
        var g0Arr = new int[trials];
        var g1Arr = new int[trials];
        var g2Arr = new int[trials];
        var lat = new double[iters];

        for (int t = 0; t < trials; t++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            long allocStart = GC.GetTotalAllocatedBytes(precise: true);
            long ts = Stopwatch.GetTimestamp();
            for (int i = 0; i < iters; i++)
            {
                long opS = Stopwatch.GetTimestamp();
                _ = op(data);
                lat[i] = Stopwatch.GetElapsedTime(opS).TotalMilliseconds;
            }
            double elapsedSec = Stopwatch.GetElapsedTime(ts).TotalSeconds;
            long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - allocStart;
            Array.Sort(lat);

            usArr[t] = (elapsedSec * 1_000_000.0) / iters;
            mibArr[t] = (data.Length * (double)iters) / (1024.0 * 1024.0) / elapsedSec;
            p50Arr[t] = Percentile(lat, 0.50);
            p95Arr[t] = Percentile(lat, 0.95);
            allocArr[t] = (double)allocDelta / iters;
            g0Arr[t] = GC.CollectionCount(0) - g0;
            g1Arr[t] = GC.CollectionCount(1) - g1;
            g2Arr[t] = GC.CollectionCount(2) - g2;
        }

        double rss = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{label},{impl},{data.Length},{Median(usArr):F2},{Median(mibArr):F2},{Median(p50Arr):F4},{Median(p95Arr):F4},{Median(allocArr):F0},{MedianInt(g0Arr)},{MedianInt(g1Arr)},{MedianInt(g2Arr)},{rss:F1}"));
    }

    private static void BenchImfFixity(long sizeBytes)
    {
        var opts = new ImfOptions { HashBufferBytes = 1024 * 1024 };
        // Warmup
        using (var w = new DummyMxfStream(16 * 1024 * 1024))
            _ = ImfIntegrityVerifier.ComputeAssetDigest(w, ImfHashAlgorithm.Sha256, opts);

        MeasureStreamCase("2GiB_dummy_mxf", "stx_imf_sha256", sizeBytes, () =>
        {
            using var s = new DummyMxfStream(sizeBytes);
            return ImfIntegrityVerifier.ComputeAssetDigest(s, ImfHashAlgorithm.Sha256, opts);
        });
        MeasureStreamCase("2GiB_dummy_mxf", "bcl_sha256_stream", sizeBytes, () =>
        {
            using var s = new DummyMxfStream(sizeBytes);
            return SHA256.HashData(s);
        });
    }

    private static void MeasureStreamCase<T>(string label, string impl, long sizeBytes, Func<T> op)
    {
        const int trials = 3;
        var gibArr = new double[trials];
        var mibArr = new double[trials];
        var msArr = new double[trials];
        var allocArr = new double[trials];
        var g0Arr = new int[trials];
        var g1Arr = new int[trials];
        var g2Arr = new int[trials];

        for (int t = 0; t < trials; t++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            long allocStart = GC.GetTotalAllocatedBytes(precise: true);
            long ts = Stopwatch.GetTimestamp();
            _ = op();
            double sec = Stopwatch.GetElapsedTime(ts).TotalSeconds;
            long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - allocStart;

            gibArr[t] = (sizeBytes / (1024.0 * 1024.0 * 1024.0)) / sec;
            mibArr[t] = (sizeBytes / (1024.0 * 1024.0)) / sec;
            msArr[t] = sec * 1000.0;
            allocArr[t] = allocDelta;
            g0Arr[t] = GC.CollectionCount(0) - g0;
            g1Arr[t] = GC.CollectionCount(1) - g1;
            g2Arr[t] = GC.CollectionCount(2) - g2;
        }

        double rss = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        double gib = sizeBytes / (1024.0 * 1024.0 * 1024.0);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{label},{impl},{gib:F2},{Median(gibArr):F3},{Median(mibArr):F1},{Median(msArr):F2},{Median(msArr):F2},{Median(allocArr):F0},{MedianInt(g0Arr)},{MedianInt(g1Arr)},{MedianInt(g2Arr)},{rss:F1}"));
    }

    private static void BenchTtml(string label, byte[] utf8, int cues, int iters)
    {
        MeasureTtmlCase(label, "stx_ttml_parse_validate", utf8, cues, iters, b =>
        {
            TtmlDocument doc = TtmlDocument.Parse(b);
            return EbuTtdValidator.Validate(doc);
        });
        MeasureTtmlCase(label, "bcl_xml_reader", utf8, cues, iters, b => CountElementsWithXmlReader(b, "p"));
        MeasureTtmlCase(label, "bcl_xdocument", utf8, cues, iters, b => CountElementsWithXDocument(b, "p"));
    }

    private static void MeasureTtmlCase<T>(string label, string impl, byte[] data, int cues, int iters, Func<byte[], T> op)
    {
        _ = op(data);
        _ = op(data);

        const int trials = 3;
        var cpsArr = new double[trials];
        var bpcArr = new double[trials];
        var mibArr = new double[trials];
        var p50Arr = new double[trials];
        var p95Arr = new double[trials];
        var g0Arr = new int[trials];
        var g1Arr = new int[trials];
        var g2Arr = new int[trials];
        var lat = new double[iters];

        for (int t = 0; t < trials; t++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            long allocStart = GC.GetTotalAllocatedBytes(precise: true);
            long ts = Stopwatch.GetTimestamp();
            for (int i = 0; i < iters; i++)
            {
                long opS = Stopwatch.GetTimestamp();
                _ = op(data);
                lat[i] = Stopwatch.GetElapsedTime(opS).TotalMilliseconds;
            }
            double sec = Stopwatch.GetElapsedTime(ts).TotalSeconds;
            long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - allocStart;
            Array.Sort(lat);

            cpsArr[t] = (cues * (double)iters) / sec;
            bpcArr[t] = (double)allocDelta / ((double)iters * cues);
            mibArr[t] = (data.Length * (double)iters) / (1024.0 * 1024.0) / sec;
            p50Arr[t] = Percentile(lat, 0.50);
            p95Arr[t] = Percentile(lat, 0.95);
            g0Arr[t] = GC.CollectionCount(0) - g0;
            g1Arr[t] = GC.CollectionCount(1) - g1;
            g2Arr[t] = GC.CollectionCount(2) - g2;
        }

        double rss = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{label},{impl},{cues},{data.Length},{Median(cpsArr):F0},{Median(bpcArr):F1},{Median(mibArr):F2},{Median(p50Arr):F3},{Median(p95Arr):F3},{MedianInt(g0Arr)},{MedianInt(g1Arr)},{MedianInt(g2Arr)},{rss:F1}"));
    }

    private static int CountElementsWithXmlReader(byte[] utf8, string localName)
    {
        using var ms = new MemoryStream(utf8, writable: false);
        using var reader = XmlReader.Create(ms, s_safeReaderSettings);
        int count = 0;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && string.Equals(reader.LocalName, localName, StringComparison.Ordinal))
                count++;
        }
        return count;
    }

    private static int CountElementsWithXDocument(byte[] utf8, string localName)
    {
        using var ms = new MemoryStream(utf8, writable: false);
        XDocument xdoc = XDocument.Load(ms);
        int count = 0;
        foreach (XElement el in xdoc.Descendants())
        {
            if (string.Equals(el.Name.LocalName, localName, StringComparison.Ordinal))
                count++;
        }
        return count;
    }

    private static byte[] BuildDashMpd(string label, int timelineEntries)
    {
        var sb = new StringBuilder(timelineEntries * 48 + 512);
        sb.Append(CultureInfo.InvariantCulture, $"""
            <MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="dynamic" profiles="urn:mpeg:dash:profile:isoff-live:2011" minimumUpdatePeriod="PT1S" minBufferTime="PT1.500000001S" publishTime="2026-01-01T00:00:10Z">
              <Period id="p-{label}" start="PT0S">
                <AdaptationSet id="v1" mimeType="video/mp4" contentType="video">
                  <SegmentTemplate timescale="90000" startNumber="1" availabilityTimeOffset="1.5" availabilityTimeComplete="false" media="seg-$Number$.m4s" initialization="init.mp4">
                    <SegmentTimeline>
            """);
        long t = 0;
        for (int i = 0; i < timelineEntries; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<S t=\"{t}\" d=\"180000\"/>\n");
            t += 180000;
        }
        sb.Append("""
                    </SegmentTimeline>
                  </SegmentTemplate>
                  <Representation id="r1" bandwidth="3000000" width="1920" height="1080" codecs="avc1.640028"/>
                </AdaptationSet>
              </Period>
            </MPD>
            """);
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static byte[] BuildDashPatch(int afterIndex)
    {
        long t = afterIndex * 180000L;
        string xml = string.Create(CultureInfo.InvariantCulture, $"""
            <Patch xmlns="urn:mpeg:dash:schema:mpd-patch:2020" originalPublishTime="2026-01-01T00:00:10Z">
              <replace sel="/MPD/@publishTime">2026-01-01T00:00:12Z</replace>
              <add sel="/MPD/Period[@id='p-medium']/AdaptationSet[@id='v1']/SegmentTemplate/SegmentTimeline" pos="append"><S t="{t}" d="180000"/></add>
            </Patch>
            """);
        return Encoding.UTF8.GetBytes(xml);
    }

    private static byte[] BuildTtml(int cueCount)
    {
        var sb = new StringBuilder(cueCount * 88 + 512);
        sb.Append("""
            <tt xmlns="http://www.w3.org/ns/ttml"
                xmlns:tts="http://www.w3.org/ns/ttml#styling"
                xmlns:ttp="http://www.w3.org/ns/ttml#parameter"
                xml:lang="en"
                ttp:timeBase="media">
              <head>
                <styling><style xml:id="s1" tts:color="white" tts:fontFamily="sansSerif"/></styling>
                <layout><region xml:id="r1" tts:extent="80% 20%"/></layout>
              </head>
              <body><div>
            """);
        for (int i = 0; i < cueCount; i++)
        {
            long beginMs = i * 2000L;
            long endMs = beginMs + 1500L;
            sb.Append(CultureInfo.InvariantCulture, $"<p xml:id=\"c{i}\" region=\"r1\" style=\"s1\" begin=\"{beginMs}ms\" end=\"{endMs}ms\">Caption line {i}</p>\n");
        }
        sb.Append("</div></body></tt>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static double Percentile(double[] sorted, double p) =>
        sorted.Length == 0 ? 0 : sorted[(int)Math.Clamp(Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1)];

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

    private sealed class DummyMxfStream(long length) : Stream
    {
        private static readonly byte[] s_block = CreatePatternBlock();
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _position; set => _position = value; }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = length - _position;
            if (remaining <= 0) return 0;
            int toRead = (int)Math.Min(count, remaining);
            int copied = 0;
            while (copied < toRead)
            {
                int srcOff = (int)((_position + copied) & (s_block.Length - 1));
                int chunk = Math.Min(toRead - copied, s_block.Length - srcOff);
                s_block.AsSpan(srcOff, chunk).CopyTo(buffer.AsSpan(offset + copied, chunk));
                copied += chunk;
            }
            _position += toRead;
            return toRead;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private static byte[] CreatePatternBlock()
        {
            byte[] block = new byte[1024 * 1024]; // 1 MiB static reusable synthetic MXF pattern
            for (int i = 0; i < block.Length; i++)
                block[i] = (byte)((i * 31 + 17) & 0xFF);
            return block;
        }
    }
}
