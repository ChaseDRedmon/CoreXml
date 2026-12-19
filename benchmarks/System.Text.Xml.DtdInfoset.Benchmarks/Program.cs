using System.Diagnostics;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Text.Xml.DtdInfoset;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using LegacyXmlReader = System.Xml.XmlReader;
using LegacyXmlReaderSettings = System.Xml.XmlReaderSettings;
using LegacyXmlResolver = System.Xml.XmlResolver;
using LegacyDtdProcessing = System.Xml.DtdProcessing;
using LegacyNodeType = System.Xml.XmlNodeType;

if (args is ["--verify"])
{
    foreach (int targetBytes in new[] { 4 * 1024, 256 * 1024, 5 * 1024 * 1024 })
    {
        var bench = new DtdInfosetBench { TargetBytes = targetBytes };
        bench.Setup();
        (int stxDefaults, int stxUnparsed) = bench.StxDtdInfosetCounts();
        int legacy = bench.LegacySystemXml();
        int coreNoDtd = bench.CoreAllowDtdFalseControl();
        if (stxDefaults != legacy || stxUnparsed != 1)
        {
            throw new InvalidDataException($"Mismatch at {targetBytes}B: StxDefaults={stxDefaults} (expected {legacy}), StxUnparsed={stxUnparsed} (expected 1)");
        }

        Console.WriteLine($"Verified target={targetBytes}B: StxDefaults={stxDefaults}, StxUnparsed={stxUnparsed}, LegacySystemXml={legacy}, CoreAllowDtdFalse={coreNoDtd}");
    }

    return;
}

if (args is ["--run"])
{
    Console.WriteLine($"Runtime: {Environment.Version}");
    foreach (int targetBytes in new[] { 4 * 1024, 256 * 1024, 5 * 1024 * 1024 })
    {
        var bench = new DtdInfosetBench { TargetBytes = targetBytes };
        bench.Setup();

        // Warmup
        _ = bench.StxDtdInfoset();
        _ = bench.LegacySystemXml();
        _ = bench.CoreAllowDtdFalseControl();

        int iterations = targetBytes switch
        {
            <= 4 * 1024 => 200,
            <= 256 * 1024 => 20,
            _ => 3,
        };

        double stxMs = MeasureMedianMs(bench.StxDtdInfoset, iterations);
        double legacyMs = MeasureMedianMs(bench.LegacySystemXml, iterations);
        double ctrlMs = MeasureMedianMs(bench.CoreAllowDtdFalseControl, iterations);
        Console.WriteLine($"Target={targetBytes,7}B (iters={iterations,3}): StxDtdInfoset={stxMs:F3}ms, LegacySystemXml={legacyMs:F3}ms, CoreAllowDtdFalse={ctrlMs:F3}ms");
    }

    return;
}

BenchmarkSwitcher.FromAssembly(typeof(DtdInfosetBench).Assembly).Run(args);

static double MeasureMedianMs(Func<int> action, int iterations)
{
    double[] trials = new double[3];
    for (int t = 0; t < trials.Length; t++)
    {
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++)
        {
            _ = action();
        }

        trials[t] = Stopwatch.GetElapsedTime(start).TotalMilliseconds / iterations;
    }

    Array.Sort(trials);
    return trials[1];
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

    internal (int Defaulted, int Unparsed) StxDtdInfosetCounts()
    {
        using DtdInfosetDocument doc = DtdInfosetReader.Parse(_xmlWithDtd, _options);
        return (doc.DefaultedAttributes.Count, doc.UnparsedEntities.Count);
    }

    [Benchmark]
    public int StxDtdInfoset()
    {
        (int defaulted, int unparsed) = StxDtdInfosetCounts();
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
