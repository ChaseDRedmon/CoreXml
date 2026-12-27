using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public enum FpCtorMode
{
    Slow = 0,
    Normal = 1,
    Fast = 2,
}

public sealed record FpGeo(double Lat, double Lon);
public sealed record FpAddress(string Street, string City, FpGeo Geo);
public sealed record FpCustomer([property: XmlAttribute("code")] string Code, string Name, FpAddress Address);
public sealed record FpTag(string Name);

public sealed record FpOrderLine(
    string Sku,
    int Quantity,
    decimal UnitPrice,
    List<string> Labels);

public sealed record FpOrder(
    [property: XmlAttribute("id")] string Id,
    FpCustomer Customer,
    List<FpOrderLine> Lines,
    FpOrderLine[]? Backordered = null,
    Dictionary<string, FpOrderLine>? BySku = null,
    IReadOnlyList<FpOrderLine>? Featured = null,
    ReadOnlyCollection<FpOrderLine>? Archived = null,
    ImmutableArray<FpOrderLine> FrozenLines = default,
    ImmutableArray<int> Flags = default,
    FrozenDictionary<string, FpOrderLine>? FrozenBySku = null,
    ImmutableDictionary<string, FpOrderLine>? ImmutableBySku = null,
    FpOrderLine? Bonus = null)
{
    public string? Note { get; set; }
    public int Priority { get; init; }
}

public sealed record FpUnwrappedLine(
    [property: XmlAttribute("code")] string Code,
    [property: XmlElement("Tag", IsUnwrapped = true)] List<FpTag> Tags,
    [property: XmlElement("Num", IsUnwrapped = true)] ImmutableArray<int> Numbers = default);

public sealed record FpUnwrappedOrder(
    [property: XmlAttribute("id")] string Id,
    [property: XmlElement("Line", IsUnwrapped = true)] List<FpUnwrappedLine> Lines,
    [property: XmlArray("Catalog"), XmlArrayItem("Entry")] FpTag[] Catalog)
{
    [XmlElement("Extra", IsUnwrapped = true)]
    public List<string>? Extras { get; set; }
}

public sealed record FpRecordItem(string Key, int Value);

public sealed record FpSetsContainer(
    HashSet<FpRecordItem> HashItems,
    FrozenSet<FpRecordItem> FrozenItems,
    ReadOnlyCollection<FpRecordItem> ReadOnlyItems,
    ImmutableArray<FpRecordItem> ImmutableItems);

public sealed class FpCountingEqRecord : IEquatable<FpCountingEqRecord>
{
    public static int HashCalls;
    public static int EqualsCalls;

    public FpCountingEqRecord(string key, int value)
    {
        Key = key;
        Value = value;
    }

    public string Key { get; }
    public int Value { get; }

    public bool Equals(FpCountingEqRecord? other)
    {
        Interlocked.Increment(ref EqualsCalls);
        return other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => Equals(obj as FpCountingEqRecord);

    public override int GetHashCode()
    {
        Interlocked.Increment(ref HashCalls);
        return StringComparer.Ordinal.GetHashCode(Key);
    }
}

public sealed record FpCountingSetEnvelope(
    HashSet<FpCountingEqRecord>? HashItems,
    FrozenSet<FpCountingEqRecord>? FrozenItems,
    int Trailing);

public sealed class FpMarkedChild
{
    public FpMarkedChild() => throw new InvalidOperationException("Unselected parameterless constructor.");

    [XmlConstructor]
    public FpMarkedChild(
        string code,
        int count = 42,
        string? label = "abc",
        double rate = double.NaN,
        FpCtorMode mode = FpCtorMode.Fast)
    {
        Code = code;
        Count = count;
        Label = label;
        Rate = rate;
        Mode = mode;
    }

    [XmlAttribute("code")] public string Code { get; }
    public int Count { get; }
    public string? Label { get; }
    public double Rate { get; }
    public FpCtorMode Mode { get; }
    public string? PostNote { get; set; } = "seeded-post";
}

public sealed class FpMarkedTextChild
{
    public FpMarkedTextChild() => throw new InvalidOperationException("Unselected parameterless constructor.");

    [XmlConstructor]
    private FpMarkedTextChild(string lang, string body)
    {
        Lang = lang;
        Body = body;
    }

    public static FpMarkedTextChild Create(string lang, string body) => new(lang, body);

    [XmlAttribute("lang")] public string Lang { get; }
    [XmlText] public string Body { get; }
}

public sealed class FpMarkedHost
{
    public FpMarkedHost() => throw new InvalidOperationException("Unselected parameterless constructor.");

    [XmlConstructor]
    private FpMarkedHost(FpMarkedChild child, FpMarkedTextChild caption)
    {
        Child = child;
        Caption = caption;
    }

    public static FpMarkedHost Create(FpMarkedChild child, FpMarkedTextChild caption) => new(child, caption);

    public FpMarkedChild Child { get; }
    public FpMarkedTextChild Caption { get; }
}

public sealed record FpDefaultsChild(
    int Count = 42,
    [property: DefaultValue("dv-label")] string? Label = "ctor-label",
    [property: DefaultValue(99)] int OverrideMe = 10,
    FpTag? Nested = null)
{
    [DefaultValue("dv-post")]
    public string? Post { get; set; } = "init-post";
}

public sealed record FpDefaultsHost(FpDefaultsChild Child);

public sealed record FpInitChild(int Id)
{
    public List<FpTag>? SeededTags { get; init; } = [new FpTag("seed")];
    public string MutableNote { get; set; } = "kept-set";
}

public sealed record FpInitHost(FpInitChild Child);

public sealed record FpCSharpRequiredChild(int Id)
{
    public required FpTag Tag { get; init; }
    public required List<int> Items { get; init; }
    public string SeededInit { get; init; } = "keep-me";
}

public sealed record FpCSharpRequiredHost(FpCSharpRequiredChild Child);

public sealed class FpSetsRequiredChild
{
    [SetsRequiredMembers]
    public FpSetsRequiredChild(int id)
    {
        Id = id;
        Tag = new FpTag("ctor");
        Numbers = [];
    }

