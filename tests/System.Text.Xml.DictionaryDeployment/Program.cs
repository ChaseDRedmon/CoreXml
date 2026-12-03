using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using S = System.Text.Xml.XmlSerializer;

internal static class Program
{
    private static int assertions;
    private static void Check(bool value, string name) { assertions++; if (!value) throw new InvalidOperationException("check " + assertions + ": " + name); }
    private sealed record Outcome(string Context, string Family, string Shape, bool Passed, int Checks, string? Error);
    private sealed record Case(Graph Value, object Source, Type Declared, string Property, string Namespace, string Payload, List<(Counter Counter, int Count)> Counts);

    public static int Main(string[] args)
    {
        if (args.Length != 5) throw new ArgumentException("PROFILE INPUT_CORE CORE_SHA COMMIT NEW_REPORT");
        string profile = args[0]; var outcomes = new List<Outcome>(); string? setupError = null;
        string version = typeof(S).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "missing";
        try
        {
            Check(profile is "jit" or "fulltrim" or "aot", "profile");
            Check(Environment.Version.ToString() == "10.0.8", "runtime");
            Check(RuntimeFeature.IsDynamicCodeSupported == (profile != "aot") && RuntimeFeature.IsDynamicCodeCompiled == (profile != "aot"), "dynamic-code mode");
            Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(args[1]))).Equals(args[2], StringComparison.OrdinalIgnoreCase), "selected input Core SHA");
            Check(version.EndsWith("+" + args[3], StringComparison.Ordinal), "linked Core informational commit");
            foreach (string mode in new[] { "default", "metadata" })
            foreach (string family in new[] { "mutable", "readonly", "immutable" })
            foreach (string shape in new[] { "int", "text", "nullable", "leaf", "nested" })
            {
                assertions = 0;
                try
                {
                    Run(mode == "default" ? DefaultContext.Default : MetadataContext.Default, family, shape);
                    outcomes.Add(new(mode, family, shape, true, assertions, null));
                }
                catch (Exception error) { outcomes.Add(new(mode, family, shape, false, assertions, error.ToString())); }
            }
        }
        catch (Exception error) { setupError = error.ToString(); }
        bool passed = setupError is null && outcomes.Count == 30 && outcomes.All(o => o.Passed);
        using (var stream = new FileStream(args[4], FileMode.CreateNew, FileAccess.Write))
        using (var report = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            report.WriteStartObject(); report.WriteString("verdict", passed ? "PASS" : "FAIL"); report.WriteString("profile", profile); report.WriteString("runtime", Environment.Version.ToString());
            report.WriteBoolean("dynamicCodeSupported", RuntimeFeature.IsDynamicCodeSupported); report.WriteBoolean("dynamicCodeCompiled", RuntimeFeature.IsDynamicCodeCompiled);
            report.WriteString("inputCoreSha256", args[2]); report.WriteString("linkedCoreInformationalVersion", version); report.WriteString("setupError", setupError);
            report.WriteNumber("passedCases", outcomes.Count(o => o.Passed)); report.WriteNumber("failedCases", outcomes.Count(o => !o.Passed));
            report.WriteNumber("completedAssertions", outcomes.Sum(o => o.Checks)); report.WriteStartArray("cases");
            foreach (var item in outcomes)
            {
                report.WriteStartObject(); report.WriteString("context", item.Context); report.WriteString("family", item.Family); report.WriteString("shape", item.Shape);
                report.WriteBoolean("passed", item.Passed); report.WriteNumber("checksCompleted", item.Checks); report.WriteString("error", item.Error); report.WriteEndObject();
            }
            report.WriteEndArray(); report.WriteString("limits", "Finite packaged graphs, warnings retained, no caller private-helper roots; not general AOT/reflection-disable or source-to-native authentication"); report.WriteEndObject();
        }
        Console.WriteLine((passed ? "PASS " : "FAIL ") + profile + ": " + outcomes.Count(o => o.Passed) + "/30 cases; " + outcomes.Sum(o => o.Checks) + " completed assertions");
        return passed ? 0 : 1;
    }

    private static void Run(XmlSerializerContext context, string family, string shape)
    {
        Case test = Create(family, shape);
        Check(test.Source is not IDictionary, "generic-only source"); Check(context.GetTypeInfo(typeof(Graph)) is not null && context.GetTypeInfo(typeof(Leaf)) is not null, "generated graph and leaf metadata");
        Validate(S.Serialize(test.Value, context), test);
        Validate(Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(test.Value, context)), test);
        using (var stream = new MemoryStream()) { S.Serialize(stream, test.Value, context); Check(stream.CanWrite, "borrowed stream"); Validate(Encoding.UTF8.GetString(stream.ToArray()), test); }
        string root = family == "mutable" ? "IDictionary" : family == "readonly" ? "IReadOnlyDictionary" : "IImmutableDictionary";
        Element(XElement.Parse("<" + root + ">" + test.Payload + "</" + root + ">"), XElement.Parse(S.Serialize(test.Source, test.Declared, context)));
        foreach (var (counter, count) in test.Counts) Check((counter.Acquires, counter.Moves, counter.Currents, counter.Disposes) == (4, 4 * (count + 1), 4 * count, 4), "generic traversal counters");
        Check(context.Options.IsReadOnly, "frozen context options");
        IReadOnlyDictionary<string, int> native = new Dictionary<string, int> { ["b"] = 2, ["a"] = 1 };
        Element(XElement.Parse("<IReadOnlyDictionary><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></IReadOnlyDictionary>"), XElement.Parse(S.Serialize(native, context)));
        var opaque = new Opaque(); var options = new XmlSerializerOptions(); options.Converters.Add(opaque); var unused = new Source<int>([new("unused", 1)], new Counter());
        Check(XElement.Parse(S.Serialize<IReadOnlyDictionary<string, int>>(unused, options)).Value == "opaque" && unused.Counter.Acquires == 0 && opaque.Writes == 1, "opaque root bypass");
    }

    private static Case Create(string family, string shape)
    {
        var graph = new Graph(); var counts = new List<(Counter, int)>();
        Case Select<T>(Source<T> source, string property, string payload)
        {
            counts.Add((source.Counter, source.Pairs.Length));
            Type declared = family == "mutable" ? typeof(IDictionary<string, T>) : family == "readonly" ? typeof(IReadOnlyDictionary<string, T>) : typeof(IImmutableDictionary<string, T>);
            string prefix = family == "mutable" ? "Mutable" : family == "readonly" ? "Readonly" : "Immutable";
            return new(graph, source, declared, prefix + property, family == "readonly" && shape == "int" ? "urn:map" : "", payload, counts);
        }
        switch (shape)
        {
            case "int":
                var numbers = new Source<int>([new("b", 2), new("a", 1)], new Counter());
                if (family == "mutable") graph.MutableNumbers = numbers; else if (family == "readonly") graph.ReadonlyNumbers = numbers; else graph.ImmutableNumbers = numbers;
                return Select(numbers, "Numbers", "<Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry>");
            case "text":
                var text = new Source<string?>([new("a&é", "v<&"), new("nil", null), new("empty", "")], new Counter());
                if (family == "mutable") graph.MutableText = text; else if (family == "readonly") graph.ReadonlyText = text; else graph.ImmutableText = text;
                return Select(text, "Text", "<Entry key='a&amp;é'><Value>v&lt;&amp;</Value></Entry><Entry key='nil'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry><Entry key='empty'><Value/></Entry>");
            case "nullable":
                var nullable = new Source<int?>([new("some", 4), new("nil", null)], new Counter());
                if (family == "mutable") graph.MutableNullable = nullable; else if (family == "readonly") graph.ReadonlyNullable = nullable; else graph.ImmutableNullable = nullable;
                return Select(nullable, "Nullable", "<Entry key='some'><Value>4</Value></Entry><Entry key='nil'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry>");
            case "leaf":
                var leaf = new Source<Leaf>([new("leaf", new() { N = 7 })], new Counter());
                if (family == "mutable") graph.MutableLeaves = leaf; else if (family == "readonly") graph.ReadonlyLeaves = leaf; else graph.ImmutableLeaves = leaf;
                return Select(leaf, "Leaves", "<Entry key='leaf'><Value><N>7</N></Value></Entry>");
            case "nested":
                var inner = new Source<int>([new("inner", 8)], new Counter()); counts.Add((inner.Counter, 1));
                var nested = new Source<IReadOnlyDictionary<string, int>>([new("outer", inner)], new Counter());
                if (family == "mutable") graph.MutableNested = nested; else if (family == "readonly") graph.ReadonlyNested = nested; else graph.ImmutableNested = nested;
                return Select(nested, "Nested", "<Entry key='outer'><Value><Entry key='inner'><Value>8</Value></Entry></Value></Entry>");
            default: throw new ArgumentException("shape");
        }
    }
    private static void Validate(string xml, Case test)
    {
        var root = XElement.Parse(xml); Check(root.Name == XName.Get("packet") && root.Elements().Count() == 15, "host and property count");
        var active = root.Elements().Single(e => e.Name == XName.Get(test.Property, test.Namespace));
        var expected = new XElement(XName.Get(test.Property, test.Namespace), XElement.Parse("<x>" + test.Payload + "</x>").Elements()); Element(expected, active);
        foreach (var other in root.Elements().Where(e => !ReferenceEquals(e, active))) Check((string?)other.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")) == "true" && !other.Elements().Any(), "inactive property nil");
    }
    private static void Element(XElement expected, XElement actual)
    {
        Check(expected.Name == actual.Name, "expanded element name");
        Check(expected.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).SequenceEqual(actual.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal)), "attributes");
        var children = expected.Elements().ToArray(); var other = actual.Elements().ToArray(); Check(children.Length == other.Length, "child count");
        if (children.Length == 0) Check(expected.Value == actual.Value, "logical value");
        for (int i = 0; i < children.Length; i++) Element(children[i], other[i]);
    }
    private sealed class Opaque : XmlConverter<IReadOnlyDictionary<string, int>>
    {
        internal int Writes;
        public override IReadOnlyDictionary<string, int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, IReadOnlyDictionary<string, int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

public sealed class Counter { public int Acquires, Moves, Currents, Disposes; }
public sealed class Source<T>(KeyValuePair<string, T>[] pairs, Counter counter) : IDictionary<string, T>, IReadOnlyDictionary<string, T>, IImmutableDictionary<string, T>
{
    public KeyValuePair<string, T>[] Pairs { get; } = pairs; public Counter Counter { get; } = counter;
    public IEnumerator<KeyValuePair<string, T>> GetEnumerator() { Counter.Acquires++; return new Cursor(this); }
    IEnumerator IEnumerable.GetEnumerator() => throw new InvalidOperationException("wrong nongeneric enumeration");
    private sealed class Cursor(Source<T> owner) : IEnumerator<KeyValuePair<string, T>>
    {
        private int index = -1;
        public bool MoveNext() { owner.Counter.Moves++; return ++index < owner.Pairs.Length; }
        public KeyValuePair<string, T> Current { get { owner.Counter.Currents++; return owner.Pairs[index]; } }
        object IEnumerator.Current => throw new InvalidOperationException("wrong boxed Current");
        public void Dispose() => owner.Counter.Disposes++; public void Reset() => throw new NotSupportedException();
    }
    public T this[string key] { get => throw new NotSupportedException(); set => throw new NotSupportedException(); } public int Count => throw new NotSupportedException(); public bool IsReadOnly => throw new NotSupportedException();
    public IEnumerable<string> Keys => throw new NotSupportedException(); public IEnumerable<T> Values => throw new NotSupportedException();
    ICollection<string> IDictionary<string, T>.Keys => throw new NotSupportedException(); ICollection<T> IDictionary<string, T>.Values => throw new NotSupportedException();
    void IDictionary<string, T>.Add(string key, T value) => throw new NotSupportedException(); public void Add(KeyValuePair<string, T> pair) => throw new NotSupportedException(); public void Clear() => throw new NotSupportedException(); public bool Remove(string key) => throw new NotSupportedException();
    public bool ContainsKey(string key) => throw new NotSupportedException(); public bool TryGetValue(string key, out T value) => throw new NotSupportedException(); public bool Remove(KeyValuePair<string, T> pair) => throw new NotSupportedException(); public bool Contains(KeyValuePair<string, T> pair) => throw new NotSupportedException(); public void CopyTo(KeyValuePair<string, T>[] array, int index) => throw new NotSupportedException();
    IImmutableDictionary<string, T> IImmutableDictionary<string, T>.Clear() => throw new NotSupportedException(); IImmutableDictionary<string, T> IImmutableDictionary<string, T>.Remove(string key) => throw new NotSupportedException();
    public IImmutableDictionary<string, T> Add(string key, T value) => throw new NotSupportedException(); public IImmutableDictionary<string, T> AddRange(IEnumerable<KeyValuePair<string, T>> pairs) => throw new NotSupportedException(); public IImmutableDictionary<string, T> SetItem(string key, T value) => throw new NotSupportedException(); public IImmutableDictionary<string, T> SetItems(IEnumerable<KeyValuePair<string, T>> pairs) => throw new NotSupportedException(); public IImmutableDictionary<string, T> RemoveRange(IEnumerable<string> keys) => throw new NotSupportedException(); public bool TryGetKey(string key, out string actualKey) => throw new NotSupportedException();
}
public sealed class Leaf { public int N { get; set; } }
[XmlRoot("packet")]
public sealed class Graph
{
    public IDictionary<string, int>? MutableNumbers { get; set; }
    public IDictionary<string, string?>? MutableText { get; set; }
    public IDictionary<string, int?>? MutableNullable { get; set; }
    public IDictionary<string, Leaf>? MutableLeaves { get; set; }
    public IDictionary<string, IReadOnlyDictionary<string, int>>? MutableNested { get; set; }
    [XmlElement("ReadonlyNumbers", Namespace = "urn:map")] public IReadOnlyDictionary<string, int>? ReadonlyNumbers { get; set; }
    public IReadOnlyDictionary<string, string?>? ReadonlyText { get; set; }
    public IReadOnlyDictionary<string, int?>? ReadonlyNullable { get; set; }
    public IReadOnlyDictionary<string, Leaf>? ReadonlyLeaves { get; set; }
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>>? ReadonlyNested { get; set; }
    public IImmutableDictionary<string, int>? ImmutableNumbers { get; set; }
    public IImmutableDictionary<string, string?>? ImmutableText { get; set; }
    public IImmutableDictionary<string, int?>? ImmutableNullable { get; set; }
    public IImmutableDictionary<string, Leaf>? ImmutableLeaves { get; set; }
    public IImmutableDictionary<string, IReadOnlyDictionary<string, int>>? ImmutableNested { get; set; }
}
[XmlSerializable(typeof(Graph))]
public partial class DefaultContext : XmlSerializerContext { }
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(Graph))]
public partial class MetadataContext : XmlSerializerContext { }
