using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

// =========================================================================
// Deep Positional Record Graph Models (#1355 SourceGen)
// =========================================================================

public sealed record SgNpcAddress(string Street, string City, string Zip = "00000");

public sealed record SgNpcCustomer(
    [property: XmlAttribute("id")] string Id,
    string Name,
    SgNpcAddress Billing,
    SgNpcAddress? Shipping = null);

public sealed record SgNpcOrderLine(
    [property: XmlAttribute("sku")] string Sku,
    int Quantity,
    decimal UnitPrice,
    string? Note = null);

public sealed record SgNpcTag(string Key, string Value);

public sealed record SgNpcOrder(
    [property: XmlAttribute("id")] string Id,
    SgNpcCustomer Customer,
    List<SgNpcOrderLine> Lines,
    SgNpcOrderLine[]? Backordered = null,
    Dictionary<string, SgNpcOrderLine>? BySku = null,
    FrozenDictionary<string, SgNpcOrderLine>? FrozenBySku = null,
    ImmutableDictionary<string, SgNpcOrderLine>? ImmBySku = null,
    HashSet<SgNpcTag>? Tags = null,
    FrozenSet<SgNpcTag>? FrozenTags = null,
    ReadOnlyCollection<SgNpcOrderLine>? RoLines = null,
    ImmutableArray<SgNpcOrderLine> ImmLines = default,
    string Note = "default-note");

// =========================================================================
// Interleaved Unwrapped + Side-Effect / Purity Trace Models
// =========================================================================

public static class SgNpcTrace
{
    public static readonly AsyncLocal<List<string>?> Current = new();

    public static void Record(string entry) => Current.Value?.Add(entry);
}

public sealed class SgNpcTrackedItem
{
    public SgNpcTrackedItem(int v)
    {
        V = v;
        SgNpcTrace.Record("item:" + v.ToString(CultureInfo.InvariantCulture));
        if (v == 999) throw new InvalidOperationException("item-boom");
    }

    public int V { get; }
}

public sealed class SgNpcTrackedOther
{
    public SgNpcTrackedOther(int v)
    {
        V = v;
        SgNpcTrace.Record("other:" + v.ToString(CultureInfo.InvariantCulture));
    }

    public int V { get; }
}

public sealed class SgNpcTrackedExtra
{
    public SgNpcTrackedExtra(int v)
    {
        V = v;
        SgNpcTrace.Record("extra:" + v.ToString(CultureInfo.InvariantCulture));
        if (v == 999) throw new InvalidOperationException("extra-boom");
    }

    public int V { get; }
}

public sealed class SgNpcInterleavedHost
{
    private SgNpcTrackedExtra? _extra;

    public SgNpcInterleavedHost(List<SgNpcTrackedItem> items, SgNpcTrackedOther other)
    {
        Items = items;
        Other = other;
        SgNpcTrace.Record("host:ctor");
    }

    [XmlElement("A", IsUnwrapped = true)]
    public List<SgNpcTrackedItem> Items { get; }

    public SgNpcTrackedOther Other { get; }

    public SgNpcTrackedExtra? Extra
    {
        get => _extra;
        set
        {
            SgNpcTrace.Record("host:set-extra");
            _extra = value;
        }
    }
}

// =========================================================================
// Leaf [XmlConverter] Parameter on Nested Parameterized Record
// =========================================================================

public readonly record struct SgNpcLeafMoney(decimal Amount, string Currency);

public sealed class SgNpcLeafMoneyConverter : XmlConverter<SgNpcLeafMoney>
{
    public static int ReadCalls;
    public static int WriteCalls;

    public override SgNpcLeafMoney Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        Interlocked.Increment(ref ReadCalls);
        string cur = reader.GetAttribute("cur") ?? "USD";
        decimal amt = decimal.Parse(reader.ReadElementContentAsString(), CultureInfo.InvariantCulture);
        return new SgNpcLeafMoney(amt, cur);
    }

    public override void Write(CoreXmlWriter writer, SgNpcLeafMoney value, XmlSerializerOptions options)
    {
        Interlocked.Increment(ref WriteCalls);
        writer.WriteAttributeString("cur", value.Currency);
        writer.WriteString(value.Amount.ToString(CultureInfo.InvariantCulture));
    }
}

public sealed record SgNpcPricedLine(
    [property: XmlAttribute("sku")] string Sku,
    [property: XmlConverter(typeof(SgNpcLeafMoneyConverter))] SgNpcLeafMoney Price);

public sealed record SgNpcInvoice(
    string Id,
    SgNpcPricedLine Primary,
    List<SgNpcPricedLine> Extras);

// =========================================================================
// [XmlConstructor], Private Ctor, Post-Ctor Init/Required, Options Parity
// =========================================================================

public enum SgNpcPriority
{
    Low = 1,
    Normal = 2,
    High = 3,
}

public sealed class SgNpcAnnotatedModel
{
    public SgNpcAnnotatedModel() => throw new InvalidOperationException("Unselected zero ctor");

    [XmlConstructor]
    public SgNpcAnnotatedModel(
        string id,
        SgNpcOrderLine? primary = null,
        int count = 42,
        string label = "abc",
        double ratio = double.NaN,
        double negZero = -0.0d,
        SgNpcPriority priority = SgNpcPriority.High)
    {
        Id = id;
        Primary = primary;
        Count = count;
        Label = label;
        Ratio = ratio;
        NegZero = negZero;
        Priority = priority;
    }

    [XmlAttribute("id"), XmlPropertyOrder(1)]
    public string Id { get; }

    [XmlPropertyOrder(2)]
    public SgNpcOrderLine? Primary { get; }

    [DefaultValue(77), XmlPropertyOrder(3)]
    public int Count { get; }

    [XmlPropertyOrder(4)]
    public string Label { get; }

    [XmlPropertyOrder(5)]
    public double Ratio { get; }

    [XmlPropertyOrder(6)]
    public double NegZero { get; }

    [XmlPropertyOrder(7)]
    public SgNpcPriority Priority { get; }

    [XmlPropertyOrder(8)]
    public string SeededInit { get; init; } = "seeded-init";

    [DefaultValue("post-default"), XmlPropertyOrder(9)]
    public string? PostDefault { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading), XmlPropertyOrder(10)]
    public string IgnoredOnRead { get; set; } = "kept-on-read";
}

public sealed class SgNpcRequiredPostCtorModel
{
    [XmlConstructor]
    public SgNpcRequiredPostCtorModel(string id, SgNpcAddress billing)
    {
        Id = id;
        Billing = billing;
    }

    [XmlAttribute("id")]
    public string Id { get; }

    public SgNpcAddress Billing { get; }

    public required string Channel { get; init; }

    public string Region { get; init; } = "us-east";
}

public sealed class SgNpcPrivateCtorModel
{
    [XmlConstructor]
    private SgNpcPrivateCtorModel(string code, SgNpcOrderLine line)
    {
        Code = code;
        Line = line;
    }

    public static SgNpcPrivateCtorModel Create(string code, SgNpcOrderLine line, string tag) =>
        new(code, line) { Tag = tag };

    public string Code { get; }
    public SgNpcOrderLine Line { get; }
    public string Tag { get; init; } = "priv-seed";
}

public sealed record SgNpcTextRecord(
    [property: XmlAttribute("lang")] string Lang,
    [property: XmlText] string Body);

// =========================================================================
// Closed Generic, Nested Class, Derived Record Hierarchy
// =========================================================================

