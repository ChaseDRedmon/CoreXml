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

public sealed class ConcurrentQueueCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Test]
    public void Generic_runtime_and_byte_stream_roots_preserve_FIFO_and_duplicates_without_draining()
    {
        const string xml = "<ConcurrentQueue><Item>1</Item><Item>2</Item><Item>1</Item></ConcurrentQueue>";
        var generic = Serializer.Deserialize<ConcurrentQueue<int>>(xml)!;
        var runtime = Serializer.Deserialize(xml, typeof(ConcurrentQueue<int>)).ShouldBeOfType<ConcurrentQueue<int>>();
        foreach (var value in new[] { generic, runtime })
        {
            value.ToArray().ShouldBe(new[] { 1, 2, 1 });
            Serializer.Serialize(value).ShouldBe(xml);
            value.ToArray().ShouldBe(new[] { 1, 2, 1 });
        }
        runtime.TryDequeue(out int first).ShouldBeTrue(); first.ShouldBe(1);
        runtime.TryDequeue(out int second).ShouldBeTrue(); second.ShouldBe(2);
        runtime.TryDequeue(out int third).ShouldBeTrue(); third.ShouldBe(1); runtime.ShouldBeEmpty();
        using var stream = new MemoryStream(Serializer.SerializeToUtf8Bytes(generic));
        Serializer.Deserialize<ConcurrentQueue<int>>(stream)!.ToArray().ShouldBe(new[] { 1, 2, 1 });
        stream.CanRead.ShouldBeTrue();
    }

    [Test]
    public void Missing_nil_empty_and_repeated_nil_items_keep_distinct_meanings()
    {
        Serializer.Deserialize<ConcurrentQueueMemberModel>("<ConcurrentQueueMemberModel/>")!.Values!.ToArray().ShouldBe(new[] { 42 });
        Serializer.Deserialize<ConcurrentQueueMemberModel>($"<ConcurrentQueueMemberModel><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></ConcurrentQueueMemberModel>")!.Values.ShouldBeNull();
        (Serializer.Deserialize<ConcurrentQueueMemberModel>("<ConcurrentQueueMemberModel><Values/></ConcurrentQueueMemberModel>")!.Values!).ShouldBeEmpty();
        Serializer.Deserialize<ConcurrentQueue<int>>($"<ConcurrentQueue xmlns:xsi='{Xsi}' xsi:nil='true'/>").ShouldBeNull();
        var references = Serializer.Deserialize<ConcurrentQueue<string?>>($"<ConcurrentQueue xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></ConcurrentQueue>")!;
        references.ToArray().ShouldBe(new string?[] { null, "", null, "a<&" });
        Serializer.Serialize(references).ShouldContain("a&lt;&amp;",Shouldly.Case.Sensitive);
        Serializer.Deserialize<ConcurrentQueue<int?>>($"<ConcurrentQueue xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/></ConcurrentQueue>")!.ToArray().ShouldBe(new int?[] { null, 1, null });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<int>>($"<ConcurrentQueue xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></ConcurrentQueue>"));
        var existing = new GetterOnly();
        var definition = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var info = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, definition.Properties);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), info));
        existing.Values.ToArray().ShouldBe(new[] { 42 });
        Serializer.Serialize(existing).ShouldContain("<Item>42</Item>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Items_convert_once_and_later_format_or_document_failure_keeps_earlier_effects()
    {
        var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var value = Serializer.Deserialize<ConcurrentQueue<int>>("<ConcurrentQueue><Item>1</Item><Item>01</Item><Item>2</Item></ConcurrentQueue>", options)!;
        value.ToArray().ShouldBe(new[] { 1, 1, 2 }); converter.Reads.ShouldBe(3);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<int>>("<ConcurrentQueue><Item>1</Item><Item>bad</Item></ConcurrentQueue>", options)).InnerException.ShouldBeOfType<FormatException>();
        converter.Reads.ShouldBe(5);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<int>>("<ConcurrentQueue><Item>3</Item></ConcurrentQueue><extra/>", options));
        converter.Reads.ShouldBe(6);
    }

    [Test]
    public void Exact_collection_converter_precedes_shape_and_nil_precedes_converter()
    {
        var converter = new ConcurrentQueueConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Serializer.Deserialize<ConcurrentQueue<int>>("<ConcurrentQueue>opaque</ConcurrentQueue>", options)!.ToArray().ShouldBe(new[] { 99 });
        Serializer.Serialize(new ConcurrentQueue<int>([1]), options).ShouldContain(">opaque<",Shouldly.Case.Sensitive);
        Serializer.Deserialize<ConcurrentQueue<int>>($"<ConcurrentQueue xmlns:xsi='{Xsi}' xsi:nil='true'/>", options).ShouldBeNull();
        converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(1);
    }

    [Test]
    public void ConcurrentQueue_population_does_not_call_item_hash_or_equality_and_converter_fault_identity_survives()
    {
        var value = Serializer.Deserialize<ConcurrentQueue<NeverCompared>>("<ConcurrentQueue><Item><N>1</N></Item><Item><N>1</N></Item></ConcurrentQueue>")!;
        value.Select(v => v.N).ShouldBe(new[] { 1, 1 });
        var converter = new FaultingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<ConcurrentQueue<int>>("<ConcurrentQueue><Item>1</Item><Item>2</Item></ConcurrentQueue>", options)).ShouldBeSameAs(converter.Failure);
        converter.Reads.ShouldBe(2);
    }

    [Test]
    public void Concurrent_reads_share_frozen_options_but_have_independent_FIFO_targets()
    {
        var options = new XmlSerializerOptions(); var results = new ConcurrentQueue<int>[32];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<ConcurrentQueue<int>>($"<ConcurrentQueue><Item>{i}</Item><Item>{i + 1}</Item><Item>{i}</Item></ConcurrentQueue>", options)!);
        options.IsReadOnly.ShouldBeTrue();
        for (int i = 0; i < results.Length; i++) results[i].ToArray().ShouldBe(new[] { i, i + 1, i });
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
    }

    [Test]
    public void Reflection_manual_generated_and_context_metadata_share_nested_queue_wire()
    {
        const string xml = "<queues><Numbers><Item>1</Item><Item>2</Item><Item>1</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></queues>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ConcurrentQueueParityModel))!;
        var manual = new XmlTypeInfo(typeof(ConcurrentQueueParityModel), "queues", static () => new ConcurrentQueueParityModel(), reflection.Properties);
        var context = new ConcurrentQueueParityContext(); context.GetTypeInfo(typeof(ConcurrentQueueLeaf)).ShouldNotBeNull();
        var wires = new List<string>();
        foreach (var info in new[] { reflection, manual, context.ConcurrentQueueParityModel })
        {
            var copy = Serializer.Deserialize(xml, new XmlSerializerOptions(), info).ShouldBeOfType<ConcurrentQueueParityModel>();
            copy.Numbers.ToArray().ShouldBe(new[] { 1, 2, 1 }); copy.Leaves.ShouldHaveSingleItem().N.ShouldBe(17);
            copy.Nested.ShouldHaveSingleItem().ShouldBe(new[] { 3, 4 });
            wires.Add(Serializer.Serialize(copy, new XmlSerializerOptions(), info));
        }
        wires.ShouldAllMatch(wire => XElement.Parse(wire).ToString(SaveOptions.DisableFormatting).ShouldBe(XElement.Parse(xml).ToString(SaveOptions.DisableFormatting)));
        Serializer.Serialize(Serializer.Deserialize<ConcurrentQueueParityModel>(xml, context), context).ShouldBe(wires[0]);
    }

    [Test]
    public void Structural_names_document_limits_and_completion_remain_shared()
    {
        const string xml = "<ConcurrentQueue><Item>1</Item><Item>1</Item></ConcurrentQueue>";
        Serializer.Deserialize<ConcurrentQueue<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })!.Count.ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<List<int>>>("<ConcurrentQueue><Item><Item>1</Item></Item></ConcurrentQueue>", new XmlSerializerOptions { MaxDepth = 2 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<int>>("<ConcurrentQueue><x:Item xmlns:x='urn:x'>1</x:Item></ConcurrentQueue>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentQueue<int>>("<!DOCTYPE ConcurrentQueue [<!ENTITY x '1'>]><ConcurrentQueue><Item>&x;</Item></ConcurrentQueue>"));
    }
    [TestCase(typeof(DerivedConcurrentQueue))]
    [TestCase(typeof(System.Collections.Queue))]
    [TestCase(typeof(System.Collections.Concurrent.ConcurrentStack<int>))]
    public void Other_declared_queue_shapes_are_not_silently_admitted(Type type)
    {
        if (type == typeof(System.Collections.Concurrent.ConcurrentStack<int>))
        {
            const string input = "<ConcurrentStack><Item>1</Item><Item>2</Item><Item>3</Item></ConcurrentStack>";
            var value = Serializer.Deserialize(input, type).ShouldBeOfType<System.Collections.Concurrent.ConcurrentStack<int>>();
            value.ToArray().ShouldBe(new[] { 3, 2, 1 });
            string wire = Serializer.Serialize(value, type);
            NUnit.Framework.Assert.That(XElement.Parse(wire).Elements("Item").Select(e => e.Value), Is.EqualTo(new[] { 3, 2, 1 }.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture))).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            value.ToArray().ShouldBe(System.Text.Json.JsonSerializer.Deserialize<System.Collections.Concurrent.ConcurrentStack<int>>("[1,2,3]")!.ToArray());
        }
        else ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<anything/>", type));
    }

    [Test]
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
                else { queue.TryDequeue(out int removed).ShouldBeTrue(); removed.ShouldBe(1); }
                queue.Enqueue(999);
            });
            var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            var xml = XElement.Parse(Serializer.Serialize(queue, options));
            xml.Elements("Item").Select(e => int.Parse(e.Value, System.Globalization.CultureInfo.InvariantCulture)).ShouldBe(Enumerable.Range(1, length));
            converter.Calls.ShouldBe(length);
            queue.ToArray().ShouldBe(clear ? new[] { 999 } : Enumerable.Range(2, length - 1).Append(999).ToArray());
        }
        var first = new SnapshotItem { N = 1 }; var second = new SnapshotItem { N = 2 };
        var items = new ConcurrentQueue<SnapshotItem>([first, second]);
        var referenceOptions = new XmlSerializerOptions(); referenceOptions.Converters.Add(new ReferenceViewConverter(() => second.N = 99));
        NUnit.Framework.Assert.That(XElement.Parse(Serializer.Serialize(items, referenceOptions)).Elements("Item").Select(e => e.Element("N")!.Value), Is.EqualTo(new[] { "1", "99" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        items.ToArray()[1].ShouldBeSameAs(second); second.N.ShouldBe(99);
        var host = new GetterHost();
        NUnit.Framework.Assert.That(XElement.Parse(Serializer.Serialize(host)).Element("Values")!.Elements("Item").Select(e => e.Value), Is.EqualTo(new[] { "1", "2", "3" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        host.GetterCalls.ShouldBe(1);
        var replacement = new ReplacingEnumeratorQueue(); replacement.Enqueue(1);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize<ConcurrentQueue<int>>(replacement));
        replacement.Enumerations.ShouldBe(0);
        var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(new ConcurrentQueueConverter());
        Serializer.Serialize<ConcurrentQueue<int>>(replacement, opaqueOptions).ShouldContain(">opaque<",Shouldly.Case.Sensitive);
        replacement.Enumerations.ShouldBe(0);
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
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt();
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { if (Calls++ == 0) mutate(); writer.WriteValue(value); }
    }
    private sealed class ReferenceViewConverter(Action mutate) : XmlConverter<SnapshotItem>
    {
        private int calls;
        public override SnapshotItem Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::CoreXml.CoreXmlWriter writer, SnapshotItem value, XmlSerializerOptions options) { if (calls++ == 0) mutate(); writer.WriteElementString("N", value.N.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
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
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class FaultingIntConverter : XmlConverter<int>
    {
        internal int Reads; internal readonly Exception Failure = new InvalidOperationException("item fault");
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { int value = reader.ReadElementContentAsInt(); if (++Reads == 2) throw Failure; return value; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class ConcurrentQueueConverter : XmlConverter<ConcurrentQueue<int>>
    {
        internal int Reads, Writes;
        public override ConcurrentQueue<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return new ConcurrentQueue<int>([99]); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ConcurrentQueue<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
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
