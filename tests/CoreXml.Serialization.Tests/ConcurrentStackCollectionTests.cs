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

public sealed class ConcurrentStackCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Test]
    public void Push_fold_matches_native_JSON_and_explicitly_reverses_top_first_roundtrips()
    {
        const string input = "<ConcurrentStack><Item>1</Item><Item>2</Item><Item>3</Item></ConcurrentStack>";
        const string output = "<ConcurrentStack><Item>3</Item><Item>2</Item><Item>1</Item></ConcurrentStack>";
        var generic = Serializer.Deserialize<ConcurrentStack<int>>(input)!;
        var runtime = Serializer.Deserialize(input, typeof(ConcurrentStack<int>)).ShouldBeOfType<ConcurrentStack<int>>();
        generic.ToArray().ShouldBe(System.Text.Json.JsonSerializer.Deserialize<ConcurrentStack<int>>("[1,2,3]")!.ToArray());
        foreach (var value in new[] { generic, runtime })
        {
            value.ToArray().ShouldBe(new[] { 3, 2, 1 }); Serializer.Serialize(value).ShouldBe(output);
            value.ToArray().ShouldBe(new[] { 3, 2, 1 });
            Serializer.Deserialize<ConcurrentStack<int>>(output)!.ToArray().ShouldBe(new[] { 1, 2, 3 });
        }
        runtime.TryPop(out int first).ShouldBeTrue(); first.ShouldBe(3);
        runtime.TryPop(out int second).ShouldBeTrue(); second.ShouldBe(2);
        runtime.TryPop(out int third).ShouldBeTrue(); third.ShouldBe(1); runtime.ShouldBeEmpty();
        using var stream = new MemoryStream(Serializer.SerializeToUtf8Bytes(generic));
        Serializer.Deserialize<ConcurrentStack<int>>(stream)!.ToArray().ShouldBe(new[] { 1, 2, 3 }); stream.CanRead.ShouldBeTrue();
    }

    [Test]
    public void Presence_nil_positions_and_getter_only_nonpopulation_remain_distinct()
    {
        Serializer.Deserialize<ConcurrentStackMemberModel>("<ConcurrentStackMemberModel/>")!.Values!.ToArray().ShouldBe(new[] { 42 });
        Serializer.Deserialize<ConcurrentStackMemberModel>($"<ConcurrentStackMemberModel><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></ConcurrentStackMemberModel>")!.Values.ShouldBeNull();
        (Serializer.Deserialize<ConcurrentStackMemberModel>("<ConcurrentStackMemberModel><Values/></ConcurrentStackMemberModel>")!.Values!).ShouldBeEmpty();
        Serializer.Deserialize<ConcurrentStack<int>>($"<ConcurrentStack xmlns:xsi='{Xsi}' xsi:nil='true'/>").ShouldBeNull();
        var references = Serializer.Deserialize<ConcurrentStack<string?>>($"<ConcurrentStack xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></ConcurrentStack>")!;
        references.ToArray().ShouldBe(new string?[] { "a<&", null, "", null }); Serializer.Serialize(references).ShouldContain("a&lt;&amp;",Shouldly.Case.Sensitive);
        Serializer.Deserialize<ConcurrentStack<int?>>($"<ConcurrentStack xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/><Item>2</Item></ConcurrentStack>")!.ToArray().ShouldBe(new int?[] { 2, null, 1, null });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<int>>($"<ConcurrentStack xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></ConcurrentStack>"));
        var existing = new GetterOnly(); var definition = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var info = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, definition.Properties);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), info));
        existing.Values.ToArray().ShouldBe(new[] { 42 }); Serializer.Serialize(existing).ShouldContain("<Item>42</Item>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Duplicate_wire_items_convert_once_and_later_failures_keep_effects()
    {
        var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Serializer.Deserialize<ConcurrentStack<int>>("<ConcurrentStack><Item>1</Item><Item>01</Item><Item>2</Item></ConcurrentStack>", options)!.ToArray().ShouldBe(new[] { 2, 1, 1 });
        converter.Reads.ShouldBe(3);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<int>>("<ConcurrentStack><Item>1</Item><Item>bad</Item></ConcurrentStack>", options)).InnerException.ShouldBeOfType<FormatException>(); converter.Reads.ShouldBe(5);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<int>>("<ConcurrentStack><Item>3</Item></ConcurrentStack><extra/>", options)); converter.Reads.ShouldBe(6);
    }

    [Test]
    public void Collection_converter_precedes_shape_and_nil_precedes_converter()
    {
        var converter = new ConcurrentStackConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Serializer.Deserialize<ConcurrentStack<int>>("<ConcurrentStack>opaque</ConcurrentStack>", options)!.ToArray().ShouldBe(new[] { 99 });
        Serializer.Serialize(new ConcurrentStack<int>([1]), options).ShouldContain(">opaque<",Shouldly.Case.Sensitive);
        Serializer.Deserialize<ConcurrentStack<int>>($"<ConcurrentStack xmlns:xsi='{Xsi}' xsi:nil='true'/>", options).ShouldBeNull();
        converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(1);
    }

    [Test]
    public void Population_does_not_hash_compare_or_replace_converter_fault_identity()
    {
        var value = Serializer.Deserialize<ConcurrentStack<NeverCompared>>("<ConcurrentStack><Item><N>1</N></Item><Item><N>2</N></Item><Item><N>1</N></Item></ConcurrentStack>")!;
        value.Select(v => v.N).ShouldBe(new[] { 1, 2, 1 });
        var converter = new FaultingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<ConcurrentStack<int>>("<ConcurrentStack><Item>1</Item><Item>2</Item></ConcurrentStack>", options)).ShouldBeSameAs(converter.Failure); converter.Reads.ShouldBe(2);
    }

    [Test]
    public void Concurrent_operations_share_options_but_not_stack_targets()
    {
        var options = new XmlSerializerOptions(); var results = new ConcurrentStack<int>[32];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<ConcurrentStack<int>>($"<ConcurrentStack><Item>{i}</Item><Item>{i + 1}</Item><Item>{i + 2}</Item></ConcurrentStack>", options)!);
        options.IsReadOnly.ShouldBeTrue();
        for (int i = 0; i < results.Length; i++) results[i].ToArray().ShouldBe(new[] { i + 2, i + 1, i });
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
    }

    [Test]
    public void Reflection_manual_generated_and_context_routes_share_explicit_reversed_wire()
    {
        const string input = "<stacks><Numbers><Item>1</Item><Item>2</Item><Item>3</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></stacks>";
        const string output = "<stacks><Numbers><Item>3</Item><Item>2</Item><Item>1</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></stacks>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ConcurrentStackParityModel))!;
        var manual = new XmlTypeInfo(typeof(ConcurrentStackParityModel), "stacks", static () => new ConcurrentStackParityModel(), reflection.Properties);
        var context = new ConcurrentStackParityContext(); context.GetTypeInfo(typeof(ConcurrentStackLeaf)).ShouldNotBeNull();
        foreach (var info in new[] { reflection, manual, context.ConcurrentStackParityModel })
        {
            var copy = Serializer.Deserialize(input, new XmlSerializerOptions(), info).ShouldBeOfType<ConcurrentStackParityModel>();
            copy.Numbers.ToArray().ShouldBe(new[] { 3, 2, 1 }); copy.Leaves.ShouldHaveSingleItem().N.ShouldBe(17); copy.Nested.ShouldHaveSingleItem().ShouldBe(new[] { 3, 4 });
            XElement.Parse(Serializer.Serialize(copy, new XmlSerializerOptions(), info)).ToString(SaveOptions.DisableFormatting).ShouldBe(XElement.Parse(output).ToString(SaveOptions.DisableFormatting));
        }
        XElement.Parse(Serializer.Serialize(Serializer.Deserialize<ConcurrentStackParityModel>(input, context), context)).ToString(SaveOptions.DisableFormatting).ShouldBe(XElement.Parse(output).ToString(SaveOptions.DisableFormatting));
    }

    [Test]
    public void Structural_names_security_limits_and_completion_remain_shared()
    {
        const string xml = "<ConcurrentStack><Item>1</Item><Item>1</Item></ConcurrentStack>";
        Serializer.Deserialize<ConcurrentStack<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })!.Count.ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<List<int>>>("<ConcurrentStack><Item><Item>1</Item></Item></ConcurrentStack>", new XmlSerializerOptions { MaxDepth = 2 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<int>>("<ConcurrentStack><x:Item xmlns:x='urn:x'>1</x:Item></ConcurrentStack>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<int>>("<!DOCTYPE ConcurrentStack [<!ENTITY x '1'>]><ConcurrentStack><Item>&x;</Item></ConcurrentStack>"));
    }
    [TestCase(typeof(DerivedConcurrentStack))]
    [TestCase(typeof(System.Collections.Stack))]
    [TestCase(typeof(System.Collections.Concurrent.ConcurrentQueue<int>))]
    public void Other_declared_stack_shapes_are_not_silently_admitted(Type type)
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

    [Test]
    public void Native_head_snapshot_preserves_topology_not_item_state_or_getter_entry_time()
    {
        foreach (int length in new[] { 2, 65 })
        foreach (bool clear in new[] { false, true })
        {
            var stack = new ConcurrentStack<int>();
            foreach (int item in Enumerable.Range(1, length)) stack.Push(item);
            var converter = new MutationConverter(() =>
            {
                if (clear) stack.Clear();
                else { stack.TryPop(out int removed).ShouldBeTrue(); removed.ShouldBe(length); }
                stack.Push(999);
            });
            var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            var xml = XElement.Parse(Serializer.Serialize(stack, options));
            xml.Elements("Item").Select(e => int.Parse(e.Value, System.Globalization.CultureInfo.InvariantCulture)).ShouldBe(Enumerable.Range(1, length).Reverse());
            converter.Calls.ShouldBe(length);
            stack.ToArray().ShouldBe(clear ? new[] { 999 } : new[] { 999 }.Concat(Enumerable.Range(1, length - 1).Reverse()).ToArray());
        }
        var first = new SnapshotItem { N = 1 }; var second = new SnapshotItem { N = 2 };
        var items = new ConcurrentStack<SnapshotItem>(); items.Push(second); items.Push(first);
        var referenceOptions = new XmlSerializerOptions(); referenceOptions.Converters.Add(new ReferenceViewConverter(() => second.N = 99));
        NUnit.Framework.Assert.That(XElement.Parse(Serializer.Serialize(items, referenceOptions)).Elements("Item").Select(e => e.Element("N")!.Value), Is.EqualTo(new[] { "1", "99" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        items.ToArray()[1].ShouldBeSameAs(second); second.N.ShouldBe(99);
        var host = new GetterHost();
        NUnit.Framework.Assert.That(XElement.Parse(Serializer.Serialize(host)).Element("Values")!.Elements("Item").Select(e => e.Value), Is.EqualTo(new[] { "3", "2", "1" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        host.GetterCalls.ShouldBe(1);
        var replacement = new ReplacingEnumeratorStack(); replacement.Push(1);
        var sentinel = new MutationConverter(() => throw new InvalidOperationException("Unexpected item"));
        var rejectionOptions = new XmlSerializerOptions(); rejectionOptions.Converters.Add(sentinel);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize<ConcurrentStack<int>>(replacement, rejectionOptions));
        replacement.Enumerations.ShouldBe(0); sentinel.Calls.ShouldBe(0);
        var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(new ConcurrentStackConverter());
        Serializer.Serialize<ConcurrentStack<int>>(replacement, opaqueOptions).ShouldContain(">opaque<",Shouldly.Case.Sensitive); replacement.Enumerations.ShouldBe(0);
    }

    public sealed class ReplacingEnumeratorStack : ConcurrentStack<int>, System.Collections.IEnumerable
    {
        public int Enumerations { get; private set; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() { Enumerations++; throw new InvalidOperationException("Replaced enumerator"); }
    }
    public sealed class SnapshotItem { public int N { get; set; } }
    public sealed class GetterHost
    {
        private readonly ConcurrentStack<int> values = new([1, 2]);
        [XmlIgnore] public int GetterCalls { get; private set; }
        public ConcurrentStack<int> Values { get { GetterCalls++; values.Push(3); return values; } }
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

    public sealed class DerivedConcurrentStack : ConcurrentStack<int> { }
    public sealed class GetterOnly { public ConcurrentStack<int> Values { get; } = new([42]); }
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
    private sealed class ConcurrentStackConverter : XmlConverter<ConcurrentStack<int>>
    {
        internal int Reads, Writes;
        public override ConcurrentStack<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return new ConcurrentStack<int>([99]); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ConcurrentStack<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

public sealed class ConcurrentStackMemberModel { public ConcurrentStack<int>? Values { get; set; } = new([42]); }
public sealed class ConcurrentStackLeaf { public int N { get; set; } }
[XmlRoot("stacks")]
public sealed class ConcurrentStackParityModel
{
    public ConcurrentStack<int> Numbers { get; set; } = new();
    [XmlElement("Leaves", Namespace = "urn:leaves")] public ConcurrentStack<ConcurrentStackLeaf> Leaves { get; set; } = new();
    public ConcurrentStack<List<int>> Nested { get; set; } = new();
}
[XmlSerializable(typeof(ConcurrentStackParityModel))]
public partial class ConcurrentStackParityContext : XmlSerializerContext { }
