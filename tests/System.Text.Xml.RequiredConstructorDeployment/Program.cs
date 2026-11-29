using System.Diagnostics.CodeAnalysis;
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
    private const string Wire = "<packet n='7' enabled='true'><v:label xmlns:v='urn:label'>A&amp;B</v:label><maybe xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><state>Ready</state><bytes>AAEC</bytes></packet>";
    private static int assertions, passed; private static readonly List<(string Name, string Error)> failures = [];
    private static void Check(bool value) { if (!value) throw new Exception("Assertion " + (assertions + 1)); assertions++; }
    private static void Case(string name, Action action) { try { action(); passed++; } catch (Exception e) { failures.Add((name, e.ToString())); } }
    private static T Throws<T>(Action action) where T : Exception { try { action(); } catch (T e) when (typeof(T) != typeof(XmlProcessingException) || e.GetType() == typeof(XmlProcessingException)) { assertions++; return e; } throw new Exception("Expected " + typeof(T)); }
    private static void Value(Packet? p) { Check(p is not null && p.Number == 7 && p.Label == "A&B" && p.Enabled && p.Optional is null && p.State == PacketState.Ready && p.Bytes.Span.SequenceEqual(new byte[] { 0, 1, 2 })); Check(p!.Before == 1 && p.After == 1); Check(p.Trace.SequenceEqual(new[] { "base", "ctor", "enabled", "label", "before", "after" })); Check(decimal.GetBits(p.Money).SequenceEqual(new[] { 0, 0, 0, unchecked((int)0x80020000) })); Check(BitConverter.DoubleToInt64Bits(p.Fraction) == long.MinValue); Check(float.IsNaN(p.Single)); }
    private static void Inspect(string xml)
    {
        var e = XElement.Parse(xml); Check(e.Name == XName.Get("packet") && (string?)e.Attribute("n") == "7" && (string?)e.Attribute("enabled") == "true");
        Check(e.Elements().Select(x => x.Name).SequenceEqual(new[] { XName.Get("label", "urn:label"), XName.Get("maybe"), XName.Get("state"), XName.Get("bytes"), XName.Get("Money"), XName.Get("Fraction"), XName.Get("Single") }));
        Check(e.Element(XName.Get("label", "urn:label"))!.Value == "A&B"); Check((string?)e.Element("maybe")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")) == "true"); Check(e.Element("state")!.Value == "Ready" && e.Element("bytes")!.Value == "AAEC"); Check(e.Element("Money")!.Value == "0.00" && e.Element("Fraction")!.Value == "-0" && e.Element("Single")!.Value == "NaN");
    }
    public static int Main(string[] args)
    {
        if (args.Length != 5) throw new ArgumentException("profile inputCore sha commit report"); var version = typeof(S).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        if (Environment.Version.ToString() != "10.0.8" || Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(args[1]))) != args[2] || !version.EndsWith("+" + args[3], StringComparison.Ordinal)) throw new Exception("Input/runtime mismatch");
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { new DefaultContext(), new MetadataContext() })
        {
            string mode = context.GetType().Name; var bytes = Encoding.UTF8.GetBytes(Wire);
            Case(mode + "-metadata-and-read-first", () =>
            {
                int before = Packet.Created; var info = context.GetTypeInfo(typeof(Packet))!; Check(info.CreateObject is null && info.CreateObjectWithArgs is not null && info.ConstructorParameters.Count == 3 && info.Properties.Count(p => p.Set is not null) == 6); Check(Packet.Created == before);
                Value(S.Deserialize<Packet>(Wire, context)); Value((Packet?)S.Deserialize(Wire, typeof(Packet), context)); Check(Packet.Created == before + 2);
            });
            Case(mode + "-transport-and-explicit", () =>
            {
                Value(S.Deserialize<Packet>(Wire.AsSpan(), context)); Value(S.Deserialize<Packet>(bytes.AsSpan(), context));
                using var input = new MemoryStream(bytes); Value(S.Deserialize<Packet>(input, context)); Check(input.CanRead);
                Value((Packet?)S.Deserialize(Wire, new XmlSerializerOptions(), context.GetTypeInfo(typeof(Packet))!));
            });
            Case(mode + "-independent-wire", () =>
            {
                var p = S.Deserialize<Packet>(Wire, context)!; int count = Packet.Created;
                Inspect(S.Serialize(p, context)); Inspect(Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(p, context)));
                using var output = new MemoryStream(); S.Serialize(output, p, context); Check(output.CanWrite); Inspect(Encoding.UTF8.GetString(output.ToArray())); Check(count == Packet.Created);
            });
            Case(mode + "-inherited-text-and-defaults", () =>
            {
                var record = S.Deserialize<ScalarRecord>("<record n='3'>text&amp;value</record>", context)!; Check(record.Number == 3 && record.Text == "text&value");
                var empty = S.Deserialize<ScalarRecord>("<record/>", context)!; Check(empty.Number == 23 && empty.Text == ""); Check(S.Deserialize<Clock>("<Clock/>", context)!.Value.Ticks == 638000000000000000);
            });
            Case(mode + "-nil-required-and-defaults", () =>
            {
                int before = Packet.Created; Check(S.Deserialize<Packet>("<packet xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>", context) is null); Check(before == Packet.Created);
                Throws<XmlProcessingException>(() => S.Deserialize<Packet>("<packet/>", context)); Check(before == Packet.Created);
                var p = S.Deserialize<Packet>("<packet n='0'/>", context)!; Check(p.Number == 0 && p.Label is null && !p.Enabled && p.Optional == 17 && p.State == PacketState.Ready && p.Bytes.IsEmpty);
            });
            Case(mode + "-malformed-security-and-duplicate", () =>
            {
                int before = Packet.Created;
                foreach (var xml in new[] { "<packet n='7'><state>Ready", "<!DOCTYPE packet [<!ENTITY x 'x'>]><packet n='7'/>" }) Throws<XmlProcessingException>(() => S.Deserialize<Packet>(xml, context)); Check(before == Packet.Created);
                var converter = new TextConverter(); var options = new XmlSerializerOptions { TypeInfoResolver = context, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }; options.Converters.Add(converter);
                Throws<XmlProcessingException>(() => S.Deserialize<Packet>("<packet n='7'><label xmlns='urn:label'>a</label><label xmlns='urn:label'>b</label></packet>", options)); Check(converter.Reads == 1 && before == Packet.Created);
                Throws<XmlProcessingException>(() => S.Deserialize<Packet>("<packet n='7'><unknown/></packet>", options)); Check(before == Packet.Created);
            });
            Case(mode + "-owned-faults", () =>
            {
                int baseBefore = ThrowBase.Created; Check(ReferenceEquals(ThrowPacket.Failure, Throws<ApplicationException>(() => S.Deserialize<ThrowPacket>("<ThrowPacket/>", context)))); Check(ThrowBase.Created == baseBefore + 1);
                Check(ReferenceEquals(Packet.SetterFailure, Throws<ApplicationException>(() => S.Deserialize<Packet>("<packet n='7'><label xmlns='urn:label'>fail</label><enabled>false</enabled></packet>", context))));
                Check(Packet.Last is not null && Packet.Last.Before == 0 && Packet.Last.After == 0); Check(Packet.Last!.Trace.SequenceEqual(new[] { "base", "ctor", "enabled", "label" }));
                using var input = new FailedRead(); int before = Packet.Created; Check(ReferenceEquals(input.Failure, Throws<IOException>(() => S.Deserialize<Packet>(input, context)))); Check(!input.Disposed && before == Packet.Created);
            });
            Case(mode + "-context-only-and-case-options", () =>
            {
                Throws<NotSupportedException>(() => S.Deserialize<Unregistered>("<Unregistered/>", context));
                var options = new XmlSerializerOptions { TypeInfoResolver = context, PropertyNameCaseInsensitive = true }; Value(S.Deserialize<Packet>(Wire.Replace("label", "LABEL", StringComparison.Ordinal).Replace("urn:LABEL", "urn:label", StringComparison.Ordinal), options));
                var info = context.GetTypeInfo(typeof(Packet))!; Check(info.ConstructorParameters[0].Name == "n"); Check(S.Deserialize<LegacyZero>("<LegacyZero><Value>9</Value></LegacyZero>",context)!.Value==9);
                var no = S.Deserialize<NoPresence>("<NoPresence/>", context)!; Check(no.Id==7 && no.Value is null && no.Plain=="ctor"); var ni=context.GetTypeInfo(typeof(NoPresence))!; Check(ni.Properties.All(p=>!p.IsRequired)); Check(ni.ConstructorParameters.Count==2 && ni.ConstructorParameters.All(p=>p.Set is null));
            });
        }
        using var file = File.Create(args[4]); using var json = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true });
        json.WriteStartObject(); json.WriteString("verdict", failures.Count == 0 ? "PASS" : "FAIL"); json.WriteString("profile", args[0]); json.WriteString("runtime", Environment.Version.ToString()); json.WriteString("inputCoreSha256", args[2]); json.WriteString("linkedCoreInformationalVersion", version); json.WriteBoolean("dynamicCodeSupported", RuntimeFeature.IsDynamicCodeSupported); json.WriteBoolean("dynamicCodeCompiled", RuntimeFeature.IsDynamicCodeCompiled); json.WriteNumber("passedCases", passed); json.WriteNumber("failedCases", failures.Count); json.WriteNumber("completedAssertions", assertions); json.WriteStartArray("failures"); foreach (var f in failures) { json.WriteStartObject(); json.WriteString("name", f.Name); json.WriteString("error", f.Error); json.WriteEndObject(); } json.WriteEndArray(); json.WriteEndObject(); json.Flush(); return failures.Count == 0 ? 0 : 1;
    }
    private sealed class TextConverter : XmlConverter<string> { public int Reads; public override string Read(global::System.Text.Xml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; return r.ReadElementContentAsString(); } public override void Write(global::System.Text.Xml.CoreXmlWriter w, string v, XmlSerializerOptions o) => w.WriteString(v); }
    private sealed class FailedRead : Stream
    {
        public readonly IOException Failure = new("owned source"); public bool Disposed; public override bool CanRead => !Disposed; public override bool CanSeek => false; public override bool CanWrite => false;
        public override int Read(byte[] b, int o, int c) => throw Failure; public override int Read(Span<byte> b) => throw Failure;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException(); protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}
