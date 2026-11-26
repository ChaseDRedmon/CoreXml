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

// Benchmark-only fixed-model comparison: not a generated handler or an options-capable serializer.
internal static class WriteCostBenchmarks
{
    public static void Run(string[] args)
    {
        bool verify = args.Length == 1 && args[0] == "--verify-only";
        if (args.Length != 0 && !verify)
            throw new ArgumentException("Use --write-cost [--verify-only]. No serializer options are accepted.");
#if DEBUG
        if (!verify) throw new InvalidOperationException("Measurements require Release.");
#endif
        const int warmups = 1000, rounds = 16, maxIterations = 10_000_000, maxCalibrationBatches = 25;
        const double targetMs = 250, batchLimitSeconds = 10, runLimitSeconds = 120;
        var run = Stopwatch.StartNew();
        var value = new WriteCostSample { Id = -42, Name = "Ω😀 <&> \"\r\n", Enabled = true };
        const string wire = "<WriteCostSample><Id>-42</Id><Name>Ω😀 &lt;&amp;&gt; \"&#xD;\n</Name><Enabled>true</Enabled></WriteCostSample>";
        var options = new XmlSerializerOptions { TypeInfoResolver = WriteCostContext.Default };
        Func<string>[] operations = [() => Serializer.Serialize(value, options), () => WriteNative(value)];
        string[] names = ["generated metadata string API", "hand-written fixed-model writer"];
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
            Profile = "flat-scalar-write-cost-v1", VerifyOnly = verify,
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
            Operations = names.Select(name => new {
                Name = name,
                MedianNs = verify ? (double?)null : Median(trials.Where(s => s.Operation == name)
                    .Select(s => s.Ticks * (1e9 / Stopwatch.Frequency) / s.Count)),
                MedianBytes = verify ? (double?)null : Median(trials.Where(s => s.Operation == name)
                    .Select(s => s.AllocatedBytes / (double)s.Count)),
                MeasuredBatchesBelowTarget = trials.Count(s => s.Operation == name && s.Ticks * 1000.0 / Stopwatch.Frequency < targetMs)
            }),
            Calibration = calibration, Trials = trials,
            Limits = "Warm flat non-null scalar model, fixed default options only; no supplied options ignored. Both paths read each getter once in member order, use string identity/XmlConvert formatting, identical native writer settings and StringBuilder/StringWriter output. Proxy omits general contract/option/cycle dispatch and boxing: observed differences apply only to these two measured paths, NOT a bound, generated-handler result or guaranteed speedup. Literal endpoint validation, not every timed output. Deadline overhead included; thread managed allocations only, process-wide GC. No cold-start, CPU isolation, confidence interval, general XML/backend/AOT or acceptance claim. External runner owns fresh-process replication and hard timeout; paired operation order alternates within each process."
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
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
        // Matches XmlSerializerOptions.WriterSettings; fixed defaults, not configurable options support.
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
