using System.Collections.Concurrent;
using System.Xml;
using System.Xml.Linq;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class LinkedListCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Test]
    public void Generic_runtime_and_byte_stream_roots_preserve_forward_order_and_duplicates_without_draining()
    {
        const string xml = "<LinkedList><Item>1</Item><Item>2</Item><Item>1</Item></LinkedList>";
        var generic = Serializer.Deserialize<LinkedList<int>>(xml)!;
        var runtime = Serializer.Deserialize(xml, typeof(LinkedList<int>)).ShouldBeOfType<LinkedList<int>>();
        generic.ShouldBeOfType<LinkedList<int>>(); runtime.ShouldNotBeSameAs(generic);
        foreach (var value in new[] { generic, runtime })
        {
            value.ToList().ShouldBe(new[] { 1, 2, 1 });
            value.Last!.Value.ShouldBe(1);
            value.Last.Previous!.Value.ShouldBe(2);
            value.Last.Previous.Previous.ShouldBeSameAs(value.First);
            value.First!.Previous.ShouldBeNull(); value.Last.Next.ShouldBeNull();
            Serializer.Serialize(value).ShouldBe(xml);
            value.ToList().ShouldBe(new[] { 1, 2, 1 });
        }
        runtime.First!.Value.ShouldBe(1); runtime.RemoveFirst();
        runtime.First!.Value.ShouldBe(2); runtime.RemoveFirst();
        runtime.First!.Value.ShouldBe(1); runtime.RemoveFirst(); runtime.ShouldBeEmpty();
        using var stream = new MemoryStream(Serializer.SerializeToUtf8Bytes(generic));
        Serializer.Deserialize<LinkedList<int>>(stream)!.ToList().ShouldBe(new[] { 1, 2, 1 });
        stream.CanRead.ShouldBeTrue();
    }

    [Test]
    public void Missing_nil_empty_and_repeated_nil_items_keep_distinct_meanings()
    {
        Serializer.Deserialize<LinkedListMemberModel>("<LinkedListMemberModel/>")!.Values!.ToList().ShouldBe(new[] { 42 });
        Serializer.Deserialize<LinkedListMemberModel>($"<LinkedListMemberModel><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></LinkedListMemberModel>")!.Values.ShouldBeNull();
        (Serializer.Deserialize<LinkedListMemberModel>("<LinkedListMemberModel><Values/></LinkedListMemberModel>")!.Values!).ShouldBeEmpty();
        Serializer.Deserialize<LinkedList<int>>($"<LinkedList xmlns:xsi='{Xsi}' xsi:nil='true'/>").ShouldBeNull();
        var references = Serializer.Deserialize<LinkedList<string?>>($"<LinkedList xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></LinkedList>")!;
        NUnit.Framework.Assert.That(references.ToList(), Is.EqualTo(new string?[] { null, "", null, "a<&" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        Serializer.Serialize(references).ShouldContain("a&lt;&amp;",Shouldly.Case.Sensitive);
        Serializer.Deserialize<LinkedList<int?>>($"<LinkedList xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/></LinkedList>")!.ToList().ShouldBe(new int?[] { null, 1, null });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<int>>($"<LinkedList xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></LinkedList>"));
        var existing = new GetterOnly();
        var definition = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var info = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, definition.Properties);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), info));
        existing.Values.ToList().ShouldBe(new[] { 42 });
        Serializer.Serialize(existing).ShouldContain("<Item>42</Item>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Items_convert_once_and_later_format_or_document_failure_keeps_earlier_effects()
    {
        var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var value = Serializer.Deserialize<LinkedList<int>>("<LinkedList><Item>1</Item><Item>01</Item><Item>2</Item></LinkedList>", options)!;
        value.ToList().ShouldBe(new[] { 1, 1, 2 }); converter.Reads.ShouldBe(3);
        Serializer.Serialize(value, options).ShouldBe("<LinkedList><Item>1</Item><Item>1</Item><Item>2</Item></LinkedList>");
        converter.Writes.ShouldBe(3);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<int>>("<LinkedList><Item>1</Item><Item>bad</Item></LinkedList>", options)).InnerException.ShouldBeOfType<FormatException>();
        converter.Reads.ShouldBe(5);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<int>>("<LinkedList><Item>3</Item></LinkedList><extra/>", options));
        converter.Reads.ShouldBe(6);
    }

    [Test]
    public void Exact_collection_converter_precedes_shape_and_nil_precedes_converter()
    {
        var converter = new LinkedListConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Serializer.Deserialize<LinkedList<int>>("<LinkedList>opaque</LinkedList>", options)!.ToList().ShouldBe(new[] { 99 });
        Serializer.Serialize(new LinkedList<int>([1]), options).ShouldContain(">opaque<",Shouldly.Case.Sensitive);
        Serializer.Deserialize<LinkedList<int>>($"<LinkedList xmlns:xsi='{Xsi}' xsi:nil='true'/>", options).ShouldBeNull();
        converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(1);
    }

    [Test]
    public void LinkedList_population_does_not_call_item_hash_or_equality_and_converter_fault_identity_survives()
    {
        var value = Serializer.Deserialize<LinkedList<NeverCompared>>("<LinkedList><Item><N>1</N></Item><Item><N>1</N></Item></LinkedList>")!;
        value.Select(v => v.N).ShouldBe(new[] { 1, 1 });
        var converter = new FaultingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<LinkedList<int>>("<LinkedList><Item>1</Item><Item>2</Item></LinkedList>", options)).ShouldBeSameAs(converter.Failure);
        converter.Reads.ShouldBe(2);
    }

    [Test]
    public void Concurrent_reads_share_frozen_options_but_have_independent_targets()
    {
        var options = new XmlSerializerOptions(); var results = new LinkedList<int>[32];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<LinkedList<int>>($"<LinkedList><Item>{i}</Item><Item>{i + 1}</Item><Item>{i}</Item></LinkedList>", options)!);
        options.IsReadOnly.ShouldBeTrue();
        for (int i = 0; i < results.Length; i++) results[i].ToList().ShouldBe(new[] { i, i + 1, i });
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
    }

    [Test]
    public void Reflection_manual_generated_and_context_metadata_share_nested_linked_list_wire()
    {
        const string xml = "<linked><Numbers><Item>1</Item><Item>2</Item><Item>1</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></linked>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(LinkedListParityModel))!;
        var manual = new XmlTypeInfo(typeof(LinkedListParityModel), "linked", static () => new LinkedListParityModel(), reflection.Properties);
        var context = new LinkedListParityContext(); context.GetTypeInfo(typeof(LinkedListLeaf)).ShouldNotBeNull();
        var wires = new List<string>();
        foreach (var info in new[] { reflection, manual, context.LinkedListParityModel })
        {
            var copy = Serializer.Deserialize(xml, new XmlSerializerOptions(), info).ShouldBeOfType<LinkedListParityModel>();
            copy.Numbers.ToList().ShouldBe(new[] { 1, 2, 1 }); copy.Leaves.ShouldHaveSingleItem().N.ShouldBe(17);
            copy.Nested.ShouldHaveSingleItem().ShouldBe(new[] { 3, 4 });
            wires.Add(Serializer.Serialize(copy, new XmlSerializerOptions(), info));
        }
        wires.ShouldAllMatch(wire => XElement.Parse(wire).ToString(SaveOptions.DisableFormatting).ShouldBe(XElement.Parse(xml).ToString(SaveOptions.DisableFormatting)));
        Serializer.Serialize(Serializer.Deserialize<LinkedListParityModel>(xml, context), context).ShouldBe(wires[0]);
    }

    [Test]
    public void Structural_names_document_limits_and_completion_remain_shared()
    {
        const string xml = "<LinkedList><Item>1</Item><Item>1</Item></LinkedList>";
        Serializer.Deserialize<LinkedList<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })!.Count.ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<List<int>>>("<LinkedList><Item><Item>1</Item></Item></LinkedList>", new XmlSerializerOptions { MaxDepth = 2 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<int>>("<LinkedList><x:Item xmlns:x='urn:x'>1</x:Item></LinkedList>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<int>>("<!DOCTYPE LinkedList [<!ENTITY x '1'>]><LinkedList><Item>&x;</Item></LinkedList>"));
    }

    [Test]
    public void Node_values_are_appended_and_live_enumeration_mutation_keeps_native_failure()
    {
        var ownerList = new LinkedList<string>(["before", "owned", "after"]);
        var inner = ownerList.First!.Next!;
        var previous = inner.Previous; var next = inner.Next;
        var converter = new ExistingNodeConverter(inner); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var outer = Serializer.Deserialize<LinkedList<LinkedListNode<string>>>("<LinkedList><Item/><Item/></LinkedList>", options)!;
        converter.Reads.ShouldBe(2); outer.Count.ShouldBe(2);
        outer.First!.Value.ShouldBeSameAs(inner); outer.Last!.Value.ShouldBeSameAs(inner);
        outer.Last.ShouldNotBeSameAs(outer.First);
        outer.First.List.ShouldBeSameAs(outer); outer.Last.List.ShouldBeSameAs(outer);
        outer.First.Next.ShouldBeSameAs(outer.Last); outer.Last.Previous.ShouldBeSameAs(outer.First);
        outer.First.Previous.ShouldBeNull(); outer.Last.Next.ShouldBeNull();
        inner.List.ShouldBeSameAs(ownerList); inner.Previous.ShouldBeSameAs(previous); inner.Next.ShouldBeSameAs(next);
        ownerList.First.ShouldBeSameAs(previous); ownerList.Last.ShouldBeSameAs(next);
        previous!.Next.ShouldBeSameAs(inner); next!.Previous.ShouldBeSameAs(inner);
        NUnit.Framework.Assert.That(ownerList, Is.EqualTo(new[] { "before", "owned", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        var live = new LinkedList<int>([1, 2]); var mutate = new MutatingIntConverter(live); var mutatingOptions = new XmlSerializerOptions(); mutatingOptions.Converters.Add(mutate);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(live, mutatingOptions));
        mutate.Writes.ShouldBe(1);
        live.ShouldBe(new[] { 1, 2, 99 });
    }
    [TestCase(typeof(DerivedLinkedList))]
    [TestCase(typeof(ConcurrentBag<int>))]
    public void Other_declared_linked_list_shapes_are_not_silently_admitted(Type type) => ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<anything/>", type));

    public sealed class DerivedLinkedList : LinkedList<int> { }
    public sealed class GetterOnly { public LinkedList<int> Values { get; } = new([42]); }
    public sealed class NeverCompared
    {
        public int N { get; set; }
        public override int GetHashCode() => throw new InvalidOperationException("No hashing");
        public override bool Equals(object? obj) => throw new InvalidOperationException("No comparison");
    }
    private sealed class CountingIntConverter : XmlConverter<int>
    {
        internal int Reads, Writes;
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; writer.WriteValue(value); }
    }
    private sealed class FaultingIntConverter : XmlConverter<int>
    {
        internal int Reads; internal readonly Exception Failure = new InvalidOperationException("item fault");
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { int value = reader.ReadElementContentAsInt(); if (++Reads == 2) throw Failure; return value; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class ExistingNodeConverter(LinkedListNode<string> node) : XmlConverter<LinkedListNode<string>>
    {
        internal int Reads;
        public override LinkedListNode<string> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { reader.ReadElementContentAsString(); Reads++; return node; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, LinkedListNode<string> value, XmlSerializerOptions options) => writer.WriteString(value.Value);
    }
    private sealed class MutatingIntConverter(LinkedList<int> target) : XmlConverter<int>
    {
        internal int Writes;
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt();
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options)
        {
            writer.WriteValue(value);
            if (++Writes == 1) target.AddLast(99);
        }
    }
    private sealed class LinkedListConverter : XmlConverter<LinkedList<int>>
    {
        internal int Reads, Writes;
        public override LinkedList<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return new LinkedList<int>([99]); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, LinkedList<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

public sealed class LinkedListMemberModel { public LinkedList<int>? Values { get; set; } = new([42]); }
public sealed class LinkedListLeaf { public int N { get; set; } }
[XmlRoot("linked")]
public sealed class LinkedListParityModel
{
    public LinkedList<int> Numbers { get; set; } = new();
    [XmlElement("Leaves", Namespace = "urn:leaves")] public LinkedList<LinkedListLeaf> Leaves { get; set; } = new();
    public LinkedList<List<int>> Nested { get; set; } = new();
}
[XmlSerializable(typeof(LinkedListParityModel))]
public partial class LinkedListParityContext : XmlSerializerContext { }