public enum PacketState { None, Ready }
[XmlRoot("packet")]
public abstract class PacketBase
{
    private readonly int number; [XmlIgnore] public List<string> Trace { get; } = []; [XmlConstructor] protected PacketBase(int number) { this.number = number; Trace.Add("base"); }
    [XmlAttribute("n"), XmlRequired, XmlPropertyOrder(9)] public required int Number { get => number; init => throw new Exception("bound required base setter"); }
}
public class PacketMiddle(int number) : PacketBase(number)
{
    private bool enabled = true; [XmlAttribute("enabled")] public required bool Enabled { get => enabled; init { Trace.Add("enabled"); enabled = value; } }
}
public sealed class Packet : PacketMiddle, IXmlOnDeserializing, IXmlOnDeserialized
{
    public static int Created; public static Packet? Last;
    [SetsRequiredMembers] public Packet() : base(-1) => throw new Exception("unselected zero"); [SetsRequiredMembers] public Packet(Guid other) : base(-2) => throw new Exception("unselected overload");
    [XmlConstructor, SetsRequiredMembers] public Packet(int number = 7) : base(number) { Created++; Last = this; Trace.Add("ctor"); }
    [XmlElement("label", Namespace = "urn:label"), XmlPropertyOrder(-5)] public required string? Label { get => label; init { Trace.Add("label"); if(value == "fail") throw SetterFailure; label = value; } }
    private string? label = "fallback"; public static readonly ApplicationException SetterFailure = new("owned setter");
    [XmlElement("maybe"), XmlPropertyOrder(1)] public required int? Optional { get; set; } = 17;
    [XmlElement("state"), XmlPropertyOrder(2)] public required PacketState? State { get; set; } = PacketState.Ready;
    [XmlElement("bytes"), XmlPropertyOrder(3)] public Memory<byte> Bytes { get; set; }
    [XmlPropertyOrder(4)] public decimal Money { get; set; } = new decimal(0, 0, 0, true, 2); [XmlPropertyOrder(5)] public double Fraction { get; set; } = -0.0d; [XmlPropertyOrder(6)] public float Single { get; set; } = float.NaN;
    [XmlIgnore] public int Before { get; private set; } [XmlIgnore] public int After { get; private set; }
    public void OnDeserializing() { Trace.Add("before"); Before++; } public void OnDeserialized() { Trace.Add("after"); After++; }
}
[XmlRoot("record")] public abstract class TextBase(int number) { [XmlAttribute("n")] public int Number { get; } = number; }
public sealed class ScalarRecord : TextBase { [SetsRequiredMembers] public ScalarRecord():base(-1)=>throw new Exception("unselected"); [XmlConstructor, SetsRequiredMembers] public ScalarRecord(int number=23):base(number){} [XmlText] public required string Text { get; init; } = "fallback"; }
public abstract class ThrowBase { public static int Created; protected ThrowBase(int value) { Value=value;Created++; } public required int Value { get; init; } }
public sealed class ThrowPacket:ThrowBase { public static readonly ApplicationException Failure = new("owned ctor"); [SetsRequiredMembers] public ThrowPacket():base(-1) => throw new Exception("unselected zero"); [XmlConstructor, SetsRequiredMembers] public ThrowPacket(int value=7):base(value) => throw Failure; }
[method: XmlConstructor] public sealed record Clock([System.Runtime.InteropServices.Optional, DateTimeConstant(638000000000000000)]DateTime Value) { public Clock():this(DateTime.MaxValue) { } }
public sealed class LegacyZero { [XmlConstructor, SetsRequiredMembers] public LegacyZero() => Value=23; public LegacyZero(int value) => throw new Exception("other"); public int Value { get; set; } }
public sealed class NoPresence { private readonly int id; [SetsRequiredMembers] public NoPresence(int id=7) => this.id=id; public required int Id { get=>id; init=>throw new Exception("bound required replay"); } public required string? Value { get; init; }="seed"; public required string? Plain { get; set; }="ctor"; }
public sealed class Unregistered { }
[XmlSerializable(typeof(Packet))][XmlSerializable(typeof(ScalarRecord))][XmlSerializable(typeof(ThrowPacket))][XmlSerializable(typeof(Clock))][XmlSerializable(typeof(LegacyZero))][XmlSerializable(typeof(NoPresence))]public partial class DefaultContext : XmlSerializerContext { }
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(Packet))][XmlSerializable(typeof(ScalarRecord))][XmlSerializable(typeof(ThrowPacket))][XmlSerializable(typeof(Clock))][XmlSerializable(typeof(LegacyZero))][XmlSerializable(typeof(NoPresence))]public partial class MetadataContext : XmlSerializerContext { }
