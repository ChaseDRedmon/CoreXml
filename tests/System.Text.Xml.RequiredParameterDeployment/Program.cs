using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml;
using System.Xml.Linq;
using S = System.Text.Xml.XmlSerializer;

internal static class Program
{
    private const string Wire = "<packet n='7' enabled='true'><v:label xmlns:v='urn:label'>A&amp;B</v:label><Plain>x</Plain></packet>";
    private static int assertions, passed; private static readonly List<(string Name, string Error)> failures = [];
    private static void Check(bool value) { if (!value) throw new Exception("Assertion " + (assertions + 1)); assertions++; }
    private static void Case(string name, Action action) { try { action(); passed++; } catch (Exception e) { failures.Add((name, e.ToString())); } }
    private static T Throws<T>(Action action) where T : Exception { try { action(); } catch (T e) when (typeof(T) != typeof(XmlProcessingException) || e.GetType() == typeof(XmlProcessingException)) { assertions++; return e; } throw new Exception("Expected " + typeof(T)); }
    private static void Value(Packet? p) { Check(p is not null && p.Number == 7 && p.Enabled && p.Beta == 0 && p.Label == "A&B" && p.Plain == "x"); Check(p!.Trace.SequenceEqual(new[] { "base", "middle", "ctor", "beta", "enabled", "label", "before", "plain", "after" })); }
    public static int Main(string[] args)
    {
        if (args.Length != 5) throw new ArgumentException("profile inputCore sha commit report"); var version = typeof(S).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        if (Environment.Version.ToString() != "10.0.8" || Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(args[1]))) != args[2] || !version.EndsWith("+" + args[3], StringComparison.Ordinal)) throw new Exception("Input/runtime mismatch");
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { new DefaultContext(), new MetadataContext() })
        {
            string mode = context.GetType().Name; byte[] bytes = Encoding.UTF8.GetBytes(Wire);
            Case(mode + "-metadata-and-read", () => { int before = Packet.Created; var info = context.GetTypeInfo(typeof(Packet))!; Check(before == Packet.Created && info.CreateObject is null && info.CreateObjectWithArgs is not null); Check(info.ConstructorParameters.Count == 4 && info.ConstructorParameters.Select(p => p.Name).SequenceEqual(new[] { "n", "Beta", "enabled", "label" })); Check(info.Properties.Count(p => p.IsRequired) == 2 && info.ConstructorParameters.Where(p => p.Name is "n" or "Beta").All(p => p.Set is null) && info.ConstructorParameters.Where(p => p.Name is "enabled" or "label").All(p => p.Set is not null)); Value(S.Deserialize<Packet>(Wire, context)); Value((Packet?)S.Deserialize(Wire, typeof(Packet), context)); Check(Packet.Created == before + 2); });
            Case(mode + "-transports-explicit", () => { Value(S.Deserialize<Packet>(Wire.AsSpan(), context)); Value(S.Deserialize<Packet>(bytes.AsSpan(), context)); using var stream = new MemoryStream(bytes); Value(S.Deserialize<Packet>(stream, context)); Check(stream.CanRead); Value((Packet?)S.Deserialize(Wire, new XmlSerializerOptions(), context.GetTypeInfo(typeof(Packet))!)); });
            Case(mode + "-independent-output", () => { var p = S.Deserialize<Packet>(Wire, context)!; foreach (string wire in new[] { S.Serialize(p, context), Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(p, context)) }) { var e = XElement.Parse(wire); Check(e.Name == XName.Get("packet") && (string?)e.Attribute("n") == "7" && (string?)e.Attribute("enabled") == "true"); Check(e.Elements().Select(x => x.Name).SequenceEqual(new[] { XName.Get("label", "urn:label"), XName.Get("Beta"), XName.Get("Plain") })); Check(e.Element(XName.Get("label", "urn:label"))!.Value == "A&B" && e.Element("Plain")!.Value == "x"); } using var output = new MemoryStream(); S.Serialize(output, p, context); Check(output.CanWrite && XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Element("Plain")!.Value == "x"); });
            Case(mode + "-presence-defaults-nil", () => { int before = Packet.Created; foreach (string wire in new[] { "<packet/>", "<packet enabled='false'/>", "<packet><label xmlns='urn:label'>x</label></packet>" }) Throws<XmlProcessingException>(() => S.Deserialize<Packet>(wire, context)); Check(before == Packet.Created); var p = S.Deserialize<Packet>("<packet n='0' enabled='false'><label xmlns='urn:label' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></packet>", context)!; Check(p.Number == 0 && !p.Enabled && p.Label is null && p.Plain == "before"); string xml = S.Serialize(p, new XmlSerializerOptions { IgnoreNullValues = true }, context.GetTypeInfo(typeof(Packet))!); Check((string?)XElement.Parse(xml).Element(XName.Get("label", "urn:label"))!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")) == "true"); });
            Case(mode + "-Text-and-nonnullable", () => { Check(S.Deserialize<TextPacket>("<TextPacket/>", context)!.Text == ""); Check(S.Deserialize<NullableText>("<NullableText n='0'/>", context)!.Text is null); Check(S.Deserialize<NonNullable>("<NonNullable n='0'><Text xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></NonNullable>", context)!.Text is null); Throws<XmlProcessingException>(() => S.Deserialize<Explicit>("<Explicit><Text>x</Text></Explicit>", context)); Check(S.Deserialize<Explicit>("<Explicit n='0'><Text>x</Text></Explicit>", context)!.Number == 0); });
            Case(mode + "-security-and-duplicate", () => { int before = Packet.Created; foreach (string wire in new[] { "<!DOCTYPE packet [<!ENTITY x 'x'>]>" + Wire, Wire.Replace("</packet>", "<label xmlns='urn:label'>again</label></packet>", StringComparison.Ordinal), "<packet n='3' enabled='true'><label xmlns='urn:label'>" }) Throws<XmlProcessingException>(() => S.Deserialize<Packet>(wire, context)); Check(before == Packet.Created); Throws<XmlProcessingException>(() => S.Deserialize<Packet>(Wire.Replace("</packet>", "<unknown/></packet>", StringComparison.Ordinal), new XmlSerializerOptions { TypeInfoResolver = context, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); Check(before == Packet.Created); });
            Case(mode + "-owned-faults", () => { int before = Packet.Created; Check(ReferenceEquals(Packet.Failure, Throws<ApplicationException>(() => S.Deserialize<Packet>(Wire.Replace("A&amp;B", "fail", StringComparison.Ordinal), context)))); Check(Packet.Created == before + 1 && Packet.Last!.Trace.SequenceEqual(new[] { "base", "middle", "ctor", "beta", "enabled", "label" })); Check(ReferenceEquals(ThrowPacket.Failure, Throws<ApplicationException>(() => S.Deserialize<ThrowPacket>("<ThrowPacket n='0'><Value>0</Value></ThrowPacket>", context)))); });
            Case(mode + "-preserved-setter-phase-categories", () => { Check(context.GetTypeInfo(typeof(PhaseSets))!.ConstructorParameters.Count == 1); var p = S.Deserialize<PhaseSets>("<PhaseSets><Plain>2</Plain><Name>x</Name></PhaseSets>", context)!; Check(p.Trace.SequenceEqual(new[] { "ctor", "before", "plain", "name", "after" })); Check(p.Name == "x" && p.Plain == 2); var absent = S.Deserialize<PhaseSets>("<PhaseSets/>", context)!; Check(absent.Name == "seed" && absent.Trace.SequenceEqual(new[] { "ctor", "before", "after" })); Check(context.GetTypeInfo(typeof(PhaseXmlRequired))!.ConstructorParameters.Count == 1); Throws<XmlProcessingException>(() => S.Deserialize<PhaseXmlRequired>("<PhaseXmlRequired/>", context)); var q = S.Deserialize<PhaseXmlRequired>("<PhaseXmlRequired><Plain>2</Plain><Name>x</Name></PhaseXmlRequired>", context)!; Check(q.Trace.SequenceEqual(new[] { "ctor", "before", "plain", "name", "after" })); });
            Case(mode + "-required-constructor-actual-options", () => { var i = context.GetTypeInfo(typeof(Packet))!; Check(i.RequiredConstructorParameters.Count == 1 && ReferenceEquals(i.RequiredConstructorParameters[0], i.ConstructorParameters[0]) && i.RequiredConstructorParameters[0].Name == "n" && !i.RequiredConstructorParameters[0].IsRequired); const string missing = "<packet enabled='false'><label xmlns='urn:label'/></packet>"; int before = Packet.Created; Throws<XmlProcessingException>(() => S.Deserialize<Packet>(missing, context)); Check(Packet.Created == before); var actual = new XmlSerializerOptions { RespectRequiredConstructorParameters = false, TypeInfoResolver = context }; Check(S.Deserialize<Packet>(missing, actual)!.Number == 0 && context.Options.RespectRequiredConstructorParameters); var copy = new XmlSerializerOptions(context.Options); Check(copy.RespectRequiredConstructorParameters && !copy.IsReadOnly); copy.RespectRequiredConstructorParameters = false; Check(S.Deserialize<Packet>(missing, copy)!.Number == 0); var supplied = new XmlSerializerOptions { RespectRequiredConstructorParameters = false }; XmlSerializerContext suppliedContext = context is DefaultContext ? new DefaultContext(supplied) : new MetadataContext(supplied); Check(ReferenceEquals(supplied, suppliedContext.Options) && supplied.IsReadOnly && !supplied.RespectRequiredConstructorParameters); Check(S.Deserialize<Packet>(missing, suppliedContext)!.Number == 0); });
            Case(mode + "-input-only-null-and-required-Text", () => { Check(context.GetTypeInfo(typeof(NullableCtor))!.RequiredConstructorParameters.Count == 1 && context.GetTypeInfo(typeof(OptionalNullCtor))!.RequiredConstructorParameters.Count == 0); Throws<XmlProcessingException>(() => S.Deserialize<NullableCtor>("<NullableCtor/>", context)); Check(S.Deserialize<OptionalNullCtor>("<OptionalNullCtor/>", context)!.Name is null); var p = S.Deserialize<NullableCtor>("<NullableCtor><name xmlns='urn:n' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></NullableCtor>", context)!; Check(p.Name is null); var info = context.GetTypeInfo(typeof(NullableCtor))!; Check(!info.Properties.Single().IsRequired); string wire = S.Serialize(p, new XmlSerializerOptions { RespectRequiredConstructorParameters = true, IgnoreNullValues = true }, info); Check(XElement.Parse(wire).Element(XName.Get("name", "urn:n")) is null); Throws<XmlProcessingException>(() => S.Deserialize<NullableCtor>(wire, context)); Check(context.GetTypeInfo(typeof(RequiredText))!.RequiredConstructorParameters.Count == 1 && S.Deserialize<RequiredText>("<RequiredText/>", context)!.Text == ""); });
            Case(mode + "-context-options-and-root-nil", () => { Value(S.Deserialize<Packet>(Wire.Replace("label", "LABEL", StringComparison.Ordinal).Replace("urn:LABEL", "urn:label", StringComparison.Ordinal), new XmlSerializerOptions { TypeInfoResolver = context, PropertyNameCaseInsensitive = true })); int before = Packet.Created; Check(S.Deserialize<Packet>("<packet xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>", context) is null && before == Packet.Created); Throws<NotSupportedException>(() => S.Deserialize<Unregistered>("<Unregistered/>", context)); Check(S.Deserialize<Legacy>("<Legacy><Value>9</Value></Legacy>", context)!.Value == 9); });
        }
        using var file = File.Create(args[4]); using var json = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true }); json.WriteStartObject(); json.WriteString("verdict", failures.Count == 0 ? "PASS" : "FAIL"); json.WriteString("profile", args[0]); json.WriteString("runtime", Environment.Version.ToString()); json.WriteString("inputCoreSha256", args[2]); json.WriteString("linkedCoreInformationalVersion", version); json.WriteBoolean("dynamicCodeSupported", RuntimeFeature.IsDynamicCodeSupported); json.WriteBoolean("dynamicCodeCompiled", RuntimeFeature.IsDynamicCodeCompiled); json.WriteNumber("passedCases", passed); json.WriteNumber("failedCases", failures.Count); json.WriteNumber("completedAssertions", assertions); json.WriteStartArray("failures"); foreach (var f in failures) { json.WriteStartObject(); json.WriteString("name", f.Name); json.WriteString("error", f.Error); json.WriteEndObject(); } json.WriteEndArray(); json.WriteEndObject(); json.Flush(); return failures.Count == 0 ? 0 : 1;
    }
}

