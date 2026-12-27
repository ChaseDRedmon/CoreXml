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
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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

[NonParallelizable]
public sealed class SourceGenNestedParameterizedCtorTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> s_references = CoreXml.TestSupport.RoslynTestReferences.Full;

    private static T ReadViaCoreReader<T>(byte[] utf8, XmlSerializerContext ctx, bool expectFastPath = true)
    {
        using var ms = new MemoryStream(utf8);
        using var reader = ctx.Options.CreateCandidateReader(ms);
        reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
        bool hit = ctx.TryDeserialize(typeof(T), reader, out object? obj);
        hit.ShouldBe(expectFastPath);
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
            hit.ShouldBe(expectFastPath);
            if (!hit)
                return S.Serialize(value, ctx);
        }
        return sw.ToString();
    }

    private static async Task<string> WriteViaPipeAsync<T>(T value, XmlSerializerContext ctx, bool expectFastPath = true)
    {
        var pipe = new Pipe();
        bool hit = ctx.TrySerializeAsync(typeof(T), value, pipe.Writer, CancellationToken.None, out Task? task);
        hit.ShouldBe(expectFastPath);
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
        actual.Id.ShouldBe(expected.Id);
        actual.Customer.ShouldBe(expected.Customer);
        actual.Lines.ShouldBe(expected.Lines);
        actual.Backordered.ShouldBe(expected.Backordered);
        actual.BySku.ShouldBe(expected.BySku);
        actual.FrozenBySku.ShouldNotBeNull();
        actual.FrozenBySku!.Count.ShouldBe(expected.FrozenBySku!.Count);
        actual.FrozenBySku["SKU-1"].ShouldBe(expected.FrozenBySku["SKU-1"]);
        actual.ImmBySku.ShouldNotBeNull();
        actual.ImmBySku!.Count.ShouldBe(expected.ImmBySku!.Count);
        actual.ImmBySku["SKU-2"].ShouldBe(expected.ImmBySku["SKU-2"]);
        expected.Tags!.SetEquals(actual.Tags!).ShouldBeTrue();
        expected.FrozenTags!.SetEquals(actual.FrozenTags!).ShouldBeTrue();
        actual.RoLines.ShouldBe(expected.RoLines);
        actual.ImmLines.ShouldBe<SgNpcOrderLine>(expected.ImmLines);
        actual.Note.ShouldBe(expected.Note);
    }

    [Test]
    public async Task DeepPositionalRecordGraph_HitsAllFastPaths_WithExactReflectionAndMetadataParity()
    {
        var defCtx = SgNpcDefaultContext.Default;
        var metaCtx = SgNpcMetadataContext.Default;
        SgNpcOrder sample = CreateSampleOrder();

        string reflXml = S.Serialize(sample);
        string metaXml = S.Serialize(sample, metaCtx);
        defCtx.TrySerializeToString(typeof(SgNpcOrder), sample, out string? fastStrXml).ShouldBeTrue();
        defCtx.TrySerialize(typeof(SgNpcOrder), sample, out byte[]? fastBytes).ShouldBeTrue();
        string coreWriterXml = WriteViaCoreWriter(sample, defCtx, expectFastPath: true);
        string pipeXml = await WriteViaPipeAsync(sample, defCtx, expectFastPath: true);

        metaXml.ShouldBe(reflXml);
        fastStrXml.ShouldBe(reflXml);
        Encoding.UTF8.GetString(fastBytes!).ShouldBe(reflXml);
        coreWriterXml.ShouldBe(reflXml);
        pipeXml.ShouldBe(reflXml);

        // Deserialize across Reflection, Metadata, FastRead, and CoreReader
        SgNpcOrder reflObj = S.Deserialize<SgNpcOrder>(fastBytes!)!;
        SgNpcOrder metaObj = S.Deserialize<SgNpcOrder>(fastBytes!, metaCtx)!;
        defCtx.TryDeserialize(typeof(SgNpcOrder), fastBytes!, out object? fastObjRaw).ShouldBeTrue();
        SgNpcOrder fastObj = fastObjRaw.ShouldBeOfType<SgNpcOrder>();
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
        defCtx.TryDeserialize(typeof(SgNpcOrder), minimalXml, out object? minFastRaw).ShouldBeTrue();
        SgNpcOrder minFast = minFastRaw.ShouldBeOfType<SgNpcOrder>();
        SgNpcOrder minCore = ReadViaCoreReader<SgNpcOrder>(minimalXml, defCtx, expectFastPath: true);

        foreach (var got in new[] { minRefl, minMeta, minFast, minCore })
        {
            got.Id.ShouldBe("ORD-MIN");
            got.Customer.Billing.Zip.ShouldBe("00000");
            got.Customer.Shipping.ShouldBeNull();
            got.Lines.ShouldBeEmpty();
            got.Backordered.ShouldBeNull();
            got.BySku.ShouldBeNull();
            got.FrozenBySku.ShouldBeNull();
            got.ImmBySku.ShouldBeNull();
            got.Tags.ShouldBeNull();
            got.FrozenTags.ShouldBeNull();
            got.RoLines.ShouldBeNull();
            got.ImmLines.IsDefault.ShouldBeTrue();
            got.Note.ShouldBe("default-note");
        }
    }

    [Test]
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
            defCtx.TrySerialize(typeof(T), value, out byte[]? fastBytes).ShouldBeTrue();
            string coreXml = WriteViaCoreWriter(value, defCtx, expectFastPath: true);
            metaXml.ShouldBe(reflXml);
            Encoding.UTF8.GetString(fastBytes!).ShouldBe(reflXml);
            coreXml.ShouldBe(reflXml);

            T reflGot = S.Deserialize<T>(fastBytes!)!;
            T metaGot = S.Deserialize<T>(fastBytes!, metaCtx)!;
            defCtx.TryDeserialize(typeof(T), fastBytes!, out object? fastRaw).ShouldBeTrue();
            T fastGot = fastRaw.ShouldBeAssignableTo<T>()!;
            T coreGot = ReadViaCoreReader<T>(fastBytes!, defCtx, expectFastPath: true);

            assertEqual(value, reflGot);
            assertEqual(value, metaGot);
            assertEqual(value, fastGot);
            assertEqual(value, coreGot);
        }

        RoundTrip<List<SgNpcOrderLine>>([l1, l2], (e, a) => a.ShouldBe(e));
        RoundTrip<SgNpcOrderLine[]>([l1, l2], (e, a) => a.ShouldBe(e));
        RoundTrip<FrozenSet<SgNpcTag>>(new[] { t1, t2 }.ToFrozenSet(), (e, a) => e.SetEquals(a).ShouldBeTrue());
        RoundTrip<ReadOnlyCollection<SgNpcOrderLine>>(new([l1, l2]), (e, a) => a.ShouldBe(e));
        RoundTrip<ImmutableArray<SgNpcOrderLine>>([l1, l2], (e, a) => a.ShouldBe<SgNpcOrderLine>(e));
        RoundTrip<Dictionary<string, SgNpcOrderLine>>(
            new(StringComparer.Ordinal) { ["x"] = l1, ["y"] = l2 },
            (e, a) => a.ShouldBe(e));
        RoundTrip<FrozenDictionary<string, SgNpcOrderLine>>(
            new Dictionary<string, SgNpcOrderLine>(StringComparer.Ordinal) { ["x"] = l1, ["y"] = l2 }.ToFrozenDictionary(StringComparer.Ordinal),
            (e, a) => { a.Count.ShouldBe(e.Count); a["x"].ShouldBe(e["x"]); a["y"].ShouldBe(e["y"]); });
        RoundTrip<ImmutableDictionary<string, SgNpcOrderLine>>(
            ImmutableDictionary<string, SgNpcOrderLine>.Empty.Add("x", l1).Add("y", l2),
            (e, a) => { a.Count.ShouldBe(e.Count); a["x"].ShouldBe(e["x"]); a["y"].ShouldBe(e["y"]); });
    }

    [Test]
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
                host.Items.Count.ShouldBe(2);
                host.Items[0].V.ShouldBe(1);
                host.Items[1].V.ShouldBe(3);
                host.Other.V.ShouldBe(4);
                host.Extra!.V.ShouldBe(2);
                return trace;
            }
            finally { SgNpcTrace.Current.Value = null; }
        }

        NUnit.Framework.Assert.That(RunWithTrace(() => S.Deserialize<SgNpcInterleavedHost>(validXml)!), Is.EqualTo(expectedOrder).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(RunWithTrace(() => S.Deserialize<SgNpcInterleavedHost>(validXml, metaCtx)!), Is.EqualTo(expectedOrder).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(RunWithTrace(() =>
        {
            defCtx.TryDeserialize(typeof(SgNpcInterleavedHost), validXml, out object? o).ShouldBeTrue();
            return o.ShouldBeOfType<SgNpcInterleavedHost>();
        }), Is.EqualTo(expectedOrder).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(RunWithTrace(() => ReadViaCoreReader<SgNpcInterleavedHost>(validXml, defCtx, expectFastPath: true)), Is.EqualTo(expectedOrder).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        // Malformed trailing XML: FastRead MUST decline with ZERO constructor/setter invocations!
        byte[] trailingXml =
            "<SgNpcInterleavedHost><A><V>1</V></A><Extra><V>2</V></Extra><A><V>3</V></A><Other><V>4</V></Other></SgNpcInterleavedHost><junk/>"u8.ToArray();
        var purityTrace = new List<string>();
        SgNpcTrace.Current.Value = purityTrace;
        try
        {
            defCtx.TryDeserialize(typeof(SgNpcInterleavedHost), trailingXml, out _).ShouldBeFalse();
            purityTrace.ShouldBeEmpty();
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
                var ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(act);
                ex.Message.ShouldBe("extra-boom");
                NUnit.Framework.Assert.That(trace, Is.EqualTo(expectedThrowOrder).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            finally { SgNpcTrace.Current.Value = null; }
        }
    }

    [Test]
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
        defCtx.TrySerialize(typeof(SgNpcInvoice), invoice, out byte[]? fastBytes).ShouldBeTrue();
        string coreXml = WriteViaCoreWriter(invoice, defCtx, expectFastPath: true);
        metaXml.ShouldBe(reflXml);
        Encoding.UTF8.GetString(fastBytes!).ShouldBe(reflXml);
        coreXml.ShouldBe(reflXml);

        // Valid FastRead calls leaf converter exact 3 times (Primary + 2 Extras)
        int before = Volatile.Read(ref SgNpcLeafMoneyConverter.ReadCalls);
        defCtx.TryDeserialize(typeof(SgNpcInvoice), fastBytes!, out object? fastRaw).ShouldBeTrue();
        Volatile.Read(ref SgNpcLeafMoneyConverter.ReadCalls).ShouldBe(before + 3);
        var fastObj = fastRaw.ShouldBeOfType<SgNpcInvoice>();
        fastObj.Primary.ShouldBe(invoice.Primary);
        fastObj.Extras.ShouldBe(invoice.Extras);

        // CoreReader parity
        before = Volatile.Read(ref SgNpcLeafMoneyConverter.ReadCalls);
        var coreObj = ReadViaCoreReader<SgNpcInvoice>(fastBytes!, defCtx, expectFastPath: true);
        Volatile.Read(ref SgNpcLeafMoneyConverter.ReadCalls).ShouldBe(before + 3);
        coreObj.Primary.ShouldBe(invoice.Primary);
        coreObj.Extras.ShouldBe(invoice.Extras);

        // Malformed trailing XML: FastRead MUST decline with ZERO converter calls!
        byte[] malformed = Encoding.UTF8.GetBytes(reflXml + "<trailing/>");
        before = Volatile.Read(ref SgNpcLeafMoneyConverter.ReadCalls);
        defCtx.TryDeserialize(typeof(SgNpcInvoice), malformed, out _).ShouldBeFalse();
        Volatile.Read(ref SgNpcLeafMoneyConverter.ReadCalls).ShouldBe(before);
    }

    [Test]
    public void XmlConstructor_PrivateCtor_InitRequired_BitExactDefaults_And_OptionsParity()
    {
        // 1. Bit-exact optional defaults, [DefaultValue], PreserveInitOnlyPropertyDefaults = false vs true, WhenReading
        byte[] minimalAnnotated = "<SgNpcAnnotatedModel id=\"A1\"><IgnoredOnRead>wire-ignored</IgnoredOnRead></SgNpcAnnotatedModel>"u8.ToArray();

        // PreserveInitOnlyPropertyDefaults = false, ApplyDefaultValuesOnRead = false
        var legacyOffCtx = SgNpcDefaultContext.Default;
        legacyOffCtx.TryDeserialize(typeof(SgNpcAnnotatedModel), minimalAnnotated, out object? legOffRaw).ShouldBeTrue();
        var legOffFast = legOffRaw.ShouldBeOfType<SgNpcAnnotatedModel>();
        var legOffCore = ReadViaCoreReader<SgNpcAnnotatedModel>(minimalAnnotated, legacyOffCtx, expectFastPath: true);
        var legOffMeta = S.Deserialize<SgNpcAnnotatedModel>(minimalAnnotated, SgNpcMetadataContext.Default)!;
        foreach (var m in new[] { legOffFast, legOffCore, legOffMeta })
        {
            m.Id.ShouldBe("A1");
            m.Primary.ShouldBeNull();
            m.Count.ShouldBe(42);
            m.Label.ShouldBe("abc");
            double.IsNaN(m.Ratio).ShouldBeTrue();
            BitConverter.DoubleToInt64Bits(m.NegZero).ShouldBe(BitConverter.DoubleToInt64Bits(-0.0d));
            m.Priority.ShouldBe(SgNpcPriority.High);
            m.SeededInit.ShouldBeNull(); // legacy mode zeroes omitted init-only
            m.PostDefault.ShouldBeNull();
            m.IgnoredOnRead.ShouldBe("kept-on-read");
        }

        // PreserveInitOnlyPropertyDefaults = true, ApplyDefaultValuesOnRead = true
        var preserveOnOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true, ApplyDefaultValuesOnRead = true };
        var preserveOnCtx = new SgNpcPreserveInitContext(new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true, ApplyDefaultValuesOnRead = true });
        var preserveRefl = S.Deserialize<SgNpcAnnotatedModel>(minimalAnnotated, preserveOnOpts)!;
        preserveOnCtx.TryDeserialize(typeof(SgNpcAnnotatedModel), minimalAnnotated, out object? presFastRaw).ShouldBeTrue();
        var presFast = presFastRaw.ShouldBeOfType<SgNpcAnnotatedModel>();
        var presCore = ReadViaCoreReader<SgNpcAnnotatedModel>(minimalAnnotated, preserveOnCtx, expectFastPath: true);
        foreach (var m in new[] { preserveRefl, presFast, presCore })
        {
            m.Id.ShouldBe("A1");
            m.Count.ShouldBe(77); // [DefaultValue(77)] wins over ctor default 42 when ApplyDefaultValuesOnRead = true
            m.SeededInit.ShouldBe("seeded-init"); // preserved!
            m.PostDefault.ShouldBe("post-default");
            m.IgnoredOnRead.ShouldBe("kept-on-read");
        }

        // 2. Post-ctor C# required + init properties with PreserveInitOnlyPropertyDefaults = true vs false
        byte[] reqPostXml = "<SgNpcRequiredPostCtorModel id=\"R1\"><Billing><Street>1st</Street><City>Boston</City></Billing><Channel>web</Channel></SgNpcRequiredPostCtorModel>"u8.ToArray();
        var reqPreserveCtx = SgNpcPreserveInitContext.Default;
        reqPreserveCtx.TryDeserialize(typeof(SgNpcRequiredPostCtorModel), reqPostXml, out object? rpFastRaw).ShouldBeTrue();
        var rpFast = rpFastRaw.ShouldBeOfType<SgNpcRequiredPostCtorModel>();
        var rpCore = ReadViaCoreReader<SgNpcRequiredPostCtorModel>(reqPostXml, reqPreserveCtx, expectFastPath: true);
        foreach (var m in new[] { rpFast, rpCore })
        {
            m.Id.ShouldBe("R1");
            m.Billing.City.ShouldBe("Boston");
            m.Channel.ShouldBe("web");
            m.Region.ShouldBe("us-east");
        }

        // Missing required Channel fails on both FastRead and CoreReader
        byte[] missingChannel = "<SgNpcRequiredPostCtorModel id=\"R1\"><Billing><Street>1st</Street><City>Boston</City></Billing></SgNpcRequiredPostCtorModel>"u8.ToArray();
        reqPreserveCtx.TryDeserialize(typeof(SgNpcRequiredPostCtorModel), missingChannel, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadViaCoreReader<SgNpcRequiredPostCtorModel>(missingChannel, reqPreserveCtx, expectFastPath: true));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgNpcRequiredPostCtorModel>(missingChannel, reqPreserveCtx));

        // 3. Private [XmlConstructor] with nested record and init property
        var privInstance = SgNpcPrivateCtorModel.Create("PRIV-1", new SgNpcOrderLine("S1", 2, 3.5m), "custom-tag");
        byte[] privXml = S.SerializeToUtf8Bytes(privInstance, reqPreserveCtx);
        reqPreserveCtx.TryDeserialize(typeof(SgNpcPrivateCtorModel), privXml, out object? privFastRaw).ShouldBeTrue();
        var privFast = privFastRaw.ShouldBeOfType<SgNpcPrivateCtorModel>();
        var privCore = ReadViaCoreReader<SgNpcPrivateCtorModel>(privXml, reqPreserveCtx, expectFastPath: true);
        foreach (var m in new[] { privFast, privCore })
        {
            m.Code.ShouldBe("PRIV-1");
            m.Line.Sku.ShouldBe("S1");
            m.Tag.ShouldBe("custom-tag");
        }
        // Omitted init property on private ctor model preserves seed under PreserveInitOnlyPropertyDefaults = true
        byte[] privOmitted = "<SgNpcPrivateCtorModel><Code>P2</Code><Line sku=\"S2\"><Quantity>1</Quantity><UnitPrice>1</UnitPrice></Line></SgNpcPrivateCtorModel>"u8.ToArray();
        reqPreserveCtx.TryDeserialize(typeof(SgNpcPrivateCtorModel), privOmitted, out object? poFastRaw).ShouldBeTrue();
        poFastRaw.ShouldBeOfType<SgNpcPrivateCtorModel>().Tag.ShouldBe("priv-seed");
        ReadViaCoreReader<SgNpcPrivateCtorModel>(privOmitted, reqPreserveCtx, expectFastPath: true).Tag.ShouldBe("priv-seed");
        // Legacy mode (PreserveInitOnlyPropertyDefaults = false) also works on private [XmlConstructor] + init!
        legacyOffCtx.TryDeserialize(typeof(SgNpcPrivateCtorModel), privOmitted, out object? poLegRaw).ShouldBeTrue();
        poLegRaw.ShouldBeOfType<SgNpcPrivateCtorModel>().Tag.ShouldBeNull();
        ReadViaCoreReader<SgNpcPrivateCtorModel>(privOmitted, legacyOffCtx, expectFastPath: true).Tag.ShouldBeNull();

        // 4. [XmlText] + [XmlAttribute] positional record
        byte[] textXml = "<SgNpcTextRecord lang=\"en\">Hello World</SgNpcTextRecord>"u8.ToArray();
        legacyOffCtx.TryDeserialize(typeof(SgNpcTextRecord), textXml, out object? txtFastRaw).ShouldBeTrue();
        var txtFast = txtFastRaw.ShouldBeOfType<SgNpcTextRecord>();
        var txtCore = ReadViaCoreReader<SgNpcTextRecord>(textXml, legacyOffCtx, expectFastPath: true);
        txtFast.ShouldBe(new SgNpcTextRecord("en", "Hello World"));
        txtCore.ShouldBe(new SgNpcTextRecord("en", "Hello World"));

        // 5. PropertyNameCaseInsensitive = true and UnmappedMemberHandling.Disallow
        var ciCtx = new SgNpcDefaultContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        byte[] ciXml = "<SgNpcOrderLine sKu=\"ci-1\"><qUaNtItY>4</qUaNtItY><uNiTpRiCe>2.5</uNiTpRiCe></SgNpcOrderLine>"u8.ToArray();
        ciCtx.TryDeserialize(typeof(SgNpcOrderLine), ciXml, out object? ciFastRaw).ShouldBeTrue();
        var ciFast = ciFastRaw.ShouldBeOfType<SgNpcOrderLine>();
        var ciCore = ReadViaCoreReader<SgNpcOrderLine>(ciXml, ciCtx, expectFastPath: true);
        ciFast.ShouldBe(new SgNpcOrderLine("ci-1", 4, 2.5m));
        ciCore.ShouldBe(new SgNpcOrderLine("ci-1", 4, 2.5m));

        var strictCtx = new SgNpcDefaultContext(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        byte[] unmappedXml = "<SgNpcOrderLine sku=\"u1\"><Quantity>1</Quantity><UnitPrice>1</UnitPrice><Unknown>x</Unknown></SgNpcOrderLine>"u8.ToArray();
        strictCtx.TryDeserialize(typeof(SgNpcOrderLine), unmappedXml, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadViaCoreReader<SgNpcOrderLine>(unmappedXml, strictCtx, expectFastPath: true));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgNpcOrderLine>(unmappedXml, strictCtx));
    }

    [Test]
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
        reqCtx.TryDeserialize(typeof(SgNpcReqParamHost), validHost, out object? okFastRaw).ShouldBeTrue();
        var okFast = okFastRaw.ShouldBeOfType<SgNpcReqParamHost>();
        var okCore = ReadViaCoreReader<SgNpcReqParamHost>(validHost, reqCtx, expectFastPath: true);
        foreach (var h in new[] { okFast, okCore })
        {
            h.Code.ShouldBe("H1");
            h.Child.ShouldBe(new SgNpcReqParamChild(10, "def"));
            h.ListItems![0].RequiredNum.ShouldBe(11);
            h.FlatItems![0].RequiredNum.ShouldBe(12);
            h.MapItems!["k"].RequiredNum.ShouldBe(13);
            h.NestedListMap!["n"][0].RequiredNum.ShouldBe(14);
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
            reqCtx.TryDeserialize(typeof(SgNpcReqParamHost), xml, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadViaCoreReader<SgNpcReqParamHost>(xml, reqCtx, expectFastPath: true));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgNpcReqParamHost>(xml, reqCtx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgNpcReqParamHost>(xml, reqOpts));
            // Same XML succeeds when RespectRequiredConstructorParameters = false!
            S.Deserialize<SgNpcReqParamHost>(xml, nonReqCtx).ShouldNotBeNull();
        }

        // Root collection item with self-closing element missing required ctor param
        byte[] rootListSelfClosing = "<List><Item /></List>"u8.ToArray();
        reqCtx.TryDeserialize(typeof(List<SgNpcReqParamChild>), rootListSelfClosing, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadViaCoreReader<List<SgNpcReqParamChild>>(rootListSelfClosing, reqCtx, expectFastPath: true));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<List<SgNpcReqParamChild>>(rootListSelfClosing, reqCtx));
        nonReqCtx.TryDeserialize(typeof(List<SgNpcReqParamChild>), rootListSelfClosing, out object? nonReqList).ShouldBeTrue();
        nonReqList.ShouldBeOfType<List<SgNpcReqParamChild>>()[0].RequiredNum.ShouldBe(0);

        // RespectNullableAnnotations = true rejects xsi:nil on non-nullable nested object, list, and value type
        var nullCtx = new SgNpcDefaultContext(new XmlSerializerOptions { RespectNullableAnnotations = true });
        byte[] nilCustomer =
            "<SgNpcOrder id=\"N1\"><Customer xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><Lines /></SgNpcOrder>"u8.ToArray();
        nullCtx.TryDeserialize(typeof(SgNpcOrder), nilCustomer, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadViaCoreReader<SgNpcOrder>(nilCustomer, nullCtx, expectFastPath: true));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgNpcOrder>(nilCustomer, nullCtx));

        byte[] nilQuantity =
            "<SgNpcOrderLine sku=\"Q1\"><Quantity xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><UnitPrice>1</UnitPrice></SgNpcOrderLine>"u8.ToArray();
        nullCtx.TryDeserialize(typeof(SgNpcOrderLine), nilQuantity, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadViaCoreReader<SgNpcOrderLine>(nilQuantity, nullCtx, expectFastPath: true));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgNpcOrderLine>(nilQuantity, nullCtx));
    }

    [Test]
    public void ClosedGeneric_NestedClass_And_DerivedRecordHierarchy_HitFastReadAndCoreReader()
    {
        var defCtx = SgNpcDefaultContext.Default;
        var metaCtx = SgNpcMetadataContext.Default;
        var line = new SgNpcOrderLine("G1", 3, 9.99m, "ok");

        // Closed generic record
        var env = new SgNpcEnvelope<SgNpcOrderLine>("ENV-1", line);
        defCtx.TrySerialize(typeof(SgNpcEnvelope<SgNpcOrderLine>), env, out byte[]? envBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(envBytes!).ShouldBe(S.Serialize(env));
        defCtx.TryDeserialize(typeof(SgNpcEnvelope<SgNpcOrderLine>), envBytes!, out object? envFast).ShouldBeTrue();
        envFast.ShouldBeOfType<SgNpcEnvelope<SgNpcOrderLine>>().ShouldBe(env);
        ReadViaCoreReader<SgNpcEnvelope<SgNpcOrderLine>>(envBytes!, defCtx, expectFastPath: true).ShouldBe(env);
        S.Deserialize<SgNpcEnvelope<SgNpcOrderLine>>(envBytes!, metaCtx).ShouldBe(env);

        // Nested record class
        var nested = new SgNpcContainer.NestedRecord(77, line);
        defCtx.TrySerialize(typeof(SgNpcContainer.NestedRecord), nested, out byte[]? nestedBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(nestedBytes!).ShouldBe(S.Serialize(nested));
        defCtx.TryDeserialize(typeof(SgNpcContainer.NestedRecord), nestedBytes!, out object? nestedFast).ShouldBeTrue();
        nestedFast.ShouldBeOfType<SgNpcContainer.NestedRecord>().ShouldBe(nested);
        ReadViaCoreReader<SgNpcContainer.NestedRecord>(nestedBytes!, defCtx, expectFastPath: true).ShouldBe(nested);
        S.Deserialize<SgNpcContainer.NestedRecord>(nestedBytes!, metaCtx).ShouldBe(nested);

        // Derived record hierarchy
        var derived = new SgNpcDerivedRecord("DER-1", "extra-val", [line]);
        defCtx.TrySerialize(typeof(SgNpcDerivedRecord), derived, out byte[]? derivedBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(derivedBytes!).ShouldBe(S.Serialize(derived));
        defCtx.TryDeserialize(typeof(SgNpcDerivedRecord), derivedBytes!, out object? derivedFast).ShouldBeTrue();
        var dFast = derivedFast.ShouldBeOfType<SgNpcDerivedRecord>();
        var dCore = ReadViaCoreReader<SgNpcDerivedRecord>(derivedBytes!, defCtx, expectFastPath: true);
        var dMeta = S.Deserialize<SgNpcDerivedRecord>(derivedBytes!, metaCtx)!;
        foreach (var d in new[] { dFast, dCore, dMeta })
        {
            d.Id.ShouldBe("DER-1");
            d.Extra.ShouldBe("extra-val");
            d.Lines.ShouldBe([line]);
        }
    }

    [Test]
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
        Encoding.UTF8.GetString(treeBytes).ShouldBe(S.Serialize(tree));
        defCtx.TryDeserialize(typeof(SgNpcTreeNode), treeBytes, out object? treeFastRaw).ShouldBeTrue();
        var treeFast = treeFastRaw.ShouldBeOfType<SgNpcTreeNode>();
        var treeCore = ReadViaCoreReader<SgNpcTreeNode>(treeBytes, defCtx, expectFastPath: true);
        var treeMeta = S.Deserialize<SgNpcTreeNode>(treeBytes, metaCtx)!;
        foreach (var t in new[] { treeFast, treeCore, treeMeta })
        {
            t.Name.ShouldBe("root");
            t.Child!.Child!.Name.ShouldBe("leaf");
            t.Children!.Count.ShouldBe(2);
            t.Children[1].Child!.Name.ShouldBe("c2-sub");
        }

        // 2. Mutually recursive MutualA <-> MutualB
        var mutual = new SgNpcMutualA("a1", new SgNpcMutualB(10, new SgNpcMutualA("a2")));
        byte[] mutualBytes = S.SerializeToUtf8Bytes(mutual, metaCtx);
        defCtx.TryDeserialize(typeof(SgNpcMutualA), mutualBytes, out object? mutFastRaw).ShouldBeTrue();
        var mutFast = mutFastRaw.ShouldBeOfType<SgNpcMutualA>();
        var mutCore = ReadViaCoreReader<SgNpcMutualA>(mutualBytes, defCtx, expectFastPath: true);
        mutFast.ShouldBe(mutual);
        mutCore.ShouldBe(mutual);

        // 3. Dictionary-cyclic DictNode
        var dictNode = new SgNpcDictNode("root", new Dictionary<string, SgNpcDictNode>(StringComparer.Ordinal)
        {
            ["east"] = new SgNpcDictNode("branch", new Dictionary<string, SgNpcDictNode>(StringComparer.Ordinal)
            {
                ["end"] = new SgNpcDictNode("leaf"),
            }),
        });
        byte[] dictNodeBytes = S.SerializeToUtf8Bytes(dictNode, metaCtx);
        defCtx.TryDeserialize(typeof(SgNpcDictNode), dictNodeBytes, out object? dnFastRaw).ShouldBeTrue();
        var dnFast = dnFastRaw.ShouldBeOfType<SgNpcDictNode>();
        var dnCore = ReadViaCoreReader<SgNpcDictNode>(dictNodeBytes, defCtx, expectFastPath: true);
        dnFast.Links!["east"].Links!["end"].Name.ShouldBe("leaf");
        dnCore.Links!["east"].Links!["end"].Name.ShouldBe("leaf");

        // 4. MaxDepth enforcement (> 64 nested levels) on both FastRead and CoreReader
        var deepSb = new StringBuilder();
        for (int i = 0; i < 70; i++)
            deepSb.Append(i == 0 ? "<SgNpcTreeNode><Name>n</Name>" : "<Child><Name>n</Name>");
        for (int i = 69; i >= 0; i--)
            deepSb.Append(i == 0 ? "</SgNpcTreeNode>" : "</Child>");
        byte[] deepBytes = Encoding.UTF8.GetBytes(deepSb.ToString());
        defCtx.TryDeserialize(typeof(SgNpcTreeNode), deepBytes, out _).ShouldBeFalse();
        Should.Throw<XmlProcessingException>(() => ReadViaCoreReader<SgNpcTreeNode>(deepBytes, defCtx, expectFastPath: true));
        Should.Throw<XmlProcessingException>(() => S.Deserialize<SgNpcTreeNode>(deepBytes, defCtx));

        // Custom MaxDepth = 3
        var shallowCtx = new SgNpcDefaultContext(new XmlSerializerOptions { MaxDepth = 3 });
        Should.Throw<XmlProcessingException>(() => S.Deserialize<SgNpcTreeNode>(treeBytes, shallowCtx));
    }
    [TestCase(LanguageVersion.CSharp10,NullableContextOptions.Enable)]
    [TestCase(LanguageVersion.CSharp10,NullableContextOptions.Disable)]
    [TestCase(LanguageVersion.Latest,NullableContextOptions.Enable)]
    [TestCase(LanguageVersion.Latest,NullableContextOptions.Disable)]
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

        run.Diagnostics.ShouldBeEmpty();
        run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        emit.Success.ShouldBeTrue(string.Join("\n", emit.Diagnostics));
        emit.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();
    }
}
