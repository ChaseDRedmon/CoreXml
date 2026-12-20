using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Xml.Epub;
using System.Text.Xml.Packaging.Zip;
using System.Text.Xml.Publishing;
using BclXmlReader = System.Xml.XmlReader;
using BclXmlReaderSettings = System.Xml.XmlReaderSettings;
using BclXmlNodeType = System.Xml.XmlNodeType;
using BclDtdProcessing = System.Xml.DtdProcessing;

namespace SystemTextXml.Publishing.Benchmarks;

internal static class Program
{
    private static int Main(string[] args)
    {
        bool verifyOnly = args.Length == 1 && string.Equals(args[0], "--verify", StringComparison.Ordinal);
        bool runFull = args.Length == 0 || string.Equals(args[0], "--run", StringComparison.Ordinal);
        if (!verifyOnly && !runFull)
        {
            Console.Error.WriteLine("Usage: System.Text.Xml.Publishing.Benchmarks [--verify|--run]");
            return 2;
        }

        byte[] epubSmall = BuildEpubFixture(chapterCount: 3, includeSmil: false, assetBytesPerChapter: 0);
        byte[] epubMedium = BuildEpubFixture(chapterCount: 50, includeSmil: true, assetBytesPerChapter: 0);
        byte[] epubAssetHeavy = BuildEpubFixture(chapterCount: 20, includeSmil: true, assetBytesPerChapter: 64 * 1024);

        (DitaMapResolver Resolver, int ExpectedTopics) dita100 = BuildDitaFixture(topicCount: 100);
        (DitaMapResolver Resolver, int ExpectedTopics) dita2000 = BuildDitaFixture(topicCount: 2_000);

        // Pre-timing equivalence checks (--verify).
        (long stxOnix1k, long stxOnixBytes1k) = RunStxOnix(1_000);
        long bclOnix1k = RunBclOnix(1_000);
        if (stxOnix1k != 1_000 || bclOnix1k != 1_000)
            throw new InvalidOperationException($"ONIX 1k mismatch: stx={stxOnix1k}, bcl={bclOnix1k}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY onix_1k records={stxOnix1k} bytes={stxOnixBytes1k} bcl_match=true"));

