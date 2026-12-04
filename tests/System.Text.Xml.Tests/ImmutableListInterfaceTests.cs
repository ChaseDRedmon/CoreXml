using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ImmutableListInterfaceTests
{
    private const string Root = "IImmutableList";
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static void Values(IImmutableList<int> value) { Assert.IsType<ImmutableList<int>>(value); Assert.Equal(new[] { 3, 1, 3 }, value.ToArray()); }

    [Fact]
    public void Declared_interface_roots_and_members_read_native_lists_with_preserved_presence_and_order()
    {
        const string items = "<Item>3</Item><Item>1</Item><Item>3</Item>";
        string xml = $"<{Root}>{items}</{Root}>";
        var noDiscovery = new XmlSerializerOptions { TypeInfoResolver = new RejectResolver() };
        var a = S.Deserialize<IImmutableList<int>>(xml, noDiscovery)!; Values(a);
        Values(Assert.IsType<ImmutableList<int>>(S.Deserialize(xml, typeof(IImmutableList<int>), noDiscovery)));
        Assert.Equal(new[] { 3, 1, 3 }, XElement.Parse(S.Serialize<IImmutableList<int>>(a, noDiscovery)).Elements("Item").Select(e => (int)e));
        Assert.Equal(Root, XElement.Parse(S.Serialize(a, typeof(IImmutableList<int>), noDiscovery)).Name.LocalName);
        Assert.Equal(new[] { 3, 1, 3, 9 }, a.Add(9).ToArray()); Values(a);
        var rootInfo = new XmlTypeInfo<IImmutableList<int>>(Root, () => throw new InvalidOperationException("collection object factory must not run"), []);
        Values(S.Deserialize(xml, noDiscovery, rootInfo)!);
        Assert.Null(S.Deserialize<IImmutableList<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", noDiscovery));
        foreach (string empty in new[] { $"<{Root}/>", $"<{Root}></{Root}>" }) Assert.Same(ImmutableList<int>.Empty, S.Deserialize<IImmutableList<int>>(empty, noDiscovery));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableList<int>>($"<{Root} xmlns:i='{Xsi}'><Item i:nil='true'/></{Root}>", noDiscovery));
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableListInterfaceEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableListInterfaceEnvelope>("Envelope", static () => new(), reflection.Properties);
        string wrapper = "<Envelope><Values>" + items + "</Values></Envelope>";
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableListInterfaceDefaultContext.Default.ImmutableListInterfaceEnvelope, ImmutableListInterfaceMetadataContext.Default.ImmutableListInterfaceEnvelope })
        {
            var options = new XmlSerializerOptions();
            var first = Assert.IsType<ImmutableListInterfaceEnvelope>(S.Deserialize(wrapper, options, info)); Values(first.Values!);
            var second = Assert.IsType<ImmutableListInterfaceEnvelope>(S.Deserialize(wrapper.AsSpan(), options, info)); Values(second.Values!); Assert.NotSame(first.Values, second.Values);
            Values(Assert.IsType<ImmutableListInterfaceEnvelope>(S.Deserialize(Encoding.UTF8.GetBytes(wrapper).AsSpan(), options, info)).Values!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wrapper)); Values(Assert.IsType<ImmutableListInterfaceEnvelope>(S.Deserialize(input, options, info)).Values!); Assert.True(input.CanRead);
            using var output = new MemoryStream(); S.Serialize(output, first, options, info); Assert.True(output.CanWrite);
            Assert.Equal(new[] { 3, 1, 3 }, XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Element("Values")!.Elements("Item").Select(e => (int)e));
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableListInterfaceDefaultContext.Default, ImmutableListInterfaceMetadataContext.Default })
        {
            const string fixture = "<Envelope xmlns:i='http://www.w3.org/2001/XMLSchema-instance'><Values><Item>3</Item><Item>1</Item><Item>3</Item></Values><Text><Item>a</Item><Item i:nil='true'/><Item/><Item>a</Item></Text><Numbers><Item>4</Item><Item i:nil='true'/><Item>4</Item></Numbers><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item><Item>9</Item></Item><Item i:nil='true'/><Item/></Nested></Envelope>";
            var model = S.Deserialize<ImmutableListInterfaceEnvelope>(fixture, context)!; Values(model.Values!);
            Assert.Equal(new string?[] { "a", null, "", "a" }, Assert.IsType<ImmutableList<string?>>(model.Text).ToArray());
            Assert.Equal(new int?[] { 4, null, 4 }, Assert.IsType<ImmutableList<int?>>(model.Numbers).ToArray());
            Assert.Equal(7, Assert.Single(Assert.IsType<ImmutableList<ImmutableListInterfaceLeaf>>(model.Leaves)).N); Assert.NotNull(context.GetTypeInfo(typeof(ImmutableListInterfaceLeaf)));
            model.Leaves![0].N = 11; Assert.Equal(11, Assert.Single(model.Leaves!).N); // immutable topology, mutable referenced leaf
            var nested = Assert.IsType<ImmutableList<IImmutableList<int>?>>(model.Nested);
            Assert.Equal(new[] { 8, 9 }, Assert.IsType<ImmutableList<int>>(nested[0]).ToArray()); Assert.Null(nested[1]); Assert.Same(ImmutableList<int>.Empty, nested[2]);
            Values(S.Deserialize<ImmutableListInterfaceEnvelope>(S.SerializeToUtf8Bytes(model, context).AsSpan(), context)!.Values!);
            Assert.Equal(42, Assert.Single(S.Deserialize<ImmutableListInterfaceEnvelope>("<Envelope/>", context)!.Values!));
            foreach (string empty in new[] { "<Values/>", "<Values></Values>" }) Assert.Same(ImmutableList<int>.Empty, S.Deserialize<ImmutableListInterfaceEnvelope>("<Envelope>" + empty + "</Envelope>", context)!.Values);
            Assert.Null(S.Deserialize<ImmutableListInterfaceEnvelope>($"<Envelope xmlns:i='{Xsi}'><Values i:nil='true'/></Envelope>", context)!.Values);
            Assert.Null(S.Deserialize<IImmutableList<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", context)); Values(S.Deserialize<IImmutableList<int>>(xml, context)!);
        }
        var whole = new InterfaceConverter(); var concrete = new ConcreteConverter(); var opts = new XmlSerializerOptions(); opts.Converters.Add(concrete); opts.Converters.Add(whole);
        Assert.Equal(99, Assert.Single(S.Deserialize<IImmutableList<int>>($"<{Root}>opaque</{Root}>", opts)!)); Assert.Equal(1, whole.Reads); Assert.Equal(0, concrete.Reads);
        Assert.Equal($"<{Root}>opaque</{Root}>", S.Serialize<IImmutableList<int>>(a, opts));
        Assert.Null(S.Deserialize<IImmutableList<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", opts)); Assert.Equal(1, whole.Reads);
        var underlyingOnly = new XmlSerializerOptions(); underlyingOnly.Converters.Add(concrete); Values(S.Deserialize<IImmutableList<int>>(xml, underlyingOnly)!); Assert.Equal(0, concrete.Reads);
        Assert.Throws<NotSupportedException>(() => new XmlTypeInfo(typeof(IImmutableList<int>), Root, null, [], "", null, null, _ => { }, null));
        var inspect = typeof(S).Assembly.GetType("System.Text.Xml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        var shape = inspect.Invoke(null, [typeof(IImmutableList<int>)])!;
        var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var stage = Assert.IsType<List<int>>(create()); Assert.NotSame(stage, create()); stage.Add(7);
        var finished = Assert.IsType<ImmutableList<int>>(complete(stage)); stage.Add(8); Assert.Equal(new[] { 7 }, finished.ToArray());
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var results = new IImmutableList<int>[12];
        Parallel.For(0, results.Length, i => results[i] = S.Deserialize<IImmutableList<int>>($"<{Root}><Item>{i}</Item></{Root}>", shared)!);
        for (int i = 0; i < results.Length; i++) Assert.Equal(i, Assert.Single(results[i]));
        Assert.Equal(12, results.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Fact]
    public void Supplied_interface_enumerators_and_read_failures_follow_existing_engine_effects()
    {
        var probe = new ProbeList();
        using var output = new MemoryStream(); S.Serialize<IImmutableList<int>>(output, probe); Assert.True(output.CanWrite);
        Assert.Equal(new[] { 3, 1, 3 }, XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Elements("Item").Select(e => (int)e));
        Assert.Equal((1, 4, 3, 1), (probe.Acquires, probe.Moves, probe.Currents, probe.Disposes));
        foreach (bool current in new[] { false, true })
        {
            var failed = new ProbeList { FailCurrent = current, FailMove = !current };
            using var sink = new MemoryStream(); var options = new XmlSerializerOptions();
            Assert.Same(failed.Primary, Assert.Throws<InvalidOperationException>(() => S.Serialize<IImmutableList<int>>(sink, failed, options)));
            Assert.True(sink.CanWrite); Assert.True(options.IsReadOnly); Assert.Equal(1, failed.Acquires); Assert.Equal(1, failed.Disposes);
        }
        var converterProbe = new ProbeList(); var writeChild = new IntConverter { FailWrite = true }; var writeOptions = new XmlSerializerOptions(); writeOptions.Converters.Add(writeChild);
        Assert.Same(writeChild.Failure, Assert.Throws<InvalidOperationException>(() => S.Serialize<IImmutableList<int>>(converterProbe, writeOptions))); Assert.Equal(1, converterProbe.Disposes);
        Assert.Throws<NotSupportedException>(() => S.Serialize(new ProbeList()));
        foreach (string other in new[] { "<IImmutableDictionary/>", $"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>" }) Assert.Throws<NotSupportedException>(() => S.Deserialize<IImmutableDictionary<int, int>>(other));
        foreach (bool primary in new[] { false, true })
        {
            var failed = new ProbeList { FailCurrent = primary, FailDispose = true };
            // Existing foreach finally can mask a Current failure. This admission does NOT change that policy.
            Assert.Same(failed.Cleanup, Assert.Throws<IOException>(() => S.Serialize<IImmutableList<int>>(failed))); Assert.Equal(1, failed.Disposes);
        }
        var child = new IntConverter(); var optionsRead = new XmlSerializerOptions(); optionsRead.Converters.Add(child);
        var assigned = new List<IImmutableList<int>>();
        var info = new XmlTypeInfo<ImmutableListInterfaceEnvelope>("Envelope", static () => new(), [new XmlPropertyInfo("Values", typeof(IImmutableList<int>), _ => null, (_, v) => assigned.Add(Assert.IsType<ImmutableList<int>>(v)))]);
        const string prefix = "<Envelope><Values><Item>3</Item><Item>1</Item><Item>3</Item>";
        S.Deserialize(prefix + "</Values></Envelope>", optionsRead, info); Values(Assert.Single(assigned)); Assert.Equal(3, child.Reads);
        assigned.Clear(); child.Reads = 0; child.FailAt = 2;
        Assert.Same(child.Failure, Assert.Throws<InvalidOperationException>(() => S.Deserialize(prefix + "</Values></Envelope>", optionsRead, info))); Assert.Empty(assigned);
        child.FailAt = 0; child.Reads = 0; Assert.Throws<XmlProcessingException>(() => S.Deserialize(prefix, optionsRead, info)); Assert.Empty(assigned);
        child.Reads = 0; Assert.Throws<XmlProcessingException>(() => S.Deserialize(prefix + "</Values></Envelope><extra/>", optionsRead, info)); Values(Assert.Single(assigned));
        var getter = new ImmutableListInterfaceEnvelope();
        var getterInfo = new XmlTypeInfo<ImmutableListInterfaceEnvelope>("Envelope", () => getter, [new XmlPropertyInfo("Values", typeof(IImmutableList<int>), o => getter.Values, null)]);
        Assert.Throws<NotSupportedException>(() => S.Deserialize(prefix + "</Values></Envelope>", new XmlSerializerOptions(), getterInfo)); Assert.Equal(42, Assert.Single(getter.Values!));
        var source = (IImmutableList<int>)ImmutableList.Create(3, 1, 3); var original = source; var changingOptions = new XmlSerializerOptions(); changingOptions.Converters.Add(new IntConverter { OnWrite = () => source = ImmutableList.Create(99) });
        Assert.Equal(new[] { 3, 1, 3 }, XElement.Parse(S.Serialize<IImmutableList<int>>(source, changingOptions)).Elements("Item").Select(e => (int)e)); Values(original); Assert.Equal(99, Assert.Single(source));
        string wire = $"<{Root}><Item>3</Item><Item>1</Item><Item>3</Item></{Root}>";
        Values(S.Deserialize<IImmutableList<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableList<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableList<IImmutableList<int>>>($"<{Root}><Item><Item>1</Item></Item></{Root}>", new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { $"<{Root} xmlns='urn:wrong'/>", $"<{Root} bad='1'/>", $"<{Root}><x:Item xmlns:x='urn:wrong'>1</x:Item></{Root}>", $"<{Root}><Item>&#0;</Item></{Root}>", wire + "<extra/>", $"<{Root}><Item>3</Item>", $"<{Root} xmlns:i='{Xsi}' i:nil='true'>bad</{Root}>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad)); Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableList<int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); Assert.True(input.CanRead);
        }
        string dtd = $"<!DOCTYPE {Root} [<!ENTITY e '3'>]><{Root}><Item>&e;</Item></{Root}>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableList<int>>(dtd)); Assert.Equal(3, Assert.Single(S.Deserialize<IImmutableList<int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!));
        foreach (string external in new[] { $"<!DOCTYPE {Root} SYSTEM 'urn:blocked'><{Root}/>", $"<!DOCTYPE {Root} [<!ENTITY e SYSTEM 'urn:blocked'>]><{Root}><Item>&e;</Item></{Root}>" })
            Assert.Contains("External XML entities and DTDs are not permitted.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableList<int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString());
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableList<string>>($"<!DOCTYPE {Root} [<!ENTITY e 'abc'>]><{Root}><Item>&e;</Item></{Root}>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
    }

    private sealed class ProbeList : IImmutableList<int>
    {
        internal int Acquires, Moves, Currents, Disposes; internal bool FailMove, FailCurrent, FailDispose;
        internal readonly InvalidOperationException Primary = new("enumeration fault"); internal readonly IOException Cleanup = new("enumerator disposal");
        public int Count => throw new InvalidOperationException("Count probe"); public int this[int index] => throw new InvalidOperationException("indexer probe");
        public IEnumerator<int> GetEnumerator() { Acquires++; return new Cursor(this); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        private sealed class Cursor(ProbeList owner) : IEnumerator<int>
        {
            private int index = -1;
            public bool MoveNext() { owner.Moves++; if (owner.FailMove && index == 0) throw owner.Primary; return ++index < 3; }
            public int Current { get { owner.Currents++; if (owner.FailCurrent && index == 1) throw owner.Primary; return new[] { 3, 1, 3 }[index]; } }
            object IEnumerator.Current => Current;
            public void Reset() => throw new InvalidOperationException("Reset probe");
            public void Dispose() { owner.Disposes++; if (owner.FailDispose) throw owner.Cleanup; }
        }
        public IImmutableList<int> Clear() => throw new NotSupportedException();
        public int IndexOf(int item, int index, int count, IEqualityComparer<int>? comparer) => throw new NotSupportedException();
        public int LastIndexOf(int item, int index, int count, IEqualityComparer<int>? comparer) => throw new NotSupportedException();
        public IImmutableList<int> Add(int value) => throw new NotSupportedException();
        public IImmutableList<int> AddRange(IEnumerable<int> items) => throw new NotSupportedException();
        public IImmutableList<int> Insert(int index, int value) => throw new NotSupportedException();
        public IImmutableList<int> InsertRange(int index, IEnumerable<int> items) => throw new NotSupportedException();
        public IImmutableList<int> Remove(int value, IEqualityComparer<int>? comparer) => throw new NotSupportedException();
        public IImmutableList<int> RemoveAll(Predicate<int> match) => throw new NotSupportedException();
        public IImmutableList<int> RemoveRange(IEnumerable<int> items, IEqualityComparer<int>? comparer) => throw new NotSupportedException();
        public IImmutableList<int> RemoveRange(int index, int count) => throw new NotSupportedException();
        public IImmutableList<int> RemoveAt(int index) => throw new NotSupportedException();
        public IImmutableList<int> SetItem(int index, int value) => throw new NotSupportedException();
        public IImmutableList<int> Replace(int oldValue, int newValue, IEqualityComparer<int>? comparer) => throw new NotSupportedException();
    }
    private sealed class RejectResolver : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => throw new InvalidOperationException("builtin must not discover object metadata"); }
    private sealed class InterfaceConverter : XmlConverter<IImmutableList<int>>
    {
        internal int Reads;
        public override IImmutableList<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return ImmutableList.Create(99); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, IImmutableList<int> value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class ConcreteConverter : XmlConverter<ImmutableList<int>>
    {
        internal int Reads;
        public override ImmutableList<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; throw new InvalidOperationException("wrong declared converter"); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ImmutableList<int> value, XmlSerializerOptions options) => throw new InvalidOperationException("wrong declared converter");
    }
    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, FailAt; internal bool FailWrite; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("child conversion");
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; if (Reads == FailAt) throw Failure; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { if (FailWrite) throw Failure; OnWrite?.Invoke(); writer.WriteValue(value); }
    }
}

[XmlRoot("Envelope")]
public sealed class ImmutableListInterfaceEnvelope
{
    public IImmutableList<int>? Values { get; set; } = ImmutableList.Create(42);
    public IImmutableList<string?>? Text { get; set; }
    public IImmutableList<int?>? Numbers { get; set; }
    public IImmutableList<ImmutableListInterfaceLeaf>? Leaves { get; set; }
    public IImmutableList<IImmutableList<int>?>? Nested { get; set; }
}
public sealed class ImmutableListInterfaceLeaf { public int N { get; set; } }
[XmlSerializable(typeof(ImmutableListInterfaceEnvelope))]
public partial class ImmutableListInterfaceDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)] [XmlSerializable(typeof(ImmutableListInterfaceEnvelope))]
public partial class ImmutableListInterfaceMetadataContext : XmlSerializerContext;
