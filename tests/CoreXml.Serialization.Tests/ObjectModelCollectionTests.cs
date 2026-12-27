using System.Collections.ObjectModel;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ObjectModelCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Literal = "<CollectionEnvelope><Values><Item>1</Item><Item>2</Item><Item>1</Item></Values></CollectionEnvelope>";

    [Test]
    public void Exact_collections_keep_literal_wire_presence_and_fresh_backing_across_metadata_routes()
    {
        const string xml = "<CollectionEnvelope xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'><Values><Item>1</Item><Item>2</Item><Item>1</Item></Values><Names><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></Names><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></CollectionEnvelope>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(CollectionEnvelope))!;
        var manual = new XmlTypeInfo(typeof(CollectionEnvelope), "CollectionEnvelope", static () => new CollectionEnvelope(), reflection.Properties);
        XmlSerializerContext[] contexts = [CollectionEnvelopeContext.Default, CollectionEnvelopeMetadataContext.Default];
        var infos = new[] { reflection, manual }.Concat(contexts.Select(c => c.GetTypeInfo(typeof(CollectionEnvelope))!));
        foreach (var info in infos)
        {
            var copy = Serializer.Deserialize(xml, new XmlSerializerOptions(), info).ShouldBeOfType<CollectionEnvelope>();
            Check(copy);
            string wire = Serializer.Serialize(copy, new XmlSerializerOptions(), info);
            Expanded(XElement.Parse(xml), XElement.Parse(wire));
            Check(copy); // Writing enumerates without draining the supplied collections.
            var again = Serializer.Deserialize(xml, new XmlSerializerOptions(), info).ShouldBeOfType<CollectionEnvelope>();
            again.Values.ShouldNotBeSameAs(copy.Values); again.Names.ShouldNotBeSameAs(copy.Names);
            again.Leaves.ShouldNotBeSameAs(copy.Leaves); again.Nested.ShouldNotBeSameAs(copy.Nested);
            again.Nested[0].ShouldNotBeSameAs(copy.Nested[0]);
            Serializer.Deserialize(Literal, new XmlSerializerOptions(), info).ShouldBeOfType<CollectionEnvelope>().Values.ShouldBeOfType<Collection<int>>().ShouldBe(new[] { 1, 2, 1 });
            (Serializer.Deserialize("<CollectionEnvelope/>", new XmlSerializerOptions(), info).ShouldBeOfType<CollectionEnvelope>().Values!).ShouldBe(new[] { 42 });
            Serializer.Deserialize($"<CollectionEnvelope><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></CollectionEnvelope>", new XmlSerializerOptions(), info).ShouldBeOfType<CollectionEnvelope>().Values.ShouldBeNull();
            var empty = Serializer.Deserialize("<CollectionEnvelope><Values/></CollectionEnvelope>", new XmlSerializerOptions(), info).ShouldBeOfType<CollectionEnvelope>().Values.ShouldBeOfType<Collection<int>>();
            empty.ShouldBeEmpty(); empty.ShouldNotBeSameAs(copy.Values); empty.Add(9);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize($"<CollectionEnvelope><Values><Item xmlns:xsi='{Xsi}' xsi:nil='true'/></Values></CollectionEnvelope>", new XmlSerializerOptions(), info));
        }
        foreach (var context in contexts)
        {
            context.GetTypeInfo(typeof(CollectionLeaf)).ShouldNotBeNull();
            Check(Serializer.Deserialize<CollectionEnvelope>(xml, context)!);
            Check(Serializer.Deserialize<CollectionEnvelope>(xml.AsSpan(), context)!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            var copy = Serializer.Deserialize<CollectionEnvelope>(input, context)!;
            Check(copy); input.CanRead.ShouldBeTrue();
            Expanded(XElement.Parse(xml), XElement.Parse(Serializer.Serialize(copy, context)));
        }
        (Serializer.Deserialize<Collection<int?>>($"<Collection xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/></Collection>")!).ShouldBe(new int?[] { null, 1, null });
        var existing = new GetterOnly();
        var getterReflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var getterInfo = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, getterReflection.Properties);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), getterInfo));
        existing.Values.ShouldBe(new[] { 42 });
        XElement.Parse(Serializer.Serialize(existing, new XmlSerializerOptions(), getterInfo)).Element("Values")!.Element("Item")!.Value.ShouldBe("42");
        var backing = Array.AsReadOnly(new[] { 1, 2, 1 });
        var readOnly = new Collection<int>(backing);
        ((ICollection<int>)readOnly).IsReadOnly.ShouldBeTrue();
        var host = new CollectionEnvelope { Values = readOnly };
        var mutable = Serializer.Deserialize<CollectionEnvelope>(Serializer.Serialize(host, CollectionEnvelopeContext.Default), CollectionEnvelopeContext.Default)!;
        var values = mutable.Values.ShouldBeOfType<Collection<int>>();
        values.ShouldNotBeSameAs(readOnly); ((ICollection<int>)values).IsReadOnly.ShouldBeFalse();
        values.Add(9); values.ShouldBe(new[] { 1, 2, 1, 9 }); backing.ShouldBe(new[] { 1, 2, 1 });

        static void Check(CollectionEnvelope copy)
        {
            copy.Values.ShouldBeOfType<Collection<int>>().ShouldBe(new[] { 1, 2, 1 });
            NUnit.Framework.Assert.That(copy.Names.ShouldBeOfType<Collection<string?>>(), Is.EqualTo(new string?[] { null, "", null, "a<&" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
            copy.Leaves.ShouldBeOfType<Collection<CollectionLeaf>>().ShouldHaveSingleItem().N.ShouldBe(17);
            copy.Nested.ShouldBeOfType<Collection<Collection<int>>>().ShouldHaveSingleItem().ShouldBeOfType<Collection<int>>().ShouldBe(new[] { 3, 4 });
        }
    }

    [Test]
    public void Generated_members_retain_converter_failure_mutation_and_shared_reader_semantics()
    {
        foreach (bool metadata in new[] { false, true })
        {
            var whole = new CollectionConverter();
            var options = new XmlSerializerOptions(); options.Converters.Add(whole);
            XmlSerializerContext context = metadata ? new CollectionEnvelopeMetadataContext(options) : new CollectionEnvelopeContext(options);
            (Serializer.Deserialize<CollectionEnvelope>("<CollectionEnvelope><Values>opaque</Values></CollectionEnvelope>", context)!.Values!).ShouldBe(new[] { 99 });
            Serializer.Serialize(new CollectionEnvelope(), context).ShouldContain("<Values>opaque</Values>",Shouldly.Case.Sensitive);
            Serializer.Deserialize<CollectionEnvelope>($"<CollectionEnvelope><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></CollectionEnvelope>", context)!.Values.ShouldBeNull();
            Serializer.Serialize(new CollectionEnvelope { Values = null }, context);
            whole.Reads.ShouldBe(1); whole.Writes.ShouldBe(1);
            var ints = new CountingIntConverter();
            var itemOptions = new XmlSerializerOptions(); itemOptions.Converters.Add(ints);
            context = metadata ? new CollectionEnvelopeMetadataContext(itemOptions) : new CollectionEnvelopeContext(itemOptions);
            var copy = Serializer.Deserialize<CollectionEnvelope>(Literal, context)!;
            (copy.Values!).ShouldBe(new[] { 1, 2, 1 }); ints.Reads.ShouldBe(3);
            Serializer.Serialize(copy, context); ints.Writes.ShouldBe(3);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<CollectionEnvelope>("<CollectionEnvelope><Values><Item>1</Item><Item>bad</Item></Values></CollectionEnvelope>", context)).InnerException.ShouldBeOfType<FormatException>();
            ints.Reads.ShouldBe(5);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<CollectionEnvelope>(Literal + "<extra/>", context));
            ints.Reads.ShouldBe(8);
        }
        var counting = new CountingIntConverter();
        var derivedOptions = new XmlSerializerOptions(); derivedOptions.Converters.Add(counting);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<ThrowingCollection>("<ThrowingCollection><Item>1</Item><Item>2</Item><Item>3</Item></ThrowingCollection>", derivedOptions)).ShouldBeSameAs(ThrowingCollection.Failure);
        counting.Reads.ShouldBe(2);
        Serializer.Serialize(new ThrowingCollection { 7 }).ShouldBe("<ThrowingCollection><Item>7</Item></ThrowingCollection>");
        (Serializer.Deserialize<CollectionEnvelope>(Literal, new XmlSerializerOptions { MaxCharactersInDocument = Literal.Length })!.Values!).ShouldBe(new[] { 1, 2, 1 });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<CollectionEnvelope>(Literal, new XmlSerializerOptions { MaxCharactersInDocument = Literal.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<CollectionEnvelope>(Literal, new XmlSerializerOptions { MaxDepth = 2 }));
        const string unknown = "<CollectionEnvelope><Values><x:Item xmlns:x='urn:x'>1</x:Item></Values></CollectionEnvelope>";
        (Serializer.Deserialize<CollectionEnvelope>(unknown, CollectionEnvelopeContext.Default)!.Values!).ShouldBeEmpty();
        var strict = new CollectionEnvelopeContext(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<CollectionEnvelope>(unknown, strict));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<CollectionEnvelope>("<!DOCTYPE CollectionEnvelope [<!ENTITY x '1'>]><CollectionEnvelope><Values><Item>&x;</Item></Values></CollectionEnvelope>", CollectionEnvelopeContext.Default));
        var shared = new CollectionEnvelopeContext(new XmlSerializerOptions());
        var results = new CollectionEnvelope[16];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<CollectionEnvelope>(Literal, shared)!);
        shared.Options.IsReadOnly.ShouldBeTrue();
        results.Select(r => r.Values).Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
        results.ShouldAllMatch(r => (r.Values!).ShouldBe(new[] { 1, 2, 1 }));
    }

    private static void Expanded(XElement expected, XElement actual)
    {
        actual.Name.ShouldBe(expected.Name);
        actual.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).ShouldBe(expected.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal));
        actual.Elements().Count().ShouldBe(expected.Elements().Count());
        if (!expected.HasElements) actual.Value.ShouldBe(expected.Value);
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
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; writer.WriteValue(value); }
    }
    private sealed class CollectionConverter : XmlConverter<Collection<int>>
    {
        internal int Reads, Writes;
        public override Collection<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return [99]; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Collection<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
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
