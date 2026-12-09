using System.Xml;
using System.Xml.Linq;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class QueueCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Fact]
    public void Generic_runtime_and_byte_stream_roots_preserve_FIFO_and_duplicates_without_draining()
    {
        const string xml = "<Queue><Item>1</Item><Item>2</Item><Item>1</Item></Queue>";
        var generic = Serializer.Deserialize<Queue<int>>(xml)!;
        var runtime = Assert.IsType<Queue<int>>(Serializer.Deserialize(xml, typeof(Queue<int>)));
        foreach (var value in new[] { generic, runtime })
        {
            Assert.Equal(new[] { 1, 2, 1 }, value.ToArray());
            Assert.Equal(xml, Serializer.Serialize(value));
            Assert.Equal(new[] { 1, 2, 1 }, value.ToArray());
        }
        Assert.Equal(1, runtime.Dequeue()); Assert.Equal(2, runtime.Dequeue()); Assert.Equal(1, runtime.Dequeue()); Assert.Empty(runtime);
        using var stream = new MemoryStream(Serializer.SerializeToUtf8Bytes(generic));
        Assert.Equal(new[] { 1, 2, 1 }, Serializer.Deserialize<Queue<int>>(stream)!.ToArray());
        Assert.True(stream.CanRead);
    }

    [Fact]
    public void Missing_nil_empty_and_repeated_nil_items_keep_distinct_meanings()
    {
        Assert.Equal(new[] { 42 }, Serializer.Deserialize<QueueMemberModel>("<QueueMemberModel/>")!.Values!.ToArray());
        Assert.Null(Serializer.Deserialize<QueueMemberModel>($"<QueueMemberModel><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></QueueMemberModel>")!.Values);
        Assert.Empty(Serializer.Deserialize<QueueMemberModel>("<QueueMemberModel><Values/></QueueMemberModel>")!.Values!);
        Assert.Null(Serializer.Deserialize<Queue<int>>($"<Queue xmlns:xsi='{Xsi}' xsi:nil='true'/>"));
        var references = Serializer.Deserialize<Queue<string?>>($"<Queue xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></Queue>")!;
        Assert.Equal(new string?[] { null, "", null, "a<&" }, references.ToArray());
        Assert.Contains("a&lt;&amp;", Serializer.Serialize(references));
        Assert.Equal(new int?[] { null, 1, null }, Serializer.Deserialize<Queue<int?>>($"<Queue xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/></Queue>")!.ToArray());
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Queue<int>>($"<Queue xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></Queue>"));
        var existing = new GetterOnly();
        var definition = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var info = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, definition.Properties);
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), info));
        Assert.Equal(new[] { 42 }, existing.Values.ToArray());
        Assert.Contains("<Item>42</Item>", Serializer.Serialize(existing));
    }

    [Fact]
    public void Items_convert_once_and_later_format_or_document_failure_keeps_earlier_effects()
    {
        var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var value = Serializer.Deserialize<Queue<int>>("<Queue><Item>1</Item><Item>01</Item><Item>2</Item></Queue>", options)!;
        Assert.Equal(new[] { 1, 1, 2 }, value.ToArray()); Assert.Equal(3, converter.Reads);
        Assert.IsType<FormatException>(Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Queue<int>>("<Queue><Item>1</Item><Item>bad</Item></Queue>", options)).InnerException);
        Assert.Equal(5, converter.Reads);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Queue<int>>("<Queue><Item>3</Item></Queue><extra/>", options));
        Assert.Equal(6, converter.Reads);
    }

    [Fact]
    public void Exact_collection_converter_precedes_shape_and_nil_precedes_converter()
    {
        var converter = new QueueConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.Equal(new[] { 99 }, Serializer.Deserialize<Queue<int>>("<Queue>opaque</Queue>", options)!.ToArray());
        Assert.Contains(">opaque<", Serializer.Serialize(new Queue<int>([1]), options));
        Assert.Null(Serializer.Deserialize<Queue<int>>($"<Queue xmlns:xsi='{Xsi}' xsi:nil='true'/>", options));
        Assert.Equal(1, converter.Reads); Assert.Equal(1, converter.Writes);
    }

    [Fact]
    public void Queue_population_does_not_call_item_hash_or_equality_and_converter_fault_identity_survives()
    {
        var value = Serializer.Deserialize<Queue<NeverCompared>>("<Queue><Item><N>1</N></Item><Item><N>1</N></Item></Queue>")!;
        Assert.Equal(new[] { 1, 1 }, value.Select(v => v.N));
        var converter = new FaultingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.Same(converter.Failure, Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<Queue<int>>("<Queue><Item>1</Item><Item>2</Item></Queue>", options)));
        Assert.Equal(2, converter.Reads);
    }

    [Fact]
    public void Concurrent_reads_share_frozen_options_but_have_independent_FIFO_targets()
    {
        var options = new XmlSerializerOptions(); var results = new Queue<int>[32];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<Queue<int>>($"<Queue><Item>{i}</Item><Item>{i + 1}</Item><Item>{i}</Item></Queue>", options)!);
        Assert.True(options.IsReadOnly);
        for (int i = 0; i < results.Length; i++) Assert.Equal(new[] { i, i + 1, i }, results[i].ToArray());
        Assert.Equal(results.Length, results.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Fact]
    public void Reflection_manual_generated_and_context_metadata_share_nested_queue_wire()
    {
        const string xml = "<queues><Numbers><Item>1</Item><Item>2</Item><Item>1</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></queues>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(QueueParityModel))!;
        var manual = new XmlTypeInfo(typeof(QueueParityModel), "queues", static () => new QueueParityModel(), reflection.Properties);
        var context = new QueueParityContext(); Assert.NotNull(context.GetTypeInfo(typeof(QueueLeaf)));
        var wires = new List<string>();
        foreach (var info in new[] { reflection, manual, context.QueueParityModel })
        {
            var copy = Assert.IsType<QueueParityModel>(Serializer.Deserialize(xml, new XmlSerializerOptions(), info));
            Assert.Equal(new[] { 1, 2, 1 }, copy.Numbers.ToArray()); Assert.Equal(17, Assert.Single(copy.Leaves).N);
            Assert.Equal(new[] { 3, 4 }, Assert.Single(copy.Nested));
            wires.Add(Serializer.Serialize(copy, new XmlSerializerOptions(), info));
        }
        Assert.All(wires, wire => Assert.Equal(XElement.Parse(xml).ToString(SaveOptions.DisableFormatting), XElement.Parse(wire).ToString(SaveOptions.DisableFormatting)));
        Assert.Equal(wires[0], Serializer.Serialize(Serializer.Deserialize<QueueParityModel>(xml, context), context));
    }

    [Fact]
    public void Structural_names_document_limits_and_completion_remain_shared()
    {
        const string xml = "<Queue><Item>1</Item><Item>1</Item></Queue>";
        Assert.Equal(2, Serializer.Deserialize<Queue<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })!.Count);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Queue<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Queue<List<int>>>("<Queue><Item><Item>1</Item></Item></Queue>", new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Queue<int>>("<Queue><x:Item xmlns:x='urn:x'>1</x:Item></Queue>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Queue<int>>("<!DOCTYPE Queue [<!ENTITY x '1'>]><Queue><Item>&x;</Item></Queue>"));
    }

    [Theory]
    [InlineData(typeof(DerivedQueue))]
    [InlineData(typeof(System.Collections.Queue))]
    [InlineData(typeof(System.Collections.Concurrent.ConcurrentQueue<int>))]
    public void Other_declared_queue_shapes_are_not_silently_admitted(Type type)
    {
        if (type == typeof(System.Collections.Concurrent.ConcurrentQueue<int>))
        {
            const string input = "<ConcurrentQueue><Item>1</Item><Item>2</Item><Item>3</Item></ConcurrentQueue>";
            var value = Assert.IsType<System.Collections.Concurrent.ConcurrentQueue<int>>(Serializer.Deserialize(input, type));
            Assert.Equal(new[] { 1, 2, 3 }, value.ToArray());
            string wire = Serializer.Serialize(value, type);
            Assert.Equal(new[] { 1, 2, 3 }.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                XElement.Parse(wire).Elements("Item").Select(e => e.Value), StringComparer.Ordinal);
            Assert.Equal(System.Text.Json.JsonSerializer.Deserialize<System.Collections.Concurrent.ConcurrentQueue<int>>("[1,2,3]")!.ToArray(), value.ToArray());
        }
        else Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<anything/>", type));
    }

    public sealed class DerivedQueue : Queue<int> { }
    public sealed class GetterOnly { public Queue<int> Values { get; } = new([42]); }
    public sealed class NeverCompared
    {
        public int N { get; set; }
        public override int GetHashCode() => throw new InvalidOperationException("No hashing");
        public override bool Equals(object? obj) => throw new InvalidOperationException("No comparison");
    }
    private sealed class CountingIntConverter : XmlConverter<int>
    {
        internal int Reads;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class FaultingIntConverter : XmlConverter<int>
    {
        internal int Reads; internal readonly Exception Failure = new InvalidOperationException("item fault");
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { int value = reader.ReadElementContentAsInt(); if (++Reads == 2) throw Failure; return value; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class QueueConverter : XmlConverter<Queue<int>>
    {
        internal int Reads, Writes;
        public override Queue<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return new Queue<int>([99]); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Queue<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

public sealed class QueueMemberModel { public Queue<int>? Values { get; set; } = new([42]); }
public sealed class QueueLeaf { public int N { get; set; } }
[XmlRoot("queues")]
public sealed class QueueParityModel
{
    public Queue<int> Numbers { get; set; } = new();
    [XmlElement("Leaves", Namespace = "urn:leaves")] public Queue<QueueLeaf> Leaves { get; set; } = new();
    public Queue<List<int>> Nested { get; set; } = new();
}
[XmlSerializable(typeof(QueueParityModel))]
public partial class QueueParityContext : XmlSerializerContext { }
