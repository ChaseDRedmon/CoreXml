using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using S = System.Text.Xml.XmlSerializer;

internal static class Program
{
    const string Switch = "System.Text.Xml.Serialization.EnableReflectionContractDiscovery";
    const string Wire = "<Graph><Child><Number>7</Number></Child><Kind>Ready</Kind><Items><Item><Number>8</Number></Item></Items><Map><Entry key=\"k\"><Value><Number>9</Number></Value></Entry></Map><Array><Item><Number>10</Number></Item></Array></Graph>";
    static int count;
    static void Check(bool condition) { if (!condition) throw new Exception("Oracle failed before marker " + count); }
    static void Mark(string name) => Console.WriteLine($"PASS {++count:D2} {name}");
    static void Reject<T>(Action action) where T : Exception
    { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
    static MemoryStream Input(string xml) => new(Encoding.UTF8.GetBytes(xml));
    public static async Task<int> Main(string[] args)
    {
        Check(args.Length == 1 && args[0] is "jit" or "fulltrim" or "aot");
        Check(Environment.Version.ToString() == "10.0.8");
        Check(RuntimeFeature.IsDynamicCodeSupported == (args[0] != "aot"));
        Check(RuntimeFeature.IsDynamicCodeCompiled == (args[0] != "aot"));
        bool present = AppContext.TryGetSwitch(Switch, out bool configured);
        bool enabled = !present || configured;
        Console.WriteLine($"RUNTIME {Environment.Version} mode={args[0]} switch={(present ? configured.ToString().ToLowerInvariant() : "absent")} dynamic={RuntimeFeature.IsDynamicCodeSupported} compiled={RuntimeFeature.IsDynamicCodeCompiled}");
        Mark("runtime-policy-input");
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { new DefaultContext(), new MetadataContext() })
        {
            string prefix = context is DefaultContext ? "default/" : "metadata/";
            var graph = S.Deserialize<Graph>(Wire, context)!;
            Check(graph.Child.Number == 7 && graph.Kind == Kind.Ready && graph.Items.Count == 1 && graph.Items[0].Number == 8 && graph.Map.Count == 1 && graph.Map["k"].Number == 9 && graph.Array.Length == 1 && graph.Array[0].Number == 10);
            Check(S.Serialize(graph, context) == Wire);
            Mark(prefix + "nested-enum-list-dictionary-array");
            var info = (XmlTypeInfo<Graph>)context.GetTypeInfo(typeof(Graph))!;
            var explicitOptions = new XmlSerializerOptions { TypeInfoResolver = context };
            Check(S.Serialize(graph, explicitOptions, info) == Wire);
            Check(S.Deserialize(Wire, explicitOptions, info)!.Child.Number == 7);
            Mark(prefix + "explicit-positive");
            var missing = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
            Reject<NotSupportedException>(() => S.Deserialize<Missing>("<Missing />", missing));
            Check(missing.IsReadOnly && context.GetTypeInfo(typeof(Missing)) is null);
            Reject<NotSupportedException>(() => S.Deserialize<Missing>("<Missing />", context));
            using var probeStream = new ProbeStream();
            Effects.Count = 0;
            Reject<NotSupportedException>(() => S.Deserialize<Missing>("<Missing />", missing));
            Check(Effects.Count == 0);
            var missingValue = new Missing();
            Effects.Count = 0;
            Reject<NotSupportedException>(() => S.Serialize(missingValue, missing));
            await RejectAsync<NotSupportedException>(() => S.DeserializeAsync<Graph>(probeStream, context.Options).AsTask());
            Reject<NotSupportedException>(() => S.DeserializeAsyncEnumerable<Graph>(probeStream, context.Options));
            await RejectAsync<NotSupportedException>(() => S.SerializeAsync(probeStream, graph, context.Options));
            await RejectAsync<NotSupportedException>(() => S.SerializeAsync(probeStream, graph, context.Options, info));
            await RejectAsync<NotSupportedException>(() => S.SerializeAsync(probeStream, missingValue, missing));
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            await RejectAsync<OperationCanceledException>(() => S.DeserializeAsync<int>(probeStream, context.Options, canceled.Token).AsTask());
            Reject<OperationCanceledException>(() => S.DeserializeAsyncEnumerable<int>(probeStream, context.Options, canceled.Token));
            await RejectAsync<OperationCanceledException>(() => S.SerializeAsync(probeStream, new Flat(), context.Options, canceled.Token));
            await RejectAsync<OperationCanceledException>(() => S.SerializeAsync(probeStream, new Flat(), context.Options,
                (XmlTypeInfo<Flat>)context.GetTypeInfo(typeof(Flat))!, canceled.Token));
            Check(Effects.Count == 0 && probeStream.Calls == 0 && !probeStream.Disposed);
            Mark(prefix + "missing-no-fallback");
            using var scalar = Input("<Int32>42</Int32>");
            Check(await S.DeserializeAsync<int>(scalar, context.Options) == 42 && scalar.CanRead);
            Mark(prefix + "async-scalar-read");
            using var sequence = Input("<List><Item>2</Item><Item>3</Item></List>");
            var items = new List<int>();
            var enumerable = S.DeserializeAsyncEnumerable<int>(sequence, context.Options);
            await foreach (int item in enumerable) items.Add(item);
            Check(items.SequenceEqual(new[] { 2, 3 }) && sequence.CanRead);
            Reject<InvalidOperationException>(() => enumerable.GetAsyncEnumerator());
            Mark(prefix + "async-enumeration");
            using var output = new MemoryStream();
            await S.SerializeAsync(output, new Flat { Number = 12 }, context.Options, (XmlTypeInfo<Flat>)context.GetTypeInfo(typeof(Flat))!);
            Check(output.CanWrite && Encoding.UTF8.GetString(output.ToArray()) == "<Flat><Number>12</Number></Flat>");
            Mark(prefix + "async-write");
            Check(context.Options.IsReadOnly && ReferenceEquals(context.Options.TypeInfoResolver, context));
            Reject<InvalidOperationException>(() => context.Options.TypeInfoResolver = null);
            var copy = new XmlSerializerOptions(context.Options);
            Check(!copy.IsReadOnly && ReferenceEquals(copy.TypeInfoResolver, context));
            Check(S.Serialize(new Flat { Number = 12 }, copy) == "<Flat><Number>12</Number></Flat>" && copy.IsReadOnly);
            Check(ReferenceEquals(context.Options.TypeInfoResolver, context));
            var owned = new XmlSerializerOptions();
            XmlSerializerContext bound = context is DefaultContext ? new DefaultContext(owned) : new MetadataContext(owned);
            Check(ReferenceEquals(bound.Options, owned) && owned.IsReadOnly && ReferenceEquals(owned.TypeInfoResolver, bound));
            Reject<InvalidOperationException>(() => new DefaultContext(owned));
            var preconfigured = new XmlSerializerOptions { TypeInfoResolver = context };
            Reject<InvalidOperationException>(() => new DefaultContext(preconfigured));
            Check(!preconfigured.IsReadOnly && ReferenceEquals(preconfigured.TypeInfoResolver, context));
            Mark(prefix + "options-ownership");
        }
        bool positive = args[0] == "jit";
        Type probe = positive ? typeof(Flat) : typeof(object);
        // First discovery is the latch point; argv never configures policy.
        Discovery(enabled, positive, () => new XmlSerializerOptions().GetTypeInfo(probe));
        if (enabled && positive)
        {
            Check(S.Serialize(new Flat { Number = 12 }, new XmlSerializerOptions()) == "<Flat><Number>12</Number></Flat>");
            Check(S.Deserialize<Flat>("<Flat><Number>12</Number></Flat>", new XmlSerializerOptions())!.Number == 12);
        }
        else if (!enabled)
        {
            Reject<InvalidOperationException>(() => S.Serialize(new Flat { Number = 12 }, new XmlSerializerOptions()));
            Reject<InvalidOperationException>(() => S.Deserialize<Flat>("<Flat><Number>12</Number></Flat>", new XmlSerializerOptions()));
        }
        Mark("implicit-discovery");
        Discovery(enabled, positive, () => new ReflectionXmlTypeInfoResolver().GetTypeInfo(probe));
        Mark("direct-reflection");
        IXmlTypeInfoResolver reflection = ReflectionXmlTypeInfoResolver.Instance;
        Discovery(enabled, positive, () => reflection.GetTypeInfo(probe));
        Mark("interface-reflection");
        var composed = XmlTypeInfoResolver.Combine(XmlTypeInfoResolver.Combine(), reflection).WithAddedModifier(static info => info);
        Discovery(enabled, positive, () => composed.GetTypeInfo(probe));
        Mark("composed-reflection");
        var frozen = new XmlSerializerOptions();
        frozen.MakeReadOnly();
        Check(frozen.IsReadOnly && frozen.TypeInfoResolver is null);
        Reject<InvalidOperationException>(() => frozen.MakeReadOnly(true));
        var populate = new XmlSerializerOptions();
        if (enabled) { populate.MakeReadOnly(true); Check(populate.IsReadOnly && populate.TypeInfoResolver is ReflectionXmlTypeInfoResolver); }
        else { Reject<InvalidOperationException>(() => populate.MakeReadOnly(true)); Check(!populate.IsReadOnly && populate.TypeInfoResolver is null); }
        var supplied = new XmlSerializerOptions { TypeInfoResolver = new DefaultContext() };
        supplied.MakeReadOnly(true);
        Check(supplied.IsReadOnly && supplied.TypeInfoResolver is DefaultContext);
        Mark("freeze-populate-controls");
        AppContext.SetSwitch(Switch, !enabled);
        Discovery(enabled, positive, () => new ReflectionXmlTypeInfoResolver().GetTypeInfo(probe));
        Discovery(enabled, positive, () => new XmlSerializerOptions().GetTypeInfo(probe));
        Mark("latched-policy");
        Check(count == 21);
        Console.WriteLine("P2STREAMING PASS markers=21");
        return 0;
    }
    static async Task RejectAsync<T>(Func<Task> action) where T : Exception
    { try { await action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
    static void Discovery(bool enabled, bool positive, Func<XmlTypeInfo?> action)
    {
        if (enabled && !positive) Reject<NotSupportedException>(() => action());
        else if (enabled) { var info = action(); Check(info is not null && info.Type == typeof(Flat) && info.Properties.Count == 1 && info.Properties[0].Name == "Number"); }
        else Reject<InvalidOperationException>(() => action());
    }
}
public sealed class Graph
{
    public Graph() { Effects.Count++; }
    private Child child = new();
    [XmlPropertyOrder(0)] public Child Child { get { Effects.Count++; return child; } set { Effects.Count++; child = value; } }
    [XmlPropertyOrder(1)] public Kind Kind { get; set; }
    [XmlPropertyOrder(2)] public List<Child> Items { get; set; } = [];
    [XmlPropertyOrder(3)] public Dictionary<string, Child> Map { get; set; } = [];
    [XmlPropertyOrder(4)] public Child[] Array { get; set; } = [];
}
public sealed class Child { public int Number { get; set; } }
public enum Kind { None, Ready }
public sealed class Flat
{
    private int number;
    public int Number { get { Effects.Count++; return number; } set { Effects.Count++; number = value; } }
}
public sealed class Missing
{
    public Missing() { Effects.Count++; }
    public int Number { get { Effects.Count++; return 0; } set { Effects.Count++; } }
}
internal static class Effects { public static int Count; }
internal sealed class ProbeStream : Stream
{
    public int Calls;
    public bool Disposed;
    private Exception Touch() { Calls++; return new Exception("Unexpected stream effect"); }
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw Touch();
    public override long Position { get => throw Touch(); set => throw Touch(); }
    public override void Flush() => throw Touch();
    public override Task FlushAsync(CancellationToken token) => throw Touch();
    public override int Read(byte[] b, int o, int c) => throw Touch();
    public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken t) => throw Touch();
    public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken t = default) => throw Touch();
    public override void Write(byte[] b, int o, int c) => throw Touch();
    public override Task WriteAsync(byte[] b, int o, int c, CancellationToken t) => throw Touch();
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken t = default) => throw Touch();
    public override long Seek(long o, SeekOrigin origin) => throw Touch();
    public override void SetLength(long v) => throw Touch();
    protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
}
[XmlSerializable(typeof(Graph)), XmlSerializable(typeof(Flat))]
public partial class DefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(Graph)), XmlSerializable(typeof(Flat))]
public partial class MetadataContext : XmlSerializerContext;
