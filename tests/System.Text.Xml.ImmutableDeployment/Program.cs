using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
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
    private static int checks;
    private static readonly string[] Families = ["List", "Queue", "Stack", "Set", "Map"];
    private static readonly string[] Shapes = ["Numbers", "Text", "Nullable", "Leaves", "Nested"];
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static void Check(bool value, string name) { checks++; if (!value) throw new InvalidOperationException("check " + checks + ": " + name); }
    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); } catch (T error) when (typeof(T) != typeof(XmlProcessingException) || error.GetType() == typeof(XmlProcessingException)) { checks++; return error; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
    private sealed record Spec(int Family, int Shape, Type Declared, string Payload, string[] Expected)
    {
        internal string Property => Families[Family] + Shapes[Shape];
        internal string Namespace => Family == 0 && Shape == 0 ? "urn:collection" : "";
        internal string Root => "IImmutable" + (Family == 4 ? "Dictionary" : Families[Family]);
        internal XName Name => XName.Get(Property, Namespace);
    }
    private sealed record Outcome(string Context, string Family, string Shape, bool Passed, int Checks, string? Error);

    public static int Main(string[] args)
    {
        if (args.Length != 5) throw new ArgumentException("PROFILE INPUT_CORE CORE_SHA PACKAGE_COMMIT NEW_REPORT");
        string profile = args[0]; var outcomes = new List<Outcome>(); string? setupError = null;
        string version = typeof(S).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "missing";
        try
        {
            Check(profile is "jit" or "fulltrim" or "aot", "profile"); Check(Environment.Version.ToString() == "10.0.8", "runtime");
            Check(RuntimeFeature.IsDynamicCodeSupported == (profile != "aot") && RuntimeFeature.IsDynamicCodeCompiled == (profile != "aot"), "dynamic code mode");
            Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(args[1]))).Equals(args[2], StringComparison.OrdinalIgnoreCase), "input package Core SHA");
            Check(version.EndsWith("+" + args[3], StringComparison.Ordinal), "linked Core informational commit");
            foreach (bool metadata in new[] { false, true })
            for (int family = 0; family < 5; family++)
            for (int shape = 0; shape < 5; shape++)
            {
                checks = 0;
                try { Run(metadata, Create(family, shape)); outcomes.Add(new(metadata ? "metadata" : "default", Families[family], Shapes[shape], true, checks, null)); }
                catch (Exception error) { outcomes.Add(new(metadata ? "metadata" : "default", Families[family], Shapes[shape], false, checks, error.ToString())); }
            }
        }
        catch (Exception error) { setupError = error.ToString(); }
        bool passed = setupError is null && outcomes.Count == 50 && outcomes.All(o => o.Passed);
        using (var stream = new FileStream(args[4], FileMode.CreateNew, FileAccess.Write))
        using (var report = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            report.WriteStartObject(); report.WriteString("verdict", passed ? "PASS" : "FAIL"); report.WriteString("profile", profile); report.WriteString("runtime", Environment.Version.ToString());
            report.WriteBoolean("dynamicCodeSupported", RuntimeFeature.IsDynamicCodeSupported); report.WriteBoolean("dynamicCodeCompiled", RuntimeFeature.IsDynamicCodeCompiled);
            report.WriteString("inputCoreSha256", args[2]); report.WriteString("linkedCoreInformationalVersion", version); report.WriteString("setupError", setupError);
            report.WriteNumber("passedCases", outcomes.Count(o => o.Passed)); report.WriteNumber("failedCases", outcomes.Count(o => !o.Passed)); report.WriteNumber("completedAssertions", outcomes.Sum(o => o.Checks));
            report.WriteStartArray("cases");
            foreach (var item in outcomes) { report.WriteStartObject(); report.WriteString("context", item.Context); report.WriteString("family", item.Family); report.WriteString("shape", item.Shape); report.WriteBoolean("passed", item.Passed); report.WriteNumber("checksCompleted", item.Checks); report.WriteString("error", item.Error); report.WriteEndObject(); }
            report.WriteEndArray(); report.WriteString("limits", "50 finite read-first cases, no caller immutable factory initializers/private-helper roots; generated dependency helpers remain inputs, not a preservation necessity/general AOT theorem"); report.WriteEndObject();
        }
        Console.WriteLine((passed ? "PASS " : "FAIL ") + profile + ": " + outcomes.Count(o => o.Passed) + "/50 cases; " + outcomes.Sum(o => o.Checks) + " completed assertions");
        return passed ? 0 : 1;
    }

    private static void Run(bool metadata, Spec spec)
    {
        XmlSerializerContext context = metadata ? MetadataContext.Default : DefaultContext.Default;
        string input = Host(spec, spec.Payload);
        // Read first: no immutable value construction, initializer or serialization prewarming.
        var first = S.Deserialize<Graph>(input, context)!;
        Validate(first, spec, spec.Expected); Wire(S.Serialize(first, context), spec, spec.Expected);
        var bytes = S.Deserialize<Graph>(Encoding.UTF8.GetBytes(input), context)!; Validate(bytes, spec, spec.Expected);
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(input))) { Validate(S.Deserialize<Graph>(stream, context)!, spec, spec.Expected); Check(stream.CanRead, "borrowed read stream"); }
        using (var sink = new MemoryStream()) { S.Serialize(sink, bytes, context); Wire(Encoding.UTF8.GetString(sink.ToArray()), spec, spec.Expected); Check(sink.CanWrite, "borrowed write stream"); }
        Wire(Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(first, context)), spec, spec.Expected);
        string[] second = spec.Family == 2 ? spec.Expected.Reverse().ToArray() : spec.Expected;
        Validate(S.Deserialize<Graph>(S.Serialize(first, context), context)!, spec, second);
        object root = S.Deserialize(Root(spec, spec.Payload), spec.Declared, context)!; Contents(root, spec, spec.Expected);
        var rootWire = XElement.Parse(S.Serialize(root, spec.Declared, context)); Check(rootWire.Name == XName.Get(spec.Root), "declared interface root name"); WireValues(rootWire, spec, spec.Expected);
        Check(Values(S.Deserialize<Graph>("<packet/>", context)!).All(v => v is null), "missing members start null without initializers");
        var nil = S.Deserialize<Graph>(Host(spec, "", true), context)!; Check(Values(nil).All(v => v is null), "nil member stays null");
        Check(S.Deserialize("<" + spec.Root + " xmlns:i='" + Xsi + "' i:nil='true'/>", spec.Declared, context) is null, "nil declared root");
        var empty = S.Deserialize<Graph>(Host(spec, ""), context)!; object a = Values(empty)[spec.Family * 5 + spec.Shape]!; Contents(a, spec, []);
        string full = "<packet><" + spec.Property + (spec.Namespace.Length == 0 ? "" : " xmlns='" + spec.Namespace + "'") + "></" + spec.Property + "></packet>";
        object b = Values(S.Deserialize<Graph>(full, context)!)[spec.Family * 5 + spec.Shape]!; Contents(b, spec, []); Check(ReferenceEquals(a, b), "native empty result may share identity");
        Throws<XmlProcessingException>(() => S.Deserialize<Graph>(input[..^9], context));
        Throws<XmlProcessingException>(() => S.Deserialize<Graph>("<!DOCTYPE packet [<!ENTITY e '1'>]>" + input, context));
        string wrong = spec.Family == 4 ? "<w:Entry xmlns:w='urn:wrong' key='a'><Value>1</Value></w:Entry>" : "<w:Item xmlns:w='urn:wrong'>1</w:Item>";
        Throws<XmlProcessingException>(() => S.Deserialize<Graph>(Host(spec, wrong), context));
        if (spec.Shape == 0)
        {
            var owned = new IOException("owned source read"); using var source = new FailedRead(owned);
            Check(ReferenceEquals(owned, Throws<IOException>(() => S.Deserialize<Graph>(source, context))), "exact source-owned failure"); Check(source.CanRead, "failed borrowed source open");
        }
        if (spec.Family == 4 && spec.Shape == 0)
        {
            var counter = new IntReader(); var options = new XmlSerializerOptions(); options.Converters.Add(counter); XmlSerializerContext custom = metadata ? new MetadataContext(options) : new DefaultContext(options);
            var duplicate = Throws<XmlProcessingException>(() => S.Deserialize<Graph>(Host(spec, "<Entry key='a'><Value>1</Value></Entry><Entry key='a'><Value>bad</Value></Entry>"), custom));
            Check(duplicate.Message.Contains("Duplicate dictionary key", StringComparison.Ordinal) && counter.Reads == 1, "duplicate before second Value conversion");
        }
        if (spec.Family == 0 && spec.Shape == 0)
        {
            var converter = new Opaque(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            Check(ReferenceEquals(converter.Primary, Throws<InvalidOperationException>(() => S.Deserialize<IImmutableList<int>>("<IImmutableList>opaque</IImmutableList>", options))), "declared converter exact owned failure"); Check(converter.Reads == 1, "declared converter once");
        }
        Check(context.Options.IsReadOnly && context.GetTypeInfo(typeof(Graph)) is not null && context.GetTypeInfo(typeof(Leaf)) is not null, "generated graph/leaf metadata and frozen options");
    }
    private static void Validate(Graph graph, Spec spec, string[] expected)
    {
        object?[] values = Values(graph); Check(values.Length == 25 && values.Where((_, i) => i != spec.Family * 5 + spec.Shape).All(v => v is null), "only literal-selected property active"); Contents(values[spec.Family * 5 + spec.Shape]!, spec, expected);
    }
    private static void Contents(object value, Spec spec, string[] expected)
    {
        string name = "System.Collections.Immutable.Immutable" + (spec.Family == 3 ? "HashSet" : spec.Family == 4 ? "Dictionary" : Families[spec.Family]) + (spec.Family == 4 ? "`2" : "`1");
        Check(value.GetType().IsGenericType && value.GetType().GetGenericTypeDefinition().FullName == name && value.GetType().Assembly == typeof(IImmutableList<>).Assembly, "genuine native concrete generic definition/assembly");
        var actual = new List<string>();
        if (spec.Family == 4) { foreach (DictionaryEntry pair in (IDictionary)value) actual.Add((string)pair.Key + "=" + Atom(pair.Value, spec.Shape)); }
        else { foreach (object? item in (IEnumerable)value) actual.Add(Atom(item, spec.Shape)); }
        Equal(actual, expected, spec);
        if (spec.Family == 3 && spec.Shape is 3 or 4 && expected.Length != 0)
        {
            object?[] duplicates = ((IEnumerable)value).Cast<object?>().Where(v => v is not null && Atom(v, spec.Shape) == (spec.Shape == 3 ? "L7" : "[8,9]")).ToArray();
            Check(duplicates.Length == 2 && !ReferenceEquals(duplicates[0], duplicates[1]), "set default reference equality not structural deduplication");
        }
    }
    private static string Atom(object? value, int shape)
    {
        if (value is null) return "#nil";
        if (shape == 1) return (string)value == "" ? "#empty" : (string)value;
        if (shape == 3) return "L" + ((Leaf)value).N.ToString(CultureInfo.InvariantCulture);
        if (shape == 4) { Check(value.GetType().GetGenericTypeDefinition().FullName == "System.Collections.Immutable.ImmutableList`1", "nested native list"); return "[" + string.Join(",", ((IEnumerable)value).Cast<int>()) + "]"; }
        return ((int)value).ToString(CultureInfo.InvariantCulture);
    }
    private static void Equal(IEnumerable<string> actual, string[] expected, Spec spec)
    {
        string[] a = actual.ToArray(); string[] e = expected.ToArray(); if (spec.Family is 3 or 4) { Array.Sort(a, StringComparer.Ordinal); Array.Sort(e, StringComparer.Ordinal); }
        Check(a.SequenceEqual(e), "independent count/order or multiset oracle: " + string.Join("|", a) + " vs " + string.Join("|", e));
    }
    private static void Wire(string xml, Spec spec, string[] expected)
    {
        var root = XElement.Parse(xml); Check(root.Name == XName.Get("packet") && root.Elements().Count() == 25, "root and mapped member count");
        var selected = root.Elements().Single(e => e.Name == spec.Name); WireValues(selected, spec, expected);
        foreach (var other in root.Elements().Where(e => !ReferenceEquals(e, selected))) Check((string?)other.Attribute(Xsi + "nil") == "true" && !other.Elements().Any(), "inactive wire member nil");
    }
    private static void WireValues(XElement container, Spec spec, string[] expected)
    {
        var actual = new List<string>();
        foreach (var child in container.Elements())
        {
            Check(child.Name == XName.Get(spec.Family == 4 ? "Entry" : "Item"), "unqualified structural name");
            if (spec.Family == 4) { Check(child.Elements().Count() == 1 && child.Elements().Single().Name == XName.Get("Value") && child.Attribute("key") is not null, "Entry key/one Value grammar"); actual.Add(child.Attribute("key")!.Value + "=" + WireAtom(child.Elements().Single(), spec.Shape)); }
            else actual.Add(WireAtom(child, spec.Shape));
        }
        Equal(actual, expected, spec);
    }
    private static string WireAtom(XElement node, int shape)
    {
        if ((string?)node.Attribute(Xsi + "nil") == "true") { Check(!node.Elements().Any() && node.Value == "", "nil wire payload empty"); return "#nil"; }
        if (shape == 3) { Check(node.Elements().Count() == 1 && node.Elements().Single().Name == XName.Get("N"), "leaf independent shape"); return "L" + node.Elements().Single().Value; }
        if (shape == 4) { Check(node.Elements().All(e => e.Name == XName.Get("Item")), "nested unqualified Items"); return "[" + string.Join(",", node.Elements().Select(e => e.Value)) + "]"; }
        Check(!node.Elements().Any(), "scalar no children"); return shape == 1 && node.Value == "" ? "#empty" : node.Value;
    }
    private static string Host(Spec spec, string payload, bool nil = false) => new XElement("packet", new XElement(spec.Name, nil ? new XAttribute(Xsi + "nil", "true") : null, XElement.Parse("<x>" + payload + "</x>").Elements())).ToString(SaveOptions.DisableFormatting);
    private static string Root(Spec spec, string payload) => "<" + spec.Root + ">" + payload + "</" + spec.Root + ">";
    private static Spec Create(int family, int shape)
    {
        const string nil = " xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'";
        bool set = family == 3; string payload; string[] expected;
        if (family == 4)
        {
            string[] values = shape switch { 0 => ["2", "1", "3"], 1 => ["v&lt;&amp;é", "@nil", ""], 2 => ["4", "@nil", "5"], 3 => ["<N>7</N>", "@nil", "<N>9</N>"], _ => ["<Item>8</Item><Item>9</Item>", "@nil", ""] };
            expected = shape switch { 0 => ["b=2", "a&é=1", "=3"], 1 => ["b=v<&é", "a&é=#nil", "=#empty"], 2 => ["b=4", "a&é=#nil", "=5"], 3 => ["b=L7", "a&é=#nil", "=L9"], _ => ["b=[8,9]", "a&é=#nil", "=[]"] };
            payload = string.Concat(values.Select((v, i) => "<Entry key='" + new[] { "b", "a&amp;é", "" }[i] + "'><Value" + (v == "@nil" ? nil + "/>" : ">" + v + "</Value>") + "</Entry>"));
        }
        else
        {
            string[] values = shape switch { 0 => set ? ["3", "1", "3"] : ["1", "2", "3"], 1 => set ? ["a", "@nil", "", "a"] : ["a", "@nil", "", "b"], 2 => set ? ["4", "@nil", "4"] : ["4", "@nil", "5"], 3 => set ? ["<N>7</N>", "<N>7</N>", "@nil"] : ["<N>7</N>", "@nil", "<N>9</N>"], _ => set ? ["<Item>8</Item><Item>9</Item>", "<Item>8</Item><Item>9</Item>", "@nil", ""] : ["<Item>8</Item><Item>9</Item>", "@nil", ""] };
            expected = shape switch { 0 => set ? ["1", "3"] : ["1", "2", "3"], 1 => set ? ["a", "#nil", "#empty"] : ["a", "#nil", "#empty", "b"], 2 => set ? ["4", "#nil"] : ["4", "#nil", "5"], 3 => set ? ["L7", "L7", "#nil"] : ["L7", "#nil", "L9"], _ => set ? ["[8,9]", "[8,9]", "#nil", "[]"] : ["[8,9]", "#nil", "[]"] };
            if (family == 2) expected = expected.Reverse().ToArray();
            payload = string.Concat(values.Select(v => "<Item" + (v == "@nil" ? nil + "/>" : ">" + v + "</Item>")));
        }
        return shape switch { 0 => Typed<int>(), 1 => Typed<string?>(), 2 => Typed<int?>(), 3 => Typed<Leaf>(), _ => Typed<IImmutableList<int>>() };
        Spec Typed<T>() => new(family, shape, family switch { 0 => typeof(IImmutableList<T>), 1 => typeof(IImmutableQueue<T>), 2 => typeof(IImmutableStack<T>), 3 => typeof(IImmutableSet<T>), _ => typeof(IImmutableDictionary<string, T>) }, payload, expected);
    }
    private static object?[] Values(Graph g) => [g.ListNumbers, g.ListText, g.ListNullable, g.ListLeaves, g.ListNested, g.QueueNumbers, g.QueueText, g.QueueNullable, g.QueueLeaves, g.QueueNested, g.StackNumbers, g.StackText, g.StackNullable, g.StackLeaves, g.StackNested, g.SetNumbers, g.SetText, g.SetNullable, g.SetLeaves, g.SetNested, g.MapNumbers, g.MapText, g.MapNullable, g.MapLeaves, g.MapNested];
    private sealed class IntReader : XmlConverter<int> { internal int Reads; public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); } public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => throw new NotSupportedException(); }
    private sealed class Opaque : XmlConverter<IImmutableList<int>> { internal int Reads; internal readonly InvalidOperationException Primary = new("owned opaque converter"); public override IImmutableList<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; throw Primary; } public override void Write(global::System.Text.Xml.CoreXmlWriter writer, IImmutableList<int> value, XmlSerializerOptions options) => throw new NotSupportedException(); }
    private sealed class FailedRead(IOException failure) : Stream
    {
        private bool disposed;
        public override bool CanRead => !disposed; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw failure; public override int Read(Span<byte> buffer) => throw failure;
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { disposed = true; base.Dispose(disposing); }
    }
}
public sealed class Leaf { public int N { get; set; } }
[XmlRoot("packet")]
public sealed class Graph
{
    [XmlElement("ListNumbers", Namespace = "urn:collection")] public IImmutableList<int>? ListNumbers { get; set; }
    public IImmutableList<string?>? ListText { get; set; }
    public IImmutableList<int?>? ListNullable { get; set; }
    public IImmutableList<Leaf>? ListLeaves { get; set; }
    public IImmutableList<IImmutableList<int>>? ListNested { get; set; }
    public IImmutableQueue<int>? QueueNumbers { get; set; }
    public IImmutableQueue<string?>? QueueText { get; set; }
    public IImmutableQueue<int?>? QueueNullable { get; set; }
    public IImmutableQueue<Leaf>? QueueLeaves { get; set; }
    public IImmutableQueue<IImmutableList<int>>? QueueNested { get; set; }
    public IImmutableStack<int>? StackNumbers { get; set; }
    public IImmutableStack<string?>? StackText { get; set; }
    public IImmutableStack<int?>? StackNullable { get; set; }
    public IImmutableStack<Leaf>? StackLeaves { get; set; }
    public IImmutableStack<IImmutableList<int>>? StackNested { get; set; }
    public IImmutableSet<int>? SetNumbers { get; set; }
    public IImmutableSet<string?>? SetText { get; set; }
    public IImmutableSet<int?>? SetNullable { get; set; }
    public IImmutableSet<Leaf>? SetLeaves { get; set; }
    public IImmutableSet<IImmutableList<int>>? SetNested { get; set; }
    public IImmutableDictionary<string, int>? MapNumbers { get; set; }
    public IImmutableDictionary<string, string?>? MapText { get; set; }
    public IImmutableDictionary<string, int?>? MapNullable { get; set; }
    public IImmutableDictionary<string, Leaf>? MapLeaves { get; set; }
    public IImmutableDictionary<string, IImmutableList<int>>? MapNested { get; set; }
}
[XmlSourceGenerationOptions(UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow)]
[XmlSerializable(typeof(Graph))]
public partial class DefaultContext : XmlSerializerContext { }
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow)]
[XmlSerializable(typeof(Graph))]
public partial class MetadataContext : XmlSerializerContext { }