[XmlRoot("packet")]
public sealed class Packet : PacketMiddle, IXmlOnDeserializing, IXmlOnDeserialized
{
    public static int Created; public static Packet? Last; public static readonly ApplicationException Failure = new("owned init"); private string? label = "seed";
    public Packet(int number) : base(number) { Trace.Add("ctor"); }
    [XmlElement("label", Namespace = "urn:label"), XmlPropertyOrder(-1)] public required string? Label { get => label; set { Trace.Add("label"); if (value == "fail") throw Failure; label = value; } }
    public void OnDeserializing() { Trace.Add("before"); plain = "before"; } public void OnDeserialized() => Trace.Add("after");
}
public abstract class PacketBase
{
    private bool enabled = true; protected string? plain = "seed";
    protected PacketBase(int number) { Number = number; Packet.Created++; Packet.Last = (Packet)this; Trace.Add("base"); }
    [XmlAttribute("n"), XmlPropertyOrder(9)] public int Number { get; }
    [XmlAttribute("enabled")] public required bool Enabled { get => enabled; set { Trace.Add("enabled"); enabled = value; } }
    public string? Plain { get => plain; set { Trace.Add("plain"); plain = value; } } [XmlIgnore] public List<string> Trace { get; } = [];
}
public class PacketMiddle : PacketBase { private int beta = 99; protected PacketMiddle(int number) : base(number) { Trace.Add("middle"); } public int Beta { get => beta; init { Trace.Add("beta"); beta = value; } } }
public abstract class NumberBase(int number) { [XmlAttribute("n")] public int Number { get; } = number; }
public sealed class TextPacket(int number = 23) : NumberBase(number) { [XmlText] public required string Text { get; set; } }
public sealed class NullableText(int number) : NumberBase(number) { [XmlText] public required int? Text { get; set; } }
public sealed class NonNullable(int number) : NumberBase(number) { public required string Text { get; set; } }
public abstract class RequiredNumberBase(int number) { [XmlAttribute("n"), XmlRequired] public int Number { get; } = number; }
public sealed class Explicit(int number) : RequiredNumberBase(number) { public required string? Text { get; set; } }
public sealed class ThrowPacket : NumberBase { public static readonly ApplicationException Failure = new("owned ctor"); public ThrowPacket(int number) : base(number) { throw Failure; } public required int Value { get; set; } }
public sealed class Unregistered { public int Value { get; set; } }
public sealed class Legacy { public int Value { get; set; } }
[XmlSourceGenerationOptions(RespectRequiredConstructorParameters = true)]
[XmlSerializable(typeof(NullableCtor)), XmlSerializable(typeof(OptionalNullCtor)), XmlSerializable(typeof(RequiredText)), XmlSerializable(typeof(PhaseSets)), XmlSerializable(typeof(PhaseXmlRequired)), XmlSerializable(typeof(Packet)), XmlSerializable(typeof(TextPacket)), XmlSerializable(typeof(NullableText)), XmlSerializable(typeof(NonNullable)), XmlSerializable(typeof(Explicit)), XmlSerializable(typeof(ThrowPacket)), XmlSerializable(typeof(Legacy))] public partial class DefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata, RespectRequiredConstructorParameters = true)]
[XmlSerializable(typeof(NullableCtor)), XmlSerializable(typeof(OptionalNullCtor)), XmlSerializable(typeof(RequiredText)), XmlSerializable(typeof(PhaseSets)), XmlSerializable(typeof(PhaseXmlRequired)), XmlSerializable(typeof(Packet)), XmlSerializable(typeof(TextPacket)), XmlSerializable(typeof(NullableText)), XmlSerializable(typeof(NonNullable)), XmlSerializable(typeof(Explicit)), XmlSerializable(typeof(ThrowPacket)), XmlSerializable(typeof(Legacy))] public partial class MetadataContext : XmlSerializerContext;

