using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Text.Xml.DtdInfoset;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using LegacyDtdProcessing = System.Xml.DtdProcessing;
using LegacyNodeType = System.Xml.XmlNodeType;
using LegacyXmlReader = System.Xml.XmlReader;
using LegacyXmlReaderSettings = System.Xml.XmlReaderSettings;
using LegacyXmlResolver = System.Xml.XmlResolver;

if (args is ["--verify"])
{
    foreach (int targetBytes in new[] { 4 * 1024, 256 * 1024, 5 * 1024 * 1024 })
    {
        var bench = new DtdInfosetBench { TargetBytes = targetBytes };
        bench.Setup();
        int stxReaderDefaults = bench.StxDtdInfosetReader();
        (int stxParseDefaults, int stxUnparsed) = bench.StxDtdInfosetParseCounts();
        int legacy = bench.LegacySystemXml();
        int coreNoDtd = bench.CoreAllowDtdFalseControl();
        if (stxReaderDefaults != legacy || stxParseDefaults != legacy || stxUnparsed != 1 || coreNoDtd <= 0)
        {
            throw new InvalidDataException(
                $"Mismatch at {targetBytes}B: StxReaderDefaults={stxReaderDefaults}, StxParseDefaults={stxParseDefaults} (expected {legacy}), StxUnparsed={stxUnparsed} (expected 1), CoreAllowDtdFalse={coreNoDtd}");
        }

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Verified target={targetBytes}B: StxDtdInfosetReader={stxReaderDefaults}, StxDtdInfosetParse={stxParseDefaults}, StxUnparsed={stxUnparsed}, LegacySystemXml={legacy}, CoreAllowDtdFalseControl={coreNoDtd}"));
    }

    return;
}

if (args is ["--run"])
{
    string cpuInfo = GetCpuDescription();
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"TFM: {AppContext.TargetFrameworkName} | Runtime: {Environment.Version} ({RuntimeInformation.FrameworkDescription}) | OS: {RuntimeInformation.OSDescription} | Arch: {RuntimeInformation.ProcessArchitecture} | CPU: {cpuInfo} ({Environment.ProcessorCount} logical cores)"));
    Console.WriteLine("Warmup: >= 500 ms and >= 3 iterations per case (Tier-1 Dynamic PGO); GC reset before each measured case.");
    Console.WriteLine("| Case | PayloadBytes | ops/s | MiB/s | p50_ms | p95_ms | alloc_B_per_op | gen0 | gen1 | gen2 | peak_rss_mb |");
    Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");

    foreach (int targetBytes in new[] { 4 * 1024, 256 * 1024, 5 * 1024 * 1024 })
    {
        var bench = new DtdInfosetBench { TargetBytes = targetBytes };
        bench.Setup();

        (int samples, int opsPerSample) = targetBytes switch
        {
            <= 4 * 1024 => (15, 50),
            <= 256 * 1024 => (11, 5),
            _ => (7, 1),
        };

        RunCase("StxDtdInfosetReader", bench.DtdPayloadBytes, samples, opsPerSample, bench.StxDtdInfosetReader);
        RunCase("StxDtdInfosetParse", bench.DtdPayloadBytes, samples, opsPerSample, bench.StxDtdInfosetParse);
        RunCase("LegacySystemXml", bench.DtdPayloadBytes, samples, opsPerSample, bench.LegacySystemXml);
        RunCase("CoreAllowDtdFalseControl", bench.ControlPayloadBytes, samples, opsPerSample, bench.CoreAllowDtdFalseControl);
    }

    return;
}

BenchmarkSwitcher.FromAssembly(typeof(DtdInfosetBench).Assembly).Run(args);

