using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml.Linq;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.WriteLine("runtime,items,bytes,binder,operation,iterations,B_per_op,us_per_op,gen0,gen1,gen2");
foreach (bool generated in new[] { false, true })
{
    var options = new XmlSerializerOptions { WriteIndented = true };
    var context = generated ? new PlainContext(options) : null;
    const string plain = "<R><name>North &amp; South</name><next>9</next></R>";
    Run<Ordinary>(plain, 0, generated, options, context);
}

#if HAS_NODES
// Finish both ordinary controls before any candidate-only work.
foreach (bool generated in new[] { false, true })
{
    var mixedOptions = new XmlSerializerOptions { WriteIndented = true };
    var mixedContext = generated ? new CapturedContext(mixedOptions) : null;
    foreach (int count in new[] { 1, 16, 256 })
    {
        string fragment = string.Concat(Enumerable.Range(0, count).Select(i =>
            $"<p>Take <content ID=\"s{i}\">two</content> tablets.</p>"));
        string xml = $"<R xmlns:p=\"urn:extra\"><n>{fragment}</n><next>9</next></R>";
        Run<Captured>(xml, count, generated, mixedOptions, mixedContext);
    }
}
#endif

static void Run<T>(string wire, int items, bool generated, XmlSerializerOptions options, XmlSerializerContext? context)
    where T : class
{
    byte[] bytes = Encoding.UTF8.GetBytes(wire);
    var first = new Segment(bytes.AsMemory(0, 7));
    var last = first.Append(bytes.AsMemory(7));
    var segments = new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);

    T Read() => (context is null ? XmlSerializer.Deserialize<T>(bytes, options)
        : XmlSerializer.Deserialize<T>(bytes, context))!;
    T ReadPipe()
    {
        var pipe = PipeReader.Create(segments);
        try
        {
            var value = context is null ? XmlSerializer.DeserializeAsync<T>(pipe, options)
                : XmlSerializer.DeserializeAsync<T>(pipe, context);
            return value.IsCompletedSuccessfully ? value.Result! : value.AsTask().GetAwaiter().GetResult()!;
        }
        finally { pipe.Complete(); }
    }

    byte[] Write(T data) => context is null ? XmlSerializer.SerializeToUtf8Bytes(data, options)
        : XmlSerializer.SerializeToUtf8Bytes(data, context);

    T cached = Read();
    byte[] output = Write(cached);
    if (!Write(ReadPipe()).AsSpan().SequenceEqual(output)) throw new InvalidDataException("Pipes differ");
    var root = XElement.Parse(Encoding.UTF8.GetString(output), LoadOptions.PreserveWhitespace);
    if (root.Element("next")?.Value != "9") throw new InvalidDataException("Sibling");
    if (items == 0)
    {
        if (root.Element("name")?.Value != "North & South") throw new InvalidDataException("Plain");
    }
    else
    {
        XElement n = root.Element("n")!;
        if (n.GetNamespaceOfPrefix("p")?.NamespaceName != "urn:extra") throw new InvalidDataException("Scope");
        n.RemoveAttributes();
        if (!XNode.DeepEquals(n, XElement.Parse(wire, LoadOptions.PreserveWhitespace).Element("n")))
            throw new InvalidDataException("Mixed content");
    }

    int iterations = items switch { 256 => 160, 16 => 1200, _ => 6000 };
    Measure("read", Read);
    Measure("pipe", ReadPipe);
    Measure("write", () => Write(cached));

    void Measure(string operation, Func<object> act)
    {
        for (int i = 0; i < Math.Max(100, iterations / 2); i++) GC.KeepAlive(act());
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        long start = GC.GetTotalAllocatedBytes(precise: true);
        long t = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++) GC.KeepAlive(act());
        double us = Stopwatch.GetElapsedTime(t).TotalMicroseconds / iterations;
        double allocated = (GC.GetTotalAllocatedBytes(precise: true) - start) / (double)iterations;
        int c0 = GC.CollectionCount(0) - g0, c1 = GC.CollectionCount(1) - g1, c2 = GC.CollectionCount(2) - g2;
        Console.WriteLine($"{Environment.Version},{items},{bytes.Length},{(generated ? "generated" : "reflection")},{operation},{iterations},{allocated:F2},{us:F3},{c0},{c1},{c2}");
    }
}

sealed class Segment : ReadOnlySequenceSegment<byte>
{
    public Segment(ReadOnlyMemory<byte> memory) => Memory = memory;
    public Segment Append(ReadOnlyMemory<byte> memory)
    {
        var next = new Segment(memory) { RunningIndex = Memory.Length + RunningIndex };
        Next = next;
        return next;
    }
}

[XmlRoot("R")]
public sealed class Ordinary
{
    [XmlElement("name")] public string? Name { get; set; }
    [XmlElement("next")] public int Next { get; set; }
}

#if HAS_NODES
[XmlRoot("R")]
public sealed class Captured
{
    [XmlElement("n")] public System.Text.Xml.Nodes.XmlElementNode? Node { get; set; }
    [XmlElement("next")] public int Next { get; set; }
}

[XmlSerializable(typeof(Captured))]
public partial class CapturedContext : XmlSerializerContext;
#endif
[XmlSerializable(typeof(Ordinary))]
public partial class PlainContext : XmlSerializerContext;
