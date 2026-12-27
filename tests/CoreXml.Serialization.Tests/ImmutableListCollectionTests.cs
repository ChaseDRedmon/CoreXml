using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ImmutableListCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Test]
    public void Native_ImmutableList_values_roundtrip_through_synchronous_metadata_and_transport_routes()
    {
        const string xml = "<Root><Values><Item>3</Item><Item>4</Item><Item>3</Item></Values></Root>";
        var first = Serializer.Deserialize<ImmutableListRoot>(xml)!;
        Native(first.Values!, 3, 4, 3);
        var second = Serializer.Deserialize<ImmutableListRoot>(xml)!;
        second.Values.ShouldNotBeSameAs(first.Values);
        const string rootXml = "<ImmutableList><Item>3</Item><Item>4</Item><Item>3</Item></ImmutableList>";
        Native(Serializer.Deserialize<ImmutableList<int>>(rootXml)!, 3, 4, 3);
        Native(Serializer.Deserialize(rootXml, typeof(ImmutableList<int>)).ShouldBeOfType<ImmutableList<int>>(), 3, 4, 3);
        Wire(rootXml, Serializer.Serialize(first.Values));
        Wire(rootXml, Serializer.Serialize(first.Values, typeof(ImmutableList<int>)));
        var readOnly = (ICollection<int>)first.Values!;
        readOnly.IsReadOnly.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => readOnly.Add(9));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => readOnly.Clear());
        var list = (IList)first.Values!;
        list.IsReadOnly.ShouldBeTrue(); list.IsFixedSize.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => list.Add(9));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => list[0] = 9);
        Native(first.Values!, 3, 4, 3);
        Native(first.Values!.Add(9), 3, 4, 3, 9);
        Native(first.Values!, 3, 4, 3);

        const string fixture = "<fixture><Numbers><Item>3</Item><Item>4</Item><Item>3</Item></Numbers><Text><Item>a&lt;&amp;é</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item/></Text><Nullable><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item>4</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Nullable><Leaves xmlns='urn:leaves'><Item xmlns=''><N>7</N></Item></Leaves><Nested><Item><Item>8</Item><Item>8</Item></Item><Item/></Nested></fixture>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableListFixture))!;
        var manual = new XmlTypeInfo<ImmutableListFixture>("fixture", static () => new(), reflection.Properties);
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableListDefaultContext.Default.ImmutableListFixture, ImmutableListMetadataContext.Default.ImmutableListFixture })
        {
            var options = new XmlSerializerOptions();
            var value = Serializer.Deserialize(fixture, options, info).ShouldBeOfType<ImmutableListFixture>();
            Fixture(value); Wire(fixture, Serializer.Serialize(value, options, info));
            Fixture(Serializer.Deserialize(fixture.AsSpan(), options, info).ShouldBeOfType<ImmutableListFixture>());
            byte[] bytes = Serializer.SerializeToUtf8Bytes(value, options, info);
            Wire(fixture, Encoding.UTF8.GetString(bytes));
            Fixture(Serializer.Deserialize(bytes.AsSpan(), options, info).ShouldBeOfType<ImmutableListFixture>());
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(fixture));
            Fixture(Serializer.Deserialize(input, options, info).ShouldBeOfType<ImmutableListFixture>()); input.CanRead.ShouldBeTrue();
            using var output = new MemoryStream(); Serializer.Serialize(output, value, options, info); output.CanWrite.ShouldBeTrue();
            Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableListDefaultContext.Default, ImmutableListMetadataContext.Default })
        {
            context.GetTypeInfo(typeof(ImmutableListLeaf)).ShouldNotBeNull();
            var value = Serializer.Deserialize<ImmutableListFixture>(fixture, context)!; Fixture(value);
            Wire(fixture, Serializer.Serialize(value, context));
            Fixture(Serializer.Deserialize<ImmutableListFixture>(fixture.AsSpan(), context)!);
            var bytes = Serializer.SerializeToUtf8Bytes(value, context); Wire(fixture, Encoding.UTF8.GetString(bytes));
            Fixture(Serializer.Deserialize<ImmutableListFixture>(bytes.AsSpan(), context)!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(fixture)); Fixture(Serializer.Deserialize<ImmutableListFixture>(input, context)!); input.CanRead.ShouldBeTrue();
            using var output = new MemoryStream(); Serializer.Serialize(output, value, context); output.CanWrite.ShouldBeTrue(); Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
        }
        Fixture(Serializer.Deserialize<ImmutableListFixture>(fixture)!);
        Fixture(Serializer.Deserialize<ImmutableListFixture>(fixture.AsSpan())!);
        Fixture(Serializer.Deserialize<ImmutableListFixture>(Encoding.UTF8.GetBytes(fixture).AsSpan())!);
        Fixture(Serializer.Deserialize<ImmutableListFixture>(fixture.AsSpan(), new XmlSerializerOptions(), manual)!);
        Wire(fixture, Serializer.Serialize(Serializer.Deserialize<ImmutableListFixture>(fixture, new XmlSerializerOptions(), manual)!, new XmlSerializerOptions(), manual));

        Native(Serializer.Deserialize<ImmutableListRoot>("<Root/>")!.Values!, 42);
        foreach (string empty in new[] { "<Values/>", "<Values></Values>" })
            Serializer.Deserialize<ImmutableListRoot>("<Root>" + empty + "</Root>")!.Values.ShouldBeOfType<ImmutableList<int>>().ShouldBeEmpty();
        foreach (string empty in new[] { "<ImmutableList/>", "<ImmutableList></ImmutableList>" })
            Serializer.Deserialize<ImmutableList<int>>(empty).ShouldBeOfType<ImmutableList<int>>().ShouldBeEmpty();
        Serializer.Deserialize<ImmutableListRoot>($"<Root><Values xmlns:i='{Xsi}' i:nil='true'/></Root>")!.Values.ShouldBeNull();
        Serializer.Deserialize<ImmutableList<int>>($"<ImmutableList xmlns:i='{Xsi}' i:nil='true'/>").ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableList<int>>($"<ImmutableList xmlns:i='{Xsi}'><Item i:nil='true'/></ImmutableList>"));
        var getter = new GetterOnly();
        var getterInfo = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => getter, new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!.Properties);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Item>3</Item></Values></GetterOnly>", new XmlSerializerOptions(), getterInfo));
        Native(getter.Values, 42); Serializer.Serialize(getter).ShouldContain("<Item>42</Item>",Shouldly.Case.Sensitive);

        // Inspect the production shape contract, not an injectable replacement factory.
        var inspect = typeof(Serializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var item in new[] { typeof(int), typeof(string), typeof(int?), typeof(ImmutableListLeaf), typeof(ImmutableList<int>) })
        {
            var shape = inspect.Invoke(null, [typeof(ImmutableList<>).MakeGenericType(item)])!;
            var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!;
            var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!;
            var a = create(); var b = create(); a.GetType().ShouldBe(typeof(List<>).MakeGenericType(item)); b.ShouldNotBeSameAs(a);
            complete(a).GetType().ShouldBe(typeof(ImmutableList<>).MakeGenericType(item));
        }
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var results = new ImmutableList<int>[16];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<ImmutableList<int>>($"<ImmutableList><Item>{i}</Item><Item>{i}</Item></ImmutableList>", shared)!);
        for (int i = 0; i < results.Length; i++) Native(results[i], i, i);
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
    }

    [Test]
    public void ImmutableList_completion_effects_converter_precedence_and_inherited_reader_limits_are_bounded()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var assigned = new List<ImmutableList<int>?>();
        var info = new XmlTypeInfo<ImmutableListRoot>("Root", static () => new(),
            [new XmlPropertyInfo("Values", typeof(ImmutableList<int>), o => ((ImmutableListRoot)o).Values, (o, v) => { var values = v.ShouldBeOfType<ImmutableList<int>>(); assigned.Add(values); ((ImmutableListRoot)o).Values = values; })]);
        const string prefix = "<Root><Values><Item>3</Item><Item>4</Item><Item>3</Item>";
        var good = Serializer.Deserialize(prefix + "</Values></Root>", options, info)!;
        Native(good.Values!, 3, 4, 3); converter.Reads.ShouldBe(3); assigned.ShouldHaveSingleItem();
        assigned.Clear(); converter.Reads = 0;
        converter.FailAt = 2;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize(prefix + "</Values></Root>", options, info)).ShouldBeSameAs(converter.Failure);
        converter.Reads.ShouldBe(2); assigned.ShouldBeEmpty();
        converter.FailAt = 0;
        foreach (string bad in new[] { "<Root><Values><Item>3</Item><Item>bad</Item></Values></Root>", "<Root><Values><Item>3</Item><Item>4", "<Root><Values><Item>3</Item></Wrong></Root>" })
        {
            converter.Reads = 0; assigned.Clear();
            // Subtree typed reads delegate integer conversion to the owned candidate reader.
            if (bad.Contains("bad", StringComparison.Ordinal))
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize(bad, options, info)).InnerException.ShouldBeOfType<FormatException>();
            else
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize(bad, options, info));
            assigned.ShouldBeEmpty();
            converter.Reads.ShouldBe(bad.Contains("bad", StringComparison.Ordinal) || bad.EndsWith('4') ? 2 : 1);
        }
        // A completed child can be assigned before a later parent/document failure. No rollback promise.
        foreach (string suffix in new[] { "<Later>", "</Root><extra/>", "</Root><" })
        {
            assigned.Clear(); converter.Reads = 0;
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize(prefix + "</Values>" + suffix, options, info));
            Native(assigned.ShouldHaveSingleItem()!, 3, 4, 3); converter.Reads.ShouldBe(3);
        }
        assigned.Clear();
        var partial = new PartialIntConverter(); var partialOptions = new XmlSerializerOptions(); partialOptions.Converters.Add(partial);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize(prefix + "</Values></Root>", partialOptions, info));
        partial.Reads.ShouldBe(1); assigned.ShouldBeEmpty();
        assigned.Clear(); converter.Reads = 0;
        foreach (string empty in new[] { "<Values/>", "<Values></Values>" })
            (Serializer.Deserialize("<Root>" + empty + "</Root>", options, info)!.Values!).ShouldBeEmpty();
        assigned.Count.ShouldBe(2); converter.Reads.ShouldBe(0);
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Native(Serializer.Deserialize<ImmutableList<int>>("<ImmutableList>opaque</ImmutableList>", opaqueOptions)!, 99);
        Wire("<ImmutableList>opaque</ImmutableList>", Serializer.Serialize(ImmutableList.Create(1), opaqueOptions));
        Serializer.Deserialize<ImmutableList<int>>($"<ImmutableList xmlns:i='{Xsi}' i:nil='true'/>", opaqueOptions).ShouldBeNull();
        opaque.Reads.ShouldBe(1); opaque.Writes.ShouldBe(1);

        var source = ImmutableList.Create(3, 4, 3); var original = source;
        var mutation = new IntConverter { OnWrite = () => source = source.Clear().Add(99) };
        var mutationOptions = new XmlSerializerOptions(); mutationOptions.Converters.Add(mutation);
        Wire("<ImmutableList><Item>3</Item><Item>4</Item><Item>3</Item></ImmutableList>", Serializer.Serialize(source, mutationOptions));
        Native(original, 3, 4, 3); Native(source, 99); mutation.Writes.ShouldBe(3);
        var leaf = new ImmutableListLeaf { N = 2 }; var leaves = ImmutableList.Create(new ImmutableListLeaf { N = 1 }, leaf);
        var leafOptions = new XmlSerializerOptions(); leafOptions.Converters.Add(new LeafConverter(() => leaf.N = 9));
        Wire("<ImmutableList><Item><N>1</N></Item><Item><N>9</N></Item></ImmutableList>", Serializer.Serialize(leaves, leafOptions));
        leaves[1].ShouldBeSameAs(leaf); leaf.N.ShouldBe(9);
        var getter = new MutatingGetter(); Wire("<MutatingGetter><Values><Item><N>8</N></Item></Values></MutatingGetter>", Serializer.Serialize(getter)); getter.Calls.ShouldBe(1);

        const string wire = "<ImmutableList><Item>3</Item><Item>4</Item><Item>3</Item></ImmutableList>";
        Native(Serializer.Deserialize<ImmutableList<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!, 3, 4, 3);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableList<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableList<ImmutableList<int>>>("<ImmutableList><Item><Item>1</Item></Item></ImmutableList>", new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { "<ImmutableList xmlns='urn:wrong'/>", "<ImmutableList><x:Item xmlns:x='urn:wrong'>3</x:Item></ImmutableList>", "<ImmutableList bad='1'/>", "<ImmutableList><Item>&#0;</Item></ImmutableList>", "<ImmutableList><Item>3</Item>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableList<int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); input.CanRead.ShouldBeTrue();
        }
        const string dtd = "<!DOCTYPE ImmutableList [<!ENTITY e '3'>]><ImmutableList><Item>&e;</Item></ImmutableList>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableList<int>>(dtd));
        Native(Serializer.Deserialize<ImmutableList<int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!, 3);
        foreach (string external in new[] { "<!DOCTYPE ImmutableList SYSTEM 'urn:blocked'><ImmutableList/>", "<!DOCTYPE ImmutableList [<!ENTITY e SYSTEM 'urn:blocked'>]><ImmutableList><Item>&e;</Item></ImmutableList>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableList<int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableList<string>>("<!DOCTYPE ImmutableList [<!ENTITY e 'abc'>]><ImmutableList><Item>&e;</Item></ImmutableList>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
    }

    private static void Native<T>(ImmutableList<T> value, params T[] expected) { value.ShouldBeOfType<ImmutableList<T>>(); value.ToArray().ShouldBe(expected); }
    private static void Fixture(ImmutableListFixture value)
    {
        Native(value.Numbers, 3, 4, 3); Native(value.Text, "a<&é", null, ""); Native(value.Nullable, null, 4, null);
        value.Leaves.ShouldBeOfType<ImmutableList<ImmutableListLeaf>>(); value.Leaves.ShouldHaveSingleItem().N.ShouldBe(7);
        value.Nested.ShouldBeOfType<ImmutableList<ImmutableList<int>>>(); value.Nested.Count.ShouldBe(2); Native(value.Nested[0], 8, 8); value.Nested[1].ShouldBeEmpty();
    }
    // Only element-only fixtures: compare expanded names, attributes, ordered children and leaf values; not C14N/mixed content.
    private static void Wire(string expected, string actual) => Element(XElement.Parse(expected), XElement.Parse(actual));
    private static void Element(XElement expected, XElement actual)
    {
        actual.Name.ShouldBe(expected.Name);
        actual.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).Select(a => (a.Name, a.Value)).ShouldBe(expected.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).Select(a => (a.Name, a.Value)));
        var children = expected.Elements().ToArray(); var other = actual.Elements().ToArray(); other.Length.ShouldBe(children.Length);
        if (children.Length == 0) actual.Value.ShouldBe(expected.Value);
        for (int i = 0; i < children.Length; i++) Element(children[i], other[i]);
    }
    public sealed class GetterOnly { public ImmutableList<int> Values { get; } = ImmutableList.Create(42); }
    public sealed class MutatingGetter
    {
        private readonly ImmutableList<ImmutableListLeaf> values = ImmutableList.Create(new ImmutableListLeaf());
        [XmlIgnore] public int Calls { get; private set; }
        public ImmutableList<ImmutableListLeaf> Values { get { Calls++; values[0].N = 8; return values; } }
    }
    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, Writes, FailAt; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("item fault");
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; int value = reader.ReadElementContentAsInt(); if (Reads == FailAt) throw Failure; return value; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { if (Writes++ == 0) OnWrite?.Invoke(); writer.WriteValue(value); }
    }
    private sealed class PartialIntConverter : XmlConverter<int>
    {
        internal int Reads;
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadStartElement(); return 3; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => throw new NotSupportedException();
    }
    private sealed class WholeConverter : XmlConverter<ImmutableList<int>>
    {
        internal int Reads, Writes;
        public override ImmutableList<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return ImmutableList.Create(99); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableList<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
    private sealed class LeafConverter(Action mutate) : XmlConverter<ImmutableListLeaf>
    {
        private int calls;
        public override ImmutableListLeaf Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableListLeaf value, XmlSerializerOptions options) { if (calls++ == 0) mutate(); writer.WriteElementString("N", XmlConvert.ToString(value.N)); }
    }
}

[XmlRoot("Root")]
public sealed class ImmutableListRoot { public ImmutableList<int>? Values { get; set; } = ImmutableList.Create(42); }
public sealed class ImmutableListLeaf { public int N { get; set; } }
[XmlRoot("fixture")]
public sealed class ImmutableListFixture
{
    public ImmutableList<int> Numbers { get; set; } = ImmutableList<int>.Empty;
    public ImmutableList<string?> Text { get; set; } = ImmutableList<string?>.Empty;
    public ImmutableList<int?> Nullable { get; set; } = ImmutableList<int?>.Empty;
    [XmlElement("Leaves", Namespace = "urn:leaves")] public ImmutableList<ImmutableListLeaf> Leaves { get; set; } = ImmutableList<ImmutableListLeaf>.Empty;
    public ImmutableList<ImmutableList<int>> Nested { get; set; } = ImmutableList<ImmutableList<int>>.Empty;
}
[XmlSerializable(typeof(ImmutableListFixture))]
public partial class ImmutableListDefaultContext : XmlSerializerContext { }
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(ImmutableListFixture))]
public partial class ImmutableListMetadataContext : XmlSerializerContext { }