public sealed record SgNpcEnvelope<T>(string Id, T Payload);

public static class SgNpcContainer
{
    public sealed record NestedRecord(int Code, SgNpcOrderLine Line);
}

public record SgNpcBaseRecord(string Id);

public sealed record SgNpcDerivedRecord(string Id, string Extra, List<SgNpcOrderLine> Lines) : SgNpcBaseRecord(Id);

// =========================================================================
// Self-Referential & Mutually Recursive Positional Records
// =========================================================================

public sealed record SgNpcTreeNode(
    string Name,
    SgNpcTreeNode? Child = null,
    List<SgNpcTreeNode>? Children = null);

public sealed record SgNpcMutualA(string Tag, SgNpcMutualB? Next = null);

public sealed record SgNpcMutualB(int Code, SgNpcMutualA? Back = null);

public sealed record SgNpcDictNode(
    string Name,
    Dictionary<string, SgNpcDictNode>? Links = null);

public sealed record SgNpcReqParamChild(int RequiredNum, string Opt = "def");

public sealed record SgNpcReqParamHost(
    [property: XmlAttribute("code")] string Code,
    SgNpcReqParamChild Child,
    List<SgNpcReqParamChild>? ListItems = null,
    [property: XmlElement("Flat", IsUnwrapped = true)] List<SgNpcReqParamChild>? FlatItems = null,
    Dictionary<string, SgNpcReqParamChild>? MapItems = null,
    Dictionary<string, List<SgNpcReqParamChild>>? NestedListMap = null);

// =========================================================================
// Contexts (Default, PreserveInitOnly, Metadata)
// =========================================================================

[XmlSerializable(typeof(SgNpcOrder))]
[XmlSerializable(typeof(List<SgNpcOrderLine>))]
[XmlSerializable(typeof(SgNpcOrderLine[]))]
[XmlSerializable(typeof(FrozenSet<SgNpcTag>))]
[XmlSerializable(typeof(ReadOnlyCollection<SgNpcOrderLine>))]
[XmlSerializable(typeof(ImmutableArray<SgNpcOrderLine>))]
[XmlSerializable(typeof(Dictionary<string, SgNpcOrderLine>))]
[XmlSerializable(typeof(FrozenDictionary<string, SgNpcOrderLine>))]
[XmlSerializable(typeof(ImmutableDictionary<string, SgNpcOrderLine>))]
[XmlSerializable(typeof(SgNpcInterleavedHost))]
[XmlSerializable(typeof(SgNpcInvoice))]
[XmlSerializable(typeof(SgNpcAnnotatedModel))]
[XmlSerializable(typeof(SgNpcRequiredPostCtorModel))]
[XmlSerializable(typeof(SgNpcPrivateCtorModel))]
[XmlSerializable(typeof(SgNpcTextRecord))]
[XmlSerializable(typeof(SgNpcEnvelope<SgNpcOrderLine>))]
[XmlSerializable(typeof(SgNpcContainer.NestedRecord))]
[XmlSerializable(typeof(SgNpcDerivedRecord))]
[XmlSerializable(typeof(SgNpcTreeNode))]
[XmlSerializable(typeof(SgNpcMutualA))]
[XmlSerializable(typeof(SgNpcDictNode))]
[XmlSerializable(typeof(SgNpcReqParamHost))]
[XmlSerializable(typeof(List<SgNpcReqParamChild>))]
public partial class SgNpcDefaultContext : XmlSerializerContext;

[XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]
[XmlSerializable(typeof(SgNpcAnnotatedModel))]
[XmlSerializable(typeof(SgNpcRequiredPostCtorModel))]
[XmlSerializable(typeof(SgNpcPrivateCtorModel))]
public partial class SgNpcPreserveInitContext : XmlSerializerContext;

#pragma warning disable CXML2051 // Explicitly verifies Metadata-mode parity alongside Default mode.
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(SgNpcOrder))]
[XmlSerializable(typeof(List<SgNpcOrderLine>))]
[XmlSerializable(typeof(SgNpcOrderLine[]))]
[XmlSerializable(typeof(FrozenSet<SgNpcTag>))]
[XmlSerializable(typeof(ReadOnlyCollection<SgNpcOrderLine>))]
[XmlSerializable(typeof(ImmutableArray<SgNpcOrderLine>))]
[XmlSerializable(typeof(Dictionary<string, SgNpcOrderLine>))]
[XmlSerializable(typeof(FrozenDictionary<string, SgNpcOrderLine>))]
[XmlSerializable(typeof(ImmutableDictionary<string, SgNpcOrderLine>))]
[XmlSerializable(typeof(SgNpcInterleavedHost))]
[XmlSerializable(typeof(SgNpcInvoice))]
[XmlSerializable(typeof(SgNpcAnnotatedModel))]
[XmlSerializable(typeof(SgNpcRequiredPostCtorModel))]
[XmlSerializable(typeof(SgNpcPrivateCtorModel))]
[XmlSerializable(typeof(SgNpcTextRecord))]
[XmlSerializable(typeof(SgNpcEnvelope<SgNpcOrderLine>))]
[XmlSerializable(typeof(SgNpcContainer.NestedRecord))]
[XmlSerializable(typeof(SgNpcDerivedRecord))]
[XmlSerializable(typeof(SgNpcTreeNode))]
[XmlSerializable(typeof(SgNpcMutualA))]
[XmlSerializable(typeof(SgNpcDictNode))]
[XmlSerializable(typeof(SgNpcReqParamHost))]
[XmlSerializable(typeof(List<SgNpcReqParamChild>))]
public partial class SgNpcMetadataContext : XmlSerializerContext;
#pragma warning restore CXML2051

