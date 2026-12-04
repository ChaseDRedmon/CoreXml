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
    private const string Wire = "<packet><second>2</second><z>9</z><m>5</m><a>4</a><first>1</first></packet>";
    private static int passed, assertions;
    private static readonly List<string> failures = [];
    private static void Check(bool condition) { if (!condition) throw new Exception("Assertion " + (assertions + 1)); assertions++; }
    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); } catch (T e) when (typeof(T) != typeof(XmlProcessingException) || e.GetType() == typeof(XmlProcessingException)) { assertions++; return e; }
        throw new Exception("Expected " + typeof(T));
    }
    private static void Case(string mode, string name, Action action)
    {
        try { action(); passed++; Console.WriteLine("PASS zero-hierarchy/" + mode + "/" + name); }
        catch (Exception e) { failures.Add(mode + "/" + name + ": " + e); Console.WriteLine("FAIL zero-hierarchy/" + mode + "/" + name); }
    }
    private static void Value(Packet? p)
    {
        Check(p is not null && p.Alpha == 4 && p.Middle == 5 && p.Zeta == 9 && p.First == 1 && p.Second == 2);
        Check(p!.Trace.SequenceEqual(new[] { "base", "middle", "root", "Alpha", "Middle", "Zeta", "before:4,5,9", "Second", "First", "after" }));
    }
    public static int Main(string[] args)
    {
        if (args.Length != 5 || args[0] is not ("jit" or "fulltrim" or "aot")) throw new ArgumentException("jit|fulltrim|aot inputCore sha256 commit report");
        string version = typeof(S).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        if (Environment.Version.ToString() != "10.0.8" ||
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(args[1]))) != args[2] ||
            !version.EndsWith("+" + args[3], StringComparison.Ordinal)) throw new Exception("Input/runtime mismatch");
        if (args[0] == "aot" && (RuntimeFeature.IsDynamicCodeSupported || RuntimeFeature.IsDynamicCodeCompiled)) throw new Exception("Not native AOT");
        Run("default", DefaultContext.Default, DefaultContext.Default.Packet, DefaultContext.Default.BaseOnly, DefaultContext.Default.DerivedOnly, DefaultContext.Default.ThrowRoot);
        Run("metadata", MetadataContext.Default, MetadataContext.Default.Packet, MetadataContext.Default.BaseOnly, MetadataContext.Default.DerivedOnly, MetadataContext.Default.ThrowRoot);
        using var file = File.Create(args[4]);
        using var json = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true });
        json.WriteStartObject();
        json.WriteString("verdict", failures.Count == 0 ? "PASS" : "FAIL"); json.WriteString("profile", args[0]);
        json.WriteString("runtime", Environment.Version.ToString()); json.WriteString("inputCoreSha256", args[2]);
        json.WriteString("linkedCoreInformationalVersion", version);
        json.WriteBoolean("dynamicCodeSupported", RuntimeFeature.IsDynamicCodeSupported); json.WriteBoolean("dynamicCodeCompiled", RuntimeFeature.IsDynamicCodeCompiled);
        json.WriteNumber("passedCases", passed); json.WriteNumber("failedCases", failures.Count); json.WriteNumber("completedAssertions", assertions);
        json.WriteStartArray("failures"); foreach (string failure in failures) json.WriteStringValue(failure); json.WriteEndArray(); json.WriteEndObject(); json.Flush();
        Console.WriteLine($"zero-hierarchy: passed={passed}; failed={failures.Count}");
        return failures.Count == 0 ? 0 : 1;
    }
    private static void Run(string mode, XmlSerializerContext context, XmlTypeInfo<Packet> info,
        XmlTypeInfo<BaseOnly> baseInfo, XmlTypeInfo<DerivedOnly> derivedInfo, XmlTypeInfo<ThrowRoot> throwInfo)
    {
        Case(mode, "metadata", () => {
            int before = Packet.Created;
            Check(ReferenceEquals(info, context.GetTypeInfo(typeof(Packet))));
            Check(info.CreateObject is null && info.CreateObjectWithArgs is not null);
            Check(info.ConstructorParameters.Select(p => p.Name).SequenceEqual(new[] { "a", "m", "z" }));
            Check(info.ConstructorParameters.All(p => p.Set is null && info.Properties.Any(q => ReferenceEquals(p, q))));
            Check(info.RequiredConstructorParameters.Count == 0 && Packet.Created == before);
        });
        Case(mode, "read-first", () => {
            int before = Packet.Created; Value(S.Deserialize<Packet>(Wire, context.Options, info));
            Value(S.Deserialize<Packet>(Wire, context)); Check(Packet.Created == before + 2);
        });
        Case(mode, "defaults", () => {
            var p = S.Deserialize<Packet>("<packet/>", new XmlSerializerOptions { RespectRequiredConstructorParameters = true }, info)!;
            Check(p.Alpha == 0 && p.Middle == 0 && p.Zeta == 0 && p.First == 71 && p.Second == 82);
            Check(p.Trace.SequenceEqual(new[] { "base", "middle", "root", "Alpha", "Middle", "Zeta", "before:0,0,0", "after" }));
        });
        Case(mode, "transports", () => {
            Value(S.Deserialize<Packet>(Wire.AsSpan(), context.Options, info));
            byte[] bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<Packet>(bytes.AsSpan(), context.Options, info));
            using var input = new MemoryStream(bytes); Value(S.Deserialize<Packet>(input, context.Options, info)); Check(input.CanRead);
        });
        Case(mode, "independent-output", () => {
            var p = S.Deserialize<Packet>(Wire, context.Options, info)!;
            foreach (string xml in new[] { S.Serialize(p, context.Options, info), Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(p, context.Options, info)) }) {
                var e = XElement.Parse(xml);
                Check(e.Name == XName.Get("packet"));
                Check(e.Elements().Select(x => x.Name.LocalName).SequenceEqual(new[] { "z", "m", "a", "first", "second" }));
                Check(e.Elements().Select(x => x.Value).SequenceEqual(new[] { "9", "5", "4", "1", "2" }));
            }
        });
        Case(mode, "base-derived-only", () => {
            Check(ReferenceEquals(baseInfo, context.GetTypeInfo(typeof(BaseOnly))) && ReferenceEquals(derivedInfo, context.GetTypeInfo(typeof(DerivedOnly))));
            Check(S.Deserialize<BaseOnly>("<BaseOnly><Value>7</Value></BaseOnly>", context.Options, baseInfo)!.Value == 7);
            Check(S.Deserialize<BaseOnly>("<BaseOnly/>", context.Options, baseInfo)!.Value == 0);
            Check(S.Deserialize<DerivedOnly>("<DerivedOnly><Text>x&amp;y</Text></DerivedOnly>", context.Options, derivedInfo)!.Text == "x&y");
            var p = S.Deserialize<DerivedOnly>("<DerivedOnly/>", context.Options, derivedInfo)!; Check(p.Text is null && p.Ordinary == 99);
        });
        Case(mode, "precreation-faults", () => {
            int before = Packet.Created;
            Throws<FormatException>(() => S.Deserialize<Packet>("<packet><a>bad</a></packet>", context.Options, info));
            foreach (string xml in new[] { "<packet><a>1</a><a>2</a></packet>", "<packet><a>1", "<!DOCTYPE packet [<!ENTITY x 'x'>]><packet/>" })
                Throws<XmlProcessingException>(() => S.Deserialize<Packet>(xml, context.Options, info));
            Check(Packet.Created == before);
            Check(S.Deserialize<Packet>("<packet xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>", context.Options, info) is null && Packet.Created == before);
        });
        Case(mode, "owned-faults", () => {
            int before = Packet.Created;
            Check(ReferenceEquals(Packet.Failure, Throws<ApplicationException>(() => S.Deserialize<Packet>("<packet><a>4</a><m>-1</m><z>9</z><first>1</first></packet>", context.Options, info))));
            Check(Packet.Created == before + 1 && Packet.Last!.Trace.SequenceEqual(new[] { "base", "middle", "root", "Alpha", "Middle" }));
            int bases = ThrowBase.Created;
            Check(ReferenceEquals(ThrowRoot.Failure, Throws<ApplicationException>(() => S.Deserialize<ThrowRoot>("<ThrowRoot/>", context.Options, throwInfo))));
            Check(ThrowBase.Created == bases + 1);
        });
    }
}

