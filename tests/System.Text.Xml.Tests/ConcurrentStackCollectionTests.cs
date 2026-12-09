using System.Collections.Concurrent;
using System.Xml;
using System.Xml.Linq;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ConcurrentStackCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Fact]
    public void Push_fold_matches_native_JSON_and_explicitly_reverses_top_first_roundtrips()
    {
        const string input = "<ConcurrentStack><Item>1</Item><Item>2</Item><Item>3</Item></ConcurrentStack>";
        const string output = "<ConcurrentStack><Item>3</Item><Item>2</Item><Item>1</Item></ConcurrentStack>";
        var generic = Serializer.Deserialize<ConcurrentStack<int>>(input)!;
        var runtime = Assert.IsType<ConcurrentStack<int>>(Serializer.Deserialize(input, typeof(ConcurrentStack<int>)));
        Assert.Equal(System.Text.Json.JsonSerializer.Deserialize<ConcurrentStack<int>>("[1,2,3]")!.ToArray(), generic.ToArray());
        foreach (var value in new[] { generic, runtime })
        {
            Assert.Equal(new[] { 3, 2, 1 }, value.ToArray()); Assert.Equal(output, Serializer.Serialize(value));
            Assert.Equal(new[] { 3, 2, 1 }, value.ToArray());
            Assert.Equal(new[] { 1, 2, 3 }, Serializer.Deserialize<ConcurrentStack<int>>(output)!.ToArray());
        }
        Assert.True(runtime.TryPop(out int first)); Assert.Equal(3, first);
        Assert.True(runtime.TryPop(out int second)); Assert.Equal(2, second);
        Assert.True(runtime.TryPop(out int third)); Assert.Equal(1, third); Assert.Empty(runtime);
        using var stream = new MemoryStream(Serializer.SerializeToUtf8Bytes(generic));
        Assert.Equal(new[] { 1, 2, 3 }, Serializer.Deserialize<ConcurrentStack<int>>(stream)!.ToArray()); Assert.True(stream.CanRead);
    }

    [Fact]
    public void Presence_nil_positions_and_getter_only_nonpopulation_remain_distinct()
    {
        Assert.Equal(new[] { 42 }, Serializer.Deserialize<ConcurrentStackMemberModel>("<ConcurrentStackMemberModel/>")!.Values!.ToArray());
        Assert.Null(Serializer.Deserialize<ConcurrentStackMemberModel>($"<ConcurrentStackMemberModel><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></ConcurrentStackMemberModel>")!.Values);
        Assert.Empty(Serializer.Deserialize<ConcurrentStackMemberModel>("<ConcurrentStackMemberModel><Values/></ConcurrentStackMemberModel>")!.Values!);
        Assert.Null(Serializer.Deserialize<ConcurrentStack<int>>($"<ConcurrentStack xmlns:xsi='{Xsi}' xsi:nil='true'/>"));
        var references = Serializer.Deserialize<ConcurrentStack<string?>>($"<ConcurrentStack xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></ConcurrentStack>")!;
        Assert.Equal(new string?[] { "a<&", null, "", null }, references.ToArray()); Assert.Contains("a&lt;&amp;", Serializer.Serialize(references));
        Assert.Equal(new int?[] { 2, null, 1, null }, Serializer.Deserialize<ConcurrentStack<int?>>($"<ConcurrentStack xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/><Item>2</Item></ConcurrentStack>")!.ToArray());
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<int>>($"<ConcurrentStack xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></ConcurrentStack>"));
        var existing = new GetterOnly(); var definition = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var info = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, definition.Properties);
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), info));
        Assert.Equal(new[] { 42 }, existing.Values.ToArray()); Assert.Contains("<Item>42</Item>", Serializer.Serialize(existing));
    }

    [Fact]
    public void Duplicate_wire_items_convert_once_and_later_failures_keep_effects()
    {
        var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.Equal(new[] { 2, 1, 1 }, Serializer.Deserialize<ConcurrentStack<int>>("<ConcurrentStack><Item>1</Item><Item>01</Item><Item>2</Item></ConcurrentStack>", options)!.ToArray());
        Assert.Equal(3, converter.Reads);
        Assert.IsType<FormatException>(Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<int>>("<ConcurrentStack><Item>1</Item><Item>bad</Item></ConcurrentStack>", options)).InnerException); Assert.Equal(5, converter.Reads);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<int>>("<ConcurrentStack><Item>3</Item></ConcurrentStack><extra/>", options)); Assert.Equal(6, converter.Reads);
    }

    [Fact]
    public void Collection_converter_precedes_shape_and_nil_precedes_converter()
    {
        var converter = new ConcurrentStackConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.Equal(new[] { 99 }, Serializer.Deserialize<ConcurrentStack<int>>("<ConcurrentStack>opaque</ConcurrentStack>", options)!.ToArray());
        Assert.Contains(">opaque<", Serializer.Serialize(new ConcurrentStack<int>([1]), options));
        Assert.Null(Serializer.Deserialize<ConcurrentStack<int>>($"<ConcurrentStack xmlns:xsi='{Xsi}' xsi:nil='true'/>", options));
        Assert.Equal(1, converter.Reads); Assert.Equal(1, converter.Writes);
    }

    [Fact]
    public void Population_does_not_hash_compare_or_replace_converter_fault_identity()
    {
        var value = Serializer.Deserialize<ConcurrentStack<NeverCompared>>("<ConcurrentStack><Item><N>1</N></Item><Item><N>2</N></Item><Item><N>1</N></Item></ConcurrentStack>")!;
        Assert.Equal(new[] { 1, 2, 1 }, value.Select(v => v.N));
        var converter = new FaultingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.Same(converter.Failure, Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<ConcurrentStack<int>>("<ConcurrentStack><Item>1</Item><Item>2</Item></ConcurrentStack>", options))); Assert.Equal(2, converter.Reads);
    }

    [Fact]
    public void Concurrent_operations_share_options_but_not_stack_targets()
    {
        var options = new XmlSerializerOptions(); var results = new ConcurrentStack<int>[32];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<ConcurrentStack<int>>($"<ConcurrentStack><Item>{i}</Item><Item>{i + 1}</Item><Item>{i + 2}</Item></ConcurrentStack>", options)!);
        Assert.True(options.IsReadOnly);
        for (int i = 0; i < results.Length; i++) Assert.Equal(new[] { i + 2, i + 1, i }, results[i].ToArray());
        Assert.Equal(results.Length, results.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Fact]
    public void Reflection_manual_generated_and_context_routes_share_explicit_reversed_wire()
    {
        const string input = "<stacks><Numbers><Item>1</Item><Item>2</Item><Item>3</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></stacks>";
        const string output = "<stacks><Numbers><Item>3</Item><Item>2</Item><Item>1</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></stacks>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ConcurrentStackParityModel))!;
        var manual = new XmlTypeInfo(typeof(ConcurrentStackParityModel), "stacks", static () => new ConcurrentStackParityModel(), reflection.Properties);
        var context = new ConcurrentStackParityContext(); Assert.NotNull(context.GetTypeInfo(typeof(ConcurrentStackLeaf)));
        foreach (var info in new[] { reflection, manual, context.ConcurrentStackParityModel })
        {
            var copy = Assert.IsType<ConcurrentStackParityModel>(Serializer.Deserialize(input, new XmlSerializerOptions(), info));
            Assert.Equal(new[] { 3, 2, 1 }, copy.Numbers.ToArray()); Assert.Equal(17, Assert.Single(copy.Leaves).N); Assert.Equal(new[] { 3, 4 }, Assert.Single(copy.Nested));
            Assert.Equal(XElement.Parse(output).ToString(SaveOptions.DisableFormatting), XElement.Parse(Serializer.Serialize(copy, new XmlSerializerOptions(), info)).ToString(SaveOptions.DisableFormatting));
        }
        Assert.Equal(XElement.Parse(output).ToString(SaveOptions.DisableFormatting), XElement.Parse(Serializer.Serialize(Serializer.Deserialize<ConcurrentStackParityModel>(input, context), context)).ToString(SaveOptions.DisableFormatting));
    }

    [Fact]
    public void Structural_names_security_limits_and_completion_remain_shared()
    {
        const string xml = "<ConcurrentStack><Item>1</Item><Item>1</Item></ConcurrentStack>";
        Assert.Equal(2, Serializer.Deserialize<ConcurrentStack<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })!.Count);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<List<int>>>("<ConcurrentStack><Item><Item>1</Item></Item></ConcurrentStack>", new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<int>>("<ConcurrentStack><x:Item xmlns:x='urn:x'>1</x:Item></ConcurrentStack>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConcurrentStack<int>>("<!DOCTYPE ConcurrentStack [<!ENTITY x '1'>]><ConcurrentStack><Item>&x;</Item></ConcurrentStack>"));
    }

    [Theory]
    [InlineData(typeof(DerivedConcurrentStack))]
    [InlineData(typeof(System.Collections.Stack))]
    [InlineData(typeof(System.Collections.Concurrent.ConcurrentQueue<int>))]
    public void Other_declared_stack_shapes_are_not_silently_admitted(Type type)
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

    [Fact]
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
                else { Assert.True(stack.TryPop(out int removed)); Assert.Equal(length, removed); }
                stack.Push(999);
            });
            var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            var xml = XElement.Parse(Serializer.Serialize(stack, options));
            Assert.Equal(Enumerable.Range(1, length).Reverse(), xml.Elements("Item").Select(e => int.Parse(e.Value, System.Globalization.CultureInfo.InvariantCulture)));
            Assert.Equal(length, converter.Calls);
            Assert.Equal(clear ? new[] { 999 } : new[] { 999 }.Concat(Enumerable.Range(1, length - 1).Reverse()).ToArray(), stack.ToArray());
        }
        var first = new SnapshotItem { N = 1 }; var second = new SnapshotItem { N = 2 };
        var items = new ConcurrentStack<SnapshotItem>(); items.Push(second); items.Push(first);
        var referenceOptions = new XmlSerializerOptions(); referenceOptions.Converters.Add(new ReferenceViewConverter(() => second.N = 99));
        Assert.Equal(new[] { "1", "99" }, XElement.Parse(Serializer.Serialize(items, referenceOptions)).Elements("Item").Select(e => e.Element("N")!.Value), StringComparer.Ordinal);
        Assert.Same(second, items.ToArray()[1]); Assert.Equal(99, second.N);
        var host = new GetterHost();
        Assert.Equal(new[] { "3", "2", "1" }, XElement.Parse(Serializer.Serialize(host)).Element("Values")!.Elements("Item").Select(e => e.Value), StringComparer.Ordinal);
        Assert.Equal(1, host.GetterCalls);
        var replacement = new ReplacingEnumeratorStack(); replacement.Push(1);
        var sentinel = new MutationConverter(() => throw new InvalidOperationException("Unexpected item"));
        var rejectionOptions = new XmlSerializerOptions(); rejectionOptions.Converters.Add(sentinel);
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize<ConcurrentStack<int>>(replacement, rejectionOptions));
        Assert.Equal(0, replacement.Enumerations); Assert.Equal(0, sentinel.Calls);
        var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(new ConcurrentStackConverter());
        Assert.Contains(">opaque<", Serializer.Serialize<ConcurrentStack<int>>(replacement, opaqueOptions)); Assert.Equal(0, replacement.Enumerations);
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
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { if (Calls++ == 0) mutate(); writer.WriteValue(value); }
    }
    private sealed class ReferenceViewConverter(Action mutate) : XmlConverter<SnapshotItem>
    {
        private int calls;
        public override SnapshotItem Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, SnapshotItem value, XmlSerializerOptions options) { if (calls++ == 0) mutate(); writer.WriteElementString("N", value.N.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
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
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class FaultingIntConverter : XmlConverter<int>
    {
        internal int Reads; internal readonly Exception Failure = new InvalidOperationException("item fault");
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { int value = reader.ReadElementContentAsInt(); if (++Reads == 2) throw Failure; return value; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class ConcurrentStackConverter : XmlConverter<ConcurrentStack<int>>
    {
        internal int Reads, Writes;
        public override ConcurrentStack<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return new ConcurrentStack<int>([99]); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ConcurrentStack<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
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