public sealed class SourceGenNestedParameterizedCtorTests
{
    private static readonly MetadataReference[] s_references =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Where(p => !string.Equals(p, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal))
        .Select(p => MetadataReference.CreateFromFile(p))
        .Append(MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location))
        .ToArray();

    private static T ReadViaCoreReader<T>(byte[] utf8, XmlSerializerContext ctx, bool expectFastPath = true)
    {
        using var ms = new MemoryStream(utf8);
        using var reader = ctx.Options.CreateCandidateReader(ms);
        Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
        bool hit = ctx.TryDeserialize(typeof(T), reader, out object? obj);
        Assert.Equal(expectFastPath, hit);
        if (hit)
            return (T)obj!;
        return S.Deserialize<T>(utf8, ctx)!;
    }

    private static string WriteViaCoreWriter<T>(T value, XmlSerializerContext ctx, bool expectFastPath = true)
    {
        using var sw = new StringWriter(CultureInfo.InvariantCulture);
        using (var writer = ctx.Options.CreateCandidateWriter(sw))
        {
            bool hit = ctx.TrySerialize(typeof(T), value, writer);
            Assert.Equal(expectFastPath, hit);
            if (!hit)
                return S.Serialize(value, ctx);
        }
        return sw.ToString();
    }

    private static async Task<string> WriteViaPipeAsync<T>(T value, XmlSerializerContext ctx, bool expectFastPath = true)
    {
        var pipe = new Pipe();
        bool hit = ctx.TrySerializeAsync(typeof(T), value, pipe.Writer, CancellationToken.None, out Task? task);
        Assert.Equal(expectFastPath, hit);
        if (hit && task is not null)
            await task;
        else
            await S.SerializeAsync(pipe.Writer, value, ctx);
        await pipe.Writer.CompleteAsync();
        var read = await pipe.Reader.ReadAsync();
        string xml = Encoding.UTF8.GetString(read.Buffer);
        await pipe.Reader.CompleteAsync();
        return xml;
    }

    private static SgNpcOrder CreateSampleOrder()
    {
        var line1 = new SgNpcOrderLine("SKU-1", 2, 19.95m, "gift");
        var line2 = new SgNpcOrderLine("SKU-2", 5, 4.50m);
        var back1 = new SgNpcOrderLine("SKU-B1", 1, 99.00m, "soon");
        var tag1 = new SgNpcTag("tier", "gold");
        var tag2 = new SgNpcTag("region", "eu");
        return new SgNpcOrder(
            Id: "ORD-1355",
            Customer: new SgNpcCustomer(
                Id: "CUST-9",
                Name: "Ada Lovelace",
                Billing: new SgNpcAddress("12 Analytical Way", "London", "SW1A"),
                Shipping: new SgNpcAddress("99 Babbage Ln", "Oxford", "OX1")),
            Lines: [line1, line2],
            Backordered: [back1],
            BySku: new Dictionary<string, SgNpcOrderLine>(StringComparer.Ordinal) { ["SKU-1"] = line1, ["SKU-2"] = line2 },
            FrozenBySku: new Dictionary<string, SgNpcOrderLine>(StringComparer.Ordinal) { ["SKU-1"] = line1 }.ToFrozenDictionary(StringComparer.Ordinal),
            ImmBySku: ImmutableDictionary<string, SgNpcOrderLine>.Empty.Add("SKU-2", line2),
            Tags: [tag1, tag2],
            FrozenTags: new[] { tag1, tag2 }.ToFrozenSet(),
            RoLines: new ReadOnlyCollection<SgNpcOrderLine>([line1, line2]),
            ImmLines: [line1, line2],
            Note: "Priority <A&B>");
    }

    private static void AssertOrderEqual(SgNpcOrder expected, SgNpcOrder actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Customer, actual.Customer);
        Assert.Equal(expected.Lines, actual.Lines);
        Assert.Equal(expected.Backordered, actual.Backordered);
        Assert.Equal(expected.BySku, actual.BySku);
        Assert.NotNull(actual.FrozenBySku);
        Assert.Equal(expected.FrozenBySku!.Count, actual.FrozenBySku!.Count);
        Assert.Equal(expected.FrozenBySku["SKU-1"], actual.FrozenBySku["SKU-1"]);
        Assert.NotNull(actual.ImmBySku);
        Assert.Equal(expected.ImmBySku!.Count, actual.ImmBySku!.Count);
        Assert.Equal(expected.ImmBySku["SKU-2"], actual.ImmBySku["SKU-2"]);
        Assert.True(expected.Tags!.SetEquals(actual.Tags!));
        Assert.True(expected.FrozenTags!.SetEquals(actual.FrozenTags!));
        Assert.Equal(expected.RoLines, actual.RoLines);
        Assert.Equal<SgNpcOrderLine>(expected.ImmLines, actual.ImmLines);
        Assert.Equal(expected.Note, actual.Note);
    }

    [Fact]
    public async Task DeepPositionalRecordGraph_HitsAllFastPaths_WithExactReflectionAndMetadataParity()
    {
        var defCtx = SgNpcDefaultContext.Default;
        var metaCtx = SgNpcMetadataContext.Default;
        SgNpcOrder sample = CreateSampleOrder();

        string reflXml = S.Serialize(sample);
        string metaXml = S.Serialize(sample, metaCtx);
        Assert.True(defCtx.TrySerializeToString(typeof(SgNpcOrder), sample, out string? fastStrXml));
        Assert.True(defCtx.TrySerialize(typeof(SgNpcOrder), sample, out byte[]? fastBytes));
        string coreWriterXml = WriteViaCoreWriter(sample, defCtx, expectFastPath: true);
        string pipeXml = await WriteViaPipeAsync(sample, defCtx, expectFastPath: true);

        Assert.Equal(reflXml, metaXml);
        Assert.Equal(reflXml, fastStrXml);
        Assert.Equal(reflXml, Encoding.UTF8.GetString(fastBytes!));
        Assert.Equal(reflXml, coreWriterXml);
        Assert.Equal(reflXml, pipeXml);

        // Deserialize across Reflection, Metadata, FastRead, and CoreReader
        SgNpcOrder reflObj = S.Deserialize<SgNpcOrder>(fastBytes!)!;
        SgNpcOrder metaObj = S.Deserialize<SgNpcOrder>(fastBytes!, metaCtx)!;
        Assert.True(defCtx.TryDeserialize(typeof(SgNpcOrder), fastBytes!, out object? fastObjRaw));
        SgNpcOrder fastObj = Assert.IsType<SgNpcOrder>(fastObjRaw);
        SgNpcOrder coreObj = ReadViaCoreReader<SgNpcOrder>(fastBytes!, defCtx, expectFastPath: true);

        AssertOrderEqual(sample, reflObj);
        AssertOrderEqual(sample, metaObj);
        AssertOrderEqual(sample, fastObj);
        AssertOrderEqual(sample, coreObj);

        // Omitted optional nested objects, collections, dictionaries, and scalars + xsi:nil="true"
        byte[] minimalXml = Encoding.UTF8.GetBytes(
            "<SgNpcOrder id=\"ORD-MIN\">" +
            "<Customer id=\"C1\"><Name>Grace</Name><Billing><Street>1 Main</Street><City>NYC</City></Billing><Shipping xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></Customer>" +
            "<Lines />" +
            "<BySku xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />" +
            "</SgNpcOrder>");
        SgNpcOrder minRefl = S.Deserialize<SgNpcOrder>(minimalXml)!;
        SgNpcOrder minMeta = S.Deserialize<SgNpcOrder>(minimalXml, metaCtx)!;
        Assert.True(defCtx.TryDeserialize(typeof(SgNpcOrder), minimalXml, out object? minFastRaw));
        SgNpcOrder minFast = Assert.IsType<SgNpcOrder>(minFastRaw);
        SgNpcOrder minCore = ReadViaCoreReader<SgNpcOrder>(minimalXml, defCtx, expectFastPath: true);

        foreach (var got in new[] { minRefl, minMeta, minFast, minCore })
        {
            Assert.Equal("ORD-MIN", got.Id);
            Assert.Equal("00000", got.Customer.Billing.Zip);
            Assert.Null(got.Customer.Shipping);
            Assert.Empty(got.Lines);
            Assert.Null(got.Backordered);
            Assert.Null(got.BySku);
            Assert.Null(got.FrozenBySku);
            Assert.Null(got.ImmBySku);
            Assert.Null(got.Tags);
            Assert.Null(got.FrozenTags);
            Assert.Null(got.RoLines);
            Assert.True(got.ImmLines.IsDefault);
            Assert.Equal("default-note", got.Note);
        }
    }

    [Fact]
    public void RootCollectionsAndDictionariesOfParameterizedRecords_HitFastReadAndCoreReader()
    {
        var defCtx = SgNpcDefaultContext.Default;
        var metaCtx = SgNpcMetadataContext.Default;
        var l1 = new SgNpcOrderLine("A", 1, 2.5m, "first");
        var l2 = new SgNpcOrderLine("B", 3, 7.0m);
        var t1 = new SgNpcTag("k1", "v1");
        var t2 = new SgNpcTag("k2", "v2");

        void RoundTrip<T>(T value, Action<T, T> assertEqual)
        {
            string reflXml = S.Serialize(value);
            string metaXml = S.Serialize(value, metaCtx);
            Assert.True(defCtx.TrySerialize(typeof(T), value, out byte[]? fastBytes));
            string coreXml = WriteViaCoreWriter(value, defCtx, expectFastPath: true);
            Assert.Equal(reflXml, metaXml);
            Assert.Equal(reflXml, Encoding.UTF8.GetString(fastBytes!));
            Assert.Equal(reflXml, coreXml);

            T reflGot = S.Deserialize<T>(fastBytes!)!;
            T metaGot = S.Deserialize<T>(fastBytes!, metaCtx)!;
            Assert.True(defCtx.TryDeserialize(typeof(T), fastBytes!, out object? fastRaw));
            T fastGot = Assert.IsAssignableFrom<T>(fastRaw);
            T coreGot = ReadViaCoreReader<T>(fastBytes!, defCtx, expectFastPath: true);

            assertEqual(value, reflGot);
            assertEqual(value, metaGot);
            assertEqual(value, fastGot);
            assertEqual(value, coreGot);
        }

        RoundTrip<List<SgNpcOrderLine>>([l1, l2], (e, a) => Assert.Equal(e, a));
        RoundTrip<SgNpcOrderLine[]>([l1, l2], (e, a) => Assert.Equal(e, a));
        RoundTrip<FrozenSet<SgNpcTag>>(new[] { t1, t2 }.ToFrozenSet(), (e, a) => Assert.True(e.SetEquals(a)));
        RoundTrip<ReadOnlyCollection<SgNpcOrderLine>>(new([l1, l2]), (e, a) => Assert.Equal(e, a));
        RoundTrip<ImmutableArray<SgNpcOrderLine>>([l1, l2], (e, a) => Assert.Equal<SgNpcOrderLine>(e, a));
        RoundTrip<Dictionary<string, SgNpcOrderLine>>(
            new(StringComparer.Ordinal) { ["x"] = l1, ["y"] = l2 },
            (e, a) => Assert.Equal(e, a));
        RoundTrip<FrozenDictionary<string, SgNpcOrderLine>>(
            new Dictionary<string, SgNpcOrderLine>(StringComparer.Ordinal) { ["x"] = l1, ["y"] = l2 }.ToFrozenDictionary(StringComparer.Ordinal),
            (e, a) => { Assert.Equal(e.Count, a.Count); Assert.Equal(e["x"], a["x"]); Assert.Equal(e["y"], a["y"]); });
        RoundTrip<ImmutableDictionary<string, SgNpcOrderLine>>(
            ImmutableDictionary<string, SgNpcOrderLine>.Empty.Add("x", l1).Add("y", l2),
            (e, a) => { Assert.Equal(e.Count, a.Count); Assert.Equal(e["x"], a["x"]); Assert.Equal(e["y"], a["y"]); });
    }

    [Fact]
    public void InterleavedUnwrappedAndSideEffects_PreserveExactEncounterOrderAndSingleExecutionPurity()
    {
        var defCtx = SgNpcDefaultContext.Default;
        var metaCtx = SgNpcMetadataContext.Default;
        byte[] validXml =
            "<SgNpcInterleavedHost><A><V>1</V></A><Extra><V>2</V></Extra><A><V>3</V></A><Other><V>4</V></Other></SgNpcInterleavedHost>"u8.ToArray();
        string[] expectedOrder = ["item:1", "extra:2", "item:3", "other:4", "host:ctor", "host:set-extra"];

        List<string> RunWithTrace(Func<SgNpcInterleavedHost> action)
        {
            var trace = new List<string>();
            SgNpcTrace.Current.Value = trace;
            try
            {
                var host = action();
                Assert.Equal(2, host.Items.Count);
                Assert.Equal(1, host.Items[0].V);
                Assert.Equal(3, host.Items[1].V);
                Assert.Equal(4, host.Other.V);
                Assert.Equal(2, host.Extra!.V);
                return trace;
            }
            finally { SgNpcTrace.Current.Value = null; }
        }

        Assert.Equal(expectedOrder, RunWithTrace(() => S.Deserialize<SgNpcInterleavedHost>(validXml)!), StringComparer.Ordinal);
        Assert.Equal(expectedOrder, RunWithTrace(() => S.Deserialize<SgNpcInterleavedHost>(validXml, metaCtx)!), StringComparer.Ordinal);
        Assert.Equal(expectedOrder, RunWithTrace(() =>
        {
            Assert.True(defCtx.TryDeserialize(typeof(SgNpcInterleavedHost), validXml, out object? o));
            return Assert.IsType<SgNpcInterleavedHost>(o);
        }), StringComparer.Ordinal);
        Assert.Equal(expectedOrder, RunWithTrace(() => ReadViaCoreReader<SgNpcInterleavedHost>(validXml, defCtx, expectFastPath: true)), StringComparer.Ordinal);

        // Malformed trailing XML: FastRead MUST decline with ZERO constructor/setter invocations!
        byte[] trailingXml =
            "<SgNpcInterleavedHost><A><V>1</V></A><Extra><V>2</V></Extra><A><V>3</V></A><Other><V>4</V></Other></SgNpcInterleavedHost><junk/>"u8.ToArray();
        var purityTrace = new List<string>();
        SgNpcTrace.Current.Value = purityTrace;
        try
        {
            Assert.False(defCtx.TryDeserialize(typeof(SgNpcInterleavedHost), trailingXml, out _));
            Assert.Empty(purityTrace);
        }
        finally { SgNpcTrace.Current.Value = null; }

        // Mid-element failure order: Extra(999) throws -> later item:3, other:4, host:ctor MUST NOT run!
        byte[] throwXml =
            "<SgNpcInterleavedHost><A><V>1</V></A><Extra><V>999</V></Extra><A><V>3</V></A><Other><V>4</V></Other></SgNpcInterleavedHost>"u8.ToArray();
        string[] expectedThrowOrder = ["item:1", "extra:999"];
        foreach (Action act in new Action[]
        {
            () => S.Deserialize<SgNpcInterleavedHost>(throwXml),
            () => S.Deserialize<SgNpcInterleavedHost>(throwXml, metaCtx),
            () => defCtx.TryDeserialize(typeof(SgNpcInterleavedHost), throwXml, out _),
            () => ReadViaCoreReader<SgNpcInterleavedHost>(throwXml, defCtx, expectFastPath: true),
        })
        {
            var trace = new List<string>();
            SgNpcTrace.Current.Value = trace;
            try
            {
                var ex = Assert.Throws<InvalidOperationException>(act);
                Assert.Equal("extra-boom", ex.Message);
                Assert.Equal(expectedThrowOrder, trace, StringComparer.Ordinal);
            }
            finally { SgNpcTrace.Current.Value = null; }
        }
    }

    [Fact]
    public void LeafConverterOnNestedParameterizedRecord_HitsFastPathsWithSingleExecutionPurity()
    {
        var defCtx = SgNpcDefaultContext.Default;
        var metaCtx = SgNpcMetadataContext.Default;
        var invoice = new SgNpcInvoice(
            "INV-7",
            new SgNpcPricedLine("MAIN", new SgNpcLeafMoney(125.50m, "EUR")),
            [new SgNpcPricedLine("ADD1", new SgNpcLeafMoney(10.00m, "USD")), new SgNpcPricedLine("ADD2", new SgNpcLeafMoney(25.25m, "GBP"))]);

        string reflXml = S.Serialize(invoice);
        string metaXml = S.Serialize(invoice, metaCtx);
        Assert.True(defCtx.TrySerialize(typeof(SgNpcInvoice), invoice, out byte[]? fastBytes));
        string coreXml = WriteViaCoreWriter(invoice, defCtx, expectFastPath: true);
        Assert.Equal(reflXml, metaXml);
        Assert.Equal(reflXml, Encoding.UTF8.GetString(fastBytes!));
        Assert.Equal(reflXml, coreXml);

        // Valid FastRead calls leaf converter exact 3 times (Primary + 2 Extras)
        int before = Volatile.Read(ref SgNpcLeafMoneyConverter.ReadCalls);
        Assert.True(defCtx.TryDeserialize(typeof(SgNpcInvoice), fastBytes!, out object? fastRaw));
        Assert.Equal(before + 3, Volatile.Read(ref SgNpcLeafMoneyConverter.ReadCalls));
        var fastObj = Assert.IsType<SgNpcInvoice>(fastRaw);
        Assert.Equal(invoice.Primary, fastObj.Primary);
        Assert.Equal(invoice.Extras, fastObj.Extras);

        // CoreReader parity
        before = Volatile.Read(ref SgNpcLeafMoneyConverter.ReadCalls);
        var coreObj = ReadViaCoreReader<SgNpcInvoice>(fastBytes!, defCtx, expectFastPath: true);
        Assert.Equal(before + 3, Volatile.Read(ref SgNpcLeafMoneyConverter.ReadCalls));
        Assert.Equal(invoice.Primary, coreObj.Primary);
        Assert.Equal(invoice.Extras, coreObj.Extras);

        // Malformed trailing XML: FastRead MUST decline with ZERO converter calls!
        byte[] malformed = Encoding.UTF8.GetBytes(reflXml + "<trailing/>");
        before = Volatile.Read(ref SgNpcLeafMoneyConverter.ReadCalls);
        Assert.False(defCtx.TryDeserialize(typeof(SgNpcInvoice), malformed, out _));
        Assert.Equal(before, Volatile.Read(ref SgNpcLeafMoneyConverter.ReadCalls));
    }

    [Fact]
    public void XmlConstructor_PrivateCtor_InitRequired_BitExactDefaults_And_OptionsParity()
    {
        // 1. Bit-exact optional defaults, [DefaultValue], PreserveInitOnlyPropertyDefaults = false vs true, WhenReading
        byte[] minimalAnnotated = "<SgNpcAnnotatedModel id=\"A1\"><IgnoredOnRead>wire-ignored</IgnoredOnRead></SgNpcAnnotatedModel>"u8.ToArray();

        // PreserveInitOnlyPropertyDefaults = false, ApplyDefaultValuesOnRead = false
        var legacyOffCtx = SgNpcDefaultContext.Default;
        Assert.True(legacyOffCtx.TryDeserialize(typeof(SgNpcAnnotatedModel), minimalAnnotated, out object? legOffRaw));
        var legOffFast = Assert.IsType<SgNpcAnnotatedModel>(legOffRaw);
        var legOffCore = ReadViaCoreReader<SgNpcAnnotatedModel>(minimalAnnotated, legacyOffCtx, expectFastPath: true);
        var legOffMeta = S.Deserialize<SgNpcAnnotatedModel>(minimalAnnotated, SgNpcMetadataContext.Default)!;
        foreach (var m in new[] { legOffFast, legOffCore, legOffMeta })
        {
            Assert.Equal("A1", m.Id);
            Assert.Null(m.Primary);
            Assert.Equal(42, m.Count);
            Assert.Equal("abc", m.Label);
            Assert.True(double.IsNaN(m.Ratio));
            Assert.Equal(BitConverter.DoubleToInt64Bits(-0.0d), BitConverter.DoubleToInt64Bits(m.NegZero));
            Assert.Equal(SgNpcPriority.High, m.Priority);
            Assert.Null(m.SeededInit); // legacy mode zeroes omitted init-only
            Assert.Null(m.PostDefault);
            Assert.Equal("kept-on-read", m.IgnoredOnRead);
        }

        // PreserveInitOnlyPropertyDefaults = true, ApplyDefaultValuesOnRead = true
        var preserveOnOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true, ApplyDefaultValuesOnRead = true };
        var preserveOnCtx = new SgNpcPreserveInitContext(new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true, ApplyDefaultValuesOnRead = true });
        var preserveRefl = S.Deserialize<SgNpcAnnotatedModel>(minimalAnnotated, preserveOnOpts)!;
        Assert.True(preserveOnCtx.TryDeserialize(typeof(SgNpcAnnotatedModel), minimalAnnotated, out object? presFastRaw));
        var presFast = Assert.IsType<SgNpcAnnotatedModel>(presFastRaw);
        var presCore = ReadViaCoreReader<SgNpcAnnotatedModel>(minimalAnnotated, preserveOnCtx, expectFastPath: true);
        foreach (var m in new[] { preserveRefl, presFast, presCore })
        {
            Assert.Equal("A1", m.Id);
            Assert.Equal(77, m.Count); // [DefaultValue(77)] wins over ctor default 42 when ApplyDefaultValuesOnRead = true
            Assert.Equal("seeded-init", m.SeededInit); // preserved!
            Assert.Equal("post-default", m.PostDefault);
            Assert.Equal("kept-on-read", m.IgnoredOnRead);
        }

        // 2. Post-ctor C# required + init properties with PreserveInitOnlyPropertyDefaults = true vs false
        byte[] reqPostXml = "<SgNpcRequiredPostCtorModel id=\"R1\"><Billing><Street>1st</Street><City>Boston</City></Billing><Channel>web</Channel></SgNpcRequiredPostCtorModel>"u8.ToArray();
        var reqPreserveCtx = SgNpcPreserveInitContext.Default;
        Assert.True(reqPreserveCtx.TryDeserialize(typeof(SgNpcRequiredPostCtorModel), reqPostXml, out object? rpFastRaw));
        var rpFast = Assert.IsType<SgNpcRequiredPostCtorModel>(rpFastRaw);
        var rpCore = ReadViaCoreReader<SgNpcRequiredPostCtorModel>(reqPostXml, reqPreserveCtx, expectFastPath: true);
        foreach (var m in new[] { rpFast, rpCore })
        {
            Assert.Equal("R1", m.Id);
            Assert.Equal("Boston", m.Billing.City);
            Assert.Equal("web", m.Channel);
            Assert.Equal("us-east", m.Region);
        }

        // Missing required Channel fails on both FastRead and CoreReader
        byte[] missingChannel = "<SgNpcRequiredPostCtorModel id=\"R1\"><Billing><Street>1st</Street><City>Boston</City></Billing></SgNpcRequiredPostCtorModel>"u8.ToArray();
        Assert.False(reqPreserveCtx.TryDeserialize(typeof(SgNpcRequiredPostCtorModel), missingChannel, out _));
        Assert.Throws<XmlProcessingException>(() => ReadViaCoreReader<SgNpcRequiredPostCtorModel>(missingChannel, reqPreserveCtx, expectFastPath: true));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgNpcRequiredPostCtorModel>(missingChannel, reqPreserveCtx));

        // 3. Private [XmlConstructor] with nested record and init property
        var privInstance = SgNpcPrivateCtorModel.Create("PRIV-1", new SgNpcOrderLine("S1", 2, 3.5m), "custom-tag");
        byte[] privXml = S.SerializeToUtf8Bytes(privInstance, reqPreserveCtx);
        Assert.True(reqPreserveCtx.TryDeserialize(typeof(SgNpcPrivateCtorModel), privXml, out object? privFastRaw));
        var privFast = Assert.IsType<SgNpcPrivateCtorModel>(privFastRaw);
        var privCore = ReadViaCoreReader<SgNpcPrivateCtorModel>(privXml, reqPreserveCtx, expectFastPath: true);
        foreach (var m in new[] { privFast, privCore })
        {
            Assert.Equal("PRIV-1", m.Code);
            Assert.Equal("S1", m.Line.Sku);
            Assert.Equal("custom-tag", m.Tag);
        }
        // Omitted init property on private ctor model preserves seed under PreserveInitOnlyPropertyDefaults = true
        byte[] privOmitted = "<SgNpcPrivateCtorModel><Code>P2</Code><Line sku=\"S2\"><Quantity>1</Quantity><UnitPrice>1</UnitPrice></Line></SgNpcPrivateCtorModel>"u8.ToArray();
        Assert.True(reqPreserveCtx.TryDeserialize(typeof(SgNpcPrivateCtorModel), privOmitted, out object? poFastRaw));
        Assert.Equal("priv-seed", Assert.IsType<SgNpcPrivateCtorModel>(poFastRaw).Tag);
        Assert.Equal("priv-seed", ReadViaCoreReader<SgNpcPrivateCtorModel>(privOmitted, reqPreserveCtx, expectFastPath: true).Tag);
        // Legacy mode (PreserveInitOnlyPropertyDefaults = false) also works on private [XmlConstructor] + init!
        Assert.True(legacyOffCtx.TryDeserialize(typeof(SgNpcPrivateCtorModel), privOmitted, out object? poLegRaw));
        Assert.Null(Assert.IsType<SgNpcPrivateCtorModel>(poLegRaw).Tag);
        Assert.Null(ReadViaCoreReader<SgNpcPrivateCtorModel>(privOmitted, legacyOffCtx, expectFastPath: true).Tag);

        // 4. [XmlText] + [XmlAttribute] positional record
        byte[] textXml = "<SgNpcTextRecord lang=\"en\">Hello World</SgNpcTextRecord>"u8.ToArray();
        Assert.True(legacyOffCtx.TryDeserialize(typeof(SgNpcTextRecord), textXml, out object? txtFastRaw));
        var txtFast = Assert.IsType<SgNpcTextRecord>(txtFastRaw);
        var txtCore = ReadViaCoreReader<SgNpcTextRecord>(textXml, legacyOffCtx, expectFastPath: true);
        Assert.Equal(new SgNpcTextRecord("en", "Hello World"), txtFast);
        Assert.Equal(new SgNpcTextRecord("en", "Hello World"), txtCore);

        // 5. PropertyNameCaseInsensitive = true and UnmappedMemberHandling.Disallow
        var ciCtx = new SgNpcDefaultContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        byte[] ciXml = "<SgNpcOrderLine sKu=\"ci-1\"><qUaNtItY>4</qUaNtItY><uNiTpRiCe>2.5</uNiTpRiCe></SgNpcOrderLine>"u8.ToArray();
        Assert.True(ciCtx.TryDeserialize(typeof(SgNpcOrderLine), ciXml, out object? ciFastRaw));
        var ciFast = Assert.IsType<SgNpcOrderLine>(ciFastRaw);
        var ciCore = ReadViaCoreReader<SgNpcOrderLine>(ciXml, ciCtx, expectFastPath: true);
        Assert.Equal(new SgNpcOrderLine("ci-1", 4, 2.5m), ciFast);
        Assert.Equal(new SgNpcOrderLine("ci-1", 4, 2.5m), ciCore);

        var strictCtx = new SgNpcDefaultContext(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        byte[] unmappedXml = "<SgNpcOrderLine sku=\"u1\"><Quantity>1</Quantity><UnitPrice>1</UnitPrice><Unknown>x</Unknown></SgNpcOrderLine>"u8.ToArray();
        Assert.False(strictCtx.TryDeserialize(typeof(SgNpcOrderLine), unmappedXml, out _));
        Assert.Throws<XmlProcessingException>(() => ReadViaCoreReader<SgNpcOrderLine>(unmappedXml, strictCtx, expectFastPath: true));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgNpcOrderLine>(unmappedXml, strictCtx));
    }

    [Fact]
    public void RespectRequiredConstructorParameters_And_RespectNullableAnnotations_EnforcedAcrossAllPositions()
    {
        var reqOpts = new XmlSerializerOptions { RespectRequiredConstructorParameters = true };
        var reqCtx = new SgNpcDefaultContext(new XmlSerializerOptions { RespectRequiredConstructorParameters = true });
        var nonReqCtx = SgNpcDefaultContext.Default;

        // Valid full graph succeeds directly on BOTH FastRead & CoreReader when RespectRequiredConstructorParameters = true!
        byte[] validHost = Encoding.UTF8.GetBytes(
            "<SgNpcReqParamHost code=\"H1\">" +
            "<Child><RequiredNum>10</RequiredNum></Child>" +
            "<ListItems><Item><RequiredNum>11</RequiredNum></Item></ListItems>" +
            "<Flat><RequiredNum>12</RequiredNum></Flat>" +
            "<MapItems><Entry key=\"k\"><Value><RequiredNum>13</RequiredNum></Value></Entry></MapItems>" +
            "<NestedListMap><Entry key=\"n\"><Value><Item><RequiredNum>14</RequiredNum></Item></Value></Entry></NestedListMap>" +
            "</SgNpcReqParamHost>");
        Assert.True(reqCtx.TryDeserialize(typeof(SgNpcReqParamHost), validHost, out object? okFastRaw));
        var okFast = Assert.IsType<SgNpcReqParamHost>(okFastRaw);
        var okCore = ReadViaCoreReader<SgNpcReqParamHost>(validHost, reqCtx, expectFastPath: true);
        foreach (var h in new[] { okFast, okCore })
        {
            Assert.Equal("H1", h.Code);
            Assert.Equal(new SgNpcReqParamChild(10, "def"), h.Child);
            Assert.Equal(11, h.ListItems![0].RequiredNum);
            Assert.Equal(12, h.FlatItems![0].RequiredNum);
            Assert.Equal(13, h.MapItems!["k"].RequiredNum);
            Assert.Equal(14, h.NestedListMap!["n"][0].RequiredNum);
        }

        // Missing required ctor parameter in EVERY position (root attr, nested self-closing, list item self-closing,
        // unwrapped item self-closing, dictionary value self-closing, dict-nested list item self-closing, and root list item)
        byte[][] failingHostCases =
        [
            "<SgNpcReqParamHost><Child><RequiredNum>1</RequiredNum></Child></SgNpcReqParamHost>"u8.ToArray(),
            "<SgNpcReqParamHost code=\"H1\" />"u8.ToArray(),
            "<SgNpcReqParamHost code=\"H1\"><Child /></SgNpcReqParamHost>"u8.ToArray(),
            "<SgNpcReqParamHost code=\"H1\"><Child></Child></SgNpcReqParamHost>"u8.ToArray(),
            "<SgNpcReqParamHost code=\"H1\"><Child><RequiredNum>1</RequiredNum></Child><ListItems><Item /></ListItems></SgNpcReqParamHost>"u8.ToArray(),
            "<SgNpcReqParamHost code=\"H1\"><Child><RequiredNum>1</RequiredNum></Child><Flat /></SgNpcReqParamHost>"u8.ToArray(),
            "<SgNpcReqParamHost code=\"H1\"><Child><RequiredNum>1</RequiredNum></Child><MapItems><Entry key=\"k\"><Value /></Entry></MapItems></SgNpcReqParamHost>"u8.ToArray(),
            "<SgNpcReqParamHost code=\"H1\"><Child><RequiredNum>1</RequiredNum></Child><NestedListMap><Entry key=\"n\"><Value><Item /></Value></Entry></NestedListMap></SgNpcReqParamHost>"u8.ToArray(),
        ];
        foreach (byte[] xml in failingHostCases)
        {
            Assert.False(reqCtx.TryDeserialize(typeof(SgNpcReqParamHost), xml, out _));
            Assert.Throws<XmlProcessingException>(() => ReadViaCoreReader<SgNpcReqParamHost>(xml, reqCtx, expectFastPath: true));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgNpcReqParamHost>(xml, reqCtx));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgNpcReqParamHost>(xml, reqOpts));
            // Same XML succeeds when RespectRequiredConstructorParameters = false!
            Assert.NotNull(S.Deserialize<SgNpcReqParamHost>(xml, nonReqCtx));
        }

        // Root collection item with self-closing element missing required ctor param
        byte[] rootListSelfClosing = "<List><Item /></List>"u8.ToArray();
        Assert.False(reqCtx.TryDeserialize(typeof(List<SgNpcReqParamChild>), rootListSelfClosing, out _));
        Assert.Throws<XmlProcessingException>(() => ReadViaCoreReader<List<SgNpcReqParamChild>>(rootListSelfClosing, reqCtx, expectFastPath: true));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<List<SgNpcReqParamChild>>(rootListSelfClosing, reqCtx));
        Assert.True(nonReqCtx.TryDeserialize(typeof(List<SgNpcReqParamChild>), rootListSelfClosing, out object? nonReqList));
        Assert.Equal(0, Assert.IsType<List<SgNpcReqParamChild>>(nonReqList)[0].RequiredNum);

        // RespectNullableAnnotations = true rejects xsi:nil on non-nullable nested object, list, and value type
        var nullCtx = new SgNpcDefaultContext(new XmlSerializerOptions { RespectNullableAnnotations = true });
        byte[] nilCustomer =
            "<SgNpcOrder id=\"N1\"><Customer xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><Lines /></SgNpcOrder>"u8.ToArray();
        Assert.False(nullCtx.TryDeserialize(typeof(SgNpcOrder), nilCustomer, out _));
        Assert.Throws<XmlProcessingException>(() => ReadViaCoreReader<SgNpcOrder>(nilCustomer, nullCtx, expectFastPath: true));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgNpcOrder>(nilCustomer, nullCtx));

        byte[] nilQuantity =
            "<SgNpcOrderLine sku=\"Q1\"><Quantity xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><UnitPrice>1</UnitPrice></SgNpcOrderLine>"u8.ToArray();
        Assert.False(nullCtx.TryDeserialize(typeof(SgNpcOrderLine), nilQuantity, out _));
        Assert.Throws<XmlProcessingException>(() => ReadViaCoreReader<SgNpcOrderLine>(nilQuantity, nullCtx, expectFastPath: true));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgNpcOrderLine>(nilQuantity, nullCtx));
    }

    [Fact]
    public void ClosedGeneric_NestedClass_And_DerivedRecordHierarchy_HitFastReadAndCoreReader()
    {
        var defCtx = SgNpcDefaultContext.Default;
        var metaCtx = SgNpcMetadataContext.Default;
        var line = new SgNpcOrderLine("G1", 3, 9.99m, "ok");

        // Closed generic record
        var env = new SgNpcEnvelope<SgNpcOrderLine>("ENV-1", line);
        Assert.True(defCtx.TrySerialize(typeof(SgNpcEnvelope<SgNpcOrderLine>), env, out byte[]? envBytes));
        Assert.Equal(S.Serialize(env), Encoding.UTF8.GetString(envBytes!));
        Assert.True(defCtx.TryDeserialize(typeof(SgNpcEnvelope<SgNpcOrderLine>), envBytes!, out object? envFast));
        Assert.Equal(env, Assert.IsType<SgNpcEnvelope<SgNpcOrderLine>>(envFast));
        Assert.Equal(env, ReadViaCoreReader<SgNpcEnvelope<SgNpcOrderLine>>(envBytes!, defCtx, expectFastPath: true));
        Assert.Equal(env, S.Deserialize<SgNpcEnvelope<SgNpcOrderLine>>(envBytes!, metaCtx));

        // Nested record class
        var nested = new SgNpcContainer.NestedRecord(77, line);
        Assert.True(defCtx.TrySerialize(typeof(SgNpcContainer.NestedRecord), nested, out byte[]? nestedBytes));
        Assert.Equal(S.Serialize(nested), Encoding.UTF8.GetString(nestedBytes!));
        Assert.True(defCtx.TryDeserialize(typeof(SgNpcContainer.NestedRecord), nestedBytes!, out object? nestedFast));
        Assert.Equal(nested, Assert.IsType<SgNpcContainer.NestedRecord>(nestedFast));
        Assert.Equal(nested, ReadViaCoreReader<SgNpcContainer.NestedRecord>(nestedBytes!, defCtx, expectFastPath: true));
        Assert.Equal(nested, S.Deserialize<SgNpcContainer.NestedRecord>(nestedBytes!, metaCtx));

        // Derived record hierarchy
        var derived = new SgNpcDerivedRecord("DER-1", "extra-val", [line]);
        Assert.True(defCtx.TrySerialize(typeof(SgNpcDerivedRecord), derived, out byte[]? derivedBytes));
        Assert.Equal(S.Serialize(derived), Encoding.UTF8.GetString(derivedBytes!));
        Assert.True(defCtx.TryDeserialize(typeof(SgNpcDerivedRecord), derivedBytes!, out object? derivedFast));
        var dFast = Assert.IsType<SgNpcDerivedRecord>(derivedFast);
        var dCore = ReadViaCoreReader<SgNpcDerivedRecord>(derivedBytes!, defCtx, expectFastPath: true);
        var dMeta = S.Deserialize<SgNpcDerivedRecord>(derivedBytes!, metaCtx)!;
        foreach (var d in new[] { dFast, dCore, dMeta })
        {
            Assert.Equal("DER-1", d.Id);
            Assert.Equal("extra-val", d.Extra);
            Assert.Equal([line], d.Lines);
        }
    }

    [Fact]
    public void CyclicPositionalRecords_HitFastReadAndCoreReader_AndEnforceMaxDepth()
    {
        var defCtx = SgNpcDefaultContext.Default;
        var metaCtx = SgNpcMetadataContext.Default;

        // 1. Self-referential TreeNode (direct child + list of children)
        var tree = new SgNpcTreeNode(
            "root",
            new SgNpcTreeNode("left", new SgNpcTreeNode("leaf")),
            [new SgNpcTreeNode("c1"), new SgNpcTreeNode("c2", new SgNpcTreeNode("c2-sub"))]);
        byte[] treeBytes = S.SerializeToUtf8Bytes(tree, metaCtx);
        Assert.Equal(S.Serialize(tree), Encoding.UTF8.GetString(treeBytes));
        Assert.True(defCtx.TryDeserialize(typeof(SgNpcTreeNode), treeBytes, out object? treeFastRaw));
        var treeFast = Assert.IsType<SgNpcTreeNode>(treeFastRaw);
        var treeCore = ReadViaCoreReader<SgNpcTreeNode>(treeBytes, defCtx, expectFastPath: true);
        var treeMeta = S.Deserialize<SgNpcTreeNode>(treeBytes, metaCtx)!;
        foreach (var t in new[] { treeFast, treeCore, treeMeta })
        {
            Assert.Equal("root", t.Name);
            Assert.Equal("leaf", t.Child!.Child!.Name);
            Assert.Equal(2, t.Children!.Count);
            Assert.Equal("c2-sub", t.Children[1].Child!.Name);
        }

        // 2. Mutually recursive MutualA <-> MutualB
        var mutual = new SgNpcMutualA("a1", new SgNpcMutualB(10, new SgNpcMutualA("a2")));
        byte[] mutualBytes = S.SerializeToUtf8Bytes(mutual, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgNpcMutualA), mutualBytes, out object? mutFastRaw));
        var mutFast = Assert.IsType<SgNpcMutualA>(mutFastRaw);
        var mutCore = ReadViaCoreReader<SgNpcMutualA>(mutualBytes, defCtx, expectFastPath: true);
        Assert.Equal(mutual, mutFast);
        Assert.Equal(mutual, mutCore);

        // 3. Dictionary-cyclic DictNode
        var dictNode = new SgNpcDictNode("root", new Dictionary<string, SgNpcDictNode>(StringComparer.Ordinal)
        {
            ["east"] = new SgNpcDictNode("branch", new Dictionary<string, SgNpcDictNode>(StringComparer.Ordinal)
            {
                ["end"] = new SgNpcDictNode("leaf"),
            }),
        });
        byte[] dictNodeBytes = S.SerializeToUtf8Bytes(dictNode, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgNpcDictNode), dictNodeBytes, out object? dnFastRaw));
        var dnFast = Assert.IsType<SgNpcDictNode>(dnFastRaw);
        var dnCore = ReadViaCoreReader<SgNpcDictNode>(dictNodeBytes, defCtx, expectFastPath: true);
        Assert.Equal("leaf", dnFast.Links!["east"].Links!["end"].Name);
        Assert.Equal("leaf", dnCore.Links!["east"].Links!["end"].Name);

        // 4. MaxDepth enforcement (> 64 nested levels) on both FastRead and CoreReader
        var deepSb = new StringBuilder();
        for (int i = 0; i < 70; i++)
            deepSb.Append(i == 0 ? "<SgNpcTreeNode><Name>n</Name>" : "<Child><Name>n</Name>");
        for (int i = 69; i >= 0; i--)
            deepSb.Append(i == 0 ? "</SgNpcTreeNode>" : "</Child>");
        byte[] deepBytes = Encoding.UTF8.GetBytes(deepSb.ToString());
        Assert.False(defCtx.TryDeserialize(typeof(SgNpcTreeNode), deepBytes, out _));
        Assert.ThrowsAny<XmlProcessingException>(() => ReadViaCoreReader<SgNpcTreeNode>(deepBytes, defCtx, expectFastPath: true));
        Assert.ThrowsAny<XmlProcessingException>(() => S.Deserialize<SgNpcTreeNode>(deepBytes, defCtx));

        // Custom MaxDepth = 3
        var shallowCtx = new SgNpcDefaultContext(new XmlSerializerOptions { MaxDepth = 3 });
        Assert.ThrowsAny<XmlProcessingException>(() => S.Deserialize<SgNpcTreeNode>(treeBytes, shallowCtx));
    }

    [Theory]
    [InlineData(LanguageVersion.CSharp10, NullableContextOptions.Enable)]
    [InlineData(LanguageVersion.CSharp10, NullableContextOptions.Disable)]
    [InlineData(LanguageVersion.Latest, NullableContextOptions.Enable)]
    [InlineData(LanguageVersion.Latest, NullableContextOptions.Disable)]
    public void GeneratedCode_CompilesZeroWarnings_WithoutImplicitUsings_AcrossLanguageVersionsAndNullability(
        LanguageVersion langVersion,
        NullableContextOptions nullableOptions)
    {
        string n = nullableOptions == NullableContextOptions.Enable ? "?" : "";
        string source = $$"""
            namespace ProbeNs
            {
                public sealed record Leaf(string Code, int Qty = 1);
                public sealed record Node(
                    string Name,
                    Node{{n}} Next = null,
                    global::System.Collections.Generic.List<Node>{{n}} Kids = null);
                public sealed record Order(
                    string Id,
                    Leaf Primary,
                    global::System.Collections.Generic.List<Leaf{{n}}> Lines,
                    global::System.Collections.Generic.Dictionary<string, Leaf>{{n}} BySku = null,
                    global::System.Collections.Frozen.FrozenDictionary<string, Leaf>{{n}} FrozenBySku = null,
                    global::System.Collections.Frozen.FrozenSet<Leaf>{{n}} FrozenSet = null,
                    global::System.Collections.ObjectModel.ReadOnlyCollection<Leaf>{{n}} RoLines = null,
                    global::System.Collections.Immutable.ImmutableArray<Leaf>? ImmLines = null);
                public sealed class PrivateCtorHost
                {
                    [global::CoreXml.Serialization.XmlConstructor]
                    private PrivateCtorHost(string id, Leaf leaf) { Id = id; Leaf = leaf; }
                    public string Id { get; }
                    public Leaf Leaf { get; }
                    public string Tag { get; init; } = "seed";
                    [global::System.Diagnostics.CodeAnalysis.DisallowNull]
                    public string{{n}} DisallowScalar { get; set; }
                    [global::System.Diagnostics.CodeAnalysis.DisallowNull]
                    public int? DisallowInt { get; set; }
                    [global::System.Diagnostics.CodeAnalysis.DisallowNull]
                    public Leaf{{n}} DisallowChild { get; set; }
                    [global::System.Diagnostics.CodeAnalysis.DisallowNull]
                    public global::System.Collections.Generic.List<Leaf>{{n}} DisallowWrapped { get; set; }
                    [global::System.Diagnostics.CodeAnalysis.DisallowNull]
                    [global::CoreXml.Serialization.XmlElement("Extra")]
                    public global::System.Collections.Generic.List<Leaf>{{n}} DisallowUnwrapped { get; set; }
                }

                [global::CoreXml.Serialization.XmlSerializable(typeof(Order))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(Node))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(PrivateCtorHost))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(global::System.Collections.Generic.List<Leaf>))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(global::System.Collections.Generic.Dictionary<string, Leaf>))]
                public partial class DefaultCtx : global::CoreXml.Serialization.XmlSerializerContext { }

                [global::CoreXml.Serialization.XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]
                [global::CoreXml.Serialization.XmlSerializable(typeof(PrivateCtorHost))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(Order))]
                public partial class PreserveCtx : global::CoreXml.Serialization.XmlSerializerContext { }
            }
            """;

        var parse = new CSharpParseOptions(langVersion);
        var compilation = CSharpCompilation.Create(
            "ZeroWarnNestedCtorProbe",
            [CSharpSyntaxTree.ParseText(source, parse)],
            s_references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: nullableOptions));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out _);
        var run = driver.GetRunResult();

        Assert.Empty(run.Diagnostics);
        Assert.Equal(2, Assert.Single(run.Results).GeneratedSources.Length);
        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        Assert.DoesNotContain(emit.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }
}
