using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.InteropServices;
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

public sealed class ImmutableArrayCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Root = "ImmutableArray";
    private static Type Target(bool nullable) => nullable ? typeof(ImmutableArray<int>?) : typeof(ImmutableArray<int>);
    private static ImmutableArray<int> Values(object? value)
    {
        var array = value.ShouldBeOfType<ImmutableArray<int>>();
        array.IsDefault.ShouldBeFalse(); return array;
    }
    [TestCase(false)] [TestCase(true)]
    public void Initialized_nullable_and_nonnullable_arrays_use_ordered_owned_Item_values(bool nullable)
    {
        const string items = "<Item>1</Item><Item>2</Item><Item>1</Item>";
        string xml = $"<{Root}>{items}</{Root}>";
        Type type = Target(nullable);
        Values(S.Deserialize(xml, type)).ToArray().ShouldBe(new[] { 1, 2, 1 });
        S.Deserialize<ImmutableArray<int>>(xml).ToArray().ShouldBe(new[] { 1, 2, 1 });
        S.Deserialize<ImmutableArray<int>?>(xml)!.Value.ToArray().ShouldBe(new[] { 1, 2, 1 });
        var read = Values(S.Deserialize(xml, type));
        XElement.Parse(S.Serialize(read, type)).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 1, 2, 1 });
        read.Add(9).ToArray().ShouldBe(new[] { 1, 2, 1, 9 });
        read.ToArray().ShouldBe(new[] { 1, 2, 1 });
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((IList<int>)read).Add(9));
        foreach (string empty in new[] { $"<{Root}/>", $"<{Root}></{Root}>" }) Values(S.Deserialize(empty, type)).ShouldBeEmpty();
        string member = nullable ? "Maybe" : "Values";
        string wrapper = $"<Envelope><{member}>{items}</{member}></Envelope>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableArrayEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableArrayEnvelope>("Envelope", static () => new(), reflection.Properties);
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableArrayDefaultContext.Default.ImmutableArrayEnvelope, ImmutableArrayMetadataContext.Default.ImmutableArrayEnvelope })
        {
            var options = new XmlSerializerOptions();
            ImmutableArray<int> Get(ImmutableArrayEnvelope v) { if (nullable) v.Maybe.HasValue.ShouldBeTrue(); return nullable ? v.Maybe!.Value : v.Values; }
            var a = Get(S.Deserialize(wrapper, options, info).ShouldBeOfType<ImmutableArrayEnvelope>());
            var b = Get(S.Deserialize(wrapper.AsSpan(), options, info).ShouldBeOfType<ImmutableArrayEnvelope>());
            a.ToArray().ShouldBe(new[] { 1, 2, 1 }); b.ToArray().ShouldBe(new[] { 1, 2, 1 });
            ImmutableCollectionsMarshal.AsArray(b).ShouldNotBeSameAs(ImmutableCollectionsMarshal.AsArray(a));
            Get(S.Deserialize(Encoding.UTF8.GetBytes(wrapper).AsSpan(), options, info).ShouldBeOfType<ImmutableArrayEnvelope>()).ToArray().ShouldBe(new[] { 1, 2, 1 });
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wrapper));
            var value = S.Deserialize(input, options, info).ShouldBeOfType<ImmutableArrayEnvelope>(); input.CanRead.ShouldBeTrue();
            using var output = new MemoryStream(); S.Serialize(output, value, options, info); output.CanWrite.ShouldBeTrue();
            XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Element(member)!.Elements("Item").Select(e => (int)e).ShouldBe(new[] { 1, 2, 1 });
            foreach (string empty in new[] { $"<{member}/>", $"<{member}></{member}>" })
            {
                var initialized = Get(S.Deserialize("<Envelope>" + empty + "</Envelope>", options, info).ShouldBeOfType<ImmutableArrayEnvelope>());
                initialized.IsDefault.ShouldBeFalse(); initialized.ShouldBeEmpty();
            }
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableArrayDefaultContext.Default, ImmutableArrayMetadataContext.Default })
        {
            const string fixture = "<Envelope xmlns:i='http://www.w3.org/2001/XMLSchema-instance'><Values><Item>1</Item><Item>2</Item><Item>1</Item></Values><Maybe><Item>3</Item></Maybe><Text><Item>a</Item><Item i:nil='true'/><Item/><Item>a</Item></Text><Numbers><Item>4</Item><Item i:nil='true'/><Item>4</Item></Numbers><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item><Item>9</Item></Item><Item i:nil='true'/><Item/></Nested><Bytes><Item>0</Item><Item>255</Item></Bytes></Envelope>";
            var value = S.Deserialize<ImmutableArrayEnvelope>(fixture, context)!;
            value.Values.ToArray().ShouldBe(new[] { 1, 2, 1 }); value.Maybe!.Value.ToArray().ShouldBe(new[] { 3 });
            value.Text.ToArray().ShouldBe(new string?[] { "a", null, "", "a" }); value.Numbers.ToArray().ShouldBe(new int?[] { 4, null, 4 });
            value.Leaves.ShouldHaveSingleItem().N.ShouldBe(7); context.GetTypeInfo(typeof(ImmutableArrayLeaf)).ShouldNotBeNull();
            value.Nested[0]!.Value.ToArray().ShouldBe(new[] { 8, 9 }); value.Nested[1].ShouldBeNull(); value.Nested[2]!.Value.IsDefault.ShouldBeFalse(); value.Nested[2]!.Value.ShouldBeEmpty();
            value.Bytes.ToArray().ShouldBe(new byte[] { 0, 255 });
            var wire = XElement.Parse(S.Serialize(value, context)); wire.Element("Bytes")!.Elements("Item").Select(e => (int)e).ShouldBe(new[] { 0, 255 });
            var again = S.Deserialize<ImmutableArrayEnvelope>(S.SerializeToUtf8Bytes(value, context).AsSpan(), context)!;
            again.Values.ToArray().ShouldBe(new[] { 1, 2, 1 }); again.Nested[0]!.Value.ToArray().ShouldBe(new[] { 8, 9 });
            var absent = S.Deserialize<ImmutableArrayDefaults>("<Defaults/>", context)!;
            absent.Values.IsDefault.ShouldBeTrue(); absent.Maybe.HasValue.ShouldBeTrue(); absent.Maybe!.Value.IsDefault.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(absent, context));
            var missing = S.Deserialize<ImmutableArrayEnvelope>("<Envelope/>", context)!;
            missing.Values.ToArray().ShouldBe(new[] { 42 }); missing.Maybe!.Value.ToArray().ShouldBe(new[] { 43 });
        }
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var results = new ImmutableArray<int>[12];
        Parallel.For(0, results.Length, i => results[i] = Values(S.Deserialize($"<{Root}><Item>{i}</Item></{Root}>", type, shared)));
        for (int i = 0; i < results.Length; i++) results[i].ToArray().ShouldBe(new[] { i });
        results.Select(a => ImmutableCollectionsMarshal.AsArray(a)).Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(12);
    }
    [TestCase(false)] [TestCase(true)]
    public void Presence_converters_staging_effects_and_security_are_not_simplified(bool nullable)
    {
        Type type = Target(nullable); string nil = $"<{Root} xmlns:i='{Xsi}' i:nil='true'/>";
        if (nullable) S.Deserialize(nil, type).ShouldBeNull(); else ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(nil, type));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(default(ImmutableArray<int>), type));
        if (nullable) XElement.Parse(S.Serialize((object?)null, type)).Attribute(XName.Get("nil", Xsi))!.Value.ShouldBe("true");
        else ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize((object?)null, type));
        var whole = new WholeConverter<ImmutableArray<int>>(ImmutableArray.Create(99));
        var maybe = new WholeConverter<ImmutableArray<int>?>(ImmutableArray.Create(98));
        var options = new XmlSerializerOptions(); options.Converters.Add(whole); options.Converters.Add(maybe);
        string opaque = $"<{Root}>opaque</{Root}>";
        Values(S.Deserialize(opaque, type, options)).ToArray().ShouldBe(new[] { nullable ? 98 : 99 });
        S.Serialize(ImmutableArray.Create(1), type, options).ShouldBe(opaque);
        whole.Reads.ShouldBe(nullable ? 0 : 1); maybe.Reads.ShouldBe(nullable ? 1 : 0);
        if (nullable) { S.Deserialize(nil, type, options).ShouldBeNull(); maybe.Reads.ShouldBe(1); }
        // Declared nullable converter lookup is exact, not implicit reuse of an underlying converter.
        var underlyingOnly = new XmlSerializerOptions(); var unused = new WholeConverter<ImmutableArray<int>>(ImmutableArray.Create(97)); underlyingOnly.Converters.Add(unused);
        Values(S.Deserialize($"<{Root}><Item>5</Item></{Root}>", typeof(ImmutableArray<int>?), underlyingOnly)).ToArray().ShouldBe(new[] { 5 }); unused.Reads.ShouldBe(0);
        string member = nullable ? "Maybe" : "Values";
        var child = new IntConverter(); var itemOptions = new XmlSerializerOptions(); itemOptions.Converters.Add(child);
        var assigned = new List<object>();
        var info = new XmlTypeInfo<ImmutableArrayEnvelope>("Envelope", static () => new(), [new XmlPropertyInfo(member, type, o => ((ImmutableArrayEnvelope)o).Values, (o, v) => { child.Reads.ShouldBe(3); assigned.Add(v!); })]);
        string prefix = $"<Envelope><{member}><Item>1</Item><Item>2</Item><Item>1</Item>";
        S.Deserialize(prefix + $"</{member}></Envelope>", itemOptions, info); Values(assigned.ShouldHaveSingleItem()).ToArray().ShouldBe(new[] { 1, 2, 1 });
        assigned.Clear(); child.Reads = 0; child.FailAt = 2;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize(prefix + $"</{member}></Envelope>", itemOptions, info)).ShouldBeSameAs(child.Failure); assigned.ShouldBeEmpty();
        child.FailAt = 0; child.Reads = 0; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix, itemOptions, info)); assigned.ShouldBeEmpty();
        child.Reads = 0; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix + $"</{member}></Envelope><extra/>", itemOptions, info)); assigned.ShouldHaveSingleItem();
        var getter = new ImmutableArrayEnvelope();
        var getterInfo = new XmlTypeInfo<ImmutableArrayEnvelope>("Envelope", () => getter, [new XmlPropertyInfo(member, type, o => getter.Values, null)]);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(prefix + $"</{member}></Envelope>", new XmlSerializerOptions(), getterInfo)); getter.Values.ToArray().ShouldBe(new[] { 42 });
        var leaves = ImmutableArray.Create(new ImmutableArrayLeaf { N = 1 }, new ImmutableArrayLeaf { N = 2 });
        var leafOptions = new XmlSerializerOptions(); leafOptions.Converters.Add(new LeafConverter(() => leaves[1].N = 9));
        XElement.Parse(S.Serialize(leaves, leafOptions)).Elements("Item").Select(e => (int)e.Element("N")!).ShouldBe(new[] { 1, 9 });
        var source = ImmutableArray.Create(1, 2); var original = source; var changing = new IntConverter { OnWrite = () => source = ImmutableArray.Create(99) };
        var changingOptions = new XmlSerializerOptions(); changingOptions.Converters.Add(changing);
        XElement.Parse(S.Serialize(source, changingOptions)).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 1, 2 }); source.ToArray().ShouldBe(new[] { 99 }); original.ToArray().ShouldBe(new[] { 1, 2 });
        string wire = $"<{Root}><Item>1</Item></{Root}>";
        Values(S.Deserialize(wire, type, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })).ToArray().ShouldBe(new[] { 1 });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(wire, type, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize($"<{Root}><Item><Item>1</Item></Item></{Root}>", typeof(ImmutableArray<ImmutableArray<int>>), new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { $"<{Root} xmlns='urn:wrong'/>", $"<{Root} bad='1'/>", $"<{Root}><x:Item xmlns:x='urn:wrong'>1</x:Item></{Root}>", $"<{Root}><Item>&#0;</Item></{Root}>", wire + "<extra/>", $"<{Root}><Item>1</Item>", $"<{Root} xmlns:i='{Xsi}' i:nil='true'>bad</{Root}>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad)); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, type, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); input.CanRead.ShouldBeTrue();
        }
        string dtd = $"<!DOCTYPE {Root} [<!ENTITY e '3'>]><{Root}><Item>&e;</Item></{Root}>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(dtd, type)); Values(S.Deserialize(dtd, type, new XmlSerializerOptions { AllowDtd = true })).ToArray().ShouldBe(new[] { 3 });
        foreach (string external in new[] { $"<!DOCTYPE {Root} SYSTEM 'urn:blocked'><{Root}/>", $"<!DOCTYPE {Root} [<!ENTITY e SYSTEM 'urn:blocked'>]><{Root}><Item>&e;</Item></{Root}>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(external, type, new XmlSerializerOptions { AllowDtd = true })).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize($"<!DOCTYPE {Root} [<!ENTITY e 'abc'>]><{Root}><Item>&e;</Item></{Root}>", typeof(ImmutableArray<string>), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
        // Inspect owned stage/finalization for nullable and nonnullable closed roots, without publishing the stage.
        var inspect = typeof(S).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        var shape = inspect.Invoke(null, [type])!;
        var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        object a = create(); a.ShouldBeOfType<List<int>>(); create().ShouldNotBeSameAs(a); ((IList)a).Add(7);
        var completed = Values(complete(a)); ((IList)a).Add(8); completed.ToArray().ShouldBe(new[] { 7 });
    }

    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, FailAt; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("child conversion");
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; if (Reads == FailAt) throw Failure; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { OnWrite?.Invoke(); writer.WriteValue(value); }
    }
    private sealed class WholeConverter<T>(T result) : XmlConverter<T>
    {
        internal int Reads;
        public override T Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return result; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, T value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class LeafConverter(Action mutate) : XmlConverter<ImmutableArrayLeaf>
    {
        public override ImmutableArrayLeaf Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableArrayLeaf value, XmlSerializerOptions options) { writer.WriteElementString("N", value.N.ToString(System.Globalization.CultureInfo.InvariantCulture)); mutate(); }
    }
}

[XmlRoot("Envelope")]
public sealed class ImmutableArrayEnvelope
{
    public ImmutableArray<int> Values { get; set; } = ImmutableArray.Create(42);
    public ImmutableArray<int>? Maybe { get; set; } = ImmutableArray.Create(43);
    public ImmutableArray<string?> Text { get; set; } = [];
    public ImmutableArray<int?> Numbers { get; set; } = [];
    public ImmutableArray<ImmutableArrayLeaf> Leaves { get; set; } = [];
    public ImmutableArray<ImmutableArray<int>?> Nested { get; set; } = [];
    public ImmutableArray<byte> Bytes { get; set; } = [];
}
[XmlRoot("Defaults")]
public sealed class ImmutableArrayDefaults
{
    public ImmutableArray<int> Values { get; set; }
    public ImmutableArray<int>? Maybe { get; set; } = default(ImmutableArray<int>);
}
public sealed class ImmutableArrayLeaf { public int N { get; set; } }
[XmlSerializable(typeof(ImmutableArrayEnvelope))] [XmlSerializable(typeof(ImmutableArrayDefaults))]
public partial class ImmutableArrayDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(ImmutableArrayEnvelope))] [XmlSerializable(typeof(ImmutableArrayDefaults))]
public partial class ImmutableArrayMetadataContext : XmlSerializerContext;
