using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml;
using System.Xml.Linq;
using XmlTools.Shared;
using Serializer = System.Text.Xml.XmlSerializer;
using BclSerializer = System.Xml.Serialization.XmlSerializer;

if (args.Length > 0 && string.Equals(args[0], "--cold-flat-verify", StringComparison.Ordinal))
{
    P4Performance.ColdFlatProbe.Verify(args[1..]);
    return;
}

if (args.Length > 0 && string.Equals(args[0], "--cold-flat", StringComparison.Ordinal))
{
#if DEBUG
    throw new InvalidOperationException("Cold-flat measurements require a Release build.");
#else
    P4Performance.ColdFlatProbe.Run(args[1..]);
    return;
#endif
}

if (args.Length > 0 && string.Equals(args[0], "--cold-nested-verify", StringComparison.Ordinal))
{
    P4Performance.ColdNestedProbe.Verify(args[1..]);
    return;
}

if (args.Length > 0 && string.Equals(args[0], "--cold-nested", StringComparison.Ordinal))
{
#if DEBUG
    throw new InvalidOperationException("Cold-nested measurements require a Release build.");
#else
    P4Performance.ColdNestedProbe.Run(args[1..]);
    return;
#endif
}

if (args.Length > 0 && string.Equals(args[0], "--nested-retention-verify", StringComparison.Ordinal))
{
    P4Performance.NestedRetentionProbe.Verify(args[1..]);
    return;
}

if (args.Length > 0 && string.Equals(args[0], "--nested-retention", StringComparison.Ordinal))
{
#if DEBUG
    throw new InvalidOperationException("Retention observations require a Release build.");
#else
    P4Performance.NestedRetentionProbe.Run(args[1..]);
    return;
#endif
}

if (args.Length > 0 && string.Equals(args[0], "--token-peak-prepare", StringComparison.Ordinal))
{
    P4Performance.TokenPeakMemoryProbe.Prepare(args[1..]);
    return;
}

if (args.Length > 0 && string.Equals(args[0], "--token-peak-verify", StringComparison.Ordinal))
{
    P4Performance.TokenPeakMemoryProbe.Verify(args[1..]);
    return;
}

if (args.Length > 0 && string.Equals(args[0], "--token-peak", StringComparison.Ordinal))
{
#if DEBUG
    throw new InvalidOperationException("Peak process memory observations require a Release build.");
#else
    P4Performance.TokenPeakMemoryProbe.Run(args[1..]);
    return;
#endif
}

if (args.Length > 0 && string.Equals(args[0], "--node-edit-verify", StringComparison.Ordinal))
{
    foreach (int count in new[] { 1, 128 }) new P4Performance.EditableNodeBench { Items = count }.Setup();
    return;
}

if (args.Length > 0 && string.Equals(args[0], "--node-edit-bdn", StringComparison.Ordinal))
{
#if DEBUG
    throw new InvalidOperationException("BenchmarkDotNet measurements require a Release build.");
#else
    var reports = BenchmarkDotNet.Running.BenchmarkSwitcher.FromTypes([typeof(P4Performance.EditableNodeBench)])
        .Run(["--filter", "*", .. args[1..]]).ToArray();
    Environment.ExitCode = reports.Length > 0 && reports.All(s => !s.HasCriticalValidationErrors &&
        s.Reports.Any() && s.Reports.All(r => r.Success)) ? 0 : 1;
    return;
#endif
}

if (args.Length > 0 && string.Equals(args[0], "--bdn-verify", StringComparison.Ordinal))
{
    P4Performance.BdnSuite.Verify(args[1..]);
    return;
}

if (args.Length > 0 && string.Equals(args[0], "--bdn", StringComparison.Ordinal))
{
#if DEBUG
    throw new InvalidOperationException("BenchmarkDotNet measurements require a Release build.");
#else
    Environment.ExitCode = P4Performance.BdnSuite.Run(args[1..]);
    return;
#endif
}

#if !STX_PACKAGE_BENCH
if (args.Length > 0 && string.Equals(args[0], "--simd-verify", StringComparison.Ordinal))
{
    P4Performance.SimdKernelMicrobenchmarks.Verify();
    return;
}

