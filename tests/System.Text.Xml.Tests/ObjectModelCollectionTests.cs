using System.Collections.ObjectModel;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ObjectModelCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Literal = "<CollectionEnvelope><Values><Item>1</Item><Item>2</Item><Item>1</Item></Values></CollectionEnvelope>";

    [Fact]
    public void Exact_collections_keep_literal_wire_presence_and_fresh_backing_across_metadata_routes()
    {
        const string xml = "<CollectionEnvelope xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'><Values><Item>1</Item><Item>2</Item><Item>1</Item></Values><Names><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></Names><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></CollectionEnvelope>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(CollectionEnvelope))!;
        var manual = new XmlTypeInfo(typeof(CollectionEnvelope), "CollectionEnvelope", static () => new CollectionEnvelope(), reflection.Properties);
        XmlSerializerContext[] contexts = [CollectionEnvelopeContext.Default, CollectionEnvelopeMetadataContext.Default];
        var infos = new[] { reflection, manual }.Concat(contexts.Select(c => c.GetTypeInfo(typeof(CollectionEnvelope))!));
        foreach (var info in infos)
        {
            var copy = Assert.IsType<CollectionEnvelope>(Serializer.Deserialize(xml, new XmlSerializerOptions(), info));
            Check(copy);
            string wire = Serializer.Serialize(copy, new XmlSerializerOptions(), info);
            Expanded(XElement.Parse(xml), XElement.Parse(wire));
            Check(copy); // Writing enumerates without draining the supplied collections.
            var again = Assert.IsType<CollectionEnvelope>(Serializer.Deserialize(xml, new XmlSerializerOptions(), info));
            Assert.NotSame(copy.Values, again.Values); Assert.NotSame(copy.Names, again.Names);
            Assert.NotSame(copy.Leaves, again.Leaves); Assert.NotSame(copy.Nested, again.Nested);
            Assert.NotSame(copy.Nested[0], again.Nested[0]);
            Assert.Equal(new[] { 1, 2, 1 }, Assert.IsType<Collection<int>>(Assert.IsType<CollectionEnvelope>(Serializer.Deserialize(Literal, new XmlSerializerOptions(), info)).Values));
            Assert.Equal(new[] { 42 }, Assert.IsType<CollectionEnvelope>(Serializer.Deserialize("<CollectionEnvelope/>", new XmlSerializerOptions(), info)).Values!);
            Assert.Null(Assert.IsType<CollectionEnvelope>(Serializer.Deserialize($"<CollectionEnvelope><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></CollectionEnvelope>", new XmlSerializerOptions(), info)).Values);
            var empty = Assert.IsType<Collection<int>>(Assert.IsType<CollectionEnvelope>(Serializer.Deserialize("<CollectionEnvelope><Values/></CollectionEnvelope>", new XmlSerializerOptions(), info)).Values);
            Assert.Empty(empty); Assert.NotSame(copy.Values, empty); empty.Add(9);
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize($"<CollectionEnvelope><Values><Item xmlns:xsi='{Xsi}' xsi:nil='true'/></Values></CollectionEnvelope>", new XmlSerializerOptions(), info));
        }
        foreach (var context in contexts)
        {
            Assert.NotNull(context.GetTypeInfo(typeof(CollectionLeaf)));
            Check(Serializer.Deserialize<CollectionEnvelope>(xml, context)!);
            Check(Serializer.Deserialize<CollectionEnvelope>(xml.AsSpan(), context)!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            var copy = Serializer.Deserialize<CollectionEnvelope>(input, context)!;
            Check(copy); Assert.True(input.CanRead);
            Expanded(XElement.Parse(xml), XElement.Parse(Serializer.Serialize(copy, context)));
        }
        Assert.Equal(new int?[] { null, 1, null }, Serializer.Deserialize<Collection<int?>>($"<Collection xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/></Collection>")!);
        var existing = new GetterOnly();
        var getterReflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var getterInfo = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, getterReflection.Properties);
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), getterInfo));
        Assert.Equal(new[] { 42 }, existing.Values);
        Assert.Equal("42", XElement.Parse(Serializer.Serialize(existing, new XmlSerializerOptions(), getterInfo)).Element("Values")!.Element("Item")!.Value);
        var backing = Array.AsReadOnly(new[] { 1, 2, 1 });
        var readOnly = new Collection<int>(backing);
        Assert.True(((ICollection<int>)readOnly).IsReadOnly);
        var host = new CollectionEnvelope { Values = readOnly };
        var mutable = Serializer.Deserialize<CollectionEnvelope>(Serializer.Serialize(host, CollectionEnvelopeContext.Default), CollectionEnvelopeContext.Default)!;
        var values = Assert.IsType<Collection<int>>(mutable.Values);
        Assert.NotSame(readOnly, values); Assert.False(((ICollection<int>)values).IsReadOnly);
        values.Add(9); Assert.Equal(new[] { 1, 2, 1, 9 }, values); Assert.Equal(new[] { 1, 2, 1 }, backing);

        static void Check(CollectionEnvelope copy)
        {
            Assert.Equal(new[] { 1, 2, 1 }, Assert.IsType<Collection<int>>(copy.Values));
            Assert.Equal(new string?[] { null, "", null, "a<&" }, Assert.IsType<Collection<string?>>(copy.Names), StringComparer.Ordinal);
            Assert.Equal(17, Assert.Single(Assert.IsType<Collection<CollectionLeaf>>(copy.Leaves)).N);
            Assert.Equal(new[] { 3, 4 }, Assert.IsType<Collection<int>>(Assert.Single(Assert.IsType<Collection<Collection<int>>>(copy.Nested))));
        }
    }

    [Fact]
    public void Generated_members_retain_converter_failure_mutation_and_shared_reader_semantics()
    {
        foreach (bool metadata in new[] { false, true })
        {
            var whole = new CollectionConverter();
            var options = new XmlSerializerOptions(); options.Converters.Add(whole);
            XmlSerializerContext context = metadata ? new CollectionEnvelopeMetadataContext(options) : new CollectionEnvelopeContext(options);
            Assert.Equal(new[] { 99 }, Serializer.Deserialize<CollectionEnvelope>("<CollectionEnvelope><Values>opaque</Values></CollectionEnvelope>", context)!.Values!);
            Assert.Contains("<Values>opaque</Values>", Serializer.Serialize(new CollectionEnvelope(), context));
            Assert.Null(Serializer.Deserialize<CollectionEnvelope>($"<CollectionEnvelope><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></CollectionEnvelope>", context)!.Values);
            Serializer.Serialize(new CollectionEnvelope { Values = null }, context);
            Assert.Equal(1, whole.Reads); Assert.Equal(1, whole.Writes);
            var ints = new CountingIntConverter();
            var itemOptions = new XmlSerializerOptions(); itemOptions.Converters.Add(ints);
            context = metadata ? new CollectionEnvelopeMetadataContext(itemOptions) : new CollectionEnvelopeContext(itemOptions);
            var copy = Serializer.Deserialize<CollectionEnvelope>(Literal, context)!;
            Assert.Equal(new[] { 1, 2, 1 }, copy.Values!); Assert.Equal(3, ints.Reads);
            Serializer.Serialize(copy, context); Assert.Equal(3, ints.Writes);
            Assert.IsType<FormatException>(Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<CollectionEnvelope>("<CollectionEnvelope><Values><Item>1</Item><Item>bad</Item></Values></CollectionEnvelope>", context)).InnerException);
            Assert.Equal(5, ints.Reads);
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<CollectionEnvelope>(Literal + "<extra/>", context));
            Assert.Equal(8, ints.Reads);
        }
        var counting = new CountingIntConverter();
        var derivedOptions = new XmlSerializerOptions(); derivedOptions.Converters.Add(counting);
        Assert.Same(ThrowingCollection.Failure, Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<ThrowingCollection>("<ThrowingCollection><Item>1</Item><Item>2</Item><Item>3</Item></ThrowingCollection>", derivedOptions)));
        Assert.Equal(2, counting.Reads);
        Assert.Equal("<ThrowingCollection><Item>7</Item></ThrowingCollection>", Serializer.Serialize(new ThrowingCollection { 7 }));
        Assert.Equal(new[] { 1, 2, 1 }, Serializer.Deserialize<CollectionEnvelope>(Literal, new XmlSerializerOptions { MaxCharactersInDocument = Literal.Length })!.Values!);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<CollectionEnvelope>(Literal, new XmlSerializerOptions { MaxCharactersInDocument = Literal.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<CollectionEnvelope>(Literal, new XmlSerializerOptions { MaxDepth = 2 }));
        const string unknown = "<CollectionEnvelope><Values><x:Item xmlns:x='urn:x'>1</x:Item></Values></CollectionEnvelope>";
        Assert.Empty(Serializer.Deserialize<CollectionEnvelope>(unknown, CollectionEnvelopeContext.Default)!.Values!);
        var strict = new CollectionEnvelopeContext(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<CollectionEnvelope>(unknown, strict));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<CollectionEnvelope>("<!DOCTYPE CollectionEnvelope [<!ENTITY x '1'>]><CollectionEnvelope><Values><Item>&x;</Item></Values></CollectionEnvelope>", CollectionEnvelopeContext.Default));
        var shared = new CollectionEnvelopeContext(new XmlSerializerOptions());
        var results = new CollectionEnvelope[16];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<CollectionEnvelope>(Literal, shared)!);
        Assert.True(shared.Options.IsReadOnly);
        Assert.Equal(results.Length, results.Select(r => r.Values).Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.All(results, r => Assert.Equal(new[] { 1, 2, 1 }, r.Values!));
    }

    private static void Expanded(XElement expected, XElement actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal),
            actual.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal));
        Assert.Equal(expected.Elements().Count(), actual.Elements().Count());
        if (!expected.HasElements) Assert.Equal(expected.Value, actual.Value);
        foreach (var pair in expected.Elements().Zip(actual.Elements())) Expanded(pair.First, pair.Second);
    }

    public sealed class GetterOnly { public Collection<int> Values { get; } = [42]; }
    public sealed class ThrowingCollection : Collection<int>
    {
        internal static readonly InvalidOperationException Failure = new("second insertion");
        public ThrowingCollection() { }
        protected override void InsertItem(int index, int item)
        {
            if (Count == 1) throw Failure;
            base.InsertItem(index, item);
        }
    }
    private sealed class CountingIntConverter : XmlConverter<int>
    {
        internal int Reads, Writes;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; writer.WriteValue(value); }
    }
    private sealed class CollectionConverter : XmlConverter<Collection<int>>
    {
        internal int Reads, Writes;
        public override Collection<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return [99]; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Collection<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

public sealed class CollectionLeaf { public int N { get; set; } }
public sealed class CollectionEnvelope
{
    public Collection<int>? Values { get; set; } = [42];
    public Collection<string?> Names { get; set; } = [];
    [XmlElement("Leaves", Namespace = "urn:leaves")] public Collection<CollectionLeaf> Leaves { get; set; } = [];
    public Collection<Collection<int>> Nested { get; set; } = [];
}
[XmlSerializable(typeof(CollectionEnvelope))]
public partial class CollectionEnvelopeContext : XmlSerializerContext { }
[XmlSerializable(typeof(CollectionEnvelope), GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class CollectionEnvelopeMetadataContext : XmlSerializerContext { }
