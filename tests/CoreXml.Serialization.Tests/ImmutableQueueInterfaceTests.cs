using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ImmutableQueueInterfaceTests
{
    private const string Root = "IImmutableQueue";
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static void Values(IImmutableQueue<int> value) { value.ShouldBeOfType<ImmutableQueue<int>>(); value.ToArray().ShouldBe(new[] { 3, 1, 3 }); }

    [Test]
    public void Declared_interface_roots_and_members_read_native_queues_with_preserved_presence_and_order()
    {
        const string items = "<Item>3</Item><Item>1</Item><Item>3</Item>";
        string xml = $"<{Root}>{items}</{Root}>";
        var noDiscovery = new XmlSerializerOptions { TypeInfoResolver = new RejectResolver() };
        var a = S.Deserialize<IImmutableQueue<int>>(xml, noDiscovery)!;
        var native = a.ShouldBeOfType<ImmutableQueue<int>>();
        var reverseCache = typeof(ImmutableQueue<int>).GetField("_backwardsReversed", BindingFlags.Instance | BindingFlags.NonPublic)!;
        reverseCache.GetValue(native).ShouldBeNull(); // private representation probe, before ANY result enumeration
        XElement.Parse(S.Serialize<IImmutableQueue<int>>(a, noDiscovery)).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 1, 3 });
        var cached = reverseCache.GetValue(native); cached.ShouldNotBeNull();
        S.Serialize<IImmutableQueue<int>>(a, noDiscovery); reverseCache.GetValue(native).ShouldBeSameAs(cached);
        a.Peek().ShouldBe(3); a.Dequeue().Peek().ShouldBe(1); a.Dequeue().Dequeue().Peek().ShouldBe(3);
        a.Dequeue().Dequeue().Dequeue().ShouldBeSameAs(ImmutableQueue<int>.Empty); Values(a);
        typeof(IImmutableQueue<object>).IsAssignableFrom(typeof(IImmutableQueue<string>)).ShouldBeFalse(); // native invariant interface
        Values(S.Deserialize(xml, typeof(IImmutableQueue<int>), noDiscovery).ShouldBeOfType<ImmutableQueue<int>>());
        XElement.Parse(S.Serialize<IImmutableQueue<int>>(a, noDiscovery)).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 1, 3 });
        XElement.Parse(S.Serialize(a, typeof(IImmutableQueue<int>), noDiscovery)).Name.LocalName.ShouldBe(Root);
        a.Enqueue(9).ToArray().ShouldBe(new[] { 3, 1, 3, 9 }); Values(a);
        var rootInfo = new XmlTypeInfo<IImmutableQueue<int>>(Root, () => throw new InvalidOperationException("collection object factory must not run"), []);
        Values(S.Deserialize(xml, noDiscovery, rootInfo)!);
        S.Deserialize<IImmutableQueue<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", noDiscovery).ShouldBeNull();
        foreach (string empty in new[] { $"<{Root}/>", $"<{Root}></{Root}>" }) S.Deserialize<IImmutableQueue<int>>(empty, noDiscovery).ShouldBeSameAs(ImmutableQueue<int>.Empty);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<int>>($"<{Root} xmlns:i='{Xsi}'><Item i:nil='true'/></{Root}>", noDiscovery));
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableQueueInterfaceEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableQueueInterfaceEnvelope>("Envelope", static () => new(), reflection.Properties);
        string wrapper = "<Envelope><Values>" + items + "</Values></Envelope>";
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableQueueInterfaceDefaultContext.Default.ImmutableQueueInterfaceEnvelope, ImmutableQueueInterfaceMetadataContext.Default.ImmutableQueueInterfaceEnvelope })
        {
            var options = new XmlSerializerOptions();
            var first = S.Deserialize(wrapper, options, info).ShouldBeOfType<ImmutableQueueInterfaceEnvelope>(); Values(first.Values!);
            var second = S.Deserialize(wrapper.AsSpan(), options, info).ShouldBeOfType<ImmutableQueueInterfaceEnvelope>(); Values(second.Values!); second.Values.ShouldNotBeSameAs(first.Values);
            Values(S.Deserialize(Encoding.UTF8.GetBytes(wrapper).AsSpan(), options, info).ShouldBeOfType<ImmutableQueueInterfaceEnvelope>().Values!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wrapper)); Values(S.Deserialize(input, options, info).ShouldBeOfType<ImmutableQueueInterfaceEnvelope>().Values!); input.CanRead.ShouldBeTrue();
            using var output = new MemoryStream(); S.Serialize(output, first, options, info); output.CanWrite.ShouldBeTrue();
            XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Element("Values")!.Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 1, 3 });
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableQueueInterfaceDefaultContext.Default, ImmutableQueueInterfaceMetadataContext.Default })
        {
            const string fixture = "<Envelope xmlns:i='http://www.w3.org/2001/XMLSchema-instance'><Values><Item>3</Item><Item>1</Item><Item>3</Item></Values><Text><Item>a</Item><Item i:nil='true'/><Item/><Item>a</Item></Text><Numbers><Item>4</Item><Item i:nil='true'/><Item>4</Item></Numbers><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item><Item>9</Item></Item><Item i:nil='true'/><Item/></Nested></Envelope>";
            var model = S.Deserialize<ImmutableQueueInterfaceEnvelope>(fixture, context)!; Values(model.Values!);
            model.Text.ShouldBeOfType<ImmutableQueue<string?>>().ToArray().ShouldBe(new string?[] { "a", null, "", "a" });
            model.Numbers.ShouldBeOfType<ImmutableQueue<int?>>().ToArray().ShouldBe(new int?[] { 4, null, 4 });
            model.Leaves.ShouldBeOfType<ImmutableQueue<ImmutableQueueInterfaceLeaf>>().ShouldHaveSingleItem().N.ShouldBe(7); context.GetTypeInfo(typeof(ImmutableQueueInterfaceLeaf)).ShouldNotBeNull();
            model.Leaves!.Peek().N = 11; (model.Leaves!).ShouldHaveSingleItem().N.ShouldBe(11); // immutable topology, mutable referenced leaf
            var nested = model.Nested.ShouldBeOfType<ImmutableQueue<IImmutableQueue<int>?>>().ToArray();
            nested[0].ShouldBeOfType<ImmutableQueue<int>>().ToArray().ShouldBe(new[] { 8, 9 }); nested[1].ShouldBeNull(); nested[2].ShouldBeSameAs(ImmutableQueue<int>.Empty);
            Values(S.Deserialize<ImmutableQueueInterfaceEnvelope>(S.SerializeToUtf8Bytes(model, context).AsSpan(), context)!.Values!);
            (S.Deserialize<ImmutableQueueInterfaceEnvelope>("<Envelope/>", context)!.Values!).ShouldHaveSingleItem().ShouldBe(42);
            foreach (string empty in new[] { "<Values/>", "<Values></Values>" }) S.Deserialize<ImmutableQueueInterfaceEnvelope>("<Envelope>" + empty + "</Envelope>", context)!.Values.ShouldBeSameAs(ImmutableQueue<int>.Empty);
            S.Deserialize<ImmutableQueueInterfaceEnvelope>($"<Envelope xmlns:i='{Xsi}'><Values i:nil='true'/></Envelope>", context)!.Values.ShouldBeNull();
            S.Deserialize<IImmutableQueue<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", context).ShouldBeNull(); Values(S.Deserialize<IImmutableQueue<int>>(xml, context)!);
        }
        var whole = new InterfaceConverter(); var concrete = new ConcreteConverter(); var opts = new XmlSerializerOptions(); opts.Converters.Add(concrete); opts.Converters.Add(whole);
        (S.Deserialize<IImmutableQueue<int>>($"<{Root}>opaque</{Root}>", opts)!).ShouldHaveSingleItem().ShouldBe(99); whole.Reads.ShouldBe(1); concrete.Reads.ShouldBe(0);
        S.Serialize<IImmutableQueue<int>>(a, opts).ShouldBe($"<{Root}>opaque</{Root}>");
        S.Deserialize<IImmutableQueue<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", opts).ShouldBeNull(); whole.Reads.ShouldBe(1);
        var underlyingOnly = new XmlSerializerOptions(); underlyingOnly.Converters.Add(concrete); Values(S.Deserialize<IImmutableQueue<int>>(xml, underlyingOnly)!); concrete.Reads.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo(typeof(IImmutableQueue<int>), Root, null, [], "", null, null, _ => { }, null));
        var inspect = typeof(S).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        var shape = inspect.Invoke(null, [typeof(IImmutableQueue<int>)])!;
        var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var stage = create().ShouldBeOfType<List<int>>(); create().ShouldNotBeSameAs(stage); stage.Add(7);
        var finished = complete(stage).ShouldBeOfType<ImmutableQueue<int>>(); stage.Add(8); finished.ToArray().ShouldBe(new[] { 7 });
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var results = new IImmutableQueue<int>[12];
        Parallel.For(0, results.Length, i => results[i] = S.Deserialize<IImmutableQueue<int>>($"<{Root}><Item>{i}</Item></{Root}>", shared)!);
        for (int i = 0; i < results.Length; i++) results[i].ShouldHaveSingleItem().ShouldBe(i);
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(12);
    }

    [Test]
    public void Supplied_interface_enumerators_and_read_failures_follow_existing_engine_effects()
    {
        var probe = new ProbeQueue();
        using var output = new MemoryStream(); S.Serialize<IImmutableQueue<int>>(output, probe); output.CanWrite.ShouldBeTrue();
        XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 1, 3 });
        ((probe.Acquires, probe.Moves, probe.Currents, probe.Disposes)).ShouldBe((1, 4, 3, 1));
        var acquisition = new ProbeQueue { FailAcquire = true };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize<IImmutableQueue<int>>(acquisition)).ShouldBeSameAs(acquisition.Primary);
        acquisition.Acquires.ShouldBe(1); acquisition.Disposes.ShouldBe(0);
        foreach (bool current in new[] { false, true })
        {
            var failed = new ProbeQueue { FailCurrent = current, FailMove = !current };
            using var sink = new MemoryStream(); var options = new XmlSerializerOptions();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize<IImmutableQueue<int>>(sink, failed, options)).ShouldBeSameAs(failed.Primary);
            sink.CanWrite.ShouldBeTrue(); options.IsReadOnly.ShouldBeTrue(); failed.Acquires.ShouldBe(1); failed.Disposes.ShouldBe(1);
        }
        var converterProbe = new ProbeQueue(); var writeChild = new IntConverter { FailWrite = true }; var writeOptions = new XmlSerializerOptions(); writeOptions.Converters.Add(writeChild);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize<IImmutableQueue<int>>(converterProbe, writeOptions)).ShouldBeSameAs(writeChild.Failure); converterProbe.Disposes.ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new ProbeQueue()));
        foreach (string other in new[] { "<IImmutableDictionary/>", $"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>" }) ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<IImmutableDictionary<int, int>>(other));
        foreach (bool primary in new[] { false, true })
        {
            var failed = new ProbeQueue { FailCurrent = primary, FailDispose = true };
            // Existing foreach finally can mask a Current failure. This admission does NOT change that policy.
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize<IImmutableQueue<int>>(failed)).ShouldBeSameAs(failed.Cleanup); failed.Disposes.ShouldBe(1);
        }
        var child = new IntConverter(); var optionsRead = new XmlSerializerOptions(); optionsRead.Converters.Add(child);
        var assigned = new List<IImmutableQueue<int>>();
        var info = new XmlTypeInfo<ImmutableQueueInterfaceEnvelope>("Envelope", static () => new(), [new XmlPropertyInfo("Values", typeof(IImmutableQueue<int>), _ => null, (_, v) => assigned.Add(v.ShouldBeOfType<ImmutableQueue<int>>()))]);
        const string prefix = "<Envelope><Values><Item>3</Item><Item>1</Item><Item>3</Item>";
        S.Deserialize(prefix + "</Values></Envelope>", optionsRead, info); Values(assigned.ShouldHaveSingleItem()); child.Reads.ShouldBe(3);
        assigned.Clear(); child.Reads = 0; child.FailAt = 2;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize(prefix + "</Values></Envelope>", optionsRead, info)).ShouldBeSameAs(child.Failure); assigned.ShouldBeEmpty();
        child.FailAt = 0; child.Reads = 0; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix, optionsRead, info)); assigned.ShouldBeEmpty();
        child.Reads = 0; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix + "</Values></Envelope><extra/>", optionsRead, info)); Values(assigned.ShouldHaveSingleItem());
        var getter = new ImmutableQueueInterfaceEnvelope();
        var getterInfo = new XmlTypeInfo<ImmutableQueueInterfaceEnvelope>("Envelope", () => getter, [new XmlPropertyInfo("Values", typeof(IImmutableQueue<int>), o => getter.Values, null)]);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(prefix + "</Values></Envelope>", new XmlSerializerOptions(), getterInfo)); (getter.Values!).ShouldHaveSingleItem().ShouldBe(42);
        var source = (IImmutableQueue<int>)ImmutableQueue.Create(3, 1, 3); var original = source; var changingOptions = new XmlSerializerOptions(); changingOptions.Converters.Add(new IntConverter { OnWrite = () => source = ImmutableQueue.Create(99) });
        XElement.Parse(S.Serialize<IImmutableQueue<int>>(source, changingOptions)).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 1, 3 }); Values(original); source.ShouldHaveSingleItem().ShouldBe(99);
        string wire = $"<{Root}><Item>3</Item><Item>1</Item><Item>3</Item></{Root}>";
        Values(S.Deserialize<IImmutableQueue<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<IImmutableQueue<int>>>($"<{Root}><Item><Item>1</Item></Item></{Root}>", new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { $"<{Root} xmlns='urn:wrong'/>", $"<{Root} bad='1'/>", $"<{Root}><x:Item xmlns:x='urn:wrong'>1</x:Item></{Root}>", $"<{Root}><Item>&#0;</Item></{Root}>", wire + "<extra/>", $"<{Root}><Item>3</Item>", $"<{Root} xmlns:i='{Xsi}' i:nil='true'>bad</{Root}>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad)); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); input.CanRead.ShouldBeTrue();
        }
        string dtd = $"<!DOCTYPE {Root} [<!ENTITY e '3'>]><{Root}><Item>&e;</Item></{Root}>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<int>>(dtd)); (S.Deserialize<IImmutableQueue<int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!).ShouldHaveSingleItem().ShouldBe(3);
        foreach (string external in new[] { $"<!DOCTYPE {Root} SYSTEM 'urn:blocked'><{Root}/>", $"<!DOCTYPE {Root} [<!ENTITY e SYSTEM 'urn:blocked'>]><{Root}><Item>&e;</Item></{Root}>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableQueue<string>>($"<!DOCTYPE {Root} [<!ENTITY e 'abc'>]><{Root}><Item>&e;</Item></{Root}>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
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
        public override IImmutableQueue<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return ImmutableQueue.Create(99); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, IImmutableQueue<int> value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class ConcreteConverter : XmlConverter<ImmutableQueue<int>>
    {
        internal int Reads;
        public override ImmutableQueue<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; throw new InvalidOperationException("wrong declared converter"); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableQueue<int> value, XmlSerializerOptions options) => throw new InvalidOperationException("wrong declared converter");
    }
    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, FailAt; internal bool FailWrite; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("child conversion");
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; if (Reads == FailAt) throw Failure; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { if (FailWrite) throw Failure; OnWrite?.Invoke(); writer.WriteValue(value); }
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
