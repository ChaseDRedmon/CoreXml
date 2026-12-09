using System.Collections.Concurrent;
using System.Xml;
using System.Xml.Linq;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class LinkedListCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Fact]
    public void Generic_runtime_and_byte_stream_roots_preserve_forward_order_and_duplicates_without_draining()
    {
        const string xml = "<LinkedList><Item>1</Item><Item>2</Item><Item>1</Item></LinkedList>";
        var generic = Serializer.Deserialize<LinkedList<int>>(xml)!;
        var runtime = Assert.IsType<LinkedList<int>>(Serializer.Deserialize(xml, typeof(LinkedList<int>)));
        Assert.IsType<LinkedList<int>>(generic); Assert.NotSame(generic, runtime);
        foreach (var value in new[] { generic, runtime })
        {
            Assert.Equal(new[] { 1, 2, 1 }, value.ToList());
            Assert.Equal(1, value.Last!.Value);
            Assert.Equal(2, value.Last.Previous!.Value);
            Assert.Same(value.First, value.Last.Previous.Previous);
            Assert.Null(value.First!.Previous); Assert.Null(value.Last.Next);
            Assert.Equal(xml, Serializer.Serialize(value));
            Assert.Equal(new[] { 1, 2, 1 }, value.ToList());
        }
        Assert.Equal(1, runtime.First!.Value); runtime.RemoveFirst();
        Assert.Equal(2, runtime.First!.Value); runtime.RemoveFirst();
        Assert.Equal(1, runtime.First!.Value); runtime.RemoveFirst(); Assert.Empty(runtime);
        using var stream = new MemoryStream(Serializer.SerializeToUtf8Bytes(generic));
        Assert.Equal(new[] { 1, 2, 1 }, Serializer.Deserialize<LinkedList<int>>(stream)!.ToList());
        Assert.True(stream.CanRead);
    }

    [Fact]
    public void Missing_nil_empty_and_repeated_nil_items_keep_distinct_meanings()
    {
        Assert.Equal(new[] { 42 }, Serializer.Deserialize<LinkedListMemberModel>("<LinkedListMemberModel/>")!.Values!.ToList());
        Assert.Null(Serializer.Deserialize<LinkedListMemberModel>($"<LinkedListMemberModel><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></LinkedListMemberModel>")!.Values);
        Assert.Empty(Serializer.Deserialize<LinkedListMemberModel>("<LinkedListMemberModel><Values/></LinkedListMemberModel>")!.Values!);
        Assert.Null(Serializer.Deserialize<LinkedList<int>>($"<LinkedList xmlns:xsi='{Xsi}' xsi:nil='true'/>"));
        var references = Serializer.Deserialize<LinkedList<string?>>($"<LinkedList xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></LinkedList>")!;
        Assert.Equal(new string?[] { null, "", null, "a<&" }, references.ToList(), StringComparer.Ordinal);
        Assert.Contains("a&lt;&amp;", Serializer.Serialize(references));
        Assert.Equal(new int?[] { null, 1, null }, Serializer.Deserialize<LinkedList<int?>>($"<LinkedList xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/></LinkedList>")!.ToList());
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<int>>($"<LinkedList xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></LinkedList>"));
        var existing = new GetterOnly();
        var definition = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var info = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, definition.Properties);
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), info));
        Assert.Equal(new[] { 42 }, existing.Values.ToList());
        Assert.Contains("<Item>42</Item>", Serializer.Serialize(existing));
    }

    [Fact]
    public void Items_convert_once_and_later_format_or_document_failure_keeps_earlier_effects()
    {
        var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var value = Serializer.Deserialize<LinkedList<int>>("<LinkedList><Item>1</Item><Item>01</Item><Item>2</Item></LinkedList>", options)!;
        Assert.Equal(new[] { 1, 1, 2 }, value.ToList()); Assert.Equal(3, converter.Reads);
        Assert.Equal("<LinkedList><Item>1</Item><Item>1</Item><Item>2</Item></LinkedList>", Serializer.Serialize(value, options));
        Assert.Equal(3, converter.Writes);
        Assert.IsType<FormatException>(Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<int>>("<LinkedList><Item>1</Item><Item>bad</Item></LinkedList>", options)).InnerException);
        Assert.Equal(5, converter.Reads);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<int>>("<LinkedList><Item>3</Item></LinkedList><extra/>", options));
        Assert.Equal(6, converter.Reads);
    }

    [Fact]
    public void Exact_collection_converter_precedes_shape_and_nil_precedes_converter()
    {
        var converter = new LinkedListConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.Equal(new[] { 99 }, Serializer.Deserialize<LinkedList<int>>("<LinkedList>opaque</LinkedList>", options)!.ToList());
        Assert.Contains(">opaque<", Serializer.Serialize(new LinkedList<int>([1]), options));
        Assert.Null(Serializer.Deserialize<LinkedList<int>>($"<LinkedList xmlns:xsi='{Xsi}' xsi:nil='true'/>", options));
        Assert.Equal(1, converter.Reads); Assert.Equal(1, converter.Writes);
    }

    [Fact]
    public void LinkedList_population_does_not_call_item_hash_or_equality_and_converter_fault_identity_survives()
    {
        var value = Serializer.Deserialize<LinkedList<NeverCompared>>("<LinkedList><Item><N>1</N></Item><Item><N>1</N></Item></LinkedList>")!;
        Assert.Equal(new[] { 1, 1 }, value.Select(v => v.N));
        var converter = new FaultingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.Same(converter.Failure, Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<LinkedList<int>>("<LinkedList><Item>1</Item><Item>2</Item></LinkedList>", options)));
        Assert.Equal(2, converter.Reads);
    }

    [Fact]
    public void Concurrent_reads_share_frozen_options_but_have_independent_targets()
    {
        var options = new XmlSerializerOptions(); var results = new LinkedList<int>[32];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<LinkedList<int>>($"<LinkedList><Item>{i}</Item><Item>{i + 1}</Item><Item>{i}</Item></LinkedList>", options)!);
        Assert.True(options.IsReadOnly);
        for (int i = 0; i < results.Length; i++) Assert.Equal(new[] { i, i + 1, i }, results[i].ToList());
        Assert.Equal(results.Length, results.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Fact]
    public void Reflection_manual_generated_and_context_metadata_share_nested_linked_list_wire()
    {
        const string xml = "<linked><Numbers><Item>1</Item><Item>2</Item><Item>1</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></linked>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(LinkedListParityModel))!;
        var manual = new XmlTypeInfo(typeof(LinkedListParityModel), "linked", static () => new LinkedListParityModel(), reflection.Properties);
        var context = new LinkedListParityContext(); Assert.NotNull(context.GetTypeInfo(typeof(LinkedListLeaf)));
        var wires = new List<string>();
        foreach (var info in new[] { reflection, manual, context.LinkedListParityModel })
        {
            var copy = Assert.IsType<LinkedListParityModel>(Serializer.Deserialize(xml, new XmlSerializerOptions(), info));
            Assert.Equal(new[] { 1, 2, 1 }, copy.Numbers.ToList()); Assert.Equal(17, Assert.Single(copy.Leaves).N);
            Assert.Equal(new[] { 3, 4 }, Assert.Single(copy.Nested));
            wires.Add(Serializer.Serialize(copy, new XmlSerializerOptions(), info));
        }
        Assert.All(wires, wire => Assert.Equal(XElement.Parse(xml).ToString(SaveOptions.DisableFormatting), XElement.Parse(wire).ToString(SaveOptions.DisableFormatting)));
        Assert.Equal(wires[0], Serializer.Serialize(Serializer.Deserialize<LinkedListParityModel>(xml, context), context));
    }

    [Fact]
    public void Structural_names_document_limits_and_completion_remain_shared()
    {
        const string xml = "<LinkedList><Item>1</Item><Item>1</Item></LinkedList>";
        Assert.Equal(2, Serializer.Deserialize<LinkedList<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })!.Count);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<List<int>>>("<LinkedList><Item><Item>1</Item></Item></LinkedList>", new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<int>>("<LinkedList><x:Item xmlns:x='urn:x'>1</x:Item></LinkedList>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<LinkedList<int>>("<!DOCTYPE LinkedList [<!ENTITY x '1'>]><LinkedList><Item>&x;</Item></LinkedList>"));
    }

    [Fact]
    public void Node_values_are_appended_and_live_enumeration_mutation_keeps_native_failure()
    {
        var ownerList = new LinkedList<string>(["before", "owned", "after"]);
        var inner = ownerList.First!.Next!;
        var previous = inner.Previous; var next = inner.Next;
        var converter = new ExistingNodeConverter(inner); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var outer = Serializer.Deserialize<LinkedList<LinkedListNode<string>>>("<LinkedList><Item/><Item/></LinkedList>", options)!;
        Assert.Equal(2, converter.Reads); Assert.Equal(2, outer.Count);
        Assert.Same(inner, outer.First!.Value); Assert.Same(inner, outer.Last!.Value);
        Assert.NotSame(outer.First, outer.Last);
        Assert.Same(outer, outer.First.List); Assert.Same(outer, outer.Last.List);
        Assert.Same(outer.Last, outer.First.Next); Assert.Same(outer.First, outer.Last.Previous);
        Assert.Null(outer.First.Previous); Assert.Null(outer.Last.Next);
        Assert.Same(ownerList, inner.List); Assert.Same(previous, inner.Previous); Assert.Same(next, inner.Next);
        Assert.Same(previous, ownerList.First); Assert.Same(next, ownerList.Last);
        Assert.Same(inner, previous!.Next); Assert.Same(inner, next!.Previous);
        Assert.Equal(new[] { "before", "owned", "after" }, ownerList, StringComparer.Ordinal);

        var live = new LinkedList<int>([1, 2]); var mutate = new MutatingIntConverter(live); var mutatingOptions = new XmlSerializerOptions(); mutatingOptions.Converters.Add(mutate);
        Assert.Throws<InvalidOperationException>(() => Serializer.Serialize(live, mutatingOptions));
        Assert.Equal(1, mutate.Writes);
        Assert.Equal(new[] { 1, 2, 99 }, live);
    }

    [Theory]
    [InlineData(typeof(DerivedLinkedList))]
    [InlineData(typeof(ConcurrentBag<int>))]
    [InlineData(typeof(IReadOnlySet<int>))]
    public void Other_declared_linked_list_shapes_are_not_silently_admitted(Type type) => Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<anything/>", type));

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
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; writer.WriteValue(value); }
    }
    private sealed class FaultingIntConverter : XmlConverter<int>
    {
        internal int Reads; internal readonly Exception Failure = new InvalidOperationException("item fault");
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { int value = reader.ReadElementContentAsInt(); if (++Reads == 2) throw Failure; return value; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class ExistingNodeConverter(LinkedListNode<string> node) : XmlConverter<LinkedListNode<string>>
    {
        internal int Reads;
        public override LinkedListNode<string> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { reader.ReadElementContentAsString(); Reads++; return node; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, LinkedListNode<string> value, XmlSerializerOptions options) => writer.WriteString(value.Value);
    }
    private sealed class MutatingIntConverter(LinkedList<int> target) : XmlConverter<int>
    {
        internal int Writes;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options)
        {
            writer.WriteValue(value);
            if (++Writes == 1) target.AddLast(99);
        }
    }
    private sealed class LinkedListConverter : XmlConverter<LinkedList<int>>
    {
        internal int Reads, Writes;
        public override LinkedList<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return new LinkedList<int>([99]); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, LinkedList<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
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
