using System.Runtime.CompilerServices;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Serializer = System.Text.Xml.XmlSerializer;

Check(args.Length == 2 && string.Equals(args[1], "converter", StringComparison.Ordinal) && args[0] is ("jit" or "aot"), "Expected: jit|aot converter");
Check(Environment.Version == new Version(10, 0, 16), "Expected runtime 10.0.16");
Check(RuntimeFeature.IsDynamicCodeSupported == string.Equals(args[0], "jit", StringComparison.Ordinal), "Unexpected dynamic-code runtime mode");
Console.WriteLine($"RUNTIME {Environment.Version} {args[0]}");

var options = new XmlSerializerOptions { TypeInfoResolver = new RejectLookup() };
var converter = new ShiftConverter();
options.Converters.Add(converter);
const string expected = "<Value>17</Value>";
var xml = Serializer.Serialize(new Value { Number = 7 }, options);
Check(string.Equals(xml, expected, StringComparison.Ordinal), "converter wire: " + xml);
var copy = Serializer.Deserialize<Value>(expected, options);
Check(copy is not null && copy.Number == 7, "converter readback");
Check(string.Equals(Serializer.Serialize(copy, options), expected, StringComparison.Ordinal), "converter rewrite");
Check(converter.Reads == 1 && converter.Writes == 2, "converter dispatch");
Console.WriteLine("PASS converter");
static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }

public sealed class Value { public int Number { get; set; } }
public sealed class RejectLookup : IXmlTypeInfoResolver
{
    public XmlTypeInfo? GetTypeInfo(Type type) => throw new InvalidOperationException("Unexpected contract lookup: " + type);
}
public sealed class ShiftConverter : XmlConverter<Value>
{
    public int Reads, Writes;
    public override Value Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        Reads++;
        var value = new Value { Number = reader.ReadElementContentAsInt() - 10 };
        if (!reader.EOF) throw new InvalidOperationException("Converter did not consume its subtree");
        return value;
    }
    public override void Write(CoreXmlWriter writer, Value value, XmlSerializerOptions options)
    {
        Writes++;
        writer.WriteValue(value.Number + 10);
    }
}