if (args.Length > 0 && string.Equals(args[0], "--simd-bdn", StringComparison.Ordinal))
{
#if DEBUG
    throw new InvalidOperationException("BenchmarkDotNet measurements require a Release build.");
#else
    Environment.ExitCode = P4Performance.SimdKernelMicrobenchmarks.Run(args[1..]);
    return;
#endif
}
#endif

if (args.Length > 0 && string.Equals(args[0], "--verify-generated-utf8", StringComparison.Ordinal))
{
    GeneratedUtf8Verification.Run(args[1..]);
    return;
}

if (args.Length > 0 && string.Equals(args[0], "--write-cost", StringComparison.Ordinal))
{
    WriteCostBenchmarks.Run(args[1..]);
    return;
}

if (args.Length > 0 && string.Equals(args[0], "--generated-write-cost", StringComparison.Ordinal))
{
    WriteCostBenchmarks.RunGenerated(args[1..]);
    return;
}

if (args.Length > 0 && string.Equals(args[0], "--tokens", StringComparison.Ordinal))
{
    TokenBenchmarks.Run(args[1..]);
    return;
}

var (iterations, verifyOnly) = Parse(args);
#if DEBUG
if (!verifyOnly) throw new InvalidOperationException("Measurements require a Release build.");
#endif
Scenario[] cases = [
    Create("empty-list", new Sample { Id = 0, Name = "", Values = [] }, 1),
    Create("unicode-text", new Sample { Id = 42, Name = string.Concat(Enumerable.Repeat("Ω😀 <&> \"\r\n", 256)), Values = [1, 2, 3, 4] }, 32),
    Create("wide-list", new Sample { Id = -42, Name = "XML <sample> & Unicode Ω", Values = Enumerable.Range(-128, 256).ToList() }, 32)
];
Run(cases, iterations, verifyOnly: true); // Establish valid controls before expecting any deliberate failure.
SelfCheck(cases);
var trials = Run(cases, iterations, verifyOnly);
Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {
    Profile = "equivalent-xml-string-api-v1", VerifyOnly = verifyOnly,
    Framework = RuntimeInformation.FrameworkDescription, OS = RuntimeInformation.OSDescription,
    Architecture = RuntimeInformation.ProcessArchitecture.ToString(), LogicalProcessors = Environment.ProcessorCount,
    ServerGC = GCSettings.IsServerGC, Stopwatch.Frequency, WarmupsPerOperation = 1000, Rounds = 6,
    RequestedIterations = iterations,
    Cases = cases.Select(c => new {
        c.Name, Iterations = Math.Max(1, iterations / c.Divisor), c.Divisor,
        WireCharacters = c.Wire.Length, WireUtf8Bytes = Encoding.UTF8.GetByteCount(c.Wire),
        WireSha256 = Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false, true).GetBytes(c.Wire))),
        Operations = c.Operations.Select(op => {
            string? output = op.Write ? (string)op.Invoke()! : null;
            return new {
                op.Name,
                MedianNs = verifyOnly ? (double?)null : Median(trials.Where(t => string.Equals(t.Case, c.Name, StringComparison.Ordinal) && string.Equals(t.Operation, op.Name, StringComparison.Ordinal)).Select(t => t.Ns)),
                MedianBytes = verifyOnly ? (double?)null : Median(trials.Where(t => string.Equals(t.Case, c.Name, StringComparison.Ordinal) && string.Equals(t.Operation, op.Name, StringComparison.Ordinal)).Select(t => t.Bytes)),
                PostRunOutput = output is null ? null : new {
                    Utf8Bytes = Encoding.UTF8.GetByteCount(output),
                    Sha256 = Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false, true).GetBytes(output))),
                    ByteEqualToCommonWire = string.Equals(c.Wire, output, StringComparison.Ordinal)
                }
            };
        })
    }),
    Trials = trials,
    Limits = "Local warm string API probe; library writes use the public candidate writer (empty converters). Library reads and BCL deserialization use the bounded public candidate reader, including wrapper costs. BCL deserialization additionally includes the nonshipping synchronous Core-to-framework reader bridge and atom-table view allocation/dispatch costs; validation-only XDocument loads use the same bridge outside timed operations. BCL writes use native XmlWriter. These are not matched native backends. BCL writes use comparison-only empty-tag normalization in framework XML trees; raw outputs are untouched, not byte-identical. Post-run hashes are endpoint observations. Thread allocations only. No CPU isolation, cold-start, stack/allocation profile, regression threshold or superiority claim."
}, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

