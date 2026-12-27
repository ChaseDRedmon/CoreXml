using System.Collections.Concurrent;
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

public sealed class EverydayTypedContractsTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Poly = "urn:system-text-xml:polymorphism:v1";
    private static XmlTypeInfo<int> Number() => new("n", null, []);

    [Test]
    public void First_matching_factory_wins_and_copy_resolves_afresh_with_frozen_owner()
    {
        int calls = 0;
        var owners = new List<XmlSerializerOptions>();
        var factory = new Factory((_, o) => { calls++; owners.Add(o); o.IsReadOnly.ShouldBeTrue(); return new IntConverter(calls); });
        var options = new XmlSerializerOptions(); options.Converters.Add(factory); options.Converters.Add(new IntConverter(99));
        XElement.Parse(S.Serialize(7, options, Number())).Value.ShouldBe("1");
        S.Deserialize("<n>ignored</n>", options, Number()).ShouldBe(1);
        calls.ShouldBe(1);
        var copy = new XmlSerializerOptions(options);
        XElement.Parse(S.Serialize(7, copy, Number())).Value.ShouldBe("2");
        owners[0].ShouldBeSameAs(options); owners[1].ShouldBeSameAs(copy);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.Converters.Add(new IntConverter(3)));
        var direct = new XmlSerializerOptions(); direct.Converters.Add(new IntConverter(8)); direct.Converters.Add(factory);
        XElement.Parse(S.Serialize(0, direct, Number())).Value.ShouldBe("8"); calls.ShouldBe(2);
    }
    [TestCase(0)] [TestCase(1)] [TestCase(2)]
    public void Invalid_factory_results_do_not_fall_back_and_are_not_cached(int kind)
    {
        int calls = 0;
        var factory = new Factory((_, _) => { calls++; return kind switch { 0 => null, 1 => new TextConverter(), _ => new Factory((_, _) => null) }; });
        var options = new XmlSerializerOptions(); options.Converters.Add(factory); options.Converters.Add(new IntConverter(9));
        for (int i = 0; i < 2; i++) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(0, options, Number()));
        calls.ShouldBe(2);
    }

    [Test]
    public void Factory_fault_identity_retry_and_same_thread_cycle()
    {
        int calls = 0; var failure = new IOException("factory");
        var options = new XmlSerializerOptions();
        options.Converters.Add(new Factory((_, _) => ++calls == 1 ? throw failure : new IntConverter(4)));
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize(0, options, Number())).ShouldBeSameAs(failure);
        XElement.Parse(S.Serialize(0, options, Number())).Value.ShouldBe("4"); calls.ShouldBe(2);
        var cyclic = new XmlSerializerOptions();
        cyclic.Converters.Add(new Factory((_, o) => { S.Serialize(0, o, Number()); return new IntConverter(1); }));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(0, cyclic, Number()));
    }

    [Test]
    public void Concurrent_factory_resolution_publishes_one_winner()
    {
        int calls = 0; var options = new XmlSerializerOptions();
        options.Converters.Add(new Factory((_, o) => { o.ShouldBeSameAs(options); return new IntConverter(Interlocked.Increment(ref calls)); }));
        options.MakeReadOnly(); var values = new ConcurrentBag<string>();
        Parallel.For(0, 32, _ => values.Add(XElement.Parse(S.Serialize(0, options, Number())).Value));
        values.Distinct(StringComparer.Ordinal).ShouldHaveSingleItem(); calls.ShouldBeInRange(1,32);
        XElement.Parse(S.Serialize(0, options, Number())).Value.ShouldBe(values.First());
    }

    private static XmlTypeInfo<Population> PopulationInfo(Population value, XmlObjectCreationHandling mode = XmlObjectCreationHandling.Populate) =>
        new("p", () => value, [new XmlPropertyInfo("items", typeof(List<int>), o => ((Population)o).Items, null,
            XmlMemberKind.Element, "", false, 0, null, true, true, null, mode)], "", null, null,
            onDeserializing: o => ((Population)o).Trace.Add("before"), onDeserialized: o => ((Population)o).Trace.Add("after"));

    [Test]
    public void Population_keeps_list_identity_and_callbacks_bracket_append()
    {
        var value = new Population(); var items = value.Items;
        var result = S.Deserialize("<p><items><Item>2</Item><Item>3</Item></items></p>", new XmlSerializerOptions(), PopulationInfo(value));
        result.ShouldBeSameAs(value); result!.Items.ShouldBeSameAs(items); items.ShouldBe(new[] { 1, 2, 3 });
        NUnit.Framework.Assert.That(value.Trace, Is.EqualTo(new[] { "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [TestCase("<p><items><Item>2</Item><Item>bad</Item></items></p>",2)]
    [TestCase("<p><items><Item>2</Item></items><items/></p>",2)]
    [TestCase("<p><items xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></p>",1)]
    public void Population_failure_keeps_partial_effects_without_success_callback(string xml, int count)
    {
        var value = new Population();
        var error = TestRecord.Exception(() => S.Deserialize(xml, new XmlSerializerOptions(), PopulationInfo(value)));
        if (xml.Contains("bad", StringComparison.Ordinal)) error.ShouldBeOfType<FormatException>();
        else error.ShouldBeOfType<XmlProcessingException>();
        value.Items!.Count.ShouldBe(count); NUnit.Framework.Assert.That(value.Trace, Is.EqualTo(new[] { "before" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void Population_rejects_null_existing_list_and_selected_converter()
    {
        var value = new Population { Items = null };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<p><items/></p>", new XmlSerializerOptions(), PopulationInfo(value)));
        var options = new XmlSerializerOptions(); options.Converters.Add(new ListConverter());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<p><items/></p>", options, PopulationInfo(new Population())));
        var replacement = new Population();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<p><items><Item>9</Item></items></p>", new XmlSerializerOptions(), PopulationInfo(replacement, XmlObjectCreationHandling.Replace)));
        replacement.Items.ShouldBe(new[] { 1 });
    }

    [Test]
    public void Reflection_override_can_replace_inherited_population_policy()
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(EverydayReplace))!;
        info.Properties.ShouldHaveSingleItem().ObjectCreationHandling.ShouldBe(XmlObjectCreationHandling.Replace);
        var result = S.Deserialize("<p><items><Item>9</Item></items></p>", new XmlSerializerOptions(), info).ShouldBeOfType<EverydayReplace>();
        result.Items.ShouldBe(new[] { 9 });
        var options = new XmlSerializerOptions(); options.Converters.Add(new ListConverter());
        result = S.Deserialize("<p><items/></p>", options, info).ShouldBeOfType<EverydayReplace>();
        result.Items.ShouldBeEmpty();
    }

    private static XmlTypeInfo<Node> NodeInfo() => new("node", () => new Node(), [
        new XmlPropertyInfo("left", typeof(Node), o => ((Node)o).Left, (o,v) => ((Node)o).Left = (Node?)v),
        new XmlPropertyInfo("right", typeof(Node), o => ((Node)o).Right, (o,v) => ((Node)o).Right = (Node?)v)]);
    private static XmlSerializerOptions GraphOptions(bool ignore) => new() { IgnoreReferenceCycles = ignore, TypeInfoResolver = new FixedResolver(NodeInfo()) };

    [Test]
    public void Cycles_throw_by_default_or_write_nil_but_shared_DAG_is_not_a_cycle()
    {
        var value = new Node(); value.Left = value;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(value, GraphOptions(false), NodeInfo()));
        var tree = XElement.Parse(S.Serialize(value, GraphOptions(true), NodeInfo()));
        tree.Element("left")!.Attribute(XName.Get("nil", Xsi))!.Value.ShouldBe("true");
        S.Deserialize("<node><left xmlns:i='" + Xsi + "' i:nil='true'/></node>", GraphOptions(true), NodeInfo())!.Left.ShouldBeNull();
        var leaf = new Node(); value.Left = value.Right = leaf;
        tree = XElement.Parse(S.Serialize(value, GraphOptions(false), NodeInfo()));
        tree.Element("left")!.Attribute(XName.Get("nil", Xsi)).ShouldBeNull(); tree.Element("right")!.Attribute(XName.Get("nil", Xsi)).ShouldBeNull();
        tree.Element("left")!.Elements().Count().ShouldBe(2); tree.Element("right")!.Elements().Count().ShouldBe(2);
        var options = GraphOptions(true); options.MakeReadOnly(); new XmlSerializerOptions(options).IgnoreReferenceCycles.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.IgnoreReferenceCycles = false);
    }

    [Test]
    public void Cycle_nil_is_not_omission_or_a_nullable_input_or_depth_bypass()
    {
        var value = new Node(); value.Left = value;
        var options = GraphOptions(true); options.IgnoreNullValues = true;
        var tree = XElement.Parse(S.Serialize(value, options, NodeInfo()));
        tree.Element("left").ShouldNotBeNull(); tree.Element("right").ShouldBeNull();
        tree.Element("left")!.Attribute(XName.Get("nil", Xsi))!.Value.ShouldBe("true");
        var strict = new XmlTypeInfo<Node>("node", () => new Node(), [new XmlPropertyInfo("left", typeof(Node), o => ((Node)o).Left,
            (o,v) => ((Node)o).Left = (Node?)v, XmlMemberKind.Element, "", false, 0, null, false, false)]);
        var read = GraphOptions(true); read.RespectNullableAnnotations = true;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<node><left xmlns:i='" + Xsi + "' i:nil='true'/></node>", read, strict));
        var shallow = GraphOptions(true); shallow.MaxDepth = 1;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(value, shallow, NodeInfo()));
    }

    private static XmlTypeInfo<Animal> AnimalInfo(Func<object>? create = null) => new("animal", create is null ? () => new Animal() : () => (Animal)create(), []);
    private static XmlTypeInfo<Dog> DogInfo() => new("dog", () => new Dog(), [new XmlPropertyInfo("age", typeof(int), o => ((Dog)o).Age, (o,v) => ((Dog)o).Age = (int)v!)], "", null, null, null, onDeserialized: o => ((Dog)o).Done = true);
    private static XmlTypeInfo<Animal> Polymorphic() => AnimalInfo().WithDerivedTypes([new("dog", DogInfo())]);

    [Test]
    public void Explicit_root_discriminator_selects_derived_contract_and_callback()
    {
        var info = Polymorphic();
        var tree = XElement.Parse(S.Serialize<Animal>(new Dog { Age = 7 }, new XmlSerializerOptions(), info));
        tree.Name.LocalName.ShouldBe("animal"); tree.Attribute(XName.Get("type", Poly))!.Value.ShouldBe("dog"); tree.Element("age")!.Value.ShouldBe("7");
        var dog = S.Deserialize("<animal xmlns:p='" + Poly + "' p:type='dog'><age>8</age></animal>", new XmlSerializerOptions(), info).ShouldBeOfType<Dog>();
        dog.Age.ShouldBe(8); dog.Done.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize<Animal>(new Cat(), new XmlSerializerOptions(), info));
    }
    [TestCase("<animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='cat'/>")]
    [TestCase("<animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='dog' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>")]
    public void Invalid_discriminators_reject(string xml) => ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, new XmlSerializerOptions(), Polymorphic()));

    [Test]
    public void Derived_registration_and_selected_converter_reject_without_fallback()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => AnimalInfo().WithDerivedTypes([new("same", DogInfo()), new("same", DogInfo())]));
        var options = new XmlSerializerOptions(); options.Converters.Add(new DogConverter());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize<Animal>(new Dog(), options, Polymorphic()));
        var wrong = new XmlTypeInfo(typeof(Dog), "dog", () => new Animal(), []);
        var info = AnimalInfo().WithDerivedTypes([new("dog", wrong)]);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize("<animal xmlns:p='" + Poly + "' p:type='dog'/>", new XmlSerializerOptions(), info));
    }

    [Test]
    public void Nested_values_do_not_use_root_discriminators()
    {
        var info = new XmlTypeInfo<Node>("outer", () => new Node(), [new XmlPropertyInfo("pet", typeof(Animal), _ => new Dog { Age = 9 }, null)]);
        var options = new XmlSerializerOptions { TypeInfoResolver = new FixedResolver(Polymorphic()) };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new Node(), options, info));
    }

    [Test]
    public void Reflection_getter_only_population_uses_callback_initialized_list()
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(EverydayPopulation))!;
        var result = S.Deserialize("<p><items><Item>4</Item></items></p>", new XmlSerializerOptions(), info).ShouldBeOfType<EverydayPopulation>();
        result.Items.ShouldBeSameAs(result.Original); result.Items.ShouldBe(new[] { 1, 2, 4, 3 });
        info.Properties.ShouldHaveSingleItem().ObjectCreationHandling.ShouldBe(XmlObjectCreationHandling.Populate);
    }

    [Test]
    public void Reflection_fields_match_explicit_metadata_and_ignore_unannotated_fields()
    {
        var reflected = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(EverydayFields))!;
        var manual = new XmlTypeInfo<EverydayFields>("fields", () => new EverydayFields(), [new XmlPropertyInfo("n", typeof(int), o => ((EverydayFields)o).Number, (o,v) => ((EverydayFields)o).Number = (int)v!)]);
        var value = new EverydayFields { Number = 7, Ignored = 99 };
        S.Serialize(value, new XmlSerializerOptions(), manual).ShouldBe("<fields><n>7</n></fields>");
        S.Serialize((object)value, new XmlSerializerOptions(), reflected).ShouldBe("<fields><n>7</n></fields>");
        var result = S.Deserialize("<fields><n>8</n></fields>", new XmlSerializerOptions(), reflected).ShouldBeOfType<EverydayFields>(); result.Number.ShouldBe(8); result.Ignored.ShouldBe(0);
    }
    [TestCase(typeof(EverydayReadonlyField))] [TestCase(typeof(EverydayStaticField))] [TestCase(typeof(EverydayListField))]
    public void Unsupported_field_opt_ins_reject(Type type) => ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type));

    public sealed class Population { public List<int>? Items = [1]; public List<string> Trace = []; }
    public sealed class Node { public Node? Left; public Node? Right; }
    public class Animal { }
    public sealed class Dog : Animal { public int Age; public bool Done; }
    public sealed class Cat : Animal { }
    private sealed class FixedResolver(XmlTypeInfo info) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => type == info.Type ? info : null; }
    private sealed class Factory(Func<Type, XmlSerializerOptions, XmlConverter?> create) : XmlConverterFactory
    { public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(int); public override XmlConverter? CreateConverter(Type typeToConvert, XmlSerializerOptions options) => create(typeToConvert, options); }
    private sealed class IntConverter(int value) : XmlConverter<int>
    { public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { reader.Skip(); return value; } public override void Write(global::CoreXml.CoreXmlWriter writer, int item, XmlSerializerOptions options) => writer.WriteValue(value); }
    private sealed class TextConverter : XmlConverter<string>
    { public override string Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString(); public override void Write(global::CoreXml.CoreXmlWriter writer, string value, XmlSerializerOptions options) => writer.WriteString(value); }
    private sealed class ListConverter : XmlConverter<List<int>>
    { public override List<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { reader.Skip(); return []; } public override void Write(global::CoreXml.CoreXmlWriter writer, List<int> value, XmlSerializerOptions options) { } }
    private sealed class DogConverter : XmlConverter<Dog>
    { public override Dog Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { reader.Skip(); return new(); } public override void Write(global::CoreXml.CoreXmlWriter writer, Dog value, XmlSerializerOptions options) { } }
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
