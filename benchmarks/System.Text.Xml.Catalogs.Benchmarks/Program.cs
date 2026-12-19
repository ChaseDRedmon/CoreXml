using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Xml.Catalogs;
using System.Text.Xml.Schema;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using BclXmlReader = System.Xml.XmlReader;
using BclXmlReaderSettings = System.Xml.XmlReaderSettings;
using BclXmlResolver = System.Xml.XmlResolver;
using BclXmlSchemaSet = System.Xml.Schema.XmlSchemaSet;

namespace SystemTextXml.Catalogs.Benchmarks;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Contains("--bdn", StringComparer.Ordinal))
        {
            BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args.Where(a => !string.Equals(a, "--bdn", StringComparison.Ordinal)).ToArray());
            return 0;
        }

        if (args.Contains("--verify", StringComparer.Ordinal))
            return RunVerify();

        return RunQuickTable();
    }

    private static int RunVerify()
    {
        foreach (int size in new[] { 100, 1_000, 10_000 })
        {
            CatalogFixture fixture = CatalogFixture.Create(size);
            var options = new XmlCatalogOptions { MaxEntries = Math.Max(100_000, size * 8) };
            XmlCatalog compiled = XmlCatalog.Parse(fixture.CatalogUtf8, options, "catalog.xml", fixture.DelegateLoader);

            if (!compiled.TryResolvePublic(fixture.SamplePublicId, out _) ||
                !compiled.TryResolveSystem(fixture.SampleSystemId, out _) ||
                !compiled.TryResolveUri(fixture.SampleUri, out _) ||
                !compiled.TryResolveUri(fixture.SampleRewriteExactUri, out string? rwExact) ||
                !string.Equals(rwExact, fixture.ExpectedRewriteExact, StringComparison.Ordinal) ||
                !compiled.TryResolveUri(fixture.SampleRewriteRemainderUri, out string? rwRem) ||
                !string.Equals(rwRem, fixture.ExpectedRewriteRemainder, StringComparison.Ordinal) ||
                !compiled.TryResolveUri(fixture.SampleUriSuffix, out string? sufRes) ||
                !string.Equals(sufRes, fixture.ExpectedUriSuffix, StringComparison.Ordinal) ||
                !compiled.TryResolveUri(fixture.SampleDelegateUri, out string? delRes) ||
                !string.Equals(delRes, fixture.ExpectedDelegateUri, StringComparison.Ordinal))
            {
                Console.Error.WriteLine($"VERIFY FAIL: lookup miss/mismatch for size={size}");
                return 1;
            }

            // Warm up before checking allocations.
            for (int i = 0; i < 100; i++)
            {
                _ = compiled.TryResolveUri(fixture.SampleUri, out _);
                _ = compiled.TryResolveSystem(fixture.SampleSystemId, out _);
                _ = compiled.TryResolvePublic(fixture.SamplePublicId, out _);
                _ = compiled.TryResolveUri(fixture.SampleRewriteExactUri, out _);
                _ = compiled.TryResolveUri(fixture.SampleUriSuffix, out _);
                _ = compiled.TryResolveUri(fixture.SampleDelegateUri, out _);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                _ = compiled.TryResolveUri(fixture.SampleUri, out _);
                _ = compiled.TryResolveSystem(fixture.SampleSystemId, out _);
                _ = compiled.TryResolvePublic(fixture.SamplePublicId, out _);
                _ = compiled.TryResolveUri(fixture.SampleRewriteExactUri, out _);
                _ = compiled.TryResolveUri(fixture.SampleUriSuffix, out _);
                _ = compiled.TryResolveUri(fixture.SampleDelegateUri, out _);
            }
            long alloc = GC.GetAllocatedBytesForCurrentThread() - before;
            if (alloc != 0)
            {
                Console.Error.WriteLine($"VERIFY FAIL: expected 0 B warm lookup alloc for size={size}, got {alloc} B");
                return 1;
            }

            XmlCompiledSchema stxSchema = fixture.CompileStxOfflineSchema(compiled);
            if (!stxSchema.Validate(fixture.SampleValidXml).IsValid)
            {
                Console.Error.WriteLine($"VERIFY FAIL: STX offline XSD rejected valid doc for size={size}");
                return 1;
            }

            BclXmlSchemaSet bclSchema = fixture.CompileBclOfflineSchema(compiled);
            if (bclSchema.Count < 3)
            {
                Console.Error.WriteLine($"VERIFY FAIL: BCL offline XSD count < 3 for size={size}");
                return 1;
            }
        }

        Console.WriteLine("PASS System.Text.Xml.Catalogs.Benchmarks --verify");
        return 0;
    }

    private static int RunQuickTable()
    {
        Console.WriteLine("| Benchmark | Rules | Time | Alloc (B/op) | Peak RSS (MB) |");
        Console.WriteLine("|---|---:|---:|---:|---:|");

        foreach (int size in new[] { 100, 1_000, 10_000 })
        {
            CatalogFixture fixture = CatalogFixture.Create(size);
            var options = new XmlCatalogOptions { MaxEntries = Math.Max(100_000, size * 8) };

            // Cold compile
            XmlCatalog compiled = XmlCatalog.Parse(fixture.CatalogUtf8, options, "catalog.xml", fixture.DelegateLoader);
            (double coldMs, long coldAlloc) = MeasureMs(5, () => XmlCatalog.Parse(fixture.CatalogUtf8, options, "catalog.xml", fixture.DelegateLoader));
            PrintRow("Catalog.Compile (cold)", size, $"{coldMs:F3} ms/op", coldAlloc);

            // Warm exact lookups
            (double uriNs, long uriAlloc) = MeasureNs(200_000, () => compiled.TryResolveUri(fixture.SampleUri, out _));
            PrintRow("Catalog.TryResolveUri (exact)", size, $"{uriNs:F1} ns/op", uriAlloc);

            (double sysNs, long sysAlloc) = MeasureNs(200_000, () => compiled.TryResolveSystem(fixture.SampleSystemId, out _));
            PrintRow("Catalog.TryResolveSystem (exact)", size, $"{sysNs:F1} ns/op", sysAlloc);

            (double pubNs, long pubAlloc) = MeasureNs(200_000, () => compiled.TryResolvePublic(fixture.SamplePublicId, out _));
            PrintRow("Catalog.TryResolvePublic (exact)", size, $"{pubNs:F1} ns/op", pubAlloc);

            // Warm radix-trie lookups (100 / 1,000 / 10,000 rules EACH)
            (double rwExactNs, long rwExactAlloc) = MeasureNs(200_000, () => compiled.TryResolveUri(fixture.SampleRewriteExactUri, out _));
            PrintRow("Catalog.RewriteURI (exact-prefix)", size, $"{rwExactNs:F1} ns/op", rwExactAlloc);

            (double rwRemNs, long rwRemAlloc) = MeasureNs(200_000, () => compiled.TryResolveUri(fixture.SampleRewriteRemainderUri, out _));
            PrintRow("Catalog.RewriteURI (remainder)", size, $"{rwRemNs:F1} ns/op", rwRemAlloc);

            (double sufNs, long sufAlloc) = MeasureNs(200_000, () => compiled.TryResolveUri(fixture.SampleUriSuffix, out _));
            PrintRow("Catalog.UriSuffix (warm)", size, $"{sufNs:F1} ns/op", sufAlloc);

            (double delNs, long delAlloc) = MeasureNs(200_000, () => compiled.TryResolveUri(fixture.SampleDelegateUri, out _));
            PrintRow("Catalog.DelegateURI (warm)", size, $"{delNs:F1} ns/op", delAlloc);

            // Multi-file offline XSD 1.0 compile (STX vs System.Xml)
            (double stxMs, long stxAlloc) = MeasureMs(20, () => fixture.CompileStxOfflineSchema(compiled));
            PrintRow("XSD 1.0 Compile STX + Catalog", size, $"{stxMs:F3} ms/op", stxAlloc);

            (double bclMs, long bclAlloc) = MeasureMs(20, () => fixture.CompileBclOfflineSchema(compiled));
            PrintRow("XSD 1.0 Compile System.Xml + XmlResolver", size, $"{bclMs:F3} ms/op", bclAlloc);
        }

        return 0;
    }

    private static (double MsPerOp, long AllocPerOp) MeasureMs(int iterations, Action action)
    {
        action();
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        long t0 = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++)
            action();
        double elapsedMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        long alloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        return (elapsedMs / iterations, alloc / iterations);
    }

    private static (double NsPerOp, long AllocPerOp) MeasureNs(int iterations, Action action)
    {
        for (int i = 0; i < 50_000; i++)
            action();
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        long t0 = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++)
            action();
        double elapsedNs = Stopwatch.GetElapsedTime(t0).TotalNanoseconds;
        long alloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        return (elapsedNs / iterations, alloc / iterations);
    }

    private static void PrintRow(string name, int size, string time, long allocBytes)
    {
        using var proc = Process.GetCurrentProcess();
        double rssMb = proc.WorkingSet64 / (1024.0 * 1024.0);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {name} | {size:N0} | {time} | {allocBytes:N0} | {rssMb:F1} |"));
    }
}

