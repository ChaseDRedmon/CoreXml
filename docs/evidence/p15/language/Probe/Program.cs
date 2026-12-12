using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml.Linq;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (System.Runtime.GCSettings.IsServerGC || Environment.ProcessorCount != 4) throw new InvalidOperationException();
foreach (var a in new[] { typeof(Label).Assembly, typeof(XmlSerializer).Assembly })
    Console.Error.WriteLine($"{a.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location)))}");

bool candidate = args[0] switch { "base" => false, "candidate" => true, _ => throw new ArgumentException() };
int count = int.Parse(args[1], CultureInfo.InvariantCulture);
int ops = count switch { 1 => 8192, 250 => 128, _ => throw new ArgumentOutOfRangeException(nameof(count)) };
var labels = new Labels { Items = Enumerable.Range(1, count).Select(i => new Label
{
    Value = "Example & test " + i.ToString(CultureInfo.InvariantCulture),
    Language = i % 2 == 0 ? "de" : "fr-CA",
    Comment = i % 3 == 0 ? "Québec" : null,
}).ToList() };
var options = new XmlSerializerOptions();
var context = LabelContext.Default;
byte[] wire = XmlSerializer.SerializeToUtf8Bytes(labels, options);
var elements = XElement.Load(new MemoryStream(wire)).Elements().ToArray();
if (elements.Length != count) throw new InvalidDataException("Count");
for (int i = 0; i < count; i++)
{
    var row = labels.Items[i];
    if ((string?)elements[i].Attribute(XNamespace.Xml + "lang") != row.Language ||
        (string?)elements[i].Attribute("value") != row.Value ||
        (string?)elements[i].Element("Comment") != row.Comment) throw new InvalidDataException("Input");
}
bool fastWrite = context.TrySerialize(typeof(Labels), labels, out var fastWire);
bool fastRead = context.TryDeserialize(typeof(Labels), wire, out var result);
if (fastRead != candidate || fastWrite != candidate) throw new InvalidDataException($"Gates {fastRead}, {fastWrite}");
if (candidate)
{
    if (!wire.AsSpan().SequenceEqual(fastWire)) throw new InvalidDataException("Generated wire");
    Verify((Labels)result!);
}
Console.WriteLine("runtime,count,bytes,sha256,mode,direction,fast,sample,ops,managed_B_op,us_op,gen0,gen1,gen2");
string hash = Convert.ToHexString(SHA256.HashData(wire));
foreach (bool generated in new[] { false, true })
foreach (bool read in new[] { true, false })
{
    for (int i = 0; i < ops * 2; i++) Invoke();
    for (int sample = 0; sample < 5; sample++)
    {
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        long start = GC.GetTotalAllocatedBytes(precise: true);
        long tick = Stopwatch.GetTimestamp();
        for (int i = 0; i < ops; i++) Invoke();
        var elapsed = Stopwatch.GetElapsedTime(tick);
        long total = GC.GetTotalAllocatedBytes(precise: true) - start;
        int c0 = GC.CollectionCount(0) - g0, c1 = GC.CollectionCount(1) - g1, c2 = GC.CollectionCount(2) - g2;
        string mode = generated ? "generated" : "reflection";
        Console.WriteLine($"{Environment.Version},{count},{wire.Length},{hash},{mode},{(read ? "read" : "write")},{generated && candidate},{sample},{ops},{total / (double)ops:F2},{elapsed.TotalMicroseconds / ops:F3},{c0},{c1},{c2}");
    }

    void Invoke()
    {
        if (read)
        {
            var model = generated ? XmlSerializer.Deserialize<Labels>(wire, context) : XmlSerializer.Deserialize<Labels>(wire, options);
            Verify(model!);
        }
        else
        {
            byte[] data = generated ? XmlSerializer.SerializeToUtf8Bytes(labels, context) : XmlSerializer.SerializeToUtf8Bytes(labels, options);
            if (!wire.AsSpan().SequenceEqual(data)) throw new InvalidDataException("Wire mismatch");
        }
    }
}

void Verify(Labels copy)
{
    if (copy.Items.Count != count) throw new InvalidDataException("Missing labels");
    for (int i = 0; i < count; i++)
    {
        var a = labels.Items[i];
        var b = copy.Items[i];
        if (a.Value != b.Value || a.Language != b.Language || a.Comment != b.Comment) throw new InvalidDataException("Values");
    }
}

[XmlRoot("Name", Namespace = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0")]
public sealed class Labels
{
    [XmlElement("LocalizedString", Namespace = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0", IsUnwrapped = true)]
    public List<Label> Items { get; set; } = [];
}

public sealed class Label
{
    [XmlAttribute("value")] public string? Value { get; set; }
    [XmlAttribute("lang", Namespace = "http://www.w3.org/XML/1998/namespace")] public string? Language { get; set; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public string? Comment { get; set; }
}

[XmlSerializable(typeof(Labels))]
[XmlSerializable(typeof(Label))]
public sealed partial class LabelContext : XmlSerializerContext;
