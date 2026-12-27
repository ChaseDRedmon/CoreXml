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

public sealed class ImmutableListInterfaceTests
{
    private const string Root = "IImmutableList";
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static void Values(IImmutableList<int> value) { value.ShouldBeOfType<ImmutableList<int>>(); value.ToArray().ShouldBe(new[] { 3, 1, 3 }); }

    [Test]
    public void Declared_interface_roots_and_members_read_native_lists_with_preserved_presence_and_order()
    {
        const string items = "<Item>3</Item><Item>1</Item><Item>3</Item>";
        string xml = $"<{Root}>{items}</{Root}>";
        var noDiscovery = new XmlSerializerOptions { TypeInfoResolver = new RejectResolver() };
        var a = S.Deserialize<IImmutableList<int>>(xml, noDiscovery)!; Values(a);
        Values(S.Deserialize(xml, typeof(IImmutableList<int>), noDiscovery).ShouldBeOfType<ImmutableList<int>>());
        XElement.Parse(S.Serialize<IImmutableList<int>>(a, noDiscovery)).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 1, 3 });
        XElement.Parse(S.Serialize(a, typeof(IImmutableList<int>), noDiscovery)).Name.LocalName.ShouldBe(Root);
        a.Add(9).ToArray().ShouldBe(new[] { 3, 1, 3, 9 }); Values(a);
        var rootInfo = new XmlTypeInfo<IImmutableList<int>>(Root, () => throw new InvalidOperationException("collection object factory must not run"), []);
        Values(S.Deserialize(xml, noDiscovery, rootInfo)!);
        S.Deserialize<IImmutableList<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", noDiscovery).ShouldBeNull();
        foreach (string empty in new[] { $"<{Root}/>", $"<{Root}></{Root}>" }) S.Deserialize<IImmutableList<int>>(empty, noDiscovery).ShouldBeSameAs(ImmutableList<int>.Empty);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableList<int>>($"<{Root} xmlns:i='{Xsi}'><Item i:nil='true'/></{Root}>", noDiscovery));
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableListInterfaceEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableListInterfaceEnvelope>("Envelope", static () => new(), reflection.Properties);
        string wrapper = "<Envelope><Values>" + items + "</Values></Envelope>";
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableListInterfaceDefaultContext.Default.ImmutableListInterfaceEnvelope, ImmutableListInterfaceMetadataContext.Default.ImmutableListInterfaceEnvelope })
        {
            var options = new XmlSerializerOptions();
            var first = S.Deserialize(wrapper, options, info).ShouldBeOfType<ImmutableListInterfaceEnvelope>(); Values(first.Values!);
            var second = S.Deserialize(wrapper.AsSpan(), options, info).ShouldBeOfType<ImmutableListInterfaceEnvelope>(); Values(second.Values!); second.Values.ShouldNotBeSameAs(first.Values);
            Values(S.Deserialize(Encoding.UTF8.GetBytes(wrapper).AsSpan(), options, info).ShouldBeOfType<ImmutableListInterfaceEnvelope>().Values!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wrapper)); Values(S.Deserialize(input, options, info).ShouldBeOfType<ImmutableListInterfaceEnvelope>().Values!); input.CanRead.ShouldBeTrue();
            using var output = new MemoryStream(); S.Serialize(output, first, options, info); output.CanWrite.ShouldBeTrue();
            XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Element("Values")!.Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 1, 3 });
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableListInterfaceDefaultContext.Default, ImmutableListInterfaceMetadataContext.Default })
        {
            const string fixture = "<Envelope xmlns:i='http://www.w3.org/2001/XMLSchema-instance'><Values><Item>3</Item><Item>1</Item><Item>3</Item></Values><Text><Item>a</Item><Item i:nil='true'/><Item/><Item>a</Item></Text><Numbers><Item>4</Item><Item i:nil='true'/><Item>4</Item></Numbers><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item><Item>9</Item></Item><Item i:nil='true'/><Item/></Nested></Envelope>";
            var model = S.Deserialize<ImmutableListInterfaceEnvelope>(fixture, context)!; Values(model.Values!);
            model.Text.ShouldBeOfType<ImmutableList<string?>>().ToArray().ShouldBe(new string?[] { "a", null, "", "a" });
            model.Numbers.ShouldBeOfType<ImmutableList<int?>>().ToArray().ShouldBe(new int?[] { 4, null, 4 });
            model.Leaves.ShouldBeOfType<ImmutableList<ImmutableListInterfaceLeaf>>().ShouldHaveSingleItem().N.ShouldBe(7); context.GetTypeInfo(typeof(ImmutableListInterfaceLeaf)).ShouldNotBeNull();
            model.Leaves![0].N = 11; (model.Leaves!).ShouldHaveSingleItem().N.ShouldBe(11); // immutable topology, mutable referenced leaf
            var nested = model.Nested.ShouldBeOfType<ImmutableList<IImmutableList<int>?>>();
            nested[0].ShouldBeOfType<ImmutableList<int>>().ToArray().ShouldBe(new[] { 8, 9 }); nested[1].ShouldBeNull(); nested[2].ShouldBeSameAs(ImmutableList<int>.Empty);
            Values(S.Deserialize<ImmutableListInterfaceEnvelope>(S.SerializeToUtf8Bytes(model, context).AsSpan(), context)!.Values!);
            (S.Deserialize<ImmutableListInterfaceEnvelope>("<Envelope/>", context)!.Values!).ShouldHaveSingleItem().ShouldBe(42);
            foreach (string empty in new[] { "<Values/>", "<Values></Values>" }) S.Deserialize<ImmutableListInterfaceEnvelope>("<Envelope>" + empty + "</Envelope>", context)!.Values.ShouldBeSameAs(ImmutableList<int>.Empty);
            S.Deserialize<ImmutableListInterfaceEnvelope>($"<Envelope xmlns:i='{Xsi}'><Values i:nil='true'/></Envelope>", context)!.Values.ShouldBeNull();
            S.Deserialize<IImmutableList<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", context).ShouldBeNull(); Values(S.Deserialize<IImmutableList<int>>(xml, context)!);
        }
        var whole = new InterfaceConverter(); var concrete = new ConcreteConverter(); var opts = new XmlSerializerOptions(); opts.Converters.Add(concrete); opts.Converters.Add(whole);
        (S.Deserialize<IImmutableList<int>>($"<{Root}>opaque</{Root}>", opts)!).ShouldHaveSingleItem().ShouldBe(99); whole.Reads.ShouldBe(1); concrete.Reads.ShouldBe(0);
        S.Serialize<IImmutableList<int>>(a, opts).ShouldBe($"<{Root}>opaque</{Root}>");
        S.Deserialize<IImmutableList<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", opts).ShouldBeNull(); whole.Reads.ShouldBe(1);
        var underlyingOnly = new XmlSerializerOptions(); underlyingOnly.Converters.Add(concrete); Values(S.Deserialize<IImmutableList<int>>(xml, underlyingOnly)!); concrete.Reads.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo(typeof(IImmutableList<int>), Root, null, [], "", null, null, _ => { }, null));
        var inspect = typeof(S).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        var shape = inspect.Invoke(null, [typeof(IImmutableList<int>)])!;
        var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var stage = create().ShouldBeOfType<List<int>>(); create().ShouldNotBeSameAs(stage); stage.Add(7);
        var finished = complete(stage).ShouldBeOfType<ImmutableList<int>>(); stage.Add(8); finished.ToArray().ShouldBe(new[] { 7 });
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var results = new IImmutableList<int>[12];
        Parallel.For(0, results.Length, i => results[i] = S.Deserialize<IImmutableList<int>>($"<{Root}><Item>{i}</Item></{Root}>", shared)!);
        for (int i = 0; i < results.Length; i++) results[i].ShouldHaveSingleItem().ShouldBe(i);
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(12);
    }

    [Test]
    public void Supplied_interface_enumerators_and_read_failures_follow_existing_engine_effects()
    {
        var probe = new ProbeList();
        using var output = new MemoryStream(); S.Serialize<IImmutableList<int>>(output, probe); output.CanWrite.ShouldBeTrue();
        XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 1, 3 });
        ((probe.Acquires, probe.Moves, probe.Currents, probe.Disposes)).ShouldBe((1, 4, 3, 1));
        foreach (bool current in new[] { false, true })
        {
            var failed = new ProbeList { FailCurrent = current, FailMove = !current };
            using var sink = new MemoryStream(); var options = new XmlSerializerOptions();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize<IImmutableList<int>>(sink, failed, options)).ShouldBeSameAs(failed.Primary);
            sink.CanWrite.ShouldBeTrue(); options.IsReadOnly.ShouldBeTrue(); failed.Acquires.ShouldBe(1); failed.Disposes.ShouldBe(1);
        }
        var converterProbe = new ProbeList(); var writeChild = new IntConverter { FailWrite = true }; var writeOptions = new XmlSerializerOptions(); writeOptions.Converters.Add(writeChild);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize<IImmutableList<int>>(converterProbe, writeOptions)).ShouldBeSameAs(writeChild.Failure); converterProbe.Disposes.ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new ProbeList()));
        foreach (string other in new[] { "<IImmutableDictionary/>", $"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>" }) ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<IImmutableDictionary<int, int>>(other));
        foreach (bool primary in new[] { false, true })
        {
            var failed = new ProbeList { FailCurrent = primary, FailDispose = true };
            // Existing foreach finally can mask a Current failure. This admission does NOT change that policy.
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize<IImmutableList<int>>(failed)).ShouldBeSameAs(failed.Cleanup); failed.Disposes.ShouldBe(1);
        }
        var child = new IntConverter(); var optionsRead = new XmlSerializerOptions(); optionsRead.Converters.Add(child);
        var assigned = new List<IImmutableList<int>>();
        var info = new XmlTypeInfo<ImmutableListInterfaceEnvelope>("Envelope", static () => new(), [new XmlPropertyInfo("Values", typeof(IImmutableList<int>), _ => null, (_, v) => assigned.Add(v.ShouldBeOfType<ImmutableList<int>>()))]);
        const string prefix = "<Envelope><Values><Item>3</Item><Item>1</Item><Item>3</Item>";
        S.Deserialize(prefix + "</Values></Envelope>", optionsRead, info); Values(assigned.ShouldHaveSingleItem()); child.Reads.ShouldBe(3);
        assigned.Clear(); child.Reads = 0; child.FailAt = 2;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize(prefix + "</Values></Envelope>", optionsRead, info)).ShouldBeSameAs(child.Failure); assigned.ShouldBeEmpty();
        child.FailAt = 0; child.Reads = 0; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix, optionsRead, info)); assigned.ShouldBeEmpty();
        child.Reads = 0; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix + "</Values></Envelope><extra/>", optionsRead, info)); Values(assigned.ShouldHaveSingleItem());
        var getter = new ImmutableListInterfaceEnvelope();
        var getterInfo = new XmlTypeInfo<ImmutableListInterfaceEnvelope>("Envelope", () => getter, [new XmlPropertyInfo("Values", typeof(IImmutableList<int>), o => getter.Values, null)]);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(prefix + "</Values></Envelope>", new XmlSerializerOptions(), getterInfo)); (getter.Values!).ShouldHaveSingleItem().ShouldBe(42);
        var source = (IImmutableList<int>)ImmutableList.Create(3, 1, 3); var original = source; var changingOptions = new XmlSerializerOptions(); changingOptions.Converters.Add(new IntConverter { OnWrite = () => source = ImmutableList.Create(99) });
        XElement.Parse(S.Serialize<IImmutableList<int>>(source, changingOptions)).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 1, 3 }); Values(original); source.ShouldHaveSingleItem().ShouldBe(99);
        string wire = $"<{Root}><Item>3</Item><Item>1</Item><Item>3</Item></{Root}>";
        Values(S.Deserialize<IImmutableList<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableList<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableList<IImmutableList<int>>>($"<{Root}><Item><Item>1</Item></Item></{Root}>", new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { $"<{Root} xmlns='urn:wrong'/>", $"<{Root} bad='1'/>", $"<{Root}><x:Item xmlns:x='urn:wrong'>1</x:Item></{Root}>", $"<{Root}><Item>&#0;</Item></{Root}>", wire + "<extra/>", $"<{Root}><Item>3</Item>", $"<{Root} xmlns:i='{Xsi}' i:nil='true'>bad</{Root}>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad)); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableList<int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); input.CanRead.ShouldBeTrue();
        }
        string dtd = $"<!DOCTYPE {Root} [<!ENTITY e '3'>]><{Root}><Item>&e;</Item></{Root}>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableList<int>>(dtd)); (S.Deserialize<IImmutableList<int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!).ShouldHaveSingleItem().ShouldBe(3);
        foreach (string external in new[] { $"<!DOCTYPE {Root} SYSTEM 'urn:blocked'><{Root}/>", $"<!DOCTYPE {Root} [<!ENTITY e SYSTEM 'urn:blocked'>]><{Root}><Item>&e;</Item></{Root}>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableList<int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableList<string>>($"<!DOCTYPE {Root} [<!ENTITY e 'abc'>]><{Root}><Item>&e;</Item></{Root}>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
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
        public override IImmutableList<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return ImmutableList.Create(99); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, IImmutableList<int> value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class ConcreteConverter : XmlConverter<ImmutableList<int>>
    {
        internal int Reads;
        public override ImmutableList<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; throw new InvalidOperationException("wrong declared converter"); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableList<int> value, XmlSerializerOptions options) => throw new InvalidOperationException("wrong declared converter");
    }
    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, FailAt; internal bool FailWrite; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("child conversion");
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; if (Reads == FailAt) throw Failure; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { if (FailWrite) throw Failure; OnWrite?.Invoke(); writer.WriteValue(value); }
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