static void RunCase(string name, int payloadBytes, int samples, int opsPerSample, Func<int> action)
{
    // Tier-1 Dynamic PGO warmup: at least 500 ms AND at least 3 iterations per case.
    int warmupIters = 0;
    long warmupStart = Stopwatch.GetTimestamp();
    while (warmupIters < 3 || Stopwatch.GetElapsedTime(warmupStart).TotalMilliseconds < 500.0)
    {
        _ = action();
        warmupIters++;
    }

    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();

    int gen0Start = GC.CollectionCount(0);
    int gen1Start = GC.CollectionCount(1);
    int gen2Start = GC.CollectionCount(2);
    long allocStart = GC.GetTotalAllocatedBytes(precise: true);

    double[] perOpMs = new double[samples];
    for (int s = 0; s < samples; s++)
    {
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < opsPerSample; i++)
        {
            _ = action();
        }

        perOpMs[s] = Stopwatch.GetElapsedTime(start).TotalMilliseconds / opsPerSample;
    }

    long allocBytes = GC.GetTotalAllocatedBytes(precise: true) - allocStart;
    int gen0 = GC.CollectionCount(0) - gen0Start;
    int gen1 = GC.CollectionCount(1) - gen1Start;
    int gen2 = GC.CollectionCount(2) - gen2Start;
    int totalOps = samples * opsPerSample;

    Array.Sort(perOpMs);
    double p50Ms = Percentile(perOpMs, 0.50);
    double p95Ms = Percentile(perOpMs, 0.95);
    double opsPerSec = p50Ms > 0 ? 1000.0 / p50Ms : 0;
    double mibPerSec = p50Ms > 0 ? (payloadBytes / (1024.0 * 1024.0)) / (p50Ms / 1000.0) : 0;
    double allocPerOp = (double)allocBytes / totalOps;
    double peakRssMb = GetPeakRssMb();

    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"| {name} | {payloadBytes} | {opsPerSec:F1} | {mibPerSec:F2} | {p50Ms:F3} | {p95Ms:F3} | {allocPerOp:F0} | {gen0} | {gen1} | {gen2} | {peakRssMb:F1} |"));
}

static double Percentile(double[] sorted, double p)
{
    if (sorted.Length == 0)
    {
        return 0;
    }

    if (sorted.Length == 1)
    {
        return sorted[0];
    }

    double index = p * (sorted.Length - 1);
    int lo = (int)Math.Floor(index);
    int hi = (int)Math.Ceiling(index);
    if (lo == hi)
    {
        return sorted[lo];
    }

    double fraction = index - lo;
    return sorted[lo] + (sorted[hi] - sorted[lo]) * fraction;
}

static double GetPeakRssMb()
{
    try
    {
        using Process proc = Process.GetCurrentProcess();
        return proc.PeakWorkingSet64 / (1024.0 * 1024.0);
    }
    catch
    {
        return 0;
    }
}

static string GetCpuDescription()
{
    if (OperatingSystem.IsLinux() && File.Exists("/proc/cpuinfo"))
    {
        try
        {
            foreach (string line in File.ReadLines("/proc/cpuinfo"))
            {
                if (line.StartsWith("model name", StringComparison.Ordinal))
                {
                    int colon = line.IndexOf(':', StringComparison.Ordinal);
                    if (colon >= 0)
                    {
                        return line[(colon + 1)..].Trim();
                    }
                }
            }
        }
        catch (IOException)
        {
        }
    }

    return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "unknown";
}

[MemoryDiagnoser]
public class DtdInfosetBench
{
    private static readonly byte[] s_catalog = """
        <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
          <public publicId="-//STX//DTD Synthetic DITA//EN" uri="dita.dtd"/>
        </catalog>
        """u8.ToArray();

    private static readonly byte[] s_dtd = """
        <!ATTLIST topic class CDATA "- topic/topic " domains CDATA "(topic hi-d)">
        <!ATTLIST section class CDATA "- topic/section ">
        <!ATTLIST p class CDATA "- topic/p ">
        <!NOTATION cgm PUBLIC "-//USA-DOD//NOTATION CGM//EN">
        <!ENTITY fig1 SYSTEM "graphics/fig1.cgm" NDATA cgm>
        """u8.ToArray();

    private byte[] _xmlWithDtd = [];
    private byte[] _xmlNoDtd = [];
    private DtdInfosetOptions _options = new();
    private LegacyXmlResolver _legacyResolver = new InMemoryLegacyResolver(s_dtd);

    [Params(4 * 1024, 256 * 1024, 5 * 1024 * 1024)]
    public int TargetBytes { get; set; }

    internal int DtdPayloadBytes => _xmlWithDtd.Length;
    internal int ControlPayloadBytes => _xmlNoDtd.Length;

    [GlobalSetup]
    public void Setup()
    {
        CatalogJailedDtdResolver jailed = CatalogJailedDtdResolver.FromInMemoryCatalog(
            s_catalog,
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["dita.dtd"] = s_dtd });

