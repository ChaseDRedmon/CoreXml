using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class ObservableCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Literal = "<ObservableEnvelope><Values><Item>3</Item><Item>4</Item><Item>3</Item></Values></ObservableEnvelope>";

    [Test]
    public void Exact_collections_keep_literal_wire_presence_and_fresh_backing_across_metadata_routes()
    {
        const string xml = "<ObservableEnvelope xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'><Values><Item>3</Item><Item>4</Item><Item>3</Item></Values><Nullable><Item xsi:nil='true'/><Item>4</Item><Item xsi:nil='true'/></Nullable><Names><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></Names><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></ObservableEnvelope>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ObservableEnvelope))!;
        var manual = new XmlTypeInfo(typeof(ObservableEnvelope), "ObservableEnvelope", static () => new ObservableEnvelope(), reflection.Properties);
        XmlSerializerContext[] contexts = [ObservableEnvelopeContext.Default, ObservableEnvelopeMetadataContext.Default];
        var infos = new[] { reflection, manual }.Concat(contexts.Select(c => c.GetTypeInfo(typeof(ObservableEnvelope))!));
        foreach (var info in infos)
        {
            var copy = Serializer.Deserialize(xml, new XmlSerializerOptions(), info).ShouldBeOfType<ObservableEnvelope>();
            Check(copy);
            string wire = Serializer.Serialize(copy, new XmlSerializerOptions(), info);
            Expanded(XElement.Parse(xml), XElement.Parse(wire));
            Check(copy); // Writing does not mutate the supplied collections.
            var notifications = new List<string>();
            ((INotifyPropertyChanged)copy.Values!).PropertyChanged += (_, e) => notifications.Add(e.PropertyName!);
            copy.Values.CollectionChanged += (_, e) =>
            {
                e.Action.ShouldBe(NotifyCollectionChangedAction.Add);
                e.NewStartingIndex.ShouldBe(3); e.OldStartingIndex.ShouldBe(-1);
                e.NewItems!.Cast<object>().ShouldHaveSingleItem().ShouldBeOfType<int>().ShouldBe(9);
                e.OldItems.ShouldBeNull(); notifications.Add("Add");
            };
            copy.Values.Add(9);
            notifications.ToArray().ShouldBe(new[] { "Count", "Item[]", "Add" });
            copy.Values.ToArray().ShouldBe(new[] { 3, 4, 3, 9 });
            var again = Serializer.Deserialize(xml, new XmlSerializerOptions(), info).ShouldBeOfType<ObservableEnvelope>();
            again.Values.ShouldNotBeSameAs(copy.Values); again.Names.ShouldNotBeSameAs(copy.Names);
            again.Leaves.ShouldNotBeSameAs(copy.Leaves); again.Nested.ShouldNotBeSameAs(copy.Nested);
            again.Nested[0].ShouldNotBeSameAs(copy.Nested[0]);
            Serializer.Deserialize(Literal, new XmlSerializerOptions(), info).ShouldBeOfType<ObservableEnvelope>().Values.ShouldBeOfType<ObservableCollection<int>>().ToArray().ShouldBe(new[] { 3, 4, 3 });
            Serializer.Deserialize("<ObservableEnvelope/>", new XmlSerializerOptions(), info).ShouldBeOfType<ObservableEnvelope>().Values!.ToArray().ShouldBe(new[] { 42 });
            Serializer.Deserialize($"<ObservableEnvelope><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></ObservableEnvelope>", new XmlSerializerOptions(), info).ShouldBeOfType<ObservableEnvelope>().Values.ShouldBeNull();
            var empty = Serializer.Deserialize("<ObservableEnvelope><Values/></ObservableEnvelope>", new XmlSerializerOptions(), info).ShouldBeOfType<ObservableEnvelope>().Values.ShouldBeOfType<ObservableCollection<int>>();
            empty.ShouldBeEmpty(); empty.ShouldNotBeSameAs(copy.Values); empty.Add(9);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize($"<ObservableEnvelope><Values><Item xmlns:xsi='{Xsi}' xsi:nil='true'/></Values></ObservableEnvelope>", new XmlSerializerOptions(), info));
        }
        foreach (var context in contexts)
        {
            context.GetTypeInfo(typeof(ObservableLeaf)).ShouldNotBeNull();
            Check(Serializer.Deserialize<ObservableEnvelope>(xml, context)!);
            Check(Serializer.Deserialize<ObservableEnvelope>(xml.AsSpan(), context)!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            var copy = Serializer.Deserialize<ObservableEnvelope>(input, context)!;
            Check(copy); input.CanRead.ShouldBeTrue();
            Expanded(XElement.Parse(xml), XElement.Parse(Serializer.Serialize(copy, context)));
        }
        Serializer.Deserialize<ObservableCollection<int?>>($"<ObservableCollection xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/></ObservableCollection>")!.ToArray().ShouldBe(new int?[] { null, 1, null });
        var existing = new GetterOnly();
        var getterReflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var getterInfo = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, getterReflection.Properties);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), getterInfo));
        existing.Values.ToArray().ShouldBe(new[] { 42 });
        XElement.Parse(Serializer.Serialize(existing, new XmlSerializerOptions(), getterInfo)).Element("Values")!.Element("Item")!.Value.ShouldBe("42");
        var backing = Array.AsReadOnly(new[] { 3, 4, 3 });
        var fromReadOnly = new ObservableCollection<int>(backing);
        ((ICollection<int>)backing).IsReadOnly.ShouldBeTrue();
        ((ICollection<int>)fromReadOnly).IsReadOnly.ShouldBeFalse();
        var host = new ObservableEnvelope { Values = fromReadOnly };
        var mutable = Serializer.Deserialize<ObservableEnvelope>(Serializer.Serialize(host, ObservableEnvelopeContext.Default), ObservableEnvelopeContext.Default)!;
        var values = mutable.Values.ShouldBeOfType<ObservableCollection<int>>();
        values.ShouldNotBeSameAs(fromReadOnly); ((ICollection<int>)values).IsReadOnly.ShouldBeFalse();
        values.Add(9); values.ToArray().ShouldBe(new[] { 3, 4, 3, 9 }); backing.ToArray().ShouldBe(new[] { 3, 4, 3 });

        static void Check(ObservableEnvelope copy)
        {
            copy.Values.ShouldBeOfType<ObservableCollection<int>>().ToArray().ShouldBe(new[] { 3, 4, 3 });
            copy.Nullable.ShouldBeOfType<ObservableCollection<int?>>().ToArray().ShouldBe(new int?[] { null, 4, null });
            copy.Names.ShouldBeOfType<ObservableCollection<string?>>().ToArray().ShouldBe(new string?[] { null, "", null, "a<&" });
            copy.Leaves.ShouldBeOfType<ObservableCollection<ObservableLeaf>>().ShouldHaveSingleItem().N.ShouldBe(17);
            copy.Nested.ShouldBeOfType<ObservableCollection<ObservableCollection<int>>>().ShouldHaveSingleItem().ShouldBeOfType<ObservableCollection<int>>().ToArray().ShouldBe(new[] { 3, 4 });
        }
    }

    [Test]
    public void Generated_members_retain_converter_failure_mutation_and_shared_reader_semantics()
    {
        foreach (bool metadata in new[] { false, true })
        {
            var whole = new CollectionConverter();
            var options = new XmlSerializerOptions(); options.Converters.Add(whole);
            XmlSerializerContext context = metadata ? new ObservableEnvelopeMetadataContext(options) : new ObservableEnvelopeContext(options);
            Serializer.Deserialize<ObservableEnvelope>("<ObservableEnvelope><Values>opaque</Values></ObservableEnvelope>", context)!.Values!.ToArray().ShouldBe(new[] { 99 });
            Serializer.Serialize(new ObservableEnvelope(), context).ShouldContain("<Values>opaque</Values>",Shouldly.Case.Sensitive);
            Serializer.Deserialize<ObservableEnvelope>($"<ObservableEnvelope><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></ObservableEnvelope>", context)!.Values.ShouldBeNull();
            Serializer.Serialize(new ObservableEnvelope { Values = null }, context);
            whole.Reads.ShouldBe(1); whole.Writes.ShouldBe(1);
            var ints = new CountingIntConverter();
            var itemOptions = new XmlSerializerOptions(); itemOptions.Converters.Add(ints);
            context = metadata ? new ObservableEnvelopeMetadataContext(itemOptions) : new ObservableEnvelopeContext(itemOptions);
            var copy = Serializer.Deserialize<ObservableEnvelope>(Literal, context)!;
            copy.Values!.ToArray().ShouldBe(new[] { 3, 4, 3 }); ints.Reads.ShouldBe(3);
            Serializer.Serialize(copy, context); ints.Writes.ShouldBe(3);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ObservableEnvelope>("<ObservableEnvelope><Values><Item>1</Item><Item>bad</Item></Values></ObservableEnvelope>", context)).InnerException.ShouldBeOfType<FormatException>();
            ints.Reads.ShouldBe(5);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ObservableEnvelope>(Literal + "<extra/>", context));
            ints.Reads.ShouldBe(8);
        }
        const string tracedXml = "<TraceObservable><Item>3</Item><Item>4</Item><Item>3</Item></TraceObservable>";
        foreach (bool eventFailure in new[] { false, true })
        {
            var converter = new TraceIntConverter { ThrowOnFour = !eventFailure };
            var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            TraceObservable.ThrowOnSecond = eventFailure;
            try
            {
                var error = TestRecord.Exception(() => Serializer.Deserialize<TraceObservable>(tracedXml, options));
                error.ShouldBeSameAs(eventFailure ? TraceObservable.Failure : converter.Failure);
                var partial = TraceObservable.Last.ShouldBeOfType<TraceObservable>();
                partial.ToArray().ShouldBe(eventFailure ? new[] { 3, 4 } : new[] { 3 });
                partial.Trace.ToArray().ShouldBe(eventFailure
                    ? new[] { "convert:3", "insert:0:3", "Count", "Item[]", "Add:0:3", "convert:4", "insert:1:4", "Count", "Item[]", "Add:1:4" }
                    : new[] { "convert:3", "insert:0:3", "Count", "Item[]", "Add:0:3", "convert:4" });
            }
            finally { TraceObservable.ThrowOnSecond = false; }
        }
        var successOptions = new XmlSerializerOptions(); successOptions.Converters.Add(new TraceIntConverter());
        var success = Serializer.Deserialize<TraceObservable>(tracedXml, successOptions)!;
        TraceObservable.Last.ShouldBeSameAs(success); success.ToArray().ShouldBe(new[] { 3, 4, 3 });
        success.Trace.ToArray().ShouldBe(new[] { "convert:3", "insert:0:3", "Count", "Item[]", "Add:0:3", "convert:4", "insert:1:4", "Count", "Item[]", "Add:1:4", "convert:3", "insert:2:3", "Count", "Item[]", "Add:2:3" });
        Serializer.Deserialize<CustomList>("<CustomList><Item>3</Item><Item>4</Item><Item>3</Item></CustomList>")!.ToArray().ShouldBe(new[] { 3, 4, 3 });
        Serializer.Deserialize<ObservableEnvelope>(Literal, new XmlSerializerOptions { MaxCharactersInDocument = Literal.Length })!.Values!.ToArray().ShouldBe(new[] { 3, 4, 3 });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ObservableEnvelope>(Literal, new XmlSerializerOptions { MaxCharactersInDocument = Literal.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ObservableEnvelope>(Literal, new XmlSerializerOptions { MaxDepth = 2 }));
        const string unknown = "<ObservableEnvelope><Values><x:Item xmlns:x='urn:x'>1</x:Item></Values></ObservableEnvelope>";
        (Serializer.Deserialize<ObservableEnvelope>(unknown, ObservableEnvelopeContext.Default)!.Values!).ShouldBeEmpty();
        var strict = new ObservableEnvelopeContext(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ObservableEnvelope>(unknown, strict));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ObservableEnvelope>("<!DOCTYPE ObservableEnvelope [<!ENTITY x '1'>]><ObservableEnvelope><Values><Item>&x;</Item></Values></ObservableEnvelope>", ObservableEnvelopeContext.Default));
        var shared = new ObservableEnvelopeContext(new XmlSerializerOptions());
        var results = new ObservableEnvelope[16];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<ObservableEnvelope>(Literal, shared)!);
        shared.Options.IsReadOnly.ShouldBeTrue();
        results.Select(r => r.Values).Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
        results.ShouldAllMatch(r => r.Values!.ToArray().ShouldBe(new[] { 3, 4, 3 }));
    }

    private static void Expanded(XElement expected, XElement actual)
    {
        actual.Name.ShouldBe(expected.Name);
        actual.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).ShouldBe(expected.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal));
        actual.Elements().Count().ShouldBe(expected.Elements().Count());
        if (!expected.HasElements) actual.Value.ShouldBe(expected.Value);
        foreach (var pair in expected.Elements().Zip(actual.Elements())) Expanded(pair.First, pair.Second);
    }

    public sealed class GetterOnly { public ObservableCollection<int> Values { get; } = [42]; }
    public sealed class CustomList : List<int> { }
    public sealed class TraceObservable : ObservableCollection<int>
    {
        internal static TraceObservable? Last;
        internal static bool ThrowOnSecond;
        internal static readonly InvalidOperationException Failure = new("second notification");
        internal readonly List<string> Trace = [];
        public TraceObservable()
        {
            Last = this;
            ((INotifyPropertyChanged)this).PropertyChanged += (_, e) => Trace.Add(e.PropertyName!);
            CollectionChanged += (_, e) =>
            {
                e.Action.ShouldBe(NotifyCollectionChangedAction.Add);
                Trace.Add($"Add:{e.NewStartingIndex}:{e.NewItems!.Cast<object>().ShouldHaveSingleItem().ShouldBeOfType<int>()}");
                if (ThrowOnSecond && Count == 2) throw Failure;
            };
        }
        protected override void InsertItem(int index, int item)
        {
            Trace.Add($"insert:{index}:{item}");
            base.InsertItem(index, item);
        }
    }
    private sealed class TraceIntConverter : XmlConverter<int>
    {
        internal bool ThrowOnFour;
        internal readonly InvalidOperationException Failure = new("conversion");
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            int value = reader.ReadElementContentAsInt();
            TraceObservable.Last!.Trace.Add($"convert:{value}");
            if (ThrowOnFour && value == 4) throw Failure;
            return value;
        }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class CountingIntConverter : XmlConverter<int>
    {
        internal int Reads, Writes;
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; writer.WriteValue(value); }
    }
    private sealed class CollectionConverter : XmlConverter<ObservableCollection<int>>
    {
        internal int Reads, Writes;
        public override ObservableCollection<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return [99]; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ObservableCollection<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

public sealed class ObservableLeaf { public int N { get; set; } }
public sealed class ObservableEnvelope
{
    public ObservableCollection<int>? Values { get; set; } = [42];
    public ObservableCollection<int?> Nullable { get; set; } = [];
    public ObservableCollection<string?> Names { get; set; } = [];
    [XmlElement("Leaves", Namespace = "urn:leaves")] public ObservableCollection<ObservableLeaf> Leaves { get; set; } = [];
    public ObservableCollection<ObservableCollection<int>> Nested { get; set; } = [];
}
[XmlSerializable(typeof(ObservableEnvelope))]
public partial class ObservableEnvelopeContext : XmlSerializerContext { }
[XmlSerializable(typeof(ObservableEnvelope), GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class ObservableEnvelopeMetadataContext : XmlSerializerContext { }
