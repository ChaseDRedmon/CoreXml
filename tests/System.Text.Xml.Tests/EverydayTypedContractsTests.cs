using System.Collections.Concurrent;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class EverydayTypedContractsTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Poly = "urn:system-text-xml:polymorphism:v1";
    private static XmlTypeInfo<int> Number() => new("n", null, []);

    [Fact]
    public void First_matching_factory_wins_and_copy_resolves_afresh_with_frozen_owner()
    {
        int calls = 0;
        var owners = new List<XmlSerializerOptions>();
        var factory = new Factory((_, o) => { calls++; owners.Add(o); Assert.True(o.IsReadOnly); return new IntConverter(calls); });
        var options = new XmlSerializerOptions(); options.Converters.Add(factory); options.Converters.Add(new IntConverter(99));
        Assert.Equal("1", XElement.Parse(S.Serialize(7, options, Number())).Value);
        Assert.Equal(1, S.Deserialize("<n>ignored</n>", options, Number()));
        Assert.Equal(1, calls);
        var copy = new XmlSerializerOptions(options);
        Assert.Equal("2", XElement.Parse(S.Serialize(7, copy, Number())).Value);
        Assert.Same(options, owners[0]); Assert.Same(copy, owners[1]);
        Assert.Throws<InvalidOperationException>(() => options.Converters.Add(new IntConverter(3)));
        var direct = new XmlSerializerOptions(); direct.Converters.Add(new IntConverter(8)); direct.Converters.Add(factory);
        Assert.Equal("8", XElement.Parse(S.Serialize(0, direct, Number())).Value); Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public void Invalid_factory_results_do_not_fall_back_and_are_not_cached(int kind)
    {
        int calls = 0;
        var factory = new Factory((_, _) => { calls++; return kind switch { 0 => null, 1 => new TextConverter(), _ => new Factory((_, _) => null) }; });
        var options = new XmlSerializerOptions(); options.Converters.Add(factory); options.Converters.Add(new IntConverter(9));
        for (int i = 0; i < 2; i++) Assert.Throws<InvalidOperationException>(() => S.Serialize(0, options, Number()));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Factory_fault_identity_retry_and_same_thread_cycle()
    {
        int calls = 0; var failure = new IOException("factory");
        var options = new XmlSerializerOptions();
        options.Converters.Add(new Factory((_, _) => ++calls == 1 ? throw failure : new IntConverter(4)));
        Assert.Same(failure, Assert.Throws<IOException>(() => S.Serialize(0, options, Number())));
        Assert.Equal("4", XElement.Parse(S.Serialize(0, options, Number())).Value); Assert.Equal(2, calls);
        var cyclic = new XmlSerializerOptions();
        cyclic.Converters.Add(new Factory((_, o) => { S.Serialize(0, o, Number()); return new IntConverter(1); }));
        Assert.Throws<InvalidOperationException>(() => S.Serialize(0, cyclic, Number()));
    }

    [Fact]
    public void Concurrent_factory_resolution_publishes_one_winner()
    {
        int calls = 0; var options = new XmlSerializerOptions();
        options.Converters.Add(new Factory((_, o) => { Assert.Same(options, o); return new IntConverter(Interlocked.Increment(ref calls)); }));
        options.MakeReadOnly(); var values = new ConcurrentBag<string>();
        Parallel.For(0, 32, _ => values.Add(XElement.Parse(S.Serialize(0, options, Number())).Value));
        Assert.Single(values.Distinct(StringComparer.Ordinal)); Assert.InRange(calls, 1, 32);
        Assert.Equal(values.First(), XElement.Parse(S.Serialize(0, options, Number())).Value);
    }

    private static XmlTypeInfo<Population> PopulationInfo(Population value, XmlObjectCreationHandling mode = XmlObjectCreationHandling.Populate) =>
        new("p", () => value, [new XmlPropertyInfo("items", typeof(List<int>), o => ((Population)o).Items, null,
            XmlMemberKind.Element, "", false, 0, null, true, true, null, mode)], "", null, null,
            onDeserializing: o => ((Population)o).Trace.Add("before"), onDeserialized: o => ((Population)o).Trace.Add("after"));

    [Fact]
    public void Population_keeps_list_identity_and_callbacks_bracket_append()
    {
        var value = new Population(); var items = value.Items;
        var result = S.Deserialize("<p><items><Item>2</Item><Item>3</Item></items></p>", new XmlSerializerOptions(), PopulationInfo(value));
        Assert.Same(value, result); Assert.Same(items, result!.Items); Assert.Equal(new[] { 1, 2, 3 }, items);
        Assert.Equal(new[] { "before", "after" }, value.Trace, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("<p><items><Item>2</Item><Item>bad</Item></items></p>", 2)]
    [InlineData("<p><items><Item>2</Item></items><items/></p>", 2)]
    [InlineData("<p><items xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></p>", 1)]
    public void Population_failure_keeps_partial_effects_without_success_callback(string xml, int count)
    {
        var value = new Population();
        var error = Xunit.Record.Exception(() => S.Deserialize(xml, new XmlSerializerOptions(), PopulationInfo(value)));
        if (xml.Contains("bad", StringComparison.Ordinal)) Assert.IsType<FormatException>(error);
        else Assert.IsType<XmlProcessingException>(error);
        Assert.Equal(count, value.Items!.Count); Assert.Equal(new[] { "before" }, value.Trace, StringComparer.Ordinal);
    }

    [Fact]
    public void Population_rejects_null_existing_list_and_selected_converter()
    {
        var value = new Population { Items = null };
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<p><items/></p>", new XmlSerializerOptions(), PopulationInfo(value)));
        var options = new XmlSerializerOptions(); options.Converters.Add(new ListConverter());
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<p><items/></p>", options, PopulationInfo(new Population())));
        var replacement = new Population();
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<p><items><Item>9</Item></items></p>", new XmlSerializerOptions(), PopulationInfo(replacement, XmlObjectCreationHandling.Replace)));
        Assert.Equal(new[] { 1 }, replacement.Items);
    }

    [Fact]
    public void Reflection_override_can_replace_inherited_population_policy()
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(EverydayReplace))!;
        Assert.Equal(XmlObjectCreationHandling.Replace, Assert.Single(info.Properties).ObjectCreationHandling);
        var result = Assert.IsType<EverydayReplace>(S.Deserialize("<p><items><Item>9</Item></items></p>", new XmlSerializerOptions(), info));
        Assert.Equal(new[] { 9 }, result.Items);
        var options = new XmlSerializerOptions(); options.Converters.Add(new ListConverter());
        result = Assert.IsType<EverydayReplace>(S.Deserialize("<p><items/></p>", options, info));
        Assert.Empty(result.Items);
    }

    private static XmlTypeInfo<Node> NodeInfo() => new("node", () => new Node(), [
        new XmlPropertyInfo("left", typeof(Node), o => ((Node)o).Left, (o,v) => ((Node)o).Left = (Node?)v),
        new XmlPropertyInfo("right", typeof(Node), o => ((Node)o).Right, (o,v) => ((Node)o).Right = (Node?)v)]);
    private static XmlSerializerOptions GraphOptions(bool ignore) => new() { IgnoreReferenceCycles = ignore, TypeInfoResolver = new FixedResolver(NodeInfo()) };

    [Fact]
    public void Cycles_throw_by_default_or_write_nil_but_shared_DAG_is_not_a_cycle()
    {
        var value = new Node(); value.Left = value;
        Assert.Throws<XmlProcessingException>(() => S.Serialize(value, GraphOptions(false), NodeInfo()));
        var tree = XElement.Parse(S.Serialize(value, GraphOptions(true), NodeInfo()));
        Assert.Equal("true", tree.Element("left")!.Attribute(XName.Get("nil", Xsi))!.Value);
        Assert.Null(S.Deserialize("<node><left xmlns:i='" + Xsi + "' i:nil='true'/></node>", GraphOptions(true), NodeInfo())!.Left);
        var leaf = new Node(); value.Left = value.Right = leaf;
        tree = XElement.Parse(S.Serialize(value, GraphOptions(false), NodeInfo()));
        Assert.Null(tree.Element("left")!.Attribute(XName.Get("nil", Xsi))); Assert.Null(tree.Element("right")!.Attribute(XName.Get("nil", Xsi)));
        Assert.Equal(2, tree.Element("left")!.Elements().Count()); Assert.Equal(2, tree.Element("right")!.Elements().Count());
        var options = GraphOptions(true); options.MakeReadOnly(); Assert.True(new XmlSerializerOptions(options).IgnoreReferenceCycles);
        Assert.Throws<InvalidOperationException>(() => options.IgnoreReferenceCycles = false);
    }

    [Fact]
    public void Cycle_nil_is_not_omission_or_a_nullable_input_or_depth_bypass()
    {
        var value = new Node(); value.Left = value;
        var options = GraphOptions(true); options.IgnoreNullValues = true;
        var tree = XElement.Parse(S.Serialize(value, options, NodeInfo()));
        Assert.NotNull(tree.Element("left")); Assert.Null(tree.Element("right"));
        Assert.Equal("true", tree.Element("left")!.Attribute(XName.Get("nil", Xsi))!.Value);
        var strict = new XmlTypeInfo<Node>("node", () => new Node(), [new XmlPropertyInfo("left", typeof(Node), o => ((Node)o).Left,
            (o,v) => ((Node)o).Left = (Node?)v, XmlMemberKind.Element, "", false, 0, null, false, false)]);
        var read = GraphOptions(true); read.RespectNullableAnnotations = true;
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<node><left xmlns:i='" + Xsi + "' i:nil='true'/></node>", read, strict));
        var shallow = GraphOptions(true); shallow.MaxDepth = 1;
        Assert.Throws<XmlProcessingException>(() => S.Serialize(value, shallow, NodeInfo()));
    }

    private static XmlTypeInfo<Animal> AnimalInfo(Func<object>? create = null) => new("animal", create is null ? () => new Animal() : () => (Animal)create(), []);
    private static XmlTypeInfo<Dog> DogInfo() => new("dog", () => new Dog(), [new XmlPropertyInfo("age", typeof(int), o => ((Dog)o).Age, (o,v) => ((Dog)o).Age = (int)v!)], "", null, null, null, onDeserialized: o => ((Dog)o).Done = true);
    private static XmlTypeInfo<Animal> Polymorphic() => AnimalInfo().WithDerivedTypes([new("dog", DogInfo())]);

    [Fact]
    public void Explicit_root_discriminator_selects_derived_contract_and_callback()
    {
        var info = Polymorphic();
        var tree = XElement.Parse(S.Serialize<Animal>(new Dog { Age = 7 }, new XmlSerializerOptions(), info));
        Assert.Equal("animal", tree.Name.LocalName); Assert.Equal("dog", tree.Attribute(XName.Get("type", Poly))!.Value); Assert.Equal("7", tree.Element("age")!.Value);
        var dog = Assert.IsType<Dog>(S.Deserialize("<animal xmlns:p='" + Poly + "' p:type='dog'><age>8</age></animal>", new XmlSerializerOptions(), info));
        Assert.Equal(8, dog.Age); Assert.True(dog.Done);
        Assert.Throws<NotSupportedException>(() => S.Serialize<Animal>(new Cat(), new XmlSerializerOptions(), info));
    }

    [Theory]
    [InlineData("<animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='cat'/>")]
    [InlineData("<animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='dog' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>")]
    public void Invalid_discriminators_reject(string xml) => Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml, new XmlSerializerOptions(), Polymorphic()));

    [Fact]
    public void Derived_registration_and_selected_converter_reject_without_fallback()
    {
        Assert.Throws<ArgumentException>(() => AnimalInfo().WithDerivedTypes([new("same", DogInfo()), new("same", DogInfo())]));
        var options = new XmlSerializerOptions(); options.Converters.Add(new DogConverter());
        Assert.Throws<NotSupportedException>(() => S.Serialize<Animal>(new Dog(), options, Polymorphic()));
        var wrong = new XmlTypeInfo(typeof(Dog), "dog", () => new Animal(), []);
        var info = AnimalInfo().WithDerivedTypes([new("dog", wrong)]);
        Assert.Throws<InvalidOperationException>(() => S.Deserialize("<animal xmlns:p='" + Poly + "' p:type='dog'/>", new XmlSerializerOptions(), info));
    }

    [Fact]
    public void Nested_values_do_not_use_root_discriminators()
    {
        var info = new XmlTypeInfo<Node>("outer", () => new Node(), [new XmlPropertyInfo("pet", typeof(Animal), _ => new Dog { Age = 9 }, null)]);
        var options = new XmlSerializerOptions { TypeInfoResolver = new FixedResolver(Polymorphic()) };
        Assert.Throws<NotSupportedException>(() => S.Serialize(new Node(), options, info));
    }

    [Fact]
    public void Reflection_getter_only_population_uses_callback_initialized_list()
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(EverydayPopulation))!;
        var result = Assert.IsType<EverydayPopulation>(S.Deserialize("<p><items><Item>4</Item></items></p>", new XmlSerializerOptions(), info));
        Assert.Same(result.Original, result.Items); Assert.Equal(new[] { 1, 2, 4, 3 }, result.Items);
        Assert.Equal(XmlObjectCreationHandling.Populate, Assert.Single(info.Properties).ObjectCreationHandling);
    }

    [Fact]
    public void Reflection_fields_match_explicit_metadata_and_ignore_unannotated_fields()
    {
        var reflected = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(EverydayFields))!;
        var manual = new XmlTypeInfo<EverydayFields>("fields", () => new EverydayFields(), [new XmlPropertyInfo("n", typeof(int), o => ((EverydayFields)o).Number, (o,v) => ((EverydayFields)o).Number = (int)v!)]);
        var value = new EverydayFields { Number = 7, Ignored = 99 };
        Assert.Equal("<fields><n>7</n></fields>", S.Serialize(value, new XmlSerializerOptions(), manual));
        Assert.Equal("<fields><n>7</n></fields>", S.Serialize((object)value, new XmlSerializerOptions(), reflected));
        var result = Assert.IsType<EverydayFields>(S.Deserialize("<fields><n>8</n></fields>", new XmlSerializerOptions(), reflected)); Assert.Equal(8, result.Number); Assert.Equal(0, result.Ignored);
    }

    [Theory]
    [InlineData(typeof(EverydayReadonlyField))] [InlineData(typeof(EverydayStaticField))] [InlineData(typeof(EverydayListField))]
    public void Unsupported_field_opt_ins_reject(Type type) => Assert.Throws<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type));

    public sealed class Population { public List<int>? Items = [1]; public List<string> Trace = []; }
    public sealed class Node { public Node? Left; public Node? Right; }
    public class Animal { }
    public sealed class Dog : Animal { public int Age; public bool Done; }
    public sealed class Cat : Animal { }
    private sealed class FixedResolver(XmlTypeInfo info) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => type == info.Type ? info : null; }
    private sealed class Factory(Func<Type, XmlSerializerOptions, XmlConverter?> create) : XmlConverterFactory
    { public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(int); public override XmlConverter? CreateConverter(Type typeToConvert, XmlSerializerOptions options) => create(typeToConvert, options); }
    private sealed class IntConverter(int value) : XmlConverter<int>
    { public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { reader.Skip(); return value; } public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int item, XmlSerializerOptions options) => writer.WriteValue(value); }
    private sealed class TextConverter : XmlConverter<string>
    { public override string Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString(); public override void Write(global::System.Text.Xml.CoreXmlWriter writer, string value, XmlSerializerOptions options) => writer.WriteString(value); }
    private sealed class ListConverter : XmlConverter<List<int>>
    { public override List<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { reader.Skip(); return []; } public override void Write(global::System.Text.Xml.CoreXmlWriter writer, List<int> value, XmlSerializerOptions options) { } }
    private sealed class DogConverter : XmlConverter<Dog>
    { public override Dog Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { reader.Skip(); return new(); } public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Dog value, XmlSerializerOptions options) { } }
}

