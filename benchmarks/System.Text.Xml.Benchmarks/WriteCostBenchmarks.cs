using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml;
using Serializer = System.Text.Xml.XmlSerializer;

// Benchmark-only fixed-model comparisons; neither command is an options-capable serializer.
// The original --write-cost route remains a handwritten control, not a generated-handler result.
internal static class WriteCostBenchmarks
{
    private static readonly System.Text.Json.JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };

    public static void Run(string[] args) => RunCore(args, generated: false);

    public static void RunGenerated(string[] args) => RunCore(args, generated: true);

    private static void RunCore(string[] args, bool generated)
    {
        bool verify = args.Length == 1 && string.Equals(args[0], "--verify-only", StringComparison.Ordinal);
        if (args.Length != 0 && !verify)
            throw new ArgumentException(generated
                ? "Use --generated-write-cost [--verify-only]. No serializer options are accepted."
                : "Use --write-cost [--verify-only]. No serializer options are accepted.");
#if DEBUG
        if (!verify) throw new InvalidOperationException("Measurements require Release.");
#endif
        const int warmups = 1000, rounds = 16, maxIterations = 10_000_000, maxCalibrationBatches = 25;
        const double targetMs = 250, batchLimitSeconds = 10, runLimitSeconds = 120;
        var run = Stopwatch.StartNew();
        // The explicit command selects only this fixture and default profile before model/output effects.
        // The comparison uses public serializer dispatch; the direct control has no runtime
        // capability probe or fallback to the handwritten control.
        XmlSerializerOptions? selectedOptions = null;
        if (generated)
        {
            selectedOptions = new XmlSerializerOptions { TypeInfoResolver = WriteCostContext.Default };
            selectedOptions.MakeReadOnly();
        }
        var value = new WriteCostSample { Id = -42, Name = "Ω😀 <&> \"\r\n", Enabled = true };
        const string wire = "<WriteCostSample><Id>-42</Id><Name>Ω😀 &lt;&amp;&gt; \"&#xD;\n</Name><Enabled>true</Enabled></WriteCostSample>";
        var options = selectedOptions ?? new XmlSerializerOptions { TypeInfoResolver = WriteCostContext.Default };
        Func<string>[] operations = generated
            ? [() => Serializer.Serialize(value, options), () => GeneratedWriteCostHandler.Serialize(value)]
            : [() => Serializer.Serialize(value, options), () => WriteNative(value)];
        string[] names = ["generated metadata string API", generated
            ? "build-time generated direct writer" : "hand-written fixed-model writer"];
        void Check(string actual)
        {
            if (!string.Equals(actual, wire, StringComparison.Ordinal))
                throw new InvalidOperationException("Benchmark validation: literal wire mismatch. Actual: " + actual);
        }
        void Validate() { foreach (var op in operations) Check(op()); }
        void Deadline()
        {
            if (run.Elapsed.TotalSeconds >= runLimitSeconds)
                throw new InvalidOperationException("Write-cost run exceeded 120 seconds; no successful result.");
        }
        if (generated) ValidateGenerated(options);
        Validate(); // Every implementation validates before ANY warmup/calibration.
        bool rejected = false;
        try { Check(wire + " "); }
        catch (InvalidOperationException) { rejected = true; }
        if (!rejected) throw new InvalidOperationException("Wire mismatch self-check failed.");
        var calibration = new List<Sample>();
        var trials = new List<Sample>();
        Sample Measure(int operation, int count, int round, int position)
        {
            Deadline();
            var op = operations[operation];
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            long allocated = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++)
            {
                GC.KeepAlive(op());
                // Cooperative bounds, including their overhead; cannot interrupt one synchronous call.
                if (Stopwatch.GetElapsedTime(start).TotalSeconds >= batchLimitSeconds)
                    throw new InvalidOperationException("Write-cost batch exceeded 10 seconds; no successful result.");
                Deadline();
            }
            long ticks = Stopwatch.GetTimestamp() - start;
            return new(names[operation], round, position, count, ticks,
                GC.GetAllocatedBytesForCurrentThread() - allocated,
                GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2);
        }
        int count = 0;
        if (!verify)
        {
            foreach (var op in operations)
                for (int i = 0; i < warmups; i++) { GC.KeepAlive(op()); Deadline(); }
            count = 1;
            for (int batch = 0; ; batch++)
            {
                var pair = Enumerable.Range(0, 2).Select(position =>
                    Measure((batch + position) % 2, count, batch, position)).ToArray();
                calibration.AddRange(pair);
                if (pair.All(s => s.Ticks * 1000.0 / Stopwatch.Frequency >= targetMs)) break;
                if (count == maxIterations || batch + 1 >= maxCalibrationBatches)
                    throw new InvalidOperationException("Could not calibrate both paths to 250 ms within limits.");
                count = (int)Math.Min(maxIterations, (long)count * 2);
            }
            // Same frozen iteration count for both paths; later short batches remain in the report.
            for (int round = 0; round < rounds; round++)
                for (int position = 0; position < 2; position++)
                    trials.Add(Measure((round + position) % 2, count, round, position));
        }
        Validate();
        Deadline();
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {
            Profile = generated ? "flat-scalar-generated-write-cost-v1" : "flat-scalar-write-cost-v1", VerifyOnly = verify,
            Framework = RuntimeInformation.FrameworkDescription, OS = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(), Environment.ProcessorCount,
            ProcessId = Environment.ProcessId, ServerGC = GCSettings.IsServerGC,
            GCLatencyMode = GCSettings.LatencyMode.ToString(), Stopwatch.Frequency,
            OutputType = "System.String", LiteralWire = wire, WireCharacters = wire.Length,
            WireUtf8Bytes = Encoding.UTF8.GetByteCount(wire),
            WireSha256 = Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false, true).GetBytes(wire))),
            WarmupsPerformedPerOperation = verify ? 0 : warmups, Rounds = verify ? 0 : rounds,
            IterationsPerBatch = count, TargetBatchMs = targetMs, MaxIterations = maxIterations,
            MaxCalibrationBatches = maxCalibrationBatches, BatchLimitSeconds = batchLimitSeconds,
            RunLimitSeconds = runLimitSeconds,
            Operations = names.Select((name, index) => new {
                Name = name,
                ActualRoute = index == 0 ? "public Serialize(string result) / candidate writer, empty converters"
                    : generated ? "benchmark-generated direct / BCL XmlWriter" : "hand-written direct / BCL XmlWriter",
                MedianNs = verify ? (double?)null : Median(trials.Where(s => string.Equals(s.Operation, name, StringComparison.Ordinal))
                    .Select(s => s.Ticks * (1e9 / Stopwatch.Frequency) / s.Count)),
                MedianBytes = verify ? (double?)null : Median(trials.Where(s => string.Equals(s.Operation, name, StringComparison.Ordinal))
                    .Select(s => s.AllocatedBytes / (double)s.Count)),
                MeasuredBatchesBelowTarget = trials.Count(s => string.Equals(s.Operation, name, StringComparison.Ordinal) && s.Ticks * 1000.0 / Stopwatch.Frequency < targetMs)
            }),
            Calibration = calibration, Trials = trials,
            Limits = generated
                ? "Warm fixed WriteCostSample only, frozen default options; generated metadata Serializer.Serialize versus actual build-time GeneratedWriteCostHandler.Serialize. The public route uses the candidate writer (empty converters); the benchmark-generated direct string handler uses BCL XmlWriter. Both return strings through StringBuilder/StringWriter, but the writer backends are not matched; direct path also omits general dispatch and boxing. Literal multi-value preflight and endpoint checks, not every timed output. Same calibrated count, alternating paired order and cooperative deadline overhead. Thread managed allocations only; process-wide GC. External runner owns fresh-process replication and hard timeout. No cold-start, CPU isolation, confidence interval, general XML/backend/AOT, performance target or acceptance claim. No fallback demonstration or configurable direct route."
                : "Warm flat non-null scalar model, fixed default options only; no supplied options ignored. The public route uses the candidate writer (empty converters); the handwritten control uses BCL XmlWriter with fixed native settings. Both paths read each getter once in member order, use string identity/XmlConvert formatting and StringBuilder/StringWriter output, but the writer backends are not matched. Proxy omits general contract/option/cycle dispatch and boxing: observed differences apply only to these two measured paths, NOT a bound, generated-handler result or guaranteed speedup. Literal endpoint validation, not every timed output. Deadline overhead included; thread managed allocations only, process-wide GC. No cold-start, CPU isolation, confidence interval, general XML/backend/AOT or acceptance claim. External runner owns fresh-process replication and hard timeout; paired operation order alternates within each process."
        }, s_indentedJson));
    }

    private static void ValidateGenerated(XmlSerializerOptions options)
    {
        // Independent literal oracles, including the serializer's xsi:nil spelling (not empty text).
        (WriteCostSample Value, string Wire)[] cases = [
            (new() { Id = int.MinValue, Name = "", Enabled = false },
                "<WriteCostSample><Id>-2147483648</Id><Name /><Enabled>false</Enabled></WriteCostSample>"),
            (new() { Id = int.MaxValue, Name = null!, Enabled = true },
                "<WriteCostSample><Id>2147483647</Id><Name xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><Enabled>true</Enabled></WriteCostSample>"),
            (new() { Id = 0, Name = "<&>\"'\r\n\tΩ😀", Enabled = false },
                "<WriteCostSample><Id>0</Id><Name>&lt;&amp;&gt;\"'&#xD;\n\tΩ😀</Name><Enabled>false</Enabled></WriteCostSample>")
        ];
        foreach (var (value, wire) in cases)
        {
            // Execute both real paths separately, rather than treating one path as the other's oracle.
            string metadata = Serializer.Serialize(value, options);
            string direct = GeneratedWriteCostHandler.Serialize(value);
            if (!string.Equals(metadata, wire, StringComparison.Ordinal) ||
                !string.Equals(direct, wire, StringComparison.Ordinal))
                throw new InvalidOperationException("Generated write-cost preflight: literal wire mismatch.");
        }
    }

    private static double Median(IEnumerable<double> samples)
    {
        var values = samples.Order().ToArray();
        return (values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2;
    }

    private static string WriteNative(WriteCostSample value)
    {
        var buffer = new StringBuilder();
        using var text = new StringWriter(buffer, CultureInfo.InvariantCulture);
        // Fixed native settings match the native residual, not the public candidate backend.
        // No configurable options support.
        using (var writer = XmlWriter.Create(text, new XmlWriterSettings {
            Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true, Indent = false,
            CheckCharacters = true, CloseOutput = false, NewLineHandling = NewLineHandling.Entitize,
            ConformanceLevel = ConformanceLevel.Document
        }))
        {
            writer.WriteStartElement("WriteCostSample", "");
            var id = value.Id;
            writer.WriteStartElement("Id", ""); writer.WriteString(XmlConvert.ToString(id)); writer.WriteEndElement();
            var name = value.Name;
            writer.WriteStartElement("Name", ""); writer.WriteString(name); writer.WriteEndElement();
            var enabled = value.Enabled;
            writer.WriteStartElement("Enabled", ""); writer.WriteString(XmlConvert.ToString(enabled)); writer.WriteEndElement();
            writer.WriteEndElement();
        }
        return buffer.ToString();
    }

    private sealed record Sample(string Operation, int Round, int Position, int Count, long Ticks,
        long AllocatedBytes, int Gen0, int Gen1, int Gen2);
}

public sealed class WriteCostSample
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
}

[XmlSerializable(typeof(WriteCostSample))]
public partial class WriteCostContext : XmlSerializerContext;
