using System.Xml;
using System.Xml.Linq;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class SetCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Closed_set_roots_use_default_equality_and_unqualified_items(bool contractInterface)
    {
        Type type = contractInterface ? typeof(ISet<int>) : typeof(HashSet<int>);
        string rootName = contractInterface ? "ISet" : "HashSet";
        var set = Assert.IsType<HashSet<int>>(Serializer.Deserialize($"<{rootName}><Item>1</Item><Item>01</Item><Item>2</Item></{rootName}>", type));
        Assert.True(set.SetEquals([1, 2]));
        Assert.Same(EqualityComparer<int>.Default, set.Comparer);
        var root = XElement.Parse(Serializer.Serialize(set, type));
        Assert.Equal(XName.Get(rootName), root.Name);
        Assert.Equal(set.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)), root.Elements().Select(e => e.Value), StringComparer.Ordinal);
        Assert.All(root.Elements(), e => Assert.Equal(XName.Get("Item"), e.Name));
    }

    [Fact]
    public void Absent_nil_empty_and_nullable_items_remain_distinct()
    {
        Assert.True(Serializer.Deserialize<SetMemberModel>("<SetMemberModel/>")!.Items!.SetEquals([42]));
        Assert.Null(Serializer.Deserialize<SetMemberModel>($"<SetMemberModel><Items xmlns:xsi='{Xsi}' xsi:nil='true'/></SetMemberModel>")!.Items);
        Assert.Empty(Serializer.Deserialize<SetMemberModel>("<SetMemberModel><Items/></SetMemberModel>")!.Items!);
        Assert.Null(Serializer.Deserialize<ISet<int>>($"<ISet xmlns:xsi='{Xsi}' xsi:nil='true'/>"));
        var references = Serializer.Deserialize<HashSet<string?>>($"<HashSet xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/></HashSet>")!;
        Assert.True(references.SetEquals([null, ""]));
        var nullable = Serializer.Deserialize<ISet<int?>>($"<ISet xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item>01</Item></ISet>")!;
        Assert.True(nullable.SetEquals([null, 1]));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<HashSet<int>>($"<HashSet xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></HashSet>"));
        Assert.Contains("xsi:nil=\"true\"", Serializer.Serialize<ISet<int>?>(null));
    }

    [Fact]
    public void Writes_escape_content_and_do_not_restore_a_custom_comparer()
    {
        ISet<string> value = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a<&", "B" };
        string xml = Serializer.Serialize(value);
        Assert.Contains("a&lt;&amp;", xml);
        Assert.Equal(value.ToArray(), XElement.Parse(xml).Elements("Item").Select(e => e.Value).ToArray());
        var result = Assert.IsType<HashSet<string>>(Serializer.Deserialize<ISet<string>>("<ISet><Item>a</Item><Item>A</Item></ISet>"));
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void Every_duplicate_wire_item_converts_once_and_later_failure_does_not_undo_effects()
    {
        var converter = new CountingIntConverter();
        var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var set = Serializer.Deserialize<ISet<int>>("<ISet><Item>1</Item><Item>01</Item><Item>2</Item></ISet>", options)!;
        Assert.True(set.SetEquals([1, 2])); Assert.Equal(3, converter.Reads);
        Assert.IsType<FormatException>(Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ISet<int>>("<ISet><Item>1</Item><Item>01</Item><Item>bad</Item></ISet>", options)).InnerException);
        Assert.Equal(6, converter.Reads);
    }

    [Fact]
    public void Exact_collection_converter_precedes_shape_but_nil_precedes_converter()
    {
        var converter = new SetConverter();
        var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.True(Serializer.Deserialize<HashSet<int>>("<HashSet>opaque</HashSet>", options)!.SetEquals([99]));
        Assert.Contains(">opaque<", Serializer.Serialize(new HashSet<int> { 1 }, options));
        Assert.Equal(1, converter.Reads); Assert.Equal(1, converter.Writes);
        Assert.True(Serializer.Deserialize<ISet<int>>("<ISet><Item>1</Item></ISet>", options)!.SetEquals([1]));
        Assert.Null(Serializer.Deserialize<HashSet<int>>($"<HashSet xmlns:xsi='{Xsi}' xsi:nil='true'/>", options));
        Assert.Equal(1, converter.Reads);
    }

    [Fact]
    public void Hash_and_equality_faults_keep_original_exception_identity_on_repeated_invocation()
    {
        var hashOptions = new XmlSerializerOptions();
        int before = HashFailure.HashCalls;
        for (int i = 0; i < 3; i++)
            Assert.Same(HashFailure.Failure, Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<ISet<HashFailure>>("<ISet><Item><Number>1</Number></Item></ISet>", hashOptions)));
        Assert.Equal(before + 3, HashFailure.HashCalls);
        var equalityOptions = new XmlSerializerOptions();
        before = EqualityFailure.HashCalls;
        for (int i = 0; i < 3; i++)
            Assert.Same(EqualityFailure.Failure, Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<HashSet<EqualityFailure>>("<HashSet><Item><Number>1</Number></Item><Item><Number>2</Number></Item></HashSet>", equalityOptions)));
        Assert.Equal(before + 6, EqualityFailure.HashCalls);
    }

    [Fact]
    public void Concurrent_reads_share_options_and_invokers_but_not_population_targets()
    {
        var options = new XmlSerializerOptions();
        var results = new ISet<int>[32];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<ISet<int>>($"<ISet><Item>{i}</Item><Item>{i + 1}</Item><Item>{i}</Item></ISet>", options)!);
        Assert.True(options.IsReadOnly);
        for (int i = 0; i < results.Length; i++) Assert.True(results[i].SetEquals([i, i + 1]));
        Assert.Equal(results.Length, results.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Fact]
    public void Reflection_manual_generated_and_context_routes_share_nested_set_wire()
    {
        const string xml = "<sets><Values xmlns='urn:values'><Item xmlns=''><Number>17</Number></Item></Values><Nested><Item><Item>1</Item><Item>2</Item></Item></Nested></sets>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(SetParityModel))!;
        var manual = new XmlTypeInfo(typeof(SetParityModel), "sets", static () => new SetParityModel(), reflection.Properties);
        var context = new SetParityContext();
        Assert.NotNull(context.GetTypeInfo(typeof(SetLeaf)));
        var wires = new List<string>();
        foreach (var info in new[] { reflection, manual, context.SetParityModel })
        {
            var copy = Assert.IsType<SetParityModel>(Serializer.Deserialize(xml, new XmlSerializerOptions(), info));
            Assert.Equal(17, Assert.Single(copy.Values).Number);
            Assert.Equal(new[] { 1, 2 }, Assert.Single(copy.Nested));
            wires.Add(Serializer.Serialize(copy, new XmlSerializerOptions(), info));
        }
        Assert.All(wires, wire => Assert.Equal(XElement.Parse(xml).ToString(SaveOptions.DisableFormatting), XElement.Parse(wire).ToString(SaveOptions.DisableFormatting)));
        var generated = Serializer.Deserialize<SetParityModel>(xml, context)!;
        Assert.Equal(17, Assert.Single(generated.Values).Number);
        Assert.Equal(wires[0], Serializer.Serialize(generated, context));
    }

    [Fact]
    public void Structural_names_limits_and_document_completion_still_apply()
    {
        const string xml = "<ISet><Item>1</Item><Item>01</Item></ISet>";
        Assert.Single(Serializer.Deserialize<ISet<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })!);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ISet<int>>(xml, new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ISet<List<int>>>("<ISet><Item><Item>1</Item></Item></ISet>", new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ISet<int>>("<ISet><x:Item xmlns:x='urn:x'>1</x:Item></ISet>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ISet<int>>("<!DOCTYPE ISet [<!ENTITY x '1'>]><ISet><Item>&x;</Item></ISet>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ISet<int>>(xml + "<extra/>"));
    }

    [Theory]
    [InlineData(typeof(DerivedSet))]
    [InlineData(typeof(SortedSet<int>))]
    [InlineData(typeof(IReadOnlySet<int>))]
    [InlineData(typeof(Queue<int>))]
    public void Other_declared_collection_shapes_are_not_silently_admitted(Type type)
    {
        if (type == typeof(Queue<int>))
        {
            const string input = "<Queue><Item>1</Item><Item>2</Item><Item>3</Item></Queue>";
            var value = Assert.IsType<Queue<int>>(Serializer.Deserialize(input, type));
            Assert.Equal(new[] { 1, 2, 3 }, value.ToArray());
            string wire = Serializer.Serialize(value, type);
            Assert.Equal(new[] { 1, 2, 3 }.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                XElement.Parse(wire).Elements("Item").Select(e => e.Value), StringComparer.Ordinal);
            Assert.Equal(System.Text.Json.JsonSerializer.Deserialize<Queue<int>>("[1,2,3]")!.ToArray(), value.ToArray());
        }
        else if (type == typeof(SortedSet<int>))
        {
            const string input = "<SortedSet><Item>3</Item><Item>1</Item><Item>3</Item></SortedSet>";
            var value = Assert.IsType<SortedSet<int>>(Serializer.Deserialize(input, type));
            Assert.Equal(new[] { 1, 3 }, value.ToArray());
            Assert.Equal("<SortedSet><Item>1</Item><Item>3</Item></SortedSet>", Serializer.Serialize(value, type));
            Assert.Equal(System.Text.Json.JsonSerializer.Deserialize<SortedSet<int>>("[3,1,3]")!.ToArray(), value.ToArray());
        }
        else if (type == typeof(IReadOnlySet<int>))
        {
            const string input = "<IReadOnlySet><Item>3</Item><Item>1</Item><Item>3</Item></IReadOnlySet>";
            var value = Assert.IsType<HashSet<int>>(Serializer.Deserialize(input, type));
            Assert.Equal(new[] { 1, 3 }, value.OrderBy(x => x).ToArray());
            Assert.Equal([1, 3], XElement.Parse(Serializer.Serialize(value, type)).Elements("Item").Select(e => int.Parse(e.Value, System.Globalization.CultureInfo.InvariantCulture)).OrderBy(x => x).ToArray());
        }
        else Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<anything/>", type));
    }

    public sealed class DerivedSet : HashSet<int> { }
    public sealed class HashFailure
    {
        internal static readonly Exception Failure = new InvalidOperationException("hash");
        internal static int HashCalls;
        public int Number { get; set; }
        public override int GetHashCode() { HashCalls++; throw Failure; }
    }
    public sealed class EqualityFailure
    {
        internal static readonly Exception Failure = new InvalidOperationException("equality");
        internal static int HashCalls;
        public int Number { get; set; }
        public override int GetHashCode() { HashCalls++; return 0; }
        public override bool Equals(object? obj) => throw Failure;
    }
    private sealed class CountingIntConverter : XmlConverter<int>
    {
        internal int Reads;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class SetConverter : XmlConverter<HashSet<int>>
    {
        internal int Reads, Writes;
        public override HashSet<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return [99]; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, HashSet<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

public sealed class SetMemberModel { public HashSet<int>? Items { get; set; } = [42]; }
public sealed class SetLeaf { public int Number { get; set; } }
[XmlRoot("sets")]
public sealed class SetParityModel
{
    [XmlElement("Values", Namespace = "urn:values")] public ISet<SetLeaf> Values { get; set; } = new HashSet<SetLeaf>();
    public HashSet<List<int>> Nested { get; set; } = [];
}
[XmlSerializable(typeof(SetParityModel))]
public partial class SetParityContext : XmlSerializerContext { }