[MemoryDiagnoser]
public class CatalogBenchmarks
{
    private CatalogFixture _fixture = null!;
    private XmlCatalog _catalog = null!;
    private XmlCatalogOptions _options = null!;

    [Params(100, 1_000, 10_000)]
    public int EntryCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _fixture = CatalogFixture.Create(EntryCount);
        _options = new XmlCatalogOptions { MaxEntries = Math.Max(100_000, EntryCount * 8) };
        _catalog = XmlCatalog.Parse(_fixture.CatalogUtf8, _options, "catalog.xml", _fixture.DelegateLoader);
    }

    [Benchmark]
    public XmlCatalog ColdCompile() =>
        XmlCatalog.Parse(_fixture.CatalogUtf8, _options, "catalog.xml", _fixture.DelegateLoader);

    [Benchmark]
    public bool WarmUriLookup() => _catalog.TryResolveUri(_fixture.SampleUri, out _);

    [Benchmark]
    public bool WarmSystemLookup() => _catalog.TryResolveSystem(_fixture.SampleSystemId, out _);

    [Benchmark]
    public bool WarmPublicLookup() => _catalog.TryResolvePublic(_fixture.SamplePublicId, out _);

    [Benchmark]
    public bool WarmRewriteUriExact() => _catalog.TryResolveUri(_fixture.SampleRewriteExactUri, out _);

    [Benchmark]
    public bool WarmRewriteUriRemainder() => _catalog.TryResolveUri(_fixture.SampleRewriteRemainderUri, out _);

    [Benchmark]
    public bool WarmUriSuffix() => _catalog.TryResolveUri(_fixture.SampleUriSuffix, out _);

    [Benchmark]
    public bool WarmDelegateUri() => _catalog.TryResolveUri(_fixture.SampleDelegateUri, out _);

    [Benchmark]
    public XmlCompiledSchema OfflineXsdCompile_Stx() => _fixture.CompileStxOfflineSchema(_catalog);

    [Benchmark]
    public BclXmlSchemaSet OfflineXsdCompile_SystemXml() => _fixture.CompileBclOfflineSchema(_catalog);
}

