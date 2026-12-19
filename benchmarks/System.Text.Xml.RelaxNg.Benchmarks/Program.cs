using System.Diagnostics;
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
    foreach (int size in new[] { 4 * 1024, 256 * 1024, 10 * 1024 * 1024 })
    {
        var bench = new RelaxNgBench { TargetBytes = size };
        bench.Setup();
        Console.WriteLine($"=== Size {size} bytes ===");
        Measure("RNG", bench.ValidateRng);
        Measure("RNC", bench.ValidateRnc);
        Measure("MixedInterleave", bench.ValidateMixedInterleave);
        Measure("NVDL", bench.ValidateNvdl);
        Measure("XSD_Baseline", bench.ValidateXsdBaseline);
    }
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(RelaxNgBench).Assembly).Run(args);

static void Measure(string name, Func<bool> action)
{
    // Warmup
    if (!action())
        throw new InvalidOperationException($"{name} warmup failed.");
    double[] trialsMs = new double[3];
    for (int t = 0; t < 3; t++)
    {
        long start = Stopwatch.GetTimestamp();
        if (!action())
            throw new InvalidOperationException($"{name} trial {t} failed.");
        trialsMs[t] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
    Array.Sort(trialsMs);
    Console.WriteLine($"  {name,-16} median={trialsMs[1]:F3} ms (trials: {trialsMs[0]:F3}, {trialsMs[1]:F3}, {trialsMs[2]:F3})");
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
