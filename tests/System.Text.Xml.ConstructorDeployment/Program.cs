using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using S = System.Text.Xml.XmlSerializer;

internal static class Program
{
    private const string Wire = "<packet n='7' enabled='true'><q:text xmlns:q='urn:c0'>A&amp;B</q:text><maybe xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><state>Ready</state><bytes>AAEC</bytes></packet>";
    private static int assertions, passed;
    private static readonly List<(string Name, string Error)> failures = [];
    private static void Check(bool condition) { if (!condition) throw new Exception("Assertion " + (assertions + 1)); assertions++; }
    private static void Case(string name, Action action) { try { action(); passed++; } catch (Exception e) { failures.Add((name, e.ToString())); } }
    private static T Throws<T>(Action action) where T : Exception
    { try { action(); } catch (T e) when (typeof(T) != typeof(XmlProcessingException) || e.GetType() == typeof(XmlProcessingException)) { assertions++; return e; } throw new Exception("Expected " + typeof(T)); }
    private static Packet Create(object?[] a) => new((int)a[2]!, (string?)a[4], (bool)a[5]!, (int?)a[1], (PacketState)a[0]!, (byte[]?)a[3]);
    private static XmlTypeInfo<Packet> Info(Func<object?[], Packet>? creator = null, Action<object>? before = null, Action<object>? after = null, bool required = false)
    {
        var n = new XmlPropertyInfo("n", typeof(int), o => ((Packet)o).Number, null, XmlMemberKind.Attribute, "", required, 9);
        var text = new XmlPropertyInfo("text", typeof(string), o => ((Packet)o).Text, null, XmlMemberKind.Element, "urn:c0", false, -1);
        var enabled = new XmlPropertyInfo("enabled", typeof(bool), o => ((Packet)o).Enabled, null, XmlMemberKind.Attribute);
        var maybe = new XmlPropertyInfo("maybe", typeof(int?), o => ((Packet)o).Maybe, null, XmlMemberKind.Element, "", false, 1);
        var state = new XmlPropertyInfo("state", typeof(PacketState), o => ((Packet)o).State, null, XmlMemberKind.Element, "", false, 2);
        var bytes = new XmlPropertyInfo("bytes", typeof(byte[]), o => ((Packet)o).Bytes, null, XmlMemberKind.Element, "", false, 3);
        return new("packet", null, [n, text, enabled, maybe, state, bytes], "", null, null, before, after, null,
            creator ?? Create, [state, maybe, n, bytes, text, enabled], [PacketState.None, null, 0, null, null, false]);
    }
    private static void Complete(Packet? p) { Check(p is not null); Check(p!.Number == 7 && p.Text == "A&B" && p.Enabled && p.Maybe is null && p.State == PacketState.Ready); Check(p.Bytes!.SequenceEqual(new byte[] { 0, 1, 2 })); }
    private static void Inspect(string xml)
    {
        var r = XElement.Parse(xml); Check(r.Name == XName.Get("packet")); Check((string?)r.Attribute("n") == "7" && (string?)r.Attribute("enabled") == "true");
        Check(r.Elements().Select(e => e.Name).SequenceEqual(new[] { XName.Get("text", "urn:c0"), XName.Get("maybe"), XName.Get("state"), XName.Get("bytes") }));
        Check(r.Element(XName.Get("text", "urn:c0"))!.Value == "A&B"); Check((string?)r.Element("maybe")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")) == "true"); Check(r.Element("state")!.Value == "Ready"); Check(r.Element("bytes")!.Value == "AAEC");
    }
    public static int Main(string[] args)
    {
        if (args.Length != 5) throw new ArgumentException("profile inputCore sha commit report");
        var version = typeof(S).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "missing";
        if (Environment.Version.ToString() != "10.0.8" || Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(args[1]))) != args[2] || !version.EndsWith("+" + args[3], StringComparison.Ordinal)) throw new Exception("Input/runtime mismatch");
        var bytes = Encoding.UTF8.GetBytes(Wire); int creates = 0; var trace = new List<string>(); var retained = new List<object?[]>();
        var info = Info(a => { creates++; retained.Add(a); trace.Add("create"); return Create(a); }, _ => trace.Add("before"), _ => trace.Add("after"));
        // The first model creation is the explicit parameterized read, not a caller initializer/preservation workaround.
        Case("string", () => Complete(S.Deserialize<Packet>(Wire, new(), info)));
        Case("char-span", () => Complete(S.Deserialize<Packet>(Wire.AsSpan(), new(), info)));
        Case("utf8-span", () => Complete(S.Deserialize<Packet>(bytes.AsSpan(), new(), info)));
        Case("borrowed-stream", () => { using var s = new MemoryStream(bytes); Complete(S.Deserialize<Packet>(s, new(), info)); Check(s.CanRead); });
        Case("untyped-root", () => Complete((Packet?)S.Deserialize(Wire, new XmlSerializerOptions(), (XmlTypeInfo)info)));
        Case("independent-wire", () =>
        {
            var p = S.Deserialize<Packet>(Wire, new(), info)!; int count = creates;
            Inspect(S.Serialize(p, new(), info)); Inspect(Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(p, new(), info)));
            using var sink = new MemoryStream(); S.Serialize(sink, p, new(), info); Check(sink.CanWrite); Inspect(Encoding.UTF8.GetString(sink.ToArray())); Check(creates == count);
        });
        Case("missing-defaults", () => { var p = S.Deserialize<Packet>("<packet/>", new(), info)!; Check(p.Number == 0 && p.Text is null && !p.Enabled && p.Maybe is null && p.State == PacketState.None && p.Bytes is null); });
        Case("nil-root", () => { int c = creates; Check(S.Deserialize<Packet>("<packet xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>", new(), info) is null); Check(c == creates); });
        Case("empty-nil-nullable-values", () =>
        {
            var p = S.Deserialize<Packet>("<packet enabled='false'><text xmlns='urn:c0'/><maybe>0</maybe><state>None</state><bytes/></packet>", new(), info)!;
            Check(p.Text == "" && p.Maybe == 0 && !p.Enabled && p.State == PacketState.None && p.Bytes is { Length: 0 });
        });
        Case("required-before-creator", () => { int c = creates; var req = Info(_ => { creates++; throw new Exception("must not create"); }, required: true); Throws<XmlProcessingException>(() => S.Deserialize<Packet>("<packet/>", new(), req)); Check(c == creates); });
        Case("malformed-dtd-unknown-before-creator", () =>
        {
            int c = creates; var strict = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
            foreach (var xml in new[] { "<packet><state>Ready", "<packet><unknown/></packet>", "<!DOCTYPE packet [<!ENTITY x 'x'>]><packet/>" }) Throws<XmlProcessingException>(() => S.Deserialize<Packet>(xml, strict, info)); Check(c == creates);
        });
        Case("converter-duplicate-precedence", () =>
        {
            var converter = new TextConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter); int c = creates;
            Throws<XmlProcessingException>(() => S.Deserialize<Packet>("<packet><text xmlns='urn:c0'>a</text><text xmlns='urn:c0'>b</text></packet>", options, info)); Check(converter.Reads == 1 && c == creates);
            converter.Failure = new ApplicationException("owned converter"); Check(ReferenceEquals(converter.Failure, Throws<ApplicationException>(() => S.Deserialize<Packet>(Wire, options, info)))); Check(c == creates);
        });
        Case("creator-retains-throwing-array", () =>
        {
            object?[]? frame = null; var fault = new ApplicationException("owned creator"); int before = 0, after = 0;
            var bad = Info(a => { frame = a; throw fault; }, _ => before++, _ => after++);
            Check(ReferenceEquals(fault, Throws<ApplicationException>(() => S.Deserialize<Packet>(Wire, new(), bad)))); Check(before == 0 && after == 0); Check(frame is not null && (int)frame[2]! == 7 && (string?)frame[4] == "A&B");
        });
        Case("callback-terminal", () =>
        {
            int c = 0, after = 0; var fault = new ApplicationException("owned callback"); var bad = Info(a => { c++; return Create(a); }, _ => throw fault, _ => after++);
            Check(ReferenceEquals(fault, Throws<ApplicationException>(() => S.Deserialize<Packet>(Wire, new(), bad)))); Check(c == 1 && after == 0);
        });
        Case("owned-source-fault-borrowed-input", () =>
        {
            using var source = new FailedRead(); int c = creates; Check(ReferenceEquals(source.Failure, Throws<IOException>(() => S.Deserialize<Packet>(source, new(), info)))); Check(!source.Disposed && c == creates);
        });
        Case("fresh-vectors-and-callback-trace", () =>
        {
            Check(retained.Count == creates); Check(retained.Distinct(ReferenceEqualityComparer.Instance).Count() == retained.Count);
            Check(trace.SequenceEqual(Enumerable.Repeat(new[] { "create", "before", "after" }, creates).SelectMany(x => x))); Check((int)retained[0][2]! == 7 && (string?)retained[0][4] == "A&B");
        });
        using var file = File.Create(args[4]); using var json = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true });
        json.WriteStartObject(); json.WriteString("verdict", failures.Count == 0 ? "PASS" : "FAIL"); json.WriteString("profile", args[0]); json.WriteString("runtime", Environment.Version.ToString());
        json.WriteString("inputCoreSha256", args[2]); json.WriteString("linkedCoreInformationalVersion", version); json.WriteBoolean("dynamicCodeSupported", RuntimeFeature.IsDynamicCodeSupported); json.WriteBoolean("dynamicCodeCompiled", RuntimeFeature.IsDynamicCodeCompiled);
        json.WriteNumber("passedCases", passed); json.WriteNumber("failedCases", failures.Count); json.WriteNumber("completedAssertions", assertions); json.WriteStartArray("failures");
        foreach (var f in failures) { json.WriteStartObject(); json.WriteString("name", f.Name); json.WriteString("error", f.Error); json.WriteEndObject(); } json.WriteEndArray(); json.WriteEndObject(); json.Flush(); return failures.Count == 0 ? 0 : 1;
    }
    private sealed class TextConverter : XmlConverter<string>
    {
        public int Reads; public ApplicationException? Failure;
        public override string Read(global::System.Text.Xml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; if (Failure is not null) throw Failure; return r.ReadElementContentAsString(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter w, string v, XmlSerializerOptions o) => w.WriteString(v);
    }
    private sealed class FailedRead : Stream
    {
        public readonly IOException Failure = new("owned source"); public bool Disposed;
        public override bool CanRead => !Disposed; public override bool CanSeek => false; public override bool CanWrite => false;
        public override int Read(byte[] b, int o, int c) => throw Failure; public override int Read(Span<byte> b) => throw Failure;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}
public enum PacketState { None, Ready }
public sealed class Packet(int number, string? text, bool enabled, int? maybe, PacketState state, byte[]? bytes)
{
    public int Number { get; } = number; public string? Text { get; } = text; public bool Enabled { get; } = enabled;
    public int? Maybe { get; } = maybe; public PacketState State { get; } = state; public byte[]? Bytes { get; } = bytes;
}
