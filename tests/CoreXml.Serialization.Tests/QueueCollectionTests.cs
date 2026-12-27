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

public sealed class QueueCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Test]
    public void Generic_runtime_and_byte_stream_roots_preserve_FIFO_and_duplicates_without_draining()
    {
        const string xml = "<Queue><Item>1</Item><Item>2</Item><Item>1</Item></Queue>";
        var generic = Serializer.Deserialize<Queue<int>>(xml)!;
        var runtime = Serializer.Deserialize(xml, typeof(Queue<int>)).ShouldBeOfType<Queue<int>>();
        foreach (var value in new[] { generic, runtime })
        {
            value.ToArray().ShouldBe(new[] { 1, 2, 1 });
            Serializer.Serialize(value).ShouldBe(xml);
            value.ToArray().ShouldBe(new[] { 1, 2, 1 });
        }
        runtime.Dequeue().ShouldBe(1); runtime.Dequeue().ShouldBe(2); runtime.Dequeue().ShouldBe(1); runtime.ShouldBeEmpty();
        using var stream = new MemoryStream(Serializer.SerializeToUtf8Bytes(generic));
        Serializer.Deserialize<Queue<int>>(stream)!.ToArray().ShouldBe(new[] { 1, 2, 1 });
        stream.CanRead.ShouldBeTrue();
    }

    [Test]
    public void Missing_nil_empty_and_repeated_nil_items_keep_distinct_meanings()
    {
        Serializer.Deserialize<QueueMemberModel>("<QueueMemberModel/>")!.Values!.ToArray().ShouldBe(new[] { 42 });
        Serializer.Deserialize<QueueMemberModel>($"<QueueMemberModel><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></QueueMemberModel>")!.Values.ShouldBeNull();
        (Serializer.Deserialize<QueueMemberModel>("<QueueMemberModel><Values/></QueueMemberModel>")!.Values!).ShouldBeEmpty();
        Serializer.Deserialize<Queue<int>>($"<Queue xmlns:xsi='{Xsi}' xsi:nil='true'/>").ShouldBeNull();
        var references = Serializer.Deserialize<Queue<string?>>($"<Queue xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></Queue>")!;
        references.ToArray().ShouldBe(new string?[] { null, "", null, "a<&" });
        Serializer.Serialize(references).ShouldContain("a&lt;&amp;",Shouldly.Case.Sensitive);
        Serializer.Deserialize<Queue<int?>>($"<Queue xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/></Queue>")!.ToArray().ShouldBe(new int?[] { null, 1, null });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Queue<int>>($"<Queue xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></Queue>"));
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
        var value = Serializer.Deserialize<Queue<int>>("<Queue><Item>1</Item><Item>01</Item><Item>2</Item></Queue>", options)!;
        value.ToArray().ShouldBe(new[] { 1, 1, 2 }); converter.Reads.ShouldBe(3);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Queue<int>>("<Queue><Item>1</Item><Item>bad</Item></Queue>", options)).InnerException.ShouldBeOfType<FormatException>();
        converter.Reads.ShouldBe(5);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Queue<int>>("<Queue><Item>3</Item></Queue><extra/>", options));
        converter.Reads.ShouldBe(6);
    }

    [Test]
    public void Exact_collection_converter_precedes_shape_and_nil_precedes_converter()
    {
        var converter = new QueueConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Serializer.Deserialize<Queue<int>>("<Queue>opaque</Queue>", options)!.ToArray().ShouldBe(new[] { 99 });
        Serializer.Serialize(new Queue<int>([1]), options).ShouldContain(">opaque<",Shouldly.Case.Sensitive);
        Serializer.Deserialize<Queue<int>>($"<Queue xmlns:xsi='{Xsi}' xsi:nil='true'/>", options).ShouldBeNull();
        converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(1);
    }

    [Test]
    public void Queue_population_does_not_call_item_hash_or_equality_and_converter_fault_identity_survives()
    {
        var value = Serializer.Deserialize<Queue<NeverCompared>>("<Queue><Item><N>1</N></Item><Item><N>1</N></Item></Queue>")!;
        value.Select(v => v.N).ShouldBe(new[] { 1, 1 });
        var converter = new FaultingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<Queue<int>>("<Queue><Item>1</Item><Item>2</Item></Queue>", options)).ShouldBeSameAs(converter.Failure);
        converter.Reads.ShouldBe(2);
    }

    [Test]
    public void Concurrent_reads_share_frozen_options_but_have_independent_FIFO_targets()
    {
        var options = new XmlSerializerOptions(); var results = new Queue<int>[32];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<Queue<int>>($"<Queue><Item>{i}</Item><Item>{i + 1}</Item><Item>{i}</Item></Queue>", options)!);
        options.IsReadOnly.ShouldBeTrue();
        for (int i = 0; i < results.Length; i++) results[i].ToArray().ShouldBe(new[] { i, i + 1, i });
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
    }

    [Test]
    public void Reflection_manual_generated_and_context_metadata_share_nested_queue_wire()
    {
        const string xml = "<queues><Numbers><Item>1</Item><Item>2</Item><Item>1</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></queues>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(QueueParityModel))!;
        var manual = new XmlTypeInfo(typeof(QueueParityModel), "queues", static () => new QueueParityModel(), reflection.Properties);
        var context = new QueueParityContext(); context.GetTypeInfo(typeof(QueueLeaf)).ShouldNotBeNull();
        var wires = new List<string>();
        foreach (var info in new[] { reflection, manual, context.QueueParityModel })
        {
            var copy = Serializer.Deserialize(xml, new XmlSerializerOptions(), info).ShouldBeOfType<QueueParityModel>();
            copy.Numbers.ToArray().ShouldBe(new[] { 1, 2, 1 }); copy.Leaves.ShouldHaveSingleItem().N.ShouldBe(17);
            copy.Nested.ShouldHaveSingleItem().ShouldBe(new[] { 3, 4 });
            wires.Add(Serializer.Serialize(copy, new XmlSerializerOptions(), info));
        }
        wires.ShouldAllMatch(wire => XElement.Parse(wire).ToString(SaveOptions.DisableFormatting).ShouldBe(XElement.Parse(xml).ToString(SaveOptions.DisableFormatting)));
        Serializer.Serialize(Serializer.Deserialize<QueueParityModel>(xml, context), context).ShouldBe(wires[0]);
    }

    [Test]
    public void Structural_names_document_limits_and_completion_remain_shared()
    {
        const string xml = "<Queue><Item>1</Item><Item>1</Item></Queue>";
        Serializer.Deserialize<Queue<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })!.Count.ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Queue<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Queue<List<int>>>("<Queue><Item><Item>1</Item></Item></Queue>", new XmlSerializerOptions { MaxDepth = 2 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Queue<int>>("<Queue><x:Item xmlns:x='urn:x'>1</x:Item></Queue>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Queue<int>>("<!DOCTYPE Queue [<!ENTITY x '1'>]><Queue><Item>&x;</Item></Queue>"));
    }
    [TestCase(typeof(DerivedQueue))]
    [TestCase(typeof(System.Collections.Queue))]
    [TestCase(typeof(System.Collections.Concurrent.ConcurrentQueue<int>))]
    public void Other_declared_queue_shapes_are_not_silently_admitted(Type type)
    {
        if (type == typeof(System.Collections.Concurrent.ConcurrentQueue<int>))
        {
            const string input = "<ConcurrentQueue><Item>1</Item><Item>2</Item><Item>3</Item></ConcurrentQueue>";
            var value = Serializer.Deserialize(input, type).ShouldBeOfType<System.Collections.Concurrent.ConcurrentQueue<int>>();
            value.ToArray().ShouldBe(new[] { 1, 2, 3 });
            string wire = Serializer.Serialize(value, type);
            NUnit.Framework.Assert.That(XElement.Parse(wire).Elements("Item").Select(e => e.Value), Is.EqualTo(new[] { 1, 2, 3 }.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture))).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            value.ToArray().ShouldBe(System.Text.Json.JsonSerializer.Deserialize<System.Collections.Concurrent.ConcurrentQueue<int>>("[1,2,3]")!.ToArray());
        }
        else ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<anything/>", type));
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
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class FaultingIntConverter : XmlConverter<int>
    {
        internal int Reads; internal readonly Exception Failure = new InvalidOperationException("item fault");
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { int value = reader.ReadElementContentAsInt(); if (++Reads == 2) throw Failure; return value; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class QueueConverter : XmlConverter<Queue<int>>
    {
        internal int Reads, Writes;
        public override Queue<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return new Queue<int>([99]); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Queue<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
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
