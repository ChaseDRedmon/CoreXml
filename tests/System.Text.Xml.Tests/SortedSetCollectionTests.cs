using System.Text;
using System.Xml;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class SortedSetCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Input = "<SortedSet><Item>3</Item><Item>1</Item><Item>3</Item></SortedSet>";
    private const string Expected = "<SortedSet><Item>1</Item><Item>3</Item></SortedSet>";

    [Fact]
    public void Exact_sorted_sets_use_default_comparison_across_contract_and_input_routes()
    {
        Check(Serializer.Deserialize<SortedSet<int>>(Input));
        Check(Serializer.Deserialize(Input, typeof(SortedSet<int>)));
        Check(Serializer.Deserialize(Input.AsSpan(), typeof(SortedSet<int>)));
        Check(Serializer.Deserialize(Encoding.UTF8.GetBytes(Input).AsSpan(), typeof(SortedSet<int>)));
        Check(Serializer.Deserialize<SortedSet<int>>(Input.AsSpan()));
        Check(Serializer.Deserialize<SortedSet<int>>(Encoding.UTF8.GetBytes(Input).AsSpan()));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Input));
        var read = Serializer.Deserialize<SortedSet<int>>(input); Check(read); Assert.True(input.CanRead);
        using var output = new MemoryStream();
        Serializer.Serialize(output, read); Assert.True(output.CanWrite);
        Assert.Equal(Expected, Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal(Expected, Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(read)));
        Assert.Empty(Serializer.Deserialize<SortedSet<int>>("<SortedSet/>")!);
        Assert.Equal(new[] { 42 }, Serializer.Deserialize<SortedSetMemberModel>("<SortedSetMemberModel/>")!.Items!.ToArray());
        Assert.Empty(Serializer.Deserialize<SortedSetMemberModel>("<SortedSetMemberModel><Items/></SortedSetMemberModel>")!.Items!);
        Assert.Null(Serializer.Deserialize<SortedSetMemberModel>($"<SortedSetMemberModel><Items xmlns:xsi='{Xsi}' xsi:nil='true'/></SortedSetMemberModel>")!.Items);
        Assert.Null(Serializer.Deserialize<SortedSet<int>>($"<SortedSet xmlns:xsi='{Xsi}' xsi:nil='true'/>"));
        Assert.Contains("xsi:nil=\"true\"", Serializer.Serialize<SortedSet<int>?>(null));
        Assert.Equal(new string?[] { null, "", "a<&" }, Serializer.Deserialize<SortedSet<string?>>($"<SortedSet xmlns:xsi='{Xsi}'><Item>a&lt;&amp;</Item><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/></SortedSet>")!.ToArray());
        Assert.Contains("a&lt;&amp;", Serializer.Serialize(new SortedSet<string?>(StringComparer.Ordinal) { "a<&" }));
        Assert.Equal(new int?[] { null, 1 }, Serializer.Deserialize<SortedSet<int?>>($"<SortedSet xmlns:xsi='{Xsi}'><Item>1</Item><Item xsi:nil='true'/><Item>01</Item></SortedSet>")!.ToArray());
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<int>>($"<SortedSet xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></SortedSet>"));
        var reverse = new SortedSet<int>(Comparer<int>.Create((a, b) => b.CompareTo(a))) { 1, 3 };
        Assert.Equal("<SortedSet><Item>3</Item><Item>1</Item></SortedSet>", Serializer.Serialize(reverse));
        Check(Serializer.Deserialize<SortedSet<int>>(Serializer.Serialize(reverse)));
        Assert.Equal(Expected, Serializer.Serialize<SortedSet<int>>(new Derived { 3, 1 }));

        const string wire = "<sorted><Numbers><Item>3</Item><Item>1</Item><Item>3</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><Key>2</Key><Tag>second</Tag></Item><Item xmlns=''><Key>1</Key><Tag>first</Tag></Item></Leaves><Nested><Item><Item>3</Item><Item>1</Item><Item>3</Item></Item></Nested></sorted>";
        const string expectedWire = "<sorted><Numbers><Item>1</Item><Item>3</Item></Numbers><Leaves xmlns=\"urn:leaves\"><Item xmlns=\"\"><Key>1</Key><Tag>first</Tag></Item><Item xmlns=\"\"><Key>2</Key><Tag>second</Tag></Item></Leaves><Nested><Item><Item>1</Item><Item>3</Item></Item></Nested></sorted>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(SortedSetParityModel))!;
        var manual = new XmlTypeInfo(typeof(SortedSetParityModel), "sorted", static () => new SortedSetParityModel(), reflection.Properties);
        var context = SortedSetParityContext.Default;
        var metadata = SortedSetMetadataContext.Default;
        Assert.NotNull(context.GetTypeInfo(typeof(SortedSetLeaf)));
        Assert.NotNull(metadata.GetTypeInfo(typeof(SortedSetLeaf)));
        foreach (var info in new[] { reflection, manual, context.SortedSetParityModel, metadata.SortedSetParityModel })
        {
            var copy = Assert.IsType<SortedSetParityModel>(Serializer.Deserialize(wire, new XmlSerializerOptions(), info));
            CheckModel(copy); Assert.Equal(expectedWire, Serializer.Serialize(copy, new XmlSerializerOptions(), info));
            CheckModel(Assert.IsType<SortedSetParityModel>(Serializer.Deserialize(wire.AsSpan(), new XmlSerializerOptions(), info)));
            CheckModel(Assert.IsType<SortedSetParityModel>(Serializer.Deserialize(Encoding.UTF8.GetBytes(wire).AsSpan(), new XmlSerializerOptions(), info)));
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(wire));
            CheckModel(Assert.IsType<SortedSetParityModel>(Serializer.Deserialize(stream, new XmlSerializerOptions(), info))); Assert.True(stream.CanRead);
        }
        foreach (var info in new[] { context.SortedSetParityModel, metadata.SortedSetParityModel })
        {
            var typed = Serializer.Deserialize(wire, new XmlSerializerOptions(), info)!;
            CheckModel(typed); Assert.Equal(expectedWire, Serializer.Serialize(typed, new XmlSerializerOptions(), info));
        }
        foreach (XmlSerializerContext route in new XmlSerializerContext[] { context, metadata })
        {
            var copy = Serializer.Deserialize<SortedSetParityModel>(wire, route)!;
            CheckModel(copy); Assert.Equal(expectedWire, Serializer.Serialize(copy, route));
            CheckModel(Serializer.Deserialize<SortedSetParityModel>(wire.AsSpan(), route)!);
            CheckModel(Serializer.Deserialize<SortedSetParityModel>(Encoding.UTF8.GetBytes(wire).AsSpan(), route)!);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(wire));
            CheckModel(Serializer.Deserialize<SortedSetParityModel>(stream, route)!); Assert.True(stream.CanRead);
        }
        var options = new XmlSerializerOptions(); options.MakeReadOnly();
        var results = new SortedSet<int>[8];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<SortedSet<int>>(Input, options)!);
        Assert.True(options.IsReadOnly);
        Assert.Equal(results.Length, results.Distinct(ReferenceEqualityComparer.Instance).Count());
        foreach (var result in results) Check(result);
        results[0].Add(9); Assert.Equal(new[] { 1, 3 }, results[1].ToArray());

        static void Check(object? value)
        {
            var set = Assert.IsType<SortedSet<int>>(value);
            Assert.Equal(new[] { 1, 3 }, set.ToArray()); Assert.Same(Comparer<int>.Default, set.Comparer);
            Assert.Equal(Expected, Serializer.Serialize(set));
            Assert.Equal(Expected, Serializer.Serialize(set, typeof(SortedSet<int>)));
        }
        static void CheckModel(SortedSetParityModel model)
        {
            Assert.IsType<SortedSet<int>>(model.Numbers); Assert.Equal(new[] { 1, 3 }, model.Numbers.ToArray());
            Assert.Equal(new[] { 1, 2 }, model.Leaves.Select(l => l.Key).ToArray());
            Assert.Equal(new[] { "first", "second" }, model.Leaves.Select(l => l.Tag).ToArray());
            // SortedSet<int> is not comparable: the outer set deliberately has only one inner set.
            Assert.Equal(new[] { 1, 3 }, Assert.Single(model.Nested).ToArray());
        }
    }

    [Fact]
    public void Native_Add_conversion_faults_and_versioned_writes_keep_effects_and_reader_boundaries()
    {
        var converter = new LeafConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var set = Serializer.Deserialize<SortedSet<SortedSetLeaf>>("<SortedSet><Item>first</Item><Item>different</Item><Item>third</Item></SortedSet>", options)!;
        Assert.Equal(new[] { "first" }, set.Select(l => l.Tag).ToArray());
        Assert.Same(converter.Items[0], Assert.Single(set)); Assert.Equal(3, converter.Reads);
        Assert.Equal(new[] { "first", "different", "third" }, converter.Items.Select(i => i.Tag).ToArray());
        Assert.True(converter.Comparisons > 0);
        Assert.Throws<XmlException>(() => Serializer.Deserialize<SortedSet<SortedSetLeaf>>("<SortedSet><Item>prior</Item><Item>bad</Item></SortedSet>", options));
        Assert.Equal(5, converter.Reads); Assert.Equal("prior", converter.Items[^1].Tag);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<SortedSetLeaf>>("<SortedSet><Item>eof</Item></SortedSet><extra/>", options));
        Assert.Equal("eof", converter.Items[^1].Tag);

        var whole = new SetConverter(); var opaque = new XmlSerializerOptions(); opaque.Converters.Add(whole);
        Assert.Equal(new[] { 99 }, Serializer.Deserialize<SortedSet<int>>("<SortedSet>opaque</SortedSet>", opaque)!.ToArray());
        Assert.Contains(">opaque<", Serializer.Serialize(new SortedSet<int> { 1 }, opaque));
        Assert.Null(Serializer.Deserialize<SortedSet<int>>($"<SortedSet xmlns:xsi='{Xsi}' xsi:nil='true'/>", opaque));
        Assert.Contains("xsi:nil=\"true\"", Serializer.Serialize<SortedSet<int>?>(null, opaque));
        Assert.Equal(1, whole.Reads); Assert.Equal(1, whole.Writes);
        var existing = new GetterOnly();
        var definition = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var info = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, definition.Properties);
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Items><Item>1</Item></Items></GetterOnly>", new XmlSerializerOptions(), info));
        Assert.Equal(new[] { 42 }, existing.Items.ToArray());

        int comparisonsBefore = ThrowingComparable.Calls;
        var native = new SortedSet<ThrowingComparable>(); Assert.True(native.Add(new()));
        Assert.Same(ThrowingComparable.Failure, Xunit.Record.Exception(() => native.Add(new())));
        for (int i = 0; i < 3; i++)
            Assert.Same(ThrowingComparable.Failure, Xunit.Record.Exception(() => Serializer.Deserialize<SortedSet<ThrowingComparable>>("<SortedSet><Item/><Item/></SortedSet>", options)));
        Assert.Equal(comparisonsBefore + 4, ThrowingComparable.Calls);
        Assert.Single(Serializer.Deserialize<SortedSet<Uncomparable>>("<SortedSet><Item><Number>1</Number></Item></SortedSet>")!);
        var ordinary = new SortedSet<Uncomparable>(); Assert.True(ordinary.Add(new()));
        var baseline = Xunit.Record.Exception(() => ordinary.Add(new())); Assert.IsType<ArgumentException>(baseline);
        var failure = Xunit.Record.Exception(() => Serializer.Deserialize<SortedSet<Uncomparable>>("<SortedSet><Item/><Item/></SortedSet>"));
        Assert.NotNull(failure); Assert.Equal(baseline!.GetType(), failure.GetType());

        // Pinned SortedSet.cs AddIfNotPresent increments version before compare-zero (324-335);
        // Enumerator.MoveNext checks that version (1896-1904). Unchanged values are not a snapshot.
        var source = new SortedSet<int> { 1, 3 };
        var enumerator = source.GetEnumerator(); Assert.True(enumerator.MoveNext()); Assert.Equal(1, enumerator.Current);
        Assert.False(source.Add(1));
        var nativeVersion = Xunit.Record.Exception(() => enumerator.MoveNext()); Assert.IsType<InvalidOperationException>(nativeVersion);
        var mutation = new DuplicateDuringWrite(source); var writing = new XmlSerializerOptions(); writing.Converters.Add(mutation);
        var writeFailure = Xunit.Record.Exception(() => Serializer.Serialize(source, writing));
        Assert.NotNull(writeFailure); Assert.Equal(nativeVersion!.GetType(), writeFailure.GetType());
        Assert.Equal(1, mutation.Writes); Assert.Equal(new[] { 1, 3 }, source.ToArray());
        // Earlier converter/comparison/output effects are not rolled back; no partial target is promised.

        Assert.Equal(new[] { 1, 3 }, Serializer.Deserialize<SortedSet<int>>(Input, new XmlSerializerOptions { MaxCharactersInDocument = Input.Length })!.ToArray());
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<int>>(Input, new XmlSerializerOptions { MaxCharactersInDocument = Input.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<SortedSet<int>>>("<SortedSet><Item><Item>1</Item></Item></SortedSet>", new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<int>>("<SortedSet><x:Item xmlns:x='urn:x'>1</x:Item></SortedSet>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<int>>("<!DOCTYPE SortedSet [<!ENTITY x '1'>]><SortedSet><Item>&x;</Item></SortedSet>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<int>>(Input + "<extra/>"));
        Assert.Equal(new[] { 3, 1, 3 }, Serializer.Deserialize<LinkedList<int>>("<LinkedList><Item>3</Item><Item>1</Item><Item>3</Item></LinkedList>")!.ToArray());
        Assert.Equal([1, 3], Serializer.Deserialize<IReadOnlySet<int>>("<IReadOnlySet><Item>3</Item><Item>1</Item><Item>3</Item></IReadOnlySet>")!.OrderBy(x => x).ToArray());
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<anything/>", typeof(Derived)));
    }

    public sealed class Derived : SortedSet<int> { }
    public sealed class GetterOnly { public SortedSet<int> Items { get; } = [42]; }
    public sealed class Uncomparable { public int Number { get; set; } }
    public sealed class ThrowingComparable : IComparable
    {
        internal static readonly Exception Failure = new InvalidOperationException("native comparison");
        internal static int Calls;
        public int CompareTo(object? other) { Calls++; throw Failure; }
    }
    private sealed class LeafConverter : XmlConverter<SortedSetLeaf>
    {
        internal int Reads, Comparisons;
        internal readonly List<SortedSetLeaf> Items = [];
        public override SortedSetLeaf Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++; string tag = reader.ReadElementContentAsString();
            if (string.Equals(tag, "bad", StringComparison.Ordinal)) throw new XmlException("item fault");
            var item = new SortedSetLeaf { Key = 0, Tag = tag };
            item.Comparing = other =>
            {
                Comparisons++;
                Assert.Contains(Items, i => ReferenceEquals(i, item));
                Assert.Contains(Items, i => ReferenceEquals(i, other));
                Assert.True(Reads >= 2);
            };
            Items.Add(item); return item;
        }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, SortedSetLeaf value, XmlSerializerOptions options) => writer.WriteString(value.Tag);
    }
    private sealed class SetConverter : XmlConverter<SortedSet<int>>
    {
        internal int Reads, Writes;
        public override SortedSet<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return [99]; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, SortedSet<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
    private sealed class DuplicateDuringWrite(SortedSet<int> source) : XmlConverter<int>
    {
        internal int Writes;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options)
        {
            Writes++; Assert.Equal(1, value); Assert.False(source.Add(value)); writer.WriteValue(value);
        }
    }
}

