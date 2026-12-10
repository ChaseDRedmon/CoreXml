using System.Runtime.CompilerServices;
using System.Diagnostics.CodeAnalysis;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Serializer = System.Text.Xml.XmlSerializer;

Check(args.Length == 2 && args[1] == "reflection" && args[0] is ("jit" or "aot"), "Expected: jit|aot reflection");
Check(Environment.Version == new Version(10, 0, 8), "Expected runtime 10.0.8");
Check(RuntimeFeature.IsDynamicCodeSupported == (args[0] == "jit"), "Unexpected dynamic-code runtime mode");
Console.WriteLine($"RUNTIME {Environment.Version} {args[0]}");

PreserveDeclaredGraph();
IXmlTypeInfoResolver resolver = new ReflectionXmlTypeInfoResolver();
var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
Contract(resolver.GetTypeInfo(typeof(Record)), typeof(Record), "record", "urn:smoke",
    ("id", typeof(int), XmlMemberKind.Attribute, "", false),
    ("name", typeof(string), XmlMemberKind.Element, "urn:smoke", true),
    ("child", typeof(Child), XmlMemberKind.Element, "urn:smoke", true),
    ("base", typeof(string), XmlMemberKind.Attribute, "", false));
Contract(resolver.GetTypeInfo(typeof(Child)), typeof(Child), "leaf", "urn:smoke",
    ("text", typeof(string), XmlMemberKind.Element, "urn:smoke", true));
Contract(resolver.GetTypeInfo(typeof(Empty)), typeof(Empty), "empty", "");

const string expected = "<record id=\"7\" base=\"B\" xmlns=\"urn:smoke\"><name>Ada</name><child><text>Tea</text></child></record>";
var value = new Record { Id = 7, Name = "Ada", BaseCode = "B", Child = new Child { Text = "Tea" }, Ignored = "must-not-appear" };
var xml = Serializer.Serialize(value, options);
Check(xml == expected, "reflection wire: " + xml);
var copy = Serializer.Deserialize<Record>(expected, options);
Check(copy is not null && copy.Id == 7 && copy.Name == "Ada" && copy.BaseCode == "B" &&
    copy.Child is not null && copy.Child.Text == "Tea" && copy.Ignored == "ignored-default", "reflection readback");
Check(Serializer.Serialize(copy, options) == expected, "reflection rewrite");

const string childWire = "<leaf xmlns=\"urn:smoke\"><text>Tea</text></leaf>";
Check(Serializer.Serialize(new Child { Text = "Tea" }, options) == childWire, "reflection child wire");
var child = Serializer.Deserialize<Child>(childWire, options);
Check(child is not null && child.Text == "Tea", "reflection child readback");
Check(Serializer.Serialize(child, options) == childWire, "reflection child rewrite");
MissingRequired(expected.Replace("<name>Ada</name>", ""), "name", options);
MissingRequired(expected.Replace("<child><text>Tea</text></child>", ""), "child", options);
MissingRequired(expected.Replace("<text>Tea</text>", ""), "text", options);

const string emptyWire = "<empty />";
Check(Serializer.Serialize(new Empty(), options) == emptyWire, "reflection empty wire");
var empty = Serializer.Deserialize<Empty>(emptyWire, options);
Check(empty is not null, "reflection empty readback");
Check(Serializer.Serialize(empty, options) == emptyWire, "reflection empty rewrite");
Console.WriteLine("PASS reflection");

static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
static void Contract(XmlTypeInfo? info, Type type, string root, string ns,
    params (string Name, Type Type, XmlMemberKind Kind, string Namespace, bool Required)[] members)
{
    Check(info is not null && info.Type == type && info.RootName.Name == root && info.RootName.Namespace == ns &&
        info.CreateObject is not null && info.Properties.Select(p => (p.Name, p.PropertyType, p.Kind, p.NamespaceUri, p.IsRequired))
            .SequenceEqual(members), "reflection discovered contract: " + type);
}
static void MissingRequired(string wire, string member, XmlSerializerOptions options)
{
    try { _ = Serializer.Deserialize<Record>(wire, options); }
    catch (XmlProcessingException error) when (error.Message.Contains($"Required member '{member}' is missing.", StringComparison.Ordinal)) { return; }
    throw new InvalidOperationException("reflection accepted missing required member: " + member);
}

[DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Record))]
[DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Base))]
[DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Child))]
[DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Empty))]
static void PreserveDeclaredGraph() { }

public class Base
{
    [XmlAttribute("base"), XmlPropertyOrder(0)]
    public string BaseCode { get; set; } = "";
}
[XmlRoot("record", Namespace = "urn:smoke")]
public sealed class Record : Base
{
    [XmlAttribute("id"), XmlPropertyOrder(-3)]
    public int Id { get; set; }
    [XmlElement("name", Namespace = "urn:smoke"), XmlRequired, XmlPropertyOrder(-2)]
    public string Name { get; set; } = "";
    [XmlElement("child", Namespace = "urn:smoke"), XmlRequired, XmlPropertyOrder(-1)]
    public Child Child { get; set; } = null!;
    [XmlIgnore]
    public string Ignored { get; set; } = "ignored-default";
}
[XmlRoot("leaf", Namespace = "urn:smoke")]
public sealed class Child
{
    [XmlElement("text", Namespace = "urn:smoke"), XmlRequired]
    public string Text { get; set; } = "";
}
[XmlRoot("empty")]
public sealed class Empty;