internal sealed class CatalogFixture
{
    private readonly Dictionary<string, ReadOnlyMemory<byte>> _delegates;
    private readonly Dictionary<string, ReadOnlyMemory<byte>> _schemas;
    private readonly string _rootXsd;

    public byte[] CatalogUtf8 { get; }
    public string SamplePublicId { get; }
    public string SampleSystemId { get; }
    public string SampleUri { get; }
    public string SampleRewriteExactUri { get; }
    public string ExpectedRewriteExact { get; }
    public string SampleRewriteRemainderUri { get; }
    public string ExpectedRewriteRemainder { get; }
    public string SampleUriSuffix { get; }
    public string ExpectedUriSuffix { get; }
    public string SampleDelegateUri { get; }
    public string ExpectedDelegateUri { get; }
    public string SampleValidXml { get; }
    public Func<string, ReadOnlyMemory<byte>?> DelegateLoader { get; }

    private CatalogFixture(
        byte[] catalogUtf8,
        Dictionary<string, ReadOnlyMemory<byte>> delegates,
        Dictionary<string, ReadOnlyMemory<byte>> schemas,
        string rootXsd,
        string samplePublicId,
        string sampleSystemId,
        string sampleUri,
        string sampleRewriteExactUri,
        string expectedRewriteExact,
        string sampleRewriteRemainderUri,
        string expectedRewriteRemainder,
        string sampleUriSuffix,
        string expectedUriSuffix,
        string sampleDelegateUri,
        string expectedDelegateUri,
        string sampleValidXml)
    {
        CatalogUtf8 = catalogUtf8;
        _delegates = delegates;
        _schemas = schemas;
        _rootXsd = rootXsd;
        SamplePublicId = samplePublicId;
        SampleSystemId = sampleSystemId;
        SampleUri = sampleUri;
        SampleRewriteExactUri = sampleRewriteExactUri;
        ExpectedRewriteExact = expectedRewriteExact;
        SampleRewriteRemainderUri = sampleRewriteRemainderUri;
        ExpectedRewriteRemainder = expectedRewriteRemainder;
        SampleUriSuffix = sampleUriSuffix;
        ExpectedUriSuffix = expectedUriSuffix;
        SampleDelegateUri = sampleDelegateUri;
        ExpectedDelegateUri = expectedDelegateUri;
        SampleValidXml = sampleValidXml;
        DelegateLoader = key => _delegates.TryGetValue(key, out ReadOnlyMemory<byte> bytes) ? bytes : null;
    }