        _options = new DtdInfosetOptions
        {
            ExternalDtdResolver = jailed,
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
            MaxOutputBytes = 64 * 1024 * 1024,
            MaxCharactersInDocument = 64 * 1024 * 1024,
            MaxCharactersFromEntities = 16 * 1024 * 1024,
            MaxRecordedDefaultAttributes = 2_000_000,
        };
        _legacyResolver = new InMemoryLegacyResolver(s_dtd);

        var withDtd = new StringBuilder(TargetBytes + 1024);
        var noDtd = new StringBuilder(TargetBytes + 1024);
        withDtd.Append("<!DOCTYPE topic PUBLIC \"-//STX//DTD Synthetic DITA//EN\" \"http://example.invalid/dita.dtd\"><topic id=\"root\">");
        noDtd.Append("<topic id=\"root\">");

        const string dtdChunk = "<section><p>Value &alpha; &le; &beta; &mdash; &copy; item payload text.</p></section>";
        const string plainChunk = "<section><p>Value a &lt;= b - c item payload text.</p></section>";
        while (withDtd.Length < TargetBytes)
        {
            withDtd.Append(dtdChunk);
            noDtd.Append(plainChunk);
        }

        withDtd.Append("</topic>");
        noDtd.Append("</topic>");
        _xmlWithDtd = Encoding.UTF8.GetBytes(withDtd.ToString());
        _xmlNoDtd = Encoding.UTF8.GetBytes(noDtd.ToString());
    }

    internal (int Defaulted, int Unparsed) StxDtdInfosetParseCounts()
    {
        using DtdInfosetDocument doc = DtdInfosetReader.Parse(_xmlWithDtd, _options);
        return (doc.DefaultedAttributes.Count, doc.UnparsedEntities.Count);
    }

    [Benchmark]
    public int StxDtdInfosetReader()
    {
        int defaulted = 0;
        using var ms = new MemoryStream(_xmlWithDtd, writable: false);
        using CoreXmlReader reader = DtdInfosetReader.CreateReader(ms, _options);
        while (reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.Element && reader.MoveToFirstAttribute())
            {
                do
                {
                    if (reader.IsDefault)
                    {
                        defaulted++;
                    }
                }
                while (reader.MoveToNextAttribute());
                reader.MoveToElement();
            }
        }

        return defaulted;
    }

    [Benchmark]
    public int StxDtdInfosetParse()
    {
        (int defaulted, int unparsed) = StxDtdInfosetParseCounts();
        return defaulted + unparsed;
    }

    [Benchmark]
    public int LegacySystemXml()
    {
        var settings = new LegacyXmlReaderSettings
        {
            DtdProcessing = LegacyDtdProcessing.Parse,
            XmlResolver = _legacyResolver,
            MaxCharactersFromEntities = 16 * 1024 * 1024,
            MaxCharactersInDocument = 64 * 1024 * 1024,
        };

        int defaulted = 0;
        using var ms = new MemoryStream(_xmlWithDtd, writable: false);
        using var reader = LegacyXmlReader.Create(ms, settings);
        while (reader.Read())
        {
            if (reader.NodeType == LegacyNodeType.Element && reader.MoveToFirstAttribute())
            {
                do
                {
                    if (reader.IsDefault)
                    {
                        defaulted++;
                    }
                }
                while (reader.MoveToNextAttribute());
                reader.MoveToElement();
            }
        }

        return defaulted;
    }

    [Benchmark]
    public int CoreAllowDtdFalseControl()
    {
        using XmlDocument doc = XmlDocument.Parse(_xmlNoDtd);
        return doc.RootElement.RawUtf8Length;
    }

    private sealed class InMemoryLegacyResolver(byte[] dtdBytes) : LegacyXmlResolver
    {
        private static readonly byte[] s_entityTrailer = DtdNamedEntityTable.MathMlAndJats.Entities.Count == 0
            ? []
            : Encoding.UTF8.GetBytes(string.Concat(
                DtdNamedEntityTable.MathMlAndJats.Entities.Select(static kv =>
                    $"<!ENTITY {kv.Key} \"{string.Concat(kv.Value.EnumerateRunes().Select(static r => $"&#x{r.Value:X};"))}\">\n")));

        public override object? GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            if (absoluteUri.Host.Equals("example.invalid", StringComparison.OrdinalIgnoreCase))
            {
                byte[] combined = new byte[dtdBytes.Length + s_entityTrailer.Length];
                dtdBytes.CopyTo(combined, 0);
                s_entityTrailer.CopyTo(combined, dtdBytes.Length);
                return new MemoryStream(combined, writable: false);
            }

            return null;
        }
    }
}
