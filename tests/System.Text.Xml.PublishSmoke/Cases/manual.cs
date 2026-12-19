using System.Runtime.CompilerServices;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using Serializer = System.Text.Xml.XmlSerializer;

Check(args.Length == 2 && string.Equals(args[1], "manual", StringComparison.Ordinal) && args[0] is ("jit" or "aot"), "Expected: jit|aot manual");
Check(Environment.Version == new Version(10, 0, 16), "Expected runtime 10.0.16");
Check(RuntimeFeature.IsDynamicCodeSupported == string.Equals(args[0], "jit", StringComparison.Ordinal), "Unexpected dynamic-code runtime mode");
Console.WriteLine($"RUNTIME {Environment.Version} {args[0]}");

var options = new XmlSerializerOptions { TypeInfoResolver = new RejectLookup() };
var root = new XmlTypeInfo<Record>("record", static () => new Record(), [
    new("id", typeof(int), static o => ((Record)o).Id, static (o, v) => ((Record)o).Id = (int)v!, XmlMemberKind.Attribute),
    new("name", typeof(string), static o => ((Record)o).Name, static (o, v) => ((Record)o).Name = (string)v!)]);
const string expected = "<record id=\"7\"><name>Ada</name></record>";
var xml = Serializer.Serialize(new Record { Id = 7, Name = "Ada" }, options, root);
Check(string.Equals(xml, expected, StringComparison.Ordinal), "manual wire: " + xml);
var copy = Serializer.Deserialize(expected, options, root)!;
Check(copy.Id == 7 && string.Equals(copy.Name, "Ada", StringComparison.Ordinal), "manual readback");
Check(string.Equals(Serializer.Serialize(copy, options, root), expected, StringComparison.Ordinal), "manual rewrite");
Console.WriteLine("PASS manual");
static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
public sealed class RejectLookup : IXmlTypeInfoResolver
{
    public XmlTypeInfo? GetTypeInfo(Type type) => throw new InvalidOperationException("Unexpected contract lookup: " + type);
}
public sealed class Record { public int Id { get; set; } public string Name { get; set; } = ""; }