static (int Iterations, bool VerifyOnly) Parse(string[] args)
{
    if (args.Length > 1) throw new ArgumentException("Use [positive iterations] or --verify-only.");
    if (args.Length == 1 && string.Equals(args[0], "--verify-only", StringComparison.Ordinal)) return (20_000, true);
    int count = args.Length == 0 ? 20_000 : int.Parse(args[0], CultureInfo.InvariantCulture);
    if (count <= 0) throw new ArgumentOutOfRangeException(nameof(args), "Iterations must be positive.");
    return (count, false);
}

static Scenario Create(string name, Sample value, int divisor)
{
    var reflection = new XmlSerializerOptions();
    var generated = new XmlSerializerOptions { TypeInfoResolver = SampleContext.Default };
    var readerOptions = new XmlSerializerOptions(); // Same bounded public candidate reader as the library paths, not bare BCL input.
    var bcl = new BclSerializer(typeof(Sample));
    var namespaces = new System.Xml.Serialization.XmlSerializerNamespaces(); namespaces.Add("", "");
    string wire = Serializer.Serialize(value, reflection);
    return new Scenario(name, value, wire, divisor, [
        new("reflection write", true, () => Serializer.Serialize(value, reflection)),
        new("generated write", true, () => Serializer.Serialize(value, generated)),
        new("BCL write", true, () => {
            using var text = new StringWriter(CultureInfo.InvariantCulture);
            using (var writer = XmlWriter.Create(text, new XmlWriterSettings {
                Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true, Indent = false,
                CloseOutput = false, CheckCharacters = true, NewLineHandling = NewLineHandling.Entitize,
                ConformanceLevel = ConformanceLevel.Document
            })) bcl.Serialize(writer, value, namespaces);
            return text.ToString();
        }),
        new("reflection read", false, () => Serializer.Deserialize<Sample>(wire, reflection)),
        new("generated read", false, () => Serializer.Deserialize<Sample>(wire, generated)),
        new("BCL read", false, () => {
            using var text = new StringReader(wire);
            using var reader = readerOptions.CreateReader(text);
            using var view = new CoreXmlFrameworkReader(reader);
            var result = bcl.Deserialize(view);
            if (!P4Performance.BclDocument.IsComplete(view)) throw new XmlException("Content after the root element.");
            return result;
        })
    ]);
}

static List<Trial> Run(Scenario[] cases, int iterations, bool verifyOnly)
{
    // All cases must pass before ANY warmup/timing, not just before their own measurement.
    foreach (var c in cases)
        foreach (var op in c.Operations)
            if (string.Equals(op.Name, "BCL write", StringComparison.Ordinal)) CheckXml(c.Wire, op.Invoke(), c.Name + "/" + op.Name);
            else if (op.Write) CheckWire(c.Wire, op.Invoke(), c.Name + "/" + op.Name);
            else CheckModel(c.Value, op.Invoke(), c.Name + "/" + op.Name);
    var trials = new List<Trial>();
    if (verifyOnly) return trials;
    foreach (var c in cases)
        foreach (var op in c.Operations)
            for (int i = 0; i < 1000; i++) GC.KeepAlive(op.Invoke());
    foreach (var c in cases)
    {
        int count = Math.Max(1, iterations / c.Divisor);
        for (int round = 0; round < 6; round++)
        for (int position = 0; position < c.Operations.Length; position++)
        {
            var op = c.Operations[(round + position) % c.Operations.Length];
            long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++) GC.KeepAlive(op.Invoke());
            double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / count;
            double bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / (double)count;
            trials.Add(new Trial(c.Name, op.Name, round, position, count, ns, bytes));
        }
    }
    return trials;
}

