using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Xml;
using Token = P4Performance.BenchToken;
using Kind = P4Performance.BenchTokenKind;

internal static class TokenBenchmarks
{
    private const string AttributeValue = "Ω😀 &<\"\r\n\t";
    private const string TextValue = "ASCII Ω😀 &<\r\n";
    private const int Warmups = 1000, Rounds = 6;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly System.Text.Json.JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };
    private sealed record Fixture(string Name, int Items, byte[] Wire, Token[] Events);
    private sealed record Op(string Name, bool Write, Func<object> Invoke);
    private sealed record Trial(string Case, string Operation, int Round, int Position,
        int Count, long Ticks, long AllocatedBytes, int Gen0, int Gen1, int Gen2);

    public static void Run(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--calibrated", StringComparison.Ordinal))
        {
            RunCalibrated(args[1..]);
            return;
        }
        bool tinyOnly = args.Length > 0 && string.Equals(args[0], "--tiny", StringComparison.Ordinal);
        if (tinyOnly) args = args[1..];
        bool verify = args.Length == 1 && string.Equals(args[0], "--verify-only", StringComparison.Ordinal);
        if (args.Length > 1) throw new ArgumentException("Use --tokens [--tiny] [1..10000 | --verify-only].");
        int iterations = verify || args.Length == 0 ? 100 : int.Parse(args[0], CultureInfo.InvariantCulture);
        if (iterations is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(args));
#if DEBUG
        if (!verify) throw new InvalidOperationException("Measurements require Release.");
#endif
        Fixture[] fixtures = tinyOnly ? [Create("tiny", 2)] :
            [Create("tiny", 2), Create("medium", 160), Create("large", 10000)];
        var cases = fixtures.Select(f => (Fixture: f, Operations: Operations(f))).ToArray();
        // Validate every case before any warmup, then validate again after all measurements.
        foreach (var c in cases) Validate(c.Fixture, c.Operations);
        RejectMismatch(() => CheckBytes([1], [2]));
        RejectMismatch(() => CheckEvents([new(Kind.Text, "", "a")], [new(Kind.Text, "", "b")]));
        RejectMismatch(() => CheckEvents(fixtures[0].Events, fixtures[0].Events.Reverse().ToArray()));
        var trials = new List<Trial>();
        if (!verify)
        {
            foreach (var c in cases)
                foreach (var op in c.Operations)
                    for (int i = 0; i < Warmups; i++) GC.KeepAlive(op.Invoke());
            foreach (var c in cases)
            {
                int count = Math.Max(1, iterations / (c.Fixture.Items >= 10000 ? 100 : c.Fixture.Items >= 160 ? 10 : 1));
                for (int round = 0; round < Rounds; round++)
                for (int position = 0; position < c.Operations.Length; position++)
                {
                    var op = c.Operations[(round + position) % c.Operations.Length];
                    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                    long allocated = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < count; i++) GC.KeepAlive(op.Invoke());
                    long ticks = Stopwatch.GetTimestamp() - start;
                    long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                    trials.Add(new(c.Fixture.Name, op.Name, round, position, count, ticks, bytes,
                        GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2));
                }
            }
        }
        foreach (var c in cases) Validate(c.Fixture, c.Operations);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            Profile = "equivalent-utf8-token-probe-v1", VerifyOnly = verify,
            Framework = RuntimeInformation.FrameworkDescription, OS = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(), LogicalProcessors = Environment.ProcessorCount,
            ServerGC = GCSettings.IsServerGC, Stopwatch.Frequency, WarmupsPerOperation = Warmups,
            Rounds, RequestedIterations = iterations,
            Fixtures = cases.Select(c => new {
                c.Fixture.Name, c.Fixture.Items, WireBytes = c.Fixture.Wire.Length,
                WireSha256 = Hash(c.Fixture.Wire), EventCount = c.Fixture.Events.Length,
                EventSha256 = Hash(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(c.Fixture.Events)),
                Operations = c.Operations.Select(op => new {
                    op.Name,
                    MedianNs = verify ? (double?)null : Median(trials.Where(t => string.Equals(t.Case, c.Fixture.Name, StringComparison.Ordinal) && string.Equals(t.Operation, op.Name, StringComparison.Ordinal))
                        .Select(t => t.Ticks * (1e9 / Stopwatch.Frequency) / t.Count)),
                    MedianBytes = verify ? (double?)null : Median(trials.Where(t => string.Equals(t.Case, c.Fixture.Name, StringComparison.Ordinal) && string.Equals(t.Operation, op.Name, StringComparison.Ordinal))
                        .Select(t => t.AllocatedBytes / (double)t.Count))
                })
            }),
            Trials = trials,
            Limits = "Warm bounded base-profile span/buffer probe only; native stream wrappers included. Construction, owned Token[]/byte[] and buffers included. No segmented/stream-adapter, namespace/lexical, cold-start, calibrated 250ms/15-batch/3-process protocol, experimental baseline, confidence interval or performance acceptance claim. Thread managed allocation only; no CPU isolation."
        }, s_indentedJson));
    }

    private static void RunCalibrated(string[] args)
    {
        bool verify = args.Length == 3 && string.Equals(args[2], "--verify-only", StringComparison.Ordinal);
        if (args.Length != 2 && !verify)
            throw new ArgumentException("Use --tokens --calibrated tiny|medium|large public-read|native-read|public-write|native-write [--verify-only].");
        int items = args[0] switch {
            "tiny" => 2, "medium" => 160, "large" => 10000,
            _ => throw new ArgumentException("Unknown calibrated fixture.")
        };
        string name = args[1] switch {
            "public-read" => "public read", "native-read" => "native read",
            "public-write" => "public write", "native-write" => "native write",
            _ => throw new ArgumentException("Unknown calibrated operation.")
        };
#if DEBUG
        if (!verify) throw new InvalidOperationException("Measurements require Release.");
#endif
        const int batches = 15, maxIterations = 10000000, maxCalibrationBatches = 25;
        const double targetMs = 250, batchLimitSeconds = 10, runLimitSeconds = 120;
        var run = Stopwatch.StartNew();
        void CheckDeadline()
        {
            if (run.Elapsed.TotalSeconds >= runLimitSeconds)
                throw new InvalidOperationException("Calibrated run exceeded 120 seconds; no successful result.");
        }
        var fixture = Create(args[0], items);
        var operations = Operations(fixture);
        var op = operations.Single(o => string.Equals(o.Name, name, StringComparison.Ordinal));
        // Reuse all equivalent implementations and negative controls before any warmup.
        Validate(fixture, operations);
        RejectMismatch(() => CheckBytes([1], [2]));
        RejectMismatch(() => CheckEvents([new(Kind.Text, "", "a")], [new(Kind.Text, "", "b")]));
        RejectMismatch(() => CheckEvents(fixture.Events, fixture.Events.Reverse().ToArray()));
        var calibration = new List<Trial>();
        var trials = new List<Trial>();
        Trial Measure(int count, int round)
        {
            CheckDeadline();
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            long allocated = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++)
            {
                GC.KeepAlive(op.Invoke());
                // Cooperative bounds: cannot interrupt a single synchronous operation.
                if (Stopwatch.GetElapsedTime(start).TotalSeconds >= batchLimitSeconds)
                    throw new InvalidOperationException("Calibrated batch exceeded 10 seconds; no successful result.");
                CheckDeadline();
            }
            long ticks = Stopwatch.GetTimestamp() - start;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            return new(fixture.Name, op.Name, round, 0, count, ticks, bytes,
                GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2);
        }
        int count = 0;
        if (!verify)
        {
            for (int i = 0; i < Warmups; i++)
            {
                GC.KeepAlive(op.Invoke());
                CheckDeadline();
            }
            count = 1;
            while (true)
            {
                var sample = Measure(count, calibration.Count);
                calibration.Add(sample);
                if (sample.Ticks * 1000.0 / Stopwatch.Frequency >= targetMs) break;
                if (count == maxIterations || calibration.Count >= maxCalibrationBatches)
                    throw new InvalidOperationException("Could not calibrate to 250 ms within iteration/batch limits.");
                count = (int)Math.Min(maxIterations, (long)count * 2);
            }
            // Freeze the calibrated count. Faster later batches are retained, not silently recalibrated.
            for (int i = 0; i < batches; i++) trials.Add(Measure(count, i));
        }
        Validate(fixture, operations);
        CheckDeadline();
        double[] ns = trials.Select(t => t.Ticks * (1e9 / Stopwatch.Frequency) / t.Count).Order().ToArray();
        double[] bytesPerDocument = trials.Select(t => t.AllocatedBytes / (double)t.Count).Order().ToArray();
        double mean = verify ? 0 : ns.Average();
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {
            Profile = "equivalent-utf8-token-calibrated-v1", VerifyOnly = verify,
            Framework = RuntimeInformation.FrameworkDescription, OS = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(), LogicalProcessors = Environment.ProcessorCount,
            ProcessId = Environment.ProcessId, ServerGC = GCSettings.IsServerGC,
            GCLatencyMode = GCSettings.LatencyMode.ToString(), Stopwatch.Frequency,
            Fixture = new { fixture.Name, fixture.Items, WireBytes = fixture.Wire.Length,
                WireSha256 = Hash(fixture.Wire), EventCount = fixture.Events.Length,
                EventSha256 = Hash(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(fixture.Events)) },
            Operation = op.Name, WarmupsPerformed = verify ? 0 : Warmups,
            TargetBatchMs = targetMs, MeasuredBatchCount = trials.Count, IterationsPerBatch = count,
            MaxIterations = maxIterations, MaxCalibrationBatches = maxCalibrationBatches,
            BatchLimitSeconds = batchLimitSeconds, RunLimitSeconds = runLimitSeconds,
            CalibrationObservedMs = verify ? (double?)null : calibration[^1].Ticks * 1000.0 / Stopwatch.Frequency,
            MeasuredBatchesBelowTarget = trials.Count(t => t.Ticks * 1000.0 / Stopwatch.Frequency < targetMs),
            MedianNs = verify ? (double?)null : Median(ns),
            P95Ns = verify ? (double?)null : ns[(int)Math.Ceiling(ns.Length * 0.95) - 1],
            MedianBytes = verify ? (double?)null : Median(bytesPerDocument),
            P95Bytes = verify ? (double?)null : bytesPerDocument[(int)Math.Ceiling(bytesPerDocument.Length * 0.95) - 1],
            BatchCoefficientOfVariation = verify ? (double?)null :
                Math.Sqrt(ns.Sum(n => (n - mean) * (n - mean)) / (ns.Length - 1)) / mean,
            Calibration = calibration, Trials = trials,
            Limits = "One warm fixture/operation/process; external runner owns fresh-process replication/order and hard timeout. Calibration observed >=250ms, not a guarantee for subsequent fixed-count batches. Deadline checks included in timings. No cold/segmented/adapter/namespace/lexical/historical-baseline execution, confidence interval or acceptance claim. Thread managed allocations only; GC deltas process-wide."
        }, s_indentedJson));
    }

    private static Op[] Operations(Fixture f) => [
        new("public write", true, () => WritePublic(f.Items)),
        new("native write", true, () => WriteNative(f.Items)),
        new("public read", false, () => ReadPublic(f.Wire)),
        new("native read", false, () => ReadNative(f.Wire))
    ];

    private static Fixture Create(string name, int items)
    {
        // Independent literal oracle; never generated by either measured writer.
        var wire = new StringBuilder("<root>");
        var events = new List<Token> { new(Kind.StartElement, "root", "") };
        for (int i = 0; i < items; i++)
        {
            wire.Append("<item a=\"Ω😀 &amp;&lt;&quot;&#xD;&#xA;&#x9;\">ASCII Ω😀 &amp;&lt;&#xD;\n</item><empty></empty>");
            events.Add(new(Kind.StartElement, "item", ""));
            events.Add(new(Kind.Attribute, "a", AttributeValue));
            events.Add(new(Kind.Text, "", TextValue));
            events.Add(new(Kind.EndElement, "item", ""));
            events.Add(new(Kind.StartElement, "empty", ""));
            events.Add(new(Kind.EndElement, "empty", ""));
        }
        wire.Append("</root>");
        events.Add(new(Kind.EndElement, "root", ""));
        return new(name, items, Utf8.GetBytes(wire.ToString()), events.ToArray());
    }

    private static byte[] WritePublic(int items)
    {
        var sink = new ArrayBufferWriter<byte>();
        var writer = new Utf8XmlWriter(sink, 64, 1024, 256, 67108864);
        writer.StartElement("root");
        for (int i = 0; i < items; i++)
        {
            writer.StartElement("item"); writer.Attribute("a", AttributeValue);
            writer.Text(TextValue); writer.EndElement();
            writer.StartElement("empty"); writer.Text(""); writer.EndElement();
        }
        writer.EndElement(); writer.Complete();
        return sink.WrittenSpan.ToArray();
    }

    private static byte[] WriteNative(int items)
    {
        using var sink = new MemoryStream();
        using (var writer = XmlWriter.Create(sink, new XmlWriterSettings {
            Encoding = Utf8, OmitXmlDeclaration = true, Indent = false, CloseOutput = false,
            CheckCharacters = true, NewLineHandling = NewLineHandling.Entitize,
            ConformanceLevel = ConformanceLevel.Document
        }))
        {
            writer.WriteStartElement("root");
            for (int i = 0; i < items; i++)
            {
                writer.WriteStartElement("item"); writer.WriteAttributeString("a", AttributeValue);
                writer.WriteString(TextValue); writer.WriteFullEndElement();
                writer.WriteStartElement("empty"); writer.WriteString(""); writer.WriteFullEndElement();
            }
            writer.WriteFullEndElement();
        }
        return sink.ToArray();
    }

    private static Token[] ReadPublic(byte[] wire)
    {
        var events = new List<Token>();
        var reader = new Utf8XmlReader(wire.AsSpan(), isFinalBlock: true, new Utf8XmlReaderState());
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case XmlTokenType.StartElement: events.Add(new(Kind.StartElement, reader.GetName(), "")); break;
                case XmlTokenType.Attribute: events.Add(new(Kind.Attribute, reader.GetName(), reader.GetString())); break;
                case XmlTokenType.Text: events.Add(new(Kind.Text, "", reader.GetString())); break;
                case XmlTokenType.EndElement: events.Add(new(Kind.EndElement, reader.GetName(), "")); break;
            }
        }
        if (reader.BytesConsumed != wire.Length) throw new InvalidOperationException("Incomplete consumption.");
        return events.ToArray();
    }

    private static Token[] ReadNative(byte[] wire)
    {
        using var stream = new MemoryStream(wire, writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = true,
            IgnoreWhitespace = false, ConformanceLevel = ConformanceLevel.Document,
            MaxCharactersInDocument = 67108864
        });
        var events = new List<Token>();
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    events.Add(new(Kind.StartElement, reader.Name, ""));
                    bool empty = reader.IsEmptyElement;
                    if (reader.MoveToFirstAttribute())
                    {
                        do { events.Add(new(Kind.Attribute, reader.Name, reader.Value)); } while (reader.MoveToNextAttribute());
                        reader.MoveToElement();
                    }
                    if (empty) events.Add(new(Kind.EndElement, reader.Name, ""));
                    break;
                case XmlNodeType.EndElement: events.Add(new(Kind.EndElement, reader.Name, "")); break;
                case XmlNodeType.Text: events.Add(new(Kind.Text, "", reader.Value)); break;
                default: throw new InvalidOperationException("Unexpected native node: " + reader.NodeType);
            }
        }
        if (!reader.EOF) throw new InvalidOperationException("Missing EOF.");
        return events.ToArray();
    }

    private static void Validate(Fixture f, Op[] ops)
    {
        foreach (var op in ops)
            if (op.Write) CheckBytes(f.Wire, (byte[])op.Invoke());
            else CheckEvents(f.Events, (Token[])op.Invoke());
    }
    private static void CheckBytes(byte[] expected, byte[] actual)
    {
        if (!expected.AsSpan().SequenceEqual(actual)) throw new InvalidOperationException("Benchmark mismatch: bytes.");
    }
    private static void CheckEvents(Token[] expected, Token[] actual)
    {
        if (!expected.SequenceEqual(actual)) throw new InvalidOperationException("Benchmark mismatch: ordered events.");
    }
    private static void RejectMismatch(Action action)
    {
        try { action(); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("Benchmark mismatch:", StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("Mismatch control did not reject.");
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }
}
