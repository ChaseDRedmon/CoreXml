using System.Text;
using System.Xml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class SortedSetCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Input = "<SortedSet><Item>3</Item><Item>1</Item><Item>3</Item></SortedSet>";
    private const string Expected = "<SortedSet><Item>1</Item><Item>3</Item></SortedSet>";

    [Test]
    public void Exact_sorted_sets_use_default_comparison_across_contract_and_input_routes()
    {
        Check(Serializer.Deserialize<SortedSet<int>>(Input));
        Check(Serializer.Deserialize(Input, typeof(SortedSet<int>)));
        Check(Serializer.Deserialize(Input.AsSpan(), typeof(SortedSet<int>)));
        Check(Serializer.Deserialize(Encoding.UTF8.GetBytes(Input).AsSpan(), typeof(SortedSet<int>)));
        Check(Serializer.Deserialize<SortedSet<int>>(Input.AsSpan()));
        Check(Serializer.Deserialize<SortedSet<int>>(Encoding.UTF8.GetBytes(Input).AsSpan()));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Input));
        var read = Serializer.Deserialize<SortedSet<int>>(input); Check(read); input.CanRead.ShouldBeTrue();
        using var output = new MemoryStream();
        Serializer.Serialize(output, read); output.CanWrite.ShouldBeTrue();
        Encoding.UTF8.GetString(output.ToArray()).ShouldBe(Expected);
        Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(read)).ShouldBe(Expected);
        (Serializer.Deserialize<SortedSet<int>>("<SortedSet/>")!).ShouldBeEmpty();
        Serializer.Deserialize<SortedSetMemberModel>("<SortedSetMemberModel/>")!.Items!.ToArray().ShouldBe(new[] { 42 });
        (Serializer.Deserialize<SortedSetMemberModel>("<SortedSetMemberModel><Items/></SortedSetMemberModel>")!.Items!).ShouldBeEmpty();
        Serializer.Deserialize<SortedSetMemberModel>($"<SortedSetMemberModel><Items xmlns:xsi='{Xsi}' xsi:nil='true'/></SortedSetMemberModel>")!.Items.ShouldBeNull();
        Serializer.Deserialize<SortedSet<int>>($"<SortedSet xmlns:xsi='{Xsi}' xsi:nil='true'/>").ShouldBeNull();
        Serializer.Serialize<SortedSet<int>?>(null).ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        Serializer.Deserialize<SortedSet<string?>>($"<SortedSet xmlns:xsi='{Xsi}'><Item>a&lt;&amp;</Item><Item xsi:nil='true'/><Item/><Item xsi:nil='true'/></SortedSet>")!.ToArray().ShouldBe(new string?[] { null, "", "a<&" });
        Serializer.Serialize(new SortedSet<string?>(StringComparer.Ordinal) { "a<&" }).ShouldContain("a&lt;&amp;",Shouldly.Case.Sensitive);
        Serializer.Deserialize<SortedSet<int?>>($"<SortedSet xmlns:xsi='{Xsi}'><Item>1</Item><Item xsi:nil='true'/><Item>01</Item></SortedSet>")!.ToArray().ShouldBe(new int?[] { null, 1 });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<int>>($"<SortedSet xmlns:xsi='{Xsi}'><Item xsi:nil='true'/></SortedSet>"));
        var reverse = new SortedSet<int>(Comparer<int>.Create((a, b) => b.CompareTo(a))) { 1, 3 };
        Serializer.Serialize(reverse).ShouldBe("<SortedSet><Item>3</Item><Item>1</Item></SortedSet>");
        Check(Serializer.Deserialize<SortedSet<int>>(Serializer.Serialize(reverse)));
        Serializer.Serialize<SortedSet<int>>(new Derived { 3, 1 }).ShouldBe(Expected);

        const string wire = "<sorted><Numbers><Item>3</Item><Item>1</Item><Item>3</Item></Numbers><Leaves xmlns='urn:leaves'><Item xmlns=''><Key>2</Key><Tag>second</Tag></Item><Item xmlns=''><Key>1</Key><Tag>first</Tag></Item></Leaves><Nested><Item><Item>3</Item><Item>1</Item><Item>3</Item></Item></Nested></sorted>";
        const string expectedWire = "<sorted><Numbers><Item>1</Item><Item>3</Item></Numbers><Leaves xmlns=\"urn:leaves\"><Item xmlns=\"\"><Key>1</Key><Tag>first</Tag></Item><Item xmlns=\"\"><Key>2</Key><Tag>second</Tag></Item></Leaves><Nested><Item><Item>1</Item><Item>3</Item></Item></Nested></sorted>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(SortedSetParityModel))!;
        var manual = new XmlTypeInfo(typeof(SortedSetParityModel), "sorted", static () => new SortedSetParityModel(), reflection.Properties);
        var context = SortedSetParityContext.Default;
        var metadata = SortedSetMetadataContext.Default;
        context.GetTypeInfo(typeof(SortedSetLeaf)).ShouldNotBeNull();
        metadata.GetTypeInfo(typeof(SortedSetLeaf)).ShouldNotBeNull();
        foreach (var info in new[] { reflection, manual, context.SortedSetParityModel, metadata.SortedSetParityModel })
        {
            var copy = Serializer.Deserialize(wire, new XmlSerializerOptions(), info).ShouldBeOfType<SortedSetParityModel>();
            CheckModel(copy); Serializer.Serialize(copy, new XmlSerializerOptions(), info).ShouldBe(expectedWire);
            CheckModel(Serializer.Deserialize(wire.AsSpan(), new XmlSerializerOptions(), info).ShouldBeOfType<SortedSetParityModel>());
            CheckModel(Serializer.Deserialize(Encoding.UTF8.GetBytes(wire).AsSpan(), new XmlSerializerOptions(), info).ShouldBeOfType<SortedSetParityModel>());
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(wire));
            CheckModel(Serializer.Deserialize(stream, new XmlSerializerOptions(), info).ShouldBeOfType<SortedSetParityModel>()); stream.CanRead.ShouldBeTrue();
        }
        foreach (var info in new[] { context.SortedSetParityModel, metadata.SortedSetParityModel })
        {
            var typed = Serializer.Deserialize(wire, new XmlSerializerOptions(), info)!;
            CheckModel(typed); Serializer.Serialize(typed, new XmlSerializerOptions(), info).ShouldBe(expectedWire);
        }
        foreach (XmlSerializerContext route in new XmlSerializerContext[] { context, metadata })
        {
            var copy = Serializer.Deserialize<SortedSetParityModel>(wire, route)!;
            CheckModel(copy); Serializer.Serialize(copy, route).ShouldBe(expectedWire);
            CheckModel(Serializer.Deserialize<SortedSetParityModel>(wire.AsSpan(), route)!);
            CheckModel(Serializer.Deserialize<SortedSetParityModel>(Encoding.UTF8.GetBytes(wire).AsSpan(), route)!);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(wire));
            CheckModel(Serializer.Deserialize<SortedSetParityModel>(stream, route)!); stream.CanRead.ShouldBeTrue();
        }
        var options = new XmlSerializerOptions(); options.MakeReadOnly();
        var results = new SortedSet<int>[8];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<SortedSet<int>>(Input, options)!);
        options.IsReadOnly.ShouldBeTrue();
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
        foreach (var result in results) Check(result);
        results[0].Add(9); results[1].ToArray().ShouldBe(new[] { 1, 3 });

        static void Check(object? value)
        {
            var set = value.ShouldBeOfType<SortedSet<int>>();
            set.ToArray().ShouldBe(new[] { 1, 3 }); set.Comparer.ShouldBeSameAs(Comparer<int>.Default);
            Serializer.Serialize(set).ShouldBe(Expected);
            Serializer.Serialize(set, typeof(SortedSet<int>)).ShouldBe(Expected);
        }
        static void CheckModel(SortedSetParityModel model)
        {
            model.Numbers.ShouldBeOfType<SortedSet<int>>(); model.Numbers.ToArray().ShouldBe(new[] { 1, 3 });
            model.Leaves.Select(l => l.Key).ToArray().ShouldBe(new[] { 1, 2 });
            model.Leaves.Select(l => l.Tag).ToArray().ShouldBe(new[] { "first", "second" });
            // SortedSet<int> is not comparable: the outer set deliberately has only one inner set.
            model.Nested.ShouldHaveSingleItem().ToArray().ShouldBe(new[] { 1, 3 });
        }
    }

    [Test]
    public void Native_Add_conversion_faults_and_versioned_writes_keep_effects_and_reader_boundaries()
    {
        var converter = new LeafConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var set = Serializer.Deserialize<SortedSet<SortedSetLeaf>>("<SortedSet><Item>first</Item><Item>different</Item><Item>third</Item></SortedSet>", options)!;
        set.Select(l => l.Tag).ToArray().ShouldBe(new[] { "first" });
        set.ShouldHaveSingleItem().ShouldBeSameAs(converter.Items[0]); converter.Reads.ShouldBe(3);
        converter.Items.Select(i => i.Tag).ToArray().ShouldBe(new[] { "first", "different", "third" });
        (converter.Comparisons > 0).ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => Serializer.Deserialize<SortedSet<SortedSetLeaf>>("<SortedSet><Item>prior</Item><Item>bad</Item></SortedSet>", options));
        converter.Reads.ShouldBe(5); converter.Items[^1].Tag.ShouldBe("prior");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<SortedSetLeaf>>("<SortedSet><Item>eof</Item></SortedSet><extra/>", options));
        converter.Items[^1].Tag.ShouldBe("eof");

        var whole = new SetConverter(); var opaque = new XmlSerializerOptions(); opaque.Converters.Add(whole);
        Serializer.Deserialize<SortedSet<int>>("<SortedSet>opaque</SortedSet>", opaque)!.ToArray().ShouldBe(new[] { 99 });
        Serializer.Serialize(new SortedSet<int> { 1 }, opaque).ShouldContain(">opaque<",Shouldly.Case.Sensitive);
        Serializer.Deserialize<SortedSet<int>>($"<SortedSet xmlns:xsi='{Xsi}' xsi:nil='true'/>", opaque).ShouldBeNull();
        Serializer.Serialize<SortedSet<int>?>(null, opaque).ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        whole.Reads.ShouldBe(1); whole.Writes.ShouldBe(1);
        var existing = new GetterOnly();
        var definition = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var info = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => existing, definition.Properties);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Items><Item>1</Item></Items></GetterOnly>", new XmlSerializerOptions(), info));
        existing.Items.ToArray().ShouldBe(new[] { 42 });

        int comparisonsBefore = ThrowingComparable.Calls;
        var native = new SortedSet<ThrowingComparable>(); native.Add(new()).ShouldBeTrue();
        TestRecord.Exception(() => native.Add(new())).ShouldBeSameAs(ThrowingComparable.Failure);
        for (int i = 0; i < 3; i++)
            TestRecord.Exception(() => Serializer.Deserialize<SortedSet<ThrowingComparable>>("<SortedSet><Item/><Item/></SortedSet>", options)).ShouldBeSameAs(ThrowingComparable.Failure);
        ThrowingComparable.Calls.ShouldBe(comparisonsBefore + 4);
        (Serializer.Deserialize<SortedSet<Uncomparable>>("<SortedSet><Item><Number>1</Number></Item></SortedSet>")!).ShouldHaveSingleItem();
        var ordinary = new SortedSet<Uncomparable>(); ordinary.Add(new()).ShouldBeTrue();
        var baseline = TestRecord.Exception(() => ordinary.Add(new())); baseline.ShouldBeOfType<ArgumentException>();
        var failure = TestRecord.Exception(() => Serializer.Deserialize<SortedSet<Uncomparable>>("<SortedSet><Item/><Item/></SortedSet>"));
        failure.ShouldNotBeNull(); failure.GetType().ShouldBe(baseline!.GetType());

        // Pinned SortedSet.cs AddIfNotPresent increments version before compare-zero (324-335);
        // Enumerator.MoveNext checks that version (1896-1904). Unchanged values are not a snapshot.
        var source = new SortedSet<int> { 1, 3 };
        var enumerator = source.GetEnumerator(); enumerator.MoveNext().ShouldBeTrue(); enumerator.Current.ShouldBe(1);
        source.Add(1).ShouldBeFalse();
        var nativeVersion = TestRecord.Exception(() => enumerator.MoveNext()); nativeVersion.ShouldBeOfType<InvalidOperationException>();
        var mutation = new DuplicateDuringWrite(source); var writing = new XmlSerializerOptions(); writing.Converters.Add(mutation);
        var writeFailure = TestRecord.Exception(() => Serializer.Serialize(source, writing));
        writeFailure.ShouldNotBeNull(); writeFailure.GetType().ShouldBe(nativeVersion!.GetType());
        mutation.Writes.ShouldBe(1); source.ToArray().ShouldBe(new[] { 1, 3 });
        // Earlier converter/comparison/output effects are not rolled back; no partial target is promised.

        Serializer.Deserialize<SortedSet<int>>(Input, new XmlSerializerOptions { MaxCharactersInDocument = Input.Length })!.ToArray().ShouldBe(new[] { 1, 3 });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<int>>(Input, new XmlSerializerOptions { MaxCharactersInDocument = Input.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<SortedSet<int>>>("<SortedSet><Item><Item>1</Item></Item></SortedSet>", new XmlSerializerOptions { MaxDepth = 2 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<int>>("<SortedSet><x:Item xmlns:x='urn:x'>1</x:Item></SortedSet>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<int>>("<!DOCTYPE SortedSet [<!ENTITY x '1'>]><SortedSet><Item>&x;</Item></SortedSet>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<SortedSet<int>>(Input + "<extra/>"));
        Serializer.Deserialize<LinkedList<int>>("<LinkedList><Item>3</Item><Item>1</Item><Item>3</Item></LinkedList>")!.ToArray().ShouldBe(new[] { 3, 1, 3 });
        Serializer.Deserialize<IReadOnlySet<int>>("<IReadOnlySet><Item>3</Item><Item>1</Item><Item>3</Item></IReadOnlySet>")!.OrderBy(x => x).ToArray().ShouldBe([1, 3]);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<anything/>", typeof(Derived)));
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
        public override SortedSetLeaf Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++; string tag = reader.ReadElementContentAsString();
            if (string.Equals(tag, "bad", StringComparison.Ordinal)) throw new XmlException("item fault");
            var item = new SortedSetLeaf { Key = 0, Tag = tag };
            item.Comparing = other =>
            {
                Comparisons++;
                Items.Any(i => ReferenceEquals(i, item)).ShouldBeTrue();
                Items.Any(i => ReferenceEquals(i, other)).ShouldBeTrue();
                (Reads >= 2).ShouldBeTrue();
            };
            Items.Add(item); return item;
        }
        public override void Write(global::CoreXml.CoreXmlWriter writer, SortedSetLeaf value, XmlSerializerOptions options) => writer.WriteString(value.Tag);
    }
    private sealed class SetConverter : XmlConverter<SortedSet<int>>
    {
        internal int Reads, Writes;
        public override SortedSet<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return [99]; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, SortedSet<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
    private sealed class DuplicateDuringWrite(SortedSet<int> source) : XmlConverter<int>
    {
        internal int Writes;
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt();
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options)
        {
            Writes++; value.ShouldBe(1); source.Add(value).ShouldBeFalse(); writer.WriteValue(value);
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