public sealed class SortedSetMemberModel { public SortedSet<int>? Items { get; set; } = [42]; }
public sealed class SortedSetLeaf : IComparable<SortedSetLeaf>
{
    public int Key { get; set; }
    public string Tag { get; set; } = "";
    internal Action<SortedSetLeaf>? Comparing;
    public int CompareTo(SortedSetLeaf? other) { if (other is null) return 1; Comparing?.Invoke(other); return Key.CompareTo(other.Key); }
    public override bool Equals(object? obj) => throw new InvalidOperationException("SortedSet insertion must not call Equals");
    public override int GetHashCode() => throw new InvalidOperationException("SortedSet insertion must not hash");
}
[XmlRoot("sorted")]
public sealed class SortedSetParityModel
{
    public SortedSet<int> Numbers { get; set; } = [];
    [XmlElement("Leaves", Namespace = "urn:leaves")] public SortedSet<SortedSetLeaf> Leaves { get; set; } = [];
    public SortedSet<SortedSet<int>> Nested { get; set; } = [];
}
[XmlSerializable(typeof(SortedSetParityModel))]
public partial class SortedSetParityContext : XmlSerializerContext { }
[XmlSerializable(typeof(SortedSetParityModel), GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class SortedSetMetadataContext : XmlSerializerContext { }
