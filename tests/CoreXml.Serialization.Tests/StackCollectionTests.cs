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

public sealed class StackCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Test]
    public void Push_fold_matches_native_JSON_and_explicitly_reverses_top_first_roundtrips()
    {
        const string input = "<Stack><Item>1</Item><Item>2</Item><Item>3</Item></Stack>";
        const string output = "<Stack><Item>3</Item><Item>2</Item><Item>1</Item></Stack>";
        var generic = Serializer.Deserialize<Stack<int>>(input)!;
        var runtime = Serializer.Deserialize(input, typeof(Stack<int>)).ShouldBeOfType<Stack<int>>();
        generic.ToArray().ShouldBe(System.Text.Json.JsonSerializer.Deserialize<Stack<int>>("[1,2,3]")!.ToArray());
        foreach (var value in new[] { generic, runtime })
        {
            value.ToArray().ShouldBe(new[] { 3, 2, 1 }); Serializer.Serialize(value).ShouldBe(output);
            value.ToArray().ShouldBe(new[] { 3, 2, 1 });
            Serializer.Deserialize<Stack<int>>(output)!.ToArray().ShouldBe(new[] { 1, 2, 3 });
        }
        runtime.Pop().ShouldBe(3); runtime.Pop().ShouldBe(2); runtime.Pop().ShouldBe(1); runtime.ShouldBeEmpty();
        using var stream = new MemoryStream(Serializer.SerializeToUtf8Bytes(generic));
        Serializer.Deserialize<Stack<int>>(stream)!.ToArray().ShouldBe(new[] { 1, 2, 3 }); stream.CanRead.ShouldBeTrue();
    }

    [Test]
    public void Presence_nil_positions_and_getter_only_nonpopulation_remain_distinct()
    {
        Serializer.Deserialize<StackMemberModel>("<StackMemberModel/>")!.Values!.ToArray().ShouldBe(new[] { 42 });
        Serializer.Deserialize<StackMemberModel>($"<StackMemberModel><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></StackMemberModel>")!.Values.ShouldBeNull();
        (Serializer.Deserialize<StackMemberModel>("<StackMemberModel><Values/></StackMemberModel>")!.Values!).ShouldBeEmpty();
        Serializer.Deserialize<Stack<int>>($"<Stack xmlns:xsi='{Xsi}' xsi:nil='true'/>").ShouldBeNull();
        var references = Serializer.Deserialize<Stack<string?>>($"<Stack xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></Stack>")!;
        references.ToArray().ShouldBe(new string?[] { "a<&", null, "", null }); Serializer.Serialize(references).ShouldContain("a&lt;&amp;",Shouldly.Case.Sensitive);
        Serializer.Deserialize<Stack<int?>>($"<Stack xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/><Item>2</Item></Stack>")!.ToArray().ShouldBe(new int?[] { 2, null, 1, null });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Stack<int>>($"<Stack xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></Stack>"));
        var existing = new GetterOnly(); var definition = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var info = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, definition.Properties);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), info));
        existing.Values.ToArray().ShouldBe(new[] { 42 }); Serializer.Serialize(existing).ShouldContain("<Item>42</Item>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Duplicate_wire_items_convert_once_and_later_failures_keep_effects()
    {
        var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Serializer.Deserialize<Stack<int>>("<Stack><Item>1</Item><Item>01</Item><Item>2</Item></Stack>", options)!.ToArray().ShouldBe(new[] { 2, 1, 1 });
        converter.Reads.ShouldBe(3);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Stack<int>>("<Stack><Item>1</Item><Item>bad</Item></Stack>", options)).InnerException.ShouldBeOfType<FormatException>(); converter.Reads.ShouldBe(5);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Stack<int>>("<Stack><Item>3</Item></Stack><extra/>", options)); converter.Reads.ShouldBe(6);
    }

    [Test]
    public void Collection_converter_precedes_shape_and_nil_precedes_converter()
    {
        var converter = new StackConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Serializer.Deserialize<Stack<int>>("<Stack>opaque</Stack>", options)!.ToArray().ShouldBe(new[] { 99 });
        Serializer.Serialize(new Stack<int>([1]), options).ShouldContain(">opaque<",Shouldly.Case.Sensitive);
        Serializer.Deserialize<Stack<int>>($"<Stack xmlns:xsi='{Xsi}' xsi:nil='true'/>", options).ShouldBeNull();
        converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(1);
    }

    [Test]
    public void Population_does_not_hash_compare_or_replace_converter_fault_identity()
    {
        var value = Serializer.Deserialize<Stack<NeverCompared>>("<Stack><Item><N>1</N></Item><Item><N>2</N></Item><Item><N>1</N></Item></Stack>")!;
        value.Select(v => v.N).ShouldBe(new[] { 1, 2, 1 });
        var converter = new FaultingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<Stack<int>>("<Stack><Item>1</Item><Item>2</Item></Stack>", options)).ShouldBeSameAs(converter.Failure); converter.Reads.ShouldBe(2);
    }

    [Test]
    public void Concurrent_operations_share_options_but_not_stack_targets()
    {
        var options = new XmlSerializerOptions(); var results = new Stack<int>[32];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<Stack<int>>($"<Stack><Item>{i}</Item><Item>{i + 1}</Item><Item>{i + 2}</Item></Stack>", options)!);
        options.IsReadOnly.ShouldBeTrue();
        for (int i = 0; i < results.Length; i++) results[i].ToArray().ShouldBe(new[] { i + 2, i + 1, i });
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
    }

    [Test]
    public void Reflection_manual_generated_and_context_routes_share_explicit_reversed_wire()
    {
        const string input = "<stacks><Numbers><Item>1</Item><Item>2</Item><Item>3</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></stacks>";
        const string output = "<stacks><Numbers><Item>3</Item><Item>2</Item><Item>1</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></stacks>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(StackParityModel))!;
        var manual = new XmlTypeInfo(typeof(StackParityModel), "stacks", static () => new StackParityModel(), reflection.Properties);
        var context = new StackParityContext(); context.GetTypeInfo(typeof(StackLeaf)).ShouldNotBeNull();
        foreach (var info in new[] { reflection, manual, context.StackParityModel })
        {
            var copy = Serializer.Deserialize(input, new XmlSerializerOptions(), info).ShouldBeOfType<StackParityModel>();
            copy.Numbers.ToArray().ShouldBe(new[] { 3, 2, 1 }); copy.Leaves.ShouldHaveSingleItem().N.ShouldBe(17); copy.Nested.ShouldHaveSingleItem().ShouldBe(new[] { 3, 4 });
            XElement.Parse(Serializer.Serialize(copy, new XmlSerializerOptions(), info)).ToString(SaveOptions.DisableFormatting).ShouldBe(XElement.Parse(output).ToString(SaveOptions.DisableFormatting));
        }
        XElement.Parse(Serializer.Serialize(Serializer.Deserialize<StackParityModel>(input, context), context)).ToString(SaveOptions.DisableFormatting).ShouldBe(XElement.Parse(output).ToString(SaveOptions.DisableFormatting));
    }

    [Test]
    public void Structural_names_security_limits_and_completion_remain_shared()
    {
        const string xml = "<Stack><Item>1</Item><Item>1</Item></Stack>";
        Serializer.Deserialize<Stack<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })!.Count.ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Stack<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Stack<List<int>>>("<Stack><Item><Item>1</Item></Item></Stack>", new XmlSerializerOptions { MaxDepth = 2 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Stack<int>>("<Stack><x:Item xmlns:x='urn:x'>1</x:Item></Stack>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Stack<int>>("<!DOCTYPE Stack [<!ENTITY x '1'>]><Stack><Item>&x;</Item></Stack>"));
    }
    [TestCase(typeof(DerivedStack))]
    [TestCase(typeof(System.Collections.Stack))]
    [TestCase(typeof(System.Collections.Concurrent.ConcurrentStack<int>))]
    public void Other_declared_stack_shapes_are_not_silently_admitted(Type type)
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

    public sealed class DerivedStack : Stack<int> { }
    public sealed class GetterOnly { public Stack<int> Values { get; } = new([42]); }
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
    private sealed class StackConverter : XmlConverter<Stack<int>>
    {
        internal int Reads, Writes;
        public override Stack<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return new Stack<int>([99]); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Stack<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

public sealed class StackMemberModel { public Stack<int>? Values { get; set; } = new([42]); }
public sealed class StackLeaf { public int N { get; set; } }
[XmlRoot("stacks")]
public sealed class StackParityModel
{
    public Stack<int> Numbers { get; set; } = new();
    [XmlElement("Leaves", Namespace = "urn:leaves")] public Stack<StackLeaf> Leaves { get; set; } = new();
    public Stack<List<int>> Nested { get; set; } = new();
}
[XmlSerializable(typeof(StackParityModel))]
public partial class StackParityContext : XmlSerializerContext { }
