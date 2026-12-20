using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Xml.RelaxNg;
using System.Text.Xml.RelaxNg.Nvdl;
using System.Text.Xml.Schema;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;

if (args is ["--verify"])
{
    foreach (int size in new[] { 4 * 1024, 256 * 1024, 10 * 1024 * 1024 })
    {
        var bench = new RelaxNgBench { TargetBytes = size };
        bench.Setup();
        bool rng = bench.ValidateRng();
        bool rnc = bench.ValidateRnc();
        bool mixed = bench.ValidateMixedInterleave();
        bool nvdl = bench.ValidateNvdl();
        bool xsd = bench.ValidateXsdBaseline();
        if (!rng || !rnc || !mixed || !nvdl || !xsd)
            throw new InvalidOperationException($"Benchmark verification failed for size={size}: rng={rng} rnc={rnc} mixed={mixed} nvdl={nvdl} xsd={xsd}.");
        Console.WriteLine($"Verified target={size} bytes (rng/rnc/mixed/nvdl/xsd valid)");
    }
    return;
}

if (args is ["--run"])
{
    string tfm = Assembly.GetEntryAssembly()?.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName ?? RuntimeInformation.FrameworkDescription;
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"Runtime={Environment.Version} TFM=\"{tfm}\" OS=\"{RuntimeInformation.OSDescription}\" Arch={RuntimeInformation.ProcessArchitecture} CPUs={Environment.ProcessorCount}"));
    Console.WriteLine("case | payload_B | iters | MiB/s | ops/s | p50_ms | p95_ms | alloc_B_per_op | gen0 | gen1 | gen2 | peak_rss_mb");

    // Global prime pass (~500 ms across all 5 cases on the 4 KiB payload) so RNG_4KiB vs RNC_4KiB
    // reflects steady-state Tier-1 Dynamic PGO without first-case ramp skew.
    var primeBench = new RelaxNgBench { TargetBytes = 4 * 1024 };
    primeBench.Setup();
    long primeStart = Stopwatch.GetTimestamp();
    do
    {
        if (!primeBench.ValidateRng() ||
            !primeBench.ValidateRnc() ||
            !primeBench.ValidateMixedInterleave() ||
            !primeBench.ValidateNvdl() ||
            !primeBench.ValidateXsdBaseline())
        {
            throw new InvalidOperationException("Global prime pass failed.");
        }
    }
    while (Stopwatch.GetElapsedTime(primeStart).TotalMilliseconds < 500.0);

    foreach (int size in new[] { 4 * 1024, 256 * 1024, 10 * 1024 * 1024 })
    {
        var bench = new RelaxNgBench { TargetBytes = size };
        bench.Setup();
        string tag = size >= 1024 * 1024 ? $"{size / (1024 * 1024)}MiB" : $"{size / 1024}KiB";
        Measure($"RNG_{tag}", bench.PayloadBytes, bench.ValidateRng);
        Measure($"RNC_{tag}", bench.PayloadBytes, bench.ValidateRnc);
        Measure($"MixedInterleave_{tag}", bench.MixedPayloadBytes, bench.ValidateMixedInterleave);
        Measure($"NVDL_{tag}", bench.PayloadBytes, bench.ValidateNvdl);
        Measure($"XSD_Baseline_{tag}", bench.PayloadBytes, bench.ValidateXsdBaseline);
    }
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(RelaxNgBench).Assembly).Run(args);