public abstract class PacketBase
{
    private int zeta = 93;
    [XmlIgnore] public List<string> Trace { get; } = [];
    protected PacketBase(int ignored) { Trace.Add("base"); }
    [XmlElement("z"), XmlPropertyOrder(0)] public int Zeta { get => zeta; init { Trace.Add("Zeta"); zeta = value; } }
}
public class PacketMiddle : PacketBase
{
    private int middle = 52;
    protected PacketMiddle() : base(17) { Trace.Add("middle"); }
    [XmlElement("m"), XmlPropertyOrder(1)] public int Middle { get => middle; init { Trace.Add("Middle"); if (value == -1) throw Packet.Failure; middle = value; } }
}
[XmlRoot("packet")]
public sealed class Packet : PacketMiddle, IXmlOnDeserializing, IXmlOnDeserialized
{
    public static int Created; public static Packet? Last; public static readonly ApplicationException Failure = new("owned middle init");
    private int alpha = 41, first = 11, second = 22;
    public Packet() { Created++; Last = this; Trace.Add("root"); }
    [XmlElement("a"), XmlPropertyOrder(2)] public int Alpha { get => alpha; init { Trace.Add("Alpha"); alpha = value; } }
    [XmlElement("first"), XmlPropertyOrder(3)] public int First { get => first; set { Trace.Add("First"); first = value; } }
    [XmlElement("second"), XmlPropertyOrder(4)] public int Second { get => second; set { Trace.Add("Second"); second = value; } }
    public void OnDeserializing() { Trace.Add($"before:{Alpha},{Middle},{Zeta}"); first = 71; second = 82; }
    public void OnDeserialized() => Trace.Add("after");
}
public abstract class InitBase { public int Value { get; init; } = 31; }
public sealed class BaseOnly : InitBase;
public abstract class OrdinaryBase { public int Ordinary { get; set; } = 99; }
public sealed class DerivedOnly : OrdinaryBase { public string? Text { get; init; } = "seed"; }
public abstract class ThrowBase { public static int Created; protected ThrowBase() { Created++; } public int Value { get; init; } = 9; }
public sealed class ThrowRoot : ThrowBase { public static readonly ApplicationException Failure = new("owned root ctor"); public ThrowRoot() { throw Failure; } }

[XmlSerializable(typeof(Packet)), XmlSerializable(typeof(BaseOnly)), XmlSerializable(typeof(DerivedOnly)), XmlSerializable(typeof(ThrowRoot))]
public partial class DefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(Packet)), XmlSerializable(typeof(BaseOnly)), XmlSerializable(typeof(DerivedOnly)), XmlSerializable(typeof(ThrowRoot))]
public partial class MetadataContext : XmlSerializerContext;
