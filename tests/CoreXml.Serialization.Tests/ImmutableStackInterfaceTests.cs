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

public sealed class ImmutableStackInterfaceTests
{
    private const string Root = "IImmutableStack";
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static void Values(IImmutableStack<int> value) { value.ShouldBeOfType<ImmutableStack<int>>(); value.ToArray().ShouldBe(new[] { 3, 2, 1 }); }

    [Test]
    public void Declared_interface_roots_and_members_read_native_stacks_with_Push_fold_and_presence()
    {
        const string items = "<Item>1</Item><Item>2</Item><Item>3</Item>";
        string xml = $"<{Root}>{items}</{Root}>";
        var noDiscovery = new XmlSerializerOptions { TypeInfoResolver = new RejectResolver() };
        var a = S.Deserialize<IImmutableStack<int>>(xml, noDiscovery)!;
        Values(a);
        a.Peek().ShouldBe(3); a.Pop().Peek().ShouldBe(2); a.Pop().Pop().Peek().ShouldBe(1);
        a.Pop().Pop().Pop().ShouldBeSameAs(ImmutableStack<int>.Empty); a.Clear().ShouldBeSameAs(ImmutableStack<int>.Empty); Values(a);
        var topFirst = S.Serialize<IImmutableStack<int>>(a, noDiscovery);
        XElement.Parse(topFirst).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 2, 1 });
        S.Deserialize<IImmutableStack<int>>(topFirst, noDiscovery)!.ToArray().ShouldBe(new[] { 1, 2, 3 }); // native Push-fold reverses AGAIN, not a roundtrip
        S.Deserialize<IImmutableStack<int>>($"<{Root}><Item>1</Item><Item>1</Item><Item>2</Item></{Root}>", noDiscovery)!.ToArray().ShouldBe(new[] { 2, 1, 1 });
        typeof(IImmutableStack<object>).IsAssignableFrom(typeof(IImmutableStack<string>)).ShouldBeFalse(); // native invariant interface
        Values(S.Deserialize(xml, typeof(IImmutableStack<int>), noDiscovery).ShouldBeOfType<ImmutableStack<int>>());
        XElement.Parse(S.Serialize<IImmutableStack<int>>(a, noDiscovery)).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 2, 1 });
        XElement.Parse(S.Serialize(a, typeof(IImmutableStack<int>), noDiscovery)).Name.LocalName.ShouldBe(Root);
        a.Push(9).ToArray().ShouldBe(new[] { 9, 3, 2, 1 }); Values(a);
        var rootInfo = new XmlTypeInfo<IImmutableStack<int>>(Root, () => throw new InvalidOperationException("collection object factory must not run"), []);
        Values(S.Deserialize(xml, noDiscovery, rootInfo)!);
        S.Deserialize<IImmutableStack<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", noDiscovery).ShouldBeNull();
        foreach (string empty in new[] { $"<{Root}/>", $"<{Root}></{Root}>" }) S.Deserialize<IImmutableStack<int>>(empty, noDiscovery).ShouldBeSameAs(ImmutableStack<int>.Empty);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableStack<int>>($"<{Root} xmlns:i='{Xsi}'><Item i:nil='true'/></{Root}>", noDiscovery));
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableStackInterfaceEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableStackInterfaceEnvelope>("Envelope", static () => new(), reflection.Properties);
        string wrapper = "<Envelope><Values>" + items + "</Values></Envelope>";
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableStackInterfaceDefaultContext.Default.ImmutableStackInterfaceEnvelope, ImmutableStackInterfaceMetadataContext.Default.ImmutableStackInterfaceEnvelope })
        {
            var options = new XmlSerializerOptions();
            var first = S.Deserialize(wrapper, options, info).ShouldBeOfType<ImmutableStackInterfaceEnvelope>(); Values(first.Values!);
            var second = S.Deserialize(wrapper.AsSpan(), options, info).ShouldBeOfType<ImmutableStackInterfaceEnvelope>(); Values(second.Values!); second.Values.ShouldNotBeSameAs(first.Values);
            Values(S.Deserialize(Encoding.UTF8.GetBytes(wrapper).AsSpan(), options, info).ShouldBeOfType<ImmutableStackInterfaceEnvelope>().Values!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wrapper)); Values(S.Deserialize(input, options, info).ShouldBeOfType<ImmutableStackInterfaceEnvelope>().Values!); input.CanRead.ShouldBeTrue();
            using var output = new MemoryStream(); S.Serialize(output, first, options, info); output.CanWrite.ShouldBeTrue();
            XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Element("Values")!.Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 2, 1 });
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableStackInterfaceDefaultContext.Default, ImmutableStackInterfaceMetadataContext.Default })
        {
            const string fixture = "<Envelope xmlns:i='http://www.w3.org/2001/XMLSchema-instance'><Values><Item>1</Item><Item>2</Item><Item>3</Item></Values><Text><Item>a</Item><Item i:nil='true'/><Item/><Item>b</Item></Text><Numbers><Item>4</Item><Item i:nil='true'/><Item>5</Item></Numbers><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item><Item>9</Item></Item><Item i:nil='true'/><Item/></Nested></Envelope>";
            var model = S.Deserialize<ImmutableStackInterfaceEnvelope>(fixture, context)!; Values(model.Values!);
            model.Text.ShouldBeOfType<ImmutableStack<string?>>().ToArray().ShouldBe(new string?[] { "b", "", null, "a" });
            model.Numbers.ShouldBeOfType<ImmutableStack<int?>>().ToArray().ShouldBe(new int?[] { 5, null, 4 });
            model.Leaves.ShouldBeOfType<ImmutableStack<ImmutableStackInterfaceLeaf>>().ShouldHaveSingleItem().N.ShouldBe(7); context.GetTypeInfo(typeof(ImmutableStackInterfaceLeaf)).ShouldNotBeNull();
            model.Leaves!.Peek().N = 11; (model.Leaves!).ShouldHaveSingleItem().N.ShouldBe(11); // immutable topology, mutable referenced leaf
            var nested = model.Nested.ShouldBeOfType<ImmutableStack<IImmutableStack<int>?>>().ToArray();
            nested[0].ShouldBeSameAs(ImmutableStack<int>.Empty); nested[1].ShouldBeNull(); nested[2].ShouldBeOfType<ImmutableStack<int>>().ToArray().ShouldBe(new[] { 9, 8 });
            var again = S.Deserialize<ImmutableStackInterfaceEnvelope>(S.SerializeToUtf8Bytes(model, context).AsSpan(), context)!;
            again.Values!.ToArray().ShouldBe(new[] { 1, 2, 3 });
            again.Nested!.Peek()!.ToArray().ShouldBe(new[] { 8, 9 }); // inner AND outer fold reverse on the second read
            (S.Deserialize<ImmutableStackInterfaceEnvelope>("<Envelope/>", context)!.Values!).ShouldHaveSingleItem().ShouldBe(42);
            foreach (string empty in new[] { "<Values/>", "<Values></Values>" }) S.Deserialize<ImmutableStackInterfaceEnvelope>("<Envelope>" + empty + "</Envelope>", context)!.Values.ShouldBeSameAs(ImmutableStack<int>.Empty);
            S.Deserialize<ImmutableStackInterfaceEnvelope>($"<Envelope xmlns:i='{Xsi}'><Values i:nil='true'/></Envelope>", context)!.Values.ShouldBeNull();
            S.Deserialize<IImmutableStack<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", context).ShouldBeNull(); Values(S.Deserialize<IImmutableStack<int>>(xml, context)!);
        }
        var whole = new InterfaceConverter(); var concrete = new ConcreteConverter(); var opts = new XmlSerializerOptions(); opts.Converters.Add(concrete); opts.Converters.Add(whole);
        (S.Deserialize<IImmutableStack<int>>($"<{Root}>opaque</{Root}>", opts)!).ShouldHaveSingleItem().ShouldBe(99); whole.Reads.ShouldBe(1); concrete.Reads.ShouldBe(0);
        S.Serialize<IImmutableStack<int>>(a, opts).ShouldBe($"<{Root}>opaque</{Root}>");
        S.Deserialize<IImmutableStack<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", opts).ShouldBeNull(); whole.Reads.ShouldBe(1);
        var underlyingOnly = new XmlSerializerOptions(); underlyingOnly.Converters.Add(concrete); Values(S.Deserialize<IImmutableStack<int>>(xml, underlyingOnly)!); concrete.Reads.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo(typeof(IImmutableStack<int>), Root, null, [], "", null, null, _ => { }, null));
        var inspect = typeof(S).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        var shape = inspect.Invoke(null, [typeof(IImmutableStack<int>)])!;
        var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var stage = create().ShouldBeOfType<List<int>>(); create().ShouldNotBeSameAs(stage); stage.Add(7); stage.Add(8);
        var finished = complete(stage).ShouldBeOfType<ImmutableStack<int>>(); stage.Add(9); finished.ToArray().ShouldBe(new[] { 8, 7 });
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var results = new IImmutableStack<int>[12];
        Parallel.For(0, results.Length, i => results[i] = S.Deserialize<IImmutableStack<int>>($"<{Root}><Item>{i}</Item></{Root}>", shared)!);
        for (int i = 0; i < results.Length; i++) results[i].ShouldHaveSingleItem().ShouldBe(i);
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(12);
    }

    [Test]
    public void Supplied_interface_enumerators_and_read_failures_follow_existing_engine_effects()
    {
        var probe = new ProbeStack();
        using var output = new MemoryStream(); S.Serialize<IImmutableStack<int>>(output, probe); output.CanWrite.ShouldBeTrue();
        XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 1, 2, 3 }); // supplied enumeration is NOT reversed on write
        ((probe.Acquires, probe.Moves, probe.Currents, probe.Disposes)).ShouldBe((1, 4, 3, 1));
        var acquisition = new ProbeStack { FailAcquire = true };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize<IImmutableStack<int>>(acquisition)).ShouldBeSameAs(acquisition.Primary);
        acquisition.Acquires.ShouldBe(1); acquisition.Disposes.ShouldBe(0);
        foreach (bool current in new[] { false, true })
        {
            var failed = new ProbeStack { FailCurrent = current, FailMove = !current };
            using var sink = new MemoryStream(); var options = new XmlSerializerOptions();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize<IImmutableStack<int>>(sink, failed, options)).ShouldBeSameAs(failed.Primary);
            sink.CanWrite.ShouldBeTrue(); options.IsReadOnly.ShouldBeTrue(); failed.Acquires.ShouldBe(1); failed.Disposes.ShouldBe(1);
        }
        var converterProbe = new ProbeStack(); var writeChild = new IntConverter { FailWrite = true }; var writeOptions = new XmlSerializerOptions(); writeOptions.Converters.Add(writeChild);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize<IImmutableStack<int>>(converterProbe, writeOptions)).ShouldBeSameAs(writeChild.Failure); converterProbe.Disposes.ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new ProbeStack()));
        foreach (string other in new[] { "<IImmutableDictionary/>", $"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>" }) ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<IImmutableDictionary<int, int>>(other));
        foreach (bool primary in new[] { false, true })
        {
            var failed = new ProbeStack { FailCurrent = primary, FailDispose = true };
            // Existing foreach finally can mask a Current failure. This admission does NOT change that policy.
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize<IImmutableStack<int>>(failed)).ShouldBeSameAs(failed.Cleanup); failed.Disposes.ShouldBe(1);
        }
        var child = new IntConverter(); var optionsRead = new XmlSerializerOptions(); optionsRead.Converters.Add(child);
        var assigned = new List<IImmutableStack<int>>();
        var info = new XmlTypeInfo<ImmutableStackInterfaceEnvelope>("Envelope", static () => new(), [new XmlPropertyInfo("Values", typeof(IImmutableStack<int>), _ => null, (_, v) => assigned.Add(v.ShouldBeOfType<ImmutableStack<int>>()))]);
        const string prefix = "<Envelope><Values><Item>1</Item><Item>2</Item><Item>3</Item>";
        S.Deserialize(prefix + "</Values></Envelope>", optionsRead, info); Values(assigned.ShouldHaveSingleItem()); child.Reads.ShouldBe(3);
        assigned.Clear(); child.Reads = 0; child.FailAt = 2;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize(prefix + "</Values></Envelope>", optionsRead, info)).ShouldBeSameAs(child.Failure); assigned.ShouldBeEmpty();
        child.FailAt = 0; child.Reads = 0; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix, optionsRead, info)); assigned.ShouldBeEmpty();
        child.Reads = 0; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix + "</Values></Envelope><extra/>", optionsRead, info)); Values(assigned.ShouldHaveSingleItem());
        var getter = new ImmutableStackInterfaceEnvelope();
        var getterInfo = new XmlTypeInfo<ImmutableStackInterfaceEnvelope>("Envelope", () => getter, [new XmlPropertyInfo("Values", typeof(IImmutableStack<int>), o => getter.Values, null)]);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(prefix + "</Values></Envelope>", new XmlSerializerOptions(), getterInfo)); (getter.Values!).ShouldHaveSingleItem().ShouldBe(42);
        var source = (IImmutableStack<int>)ImmutableStack.Create(1, 2, 3); var original = source; var changingOptions = new XmlSerializerOptions(); changingOptions.Converters.Add(new IntConverter { OnWrite = () => source = ImmutableStack.Create(99) });
        XElement.Parse(S.Serialize<IImmutableStack<int>>(source, changingOptions)).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 2, 1 }); Values(original); source.ShouldHaveSingleItem().ShouldBe(99);
        string wire = $"<{Root}><Item>1</Item><Item>2</Item><Item>3</Item></{Root}>";
        Values(S.Deserialize<IImmutableStack<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableStack<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableStack<IImmutableStack<int>>>($"<{Root}><Item><Item>1</Item></Item></{Root}>", new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { $"<{Root} xmlns='urn:wrong'/>", $"<{Root} bad='1'/>", $"<{Root}><x:Item xmlns:x='urn:wrong'>1</x:Item></{Root}>", $"<{Root}><Item>&#0;</Item></{Root}>", wire + "<extra/>", $"<{Root}><Item>3</Item>", $"<{Root} xmlns:i='{Xsi}' i:nil='true'>bad</{Root}>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad)); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableStack<int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); input.CanRead.ShouldBeTrue();
        }
        string dtd = $"<!DOCTYPE {Root} [<!ENTITY e '3'>]><{Root}><Item>&e;</Item></{Root}>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableStack<int>>(dtd)); (S.Deserialize<IImmutableStack<int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!).ShouldHaveSingleItem().ShouldBe(3);
        foreach (string external in new[] { $"<!DOCTYPE {Root} SYSTEM 'urn:blocked'><{Root}/>", $"<!DOCTYPE {Root} [<!ENTITY e SYSTEM 'urn:blocked'>]><{Root}><Item>&e;</Item></{Root}>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableStack<int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IImmutableStack<string>>($"<!DOCTYPE {Root} [<!ENTITY e 'abc'>]><{Root}><Item>&e;</Item></{Root}>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
    }

    private sealed class ProbeStack : IImmutableStack<int>
    {
        internal int Acquires, Moves, Currents, Disposes; internal bool FailMove, FailCurrent, FailDispose, FailAcquire;
        internal readonly InvalidOperationException Primary = new("enumeration fault"); internal readonly IOException Cleanup = new("enumerator disposal");
        public bool IsEmpty => throw new InvalidOperationException("IsEmpty probe");
        public IEnumerator<int> GetEnumerator() { Acquires++; if (FailAcquire) throw Primary; return new Cursor(this); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        private sealed class Cursor(ProbeStack owner) : IEnumerator<int>
        {
            private int index = -1;
            public bool MoveNext() { owner.Moves++; if (owner.FailMove && index == 0) throw owner.Primary; return ++index < 3; }
            public int Current { get { owner.Currents++; if (owner.FailCurrent && index == 1) throw owner.Primary; return new[] { 1, 2, 3 }[index]; } }
            object IEnumerator.Current => Current;
            public void Reset() => throw new InvalidOperationException("Reset probe");
            public void Dispose() { owner.Disposes++; if (owner.FailDispose) throw owner.Cleanup; }
        }
        public IImmutableStack<int> Clear() => throw new NotSupportedException();
        public int Peek() => throw new NotSupportedException();
        public IImmutableStack<int> Push(int value) => throw new NotSupportedException();
        public IImmutableStack<int> Pop() => throw new NotSupportedException();
    }
    private sealed class RejectResolver : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => throw new InvalidOperationException("builtin must not discover object metadata"); }
    private sealed class InterfaceConverter : XmlConverter<IImmutableStack<int>>
    {
        internal int Reads;
        public override IImmutableStack<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return ImmutableStack.Create(99); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, IImmutableStack<int> value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class ConcreteConverter : XmlConverter<ImmutableStack<int>>
    {
        internal int Reads;
        public override ImmutableStack<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; throw new InvalidOperationException("wrong declared converter"); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableStack<int> value, XmlSerializerOptions options) => throw new InvalidOperationException("wrong declared converter");
    }
    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, FailAt; internal bool FailWrite; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("child conversion");
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; if (Reads == FailAt) throw Failure; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { if (FailWrite) throw Failure; OnWrite?.Invoke(); writer.WriteValue(value); }
    }
}

[XmlRoot("Envelope")]
public sealed class ImmutableStackInterfaceEnvelope
{
    public IImmutableStack<int>? Values { get; set; } = ImmutableStack.Create(42);
    public IImmutableStack<string?>? Text { get; set; }
    public IImmutableStack<int?>? Numbers { get; set; }
    public IImmutableStack<ImmutableStackInterfaceLeaf>? Leaves { get; set; }
    public IImmutableStack<IImmutableStack<int>?>? Nested { get; set; }
}
public sealed class ImmutableStackInterfaceLeaf { public int N { get; set; } }
[XmlSerializable(typeof(ImmutableStackInterfaceEnvelope))]
public partial class ImmutableStackInterfaceDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)] [XmlSerializable(typeof(ImmutableStackInterfaceEnvelope))]
public partial class ImmutableStackInterfaceMetadataContext : XmlSerializerContext;