static void Measure(string name, int payloadBytes, Func<bool> action)
{
    // Tier-1 Dynamic PGO warmup (>= 500 ms per case)
    long warmupStart = Stopwatch.GetTimestamp();
    int warmupIters = 0;
    do
    {
        if (!action())
            throw new InvalidOperationException($"{name} warmup failed.");
        warmupIters++;
    }
    while (Stopwatch.GetElapsedTime(warmupStart).TotalMilliseconds < 500.0 || warmupIters < 3);

    double avgWarmupMs = Stopwatch.GetElapsedTime(warmupStart).TotalMilliseconds / warmupIters;
    int iterations = avgWarmupMs <= 0.001
        ? 1000
        : Math.Clamp((int)Math.Ceiling(500.0 / avgWarmupMs), 5, 1000);

    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();

    double[] samplesMs = new double[iterations];
    int g0Before = GC.CollectionCount(0);
    int g1Before = GC.CollectionCount(1);
    int g2Before = GC.CollectionCount(2);
    long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
    long batchStart = Stopwatch.GetTimestamp();

    for (int i = 0; i < iterations; i++)
    {
        long start = Stopwatch.GetTimestamp();
        if (!action())
            throw new InvalidOperationException($"{name} iteration {i} failed.");
        samplesMs[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    double totalSec = Stopwatch.GetElapsedTime(batchStart).TotalSeconds;
    long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - allocBefore;
    int g0 = GC.CollectionCount(0) - g0Before;
    int g1 = GC.CollectionCount(1) - g1Before;
    int g2 = GC.CollectionCount(2) - g2Before;

    Array.Sort(samplesMs);
    double p50 = Percentile(samplesMs, 0.50);
    double p95 = Percentile(samplesMs, 0.95);
    double opsPerSec = totalSec > 0 ? iterations / totalSec : 0;
    double mibPerSec = (payloadBytes / (1024.0 * 1024.0)) * opsPerSec;
    long allocPerOp = allocDelta / iterations;
    double peakRssMb = GetPeakRssMiB();

    Console.WriteLine(string.Format(
        CultureInfo.InvariantCulture,
        "{0} | {1} | {2} | {3:F2} | {4:F2} | {5:F3} | {6:F3} | {7} | {8} | {9} | {10} | {11:F1}",
        name, payloadBytes, iterations, mibPerSec, opsPerSec, p50, p95, allocPerOp, g0, g1, g2, peakRssMb));
}

static double Percentile(double[] sorted, double p)
{
    if (sorted.Length == 0)
        return 0;
    double idx = p * (sorted.Length - 1);
    int lo = (int)Math.Floor(idx);
    int hi = (int)Math.Ceiling(idx);
    if (lo == hi)
        return sorted[lo];
    return sorted[lo] + (sorted[hi] - sorted[lo]) * (idx - lo);
}

static double GetPeakRssMiB()
{
    if (File.Exists("/proc/self/status"))
    {
        foreach (string line in File.ReadLines("/proc/self/status"))
        {
            if (line.StartsWith("VmHWM:", StringComparison.Ordinal))
            {
                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double kb))
                    return kb / 1024.0;
            }
        }
    }
    return Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0);
}

[MemoryDiagnoser]
public class RelaxNgBench
{
    private const string EnvelopeRng = """
        <grammar xmlns="http://relaxng.org/ns/structure/1.0"
                 datatypeLibrary="http://www.w3.org/2001/XMLSchema-datatypes"
                 ns="urn:bench:doc">
          <start>
            <element name="envelope">
              <oneOrMore>
                <element name="record">
                  <attribute name="id"><data type="int"/></attribute>
                  <element name="name"><text/></element>
                  <element name="value"><data type="decimal"/></element>
                </element>
              </oneOrMore>
            </element>
          </start>
        </grammar>
        """;

    private const string EnvelopeRnc = """
        default namespace = "urn:bench:doc"
        datatypes xsd = "http://www.w3.org/2001/XMLSchema-datatypes"
        start = element envelope {
          element record {
            attribute id { xsd:int },
            element name { text },
            element value { xsd:decimal }
          }+
        }
        """;

    private const string MixedInterleaveRnc = """
        default namespace = "urn:bench:doc"
        datatypes xsd = "http://www.w3.org/2001/XMLSchema-datatypes"
        start = element envelope {
          element record {
            attribute id { xsd:int },
            mixed {
              (element name { text } & element value { xsd:decimal })
            }
          }+
        }
        """;

