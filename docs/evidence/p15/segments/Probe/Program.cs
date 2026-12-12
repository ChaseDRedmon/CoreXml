using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (System.Runtime.GCSettings.IsServerGC || Environment.ProcessorCount != 4)
    throw new InvalidOperationException("Expected workstation GC and four processors.");
foreach (var assembly in new[] { typeof(Packet).Assembly, typeof(XmlSerializer).Assembly })
    Console.Error.WriteLine($"{assembly.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly.Location)))}");
using Rentals? rents = args.Single() switch
{
    "rentals" => new Rentals(),
    "timing" => null,
    _ => throw new ArgumentException()
};
if (rents is not null)
{
    rents.Begin();
    var canary = ArrayPool<byte>.Shared.Rent(131072);
    rents.End();
    ArrayPool<byte>.Shared.Return(canary);
    if (rents.Max < 131072) throw new InvalidDataException("BufferRented events unavailable.");
}
Console.WriteLine(rents is null
    ? "runtime,mode,shape,wire_B,sample,ops,us_op,managed_B_op,gen0,gen1,gen2"
    : "runtime,mode,shape,wire_B,sample,ops,rents,max_elements,large_rents");
foreach (string mode in new[] { "reflection", "generated" })
foreach (string shape in new[] { "plain", "escaped" })
foreach (int size in new[] { 4096, 1048576 })
{
    const string start = "<Packet><Text>", end = "</Text></Packet>";
    string body = shape == "plain" ? "β😀" : "β😀&amp;&#x10300;\r\n";
    string expected = shape == "plain" ? "β😀" : "β😀&𐌀\n";
    string padding = new('x', size - Encoding.UTF8.GetByteCount(start + body + end));
    byte[] wire = Encoding.UTF8.GetBytes(start + body + padding + end);
    expected += padding;
    var head = new Segment(wire.AsMemory(0, 17));
    var tail = head;
    for (int offset = 17; offset < wire.Length; offset += 997)
        tail = tail.Append(wire.AsMemory(offset, Math.Min(997, wire.Length - offset)));
    var input = new ReadOnlySequence<byte>(head, 0, tail, tail.Memory.Length);
    if (input.IsSingleSegment || input.Length != size) throw new InvalidDataException("Invalid segmentation.");

    async ValueTask Read()
    {
        PipeReader reader = PipeReader.Create(input);
        var model = mode == "reflection" ? await XmlSerializer.DeserializeAsync<Packet>(reader)
            : await XmlSerializer.DeserializeAsync<Packet>(reader, ProbeContext.Default);
        await reader.CompleteAsync();
        if (model?.Text != expected) throw new InvalidDataException("Unexpected text.");
    }

    int ops = size == 4096 ? 1024 : 64;
    for (int i = 0; i < ops; i++) await Read();
    for (int sample = 0; sample < (rents is null ? 5 : 1); sample++)
    {
        if (rents is not null)
        {
            const int traced = 8;
            rents.Begin();
            for (int i = 0; i < traced; i++) await Read();
            rents.End();
            if (rents.Total < traced) throw new InvalidDataException("Missing buffer events.");
            Console.WriteLine($"{Environment.Version},{mode},{shape},{size},{sample},{traced},{rents.Total},{rents.Max},{rents.Large}");
            continue;
        }

        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        long before = GC.GetTotalAllocatedBytes(true);
        long startTime = Stopwatch.GetTimestamp();
        for (int i = 0; i < ops; i++) await Read();
        var elapsed = Stopwatch.GetElapsedTime(startTime);
        long allocated = GC.GetTotalAllocatedBytes(true) - before;
        int c0 = GC.CollectionCount(0) - g0, c1 = GC.CollectionCount(1) - g1, c2 = GC.CollectionCount(2) - g2;
        Console.WriteLine($"{Environment.Version},{mode},{shape},{size},{sample},{ops},{elapsed.TotalMicroseconds / ops:F3}," +
            $"{allocated / (double)ops:F2},{c0},{c1},{c2}");
    }
}

public sealed class Packet
{
    public string Text { get; set; } = "";
}

[XmlSerializable(typeof(Packet))]
public partial class ProbeContext : XmlSerializerContext;

sealed class Segment : ReadOnlySequenceSegment<byte>
{
    public Segment(ReadOnlyMemory<byte> value) => Memory = value;
    public Segment Append(ReadOnlyMemory<byte> value)
    {
        var next = new Segment(value) { RunningIndex = RunningIndex + Memory.Length };
        Next = next;
        return next;
    }
}

sealed class Rentals : EventListener
{
    private int _thread;
    public int Total, Max, Large;

    public void Begin()
    {
        Total = Max = Large = 0;
        _thread = Environment.CurrentManagedThreadId;
    }
    public void End()
    {
        if (_thread != Environment.CurrentManagedThreadId) throw new InvalidDataException("Reader suspended.");
        _thread = 0;
    }
    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "System.Buffers.ArrayPoolEventSource")
            EnableEvents(source, EventLevel.Verbose);
    }
    protected override void OnEventWritten(EventWrittenEventArgs args)
    {
        if (args.EventId != 1 || _thread != Environment.CurrentManagedThreadId) return;
        int size = (int)args.Payload![1]!;
        Total++;
        Max = Math.Max(Max, size);
        if (size >= 131072) Large++;
    }
}
