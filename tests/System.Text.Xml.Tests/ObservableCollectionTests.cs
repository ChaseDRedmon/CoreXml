using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ObservableCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Literal = "<ObservableEnvelope><Values><Item>3</Item><Item>4</Item><Item>3</Item></Values></ObservableEnvelope>";

    [Fact]
    public void Exact_collections_keep_literal_wire_presence_and_fresh_backing_across_metadata_routes()
    {
        const string xml = "<ObservableEnvelope xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'><Values><Item>3</Item><Item>4</Item><Item>3</Item></Values><Nullable><Item xsi:nil='true'/><Item>4</Item><Item xsi:nil='true'/></Nullable><Names><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/><Item>a&lt;&amp;</Item></Names><Leaves xmlns='urn:leaves'><Item xmlns=''><N>17</N></Item></Leaves><Nested><Item><Item>3</Item><Item>4</Item></Item></Nested></ObservableEnvelope>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ObservableEnvelope))!;
        var manual = new XmlTypeInfo(typeof(ObservableEnvelope), "ObservableEnvelope", static () => new ObservableEnvelope(), reflection.Properties);
        XmlSerializerContext[] contexts = [ObservableEnvelopeContext.Default, ObservableEnvelopeMetadataContext.Default];
        var infos = new[] { reflection, manual }.Concat(contexts.Select(c => c.GetTypeInfo(typeof(ObservableEnvelope))!));
        foreach (var info in infos)
        {
            var copy = Assert.IsType<ObservableEnvelope>(Serializer.Deserialize(xml, new XmlSerializerOptions(), info));
            Check(copy);
            string wire = Serializer.Serialize(copy, new XmlSerializerOptions(), info);
            Expanded(XElement.Parse(xml), XElement.Parse(wire));
            Check(copy); // Writing does not mutate the supplied collections.
            var notifications = new List<string>();
            ((INotifyPropertyChanged)copy.Values!).PropertyChanged += (_, e) => notifications.Add(e.PropertyName!);
            copy.Values.CollectionChanged += (_, e) =>
            {
                Assert.Equal(NotifyCollectionChangedAction.Add, e.Action);
                Assert.Equal(3, e.NewStartingIndex); Assert.Equal(-1, e.OldStartingIndex);
                Assert.Equal(9, Assert.IsType<int>(Assert.Single(e.NewItems!.Cast<object>())));
                Assert.Null(e.OldItems); notifications.Add("Add");
            };
            copy.Values.Add(9);
            Assert.Equal(new[] { "Count", "Item[]", "Add" }, notifications.ToArray());
            Assert.Equal(new[] { 3, 4, 3, 9 }, copy.Values.ToArray());
            var again = Assert.IsType<ObservableEnvelope>(Serializer.Deserialize(xml, new XmlSerializerOptions(), info));
            Assert.NotSame(copy.Values, again.Values); Assert.NotSame(copy.Names, again.Names);
            Assert.NotSame(copy.Leaves, again.Leaves); Assert.NotSame(copy.Nested, again.Nested);
            Assert.NotSame(copy.Nested[0], again.Nested[0]);
            Assert.Equal(new[] { 3, 4, 3 }, Assert.IsType<ObservableCollection<int>>(Assert.IsType<ObservableEnvelope>(Serializer.Deserialize(Literal, new XmlSerializerOptions(), info)).Values).ToArray());
            Assert.Equal(new[] { 42 }, Assert.IsType<ObservableEnvelope>(Serializer.Deserialize("<ObservableEnvelope/>", new XmlSerializerOptions(), info)).Values!.ToArray());
            Assert.Null(Assert.IsType<ObservableEnvelope>(Serializer.Deserialize($"<ObservableEnvelope><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></ObservableEnvelope>", new XmlSerializerOptions(), info)).Values);
            var empty = Assert.IsType<ObservableCollection<int>>(Assert.IsType<ObservableEnvelope>(Serializer.Deserialize("<ObservableEnvelope><Values/></ObservableEnvelope>", new XmlSerializerOptions(), info)).Values);
            Assert.Empty(empty); Assert.NotSame(copy.Values, empty); empty.Add(9);
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize($"<ObservableEnvelope><Values><Item xmlns:xsi='{Xsi}' xsi:nil='true'/></Values></ObservableEnvelope>", new XmlSerializerOptions(), info));
        }
        foreach (var context in contexts)
        {
            Assert.NotNull(context.GetTypeInfo(typeof(ObservableLeaf)));
            Check(Serializer.Deserialize<ObservableEnvelope>(xml, context)!);
            Check(Serializer.Deserialize<ObservableEnvelope>(xml.AsSpan(), context)!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            var copy = Serializer.Deserialize<ObservableEnvelope>(input, context)!;
            Check(copy); Assert.True(input.CanRead);
            Expanded(XElement.Parse(xml), XElement.Parse(Serializer.Serialize(copy, context)));
        }
        Assert.Equal(new int?[] { null, 1, null }, Serializer.Deserialize<ObservableCollection<int?>>($"<ObservableCollection xmlns:xsi='{Xsi}'><Item xsi:nil='true'/><Item>1</Item><Item xsi:nil='true'/></ObservableCollection>")!.ToArray());
        var existing = new GetterOnly();
        var getterReflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var getterInfo = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, getterReflection.Properties);
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), getterInfo));
        Assert.Equal(new[] { 42 }, existing.Values.ToArray());
        Assert.Equal("42", XElement.Parse(Serializer.Serialize(existing, new XmlSerializerOptions(), getterInfo)).Element("Values")!.Element("Item")!.Value);
        var backing = Array.AsReadOnly(new[] { 3, 4, 3 });
        var fromReadOnly = new ObservableCollection<int>(backing);
        Assert.True(((ICollection<int>)backing).IsReadOnly);
        Assert.False(((ICollection<int>)fromReadOnly).IsReadOnly);
        var host = new ObservableEnvelope { Values = fromReadOnly };
        var mutable = Serializer.Deserialize<ObservableEnvelope>(Serializer.Serialize(host, ObservableEnvelopeContext.Default), ObservableEnvelopeContext.Default)!;
        var values = Assert.IsType<ObservableCollection<int>>(mutable.Values);
        Assert.NotSame(fromReadOnly, values); Assert.False(((ICollection<int>)values).IsReadOnly);
        values.Add(9); Assert.Equal(new[] { 3, 4, 3, 9 }, values.ToArray()); Assert.Equal(new[] { 3, 4, 3 }, backing.ToArray());

        static void Check(ObservableEnvelope copy)
        {
            Assert.Equal(new[] { 3, 4, 3 }, Assert.IsType<ObservableCollection<int>>(copy.Values).ToArray());
            Assert.Equal(new int?[] { null, 4, null }, Assert.IsType<ObservableCollection<int?>>(copy.Nullable).ToArray());
            Assert.Equal(new string?[] { null, "", null, "a<&" }, Assert.IsType<ObservableCollection<string?>>(copy.Names).ToArray());
            Assert.Equal(17, Assert.Single(Assert.IsType<ObservableCollection<ObservableLeaf>>(copy.Leaves)).N);
            Assert.Equal(new[] { 3, 4 }, Assert.IsType<ObservableCollection<int>>(Assert.Single(Assert.IsType<ObservableCollection<ObservableCollection<int>>>(copy.Nested))).ToArray());
        }
    }

    [Fact]
    public void Generated_members_retain_converter_failure_mutation_and_shared_reader_semantics()
    {
        foreach (bool metadata in new[] { false, true })
        {
            var whole = new CollectionConverter();
            var options = new XmlSerializerOptions(); options.Converters.Add(whole);
            XmlSerializerContext context = metadata ? new ObservableEnvelopeMetadataContext(options) : new ObservableEnvelopeContext(options);
            Assert.Equal(new[] { 99 }, Serializer.Deserialize<ObservableEnvelope>("<ObservableEnvelope><Values>opaque</Values></ObservableEnvelope>", context)!.Values!.ToArray());
            Assert.Contains("<Values>opaque</Values>", Serializer.Serialize(new ObservableEnvelope(), context));
            Assert.Null(Serializer.Deserialize<ObservableEnvelope>($"<ObservableEnvelope><Values xmlns:xsi='{Xsi}' xsi:nil='true'/></ObservableEnvelope>", context)!.Values);
            Serializer.Serialize(new ObservableEnvelope { Values = null }, context);
            Assert.Equal(1, whole.Reads); Assert.Equal(1, whole.Writes);
            var ints = new CountingIntConverter();
            var itemOptions = new XmlSerializerOptions(); itemOptions.Converters.Add(ints);
            context = metadata ? new ObservableEnvelopeMetadataContext(itemOptions) : new ObservableEnvelopeContext(itemOptions);
            var copy = Serializer.Deserialize<ObservableEnvelope>(Literal, context)!;
            Assert.Equal(new[] { 3, 4, 3 }, copy.Values!.ToArray()); Assert.Equal(3, ints.Reads);
            Serializer.Serialize(copy, context); Assert.Equal(3, ints.Writes);
            Assert.IsType<FormatException>(Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ObservableEnvelope>("<ObservableEnvelope><Values><Item>1</Item><Item>bad</Item></Values></ObservableEnvelope>", context)).InnerException);
            Assert.Equal(5, ints.Reads);
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ObservableEnvelope>(Literal + "<extra/>", context));
            Assert.Equal(8, ints.Reads);
        }
        const string tracedXml = "<TraceObservable><Item>3</Item><Item>4</Item><Item>3</Item></TraceObservable>";
        foreach (bool eventFailure in new[] { false, true })
        {
            var converter = new TraceIntConverter { ThrowOnFour = !eventFailure };
            var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            TraceObservable.ThrowOnSecond = eventFailure;
            try
            {
                var error = Xunit.Record.Exception(() => Serializer.Deserialize<TraceObservable>(tracedXml, options));
                Assert.Same(eventFailure ? TraceObservable.Failure : converter.Failure, error);
                var partial = Assert.IsType<TraceObservable>(TraceObservable.Last);
                Assert.Equal(eventFailure ? new[] { 3, 4 } : new[] { 3 }, partial.ToArray());
                Assert.Equal(eventFailure
                    ? new[] { "convert:3", "insert:0:3", "Count", "Item[]", "Add:0:3", "convert:4", "insert:1:4", "Count", "Item[]", "Add:1:4" }
                    : new[] { "convert:3", "insert:0:3", "Count", "Item[]", "Add:0:3", "convert:4" }, partial.Trace.ToArray());
            }
            finally { TraceObservable.ThrowOnSecond = false; }
        }
        var successOptions = new XmlSerializerOptions(); successOptions.Converters.Add(new TraceIntConverter());
        var success = Serializer.Deserialize<TraceObservable>(tracedXml, successOptions)!;
        Assert.Same(success, TraceObservable.Last); Assert.Equal(new[] { 3, 4, 3 }, success.ToArray());
        Assert.Equal(new[] { "convert:3", "insert:0:3", "Count", "Item[]", "Add:0:3", "convert:4", "insert:1:4", "Count", "Item[]", "Add:1:4", "convert:3", "insert:2:3", "Count", "Item[]", "Add:2:3" }, success.Trace.ToArray());
        Assert.Equal(new[] { 3, 4, 3 }, Serializer.Deserialize<CustomList>("<CustomList><Item>3</Item><Item>4</Item><Item>3</Item></CustomList>")!.ToArray());
        Assert.Equal(new[] { 3, 4, 3 }, Serializer.Deserialize<ObservableEnvelope>(Literal, new XmlSerializerOptions { MaxCharactersInDocument = Literal.Length })!.Values!.ToArray());
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ObservableEnvelope>(Literal, new XmlSerializerOptions { MaxCharactersInDocument = Literal.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ObservableEnvelope>(Literal, new XmlSerializerOptions { MaxDepth = 2 }));
        const string unknown = "<ObservableEnvelope><Values><x:Item xmlns:x='urn:x'>1</x:Item></Values></ObservableEnvelope>";
        Assert.Empty(Serializer.Deserialize<ObservableEnvelope>(unknown, ObservableEnvelopeContext.Default)!.Values!);
        var strict = new ObservableEnvelopeContext(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ObservableEnvelope>(unknown, strict));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ObservableEnvelope>("<!DOCTYPE ObservableEnvelope [<!ENTITY x '1'>]><ObservableEnvelope><Values><Item>&x;</Item></Values></ObservableEnvelope>", ObservableEnvelopeContext.Default));
        var shared = new ObservableEnvelopeContext(new XmlSerializerOptions());
        var results = new ObservableEnvelope[16];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<ObservableEnvelope>(Literal, shared)!);
        Assert.True(shared.Options.IsReadOnly);
        Assert.Equal(results.Length, results.Select(r => r.Values).Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.All(results, r => Assert.Equal(new[] { 3, 4, 3 }, r.Values!.ToArray()));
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
                Assert.Equal(NotifyCollectionChangedAction.Add, e.Action);
                Trace.Add($"Add:{e.NewStartingIndex}:{Assert.IsType<int>(Assert.Single(e.NewItems!.Cast<object>()))}");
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
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            int value = reader.ReadElementContentAsInt();
            TraceObservable.Last!.Trace.Add($"convert:{value}");
            if (ThrowOnFour && value == 4) throw Failure;
            return value;
        }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class CountingIntConverter : XmlConverter<int>
    {
        internal int Reads, Writes;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; writer.WriteValue(value); }
    }
    private sealed class CollectionConverter : XmlConverter<ObservableCollection<int>>
    {
        internal int Reads, Writes;
        public override ObservableCollection<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return [99]; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ObservableCollection<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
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