        (long stxOnix100k, long stxOnixBytes100k) = RunStxOnix(100_000);
        long bclOnix100k = RunBclOnix(100_000);
        if (stxOnix100k != 100_000 || bclOnix100k != 100_000)
            throw new InvalidOperationException($"ONIX 100k mismatch: stx={stxOnix100k}, bcl={bclOnix100k}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY onix_100k records={stxOnix100k} bytes={stxOnixBytes100k} bcl_match=true"));

        VerifyEpubPair("epub_small", epubSmall, expectedChapters: 3);
        VerifyEpubPair("epub_medium", epubMedium, expectedChapters: 50);
        VerifyEpubPair("epub_asset_heavy", epubAssetHeavy, expectedChapters: 20);

        DitaResolvedMap d100 = dita100.Resolver.Resolve("main.ditamap");
        DitaResolvedMap d2000 = dita2000.Resolver.Resolve("main.ditamap");
        if (d100.Topics.Count != dita100.ExpectedTopics || d2000.Topics.Count != dita2000.ExpectedTopics)
            throw new InvalidOperationException($"DITA mismatch: 100={d100.Topics.Count}, 2000={d2000.Topics.Count}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY dita_100 topics={d100.Topics.Count} conrefs={d100.TotalConrefExpansions}"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY dita_2000 topics={d2000.Topics.Count} conrefs={d2000.TotalConrefExpansions}"));

        if (verifyOnly)
            return 0;

        Console.WriteLine($"RUNTIME {Environment.Version} OS={Environment.OSVersion}");
        Console.WriteLine("# Note: peak_rss_mb reports cumulative process-wide Process.PeakWorkingSet64; ONIX uses zero-backing-array SyntheticOnixStream.");
        Console.WriteLine("scenario,impl,records_per_s,B_per_record,ms_per_op,B_per_op,mib_per_s,p50_ms,p95_ms,gen0,gen1,gen2,peak_rss_mb");

        RunBench("onix_1k", "stx_streaming", iterations: 10, recordsPerOp: 1_000, bytesPerOp: stxOnixBytes1k, () => RunStxOnix(1_000).Count);
        RunBench("onix_1k", "bcl_xmlreader", iterations: 10, recordsPerOp: 1_000, bytesPerOp: stxOnixBytes1k, () => RunBclOnix(1_000));
        RunBench("onix_100k", "stx_streaming", iterations: 3, recordsPerOp: 100_000, bytesPerOp: stxOnixBytes100k, () => RunStxOnix(100_000).Count);
        RunBench("onix_100k", "bcl_xmlreader", iterations: 3, recordsPerOp: 100_000, bytesPerOp: stxOnixBytes100k, () => RunBclOnix(100_000));

        RunBench("epub_small", "stx_epub", iterations: 20, recordsPerOp: 3, bytesPerOp: epubSmall.Length, () => RunStxEpub(epubSmall));
        RunBench("epub_small", "bcl_zip_xml", iterations: 20, recordsPerOp: 3, bytesPerOp: epubSmall.Length, () => RunBclEpub(epubSmall));
        RunBench("epub_medium", "stx_epub", iterations: 5, recordsPerOp: 50, bytesPerOp: epubMedium.Length, () => RunStxEpub(epubMedium));
        RunBench("epub_medium", "bcl_zip_xml", iterations: 5, recordsPerOp: 50, bytesPerOp: epubMedium.Length, () => RunBclEpub(epubMedium));
        RunBench("epub_asset_heavy", "stx_epub", iterations: 5, recordsPerOp: 20, bytesPerOp: epubAssetHeavy.Length, () => RunStxEpub(epubAssetHeavy));
        RunBench("epub_asset_heavy", "bcl_zip_xml", iterations: 5, recordsPerOp: 20, bytesPerOp: epubAssetHeavy.Length, () => RunBclEpub(epubAssetHeavy));

        RunBench("dita_100", "stx_dita_resolver", iterations: 10, recordsPerOp: 100, bytesPerOp: 0, () => dita100.Resolver.Resolve("main.ditamap").Topics.Count);
        RunBench("dita_2000", "stx_dita_resolver", iterations: 3, recordsPerOp: 2_000, bytesPerOp: 0, () => dita2000.Resolver.Resolve("main.ditamap").Topics.Count);

        return 0;
    }

    private static (long Count, long Bytes) RunStxOnix(int recordCount)
    {
        using var stream = new SyntheticOnixStream(recordCount);
        using var reader = OnixFeedReader.Open(stream);
        long count = 0;
        while (reader.TryReadNextProduct(out OnixProductRecord? rec))
        {
            if (rec is not null && rec.Accessibility is { MeetsEaaBaseline: true })
                count++;
        }

        return (count, reader.BytesRead);
    }

    private static long RunBclOnix(int recordCount)
    {
        using var stream = new SyntheticOnixStream(recordCount);
        var settings = new BclXmlReaderSettings { DtdProcessing = BclDtdProcessing.Prohibit, IgnoreWhitespace = true };
        using var reader = BclXmlReader.Create(stream, settings);
        long count = 0;
        while (reader.Read())
        {
            if (reader.NodeType == BclXmlNodeType.Element && string.Equals(reader.LocalName, "Product", StringComparison.Ordinal))
                count++;
        }

        return count;
    }

    private static int RunStxEpub(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes, writable: false);
        using EpubPackage pkg = EpubPackage.Open(ms);
        EpubValidationResult res = EpubValidator.Validate(pkg);
        return res.IsValid ? pkg.PackageDocument.Spine.Count : -1;
    }

    private static int RunBclEpub(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes, writable: false);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        var settings = new BclXmlReaderSettings { DtdProcessing = BclDtdProcessing.Prohibit };
        int spineCount = 0;
        ZipArchiveEntry? opf = zip.GetEntry("EPUB/package.opf");
        if (opf is not null)
        {
            using Stream s = opf.Open();
            using var r = BclXmlReader.Create(s, settings);
            while (r.Read())
            {
                if (r.NodeType == BclXmlNodeType.Element && string.Equals(r.LocalName, "itemref", StringComparison.Ordinal))
                    spineCount++;
            }
        }
        foreach (ZipArchiveEntry e in zip.Entries)
        {
            if (e.FullName.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase))
            {
                using Stream s = e.Open();
                using var r = BclXmlReader.Create(s, settings);
                while (r.Read()) { }
            }
        }
        return spineCount;
    }

    private static void VerifyEpubPair(string label, byte[] bytes, int expectedChapters)
    {
        int stx = RunStxEpub(bytes);
        int bcl = RunBclEpub(bytes);
        if (stx != expectedChapters || bcl != expectedChapters)
            throw new InvalidOperationException($"{label} mismatch: stx={stx}, bcl={bcl}, expected={expectedChapters}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY {label} bytes={bytes.Length} chapters={stx} bcl_match=true"));
    }

    private static void RunBench(string scenario, string impl, int iterations, int recordsPerOp, long bytesPerOp, Func<long> action)
    {
        // Warmup for Tier-1 / PGO.
        _ = action();
        _ = action();

        const int trials = 3;
        var recordsPerSec = new double[trials];
        var bytesPerRec = new double[trials];
        var msPerOp = new double[trials];
        var bytesPerOpArr = new double[trials];
        var mibPerSec = new double[trials];
        var p50Ms = new double[trials];
        var p95Ms = new double[trials];
        var g0Arr = new int[trials];
        var g1Arr = new int[trials];
        var g2Arr = new int[trials];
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
            long start = Stopwatch.GetTimestamp();

            for (int i = 0; i < iterations; i++)
            {
                long opStart = Stopwatch.GetTimestamp();
                _ = action();
                latencies[i] = Stopwatch.GetElapsedTime(opStart).TotalMilliseconds;
            }

            double totalSec = Stopwatch.GetElapsedTime(start).TotalSeconds;
            long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - allocStart;

            Array.Sort(latencies);
            double opMs = (totalSec * 1000.0) / iterations;
            double bPerOp = (double)allocDelta / iterations;
            recordsPerSec[t] = (recordsPerOp * iterations) / totalSec;
            bytesPerRec[t] = recordsPerOp > 0 ? bPerOp / recordsPerOp : 0;
            msPerOp[t] = opMs;
            bytesPerOpArr[t] = bPerOp;
            mibPerSec[t] = bytesPerOp > 0 ? ((bytesPerOp * (double)iterations) / (1024.0 * 1024.0)) / totalSec : 0;
            p50Ms[t] = Percentile(latencies, 0.50);
            p95Ms[t] = Percentile(latencies, 0.95);
            g0Arr[t] = GC.CollectionCount(0) - g0;
            g1Arr[t] = GC.CollectionCount(1) - g1;
            g2Arr[t] = GC.CollectionCount(2) - g2;
        }

        double peakRssMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{scenario},{impl},{Median(recordsPerSec):F0},{Median(bytesPerRec):F0},{Median(msPerOp):F3},{Median(bytesPerOpArr):F0},{Median(mibPerSec):F2},{Median(p50Ms):F3},{Median(p95Ms):F3},{MedianInt(g0Arr)},{MedianInt(g1Arr)},{MedianInt(g2Arr)},{peakRssMb:F1}"));
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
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

    private static byte[] BuildEpubFixture(int chapterCount, bool includeSmil, int assetBytesPerChapter)
    {
        var manifest = new StringBuilder();
        var spine = new StringBuilder();
        var navItems = new StringBuilder();

        manifest.Append("<item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>");
        for (int i = 1; i <= chapterCount; i++)
        {
            string moAttr = includeSmil ? $" media-overlay=\"mo{i}\"" : string.Empty;
            manifest.Append(CultureInfo.InvariantCulture, $"<item id=\"ch{i}\" href=\"ch{i}.xhtml\" media-type=\"application/xhtml+xml\"{moAttr}/>");
            spine.Append(CultureInfo.InvariantCulture, $"<itemref idref=\"ch{i}\"/>");
            navItems.Append(CultureInfo.InvariantCulture, $"<li><a href=\"ch{i}.xhtml\">Chapter {i}</a></li>");
            if (includeSmil)
            {
                manifest.Append(CultureInfo.InvariantCulture, $"<item id=\"mo{i}\" href=\"ch{i}.smil\" media-type=\"application/smil+xml\"/>");
                manifest.Append(CultureInfo.InvariantCulture, $"<item id=\"au{i}\" href=\"audio/ch{i}.mp3\" media-type=\"audio/mpeg\"/>");
            }
            if (assetBytesPerChapter > 0)
            {
                manifest.Append(CultureInfo.InvariantCulture, $"<item id=\"im{i}\" href=\"images/img{i}.bin\" media-type=\"application/octet-stream\"/>");
            }
        }

        string opf = $$"""
            <?xml version="1.0" encoding="UTF-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="uid">urn:uuid:12345678-1234-1234-1234-1234567890ab</dc:identifier>
                <dc:title>Bench EPUB</dc:title>
                <dc:language>en</dc:language>
                <meta property="schema:accessMode">textual</meta>
                <meta property="schema:accessibilityFeature">structuralNavigation</meta>
                <meta property="schema:accessibilityHazard">none</meta>
                <meta property="schema:accessibilitySummary">Synthetic benchmark EPUB.</meta>
              </metadata>
              <manifest>{{manifest}}</manifest>
              <spine>{{spine}}</spine>
            </package>
            """;

        string nav = $$"""
            <?xml version="1.0" encoding="UTF-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
              <head><title>TOC</title></head>
              <body><nav epub:type="toc"><ol>{{navItems}}</ol></nav></body>
            </html>
            """;

        using var ms = new MemoryStream();
        using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry("application/epub+zip");
            writer.AddEntry("META-INF/container.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?><container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\"><rootfiles><rootfile full-path=\"EPUB/package.opf\" media-type=\"application/oebps-package+xml\"/></rootfiles></container>"u8);
            writer.AddEntry("EPUB/package.opf", Encoding.UTF8.GetBytes(opf));
            writer.AddEntry("EPUB/nav.xhtml", Encoding.UTF8.GetBytes(nav));

            byte[] assetPayload = assetBytesPerChapter > 0 ? new byte[assetBytesPerChapter] : [];
            if (assetPayload.Length > 0)
            {
                // Make payload non-trivial so compression ratio stays realistic.
                for (int i = 0; i < assetPayload.Length; i++)
                    assetPayload[i] = (byte)((i * 73 + 19) & 0xFF);
            }

            for (int i = 1; i <= chapterCount; i++)
            {
                writer.AddEntry($"EPUB/ch{i}.xhtml",
                    Encoding.UTF8.GetBytes($"<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Ch {i}</title></head><body><p>Benchmark paragraph {i}</p><svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><circle cx=\"5\" cy=\"5\" r=\"3\"/></svg></body></html>"));
                if (includeSmil)
                {
                    writer.AddEntry($"EPUB/ch{i}.smil",
                        Encoding.UTF8.GetBytes($"<smil xmlns=\"http://www.w3.org/ns/SMIL\" version=\"3.0\"><body><par><text src=\"ch{i}.xhtml#p1\"/><audio src=\"audio/ch{i}.mp3\"/></par></body></smil>"));
                    writer.AddEntry($"EPUB/audio/ch{i}.mp3", [0x49, 0x44, 0x33, 0x03]);
                }
                if (assetPayload.Length > 0)
                {
                    writer.AddEntry($"EPUB/images/img{i}.bin", assetPayload, CompressionLevel.NoCompression);
                }
            }
        }

        return ms.ToArray();
    }

    private static (DitaMapResolver Resolver, int ExpectedTopics) BuildDitaFixture(int topicCount)
    {
        var files = new Dictionary<string, ReadOnlyMemory<byte>>(topicCount + 2, StringComparer.Ordinal);
        var map = new StringBuilder();
        map.Append("<map title=\"Bench Map\"><keydef keys=\"prod\"><topicmeta><keywords><keyword>Widget</keyword></keywords></topicmeta></keydef><keydef keys=\"common\" href=\"shared.dita#shared\"/>");
        for (int i = 0; i < topicCount; i++)
        {
            string name = $"t{i}.dita";
            map.Append(CultureInfo.InvariantCulture, $"<topicref href=\"{name}\"/>");
            files[name] = Encoding.UTF8.GetBytes($"<topic id=\"t{i}\"><title>Topic {i}</title><body><p><keyword keyref=\"prod\"/> item {i}</p><p conkeyref=\"common/note\"/></body></topic>");
        }
        map.Append("</map>");
        files["main.ditamap"] = Encoding.UTF8.GetBytes(map.ToString());
        files["shared.dita"] = "<topic id=\"shared\"><title>Shared</title><body><p id=\"note\">Shared note text</p></body></topic>"u8.ToArray();

        var resolver = new DitaMapResolver(
            u => files.TryGetValue(u, out ReadOnlyMemory<byte> b) ? b : null,
            new DitaMapOptions { MaxTopics = Math.Max(10_000, topicCount), MaxConrefExpansions = Math.Max(10_000, topicCount) });
        return (resolver, topicCount);
    }

    /// <summary>
    /// Zero-backing-array streaming generator producing synthetically valid ONIX 3.1 XML feeds
    /// of arbitrary record count without materializing a giant byte buffer on the heap.
    /// </summary>
    private sealed class SyntheticOnixStream : Stream
    {
        private static readonly byte[] s_header = Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?><ONIXMessage release=\"3.1\"><Header><Sender><SenderName>Bench Press</SenderName></Sender><SentDateTime>20260101T0000Z</SentDateTime></Header>");

        private static readonly byte[] s_productBytes = Encoding.UTF8.GetBytes(
            "<Product><RecordReference>BENCH-000001</RecordReference><NotificationType>03</NotificationType><ProductIdentifier><ProductIDType>15</ProductIDType><IDValue>9780000000001</IDValue></ProductIdentifier><DescriptiveDetail><ProductComposition>00</ProductComposition><ProductForm>EA</ProductForm><TitleDetail><TitleElement><TitleText>Synthetic Accessible Title</TitleText></TitleElement></TitleDetail><ProductFormFeature><ProductFormFeatureType>09</ProductFormFeatureType><ProductFormFeatureValue>03</ProductFormFeatureValue></ProductFormFeature><ProductFormFeature><ProductFormFeatureType>09</ProductFormFeatureType><ProductFormFeatureValue>00</ProductFormFeatureValue><ProductFormFeatureDescription>Full alternative text provided.</ProductFormFeatureDescription></ProductFormFeature></DescriptiveDetail><PublishingDetail><PublishingStatus>04</PublishingStatus></PublishingDetail></Product>");

        private static readonly byte[] s_footer = "</ONIXMessage>"u8.ToArray();

        private readonly int _totalProducts;
        private int _stage; // 0=header, 1=products, 2=footer, 3=done
        private int _emittedProducts;
        private int _chunkOffset;

        public SyntheticOnixStream(int totalProducts) => _totalProducts = totalProducts;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int written = 0;
            while (written < buffer.Length && _stage < 3)
            {
                ReadOnlySpan<byte> current = _stage switch
                {
                    0 => s_header,
                    1 => s_productBytes,
                    _ => s_footer,
                };

                int remaining = current.Length - _chunkOffset;
                int toCopy = Math.Min(remaining, buffer.Length - written);
                current.Slice(_chunkOffset, toCopy).CopyTo(buffer[written..]);
                written += toCopy;
                _chunkOffset += toCopy;

                if (_chunkOffset == current.Length)
                {
                    _chunkOffset = 0;
                    if (_stage == 0)
                        _stage = _totalProducts > 0 ? 1 : 2;
                    else if (_stage == 1)
                    {
                        _emittedProducts++;
                        if (_emittedProducts >= _totalProducts)
                            _stage = 2;
                    }
                    else
                    {
                        _stage = 3;
                    }
                }
            }

            return written;
        }
    }
}
