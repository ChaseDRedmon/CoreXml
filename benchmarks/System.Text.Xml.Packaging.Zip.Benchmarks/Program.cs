using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Xml.Packaging.Zip;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;

namespace SystemTextXml.Packaging.Zip.Benchmarks;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0 || args.Contains("--help", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine("Usage: System.Text.Xml.Packaging.Zip.Benchmarks [--verify] [--run] [--bdn] [--sizes small,medium,large]");
            return 0;
        }

        string[] sizeTokens = ["small", "medium", "large"];
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--sizes", StringComparison.OrdinalIgnoreCase))
                sizeTokens = args[i + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        var specs = new List<XlsxSpec>();
        foreach (string t in sizeTokens)
        {
            if (t.Equals("small", StringComparison.OrdinalIgnoreCase)) specs.Add(SyntheticOfficeGenerator.SmallXlsx);
            else if (t.Equals("medium", StringComparison.OrdinalIgnoreCase)) specs.Add(SyntheticOfficeGenerator.MediumXlsx);
            else if (t.Equals("large", StringComparison.OrdinalIgnoreCase)) specs.Add(SyntheticOfficeGenerator.LargeXlsx);
        }
        if (specs.Count == 0) specs.Add(SyntheticOfficeGenerator.SmallXlsx);

        if (args.Contains("--verify", StringComparer.OrdinalIgnoreCase))
        {
            VerifyAll();
        }

        if (args.Contains("--run", StringComparer.OrdinalIgnoreCase))
        {
            RunSuite(specs);
        }

        if (args.Contains("--bdn", StringComparer.OrdinalIgnoreCase))
        {
            BenchmarkRunner.Run<OfficeZipBdnBenchmarks>();
        }

        return 0;
    }

    private static void VerifyAll()
    {
        Console.WriteLine("## Correctness Verification (--verify)");
        XlsxSpec spec = SyntheticOfficeGenerator.SmallXlsx;
        ExpectedDigest expected = SyntheticOfficeGenerator.ComputeExpectedDigest(spec);
        byte[] compressed = SyntheticOfficeGenerator.BuildXlsx(spec, CompressionLevel.Fastest, out long wsBytes);
        byte[] stored = SyntheticOfficeGenerator.BuildXlsx(spec, CompressionLevel.NoCompression, out _);

        Console.WriteLine($"Fixture: {spec.Name} | wsXml={wsBytes:N0} B | compressed={compressed.Length:N0} B | stored={stored.Length:N0} B");

        AssertDigest("STX.Packaging.Zip (compressed)", expected, OfficeBenchAdapters.ReadStxStreaming(compressed));
        AssertDigest("STX.Packaging.Zip (stored)", expected, OfficeBenchAdapters.ReadStxStreaming(stored));
        AssertDigest("BCL System.IO.Packaging", expected, OfficeBenchAdapters.ReadBclPackage(compressed));
        AssertDigest("BCL ZipArchive", expected, OfficeBenchAdapters.ReadBclZipArchive(compressed));
        AssertDigest("OpenXml SAX", expected, OfficeBenchAdapters.ReadOpenXmlSax(compressed));
        AssertDigest("OpenXml DOM", expected, OfficeBenchAdapters.ReadOpenXmlDom(compressed));
        AssertDigest("ClosedXML", expected, OfficeBenchAdapters.ReadClosedXml(compressed, spec.Cols));
        AssertDigest("MiniExcel", expected, OfficeBenchAdapters.ReadMiniExcel(compressed, spec.Cols));
        AssertDigest("Sylvan.Data.Excel", expected, OfficeBenchAdapters.ReadSylvan(compressed, spec.Cols));
#if INCLUDE_EPPLUS
        AssertDigest("EPPlus (Polyform NC)", expected, OfficeBenchAdapters.ReadEpplus(compressed, spec.Cols));
#endif

        // Verify .docx, .odt, .epub synthetic containers too.
        byte[] docx = SyntheticOfficeGenerator.BuildDocx(5);
        using (var ms = new MemoryStream(docx))
        using (OpcPackageReader r = OpcPackageReader.Open(ms))
        {
            if (!r.PartExists("word/document.xml"))
                throw new InvalidOperationException("Generated .docx missing word/document.xml");
        }

        byte[] odt = SyntheticOfficeGenerator.BuildOdt(10);
        using (var ms = new MemoryStream(odt))
        using (XmlZipPackageReader r = XmlZipPackageReader.Open(ms))
        {
            r.ValidateStoredFirstEntry("application/vnd.oasis.opendocument.text");
        }

        byte[] epub = SyntheticOfficeGenerator.BuildEpub(3);
        using (var ms = new MemoryStream(epub))
        using (XmlZipPackageReader r = XmlZipPackageReader.Open(ms))
        {
            r.ValidateStoredFirstEntry("application/epub+zip");
        }

        Console.WriteLine("PASS: Exact row count, numeric sum, and string hash matched across all libraries (plus .docx/.odt/.epub container checks).\n");
    }

    private static void AssertDigest(string name, ExpectedDigest expected, ExpectedDigest actual)
    {
        bool ok = actual.RowCount == expected.RowCount
            && Math.Abs(actual.NumericSum - expected.NumericSum) < 0.0001
            && actual.StringLengthSum == expected.StringLengthSum
            && actual.StringFnvHash == expected.StringFnvHash;
        if (!ok)
        {
            throw new InvalidOperationException(
                $"{name} digest mismatch! Expected={expected}, Actual={actual}");
        }
        Console.WriteLine($"  OK {name}: rows={actual.RowCount}, sum={actual.NumericSum:F2}, strLen={actual.StringLengthSum}, fnv={actual.StringFnvHash:X16}");
    }

    private static void RunSuite(List<XlsxSpec> specs)
    {
        Console.WriteLine($"Runtime: .NET {Environment.Version} | OS: {Environment.OSVersion} | CPUs: {Environment.ProcessorCount}");
        Console.WriteLine();

        foreach (XlsxSpec spec in specs)
        {
            byte[] compressed = SyntheticOfficeGenerator.BuildXlsx(spec, CompressionLevel.Fastest, out long wsBytes);
            byte[] stored = SyntheticOfficeGenerator.BuildXlsx(spec, CompressionLevel.NoCompression, out _);
            double wsMiB = wsBytes / (1024.0 * 1024.0);
            int iters = spec.Rows <= 100 ? 30 : spec.Rows <= 10_000 ? 7 : 3;
            int domIters = spec.Rows <= 100 ? 15 : spec.Rows <= 10_000 ? 3 : 1;

            Console.WriteLine($"### XLSX Read — {spec.Name} (sheet1.xml={wsMiB:F2} MiB, compressed={compressed.Length / 1024.0:F1} KiB, stored={stored.Length / 1024.0:F1} KiB)");
            Console.WriteLine("| Tier | Mode | Library | Kind | rows/s | MiB/s | p50 ms | p95 ms | B/op | Gen0/1/2 | Peak RSS MiB |");
            Console.WriteLine("|---|---|---|---|---:|---:|---:|---:|---:|---:|---:|");

            // Tier A (deflate isolation: Compressed + Stored)
            Measure("A", "Compressed", "STX.Packaging.Zip", "Stream/UTF-8", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.ReadStxStreaming(compressed));
            Measure("A", "Compressed", "BCL ZipArchive+XmlReader", "Stream/UTF-16", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.ReadBclZipArchive(compressed));
            Measure("A", "Compressed", "BCL Package+XmlReader", "Stream/UTF-16", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.ReadBclPackage(compressed));
            Measure("A", "Compressed", "OpenXml SAX", "Stream/SAX", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.ReadOpenXmlSax(compressed));

            Measure("A", "Stored", "STX.Packaging.Zip", "Stream/UTF-8", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.ReadStxStreaming(stored));
            Measure("A", "Stored", "BCL ZipArchive+XmlReader", "Stream/UTF-16", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.ReadBclZipArchive(stored));
            Measure("A", "Stored", "BCL Package+XmlReader", "Stream/UTF-16", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.ReadBclPackage(stored));
            Measure("A", "Stored", "OpenXml SAX", "Stream/SAX", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.ReadOpenXmlSax(stored));

            // Tier B (popular Office libraries, Compressed)
            Measure("B", "Compressed", "Sylvan.Data.Excel", "Stream", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.ReadSylvan(compressed, spec.Cols));
            Measure("B", "Compressed", "MiniExcel", "Stream", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.ReadMiniExcel(compressed, spec.Cols));
            if (spec.Rows <= 10_000)
            {
                Measure("B", "Compressed", "OpenXml DOM", "DOM", spec.Rows, wsMiB, domIters, () => OfficeBenchAdapters.ReadOpenXmlDom(compressed));
                Measure("B", "Compressed", "ClosedXML", "DOM", spec.Rows, wsMiB, domIters, () => OfficeBenchAdapters.ReadClosedXml(compressed, spec.Cols));
#if INCLUDE_EPPLUS
                Measure("B", "Compressed", "EPPlus (Polyform NC)", "DOM", spec.Rows, wsMiB, domIters, () => OfficeBenchAdapters.ReadEpplus(compressed, spec.Cols));
#endif
            }
            Console.WriteLine();

            Console.WriteLine($"### XLSX Write — {spec.Name}");
            Console.WriteLine("| Tier | Mode | Library | Kind | rows/s | MiB/s | p50 ms | p95 ms | B/op | Gen0/1/2 | Peak RSS MiB |");
            Console.WriteLine("|---|---|---|---|---:|---:|---:|---:|---:|---:|---:|");

            Measure("A", "Compressed", "STX.Packaging.Zip", "Stream/UTF-8", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.WriteStxStreaming(spec, CompressionLevel.Fastest));
            Measure("A", "Compressed", "BCL ZipArchive+XmlWriter", "Stream/UTF-16", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.WriteBclZipArchive(spec, CompressionLevel.Fastest));
            Measure("A", "Compressed", "BCL Package+XmlWriter", "Stream/UTF-16", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.WriteBclPackage(spec, CompressionLevel.Fastest));
            Measure("A", "Compressed", "OpenXml SAX", "Stream/SAX", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.WriteOpenXmlSax(spec));

            Measure("A", "Stored", "STX.Packaging.Zip", "Stream/UTF-8", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.WriteStxStreaming(spec, CompressionLevel.NoCompression));
            Measure("A", "Stored", "BCL ZipArchive+XmlWriter", "Stream/UTF-16", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.WriteBclZipArchive(spec, CompressionLevel.NoCompression));
            Measure("A", "Stored", "BCL Package+XmlWriter", "Stream/UTF-16", spec.Rows, wsMiB, iters, () => OfficeBenchAdapters.WriteBclPackage(spec, CompressionLevel.NoCompression));

            Measure("B", "Compressed", "MiniExcel", "Stream", spec.Rows, wsMiB, spec.Rows <= 10_000 ? iters : 1, () => OfficeBenchAdapters.WriteMiniExcel(spec));
            if (spec.Rows <= 10_000)
            {
                Measure("B", "Compressed", "ClosedXML", "DOM", spec.Rows, wsMiB, domIters, () => OfficeBenchAdapters.WriteClosedXml(spec));
            }
            Console.WriteLine();
        }
    }

    private static void Measure<T>(string tier, string mode, string library, string kind, int rows, double wsMiB, int iters, Func<T> action)
    {
        // Warmup
        _ = action();

        var times = new double[iters];
        long totalAlloc = 0;
        int g0 = 0, g1 = 0, g2 = 0;

        for (int i = 0; i < iters; i++)
        {
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            int b0 = GC.CollectionCount(0);
            int b1 = GC.CollectionCount(1);
            int b2 = GC.CollectionCount(2);
            long t0 = Stopwatch.GetTimestamp();
            _ = action();
            long t1 = Stopwatch.GetTimestamp();
            times[i] = Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds;
            totalAlloc += GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            g0 += GC.CollectionCount(0) - b0;
            g1 += GC.CollectionCount(1) - b1;
            g2 += GC.CollectionCount(2) - b2;
        }

        Array.Sort(times);
        double p50 = times[iters / 2];
        double p95 = times[(int)Math.Min(iters - 1, Math.Ceiling(iters * 0.95) - 1)];
        double rowsPerSec = rows / (p50 / 1000.0);
        double mibPerSec = wsMiB / (p50 / 1000.0);
        long bytesPerOp = totalAlloc / iters;
        double rssMiB = Environment.WorkingSet / (1024.0 * 1024.0);

        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "| {0} | {1} | {2} | {3} | {4:N0} | {5:F1} | {6:F2} | {7:F2} | {8:N0} | {9:F1}/{10:F1}/{11:F1} | {12:F1} |",
            tier, mode, library, kind, rowsPerSec, mibPerSec, p50, p95, bytesPerOp,
            (double)g0 / iters, (double)g1 / iters, (double)g2 / iters, rssMiB));
    }
}

