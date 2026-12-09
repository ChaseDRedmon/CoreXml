using System.Collections;
using System.Collections.Immutable;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class GenericDictionaryWritingTests
{
    private static readonly Type[] Declarations = [typeof(IDictionary<string, int>), typeof(IReadOnlyDictionary<string, int>), typeof(IImmutableDictionary<string, int>)];

    [Fact]
    public void Generic_only_pairs_write_independent_literals_through_declared_interfaces_and_all_metadata_routes()
    {
        foreach (var type in Declarations)
        {
            string root = type == typeof(IDictionary<string, int>) ? "IDictionary" : type == typeof(IReadOnlyDictionary<string, int>) ? "IReadOnlyDictionary" : "IImmutableDictionary";
            var map = new GenericWriteMap<int>([new("b", 2), new("a", 1)]);
            string expected = "<" + root + "><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></" + root + ">";
            Wire(expected, S.Serialize(map, type)); Assert.Equal((1, 3, 2, 1), map.Counts);
            using var output = new MemoryStream(); S.Serialize(output, map, type); Assert.True(output.CanWrite); Wire(expected, Encoding.UTF8.GetString(output.ToArray()));
            Wire(expected, Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(map, type)));
            Assert.Equal((3, 9, 6, 3), map.Counts); Assert.Equal(1, Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(S.Deserialize(expected, type))["a"]);
            var empty = new GenericWriteMap<int>([]);
            Assert.Empty(XElement.Parse(S.Serialize(empty, type)).Elements()); Assert.Equal((1, 1, 0, 1), empty.Counts);
            Assert.Equal("true", (string?)XElement.Parse(S.Serialize((object?)null, type)).Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")));
        }
        const string literal = "<host><Readonly xmlns='urn:map'><Entry xmlns='' key='b'><Value>2</Value></Entry><Entry xmlns='' key='a'><Value>1</Value></Entry></Readonly><Mutable><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Mutable><Immutable><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Immutable><Text><Entry key='a&lt;&amp;é'><Value>a&lt;&amp;é</Value></Entry><Entry key='nil'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry><Entry key='empty'><Value/></Entry></Text><Nullable><Entry key='some'><Value>4</Value></Entry><Entry key='nil'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry></Nullable><Leaves><Entry key='leaf'><Value><N>7</N></Value></Entry></Leaves><Nested><Entry key='outer'><Value><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Value></Entry></Nested></host>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GenericWriteEnvelope))!;
        var manual = new XmlTypeInfo<GenericWriteEnvelope>("host", static () => new(), reflection.Properties);
        foreach (var info in new XmlTypeInfo[] { reflection, manual, GenericWriteDefaultContext.Default.GenericWriteEnvelope, GenericWriteMetadataContext.Default.GenericWriteEnvelope })
        {
            var value = Model(); var options = new XmlSerializerOptions();
            Wire(literal, S.Serialize(value, options, info)); Wire(literal, Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, options, info)));
            using var output = new MemoryStream(); S.Serialize(output, value, options, info); Assert.True(output.CanWrite); Wire(literal, Encoding.UTF8.GetString(output.ToArray())); Assert.True(options.IsReadOnly);
            Read(Assert.IsType<GenericWriteEnvelope>(S.Deserialize(literal, options, info)));
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { GenericWriteDefaultContext.Default, GenericWriteMetadataContext.Default })
        {
            var value = Model(); Wire(literal, S.Serialize(value, context)); Wire(literal, Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, context)));
            using var output = new MemoryStream(); S.Serialize(output, value, context); Assert.True(output.CanWrite); Wire(literal, Encoding.UTF8.GetString(output.ToArray()));
            Read(S.Deserialize<GenericWriteEnvelope>(literal, context)!); Assert.True(context.Options.IsReadOnly); Assert.NotNull(context.GetTypeInfo(typeof(GenericWriteLeaf)));
        }
        var resolver = new RejectResolver(); var builtins = new XmlSerializerOptions { TypeInfoResolver = resolver };
        Assert.Contains("<Value>1</Value>", S.Serialize<IReadOnlyDictionary<string, int>>(new GenericWriteMap<int>([new("k", 1)]), builtins)); Assert.Equal(0, resolver.Calls);
        var opaque = new OpaqueConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque); var never = new GenericWriteMap<int>([new("k", 1)]);
        Wire("<IReadOnlyDictionary>opaque</IReadOnlyDictionary>", S.Serialize<IReadOnlyDictionary<string, int>>(never, opaqueOptions)); Assert.Equal(0, never.Acquires); Assert.Equal(1, opaque.Writes);
        Assert.Throws<NotSupportedException>(() => S.Serialize(new GenericWriteMap<int>([])));
        Assert.Throws<NotSupportedException>(() => S.Serialize(new Dictionary<int, int> { [1] = 2 }, typeof(IDictionary<int, int>)));
    }

    [Fact]
    public void Generic_key_policy_trace_validation_collisions_and_duplicate_protocol_are_explicit()
    {
        var map = new GenericWriteMap<int>([new("b", 2), new("a", 1)]); var trace = map.Trace; var child = new IntWriter(trace);
        var policy = new Policy(s => { trace.Add("policy:" + s); return "p-" + s; }); var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy }; options.Converters.Add(child);
        Wire("<IReadOnlyDictionary><Entry key='p-b'><Value>2</Value></Entry><Entry key='p-a'><Value>1</Value></Entry></IReadOnlyDictionary>", S.Serialize<IReadOnlyDictionary<string, int>>(map, options));
        Assert.Equal(new[] { "acquire", "move", "current", "policy:b", "value:2", "move", "current", "policy:a", "value:1", "move", "dispose" }, trace, StringComparer.Ordinal);
        foreach (bool usePolicy in new[] { false, true })
        {
            var invalid = new GenericWriteMap<int>([new(null!, 1)]); var calls = new List<string>(); var p = new Policy(s => { calls.Add(s); return s; }); var o = new XmlSerializerOptions { DictionaryKeyPolicy = usePolicy ? p : null }; var writer = new IntWriter(calls); o.Converters.Add(writer);
            using var sink = new MemoryStream(); Assert.Equal("key", Assert.Throws<ArgumentNullException>(() => S.Serialize<IReadOnlyDictionary<string, int>>(sink, invalid, o)).ParamName);
            Assert.Empty(calls); Assert.Equal((1, 1, 1, 1), invalid.Counts); Assert.DoesNotContain("<Entry", Encoding.UTF8.GetString(sink.ToArray())); Assert.True(sink.CanWrite);
        }
        const string special = "<IReadOnlyDictionary><Entry key=''><Value>1</Value></Entry><Entry key='a&lt;&amp;&quot;é'><Value>2</Value></Entry></IReadOnlyDictionary>";
        Wire(special, S.Serialize<IReadOnlyDictionary<string, int>>(new GenericWriteMap<int>([new("", 1), new("a<&\"é", 2)])));
        foreach (string mode in new[] { "throw", "null", "collision" })
        {
            var failed = new GenericWriteMap<int>([new("A", 1), new("a", 2)]); var failure = new ApplicationException("policy"); var writes = new IntWriter([]); var o = new XmlSerializerOptions { DictionaryKeyPolicy = new Policy(s => string.Equals(s, "a", StringComparison.Ordinal) ? string.Equals(mode, "throw", StringComparison.Ordinal) ? throw failure : string.Equals(mode, "null", StringComparison.Ordinal) ? null! : "same" : "same") }; o.Converters.Add(writes);
            if (string.Equals(mode, "throw", StringComparison.Ordinal)) Assert.Same(failure, Assert.Throws<ApplicationException>(() => S.Serialize<IReadOnlyDictionary<string, int>>(failed, o)));
            else if (string.Equals(mode, "null", StringComparison.Ordinal)) Assert.Throws<InvalidOperationException>(() => S.Serialize<IReadOnlyDictionary<string, int>>(failed, o));
            else Assert.Throws<XmlProcessingException>(() => S.Serialize<IReadOnlyDictionary<string, int>>(failed, o));
            Assert.Equal(1, writes.Writes); Assert.Equal((1, 2, 2, 1), failed.Counts);
        }
        var duplicates = new GenericWriteMap<int>([new("a", 1), new("a", 2)]); string duplicateWire = S.Serialize<IReadOnlyDictionary<string, int>>(duplicates);
        Assert.Equal(new[] { 1, 2 }, XElement.Parse(duplicateWire).Elements().Select(e => (int)e.Element("Value")!));
        Assert.Contains("Duplicate dictionary key", Assert.Throws<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, int>>(duplicateWire)).Message);
    }

    [Fact]
    public void Generic_enumeration_faults_cleanup_ownership_depth_cycles_and_live_values_remain_bounded()
    {
        foreach (var type in Declarations)
        foreach (string mode in new[] { "acquire", "move", "current", "child", "dispose", "mask" })
        {
            var source = new GenericWriteMap<int>([new("a", 1), new("b", 2)]) { FailAcquire = string.Equals(mode, "acquire", StringComparison.Ordinal), FailMoveAt = string.Equals(mode, "move", StringComparison.Ordinal) ? 2 : 0, FailCurrentAt = mode is "current" or "mask" ? 2 : 0, FailDispose = mode is "dispose" or "mask" };
            var child = new IntWriter([]) { Failure = string.Equals(mode, "child", StringComparison.Ordinal) ? source.Primary : null }; var options = new XmlSerializerOptions(); options.Converters.Add(child); using var sink = new MemoryStream();
            if (mode is "dispose" or "mask") Assert.Same(source.Cleanup, Assert.Throws<IOException>(() => S.Serialize(sink, source, type, options)));
            else Assert.Same(source.Primary, Assert.Throws<ApplicationException>(() => S.Serialize(sink, source, type, options)));
            Assert.Equal(1, source.Acquires); Assert.Equal(string.Equals(mode, "acquire", StringComparison.Ordinal) ? 0 : 1, source.Disposes); Assert.True(sink.CanWrite); Assert.True(options.IsReadOnly);
        }
        var depth = new GenericWriteMap<int>([new("a", 1)]); Assert.Throws<XmlProcessingException>(() => S.Serialize<IReadOnlyDictionary<string, int>>(depth, new XmlSerializerOptions { MaxDepth = 1 })); Assert.Equal((1, 1, 1, 1), depth.Counts);
        var cycle = new GenericWriteMap<object>([]); cycle.Pairs = [new("self", cycle)]; Assert.Contains("cycle", Assert.Throws<XmlProcessingException>(() => S.Serialize<IReadOnlyDictionary<string, object>>(cycle)).Message); Assert.Equal(1, cycle.Disposes);
        var sourceFault = new ApplicationException("child"); var cleanup = new IOException("sink flush"); using var destination = new FlushFailureStream(cleanup);
        var input = new GenericWriteMap<int>([new("a", 1)]); var opts = new XmlSerializerOptions(); opts.Converters.Add(new IntWriter([]) { Failure = sourceFault });
        Assert.Same(sourceFault, Assert.Throws<ApplicationException>(() => S.Serialize<IReadOnlyDictionary<string, int>>(destination, input, opts)));
        Assert.Equal(1, input.Disposes); Assert.True(destination.CanWrite); Assert.True(destination.Flushes > 0);
        var live = new GenericWriteMap<int>([new("before", 1), new("old", 2)]); var liveOptions = new XmlSerializerOptions(); liveOptions.Converters.Add(new IntWriter([]) { OnFirst = () => live.Pairs[1] = new("after", 9) });
        Wire("<IReadOnlyDictionary><Entry key='before'><Value>1</Value></Entry><Entry key='after'><Value>9</Value></Entry></IReadOnlyDictionary>", S.Serialize<IReadOnlyDictionary<string, int>>(live, liveOptions));
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly();
        Parallel.For(0, 16, i => { var own = new GenericWriteMap<int>([new("k", i)]); Assert.Equal(i, (int)XElement.Parse(S.Serialize<IReadOnlyDictionary<string, int>>(own, shared)).Element("Entry")!.Element("Value")!); Assert.Equal((1, 2, 1, 1), own.Counts); });
    }

    [Fact]
    public void Multiple_generic_enumerables_select_the_declared_pair_contract_without_wrapping_source_failure()
    {
        var source = new MixedSource();
        Assert.Same(source.Primary, Assert.Throws<ApplicationException>(() => S.Serialize<IReadOnlyDictionary<string, int>>(source)));
        using var sink = new MemoryStream();
        Assert.Same(source.Primary, Assert.Throws<ApplicationException>(() => S.Serialize(sink, source, typeof(IReadOnlyDictionary<string, int>))));
        Assert.Equal(2, source.Acquires); Assert.True(sink.CanWrite);
    }

    private sealed class MixedSource : IReadOnlyDictionary<string, int>, IEnumerable<string>, IEnumerable<KeyValuePair<string, string>>
    {
        internal readonly ApplicationException Primary = new("selected genuine int pairs"); internal int Acquires;
        public IEnumerator<KeyValuePair<string, int>> GetEnumerator() { Acquires++; throw Primary; }
        IEnumerator<string> IEnumerable<string>.GetEnumerator() => throw new NotSupportedException("wrong string sequence");
        IEnumerator<KeyValuePair<string, string>> IEnumerable<KeyValuePair<string, string>>.GetEnumerator() => throw new NotSupportedException("wrong pair value type");
        IEnumerator IEnumerable.GetEnumerator() => throw new NotSupportedException("wrong nongeneric sequence");
        public int Count => throw new NotSupportedException(); public int this[string key] => throw new NotSupportedException();
        public IEnumerable<string> Keys => throw new NotSupportedException(); public IEnumerable<int> Values => throw new NotSupportedException();
        public bool ContainsKey(string key) => throw new NotSupportedException(); public bool TryGetValue(string key, out int value) => throw new NotSupportedException();
    }

    private static GenericWriteEnvelope Model() => new()
    {
        Readonly = new GenericWriteMap<int>([new("b", 2), new("a", 1)]), Mutable = new GenericWriteMap<int>([new("b", 2), new("a", 1)]), Immutable = new GenericWriteMap<int>([new("b", 2), new("a", 1)]),
        Text = new GenericWriteMap<string?>([new("a<&é", "a<&é"), new("nil", null), new("empty", "")]), Nullable = new GenericWriteMap<int?>([new("some", 4), new("nil", null)]),
        Leaves = new GenericWriteMap<GenericWriteLeaf>([new("leaf", new() { N = 7 })]), Nested = new GenericWriteMap<IImmutableDictionary<string, int>>([new("outer", new GenericWriteMap<int>([new("b", 2), new("a", 1)]))])
    };
    private static void Read(GenericWriteEnvelope value)
    {
        Assert.Equal(1, value.Readonly["a"]); Assert.Equal(2, value.Mutable["b"]); Assert.IsType<ImmutableDictionary<string, int>>(value.Immutable);
        Assert.Equal("a<&é", value.Text["a<&é"]); Assert.Null(value.Text["nil"]); Assert.Equal("", value.Text["empty"]); Assert.Equal(4, value.Nullable["some"]); Assert.Null(value.Nullable["nil"]);
        Assert.Equal(7, value.Leaves["leaf"].N); Assert.Equal(1, value.Nested["outer"]["a"]);
    }
    private static void Wire(string expected, string actual) => Element(XElement.Parse(expected), XElement.Parse(actual));
    private static void Element(XElement expected, XElement actual)
    {
        Assert.Equal(expected.Name, actual.Name); Assert.Equal(expected.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal), actual.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal));
        var children = expected.Elements().ToArray(); var other = actual.Elements().ToArray(); Assert.Equal(children.Length, other.Length);
        if (children.Length == 0) Assert.Equal(expected.Value, actual.Value);
        for (int i = 0; i < children.Length; i++) Element(children[i], other[i]);
    }
    private sealed class Policy(Func<string, string> convert) : XmlNamingPolicy { public override string ConvertName(string name) => convert(name); }
    private sealed class IntWriter(List<string> trace) : XmlConverter<int>
    {
        internal int Writes; internal Exception? Failure; internal Action? OnFirst;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { trace.Add("value:" + value); if (Writes++ == 0) OnFirst?.Invoke(); writer.WriteValue(value); if (Failure is { } error) throw error; }
    }
    private sealed class RejectResolver : IXmlTypeInfoResolver { internal int Calls; public XmlTypeInfo? GetTypeInfo(Type type) { Calls++; throw new NotSupportedException(); } }
    private sealed class OpaqueConverter : XmlConverter<IReadOnlyDictionary<string, int>>
    {
        internal int Writes;
        public override IReadOnlyDictionary<string, int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, IReadOnlyDictionary<string, int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
    private sealed class FlushFailureStream(IOException failure) : MemoryStream { internal int Flushes; public override void Flush() { Flushes++; throw failure; } }
}

