using System.Xml;
using System.Xml.Linq;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class StackCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Fact]
    public void Push_fold_matches_native_JSON_and_explicitly_reverses_top_first_roundtrips()
    {
        const string input = "<Stack><Item>1</Item><Item>2</Item><Item>3</Item></Stack>";
        const string output = "<Stack><Item>3</Item><Item>2</Item><Item>1</Item></Stack>";
        var generic = Serializer.Deserialize<Stack<int>>(input)!;
        var runtime = Assert.IsType<Stack<int>>(Serializer.Deserialize(input, typeof(Stack<int>)));
        Assert.Equal(System.Text.Json.JsonSerializer.Deserialize<Stack<int>>("[1,2,3]")!.ToArray(), generic.ToArray());
        foreach (var value in new[] { generic, runtime })
        {
            Assert.Equal(new[] { 3, 2, 1 }, value.ToArray()); Assert.Equal(output, Serializer.Serialize(value));
            Assert.Equal(new[] { 3, 2, 1 }, value.ToArray());
            Assert.Equal(new[] { 1, 2, 3 }, Serializer.Deserialize<Stack<int>>(output)!.ToArray());
        }
        Assert.Equal(3, runtime.Pop()); Assert.Equal(2, runtime.Pop()); Assert.Equal(1, runtime.Pop()); Assert.Empty(runtime);
        using var stream = new MemoryStream(Serializer.SerializeToUtf8Bytes(generic));
        Assert.Equal(new[] { 1, 2, 3 }, Serializer.Deserialize<Stack<int>>(stream)!.ToArray()); Assert.True(stream.CanRead);
    }

    [Fact]
    public void Presence_nil_positions_and_getter_only_nonpopulation_remain_distinct()
    {
        Assert.Equal(new[] { 42 }, Serializer.Deserialize<StackMemberModel>("<StackMemberModel/>")!.Values!.ToArray());
        Assert.Null(Serializer.Deserialize<StackMemberModel>($"<StackMemberModel><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></StackMemberModel>")!.Values);
        Assert.Empty(Serializer.Deserialize<StackMemberModel>("<StackMemberModel><Values/></StackMemberModel>")!.Values!);
        Assert.Null(Serializer.Deserialize<Stack<int>>($"<Stack xmlns:xsi='{Xsi}' xsi:nil='true'/>"));
        var references = Serializer.Deserialize<Stack<string?>>($"<Stack xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></Stack>")!;
        Assert.Equal(new string?[] { "a<&", null, "", null }, references.ToArray()); Assert.Contains("a&lt;&amp;", Serializer.Serialize(references));
        Assert.Equal(new int?[] { 2, null, 1, null }, Serializer.Deserialize<Stack<int?>>($"<Stack xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/><Item>2</Item></Stack>")!.ToArray());
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Stack<int>>($"<Stack xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></Stack>"));
        var existing = new GetterOnly(); var definition = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var info = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, definition.Properties);
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), info));
        Assert.Equal(new[] { 42 }, existing.Values.ToArray()); Assert.Contains("<Item>42</Item>", Serializer.Serialize(existing));
    }

    [Fact]
    public void Duplicate_wire_items_convert_once_and_later_failures_keep_effects()
    {
        var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.Equal(new[] { 2, 1, 1 }, Serializer.Deserialize<Stack<int>>("<Stack><Item>1</Item><Item>01</Item><Item>2</Item></Stack>", options)!.ToArray());
        Assert.Equal(3, converter.Reads);
        Assert.IsType<FormatException>(Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Stack<int>>("<Stack><Item>1</Item><Item>bad</Item></Stack>", options)).InnerException); Assert.Equal(5, converter.Reads);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Stack<int>>("<Stack><Item>3</Item></Stack><extra/>", options)); Assert.Equal(6, converter.Reads);
    }

    [Fact]
    public void Collection_converter_precedes_shape_and_nil_precedes_converter()
    {
        var converter = new StackConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.Equal(new[] { 99 }, Serializer.Deserialize<Stack<int>>("<Stack>opaque</Stack>", options)!.ToArray());
        Assert.Contains(">opaque<", Serializer.Serialize(new Stack<int>([1]), options));
        Assert.Null(Serializer.Deserialize<Stack<int>>($"<Stack xmlns:xsi='{Xsi}' xsi:nil='true'/>", options));
        Assert.Equal(1, converter.Reads); Assert.Equal(1, converter.Writes);
    }

    [Fact]
    public void Population_does_not_hash_compare_or_replace_converter_fault_identity()
    {
        var value = Serializer.Deserialize<Stack<NeverCompared>>("<Stack><Item><N>1</N></Item><Item><N>2</N></Item><Item><N>1</N></Item></Stack>")!;
        Assert.Equal(new[] { 1, 2, 1 }, value.Select(v => v.N));
        var converter = new FaultingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.Same(converter.Failure, Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<Stack<int>>("<Stack><Item>1</Item><Item>2</Item></Stack>", options))); Assert.Equal(2, converter.Reads);
    }

    [Fact]
    public void Concurrent_operations_share_options_but_not_stack_targets()
    {
        var options = new XmlSerializerOptions(); var results = new Stack<int>[32];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<Stack<int>>($"<Stack><Item>{i}</Item><Item>{i + 1}</Item><Item>{i + 2}</Item></Stack>", options)!);
        Assert.True(options.IsReadOnly);
        for (int i = 0; i < results.Length; i++) Assert.Equal(new[] { i + 2, i + 1, i }, results[i].ToArray());
        Assert.Equal(results.Length, results.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Fact]
    public void Reflection_manual_generated_and_context_routes_share_explicit_reversed_wire()
    {
        const string input = "<stacks><Numbers><Item>1</Item><Item>2</Item><Item>3</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></stacks>";
        const string output = "<stacks><Numbers><Item>3</Item><Item>2</Item><Item>1</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></stacks>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(StackParityModel))!;
        var manual = new XmlTypeInfo(typeof(StackParityModel), "stacks", static () => new StackParityModel(), reflection.Properties);
        var context = new StackParityContext(); Assert.NotNull(context.GetTypeInfo(typeof(StackLeaf)));
        foreach (var info in new[] { reflection, manual, context.StackParityModel })
        {
            var copy = Assert.IsType<StackParityModel>(Serializer.Deserialize(input, new XmlSerializerOptions(), info));
            Assert.Equal(new[] { 3, 2, 1 }, copy.Numbers.ToArray()); Assert.Equal(17, Assert.Single(copy.Leaves).N); Assert.Equal(new[] { 3, 4 }, Assert.Single(copy.Nested));
            Assert.Equal(XElement.Parse(output).ToString(SaveOptions.DisableFormatting), XElement.Parse(Serializer.Serialize(copy, new XmlSerializerOptions(), info)).ToString(SaveOptions.DisableFormatting));
        }
        Assert.Equal(XElement.Parse(output).ToString(SaveOptions.DisableFormatting), XElement.Parse(Serializer.Serialize(Serializer.Deserialize<StackParityModel>(input, context), context)).ToString(SaveOptions.DisableFormatting));
    }

    [Fact]
    public void Structural_names_security_limits_and_completion_remain_shared()
    {
        const string xml = "<Stack><Item>1</Item><Item>1</Item></Stack>";
        Assert.Equal(2, Serializer.Deserialize<Stack<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })!.Count);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Stack<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Stack<List<int>>>("<Stack><Item><Item>1</Item></Item></Stack>", new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Stack<int>>("<Stack><x:Item xmlns:x='urn:x'>1</x:Item></Stack>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Stack<int>>("<!DOCTYPE Stack [<!ENTITY x '1'>]><Stack><Item>&x;</Item></Stack>"));
    }

    [Theory]
    [InlineData(typeof(DerivedStack))]
    [InlineData(typeof(System.Collections.Stack))]
    [InlineData(typeof(System.Collections.Concurrent.ConcurrentStack<int>))]
    public void Other_declared_stack_shapes_are_not_silently_admitted(Type type)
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
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class FaultingIntConverter : XmlConverter<int>
    {
        internal int Reads; internal readonly Exception Failure = new InvalidOperationException("item fault");
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { int value = reader.ReadElementContentAsInt(); if (++Reads == 2) throw Failure; return value; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class StackConverter : XmlConverter<Stack<int>>
    {
        internal int Reads, Writes;
        public override Stack<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return new Stack<int>([99]); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Stack<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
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