public sealed class PhaseSets : IXmlOnDeserializing, IXmlOnDeserialized
{
    private string? name = "seed"; private int plain = 99; [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public PhaseSets(int id = 7) { Id = id; Trace.Add("ctor"); } public int Id { get; }
    public required string? Name { get => name; set { Trace.Add("name"); name = value; } } public int Plain { get => plain; set { Trace.Add("plain"); plain = value; } } [XmlIgnore] public List<string> Trace { get; } = [];
    public void OnDeserializing() { Trace.Add("before"); plain = 111; } public void OnDeserialized() => Trace.Add("after");
}
public sealed class PhaseXmlRequired : IXmlOnDeserializing, IXmlOnDeserialized
{
    private string? name = "seed"; private int plain = 99; public PhaseXmlRequired(int id = 7) { Id = id; Trace.Add("ctor"); } public int Id { get; }
    [XmlRequired] public string? Name { get => name; set { Trace.Add("name"); name = value; } } public int Plain { get => plain; set { Trace.Add("plain"); plain = value; } } [XmlIgnore] public List<string> Trace { get; } = [];
    public void OnDeserializing() { Trace.Add("before"); plain = 111; } public void OnDeserialized() => Trace.Add("after");
}

public sealed class NullableCtor(string? name) { [XmlElement("name", Namespace = "urn:n")] public string? Name { get; } = name; }
public sealed class OptionalNullCtor(string? name = null) { public string? Name { get; } = name; }
public sealed class RequiredText(string? text) { [XmlText] public string? Text { get; } = text; }
