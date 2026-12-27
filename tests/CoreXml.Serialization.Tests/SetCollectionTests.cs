using System.Xml;
using System.Xml.Linq;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class SetCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    [TestCase(false)]
    [TestCase(true)]
    public void Closed_set_roots_use_default_equality_and_unqualified_items(bool contractInterface)
    {
        Type type = contractInterface ? typeof(ISet<int>) : typeof(HashSet<int>);
        string rootName = contractInterface ? "ISet" : "HashSet";
        var set = Serializer.Deserialize($"<{rootName}><Item>1</Item><Item>01</Item><Item>2</Item></{rootName}>", type).ShouldBeOfType<HashSet<int>>();
        set.SetEquals([1, 2]).ShouldBeTrue();
        set.Comparer.ShouldBeSameAs(EqualityComparer<int>.Default);
        var root = XElement.Parse(Serializer.Serialize(set, type));
        root.Name.ShouldBe(XName.Get(rootName));
        NUnit.Framework.Assert.That(root.Elements().Select(e => e.Value), Is.EqualTo(set.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture))).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        root.Elements().ShouldAllMatch(e => e.Name.ShouldBe(XName.Get("Item")));
    }

    [Test]
    public void Absent_nil_empty_and_nullable_items_remain_distinct()
    {
        Serializer.Deserialize<SetMemberModel>("<SetMemberModel/>")!.Items!.SetEquals([42]).ShouldBeTrue();
        Serializer.Deserialize<SetMemberModel>($"<SetMemberModel><Items xmlns:xsi='{Xsi}' xsi:nil='true'/></SetMemberModel>")!.Items.ShouldBeNull();
        (Serializer.Deserialize<SetMemberModel>("<SetMemberModel><Items/></SetMemberModel>")!.Items!).ShouldBeEmpty();
        Serializer.Deserialize<ISet<int>>($"<ISet xmlns:xsi='{Xsi}' xsi:nil='true'/>").ShouldBeNull();
        var references = Serializer.Deserialize<HashSet<string?>>($"<HashSet xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/></HashSet>")!;
        references.SetEquals([null, ""]).ShouldBeTrue();
        var nullable = Serializer.Deserialize<ISet<int?>>($"<ISet xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item>01</Item></ISet>")!;
        nullable.SetEquals([null, 1]).ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<HashSet<int>>($"<HashSet xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></HashSet>"));
        Serializer.Serialize<ISet<int>?>(null).ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Writes_escape_content_and_do_not_restore_a_custom_comparer()
    {
        ISet<string> value = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a<&", "B" };
        string xml = Serializer.Serialize(value);
        xml.ShouldContain("a&lt;&amp;",Shouldly.Case.Sensitive);
        XElement.Parse(xml).Elements("Item").Select(e => e.Value).ToArray().ShouldBe(value.ToArray());
        var result = Serializer.Deserialize<ISet<string>>("<ISet><Item>a</Item><Item>A</Item></ISet>").ShouldBeOfType<HashSet<string>>();
        result.Count.ShouldBe(2);
    }

    [Test]
    public void Every_duplicate_wire_item_converts_once_and_later_failure_does_not_undo_effects()
    {
        var converter = new CountingIntConverter();
        var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var set = Serializer.Deserialize<ISet<int>>("<ISet><Item>1</Item><Item>01</Item><Item>2</Item></ISet>", options)!;
        set.SetEquals([1, 2]).ShouldBeTrue(); converter.Reads.ShouldBe(3);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ISet<int>>("<ISet><Item>1</Item><Item>01</Item><Item>bad</Item></ISet>", options)).InnerException.ShouldBeOfType<FormatException>();
        converter.Reads.ShouldBe(6);
    }

    [Test]
    public void Exact_collection_converter_precedes_shape_but_nil_precedes_converter()
    {
        var converter = new SetConverter();
        var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Serializer.Deserialize<HashSet<int>>("<HashSet>opaque</HashSet>", options)!.SetEquals([99]).ShouldBeTrue();
        Serializer.Serialize(new HashSet<int> { 1 }, options).ShouldContain(">opaque<",Shouldly.Case.Sensitive);
        converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(1);
        Serializer.Deserialize<ISet<int>>("<ISet><Item>1</Item></ISet>", options)!.SetEquals([1]).ShouldBeTrue();
        Serializer.Deserialize<HashSet<int>>($"<HashSet xmlns:xsi='{Xsi}' xsi:nil='true'/>", options).ShouldBeNull();
        converter.Reads.ShouldBe(1);
    }

    [Test]
    public void Hash_and_equality_faults_keep_original_exception_identity_on_repeated_invocation()
    {
        var hashOptions = new XmlSerializerOptions();
        int before = HashFailure.HashCalls;
        for (int i = 0; i < 3; i++)
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<ISet<HashFailure>>("<ISet><Item><Number>1</Number></Item></ISet>", hashOptions)).ShouldBeSameAs(HashFailure.Failure);
        HashFailure.HashCalls.ShouldBe(before + 3);
        var equalityOptions = new XmlSerializerOptions();
        before = EqualityFailure.HashCalls;
        for (int i = 0; i < 3; i++)
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<HashSet<EqualityFailure>>("<HashSet><Item><Number>1</Number></Item><Item><Number>2</Number></Item></HashSet>", equalityOptions)).ShouldBeSameAs(EqualityFailure.Failure);
        EqualityFailure.HashCalls.ShouldBe(before + 6);
    }

    [Test]
    public void Concurrent_reads_share_options_and_invokers_but_not_population_targets()
    {
        var options = new XmlSerializerOptions();
        var results = new ISet<int>[32];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<ISet<int>>($"<ISet><Item>{i}</Item><Item>{i + 1}</Item><Item>{i}</Item></ISet>", options)!);
        options.IsReadOnly.ShouldBeTrue();
        for (int i = 0; i < results.Length; i++) results[i].SetEquals([i, i + 1]).ShouldBeTrue();
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
    }

    [Test]
    public void Reflection_manual_generated_and_context_routes_share_nested_set_wire()
    {
        const string xml = "<sets><Values xmlns='urn:values'><Item xmlns=''><Number>17</Number></Item></Values><Nested><Item><Item>1</Item><Item>2</Item></Item></Nested></sets>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(SetParityModel))!;
        var manual = new XmlTypeInfo(typeof(SetParityModel), "sets", static () => new SetParityModel(), reflection.Properties);
        var context = new SetParityContext();
        context.GetTypeInfo(typeof(SetLeaf)).ShouldNotBeNull();
        var wires = new List<string>();
        foreach (var info in new[] { reflection, manual, context.SetParityModel })
        {
            var copy = Serializer.Deserialize(xml, new XmlSerializerOptions(), info).ShouldBeOfType<SetParityModel>();
            copy.Values.ShouldHaveSingleItem().Number.ShouldBe(17);
            copy.Nested.ShouldHaveSingleItem().ShouldBe(new[] { 1, 2 });
            wires.Add(Serializer.Serialize(copy, new XmlSerializerOptions(), info));
        }
        wires.ShouldAllMatch(wire => XElement.Parse(wire).ToString(SaveOptions.DisableFormatting).ShouldBe(XElement.Parse(xml).ToString(SaveOptions.DisableFormatting)));
        var generated = Serializer.Deserialize<SetParityModel>(xml, context)!;
        generated.Values.ShouldHaveSingleItem().Number.ShouldBe(17);
        Serializer.Serialize(generated, context).ShouldBe(wires[0]);
    }

    [Test]
    public void Structural_names_limits_and_document_completion_still_apply()
    {
        const string xml = "<ISet><Item>1</Item><Item>01</Item></ISet>";
        (Serializer.Deserialize<ISet<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })!).ShouldHaveSingleItem();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ISet<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ISet<List<int>>>("<ISet><Item><Item>1</Item></Item></ISet>", new XmlSerializerOptions { MaxDepth = 2 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ISet<int>>("<ISet><x:Item xmlns:x='urn:x'>1</x:Item></ISet>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ISet<int>>("<!DOCTYPE ISet [<!ENTITY x '1'>]><ISet><Item>&x;</Item></ISet>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ISet<int>>(xml + "<extra/>"));
    }
    [TestCase(typeof(DerivedSet))]
    [TestCase(typeof(SortedSet<int>))]
    [TestCase(typeof(IReadOnlySet<int>))]
    [TestCase(typeof(Queue<int>))]
    public void Other_declared_collection_shapes_are_not_silently_admitted(Type type)
    {
        if (type == typeof(Queue<int>))
        {
            const string input = "<Queue><Item>1</Item><Item>2</Item><Item>3</Item></Queue>";
            var value = Serializer.Deserialize(input, type).ShouldBeOfType<Queue<int>>();
            value.ToArray().ShouldBe(new[] { 1, 2, 3 });
            string wire = Serializer.Serialize(value, type);
            NUnit.Framework.Assert.That(XElement.Parse(wire).Elements("Item").Select(e => e.Value), Is.EqualTo(new[] { 1, 2, 3 }.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture))).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            value.ToArray().ShouldBe(System.Text.Json.JsonSerializer.Deserialize<Queue<int>>("[1,2,3]")!.ToArray());
        }
        else if (type == typeof(SortedSet<int>))
        {
            const string input = "<SortedSet><Item>3</Item><Item>1</Item><Item>3</Item></SortedSet>";
            var value = Serializer.Deserialize(input, type).ShouldBeOfType<SortedSet<int>>();
            value.ToArray().ShouldBe(new[] { 1, 3 });
            Serializer.Serialize(value, type).ShouldBe("<SortedSet><Item>1</Item><Item>3</Item></SortedSet>");
            value.ToArray().ShouldBe(System.Text.Json.JsonSerializer.Deserialize<SortedSet<int>>("[3,1,3]")!.ToArray());
        }
        else if (type == typeof(IReadOnlySet<int>))
        {
            const string input = "<IReadOnlySet><Item>3</Item><Item>1</Item><Item>3</Item></IReadOnlySet>";
            var value = Serializer.Deserialize(input, type).ShouldBeOfType<HashSet<int>>();
            value.OrderBy(x => x).ToArray().ShouldBe(new[] { 1, 3 });
            XElement.Parse(Serializer.Serialize(value, type)).Elements("Item").Select(e => int.Parse(e.Value, System.Globalization.CultureInfo.InvariantCulture)).OrderBy(x => x).ToArray().ShouldBe([1, 3]);
        }
        else ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<anything/>", type));
    }

    public sealed class DerivedSet : HashSet<int> { }
    public sealed class HashFailure
    {
        internal static readonly Exception Failure = new InvalidOperationException("hash");
        internal static int HashCalls;
        public int Number { get; set; }
        public override int GetHashCode() { HashCalls++; throw Failure; }
    }
    public sealed class EqualityFailure
    {
        internal static readonly Exception Failure = new InvalidOperationException("equality");
        internal static int HashCalls;
        public int Number { get; set; }
        public override int GetHashCode() { HashCalls++; return 0; }
        public override bool Equals(object? obj) => throw Failure;
    }
    private sealed class CountingIntConverter : XmlConverter<int>
    {
        internal int Reads;
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class SetConverter : XmlConverter<HashSet<int>>
    {
        internal int Reads, Writes;
        public override HashSet<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return [99]; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, HashSet<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

public sealed class SetMemberModel { public HashSet<int>? Items { get; set; } = [42]; }
public sealed class SetLeaf { public int Number { get; set; } }
[XmlRoot("sets")]
public sealed class SetParityModel
{
    [XmlElement("Values", Namespace = "urn:values")] public ISet<SetLeaf> Values { get; set; } = new HashSet<SetLeaf>();
    public HashSet<List<int>> Nested { get; set; } = [];
}
[XmlSerializable(typeof(SetParityModel))]
public partial class SetParityContext : XmlSerializerContext { }
