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

public sealed class ImmutableQueueInterfaceTests
{
    private const string Root = "IImmutableQueue";
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static void Values(IImmutableQueue<int> value) { Assert.IsType<ImmutableQueue<int>>(value); Assert.Equal(new[] { 3, 1, 3 }, value.ToArray()); }

    [Fact]
    public void Declared_interface_roots_and_members_read_native_queues_with_preserved_presence_and_order()
    {
        const string items = "<Item>3</Item><Item>1</Item><Item>3</Item>";
        string xml = $"<{Root}>{items}</{Root}>";
        var noDiscovery = new XmlSerializerOptions { TypeInfoResolver = new RejectResolver() };
        var a = S.Deserialize<IImmutableQueue<int>>(xml, noDiscovery)!;
        var native = Assert.IsType<ImmutableQueue<int>>(a);
        var reverseCache = typeof(ImmutableQueue<int>).GetField("_backwardsReversed", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Null(reverseCache.GetValue(native)); // private representation probe, before ANY result enumeration
        Assert.Equal(new[] { 3, 1, 3 }, XElement.Parse(S.Serialize<IImmutableQueue<int>>(a, noDiscovery)).Elements("Item").Select(e => (int)e));
        var cached = reverseCache.GetValue(native); Assert.NotNull(cached);
        S.Serialize<IImmutableQueue<int>>(a, noDiscovery); Assert.Same(cached, reverseCache.GetValue(native));
        Assert.Equal(3, a.Peek()); Assert.Equal(1, a.Dequeue().Peek()); Assert.Equal(3, a.Dequeue().Dequeue().Peek());
        Assert.Same(ImmutableQueue<int>.Empty, a.Dequeue().Dequeue().Dequeue()); Values(a);
        Assert.False(typeof(IImmutableQueue<object>).IsAssignableFrom(typeof(IImmutableQueue<string>))); // native invariant interface
        Values(Assert.IsType<ImmutableQueue<int>>(S.Deserialize(xml, typeof(IImmutableQueue<int>), noDiscovery)));
        Assert.Equal(new[] { 3, 1, 3 }, XElement.Parse(S.Serialize<IImmutableQueue<int>>(a, noDiscovery)).Elements("Item").Select(e => (int)e));
        Assert.Equal(Root, XElement.Parse(S.Serialize(a, typeof(IImmutableQueue<int>), noDiscovery)).Name.LocalName);
        Assert.Equal(new[] { 3, 1, 3, 9 }, a.Enqueue(9).ToArray()); Values(a);
        var rootInfo = new XmlTypeInfo<IImmutableQueue<int>>(Root, () => throw new InvalidOperationException("collection object factory must not run"), []);
        Values(S.Deserialize(xml, noDiscovery, rootInfo)!);
        Assert.Null(S.Deserialize<IImmutableQueue<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", noDiscovery));
        foreach (string empty in new[] { $"<{Root}/>", $"<{Root}></{Root}>" }) Assert.Same(ImmutableQueue<int>.Empty, S.Deserialize<IImmutableQueue<int>>(empty, noDiscovery));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<int>>($"<{Root} xmlns:i='{Xsi}'><Item i:nil='true'/></{Root}>", noDiscovery));
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableQueueInterfaceEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableQueueInterfaceEnvelope>("Envelope", static () => new(), reflection.Properties);
        string wrapper = "<Envelope><Values>" + items + "</Values></Envelope>";
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableQueueInterfaceDefaultContext.Default.ImmutableQueueInterfaceEnvelope, ImmutableQueueInterfaceMetadataContext.Default.ImmutableQueueInterfaceEnvelope })
        {
            var options = new XmlSerializerOptions();
            var first = Assert.IsType<ImmutableQueueInterfaceEnvelope>(S.Deserialize(wrapper, options, info)); Values(first.Values!);
            var second = Assert.IsType<ImmutableQueueInterfaceEnvelope>(S.Deserialize(wrapper.AsSpan(), options, info)); Values(second.Values!); Assert.NotSame(first.Values, second.Values);
            Values(Assert.IsType<ImmutableQueueInterfaceEnvelope>(S.Deserialize(Encoding.UTF8.GetBytes(wrapper).AsSpan(), options, info)).Values!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wrapper)); Values(Assert.IsType<ImmutableQueueInterfaceEnvelope>(S.Deserialize(input, options, info)).Values!); Assert.True(input.CanRead);
            using var output = new MemoryStream(); S.Serialize(output, first, options, info); Assert.True(output.CanWrite);
            Assert.Equal(new[] { 3, 1, 3 }, XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Element("Values")!.Elements("Item").Select(e => (int)e));
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableQueueInterfaceDefaultContext.Default, ImmutableQueueInterfaceMetadataContext.Default })
        {
            const string fixture = "<Envelope xmlns:i='http://www.w3.org/2001/XMLSchema-instance'><Values><Item>3</Item><Item>1</Item><Item>3</Item></Values><Text><Item>a</Item><Item i:nil='true'/><Item/><Item>a</Item></Text><Numbers><Item>4</Item><Item i:nil='true'/><Item>4</Item></Numbers><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item><Item>9</Item></Item><Item i:nil='true'/><Item/></Nested></Envelope>";
            var model = S.Deserialize<ImmutableQueueInterfaceEnvelope>(fixture, context)!; Values(model.Values!);
            Assert.Equal(new string?[] { "a", null, "", "a" }, Assert.IsType<ImmutableQueue<string?>>(model.Text).ToArray());
            Assert.Equal(new int?[] { 4, null, 4 }, Assert.IsType<ImmutableQueue<int?>>(model.Numbers).ToArray());
            Assert.Equal(7, Assert.Single(Assert.IsType<ImmutableQueue<ImmutableQueueInterfaceLeaf>>(model.Leaves)).N); Assert.NotNull(context.GetTypeInfo(typeof(ImmutableQueueInterfaceLeaf)));
            model.Leaves!.Peek().N = 11; Assert.Equal(11, Assert.Single(model.Leaves!).N); // immutable topology, mutable referenced leaf
            var nested = Assert.IsType<ImmutableQueue<IImmutableQueue<int>?>>(model.Nested).ToArray();
            Assert.Equal(new[] { 8, 9 }, Assert.IsType<ImmutableQueue<int>>(nested[0]).ToArray()); Assert.Null(nested[1]); Assert.Same(ImmutableQueue<int>.Empty, nested[2]);
            Values(S.Deserialize<ImmutableQueueInterfaceEnvelope>(S.SerializeToUtf8Bytes(model, context).AsSpan(), context)!.Values!);
            Assert.Equal(42, Assert.Single(S.Deserialize<ImmutableQueueInterfaceEnvelope>("<Envelope/>", context)!.Values!));
            foreach (string empty in new[] { "<Values/>", "<Values></Values>" }) Assert.Same(ImmutableQueue<int>.Empty, S.Deserialize<ImmutableQueueInterfaceEnvelope>("<Envelope>" + empty + "</Envelope>", context)!.Values);
            Assert.Null(S.Deserialize<ImmutableQueueInterfaceEnvelope>($"<Envelope xmlns:i='{Xsi}'><Values i:nil='true'/></Envelope>", context)!.Values);
            Assert.Null(S.Deserialize<IImmutableQueue<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", context)); Values(S.Deserialize<IImmutableQueue<int>>(xml, context)!);
        }
        var whole = new InterfaceConverter(); var concrete = new ConcreteConverter(); var opts = new XmlSerializerOptions(); opts.Converters.Add(concrete); opts.Converters.Add(whole);
        Assert.Equal(99, Assert.Single(S.Deserialize<IImmutableQueue<int>>($"<{Root}>opaque</{Root}>", opts)!)); Assert.Equal(1, whole.Reads); Assert.Equal(0, concrete.Reads);
        Assert.Equal($"<{Root}>opaque</{Root}>", S.Serialize<IImmutableQueue<int>>(a, opts));
        Assert.Null(S.Deserialize<IImmutableQueue<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", opts)); Assert.Equal(1, whole.Reads);
        var underlyingOnly = new XmlSerializerOptions(); underlyingOnly.Converters.Add(concrete); Values(S.Deserialize<IImmutableQueue<int>>(xml, underlyingOnly)!); Assert.Equal(0, concrete.Reads);
        Assert.Throws<NotSupportedException>(() => new XmlTypeInfo(typeof(IImmutableQueue<int>), Root, null, [], "", null, null, _ => { }, null));
        var inspect = typeof(S).Assembly.GetType("System.Text.Xml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        var shape = inspect.Invoke(null, [typeof(IImmutableQueue<int>)])!;
        var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var stage = Assert.IsType<List<int>>(create()); Assert.NotSame(stage, create()); stage.Add(7);
        var finished = Assert.IsType<ImmutableQueue<int>>(complete(stage)); stage.Add(8); Assert.Equal(new[] { 7 }, finished.ToArray());
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var results = new IImmutableQueue<int>[12];
        Parallel.For(0, results.Length, i => results[i] = S.Deserialize<IImmutableQueue<int>>($"<{Root}><Item>{i}</Item></{Root}>", shared)!);
        for (int i = 0; i < results.Length; i++) Assert.Equal(i, Assert.Single(results[i]));
        Assert.Equal(12, results.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Fact]
    public void Supplied_interface_enumerators_and_read_failures_follow_existing_engine_effects()
    {
        var probe = new ProbeQueue();
        using var output = new MemoryStream(); S.Serialize<IImmutableQueue<int>>(output, probe); Assert.True(output.CanWrite);
        Assert.Equal(new[] { 3, 1, 3 }, XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Elements("Item").Select(e => (int)e));
        Assert.Equal((1, 4, 3, 1), (probe.Acquires, probe.Moves, probe.Currents, probe.Disposes));
        var acquisition = new ProbeQueue { FailAcquire = true };
        Assert.Same(acquisition.Primary, Assert.Throws<InvalidOperationException>(() => S.Serialize<IImmutableQueue<int>>(acquisition)));
        Assert.Equal(1, acquisition.Acquires); Assert.Equal(0, acquisition.Disposes);
        foreach (bool current in new[] { false, true })
        {
            var failed = new ProbeQueue { FailCurrent = current, FailMove = !current };
            using var sink = new MemoryStream(); var options = new XmlSerializerOptions();
            Assert.Same(failed.Primary, Assert.Throws<InvalidOperationException>(() => S.Serialize<IImmutableQueue<int>>(sink, failed, options)));
            Assert.True(sink.CanWrite); Assert.True(options.IsReadOnly); Assert.Equal(1, failed.Acquires); Assert.Equal(1, failed.Disposes);
        }
        var converterProbe = new ProbeQueue(); var writeChild = new IntConverter { FailWrite = true }; var writeOptions = new XmlSerializerOptions(); writeOptions.Converters.Add(writeChild);
        Assert.Same(writeChild.Failure, Assert.Throws<InvalidOperationException>(() => S.Serialize<IImmutableQueue<int>>(converterProbe, writeOptions))); Assert.Equal(1, converterProbe.Disposes);
        Assert.Throws<NotSupportedException>(() => S.Serialize(new ProbeQueue()));
        foreach (string other in new[] { "<IImmutableDictionary/>", $"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>" }) Assert.Throws<NotSupportedException>(() => S.Deserialize<IImmutableDictionary<int, int>>(other));
        foreach (bool primary in new[] { false, true })
        {
            var failed = new ProbeQueue { FailCurrent = primary, FailDispose = true };
            // Existing foreach finally can mask a Current failure. This admission does NOT change that policy.
            Assert.Same(failed.Cleanup, Assert.Throws<IOException>(() => S.Serialize<IImmutableQueue<int>>(failed))); Assert.Equal(1, failed.Disposes);
        }
        var child = new IntConverter(); var optionsRead = new XmlSerializerOptions(); optionsRead.Converters.Add(child);
        var assigned = new List<IImmutableQueue<int>>();
        var info = new XmlTypeInfo<ImmutableQueueInterfaceEnvelope>("Envelope", static () => new(), [new XmlPropertyInfo("Values", typeof(IImmutableQueue<int>), _ => null, (_, v) => assigned.Add(Assert.IsType<ImmutableQueue<int>>(v)))]);
        const string prefix = "<Envelope><Values><Item>3</Item><Item>1</Item><Item>3</Item>";
        S.Deserialize(prefix + "</Values></Envelope>", optionsRead, info); Values(Assert.Single(assigned)); Assert.Equal(3, child.Reads);
        assigned.Clear(); child.Reads = 0; child.FailAt = 2;
        Assert.Same(child.Failure, Assert.Throws<InvalidOperationException>(() => S.Deserialize(prefix + "</Values></Envelope>", optionsRead, info))); Assert.Empty(assigned);
        child.FailAt = 0; child.Reads = 0; Assert.Throws<XmlProcessingException>(() => S.Deserialize(prefix, optionsRead, info)); Assert.Empty(assigned);
        child.Reads = 0; Assert.Throws<XmlProcessingException>(() => S.Deserialize(prefix + "</Values></Envelope><extra/>", optionsRead, info)); Values(Assert.Single(assigned));
        var getter = new ImmutableQueueInterfaceEnvelope();
        var getterInfo = new XmlTypeInfo<ImmutableQueueInterfaceEnvelope>("Envelope", () => getter, [new XmlPropertyInfo("Values", typeof(IImmutableQueue<int>), o => getter.Values, null)]);
        Assert.Throws<NotSupportedException>(() => S.Deserialize(prefix + "</Values></Envelope>", new XmlSerializerOptions(), getterInfo)); Assert.Equal(42, Assert.Single(getter.Values!));
        var source = (IImmutableQueue<int>)ImmutableQueue.Create(3, 1, 3); var original = source; var changingOptions = new XmlSerializerOptions(); changingOptions.Converters.Add(new IntConverter { OnWrite = () => source = ImmutableQueue.Create(99) });
        Assert.Equal(new[] { 3, 1, 3 }, XElement.Parse(S.Serialize<IImmutableQueue<int>>(source, changingOptions)).Elements("Item").Select(e => (int)e)); Values(original); Assert.Equal(99, Assert.Single(source));
        string wire = $"<{Root}><Item>3</Item><Item>1</Item><Item>3</Item></{Root}>";
        Values(S.Deserialize<IImmutableQueue<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<IImmutableQueue<int>>>($"<{Root}><Item><Item>1</Item></Item></{Root}>", new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { $"<{Root} xmlns='urn:wrong'/>", $"<{Root} bad='1'/>", $"<{Root}><x:Item xmlns:x='urn:wrong'>1</x:Item></{Root}>", $"<{Root}><Item>&#0;</Item></{Root}>", wire + "<extra/>", $"<{Root}><Item>3</Item>", $"<{Root} xmlns:i='{Xsi}' i:nil='true'>bad</{Root}>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad)); Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); Assert.True(input.CanRead);
        }
        string dtd = $"<!DOCTYPE {Root} [<!ENTITY e '3'>]><{Root}><Item>&e;</Item></{Root}>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<int>>(dtd)); Assert.Equal(3, Assert.Single(S.Deserialize<IImmutableQueue<int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!));
        foreach (string external in new[] { $"<!DOCTYPE {Root} SYSTEM 'urn:blocked'><{Root}/>", $"<!DOCTYPE {Root} [<!ENTITY e SYSTEM 'urn:blocked'>]><{Root}><Item>&e;</Item></{Root}>" })
            Assert.Contains("External XML entities and DTDs are not permitted.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString());
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<string>>($"<!DOCTYPE {Root} [<!ENTITY e 'abc'>]><{Root}><Item>&e;</Item></{Root}>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
    }

    private sealed class ProbeQueue : IImmutableQueue<int>
    {
        internal int Acquires, Moves, Currents, Disposes; internal bool FailMove, FailCurrent, FailDispose, FailAcquire;
        internal readonly InvalidOperationException Primary = new("enumeration fault"); internal readonly IOException Cleanup = new("enumerator disposal");
        public bool IsEmpty => throw new InvalidOperationException("IsEmpty probe");
        public IEnumerator<int> GetEnumerator() { Acquires++; if (FailAcquire) throw Primary; return new Cursor(this); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        private sealed class Cursor(ProbeQueue owner) : IEnumerator<int>
        {
            private int index = -1;
            public bool MoveNext() { owner.Moves++; if (owner.FailMove && index == 0) throw owner.Primary; return ++index < 3; }
            public int Current { get { owner.Currents++; if (owner.FailCurrent && index == 1) throw owner.Primary; return new[] { 3, 1, 3 }[index]; } }
            object IEnumerator.Current => Current;
            public void Reset() => throw new InvalidOperationException("Reset probe");
            public void Dispose() { owner.Disposes++; if (owner.FailDispose) throw owner.Cleanup; }
        }
        public IImmutableQueue<int> Clear() => throw new NotSupportedException();
        public int Peek() => throw new NotSupportedException();
        public IImmutableQueue<int> Enqueue(int value) => throw new NotSupportedException();
        public IImmutableQueue<int> Dequeue() => throw new NotSupportedException();
    }
    private sealed class RejectResolver : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => throw new InvalidOperationException("builtin must not discover object metadata"); }
    private sealed class InterfaceConverter : XmlConverter<IImmutableQueue<int>>
    {
        internal int Reads;
        public override IImmutableQueue<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return ImmutableQueue.Create(99); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, IImmutableQueue<int> value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class ConcreteConverter : XmlConverter<ImmutableQueue<int>>
    {
        internal int Reads;
        public override ImmutableQueue<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; throw new InvalidOperationException("wrong declared converter"); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ImmutableQueue<int> value, XmlSerializerOptions options) => throw new InvalidOperationException("wrong declared converter");
    }
    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, FailAt; internal bool FailWrite; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("child conversion");
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; if (Reads == FailAt) throw Failure; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { if (FailWrite) throw Failure; OnWrite?.Invoke(); writer.WriteValue(value); }
    }
}

[XmlRoot("Envelope")]
public sealed class ImmutableQueueInterfaceEnvelope
{
    public IImmutableQueue<int>? Values { get; set; } = ImmutableQueue.Create(42);
    public IImmutableQueue<string?>? Text { get; set; }
    public IImmutableQueue<int?>? Numbers { get; set; }
    public IImmutableQueue<ImmutableQueueInterfaceLeaf>? Leaves { get; set; }
    public IImmutableQueue<IImmutableQueue<int>?>? Nested { get; set; }
}
public sealed class ImmutableQueueInterfaceLeaf { public int N { get; set; } }
[XmlSerializable(typeof(ImmutableQueueInterfaceEnvelope))]
public partial class ImmutableQueueInterfaceDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)] [XmlSerializable(typeof(ImmutableQueueInterfaceEnvelope))]
public partial class ImmutableQueueInterfaceMetadataContext : XmlSerializerContext;