    public int Id { get; }
    public required FpTag Tag { get; init; }
    public required List<int> Numbers { get; set; }
}

public sealed record FpSetsRequiredHost(FpSetsRequiredChild Child);

public sealed record FpOrderedChild(
    [property: XmlPropertyOrder(3)] string Third,
    [property: XmlPropertyOrder(1)] int First,
    [property: XmlPropertyOrder(2)] FpTag Second);

public sealed record FpOrderedHost(
    [property: XmlPropertyOrder(2)] FpOrderedChild Child,
    [property: XmlPropertyOrder(1)] string Title);

[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
public sealed record FpStrictNestedChild(
    [property: XmlAttribute("k")] string Key,
    string Value);

public sealed record FpStrictNestedHost(FpStrictNestedChild Child);

public sealed record FpWhenReadingChild(string Name, FpTag Tag)
{
    [XmlAttribute("skipAttr")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public int IgnoredAttr { get; set; } = 123;

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public int IgnoredElem { get; set; } = 456;

    [XmlElement("SkipItem", IsUnwrapped = true)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public List<string> IgnoredUnwrapped { get; set; } = ["keep"];

    public string? Kept { get; set; } = "default-kept";
}

public sealed record FpWhenReadingHost(FpWhenReadingChild Child);

public readonly record struct FpLeafToken(int Code);

public sealed class FpCountingLeafTokenConverter : XmlConverter<FpLeafToken>
{
    public int ReadCount;
    public int WriteCount;

    public override FpLeafToken Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        Interlocked.Increment(ref ReadCount);
        string text = reader.ReadElementContentAsString();
        return new FpLeafToken(int.Parse(text, CultureInfo.InvariantCulture));
    }

    public override void Write(CoreXmlWriter writer, FpLeafToken value, XmlSerializerOptions options)
    {
        Interlocked.Increment(ref WriteCount);
        writer.WriteString(value.Code.ToString(CultureInfo.InvariantCulture));
    }
}

public sealed record FpLeafConverterChild(string Name, FpLeafToken CtorToken)
{
    public FpLeafToken PostToken { get; set; }
}

public sealed record FpLeafConverterHost(FpLeafConverterChild Child, int Trailing);

public sealed class FpImpureChild
{
    public static readonly List<string> Trace = [];

    private string? _extra;

    public FpImpureChild(string name, FpTag tag)
    {
        Trace.Add("child-ctor:" + name + ":" + tag.Name);
        Name = name;
        Tag = tag;
    }

    public string Name { get; }
    public FpTag Tag { get; }

    public string? Extra
    {
        get => _extra;
        set
        {
            Trace.Add("child-set:" + value);
            _extra = value;
        }
    }
}

public sealed class FpImpureHost
{
    private int _tail;

    public FpImpureHost(
        FpImpureChild primary,
        List<FpImpureChild> items,
        Dictionary<string, FpImpureChild> byKey)
    {
        FpImpureChild.Trace.Add("host-ctor:" + primary.Name);
        Primary = primary;
        Items = items;
        ByKey = byKey;
    }

    public FpImpureChild Primary { get; }
    public List<FpImpureChild> Items { get; }
    public Dictionary<string, FpImpureChild> ByKey { get; }

    public int Tail
    {
        get => _tail;
        set
        {
            FpImpureChild.Trace.Add("host-set:" + value);
            _tail = value;
        }
    }
}

public sealed record FpTreeNode(
    string Name,
    FpTreeNode? Child = null,
    List<FpTreeNode>? Children = null);

public sealed record FpMutualA(string Name, FpMutualB? B = null);
public sealed record FpMutualB(string Name, FpMutualA? A = null);
public sealed record FpDictNode(string Name, Dictionary<string, FpDictNode>? Map = null);
public sealed record FpCollectionDictRecord(Dictionary<string, List<FpOrderLine>> Grouped);

public sealed record FpMutualPureA(string Name, FpMutualImpureB? B = null);

public sealed class FpMutualImpureB
{
    public static int Created;

    public FpMutualImpureB(string name, FpMutualPureA? a = null)
    {
        Interlocked.Increment(ref Created);
        Name = name;
        A = a;
    }

    public string Name { get; }
    public FpMutualPureA? A { get; }
}

public sealed class FpImpureTreeNode
{
    public static int Created;

    public FpImpureTreeNode(string name, FpImpureTreeNode? child = null)
    {
        Interlocked.Increment(ref Created);
        Name = name;
        Child = child;
    }

    public string Name { get; }
    public FpImpureTreeNode? Child { get; }
}

public sealed record FpNullableAndReqChild(
    string Name,
    FpTag RequiredTag,
    int Count,
    ImmutableArray<int> Flags,
    FpTag? OptionalTag = null);

public sealed record FpNullableAndReqHost(FpNullableAndReqChild Child);

public sealed class FpOrdinaryParentWithParamChild
{
    public string Title { get; set; } = "";
    public FpOrderLine? Primary { get; set; }
    public List<FpOrderLine>? Lines { get; set; }
    public Dictionary<string, FpOrderLine>? BySku { get; set; }
}

public sealed class FpOrderTraceChild
{
    public static readonly List<string> Trace = [];

    public FpOrderTraceChild(string name)
    {
        Trace.Add("ctor:" + name);
        if (string.Equals(name, "BOOM", StringComparison.Ordinal))
            throw new InvalidOperationException("boom-in-ctor");
        Name = name;
    }

    public string Name { get; }
}

public sealed class FpOrderTraceConverter : XmlConverter<FpLeafToken>
{
    public override FpLeafToken Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string text = reader.ReadElementContentAsString();
        FpOrderTraceChild.Trace.Add("conv:" + text);
        return new FpLeafToken(int.Parse(text, CultureInfo.InvariantCulture));
    }

    public override void Write(CoreXmlWriter writer, FpLeafToken value, XmlSerializerOptions options) =>
        writer.WriteString(value.Code.ToString(CultureInfo.InvariantCulture));
}

public sealed class FpInterleavedParamHost
{
    private FpOrderTraceChild? _mid;
    private FpLeafToken _tok;
    private List<FpOrderTraceChild>? _others;
    private List<int>? _nums;

    public FpInterleavedParamHost(
        List<FpOrderTraceChild> items)
    {
        FpOrderTraceChild.Trace.Add("host-ctor:items=" + items.Count);
        Items = items;
    }

    [XmlElement("Item", IsUnwrapped = true)]
    public List<FpOrderTraceChild> Items { get; }

    public FpOrderTraceChild? Mid
    {
        get => _mid;
        set { FpOrderTraceChild.Trace.Add("set-mid:" + value?.Name); _mid = value; }
    }

    public FpLeafToken Tok
    {
        get => _tok;
        set { FpOrderTraceChild.Trace.Add("set-tok:" + value.Code); _tok = value; }
    }

    [XmlElement("Num", IsUnwrapped = true)]
    public List<int>? Nums
    {
        get => _nums;
        set { FpOrderTraceChild.Trace.Add("set-nums:" + (value?.Count ?? -1)); _nums = value; }
    }

    [XmlElement("Other", IsUnwrapped = true)]
    public List<FpOrderTraceChild>? Others
    {
        get => _others;
        set { FpOrderTraceChild.Trace.Add("set-others:" + (value?.Count ?? -1)); _others = value; }
    }
}

public sealed class FpInterleavedPlainHost
{
    private List<FpOrderTraceChild>? _items;
    private FpOrderTraceChild? _mid;
    private FpLeafToken _tok;
    private List<int>? _nums;
    private List<FpOrderTraceChild>? _others;

    public FpInterleavedPlainHost()
    {
        FpOrderTraceChild.Trace.Add("plain-ctor");
    }

    [XmlElement("Item", IsUnwrapped = true)]
    public List<FpOrderTraceChild>? Items
    {
        get => _items;
        set { FpOrderTraceChild.Trace.Add("plain-set-items:" + (value?.Count ?? -1)); _items = value; }
    }

    public FpOrderTraceChild? Mid
    {
        get => _mid;
        set { FpOrderTraceChild.Trace.Add("plain-set-mid:" + value?.Name); _mid = value; }
    }

    public FpLeafToken Tok
    {
        get => _tok;
        set { FpOrderTraceChild.Trace.Add("plain-set-tok:" + value.Code); _tok = value; }
    }

    [XmlElement("Num", IsUnwrapped = true)]
    public List<int>? Nums
    {
        get => _nums;
        set { FpOrderTraceChild.Trace.Add("plain-set-nums:" + (value?.Count ?? -1)); _nums = value; }
    }

    [XmlElement("Other", IsUnwrapped = true)]
    public List<FpOrderTraceChild>? Others
    {
        get => _others;
        set { FpOrderTraceChild.Trace.Add("plain-set-others:" + (value?.Count ?? -1)); _others = value; }
    }
}

public sealed class FpPlainImpureChildFirst
{
    private int _custom;
    public FpImpureChild? Child { get; set; }
    public int Custom { get => _custom; set { _custom = value * 2; } }
}

public sealed class FpPlainImpureSetterFirst
{
    private int _custom;
    public int Custom { get => _custom; set { _custom = value * 2; } }
    public FpImpureChild? Child { get; set; }
}

[NonParallelizable]
public sealed class FastPathNestedParameterizedCtorTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    private static T AssertFastPathParity<T>(
        T sample,
        XmlSerializerOptions? options = null,
        bool checkCoreReader = true,
        bool checkDeferred = true)
    {
        XmlSerializerOptions opts = options ?? new XmlSerializerOptions();
        opts.MakeReadOnly();

        byte[] utf8 = S.SerializeToUtf8Bytes(sample, opts);
        string xml = Encoding.UTF8.GetString(utf8);
        T oracle = S.Deserialize<T>(xml, opts)!;
        string canonical = S.Serialize(oracle, opts);

        // Iterations 0..3 cover both cold interpreted (iter 0) and warmed JIT compiled (iter 1..3).
        T? lastFast = default;
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(utf8, typeof(T), opts, rootInfo: null, out object? fastObj).ShouldBeTrue(                $"Expected ReflectionFastRead.TryDeserializeSpan to engage for {typeof(T).Name} on iteration {iter}.");
            lastFast = fastObj.ShouldBeAssignableTo<T>();
            S.Serialize(lastFast, opts).ShouldBe(canonical);
        }

        if (checkDeferred)
        {
            ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(utf8, typeof(T), opts, rootInfo: null, out object? defObj).ShouldBeTrue(                $"Expected ReflectionFastRead.TryDeserializeSpanInterpretedDeferred to engage for {typeof(T).Name}.");
            S.Serialize(defObj.ShouldBeAssignableTo<T>(), opts).ShouldBe(canonical);
        }

        if (checkCoreReader)
        {
            using var reader = opts.CreateReader(new StringReader(xml));
            ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(T), opts, rootInfo: null, out object? coreObj).ShouldBeTrue(                $"Expected ReflectionFastRead.TryDeserializeFromCoreReader to engage for {typeof(T).Name}.");
            S.Serialize(coreObj.ShouldBeAssignableTo<T>(), opts).ShouldBe(canonical);
        }

