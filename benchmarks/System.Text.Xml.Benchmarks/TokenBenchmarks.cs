using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Xml;
using Token = System.Text.Xml.Utf8XmlReader.Token;
using Kind = System.Text.Xml.Utf8XmlReader.TokenKind;

internal static class TokenBenchmarks
{
    private const string AttributeValue = "Ω😀 &<\"\r\n\t";
    private const string TextValue = "ASCII Ω😀 &<\r\n";
    private const int Warmups = 1000, Rounds = 6;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private sealed record Fixture(string Name, int Items, byte[] Wire, Token[] Events);
    private sealed record Op(string Name, bool Write, Func<object> Invoke);
    private sealed record Trial(string Case, string Operation, int Round, int Position,
        int Count, long Ticks, long AllocatedBytes, int Gen0, int Gen1, int Gen2);

    public static void Run(string[] args)
    {
        bool tinyOnly = args.Length > 0 && args[0] == "--tiny";
        if (tinyOnly) args = args[1..];
        bool verify = args.Length == 1 && args[0] == "--verify-only";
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
                    MedianNs = verify ? (double?)null : Median(trials.Where(t => t.Case == c.Fixture.Name && t.Operation == op.Name)
                        .Select(t => t.Ticks * (1e9 / Stopwatch.Frequency) / t.Count)),
                    MedianBytes = verify ? (double?)null : Median(trials.Where(t => t.Case == c.Fixture.Name && t.Operation == op.Name)
                        .Select(t => t.AllocatedBytes / (double)t.Count))
                })
            }),
            Trials = trials,
            Limits = "Warm bounded base-profile span/buffer probe only; native stream wrappers included. Construction, owned Token[]/byte[] and buffers included. No segmented/stream-adapter, namespace/lexical, cold-start, calibrated 250ms/15-batch/3-process protocol, experimental baseline, confidence interval or performance acceptance claim. Thread managed allocation only; no CPU isolation."
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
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
        var reader = new Utf8XmlReader();
        var events = reader.Feed(wire.AsSpan(), finalBlock: true, out int consumed);
        if (consumed != wire.Length) throw new InvalidOperationException("Incomplete consumption.");
        return events;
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