static void CheckWire(string expected, object? actual, string label)
{
    if (actual is not string wire || !string.Equals(expected, wire, StringComparison.Ordinal))
        throw new InvalidOperationException("Benchmark validation: wire mismatch at " + label + "\nExpected: " + expected + "\nActual: " + actual);
}
static void CheckXml(string expected, object? actual, string label)
{
    if (actual is not string xml || !XNode.DeepEquals(Tree(expected), Tree(xml)))
        throw new InvalidOperationException("Benchmark validation: XML tree mismatch at " + label);
}
static XDocument Tree(string xml)
{
    using var text = new StringReader(xml);
    using var reader = new XmlSerializerOptions().CreateReader(text);
    var tree = XDocument.Load(new CoreXmlFrameworkReader(reader), LoadOptions.PreserveWhitespace);
    if (tree.Declaration is not null) throw new InvalidOperationException("Benchmark validation: unexpected declaration.");
    // DeepEquals distinguishes null content from empty-string content: normalize only that spelling flag.
    foreach (var element in tree.Descendants()) if (element.IsEmpty) element.Value = "";
    return tree;
}
static void CheckModel(Sample expected, object? actual, string label)
{
    if (actual is not Sample value || value.Id != expected.Id || !string.Equals(value.Name, expected.Name, StringComparison.Ordinal) ||
        value.Values is null || !expected.Values.SequenceEqual(value.Values))
        throw new InvalidOperationException("Benchmark validation: model mismatch at " + label);
}
static double Median(IEnumerable<double> samples)
{
    var values = samples.Order().ToArray();
    return (values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2;
}
static void ExpectMismatch(Action action)
{
    try { action(); }
    catch (InvalidOperationException ex) when (ex.Message.StartsWith("Benchmark validation:", StringComparison.Ordinal)) { return; }
    throw new InvalidOperationException("Self-check failed to reject a mismatch.");
}
static void SelfCheck(Scenario[] cases)
{
    ExpectMismatch(() => CheckWire(cases[0].Wire, cases[0].Wire + " ", "tampered wire"));
    CheckXml(cases[0].Wire, cases[0].Wire.Replace("<Name></Name>", "<Name />", StringComparison.Ordinal), "empty spelling");
    ExpectMismatch(() => CheckXml(cases[0].Wire, cases[0].Wire.Replace("<Id>0</Id>", "<Id>1</Id>", StringComparison.Ordinal), "changed Id"));
    ExpectMismatch(() => CheckXml(cases[0].Wire, cases[0].Wire.Replace("<Id>0</Id>", "", StringComparison.Ordinal).Replace("</Sample>", "<Id>0</Id></Sample>", StringComparison.Ordinal), "reordered child"));
    var expected = cases[2].Value;
    Sample[] wrong = [
        new() { Id = 0, Name = expected.Name, Values = expected.Values },
        new() { Id = expected.Id, Name = "wrong", Values = expected.Values },
        new() { Id = expected.Id, Name = expected.Name, Values = expected.Values.Skip(1).ToList() },
        new() { Id = expected.Id, Name = expected.Name, Values = expected.Values.Select(v => v + 1).ToList() },
        new() { Id = expected.Id, Name = expected.Name, Values = expected.Values.AsEnumerable().Reverse().ToList() }
    ];
    foreach (var value in wrong) ExpectMismatch(() => CheckModel(expected, value, "tampered model"));
    int calls = 0;
    var first = cases[0] with { Operations = cases[0].Operations.Select(op => op with { Invoke = () => { calls++; return op.Invoke(); } }).ToArray() };
    var broken = cases[1] with { Operations = cases[1].Operations.Select(op => op.Write ? op with { Invoke = () => "tampered" } : op).ToArray() };
    ExpectMismatch(() => Run([first, broken], 1, verifyOnly: false));
    if (calls != 6) throw new InvalidOperationException("Self-check: failed preflight reached warmup/timing.");
    if (Median([4, 1, 3, 2]) != 2.5) throw new InvalidOperationException("Self-check: median.");
}

internal sealed record Operation(string Name, bool Write, Func<object?> Invoke);
internal sealed record Scenario(string Name, Sample Value, string Wire, int Divisor, Operation[] Operations);
internal sealed record Trial(string Case, string Operation, int Round, int Position, int Iterations, double Ns, double Bytes);

public class Sample
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    [System.Xml.Serialization.XmlArrayItem("Item")] public List<int> Values { get; set; } = [];
}
[XmlSerializable(typeof(Sample))]
public partial class SampleContext : XmlSerializerContext;