    public static CatalogFixture Create(int ruleCount)
    {
        var sb = new StringBuilder(ruleCount * 280);
        sb.Append("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\" prefer=\"public\">");

        int exactCount = Math.Max(1, Math.Min(ruleCount, 500));
        int exactMid = exactCount / 2;
        int ruleMid = ruleCount / 2;

        for (int i = 0; i < exactCount; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<public publicId=\"-//Bench//Pub {i}//EN\" uri=\"pub/{i}.dtd\"/>");
            sb.Append(CultureInfo.InvariantCulture, $"<system systemId=\"http://bench.invalid/sys/{i}.xsd\" uri=\"sys/{i}.xsd\"/>");
            sb.Append(CultureInfo.InvariantCulture, $"<uri name=\"http://bench.invalid/uri/{i}\" uri=\"uri/{i}.xsd\"/>");
        }

        // Populate ruleCount entries EACH for rewriteURI, uriSuffix, and delegateURI.
        for (int i = 0; i < ruleCount; i++)
        {
            int g1 = i % 10;
            int g2 = (i / 10) % 10;
            sb.Append(CultureInfo.InvariantCulture, $"<rewriteURI uriStartString=\"http://bench.invalid/rw/g{g1}/s{g2}/r{i}/\" rewritePrefix=\"rw/{i}/\"/>");
            sb.Append(CultureInfo.InvariantCulture, $"<uriSuffix uriSuffix=\"/s{g2}/g{g1}/item-{i}.xsd\" uri=\"suf/{i}.xsd\"/>");
            sb.Append(CultureInfo.InvariantCulture, $"<delegateURI uriStartString=\"http://bench.invalid/del/g{g1}/s{g2}/d{i}/\" catalog=\"delegate-{i & 15}.xml\"/>");
        }

        sb.Append("<uri name=\"http://bench.invalid/xsd/types\" uri=\"schemas/types.xsd\"/>");
        sb.Append("<uri name=\"http://bench.invalid/xsd/address\" uri=\"schemas/address.xsd\"/>");
        sb.Append("</catalog>");

        int mg1 = ruleMid % 10;
        int mg2 = (ruleMid / 10) % 10;
        int delBucket = ruleMid & 15;

        string sampleRewriteExact = string.Create(CultureInfo.InvariantCulture, $"http://bench.invalid/rw/g{mg1}/s{mg2}/r{ruleMid}/");
        string expectedRewriteExact = string.Create(CultureInfo.InvariantCulture, $"rw/{ruleMid}/");
        string sampleRewriteRemainder = string.Create(CultureInfo.InvariantCulture, $"{sampleRewriteExact}schema.xsd");
        string expectedRewriteRemainder = string.Create(CultureInfo.InvariantCulture, $"{expectedRewriteExact}schema.xsd");
        string sampleSuffix = string.Create(CultureInfo.InvariantCulture, $"http://other.invalid/prefix/s{mg2}/g{mg1}/item-{ruleMid}.xsd");
        string expectedSuffix = string.Create(CultureInfo.InvariantCulture, $"suf/{ruleMid}.xsd");
        string sampleDelegate = string.Create(CultureInfo.InvariantCulture, $"http://bench.invalid/del/g{mg1}/s{mg2}/d{ruleMid}/extra");
        string expectedDelegate = string.Create(CultureInfo.InvariantCulture, $"schemas/extra-{delBucket}.xsd");