[MemoryDiagnoser]
public class OfficeZipBdnBenchmarks
{
    private byte[] _mediumCompressed = [];
    private byte[] _mediumStored = [];

    [GlobalSetup]
    public void Setup()
    {
        _mediumCompressed = SyntheticOfficeGenerator.BuildXlsx(SyntheticOfficeGenerator.MediumXlsx, CompressionLevel.Fastest, out _);
        _mediumStored = SyntheticOfficeGenerator.BuildXlsx(SyntheticOfficeGenerator.MediumXlsx, CompressionLevel.NoCompression, out _);
    }

    [Benchmark(Baseline = true)]
    public long Read_Stx_Compressed() => OfficeBenchAdapters.ReadStxStreaming(_mediumCompressed).RowCount;

    [Benchmark]
    public long Read_Stx_Stored() => OfficeBenchAdapters.ReadStxStreaming(_mediumStored).RowCount;

    [Benchmark]
    public long Read_BclZipArchive_Compressed() => OfficeBenchAdapters.ReadBclZipArchive(_mediumCompressed).RowCount;

    [Benchmark]
    public long Read_BclPackage_Compressed() => OfficeBenchAdapters.ReadBclPackage(_mediumCompressed).RowCount;

    [Benchmark]
    public long Read_OpenXmlSax_Compressed() => OfficeBenchAdapters.ReadOpenXmlSax(_mediumCompressed).RowCount;

    [Benchmark]
    public long Read_Sylvan_Compressed() => OfficeBenchAdapters.ReadSylvan(_mediumCompressed, SyntheticOfficeGenerator.MediumXlsx.Cols).RowCount;

    [Benchmark]
    public long Read_MiniExcel_Compressed() => OfficeBenchAdapters.ReadMiniExcel(_mediumCompressed, SyntheticOfficeGenerator.MediumXlsx.Cols).RowCount;
}
