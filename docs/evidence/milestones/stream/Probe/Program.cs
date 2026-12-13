using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Reflection;
using System.Runtime;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.IntegrationBenchmarks;
using System.Text.Xml.Serialization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length != 5 || GCSettings.IsServerGC || Environment.ProcessorCount != 1)
    throw new ArgumentException("Supply revision, trial, selected case, core and benchmark hashes. Use one workstation processor.");
string revision = args[0];
string trial = args[1];
string pick = args[2];
var assemblies = new[] { typeof(XmlSerializer).Assembly, typeof(E2eOrderDto).Assembly };
for (int i = 0; i < assemblies.Length; i++)
{
    string path = Path.Combine(AppContext.BaseDirectory, assemblies[i].GetName().Name + ".dll");
    if (assemblies[i].Location != path || !Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))
        .Equals(args[3 + i], StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(path);
}
var options = new XmlSerializerOptions();
int cases = 0;
Batch("int-short", "1", 1);
Batch("int-long", "12345678", 12345678);
Batch("int64", "-5432109876", -5432109876L);
Batch("price", "10.25", 10.25m);
Batch("string", "10.25", "10.25");
if (pick == "all")
{
    foreach (int lines in new[] { 256, 7500 })
    {
        var fixtures = typeof(E2eOrderDto).Assembly.GetType("System.Text.Xml.IntegrationBenchmarks.E2eFixtures", true)!;
        var method = fixtures.GetMethod("CreateOrder", BindingFlags.Static | BindingFlags.NonPublic)!;
        var source = (E2eOrderDto)method.Invoke(null, [lines])!;
        byte[] bytes = XmlSerializer.SerializeToUtf8Bytes(source, E2eXmlContext.Default);
        void Check(E2eOrderDto value)
        {
            if (value.Lines.Count != lines || !bytes.AsSpan().SequenceEqual(
                XmlSerializer.SerializeToUtf8Bytes(value, E2eXmlContext.Default)))
                throw new InvalidDataException("Order did not round trip.");
        }
        foreach (bool generated in new[] { true, false })
            Measure<E2eOrderDto>("order-" + lines + (generated ? "-generated" : "-reflection"),
                bytes, 4096, generated ? E2eXmlContext.Default : null, lines == 256 ? 768 : 32, Check);
    }
}
if (cases != (pick == "all" ? 9 : 1)) throw new InvalidDataException("Unexpected workloads.");

void Batch<T>(string name, string text, T expected)
{
    if (pick != "all" && pick != name) return;
    const int count = 257;
    byte[] bytes = Encoding.UTF8.GetBytes("<Batch>" + string.Concat(Enumerable.Repeat("<V>" + text + "</V>", count)) + "</Batch>");
    Measure<Values<T>>(name, bytes, 7, null, pick == "all" ? 2048 : 8192, value =>
    {
        if (value.Items.Count != count || value.Items.Any(x => !EqualityComparer<T>.Default.Equals(x, expected)))
            throw new InvalidDataException(name);
    });
}

void Measure<T>(string name, byte[] bytes, int step, XmlSerializerContext? context, int operations, Action<T> check) where T : class
{
    cases++;
    var first = new Segment(bytes.AsMemory(0, step));
    var last = first;
    for (int offset = step; offset < bytes.Length;)
    {
        // For scalars, put the entire body in a second segment. For orders, use 4 KiB segments.
        int length = step == 7 ? bytes.Length - offset : Math.Min(step, bytes.Length - offset);
        last = last.Append(bytes.AsMemory(offset, length));
        offset += length;
    }
    var sequence = new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    if (sequence.IsSingleSegment || sequence.Length != bytes.Length) throw new InvalidDataException(name);
    string hash = Convert.ToHexString(SHA256.HashData(bytes));
    T Read()
    {
        var pipe = PipeReader.Create(sequence);
        ValueTask<object?> pending = context == null ? XmlSerializer.DeserializeAsync(pipe, typeof(T), options)
            : XmlSerializer.DeserializeAsync(pipe, typeof(T), context);
        if (!pending.IsCompletedSuccessfully) throw new InvalidOperationException("Synchronous completion required.", pending.AsTask().Exception);
        T value = (T)pending.Result!;
        pipe.Complete();
        return value;
    }
    check(Read());
    for (int i = 0; i < Math.Max(4, operations / 8); i++) _ = Read();
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    int owner = Environment.CurrentManagedThreadId;
    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
    long start = GC.GetAllocatedBytesForCurrentThread();
    long begin = Stopwatch.GetTimestamp();
    T? final = null;
    for (int i = 0; i < operations; i++) final = Read();
    long elapsed = Stopwatch.GetTimestamp() - begin;
    long allocation = GC.GetAllocatedBytesForCurrentThread() - start;
    g0 = GC.CollectionCount(0) - g0;
    g1 = GC.CollectionCount(1) - g1;
    g2 = GC.CollectionCount(2) - g2;
    if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Thread changed.");
    check(final!);
    Console.WriteLine($"{revision},{trial},{Environment.Version},{name},{bytes.Length},{hash},{operations},{allocation},{elapsed},{Stopwatch.Frequency},{g0},{g1},{g2}");
}

[XmlRoot("Batch")]
public sealed class Values<T>
{
    [XmlElement("V", IsUnwrapped = true)]
    public List<T> Items { get; set; } = [];
}

internal sealed class Segment : ReadOnlySequenceSegment<byte>
{
    internal Segment(ReadOnlyMemory<byte> bytes) => Memory = bytes;
    internal Segment Append(ReadOnlyMemory<byte> bytes)
    {
        var next = new Segment(bytes) { RunningIndex = RunningIndex + Memory.Length };
        Next = next;
        return next;
    }
}