public sealed class GenericWriteMap<T>(KeyValuePair<string, T>[] pairs) : IReadOnlyDictionary<string, T>, IDictionary<string, T>, IImmutableDictionary<string, T>
{
    public KeyValuePair<string, T>[] Pairs = pairs;
    public readonly List<string> Trace = [];
    public int Acquires, Moves, Currents, Disposes; public bool FailAcquire, FailDispose; public int FailMoveAt, FailCurrentAt;
    public readonly ApplicationException Primary = new("generic source"); public readonly IOException Cleanup = new("generic dispose");
    public (int, int, int, int) Counts => (Acquires, Moves, Currents, Disposes);
    public IEnumerator<KeyValuePair<string, T>> GetEnumerator() { Trace.Add("acquire"); Acquires++; if (FailAcquire) throw Primary; return new Cursor(this); }
    IEnumerator IEnumerable.GetEnumerator() => throw new NotSupportedException("non-generic source enumeration");
    private sealed class Cursor(GenericWriteMap<T> owner) : IEnumerator<KeyValuePair<string, T>>
    {
        private int index = -1;
        public bool MoveNext() { owner.Trace.Add("move"); if (++owner.Moves == owner.FailMoveAt) throw owner.Primary; return ++index < owner.Pairs.Length; }
        public KeyValuePair<string, T> Current { get { owner.Trace.Add("current"); if (++owner.Currents == owner.FailCurrentAt) throw owner.Primary; return owner.Pairs[index]; } }
        object IEnumerator.Current => throw new NotSupportedException("boxed Current");
        public void Reset() => throw new NotSupportedException(); public void Dispose() { owner.Trace.Add("dispose"); owner.Disposes++; if (owner.FailDispose) throw owner.Cleanup; }
    }
    public int Count => throw new NotSupportedException(); public T this[string key] { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public IEnumerable<string> Keys => throw new NotSupportedException(); public IEnumerable<T> Values => throw new NotSupportedException();
    ICollection<string> IDictionary<string, T>.Keys => throw new NotSupportedException(); ICollection<T> IDictionary<string, T>.Values => throw new NotSupportedException();
    public bool IsReadOnly => throw new NotSupportedException(); public bool ContainsKey(string key) => throw new NotSupportedException(); public bool TryGetValue(string key, out T value) => throw new NotSupportedException();
    void IDictionary<string, T>.Add(string key, T value) => throw new NotSupportedException(); public void Add(KeyValuePair<string, T> item) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException(); public bool Contains(KeyValuePair<string, T> item) => throw new NotSupportedException(); public void CopyTo(KeyValuePair<string, T>[] array, int index) => throw new NotSupportedException();
    public bool Remove(string key) => throw new NotSupportedException(); public bool Remove(KeyValuePair<string, T> item) => throw new NotSupportedException();
    IImmutableDictionary<string, T> IImmutableDictionary<string, T>.Clear() => throw new NotSupportedException(); IImmutableDictionary<string, T> IImmutableDictionary<string, T>.Remove(string key) => throw new NotSupportedException();
    public IImmutableDictionary<string, T> Add(string key, T value) => throw new NotSupportedException(); public IImmutableDictionary<string, T> AddRange(IEnumerable<KeyValuePair<string, T>> items) => throw new NotSupportedException();
    public IImmutableDictionary<string, T> SetItem(string key, T value) => throw new NotSupportedException(); public IImmutableDictionary<string, T> SetItems(IEnumerable<KeyValuePair<string, T>> items) => throw new NotSupportedException();
    public IImmutableDictionary<string, T> RemoveRange(IEnumerable<string> keys) => throw new NotSupportedException();
    public bool TryGetKey(string key, out string actualKey) => throw new NotSupportedException();
}

public sealed class GenericWriteLeaf { public int N { get; set; } }
[XmlRoot("host")]
public sealed class GenericWriteEnvelope
{
    [XmlElement("Readonly", Namespace = "urn:map")] public IReadOnlyDictionary<string, int> Readonly { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
    public IDictionary<string, int> Mutable { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
    public IImmutableDictionary<string, int> Immutable { get; set; } = ImmutableDictionary<string, int>.Empty;
    public IImmutableDictionary<string, string?> Text { get; set; } = ImmutableDictionary<string, string?>.Empty;
    public IReadOnlyDictionary<string, int?> Nullable { get; set; } = new Dictionary<string, int?>(StringComparer.Ordinal);
    public IDictionary<string, GenericWriteLeaf> Leaves { get; set; } = new Dictionary<string, GenericWriteLeaf>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, IImmutableDictionary<string, int>> Nested { get; set; } = new Dictionary<string, IImmutableDictionary<string, int>>(StringComparer.Ordinal);
}
[XmlSerializable(typeof(GenericWriteEnvelope))]
public partial class GenericWriteDefaultContext : XmlSerializerContext { }
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(GenericWriteEnvelope))]
public partial class GenericWriteMetadataContext : XmlSerializerContext { }