        return lastFast!;
    }

    [Test]
    public void Deep_positional_record_graph_engages_interpreted_compiled_deferred_and_CoreReader_fast_paths()
    {
        var line1 = new FpOrderLine("SKU-1", 2, 19.99m, ["fragile", "gift"]);
        var line2 = new FpOrderLine("SKU-2", 5, 4.50m, []);
        var line3 = new FpOrderLine("SKU-3", 1, 99.00m, ["vip"]);

        var order = new FpOrder(
            Id: "ORD-42",
            Customer: new FpCustomer("C-100", "Alice", new FpAddress("123 Main St", "Seattle", new FpGeo(47.6062, -122.3321))),
            Lines: [line1, line2],
            Backordered: [line3],
            BySku: new Dictionary<string, FpOrderLine>(StringComparer.Ordinal) { ["primary"] = line1, ["spare"] = line3 },
            Featured: [line2],
            Archived: new ReadOnlyCollection<FpOrderLine>([line1]),
            FrozenLines: ImmutableArray.Create(line1, line3),
            Flags: ImmutableArray.Create(10, 20, 30),
            FrozenBySku: new Dictionary<string, FpOrderLine>(StringComparer.Ordinal) { ["f1"] = line2 }.ToFrozenDictionary(),
            ImmutableBySku: ImmutableDictionary<string, FpOrderLine>.Empty.Add("i1", line3),
            Bonus: null)
        {
            Note = "leave at door",
            Priority = 3,
        };

        FpOrder parsed = AssertFastPathParity(order);
        parsed.Id.ShouldBe("ORD-42");
        parsed.Customer.Code.ShouldBe("C-100");
        parsed.Customer.Address.City.ShouldBe("Seattle");
        parsed.Customer.Address.Geo.Lat.ShouldBe(47.6062);
        parsed.Lines.Count.ShouldBe(2);
        parsed.Lines[0].Labels.ShouldBe(["fragile", "gift"]);
        (parsed.Backordered!).ShouldHaveSingleItem();
        parsed.BySku!["spare"].UnitPrice.ShouldBe(99.00m);
        (parsed.Featured!).ShouldHaveSingleItem();
        (parsed.Archived!).ShouldHaveSingleItem();
        parsed.FrozenLines.Length.ShouldBe(2);
        parsed.Flags.ToArray().ShouldBe([10, 20, 30]);
        parsed.FrozenBySku!["f1"].Sku.ShouldBe("SKU-2");
        parsed.ImmutableBySku!["i1"].Sku.ShouldBe("SKU-3");
        parsed.Bonus.ShouldBeNull();
        parsed.Note.ShouldBe("leave at door");
        parsed.Priority.ShouldBe(3);

        // Omitted optional nested objects, collections, and dictionaries + xsi:nil="true" on nullable nested record.
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();
        byte[] minimalXml = Encoding.UTF8.GetBytes(
            $"<FpOrder id=\"MIN-1\"><Customer code=\"C-1\"><Name>Bob</Name><Address><Street>1st</Street><City>NYC</City><Geo><Lat>1</Lat><Lon>2</Lon></Geo></Address></Customer><Lines /><Bonus xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /></FpOrder>");

        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(minimalXml, typeof(FpOrder), opts, null, out object? minObj).ShouldBeTrue();
            var min = minObj.ShouldBeOfType<FpOrder>();
            min.Id.ShouldBe("MIN-1");
            min.Lines.ShouldBeEmpty();
            min.Backordered.ShouldBeNull();
            min.BySku.ShouldBeNull();
            min.FrozenLines.IsDefault.ShouldBeTrue();
            min.Flags.IsDefault.ShouldBeTrue();
            min.Bonus.ShouldBeNull();
            min.Note.ShouldBeNull();
            min.Priority.ShouldBe(0);
        }

        // Ordinary parameterless parent holding parameterized child objects, lists, and dictionaries.
        var ordinaryParent = new FpOrdinaryParentWithParamChild
        {
            Title = "host",
            Primary = line1,
            Lines = [line1, line2],
            BySku = new Dictionary<string, FpOrderLine>(StringComparer.Ordinal) { ["k1"] = line3 },
        };
        FpOrdinaryParentWithParamChild parsedParent = AssertFastPathParity(ordinaryParent);
        parsedParent.Primary!.Sku.ShouldBe("SKU-1");
        parsedParent.Lines!.Count.ShouldBe(2);
        parsedParent.BySku!["k1"].Sku.ShouldBe("SKU-3");
    }

    [Test]
    public void Unwrapped_collections_and_custom_array_items_on_nested_parameterized_records_hit_fast_path()
    {
        var order = new FpUnwrappedOrder(
            Id: "INV-9",
            Lines:
            [
                new FpUnwrappedLine("L1", [new FpTag("t1"), new FpTag("t2")], ImmutableArray.Create(1, 2)),
                new FpUnwrappedLine("L2", [new FpTag("t3")], ImmutableArray.Create(3)),
            ],
            Catalog: [new FpTag("cat-a"), new FpTag("cat-b")])
        {
            Extras = ["x1", "x2"],
        };

        FpUnwrappedOrder parsed = AssertFastPathParity(order);
        parsed.Id.ShouldBe("INV-9");
        parsed.Lines.Count.ShouldBe(2);
        parsed.Lines[0].Tags.ShouldBe([new FpTag("t1"), new FpTag("t2")]);
        parsed.Lines[0].Numbers.ToArray().ShouldBe([1, 2]);
        parsed.Catalog.ShouldBe([new FpTag("cat-a"), new FpTag("cat-b")]);
        parsed.Extras.ShouldBe(["x1", "x2"]);
    }

    [Test]
    public void Sets_modern_collections_and_root_collections_or_dictionaries_of_records_hit_fast_path()
    {
        var item1 = new FpRecordItem("a", 1);
        var item2 = new FpRecordItem("b", 2);

        var container = new FpSetsContainer(
            HashItems: [item1, item2],
            FrozenItems: FrozenSet.ToFrozenSet([item1, item2]),
            ReadOnlyItems: new ReadOnlyCollection<FpRecordItem>([item1, item2]),
            ImmutableItems: ImmutableArray.Create(item1, item2));

        FpSetsContainer parsedContainer = AssertFastPathParity(container);
        parsedContainer.HashItems.Count.ShouldBe(2);
        parsedContainer.HashItems.ShouldContain(item1);
        parsedContainer.FrozenItems.Count.ShouldBe(2);
        ((IReadOnlySet<FpRecordItem>)parsedContainer.FrozenItems).ShouldContain(item2);
        parsedContainer.ReadOnlyItems.ShouldBe([item1, item2]);
        parsedContainer.ImmutableItems.ToArray().ShouldBe([item1, item2]);

        // Root collections & root dictionaries of positional records.
        AssertFastPathParity(new List<FpRecordItem> { item1, item2 }, checkCoreReader: false);
        AssertFastPathParity(new[] { item1, item2 }, checkCoreReader: false);
        AssertFastPathParity(new HashSet<FpRecordItem> { item1, item2 }, checkCoreReader: false);
        AssertFastPathParity(FrozenSet.ToFrozenSet([item1, item2]), checkCoreReader: false);
        AssertFastPathParity(new ReadOnlyCollection<FpRecordItem>([item1, item2]), checkCoreReader: false);
        AssertFastPathParity(ImmutableArray.Create(item1, item2), checkCoreReader: false);
        AssertFastPathParity(
            new Dictionary<string, FpRecordItem>(StringComparer.Ordinal) { ["k1"] = item1, ["k2"] = item2 },
            checkCoreReader: false);
        AssertFastPathParity(
            new Dictionary<string, FpRecordItem>(StringComparer.Ordinal) { ["k1"] = item1 }.ToFrozenDictionary(),
            checkCoreReader: false);
        AssertFastPathParity(
            ImmutableDictionary<string, FpRecordItem>.Empty.Add("k2", item2),
            checkCoreReader: false);

        // Purity: custom-equality HashSet/FrozenSet of parameterized items must execute 0 GetHashCode/Equals calls on malformed trailing XML!
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();
        FpCountingEqRecord.HashCalls = 0;
        FpCountingEqRecord.EqualsCalls = 0;
        byte[] badTrailing = "<FpCountingSetEnvelope><HashItems><Item><Key>a</Key><Value>1</Value></Item></HashItems><FrozenItems><Item><Key>b</Key><Value>2</Value></Item></FrozenItems><Trailing>not-an-int</Trailing></FpCountingSetEnvelope>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(badTrailing, typeof(FpCountingSetEnvelope), opts, null, out _).ShouldBeFalse();
        FpCountingEqRecord.HashCalls.ShouldBe(0);
        FpCountingEqRecord.EqualsCalls.ShouldBe(0);

        byte[] goodSetXml = "<FpCountingSetEnvelope><HashItems><Item><Key>a</Key><Value>1</Value></Item><Item><Key>a</Key><Value>9</Value></Item></HashItems><FrozenItems><Item><Key>b</Key><Value>2</Value></Item></FrozenItems><Trailing>7</Trailing></FpCountingSetEnvelope>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(goodSetXml, typeof(FpCountingSetEnvelope), opts, null, out object? goodSetObj).ShouldBeTrue();
        var goodSet = goodSetObj.ShouldBeOfType<FpCountingSetEnvelope>();
        (goodSet.HashItems!).ShouldHaveSingleItem();
        (goodSet.FrozenItems!).ShouldHaveSingleItem();
        goodSet.Trailing.ShouldBe(7);
        (FpCountingEqRecord.HashCalls > 0).ShouldBeTrue();
    }

    [Test]
    public void Marked_XmlConstructor_optional_defaults_XmlText_PreserveInitOnly_and_ApplyDefaultValuesOnRead_hit_fast_path()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        // 1. Private & public [XmlConstructor] + attributes + [XmlText] + non-default optional params omitted vs explicitly wire-zero/nil.
        var marked = FpMarkedHost.Create(
            new FpMarkedChild("M-1", 10, "explicit", 2.5, FpCtorMode.Normal) { PostNote = "wire-post" },
            FpMarkedTextChild.Create("en", "hello & world"));
        AssertFastPathParity(marked, opts);

        byte[] omittedOptionalXml = "<FpMarkedHost><Child code=\"M-2\" /><Caption lang=\"fr\">bonjour</Caption></FpMarkedHost>"u8.ToArray();
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(omittedOptionalXml, typeof(FpMarkedHost), opts, null, out object? obj).ShouldBeTrue();
            var host = obj.ShouldBeOfType<FpMarkedHost>();
            host.Child.Code.ShouldBe("M-2");
            host.Child.Count.ShouldBe(42);
            host.Child.Label.ShouldBe("abc");
            double.IsNaN(host.Child.Rate).ShouldBeTrue();
            host.Child.Mode.ShouldBe(FpCtorMode.Fast);
            host.Child.PostNote.ShouldBe("seeded-post");
            host.Caption.Lang.ShouldBe("fr");
            host.Caption.Body.ShouldBe("bonjour");
        }

        byte[] explicitZeroNilXml = Encoding.UTF8.GetBytes(
            $"<FpMarkedHost><Child code=\"M-3\"><Count>0</Count><Label xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /><Rate>0</Rate><Mode>Slow</Mode></Child><Caption lang=\"de\" /></FpMarkedHost>");
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(explicitZeroNilXml, typeof(FpMarkedHost), opts, null, out object? obj).ShouldBeTrue();
            var host = obj.ShouldBeOfType<FpMarkedHost>();
            host.Child.Count.ShouldBe(0);
            host.Child.Label.ShouldBeNull();
            host.Child.Rate.ShouldBe(0.0);
            host.Child.Mode.ShouldBe(FpCtorMode.Slow);
            host.Caption.Body.ShouldBe(string.Empty);
        }

        // 2. ApplyDefaultValuesOnRead = false vs true with [DefaultValue] on optional ctor params and post-ctor properties.
        byte[] emptyDefaultsXml = "<FpDefaultsHost><Child /></FpDefaultsHost>"u8.ToArray();
        var applyFalse = new XmlSerializerOptions { ApplyDefaultValuesOnRead = false };
        applyFalse.MakeReadOnly();
        var applyTrue = new XmlSerializerOptions { ApplyDefaultValuesOnRead = true };
        applyTrue.MakeReadOnly();

        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(emptyDefaultsXml, typeof(FpDefaultsHost), applyFalse, null, out object? offObj).ShouldBeTrue();
            var off = offObj.ShouldBeOfType<FpDefaultsHost>();
            off.Child.Count.ShouldBe(42);
            off.Child.Label.ShouldBe("ctor-label");
            off.Child.OverrideMe.ShouldBe(10);
            off.Child.Post.ShouldBe("init-post");

            ReflectionFastRead.TryDeserializeSpan(emptyDefaultsXml, typeof(FpDefaultsHost), applyTrue, null, out object? onObj).ShouldBeTrue();
            var on = onObj.ShouldBeOfType<FpDefaultsHost>();
            on.Child.Count.ShouldBe(42);
            on.Child.Label.ShouldBe("dv-label");
            on.Child.OverrideMe.ShouldBe(99);
            on.Child.Post.ShouldBe("dv-post");
        }

        // Explicit wire zero/nil MUST NOT be overwritten by [DefaultValue].
        byte[] explicitDefaultsXml = Encoding.UTF8.GetBytes(
            $"<FpDefaultsHost><Child><Label xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /><OverrideMe>0</OverrideMe><Post /></Child></FpDefaultsHost>");
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(explicitDefaultsXml, typeof(FpDefaultsHost), applyTrue, null, out object? expObj).ShouldBeTrue();
            var exp = expObj.ShouldBeOfType<FpDefaultsHost>();
            exp.Child.Label.ShouldBeNull();
            exp.Child.OverrideMe.ShouldBe(0);
            exp.Child.Post.ShouldBe(string.Empty);
        }

        // 3. PreserveInitOnlyPropertyDefaults = false vs true on nested parameterized records + C# required.
        byte[] initXml = "<FpInitHost><Child><Id>11</Id></Child></FpInitHost>"u8.ToArray();
        var legacyInitOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = false };
        legacyInitOpts.MakeReadOnly();
        var preserveInitOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };
        preserveInitOpts.MakeReadOnly();

        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(initXml, typeof(FpInitHost), legacyInitOpts, null, out object? legObj).ShouldBeTrue();
            var leg = legObj.ShouldBeOfType<FpInitHost>();
            leg.Child.Id.ShouldBe(11);
            leg.Child.SeededTags.ShouldBeNull();
            leg.Child.MutableNote.ShouldBe("kept-set");

            ReflectionFastRead.TryDeserializeSpan(initXml, typeof(FpInitHost), preserveInitOpts, null, out object? presObj).ShouldBeTrue();
            var pres = presObj.ShouldBeOfType<FpInitHost>();
            pres.Child.Id.ShouldBe(11);
            pres.Child.SeededTags.ShouldBe([new FpTag("seed")]);
            pres.Child.MutableNote.ShouldBe("kept-set");

            using var presReader = preserveInitOpts.CreateReader(new StringReader(Encoding.UTF8.GetString(initXml)));
            ReflectionFastRead.TryDeserializeFromCoreReader(presReader, typeof(FpInitHost), preserveInitOpts, null, out object? presCore).ShouldBeTrue();
            presCore.ShouldBeOfType<FpInitHost>().Child.SeededTags.ShouldBe([new FpTag("seed")]);
        }

        byte[] missingCSharpReq = "<FpCSharpRequiredHost><Child><Id>1</Id></Child></FpCSharpRequiredHost>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(missingCSharpReq, typeof(FpCSharpRequiredHost), preserveInitOpts, null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpCSharpRequiredHost>(missingCSharpReq, preserveInitOpts));

        byte[] fullCSharpReq = "<FpCSharpRequiredHost><Child><Id>1</Id><Tag><Name>ok</Name></Tag><Items><Item>5</Item></Items></Child></FpCSharpRequiredHost>"u8.ToArray();
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(fullCSharpReq, typeof(FpCSharpRequiredHost), preserveInitOpts, null, out object? reqObj).ShouldBeTrue();
            var req = reqObj.ShouldBeOfType<FpCSharpRequiredHost>();
            req.Child.Tag.Name.ShouldBe("ok");
            req.Child.Items.ShouldBe([5]);
            req.Child.SeededInit.ShouldBe("keep-me");
        }

        byte[] setsReqXml = "<FpSetsRequiredHost><Child><Id>2</Id><Tag><Name>req</Name></Tag><Numbers><Item>8</Item></Numbers></Child></FpSetsRequiredHost>"u8.ToArray();
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(setsReqXml, typeof(FpSetsRequiredHost), legacyInitOpts, null, out object? srObj).ShouldBeTrue();
            var sr = srObj.ShouldBeOfType<FpSetsRequiredHost>();
            sr.Child.Id.ShouldBe(2);
            sr.Child.Tag.Name.ShouldBe("req");
            sr.Child.Numbers.ShouldBe([8]);
        }
    }

    [Test]
    public void Options_Order_CaseInsensitive_Disallow_WhenReading_Quotas_and_Error_Parity_hold_on_fast_path()
    {
        // 1. [XmlPropertyOrder] (ordered & out-of-order XML)
        var ordered = new FpOrderedHost(new FpOrderedChild("third", 1, new FpTag("second")), "title");
        AssertFastPathParity(ordered);
        byte[] shuffledOrder = "<FpOrderedHost><Child><Third>t</Third><Second><Name>s</Name></Second><First>7</First></Child><Title>hi</Title></FpOrderedHost>"u8.ToArray();
        var defaultOpts = new XmlSerializerOptions();
        defaultOpts.MakeReadOnly();
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(shuffledOrder, typeof(FpOrderedHost), defaultOpts, null, out object? shObj).ShouldBeTrue();
            var sh = shObj.ShouldBeOfType<FpOrderedHost>();
            sh.Child.First.ShouldBe(7);
            sh.Child.Second.Name.ShouldBe("s");
            sh.Child.Third.ShouldBe("t");
        }

        // 2. PropertyNameCaseInsensitive = true
        var ciOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        ciOpts.MakeReadOnly();
        byte[] mixedCaseXml = "<FpStrictNestedHost><cHiLd K=\"key-1\"><vAlUe>val-1</vAlUe></cHiLd></FpStrictNestedHost>"u8.ToArray();
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(mixedCaseXml, typeof(FpStrictNestedHost), ciOpts, null, out object? ciObj).ShouldBeTrue();
            var ci = ciObj.ShouldBeOfType<FpStrictNestedHost>();
            ci.Child.Key.ShouldBe("key-1");
            ci.Child.Value.ShouldBe("val-1");
        }

        // 3. UnmappedMemberHandling.Disallow (both global option and nested attribute)
        var disallowOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        disallowOpts.MakeReadOnly();
        byte[] validStrictXml = "<FpStrictNestedHost><Child k=\"k1\"><Value>v1</Value></Child></FpStrictNestedHost>"u8.ToArray();
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(validStrictXml, typeof(FpStrictNestedHost), defaultOpts, null, out object? sObj).ShouldBeTrue();
            sObj.ShouldBeOfType<FpStrictNestedHost>().Child.Value.ShouldBe("v1");
            ReflectionFastRead.TryDeserializeSpan(validStrictXml, typeof(FpStrictNestedHost), disallowOpts, null, out _).ShouldBeTrue();
        }
        foreach (byte[] badUnmapped in new[]
        {
            "<FpStrictNestedHost><Child k=\"k1\" extra=\"1\"><Value>v1</Value></Child></FpStrictNestedHost>"u8.ToArray(),
            "<FpStrictNestedHost><Child k=\"k1\"><Value>v1</Value><Unknown /></Child></FpStrictNestedHost>"u8.ToArray(),
        })
        {
            ReflectionFastRead.TryDeserializeSpan(badUnmapped, typeof(FpStrictNestedHost), defaultOpts, null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpStrictNestedHost>(badUnmapped, defaultOpts));
        }

        // 4. [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] on nested parameterized record (even under Disallow!)
        byte[] whenReadingXml = "<FpWhenReadingHost><Child skipAttr=\"not-an-int\"><Name>n</Name><Tag><Name>t</Name></Tag><IgnoredElem unknown=\"ok\"><Nested>bad-int</Nested></IgnoredElem><SkipItem>a</SkipItem><SkipItem>b</SkipItem><Kept>wire</Kept></Child></FpWhenReadingHost>"u8.ToArray();
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(whenReadingXml, typeof(FpWhenReadingHost), disallowOpts, null, out object? wrObj).ShouldBeTrue();
            var wr = wrObj.ShouldBeOfType<FpWhenReadingHost>();
            wr.Child.Name.ShouldBe("n");
            wr.Child.Tag.Name.ShouldBe("t");
            wr.Child.IgnoredAttr.ShouldBe(123);
            wr.Child.IgnoredElem.ShouldBe(456);
            wr.Child.IgnoredUnwrapped.ShouldBe(["keep"]);
            wr.Child.Kept.ShouldBe("wire");

            ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(whenReadingXml, typeof(FpWhenReadingHost), disallowOpts, null, out _).ShouldBeTrue();

            using var wrCore = defaultOpts.CreateReader(new StringReader(Encoding.UTF8.GetString(whenReadingXml)));
            ReflectionFastRead.TryDeserializeFromCoreReader(wrCore, typeof(FpWhenReadingHost), defaultOpts, null, out object? wrCoreObj).ShouldBeTrue();
            wrCoreObj.ShouldBeOfType<FpWhenReadingHost>().Child.IgnoredElem.ShouldBe(456);
        }

        // Duplicate non-unwrapped WhenReading element MUST still fail!
        byte[] dupWhenReadingXml = "<FpWhenReadingHost><Child><Name>n</Name><Tag><Name>t</Name></Tag><IgnoredElem>1</IgnoredElem><IgnoredElem>2</IgnoredElem></Child></FpWhenReadingHost>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(dupWhenReadingXml, typeof(FpWhenReadingHost), defaultOpts, null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpWhenReadingHost>(dupWhenReadingXml, defaultOpts));

        // 5. RespectRequiredConstructorParameters, RespectNullableAnnotations, invalid xsi:nil on value type, duplicate element/attribute
        var reqCtorOpts = new XmlSerializerOptions { RespectRequiredConstructorParameters = true };
        reqCtorOpts.MakeReadOnly();
        var nullableOpts = new XmlSerializerOptions { RespectNullableAnnotations = true };
        nullableOpts.MakeReadOnly();

        byte[] validReqXml = "<FpNullableAndReqHost><Child><Name>ok</Name><RequiredTag><Name>rt</Name></RequiredTag><Count>3</Count><Flags><Item>1</Item></Flags></Child></FpNullableAndReqHost>"u8.ToArray();
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(validReqXml, typeof(FpNullableAndReqHost), reqCtorOpts, null, out object? okReq).ShouldBeTrue();
            okReq.ShouldBeOfType<FpNullableAndReqHost>().Child.OptionalTag.ShouldBeNull();
            ReflectionFastRead.TryDeserializeSpan(validReqXml, typeof(FpNullableAndReqHost), nullableOpts, null, out _).ShouldBeTrue();
        }

        byte[] missingReqParam = "<FpNullableAndReqHost><Child><Name>ok</Name><Count>3</Count><Flags /></Child></FpNullableAndReqHost>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(missingReqParam, typeof(FpNullableAndReqHost), reqCtorOpts, null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpNullableAndReqHost>(missingReqParam, reqCtorOpts));
        using (var reqCore = reqCtorOpts.CreateReader(new StringReader(Encoding.UTF8.GetString(missingReqParam))))
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReflectionFastRead.TryDeserializeFromCoreReader(reqCore, typeof(FpNullableAndReqHost), reqCtorOpts, null, out _));

        byte[] nilNonNullRef = Encoding.UTF8.GetBytes($"<FpNullableAndReqHost><Child><Name>ok</Name><RequiredTag xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /><Count>3</Count><Flags /></Child></FpNullableAndReqHost>");
        ReflectionFastRead.TryDeserializeSpan(nilNonNullRef, typeof(FpNullableAndReqHost), nullableOpts, null, out _).ShouldBeFalse();
        ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(nilNonNullRef, typeof(FpNullableAndReqHost), nullableOpts, null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpNullableAndReqHost>(nilNonNullRef, nullableOpts));
        // Without RespectNullableAnnotations, xsi:nil on reference param succeeds on fast path!
        ReflectionFastRead.TryDeserializeSpan(nilNonNullRef, typeof(FpNullableAndReqHost), defaultOpts, null, out object? allowNilObj).ShouldBeTrue();
        allowNilObj.ShouldBeOfType<FpNullableAndReqHost>().Child.RequiredTag.ShouldBeNull();

        // Non-nullable value type (int and ImmutableArray<int>) with xsi:nil="true" ALWAYS fails!
        foreach (byte[] badNilVal in new[]
        {
            Encoding.UTF8.GetBytes($"<FpNullableAndReqHost><Child><Name>ok</Name><RequiredTag><Name>t</Name></RequiredTag><Count xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /><Flags /></Child></FpNullableAndReqHost>"),
            Encoding.UTF8.GetBytes($"<FpNullableAndReqHost><Child><Name>ok</Name><RequiredTag><Name>t</Name></RequiredTag><Count>1</Count><Flags xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /></Child></FpNullableAndReqHost>"),
        })
        {
            ReflectionFastRead.TryDeserializeSpan(badNilVal, typeof(FpNullableAndReqHost), defaultOpts, null, out _).ShouldBeFalse();
            ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(badNilVal, typeof(FpNullableAndReqHost), defaultOpts, null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpNullableAndReqHost>(badNilVal, defaultOpts));
        }

        // Duplicate element and duplicate attribute
        byte[] dupElem = "<FpNullableAndReqHost><Child><Name>a</Name><Name>b</Name><RequiredTag><Name>t</Name></RequiredTag><Count>1</Count><Flags /></Child></FpNullableAndReqHost>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(dupElem, typeof(FpNullableAndReqHost), defaultOpts, null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpNullableAndReqHost>(dupElem, defaultOpts));

        byte[] dupAttr = "<FpStrictNestedHost><Child k=\"1\" k=\"2\"><Value>v</Value></Child></FpStrictNestedHost>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(dupAttr, typeof(FpStrictNestedHost), defaultOpts, null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpStrictNestedHost>(dupAttr, defaultOpts));

        // 6. MaxCharactersInDocument and MaxCharactersFromEntities quotas
        var tightDocOpts = new XmlSerializerOptions { MaxCharactersInDocument = validReqXml.Length - 1 };
        tightDocOpts.MakeReadOnly();
        ReflectionFastRead.TryDeserializeSpan(validReqXml, typeof(FpNullableAndReqHost), tightDocOpts, null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpNullableAndReqHost>(validReqXml, tightDocOpts));

        byte[] dtdEntityXml = "<!DOCTYPE FpStrictNestedHost [<!ENTITY big '12345678'>]><FpStrictNestedHost><Child k=\"k\"><Value>&big;</Value></Child></FpStrictNestedHost>"u8.ToArray();
        var tightEntityOpts = new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 4 };
        tightEntityOpts.MakeReadOnly();
        ReflectionFastRead.TryDeserializeSpan(dtdEntityXml, typeof(FpStrictNestedHost), tightEntityOpts, null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpStrictNestedHost>(dtdEntityXml, tightEntityOpts));

        var relaxedEntityOpts = new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 64 };
        relaxedEntityOpts.MakeReadOnly();
        S.Deserialize<FpStrictNestedHost>(dtdEntityXml, relaxedEntityOpts)!.Child.Value.ShouldBe("12345678");
    }

    [Test]
    public void Leaf_XmlConverter_on_nested_parameterized_record_preserves_single_execution_purity()
    {
        var converter = new FpCountingLeafTokenConverter();
        var opts = new XmlSerializerOptions();
        opts.Converters.Add(converter);
        opts.MakeReadOnly();

        var sample = new FpLeafConverterHost(
            new FpLeafConverterChild("leaf", new FpLeafToken(77)) { PostToken = new FpLeafToken(88) },
            Trailing: 9);
        byte[] validBytes = S.SerializeToUtf8Bytes(sample, opts);

        // Valid XML engages fast path directly and invokes converter once per leaf member (2 total: CtorToken + PostToken).
        converter.ReadCount = 0;
        ReflectionFastRead.TryDeserializeSpan(validBytes, typeof(FpLeafConverterHost), opts, null, out object? obj).ShouldBeTrue();
        var parsed = obj.ShouldBeOfType<FpLeafConverterHost>();
        parsed.Child.Name.ShouldBe("leaf");
        parsed.Child.CtorToken.Code.ShouldBe(77);
        parsed.Child.PostToken.Code.ShouldBe(88);
        parsed.Trailing.ShouldBe(9);
        converter.ReadCount.ShouldBe(2);

        // allowLeafConverters = false gate declines cleanly with 0 converter invocations.
        converter.ReadCount = 0;
        ReflectionFastRead.TryDeserializeSpan(validBytes, typeof(FpLeafConverterHost), opts, null, out _, allowLeafConverters: false).ShouldBeFalse();
        converter.ReadCount.ShouldBe(0);

        // Malformed trailing XML MUST invoke converter 0 times on fast-path decline!
        byte[] trailingGarbage = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(validBytes) + "<Garbage/>");
        converter.ReadCount = 0;
        ReflectionFastRead.TryDeserializeSpan(trailingGarbage, typeof(FpLeafConverterHost), opts, null, out _).ShouldBeFalse();
        converter.ReadCount.ShouldBe(0);

        // Public Deserialize fallback executes converter at most once per element (never double-executes).
        converter.ReadCount = 0;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpLeafConverterHost>(trailingGarbage, opts));
        converter.ReadCount.ShouldBe(2);

        // Bad trailing scalar element before document end: 0 converter calls on fast-path decline!
        byte[] badTrailingScalar = "<FpLeafConverterHost><Child><Name>leaf</Name><CtorToken>77</CtorToken><PostToken>88</PostToken></Child><Trailing>not-an-int</Trailing></FpLeafConverterHost>"u8.ToArray();
        converter.ReadCount = 0;
        ReflectionFastRead.TryDeserializeSpan(badTrailingScalar, typeof(FpLeafConverterHost), opts, null, out _).ShouldBeFalse();
        converter.ReadCount.ShouldBe(0);
    }

    [Test]
    public void Side_effecting_constructors_and_setters_execute_zero_times_on_malformed_XML_and_once_on_valid_XML()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        byte[] validXml = Encoding.UTF8.GetBytes(
            "<FpImpureHost>" +
                "<Primary><Name>p1</Name><Tag><Name>tp</Name></Tag><Extra>ep</Extra></Primary>" +
                "<Items><Item><Name>i1</Name><Tag><Name>ti</Name></Tag><Extra>ei</Extra></Item></Items>" +
                "<ByKey><Entry key=\"k\"><Value><Name>d1</Name><Tag><Name>td</Name></Tag><Extra>ed</Extra></Value></Entry></ByKey>" +
                "<Tail>5</Tail>" +
            "</FpImpureHost>");

        // 1. Valid XML hits fast path directly, executing each ctor and setter ONCE in exact XML document/encounter order.
        FpImpureChild.Trace.Clear();
        ReflectionFastRead.TryDeserializeSpan(validXml, typeof(FpImpureHost), opts, null, out object? obj).ShouldBeTrue();
        var host = obj.ShouldBeOfType<FpImpureHost>();
        host.Primary.Name.ShouldBe("p1");
        host.Primary.Extra.ShouldBe("ep");
        host.Items[0].Name.ShouldBe("i1");
        host.ByKey["k"].Name.ShouldBe("d1");
        host.Tail.ShouldBe(5);
        NUnit.Framework.Assert.That(FpImpureChild.Trace, Is.EqualTo([
                "child-ctor:p1:tp", "child-set:ep",
                "child-ctor:i1:ti", "child-set:ei",
                "child-ctor:d1:td", "child-set:ed",
                "host-ctor:p1", "host-set:5",
            ]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        // 2. Malformed trailing XML, bad sibling scalar, duplicate member, missing required ctor param, and Disallow:
        //    ZERO constructor calls and ZERO setter calls on fast-path decline!
        byte[] trailingGarbage = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(validXml) + "<Extra/>");
        byte[] badTail =
            "<FpImpureHost><Primary><Name>p1</Name><Tag><Name>tp</Name></Tag><Extra>ep</Extra></Primary><Items /><ByKey /><Tail>bad</Tail></FpImpureHost>"u8.ToArray();
        byte[] dupChild =
            "<FpImpureHost><Primary><Name>p1</Name><Name>p2</Name><Tag><Name>tp</Name></Tag></Primary><Items /><ByKey /></FpImpureHost>"u8.ToArray();

        foreach (byte[] bad in new[] { trailingGarbage, badTail, dupChild })
        {
            FpImpureChild.Trace.Clear();
            ReflectionFastRead.TryDeserializeSpan(bad, typeof(FpImpureHost), opts, null, out _).ShouldBeFalse();
            FpImpureChild.Trace.ShouldBeEmpty();

            ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(bad, typeof(FpImpureHost), opts, null, out _).ShouldBeFalse();
            FpImpureChild.Trace.ShouldBeEmpty();
        }

        // Public Deserialize on trailing garbage runs fallback only once (child ctors called once each, never twice!).
        FpImpureChild.Trace.Clear();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpImpureHost>(trailingGarbage, opts));
        FpImpureChild.Trace.Count(static e => string.Equals(e, "child-ctor:p1:tp", StringComparison.Ordinal)).ShouldBe(1);
        FpImpureChild.Trace.Count(static e => string.Equals(e, "child-set:ep", StringComparison.Ordinal)).ShouldBe(1);
        (FpImpureChild.Trace.Count(static e => string.Equals(e, "host-ctor:p1", StringComparison.Ordinal)) <= 1).ShouldBeTrue();
    }

    [Test]
    public void Self_referential_and_mutually_recursive_parameterized_records_hit_fast_path_and_enforce_MaxDepth()
    {
        var tree = new FpTreeNode(
            "root",
            new FpTreeNode("L1", new FpTreeNode("L2")),
            [new FpTreeNode("C1", null, [new FpTreeNode("C1a")]), new FpTreeNode("C2")]);

        FpTreeNode parsedTree = AssertFastPathParity(tree);
        parsedTree.Child!.Child!.Name.ShouldBe("L2");
        parsedTree.Children![0].Children![0].Name.ShouldBe("C1a");

        var mutual = new FpMutualA("a1", new FpMutualB("b1", new FpMutualA("a2", null)));
        FpMutualA parsedMutual = AssertFastPathParity(mutual);
        parsedMutual.B!.A!.Name.ShouldBe("a2");
        parsedMutual.B.A.B.ShouldBeNull();

        var dictTree = new FpDictNode(
            "root",
            new Dictionary<string, FpDictNode>(StringComparer.Ordinal)
            {
                ["branch"] = new FpDictNode("leaf", null),
            });
        FpDictNode parsedDictTree = AssertFastPathParity(dictTree);
        parsedDictTree.Map!["branch"].Name.ShouldBe("leaf");

        // MaxDepth enforcement on cyclic parameterized record (both FastXmlReader and CoreXmlReader!).
        var deepTree = new FpTreeNode("d0", new FpTreeNode("d1", new FpTreeNode("d2", new FpTreeNode("d3"))));
        byte[] deepBytes = S.SerializeToUtf8Bytes(deepTree);
        string deepXml = Encoding.UTF8.GetString(deepBytes);

        var shallowOpts = new XmlSerializerOptions { MaxDepth = 3 };
        shallowOpts.MakeReadOnly();
        ReflectionFastRead.TryDeserializeSpan(deepBytes, typeof(FpTreeNode), shallowOpts, null, out _).ShouldBeFalse();
        ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(deepBytes, typeof(FpTreeNode), shallowOpts, null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpTreeNode>(deepBytes, shallowOpts));
        using (var deepCore = new XmlSerializerOptions { MaxDepth = 64 }.CreateReader(new StringReader(deepXml)))
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReflectionFastRead.TryDeserializeFromCoreReader(deepCore, typeof(FpTreeNode), shallowOpts, null, out _));

        // Exact sufficient depth succeeds on fast path!
        var sufficientOpts = new XmlSerializerOptions { MaxDepth = 6 };
        sufficientOpts.MakeReadOnly();
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(deepBytes, typeof(FpTreeNode), sufficientOpts, null, out object? okDeep).ShouldBeTrue();
            okDeep.ShouldBeOfType<FpTreeNode>().Child!.Child!.Child!.Name.ShouldBe("d3");
        }

        // Impure cyclic record: exceeding MaxDepth invokes 0 constructors on fast-path decline!
        FpImpureTreeNode.Created = 0;
        byte[] deepImpure = "<FpImpureTreeNode><Name>0</Name><Child><Name>1</Name><Child><Name>2</Name><Child><Name>3</Name></Child></Child></Child></FpImpureTreeNode>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(deepImpure, typeof(FpImpureTreeNode), shallowOpts, null, out _).ShouldBeFalse();
        FpImpureTreeNode.Created.ShouldBe(0);

        ReflectionFastRead.TryDeserializeSpan(deepImpure, typeof(FpImpureTreeNode), sufficientOpts, null, out object? okImpure).ShouldBeTrue();
        okImpure.ShouldBeOfType<FpImpureTreeNode>().Child!.Child!.Child!.Name.ShouldBe("3");
        FpImpureTreeNode.Created.ShouldBe(4);

        // Mutual cycle with one pure and one impure record propagates deferred materialization in BOTH root entry directions!
        var mutualOpts = new XmlSerializerOptions();
        mutualOpts.MakeReadOnly();
        FpMutualImpureB.Created = 0;
        byte[] badMutualFromPure = "<FpMutualPureA><Name>a1</Name><B><Name>b1</Name><A><Name>a2</Name></A></B></FpMutualPureA><Trailing/>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(badMutualFromPure, typeof(FpMutualPureA), mutualOpts, null, out _).ShouldBeFalse();
        FpMutualImpureB.Created.ShouldBe(0);

        byte[] badMutualFromImpure = "<FpMutualImpureB><Name>b1</Name><A><Name>a1</Name><B><Name>b2</Name></B></A></FpMutualImpureB><Trailing/>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(badMutualFromImpure, typeof(FpMutualImpureB), mutualOpts, null, out _).ShouldBeFalse();
        FpMutualImpureB.Created.ShouldBe(0);

        byte[] goodMutualFromPure = "<FpMutualPureA><Name>a1</Name><B><Name>b1</Name><A><Name>a2</Name></A></B></FpMutualPureA>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(goodMutualFromPure, typeof(FpMutualPureA), mutualOpts, null, out object? goodMutObj).ShouldBeTrue();
        goodMutObj.ShouldBeOfType<FpMutualPureA>().B!.A!.Name.ShouldBe("a2");
        FpMutualImpureB.Created.ShouldBe(1);

        // Dictionary<string, List<Record>> (CollectionDictionary) as a constructor parameter!
        var grouped = new FpCollectionDictRecord(new Dictionary<string, List<FpOrderLine>>(StringComparer.Ordinal)
        {
            ["east"] = [new FpOrderLine("E-1", 2, 5.0m, ["fast"]), new FpOrderLine("E-2", 1, 9.5m, [])],
            ["west"] = [new FpOrderLine("W-1", 4, 3.25m, ["bulk"])],
        });
        FpCollectionDictRecord parsedGrouped = AssertFastPathParity(grouped);
        parsedGrouped.Grouped["east"].Count.ShouldBe(2);
        parsedGrouped.Grouped["west"][0].Sku.ShouldBe("W-1");

        // Verify pure nested positional records actually compile a JIT DynamicMethod reader after warm-up!
        if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
        {
            var jitOpts = new XmlSerializerOptions();
            jitOpts.MakeReadOnly();
            byte[] treeBytes = S.SerializeToUtf8Bytes(tree, jitOpts);
            for (int i = 0; i < 4; i++)
                ReflectionFastRead.TryDeserializeSpan(treeBytes, typeof(FpTreeNode), jitOpts, null, out _).ShouldBeTrue();

            var treeInfo = jitOpts.GetTypeInfo(typeof(FpTreeNode));
            var plan = Volatile.Read(ref treeInfo.FastReadPlan).ShouldBeOfType<ReflectionFastRead.FastReadPlan>();
            plan.RequiresDeferredMaterialization.ShouldBeFalse();
            plan.CompiledReader.ShouldNotBeNull();

            byte[] groupedBytes = S.SerializeToUtf8Bytes(grouped, jitOpts);
            for (int i = 0; i < 4; i++)
                ReflectionFastRead.TryDeserializeSpan(groupedBytes, typeof(FpCollectionDictRecord), jitOpts, null, out _).ShouldBeTrue();
            var groupedInfo = jitOpts.GetTypeInfo(typeof(FpCollectionDictRecord));
            var groupedPlan = Volatile.Read(ref groupedInfo.FastReadPlan).ShouldBeOfType<ReflectionFastRead.FastReadPlan>();
            groupedPlan.RequiresDeferredMaterialization.ShouldBeFalse();
            groupedPlan.CompiledReader.ShouldNotBeNull();
        }
    }

    [Test]
    public void Options_scoped_root_collections_and_dictionaries_reuse_single_plan_without_leaking_cache_entries()
    {
        // 1. PreserveInitOnlyPropertyDefaults = true on List<FpInitChild> and Dictionary<string, FpInitChild>
        var preserveOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };
        preserveOpts.MakeReadOnly();

        byte[] listInitXml = "<List><Item><Id>1</Id></Item><Item><Id>2</Id></Item></List>"u8.ToArray();
        byte[] dictInitXml = "<Dictionary><Entry key=\"a\"><Value><Id>10</Id></Value></Entry></Dictionary>"u8.ToArray();

        ReflectionFastRead.FastRootReadEntry? firstListEntry = null;
        ReflectionFastRead.FastRootReadEntry? firstDictEntry = null;
        for (int i = 0; i < 20; i++)
        {
            ReflectionFastRead.TryDeserializeSpan(listInitXml, typeof(List<FpInitChild>), preserveOpts, null, out object? listObj).ShouldBeTrue();
            var list = listObj.ShouldBeOfType<List<FpInitChild>>();
            list.Count.ShouldBe(2);
            list[0].SeededTags.ShouldBe([new FpTag("seed")]);

            ReflectionFastRead.TryDeserializeSpan(dictInitXml, typeof(Dictionary<string, FpInitChild>), preserveOpts, null, out object? dictObj).ShouldBeTrue();
            var dict = dictObj.ShouldBeOfType<Dictionary<string, FpInitChild>>();
            dict["a"].Id.ShouldBe(10);
            dict["a"].SeededTags.ShouldBe([new FpTag("seed")]);

            var curListEntry = ReflectionFastRead.TryGetCachedOptionsScopedRootEntryForTest(preserveOpts, typeof(List<FpInitChild>));
            var curDictEntry = ReflectionFastRead.TryGetCachedOptionsScopedRootEntryForTest(preserveOpts, typeof(Dictionary<string, FpInitChild>));
            curListEntry.ShouldNotBeNull();
            curDictEntry.ShouldNotBeNull();
            firstListEntry ??= curListEntry;
            firstDictEntry ??= curDictEntry;
            curListEntry.ShouldBeSameAs(firstListEntry);
            curDictEntry.ShouldBeSameAs(firstDictEntry);
            curListEntry.Prop.ChildPlan.ShouldBeSameAs(firstListEntry.Prop.ChildPlan);
            curDictEntry.Prop.ChildPlan.ShouldBeSameAs(firstDictEntry.Prop.ChildPlan);
        }

        // Zero ephemeral XmlTypeInfo entries leaked into s_optionsScopedReadPlans; root cache bounded to exactly 2 entries!
        ReflectionFastRead.GetOptionsScopedPlanCacheCountForTest(preserveOpts).ShouldBe(0);
        ReflectionFastRead.GetOptionsScopedRootCacheCountForTest(preserveOpts).ShouldBe(2);

        // 2. UseCollectionPropertyNameAsItemName = true on compiled-eligible Dictionary<string, FpRecordItem> and List<FpRecordItem>
        var propItemOpts = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true };
        propItemOpts.MakeReadOnly();

        byte[] dictRecXml = "<Dictionary><Entry key=\"k1\"><Value><Key>a</Key><Value>7</Value></Value></Entry></Dictionary>"u8.ToArray();
        byte[] listRecXml = "<List><Item><Key>b</Key><Value>8</Value></Item></List>"u8.ToArray();

        ReflectionFastRead.FastRootReadEntry? firstRecDictEntry = null;
        ReflectionFastRead.CompiledObjectReader? firstCompiled = null;
        for (int i = 0; i < 20; i++)
        {
            ReflectionFastRead.TryDeserializeSpan(dictRecXml, typeof(Dictionary<string, FpRecordItem>), propItemOpts, null, out object? dObj).ShouldBeTrue();
            dObj.ShouldBeOfType<Dictionary<string, FpRecordItem>>()["k1"].Value.ShouldBe(7);

            ReflectionFastRead.TryDeserializeSpan(listRecXml, typeof(List<FpRecordItem>), propItemOpts, null, out object? lObj).ShouldBeTrue();
            lObj.ShouldBeOfType<List<FpRecordItem>>()[0].Value.ShouldBe(8);

            var curEntry = ReflectionFastRead.TryGetCachedOptionsScopedRootEntryForTest(propItemOpts, typeof(Dictionary<string, FpRecordItem>));
            curEntry.ShouldNotBeNull();
            firstRecDictEntry ??= curEntry;
            curEntry.ShouldBeSameAs(firstRecDictEntry);
            if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
            {
                (curEntry.Prop.ChildPlan?.CompiledReader).ShouldNotBeNull();
                firstCompiled ??= curEntry.Prop.ChildPlan!.CompiledReader;
                curEntry.Prop.ChildPlan!.CompiledReader.ShouldBeSameAs(firstCompiled);
            }
        }

        ReflectionFastRead.GetOptionsScopedPlanCacheCountForTest(propItemOpts).ShouldBe(0);
        ReflectionFastRead.GetOptionsScopedRootCacheCountForTest(propItemOpts).ShouldBe(2);

        // 3. Even with a mutable (not ReadOnly) options instance called directly, s_optionsScopedReadPlans stays at 0!
        var mutableOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };
        for (int i = 0; i < 5; i++)
            ReflectionFastRead.TryDeserializeSpan(listInitXml, typeof(List<FpInitChild>), mutableOpts, null, out _).ShouldBeTrue();
        ReflectionFastRead.GetOptionsScopedPlanCacheCountForTest(mutableOpts).ShouldBe(0);
    }

    [Test]
    public void Deferred_materialization_preserves_exact_XML_encounter_order_for_interleaved_unwrapped_nested_collections()
    {
        var conv = new FpOrderTraceConverter();
        var fastOpts = new XmlSerializerOptions();
        fastOpts.Converters.Add(conv);
        fastOpts.MakeReadOnly();

        // Oracle options force general XmlSerializer.Read.cs via AllowDtd = true (fast path declines AllowDtd = true).
        var oracleOpts = new XmlSerializerOptions { AllowDtd = true };
        oracleOpts.Converters.Add(conv);
        oracleOpts.MakeReadOnly();

        const string paramXml =
            "<FpInterleavedParamHost>" +
                "<Item><Name>i1</Name></Item>" +
                "<Mid><Name>m1</Name></Mid>" +
                "<Item><Name>i2</Name></Item>" +
                "<Tok>7</Tok>" +
                "<Num>10</Num>" +
                "<Other><Name>o1</Name></Other>" +
                "<Item><Name>i3</Name></Item>" +
                "<Num>20</Num>" +
            "</FpInterleavedParamHost>";
        byte[] paramBytes = Encoding.UTF8.GetBytes(paramXml);

        // 1. Parameterized host: exact trace parity between general engine, TryDeserializeSpan, and TryDeserializeSpanInterpretedDeferred!
        FpOrderTraceChild.Trace.Clear();
        var oracleParam = S.Deserialize<FpInterleavedParamHost>(paramXml, oracleOpts)!;
        string[] expectedParamTrace = [.. FpOrderTraceChild.Trace];
        NUnit.Framework.Assert.That(expectedParamTrace, Is.EqualTo(["ctor:i1", "ctor:m1", "ctor:i2", "conv:7", "ctor:o1", "ctor:i3", "host-ctor:items=3", "set-mid:m1", "set-tok:7", "set-nums:2", "set-others:1"]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(oracleParam.Items.Select(static x => x.Name), Is.EqualTo(["i1", "i2", "i3"]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        FpOrderTraceChild.Trace.Clear();
        ReflectionFastRead.TryDeserializeSpan(paramBytes, typeof(FpInterleavedParamHost), fastOpts, null, out object? fastParamObj).ShouldBeTrue();
        var fastParam = fastParamObj.ShouldBeOfType<FpInterleavedParamHost>();
        NUnit.Framework.Assert.That(FpOrderTraceChild.Trace, Is.EqualTo(expectedParamTrace).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(fastParam.Items.Select(static x => x.Name), Is.EqualTo(["i1", "i2", "i3"]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        fastParam.Nums.ShouldBe([10, 20]);
        NUnit.Framework.Assert.That(fastParam.Others!.Select(static x => x.Name), Is.EqualTo(["o1"]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        FpOrderTraceChild.Trace.Clear();
        ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(paramBytes, typeof(FpInterleavedParamHost), fastOpts, null, out _).ShouldBeTrue();
        NUnit.Framework.Assert.That(FpOrderTraceChild.Trace, Is.EqualTo(expectedParamTrace).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        // Malformed trailing XML: ZERO trace events on fast-path decline!
        byte[] badParamBytes = Encoding.UTF8.GetBytes(paramXml + "<Garbage/>");
        FpOrderTraceChild.Trace.Clear();
        ReflectionFastRead.TryDeserializeSpan(badParamBytes, typeof(FpInterleavedParamHost), fastOpts, null, out _).ShouldBeFalse();
        FpOrderTraceChild.Trace.ShouldBeEmpty();

        // Exception-order parity: throw inside <Mid> after <Item>i1</Item> stops before <Item>i2</Item> and <Tok>7</Tok>!
        byte[] boomParamBytes =
            "<FpInterleavedParamHost><Item><Name>i1</Name></Item><Mid><Name>BOOM</Name></Mid><Item><Name>i2</Name></Item><Tok>7</Tok></FpInterleavedParamHost>"u8.ToArray();
        FpOrderTraceChild.Trace.Clear();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize<FpInterleavedParamHost>(boomParamBytes, oracleOpts));
        string[] expectedBoomTrace = [.. FpOrderTraceChild.Trace];
        NUnit.Framework.Assert.That(expectedBoomTrace, Is.EqualTo(["ctor:i1", "ctor:BOOM"]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        FpOrderTraceChild.Trace.Clear();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ReflectionFastRead.TryDeserializeSpan(boomParamBytes, typeof(FpInterleavedParamHost), fastOpts, null, out _));
        NUnit.Framework.Assert.That(FpOrderTraceChild.Trace, Is.EqualTo(expectedBoomTrace).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        // 2. Parameterless host via deferred AOT path: exact trace parity with XmlSerializer.Read.cs!
        const string plainXml =
            "<FpInterleavedPlainHost>" +
                "<Item><Name>i1</Name></Item>" +
                "<Mid><Name>m1</Name></Mid>" +
                "<Item><Name>i2</Name></Item>" +
                "<Tok>7</Tok>" +
                "<Num>10</Num>" +
                "<Other><Name>o1</Name></Other>" +
                "<Item><Name>i3</Name></Item>" +
            "</FpInterleavedPlainHost>";
        byte[] plainBytes = Encoding.UTF8.GetBytes(plainXml);

        FpOrderTraceChild.Trace.Clear();
        _ = S.Deserialize<FpInterleavedPlainHost>(plainXml, oracleOpts)!;
        string[] expectedPlainTrace = [.. FpOrderTraceChild.Trace];
        NUnit.Framework.Assert.That(expectedPlainTrace, Is.EqualTo(["plain-ctor", "ctor:i1", "ctor:m1", "plain-set-mid:m1", "ctor:i2", "conv:7", "plain-set-tok:7", "ctor:o1", "ctor:i3", "plain-set-items:3", "plain-set-nums:1", "plain-set-others:1"]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        FpOrderTraceChild.Trace.Clear();
        ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(plainBytes, typeof(FpInterleavedPlainHost), fastOpts, null, out object? plainObj).ShouldBeTrue();
        plainObj.ShouldBeOfType<FpInterleavedPlainHost>();
        NUnit.Framework.Assert.That(FpOrderTraceChild.Trace, Is.EqualTo(expectedPlainTrace).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void Parameterless_impure_setter_eligibility_is_independent_of_property_declaration_order()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        byte[] childFirstXml = "<FpPlainImpureChildFirst><Child><Name>a</Name><Tag><Name>t</Name></Tag></Child><Custom>5</Custom></FpPlainImpureChildFirst>"u8.ToArray();
        byte[] setterFirstXml = "<FpPlainImpureSetterFirst><Custom>5</Custom><Child><Name>a</Name><Tag><Name>t</Name></Tag></Child></FpPlainImpureSetterFirst>"u8.ToArray();

        bool childFirstEligible = ReflectionFastRead.TryDeserializeSpan(childFirstXml, typeof(FpPlainImpureChildFirst), opts, null, out _);
        bool setterFirstEligible = ReflectionFastRead.TryDeserializeSpan(setterFirstXml, typeof(FpPlainImpureSetterFirst), opts, null, out _);
        childFirstEligible.ShouldBe(setterFirstEligible);
        if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
            childFirstEligible.ShouldBeFalse();

        // Both still deserialize accurately via general engine.
        var a = S.Deserialize<FpPlainImpureChildFirst>(childFirstXml, opts)!;
        var b = S.Deserialize<FpPlainImpureSetterFirst>(setterFirstXml, opts)!;
        a.Custom.ShouldBe(10);
        a.Child!.Name.ShouldBe("a");
        b.Custom.ShouldBe(10);
        b.Child!.Name.ShouldBe("a");
    }
}