    private const string EnvelopeXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="urn:bench:doc"
                   xmlns:d="urn:bench:doc"
                   elementFormDefault="qualified">
          <xs:element name="envelope">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="record" maxOccurs="unbounded">
                  <xs:complexType>
                    <xs:sequence>
                      <xs:element name="name" type="xs:string"/>
                      <xs:element name="value" type="xs:decimal"/>
                    </xs:sequence>
                    <xs:attribute name="id" type="xs:int" use="required"/>
                  </xs:complexType>
                </xs:element>
              </xs:sequence>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string EnvelopeNvdl = """
        <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
          <namespace ns="urn:bench:doc">
            <validate schema="envelope.rnc" schemaType="application/relax-ng-compact-syntax"/>
          </namespace>
        </rules>
        """;

    private static readonly RelaxNgSchema RngSchema = RelaxNgSchema.CompileXml(EnvelopeRng);
    private static readonly RelaxNgSchema RncSchema = RelaxNgSchema.CompileCompact(EnvelopeRnc);
    private static readonly RelaxNgSchema MixedSchema = RelaxNgSchema.CompileCompact(MixedInterleaveRnc);
    // 10 MiB of mixed text interleaved with two elements executes >500k genuine TextDeriv transitions; raise the explicit benchmark budget.
    private static readonly RelaxNgValidationOptions MixedOptions = new() { MaxDerivativeSteps = 5_000_000 };
    private static readonly XmlCompiledSchema XsdSchema = XmlCompiledSchema.Compile(EnvelopeXsd);
    private static readonly NvdlSchema Nvdl = NvdlSchema.Compile(
        EnvelopeNvdl,
        new NvdlCompilationOptions
        {
            ResourceResolver = new DictionaryRelaxNgResourceResolver().Add("envelope.rnc", EnvelopeRnc),
        });

    private byte[] _payload = [];
    private byte[] _mixedPayload = [];

    public int PayloadBytes => _payload.Length;
    public int MixedPayloadBytes => _mixedPayload.Length;

    [Params(4 * 1024, 256 * 1024, 10 * 1024 * 1024)]
    public int TargetBytes { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var sb = new StringBuilder(TargetBytes + 128);
        sb.Append("<envelope xmlns=\"urn:bench:doc\">");
        int i = 0;
        while (sb.Length < TargetBytes)
        {
            sb.Append("<record id=\"").Append(i).Append("\"><name>Clinic ").Append(i).Append("</name><value>").Append(i).Append(".25</value></record>");
            i++;
        }
        sb.Append("</envelope>");
        _payload = Encoding.UTF8.GetBytes(sb.ToString());

        var mixedSb = new StringBuilder(TargetBytes + 128);
        mixedSb.Append("<envelope xmlns=\"urn:bench:doc\">");
        int j = 0;
        while (mixedSb.Length < TargetBytes)
        {
            if ((j & 1) == 0)
                mixedSb.Append("<record id=\"").Append(j).Append("\">note <name>Clinic ").Append(j).Append("</name> val <value>").Append(j).Append(".25</value> end</record>");
            else
                mixedSb.Append("<record id=\"").Append(j).Append("\">val <value>").Append(j).Append(".25</value> for <name>Clinic ").Append(j).Append("</name>!</record>");
            j++;
        }
        mixedSb.Append("</envelope>");
        _mixedPayload = Encoding.UTF8.GetBytes(mixedSb.ToString());
    }

    [Benchmark]
    public bool ValidateRng() => RngSchema.Validate(_payload.AsSpan()).IsValid;

    [Benchmark]
    public bool ValidateRnc() => RncSchema.Validate(_payload.AsSpan()).IsValid;

    [Benchmark]
    public bool ValidateMixedInterleave() => MixedSchema.Validate(_mixedPayload.AsSpan(), MixedOptions).IsValid;

    [Benchmark]
    public bool ValidateNvdl() => Nvdl.Validate(_payload.AsSpan()).IsValid;

    [Benchmark(Baseline = true)]
    public bool ValidateXsdBaseline() => XsdSchema.Validate(_payload.AsSpan()).IsValid;
}