        var delegates = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        for (int b = 0; b < 16; b++)
        {
            delegates[string.Create(CultureInfo.InvariantCulture, $"delegate-{b}.xml")] = Encoding.UTF8.GetBytes(
                string.Create(CultureInfo.InvariantCulture, $"""
                    <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                      <uri name="{sampleDelegate}" uri="schemas/extra-{b}.xsd"/>
                    </catalog>
                    """));
        }

        var schemas = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["schemas/types.xsd"] = Encoding.UTF8.GetBytes("""
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:bench:types" elementFormDefault="qualified">
                  <xs:simpleType name="Code">
                    <xs:restriction base="xs:string">
                      <xs:minLength value="2"/>
                    </xs:restriction>
                  </xs:simpleType>
                </xs:schema>
                """),
            ["schemas/address.xsd"] = Encoding.UTF8.GetBytes("""
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:bench:address" elementFormDefault="qualified">
                  <xs:complexType name="Address">
                    <xs:sequence>
                      <xs:element name="city" type="xs:string"/>
                    </xs:sequence>
                  </xs:complexType>
                </xs:schema>
                """),
        };

        const string rootXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                       xmlns:t="urn:bench:types"
                       xmlns:a="urn:bench:address"
                       targetNamespace="urn:bench:order"
                       elementFormDefault="qualified">
              <xs:import namespace="urn:bench:types" schemaLocation="http://bench.invalid/xsd/types"/>
              <xs:import namespace="urn:bench:address" schemaLocation="http://bench.invalid/xsd/address"/>
              <xs:element name="order">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="code" type="t:Code"/>
                    <xs:element name="addr" type="a:Address"/>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        const string sampleValidXml = "<order xmlns=\"urn:bench:order\" xmlns:a=\"urn:bench:address\"><code>OK</code><addr><a:city>NYC</a:city></addr></order>";

        return new CatalogFixture(
            Encoding.UTF8.GetBytes(sb.ToString()),
            delegates,
            schemas,
            rootXsd,
            string.Create(CultureInfo.InvariantCulture, $"-//Bench//Pub {exactMid}//EN"),
            string.Create(CultureInfo.InvariantCulture, $"http://bench.invalid/sys/{exactMid}.xsd"),
            string.Create(CultureInfo.InvariantCulture, $"http://bench.invalid/uri/{exactMid}"),
            sampleRewriteExact,
            expectedRewriteExact,
            sampleRewriteRemainder,
            expectedRewriteRemainder,
            sampleSuffix,
            expectedSuffix,
            sampleDelegate,
            expectedDelegate,
            sampleValidXml);
    }

    public XmlCompiledSchema CompileStxOfflineSchema(XmlCatalog catalog)
    {
        var resolver = new CatalogSchemaResolver(catalog, key => _schemas.TryGetValue(key, out ReadOnlyMemory<byte> b) ? b : null);
        var set = new XmlSchemaSet();
        set.Add("urn:bench:order", _rootXsd);
        return set.Compile(new XmlSchemaCompilationOptions { Resolver = resolver });
    }

    public BclXmlSchemaSet CompileBclOfflineSchema(XmlCatalog catalog)
    {
        var set = new BclXmlSchemaSet
        {
            XmlResolver = new BclCatalogXmlResolver(catalog, _schemas),
        };
        using var sr = new StringReader(_rootXsd);
        using var xr = BclXmlReader.Create(sr, new BclXmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit });
        set.Add("urn:bench:order", xr);
        set.Compile();
        return set;
    }

    private sealed class BclCatalogXmlResolver(XmlCatalog catalog, Dictionary<string, ReadOnlyMemory<byte>> schemas) : BclXmlResolver
    {
        public override object? GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            if (catalog.TryResolveUri(absoluteUri.OriginalString, out string? mapped) &&
                schemas.TryGetValue(mapped, out ReadOnlyMemory<byte> bytes))
            {
                return new MemoryStream(bytes.ToArray(), writable: false);
            }

            return null;
        }
    }
}
