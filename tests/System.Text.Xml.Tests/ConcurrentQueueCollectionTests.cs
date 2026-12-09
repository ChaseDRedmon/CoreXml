using System.Collections.Concurrent;
using System.Xml;
using System.Xml.Linq;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ConcurrentQueueCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Fact]
    public void Generic_runtime_and_byte_stream_roots_preserve_FIFO_and_duplicates_without_draining()
    {
        const string xml = "<ConcurrentQueue><Item>1</Item><Item>2</Item><Item>1</Item></ConcurrentQueue>";
        var generic = Serializer.Deserialize<ConcurrentQueue<int>>(xml)!;
        var runtime = Assert.IsType<ConcurrentQueue<int>>(Serializer.Deserialize(xml, typeof(ConcurrentQueue<int>)));
        foreach (var value in new[] { generic, runtime })
        {
            Assert.Equal(new[] { 1, 2, 1 }, value.ToArray());
            Assert.Equal(xml, Serializer.Serialize(value));
            Assert.Equal(new[] { 1, 2, 1 }, value.ToArray());
        }
        Assert.True(runtime.TryDequeue(out int first)); Assert.Equal(1, first);
        Assert.True(runtime.TryDequeue(out int second)); Assert.Equal(2, second);
        Assert.True(runtime.TryDequeue(out int third)); Assert.Equal(1, third); Assert.Empty(runtime);
        using var stream = new MemoryStream(Serializer.SerializeToUtf8Bytes(generic));
        Assert.Equal(new[] { 1, 2, 1 }, Serializer.Deserialize<ConcurrentQueue<int>>(stream)!.ToArray());
        Assert.True(stream.CanRead);
    }

    [Fact]
    public void Missing_nil_empty_and_repeated_nil_items_keep_distinct_meanings()
    {
        Assert.Equal(new[] { 42 }, Serializer.Deserialize<ConcurrentQueueMemberModel>("<ConcurrentQueueMemberModel/>")!.Values!.ToArray());
        Assert.Null(Serializer.Deserialize<ConcurrentQueueMemberModel>($"<ConcurrentQueueMemberModel><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></ConcurrentQueueMemberModel>")!.Values);
        Assert.Empty(Serializer.Deserialize<ConcurrentQueueMemberModel>("<ConcurrentQueueMemberModel><Values/></ConcurrentQueueMemberModel>")!.Values!);
        Assert.Null(Serializer.Deserialize<ConcurrentQueue<int>>($"<ConcurrentQueue xmlns:xsi='{Xsi}' xsi:nil='true'/>"));
        var references = Serializer.Deserialize<ConcurrentQueue<string?>>($"<ConcurrentQueue xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></ConcurrentQueue>")!;
        Assert.Equal(new string?[] { null, "", null, "a<&" }, references.ToArray());
        Assert.Contains("a&lt;&amp;", Serializer.Serialize(references));
        Assert.Equal(new int?[] { null, 1, null }, Serializer.Deserialize<ConcurrentQueue<int?>>($"<ConcurrentQueue xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/></ConcurrentQueue>")!.ToArray());
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<int>>($"<ConcurrentQueue xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></ConcurrentQueue>"));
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
        var value = Serializer.Deserialize<ConcurrentQueue<int>>("<ConcurrentQueue><Item>1</Item><Item>01</Item><Item>2</Item></ConcurrentQueue>", options)!;
        Assert.Equal(new[] { 1, 1, 2 }, value.ToArray()); Assert.Equal(3, converter.Reads);
        Assert.IsType<FormatException>(Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<int>>("<ConcurrentQueue><Item>1</Item><Item>bad</Item></ConcurrentQueue>", options)).InnerException);
        Assert.Equal(5, converter.Reads);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<int>>("<ConcurrentQueue><Item>3</Item></ConcurrentQueue><extra/>", options));
        Assert.Equal(6, converter.Reads);
    }

    [Fact]
    public void Exact_collection_converter_precedes_shape_and_nil_precedes_converter()
    {
        var converter = new ConcurrentQueueConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.Equal(new[] { 99 }, Serializer.Deserialize<ConcurrentQueue<int>>("<ConcurrentQueue>opaque</ConcurrentQueue>", options)!.ToArray());
        Assert.Contains(">opaque<", Serializer.Serialize(new ConcurrentQueue<int>([1]), options));
        Assert.Null(Serializer.Deserialize<ConcurrentQueue<int>>($"<ConcurrentQueue xmlns:xsi='{Xsi}' xsi:nil='true'/>", options));
        Assert.Equal(1, converter.Reads); Assert.Equal(1, converter.Writes);
    }

    [Fact]
    public void ConcurrentQueue_population_does_not_call_item_hash_or_equality_and_converter_fault_identity_survives()
    {
        var value = Serializer.Deserialize<ConcurrentQueue<NeverCompared>>("<ConcurrentQueue><Item><N>1</N></Item><Item><N>1</N></Item></ConcurrentQueue>")!;
        Assert.Equal(new[] { 1, 1 }, value.Select(v => v.N));
        var converter = new FaultingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.Same(converter.Failure, Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<ConcurrentQueue<int>>("<ConcurrentQueue><Item>1</Item><Item>2</Item></ConcurrentQueue>", options)));
        Assert.Equal(2, converter.Reads);
    }

    [Fact]
    public void Concurrent_reads_share_frozen_options_but_have_independent_FIFO_targets()
    {
        var options = new XmlSerializerOptions(); var results = new ConcurrentQueue<int>[32];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<ConcurrentQueue<int>>($"<ConcurrentQueue><Item>{i}</Item><Item>{i + 1}</Item><Item>{i}</Item></ConcurrentQueue>", options)!);
        Assert.True(options.IsReadOnly);
        for (int i = 0; i < results.Length; i++) Assert.Equal(new[] { i, i + 1, i }, results[i].ToArray());
        Assert.Equal(results.Length, results.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Fact]
    public void Reflection_manual_generated_and_context_metadata_share_nested_queue_wire()
    {
        const string xml = "<queues><Numbers><Item>1</Item><Item>2</Item><Item>1</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></queues>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ConcurrentQueueParityModel))!;
        var manual = new XmlTypeInfo(typeof(ConcurrentQueueParityModel), "queues", static () => new ConcurrentQueueParityModel(), reflection.Properties);
        var context = new ConcurrentQueueParityContext(); Assert.NotNull(context.GetTypeInfo(typeof(ConcurrentQueueLeaf)));
        var wires = new List<string>();
        foreach (var info in new[] { reflection, manual, context.ConcurrentQueueParityModel })
        {
            var copy = Assert.IsType<ConcurrentQueueParityModel>(Serializer.Deserialize(xml, new XmlSerializerOptions(), info));
            Assert.Equal(new[] { 1, 2, 1 }, copy.Numbers.ToArray()); Assert.Equal(17, Assert.Single(copy.Leaves).N);
            Assert.Equal(new[] { 3, 4 }, Assert.Single(copy.Nested));
            wires.Add(Serializer.Serialize(copy, new XmlSerializerOptions(), info));
        }
        Assert.All(wires, wire => Assert.Equal(XElement.Parse(xml).ToString(SaveOptions.DisableFormatting), XElement.Parse(wire).ToString(SaveOptions.DisableFormatting)));
        Assert.Equal(wires[0], Serializer.Serialize(Serializer.Deserialize<ConcurrentQueueParityModel>(xml, context), context));
    }

    [Fact]
    public void Structural_names_document_limits_and_completion_remain_shared()
    {
        const string xml = "<ConcurrentQueue><Item>1</Item><Item>1</Item></ConcurrentQueue>";
        Assert.Equal(2, Serializer.Deserialize<ConcurrentQueue<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })!.Count);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<List<int>>>("<ConcurrentQueue><Item><Item>1</Item></Item></ConcurrentQueue>", new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<int>>("<ConcurrentQueue><x:Item xmlns:x='urn:x'>1</x:Item></ConcurrentQueue>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<int>>("<!DOCTYPE ConcurrentQueue [<!ENTITY x '1'>]><ConcurrentQueue><Item>&x;</Item></ConcurrentQueue>"));
    }

    [Theory]
    [InlineData(typeof(DerivedConcurrentQueue))]
    [InlineData(typeof(System.Collections.Queue))]
    [InlineData(typeof(System.Collections.Concurrent.ConcurrentStack<int>))]
    public void Other_declared_queue_shapes_are_not_silently_admitted(Type type)
    {
        if (type == typeof(System.Collections.Concurrent.ConcurrentStack<int>))
        {
            const string input = "<ConcurrentStack><Item>1</Item><Item>2</Item><Item>3</Item></ConcurrentStack>";
            var value = Assert.IsType<System.Collections.Concurrent.ConcurrentStack<int>>(Serializer.Deserialize(input, type));
            Assert.Equal(new[] { 3, 2, 1 }, value.ToArray());
            string wire = Serializer.Serialize(value, type);
            Assert.Equal(new[] { 3, 2, 1 }.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                XElement.Parse(wire).Elements("Item").Select(e => e.Value), StringComparer.Ordinal);
            Assert.Equal(System.Text.Json.JsonSerializer.Deserialize<System.Collections.Concurrent.ConcurrentStack<int>>("[1,2,3]")!.ToArray(), value.ToArray());
        }
        else Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<anything/>", type));
    }

    [Fact]
    public void Native_snapshot_preserves_topology_but_not_referenced_item_state_or_getter_entry_time()
    {
        foreach (int length in new[] { 2, 65 })
        foreach (bool clear in new[] { false, true })
        {
            var queue = new ConcurrentQueue<int>();
            foreach (int item in Enumerable.Range(1, length)) queue.Enqueue(item);
            var converter = new MutationConverter(() =>
            {
                if (clear) queue.Clear();
                else { Assert.True(queue.TryDequeue(out int removed)); Assert.Equal(1, removed); }
                queue.Enqueue(999);
            });
            var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            var xml = XElement.Parse(Serializer.Serialize(queue, options));
            Assert.Equal(Enumerable.Range(1, length), xml.Elements("Item").Select(e => int.Parse(e.Value, System.Globalization.CultureInfo.InvariantCulture)));
            Assert.Equal(length, converter.Calls);
            Assert.Equal(clear ? new[] { 999 } : Enumerable.Range(2, length - 1).Append(999).ToArray(), queue.ToArray());
        }
        var first = new SnapshotItem { N = 1 }; var second = new SnapshotItem { N = 2 };
        var items = new ConcurrentQueue<SnapshotItem>([first, second]);
        var referenceOptions = new XmlSerializerOptions(); referenceOptions.Converters.Add(new ReferenceViewConverter(() => second.N = 99));
        Assert.Equal(new[] { "1", "99" }, XElement.Parse(Serializer.Serialize(items, referenceOptions)).Elements("Item").Select(e => e.Element("N")!.Value), StringComparer.Ordinal);
        Assert.Same(second, items.ToArray()[1]); Assert.Equal(99, second.N);
        var host = new GetterHost();
        Assert.Equal(new[] { "1", "2", "3" }, XElement.Parse(Serializer.Serialize(host)).Element("Values")!.Elements("Item").Select(e => e.Value), StringComparer.Ordinal);
        Assert.Equal(1, host.GetterCalls);
        var replacement = new ReplacingEnumeratorQueue(); replacement.Enqueue(1);
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize<ConcurrentQueue<int>>(replacement));
        Assert.Equal(0, replacement.Enumerations);
        var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(new ConcurrentQueueConverter());
        Assert.Contains(">opaque<", Serializer.Serialize<ConcurrentQueue<int>>(replacement, opaqueOptions));
        Assert.Equal(0, replacement.Enumerations);
    }

    public sealed class ReplacingEnumeratorQueue : ConcurrentQueue<int>, System.Collections.IEnumerable
    {
        public int Enumerations { get; private set; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() { Enumerations++; throw new InvalidOperationException("Replaced enumerator"); }
    }
    public sealed class SnapshotItem { public int N { get; set; } }
    public sealed class GetterHost
    {
        private readonly ConcurrentQueue<int> values = new([1, 2]);
        [XmlIgnore] public int GetterCalls { get; private set; }
        public ConcurrentQueue<int> Values { get { GetterCalls++; values.Enqueue(3); return values; } }
    }
    private sealed class MutationConverter(Action mutate) : XmlConverter<int>
    {
        internal int Calls;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { if (Calls++ == 0) mutate(); writer.WriteValue(value); }
    }
    private sealed class ReferenceViewConverter(Action mutate) : XmlConverter<SnapshotItem>
    {
        private int calls;
        public override SnapshotItem Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, SnapshotItem value, XmlSerializerOptions options) { if (calls++ == 0) mutate(); writer.WriteElementString("N", value.N.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
    }

    public sealed class DerivedConcurrentQueue : ConcurrentQueue<int> { }
    public sealed class GetterOnly { public ConcurrentQueue<int> Values { get; } = new([42]); }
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
    private sealed class ConcurrentQueueConverter : XmlConverter<ConcurrentQueue<int>>
    {
        internal int Reads, Writes;
        public override ConcurrentQueue<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return new ConcurrentQueue<int>([99]); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ConcurrentQueue<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

public sealed class ConcurrentQueueMemberModel { public ConcurrentQueue<int>? Values { get; set; } = new([42]); }
public sealed class ConcurrentQueueLeaf { public int N { get; set; } }
[XmlRoot("queues")]
public sealed class ConcurrentQueueParityModel
{
    public ConcurrentQueue<int> Numbers { get; set; } = new();
    [XmlElement("Leaves", Namespace = "urn:leaves")] public ConcurrentQueue<ConcurrentQueueLeaf> Leaves { get; set; } = new();
    public ConcurrentQueue<List<int>> Nested { get; set; } = new();
}
[XmlSerializable(typeof(ConcurrentQueueParityModel))]
public partial class ConcurrentQueueParityContext : XmlSerializerContext { }