public class EverydayPopulateBase
{
    [XmlElement("items"), XmlObjectCreationHandling(XmlObjectCreationHandling.Populate)] public virtual List<int> Items { get; set; } = [1];
}
[XmlRoot("p")] public sealed class EverydayReplace : EverydayPopulateBase
{
    [XmlElement("items"), XmlObjectCreationHandling(XmlObjectCreationHandling.Replace)] public override List<int> Items { get; set; } = [2];
}

[XmlRoot("p")] public sealed class EverydayPopulation : IXmlOnDeserializing, IXmlOnDeserialized
{
    [XmlElement("items"), XmlObjectCreationHandling(XmlObjectCreationHandling.Populate)] public List<int> Items { get; } = [1];
    public readonly List<int> Original;
    public EverydayPopulation() => Original = Items;
    public void OnDeserializing() => Items.Add(2);
    public void OnDeserialized() => Items.Add(3);
}

[XmlRoot("fields")] public sealed class EverydayFields { [XmlElement("n")] public int Number; public int Ignored; }
public sealed class EverydayReadonlyField { [XmlElement("n")] public readonly int Number; }
public sealed class EverydayStaticField { [XmlElement("n")] public static int Number; }
public sealed class EverydayListField { [XmlElement("n")] public List<int> Numbers = []; }
