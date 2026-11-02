using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Serializer = System.Text.Xml.XmlSerializer;
using BclSerializer = System.Xml.Serialization.XmlSerializer;

int iterations = args.Length == 0 ? 20_000 : int.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture);
if (iterations <= 0) throw new ArgumentOutOfRangeException(nameof(iterations));
Console.WriteLine($"{RuntimeInformation.FrameworkDescription}; {RuntimeInformation.OSDescription}; {RuntimeInformation.ProcessArchitecture}; iterations={iterations}");
var value = new Sample { Id = 42, Name = "XML <sample> & Unicode Ω", Values = [1, 2, 3, 4] };
var reflection = new XmlSerializerOptions();
var generated = new XmlSerializerOptions { TypeInfoResolver = new SampleContext() };
long start = Stopwatch.GetTimestamp();
_ = Serializer.Serialize(value, reflection);
Console.WriteLine($"cold reflection serialize: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F3} ms (includes JIT)");
start = Stopwatch.GetTimestamp();
_ = Serializer.Serialize(value, generated);
Console.WriteLine($"cold generated serialize: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F3} ms (partially pre-JITed)");
var bcl = new BclSerializer(typeof(Sample));
var xml = Serializer.Serialize(value);
Measure("reflection serialize", () => Serializer.Serialize(value, reflection));
Measure("generated serialize", () => Serializer.Serialize(value, generated));
Measure("BCL serialize", () => { using var writer = new StringWriter(); bcl.Serialize(writer, value); return writer.ToString(); });
Measure("reflection deserialize", () => Serializer.Deserialize<Sample>(xml, reflection));
Measure("generated deserialize", () => Serializer.Deserialize<Sample>(xml, generated));
string bclXml;
using (var writer = new StringWriter()) { bcl.Serialize(writer, value); bclXml = writer.ToString(); }
Measure("BCL deserialize", () => { using var reader = new StringReader(bclXml); return bcl.Deserialize(reader); });

void Measure(string name, Func<object?> action)
{
    for (int i = 0; i < 1000; i++) GC.KeepAlive(action());
    var samples = new List<(double Ns, double Bytes)>();
    for (int round = 0; round < 5; round++)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        long timestamp = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++) GC.KeepAlive(action());
        samples.Add((Stopwatch.GetElapsedTime(timestamp).TotalNanoseconds / iterations,
            (GC.GetAllocatedBytesForCurrentThread() - before) / (double)iterations));
    }
    var median = samples.OrderBy(s => s.Ns).ElementAt(2);
    Console.WriteLine($"{name,-26} {median.Ns,12:F1} ns/op {median.Bytes,12:F1} B/op");
}

// Comparison includes different XML wire shapes and BCL's declaration/namespaces.
// This is a local allocation/timing probe, not a controlled performance claim.
public class Sample
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<int> Values { get; set; } = [];
}
[XmlSerializable(typeof(Sample))]
public partial class SampleContext : XmlSerializerContext;
