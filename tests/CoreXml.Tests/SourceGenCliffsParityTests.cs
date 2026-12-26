using System.Buffers;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

// =============================================================================
// Models & Converters for SourceGen Cliffs Parity Tests (#1358)
// =============================================================================

public readonly record struct SgMoney(decimal Amount, string Currency);

public sealed class SgMoneyConverter : XmlConverter<SgMoney>
{
    public override SgMoney Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string ccy = reader.GetAttribute("ccy") ?? "USD";
        string text = reader.ReadElementContentAsString();
        return new SgMoney(decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture), ccy);
    }

    public override void Write(CoreXmlWriter writer, SgMoney value, XmlSerializerOptions options)
    {
        writer.WriteAttributeString("ccy", value.Currency);
        writer.WriteString(value.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
    }
}

[XmlConverter(typeof(SgTypeTagConverter))]
public sealed record SgTypeTag(string Code);

public sealed class SgTypeTagConverter : XmlConverter<SgTypeTag>
{
    public override SgTypeTag? Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string s = reader.ReadElementContentAsString();
        return new SgTypeTag(s.StartsWith("T:", StringComparison.Ordinal) ? s[2..] : s);
    }

    public override void Write(CoreXmlWriter writer, SgTypeTag value, XmlSerializerOptions options) =>
        writer.WriteString("T:" + value.Code);
}

public sealed record SgBox<T>(T Value);

public sealed class SgOpenBoxConverter<T> : XmlConverter<SgBox<T>>
{
    public override SgBox<T>? Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string text = reader.ReadElementContentAsString();
        object parsed = typeof(T) == typeof(int)
            ? int.Parse(text, System.Globalization.CultureInfo.InvariantCulture)
            : text;
        return new SgBox<T>((T)parsed);
    }

    public override void Write(CoreXmlWriter writer, SgBox<T> value, XmlSerializerOptions options) =>
        writer.WriteString(Convert.ToString(value.Value, System.Globalization.CultureInfo.InvariantCulture));
}

public sealed record SgWrapped<T>(T Inner);

public sealed class SgWrapperFactory : XmlConverterFactory
{
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(SgWrapped<>);

    public override XmlConverter? CreateConverter(Type typeToConvert, XmlSerializerOptions options)
    {
        Type arg = typeToConvert.GetGenericArguments()[0];
        if (arg == typeof(int)) return new SgWrappedIntConverter();
        return null;
    }

    private sealed class SgWrappedIntConverter : XmlConverter<SgWrapped<int>>
    {
        public override SgWrapped<int>? Read(CoreXmlReader reader, XmlSerializerOptions options) =>
            new(int.Parse(reader.ReadElementContentAsString(), System.Globalization.CultureInfo.InvariantCulture));

        public override void Write(CoreXmlWriter writer, SgWrapped<int> value, XmlSerializerOptions options) =>
            writer.WriteString(value.Inner.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}

public sealed class SgCountingLeafConverter : XmlConverter<string>
{
    public int ReadCalls;
    public int WriteCalls;

    public override string? Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        Interlocked.Increment(ref ReadCalls);
        return "C:" + reader.ReadElementContentAsString();
    }

    public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options)
    {
        Interlocked.Increment(ref WriteCalls);
        writer.WriteString(value);
    }
}

public sealed class SgNamespaceProbeConverter : XmlConverter<string>
{
    public override string? Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string? inherited = reader.LookupNamespace("p");
        string localNs = reader.NamespaceURI;
        string body = reader.ReadElementContentAsString();
        return $"{localNs}|{inherited ?? "none"}|{body}";
    }

    public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) =>
        writer.WriteString(value);
}

public sealed class SgNullReturningConverter : XmlConverter<string>
{
    public int ReadCalls;

    public override string? Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        Interlocked.Increment(ref ReadCalls);
        _ = reader.ReadElementContentAsString();
        return null;
    }

    public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) =>
        writer.WriteString(value);
}

public sealed class SgNestedChild
{
    public string? Code { get; set; }
    public int Quantity { get; set; }
}

public enum SgCliffColor
{
    Red = 0,
    Green = 1,
    Blue = 2,
}

public sealed class SgBigOrderWithLeafConverters
{
    [XmlAttribute("id")] public string? Id { get; set; }
    public string? P01 { get; set; }
    public string? P02 { get; set; }
    public int P03 { get; set; }
    public int P04 { get; set; }
    public long P05 { get; set; }
    public decimal P06 { get; set; }
    public bool P07 { get; set; }
    public double P08 { get; set; }
    public Guid P09 { get; set; }
    public DateTime P10 { get; set; }
    public SgCliffColor P11 { get; set; }
    public string? P12 { get; set; }
    public int? P13 { get; set; }
    public string? P14 { get; set; }
    public int P15 { get; set; }
    public string? P16 { get; set; }
    public bool P17 { get; set; }
    public SgNestedChild? P18 { get; set; }
    public List<string>? P19 { get; set; }
    public string? P20 { get; set; }

    [XmlConverter(typeof(SgMoneyConverter))]
    public SgMoney Total { get; set; }

    [XmlConverter(typeof(SgMoneyConverter))]
    public SgMoney? OptionalTotal { get; set; }

    public SgTypeTag? Tag { get; set; }

    [XmlConverter(typeof(SgOpenBoxConverter<>))]
    public SgBox<string>? Box { get; set; }

    [XmlConverter(typeof(SgWrapperFactory))]
    public SgWrapped<int>? Wrapped { get; set; }
}

public sealed class SgPurityHostModel
{
    [XmlConverter(typeof(SgCountingLeafConverter))]
    public string? Leaf { get; set; }

    public int After { get; set; }
}

[XmlRoot("Envelope", Namespace = "urn:env")]
public sealed class SgNamespacedLeafModel
{
    [XmlElement("Title", Namespace = "urn:env")]
    public string? Title { get; set; }

    [XmlElement("Payload", Namespace = "urn:leaf")]
    [XmlConverter(typeof(SgNamespaceProbeConverter))]
    public string? Payload { get; set; }
}

public sealed class SgLeafIgnoreModel
{
    [XmlConverter(typeof(SgMoneyConverter))]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public SgMoney DefaultSkipped { get; set; }

    [XmlConverter(typeof(SgMoneyConverter))]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public SgMoney? NullSkipped { get; set; }

    [XmlConverter(typeof(SgMoneyConverter))]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)]
    public SgMoney? NeverWritten { get; set; }

    [XmlConverter(typeof(SgMoneyConverter))]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public SgMoney? NeverRead { get; set; }

    [XmlConverter(typeof(SgMoneyConverter))]
    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public SgMoney? AlwaysNil { get; set; }

    [XmlConverter(typeof(SgMoneyConverter))]
    [XmlRequired]
    public SgMoney RequiredMoney { get; set; }
}

public sealed record SgConvertedRecord(
    [property: XmlConverter(typeof(SgCountingLeafConverter))] string? Label,
    [property: DefaultValue("std")] string? Tier = "ctor-def");

// --- Case-Insensitive Models ---

public sealed class SgCaseInsensitiveModel
{
    [XmlAttribute("Id")] public int Id { get; set; }
    [XmlAttribute("ÄpfelAttr")] public string? ApfelAttr { get; set; }
    public string? Name { get; set; }
    [XmlElement("Äpfel")] public string? Apfel { get; set; }
    [XmlElement("Scoped", Namespace = "urn:strict")] public string? Scoped { get; set; }
    [XmlElement("Tag", IsUnwrapped = true)] public List<string>? Tags { get; set; }
    public List<int>? Numbers { get; set; }
}

public sealed class SgXmlLangModel
{
    [XmlAttribute("lang", Namespace = "http://www.w3.org/XML/1998/namespace")]
    public string? Lang { get; set; }

    public string? Body { get; set; }
}

public sealed class SgCollidingCaseModel
{
    [XmlElement("Name")] public string? Upper { get; set; }
    [XmlElement("name")] public string? Lower { get; set; }
}

// --- UseCollectionPropertyNameAsItemName Models ---

public sealed class SgCollectionItemNameModel
{
    public List<string>? Tags { get; set; }

    [XmlElement("Entries", Namespace = "urn:col")]
    public List<SgNestedChild>? Entries { get; set; }

    [XmlArrayItem("Custom", Namespace = "urn:custom")]
    public List<int>? Explicit { get; set; }

    [XmlElement("Flat", IsUnwrapped = true)]
    public List<string>? Flat { get; set; }
}

// --- RespectNullableAnnotations Models ---

public sealed class SgNullableModel
{
    [XmlAttribute("ReqAttr")] [XmlRequired] public string ReqAttr { get; set; } = "";
    [XmlAttribute("OptAttr")] public string OptAttr { get; set; } = "";
    public string NonNullText { get; set; } = "";
    public string? NullableText { get; set; }
    [DisallowNull] public int? DisallowNullCount { get; set; }
    public SgNestedChild NonNullChild { get; set; } = new();
    public List<string> NonNullList { get; set; } = [];
    [XmlElement("Flat", IsUnwrapped = true)] public List<string> NonNullFlat { get; set; } = [];
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public string IgnoredWhenNull { get; set; } = "";
    [XmlConverter(typeof(SgNullReturningConverter))] public string NonNullLeaf { get; set; } = "";
    [XmlConverter(typeof(SgNullReturningConverter))] public string? NullableLeaf { get; set; }
}

public sealed class SgNullableTextModel
{
    [XmlText]
    public string Body { get; set; } = "";
}

public sealed class SgDisallowNullValueTextModel
{
    [XmlText]
    [NotNull, DisallowNull]
    public int? Count { get; set; }
}

// --- ApplyDefaultValuesOnRead & [DefaultValue] Models ---

public sealed class SgDefaultValuesModel
{
    [XmlAttribute("Lang")]
    [DefaultValue("en")]
    public string? Lang { get; set; }

    [DefaultValue(42)]
    public int Count { get; set; }

    [DefaultValue("guest")]
    public string? Role { get; set; }

    [DefaultValue(true)]
    public bool Enabled { get; set; }

    [DefaultValue(SgCliffColor.Green)]
    public SgCliffColor Color { get; set; }

    [DefaultValue(7)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public int IgnoredOnRead { get; set; }

    [DefaultValue(99)]
    [XmlRequired]
    public int RequiredWithDefault { get; set; }

    [DefaultValue("custom")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public string? CustomWhenDefault { get; set; }

    [DefaultValue(42)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public int? NullableWithNonNullDefault { get; set; }
}

public sealed class SgUnclosedElementLeafConverter : XmlConverter<string>
{
    public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
    public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options)
    {
        writer.WriteStartElement("Unclosed");
        writer.WriteString(value);
    }
}

public sealed class SgExtraEndElementLeafConverter : XmlConverter<string>
{
    public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
    public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options)
    {
        writer.WriteString(value);
        writer.WriteEndElement();
    }
}

public sealed class SgUnclosedAttrLeafConverter : XmlConverter<string>
{
    public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
    public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options)
    {
        writer.WriteStartAttribute("open");
        writer.WriteString(value);
    }
}

public sealed class SgRecursiveCallbackLeafConverter : XmlConverter<int>
{
    public override int Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string text = reader.ReadElementContentAsString();
        return int.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
    }

    public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options)
    {
        if (value > 0)
            S.Serialize(writer, new SgRecursiveCallbackLeafModel { Remaining = value - 1 }, options);
        else
            writer.WriteString("0");
    }
}

public sealed class SgDeepNestedLeafConverter : XmlConverter<int>
{
    public override int Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        int maxSeen = 0;
        while (reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.Element && reader.Depth > maxSeen)
                maxSeen = reader.Depth;
        }
        return maxSeen;
    }

    public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options)
    {
        for (int i = 0; i < value; i++) writer.WriteStartElement("N");
        writer.WriteString("v");
        for (int i = 0; i < value; i++) writer.WriteEndElement();
    }
}

public sealed class SgClosingReaderLeafConverter : XmlConverter<string>
{
    [ThreadStatic]
    internal static CoreXmlReader? ParentReaderToClose;

    public override string? Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        ParentReaderToClose?.Close();
        return "closed";
    }

    public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) =>
        writer.WriteString(value);
}

public sealed class SgNullableIntOnlyConverter : XmlConverter<int?>
{
    public override int? Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string text = reader.ReadElementContentAsString();
        return int.Parse(text, System.Globalization.CultureInfo.InvariantCulture) + 1000;
    }

    public override void Write(CoreXmlWriter writer, int? value, XmlSerializerOptions options) =>
        writer.WriteString((value ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture));
}

public sealed class SgUnclosedElementLeafModel
{
    [XmlConverter(typeof(SgUnclosedElementLeafConverter))]
    public string? Leaf { get; set; }
}

public sealed class SgExtraEndElementLeafModel
{
    [XmlConverter(typeof(SgExtraEndElementLeafConverter))]
    public string? Leaf { get; set; }
}

public sealed class SgUnclosedAttrLeafModel
{
    [XmlConverter(typeof(SgUnclosedAttrLeafConverter))]
    public string? Leaf { get; set; }
}

public sealed class SgRecursiveCallbackLeafModel
{
    [XmlConverter(typeof(SgRecursiveCallbackLeafConverter))]
    public int Remaining { get; set; }
}

public sealed class SgDeepNestedLeafModel
{
    [XmlConverter(typeof(SgDeepNestedLeafConverter))]
    public int Depth { get; set; }
}

public sealed class SgClosingReaderLeafModel
{
    [XmlConverter(typeof(SgClosingReaderLeafConverter))]
    public string? Leaf { get; set; }
}

public sealed class SgIgnoredAttrCaseInsensitiveModel
{
    [XmlAttribute("Secret")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public string? Secret { get; set; }

    public string? Name { get; set; }
}

public sealed class SgPlainThenNullableModel
{
    public int Plain { get; set; }
    public int? Special { get; set; }
}

public sealed record SgDefaultRecord(
    [property: DefaultValue(12)] int A = 3,
    [property: DefaultValue("rec-def")] string? B = "ctor-def");

[XmlSerializable(typeof(SgBigOrderWithLeafConverters))]
[XmlSerializable(typeof(SgPurityHostModel))]
[XmlSerializable(typeof(SgNamespacedLeafModel))]
[XmlSerializable(typeof(SgLeafIgnoreModel))]
[XmlSerializable(typeof(SgConvertedRecord))]
[XmlSerializable(typeof(SgCaseInsensitiveModel))]
[XmlSerializable(typeof(SgXmlLangModel))]
[XmlSerializable(typeof(SgCollidingCaseModel))]
[XmlSerializable(typeof(SgCollectionItemNameModel))]
[XmlSerializable(typeof(SgNullableModel))]
[XmlSerializable(typeof(SgNullableTextModel))]
[XmlSerializable(typeof(SgDisallowNullValueTextModel))]
[XmlSerializable(typeof(SgDefaultValuesModel))]
[XmlSerializable(typeof(SgDefaultRecord))]
[XmlSerializable(typeof(SgUnclosedElementLeafModel))]
[XmlSerializable(typeof(SgExtraEndElementLeafModel))]
[XmlSerializable(typeof(SgUnclosedAttrLeafModel))]
[XmlSerializable(typeof(SgRecursiveCallbackLeafModel))]
[XmlSerializable(typeof(SgDeepNestedLeafModel))]
[XmlSerializable(typeof(SgClosingReaderLeafModel))]
[XmlSerializable(typeof(SgIgnoredAttrCaseInsensitiveModel))]
[XmlSerializable(typeof(SgPlainThenNullableModel))]
public partial class SourceGenCliffsDefaultContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(SgBigOrderWithLeafConverters))]
[XmlSerializable(typeof(SgPurityHostModel))]
[XmlSerializable(typeof(SgNamespacedLeafModel))]
[XmlSerializable(typeof(SgLeafIgnoreModel))]
[XmlSerializable(typeof(SgConvertedRecord))]
[XmlSerializable(typeof(SgCaseInsensitiveModel))]
[XmlSerializable(typeof(SgXmlLangModel))]
[XmlSerializable(typeof(SgCollidingCaseModel))]
[XmlSerializable(typeof(SgCollectionItemNameModel))]
[XmlSerializable(typeof(SgNullableModel))]
[XmlSerializable(typeof(SgNullableTextModel))]
[XmlSerializable(typeof(SgDisallowNullValueTextModel))]
[XmlSerializable(typeof(SgDefaultValuesModel))]
[XmlSerializable(typeof(SgDefaultRecord))]
[XmlSerializable(typeof(SgUnclosedElementLeafModel))]
[XmlSerializable(typeof(SgExtraEndElementLeafModel))]
[XmlSerializable(typeof(SgUnclosedAttrLeafModel))]
[XmlSerializable(typeof(SgRecursiveCallbackLeafModel))]
[XmlSerializable(typeof(SgDeepNestedLeafModel))]
[XmlSerializable(typeof(SgClosingReaderLeafModel))]
[XmlSerializable(typeof(SgIgnoredAttrCaseInsensitiveModel))]
[XmlSerializable(typeof(SgPlainThenNullableModel))]
public partial class SourceGenCliffsMetadataContext : XmlSerializerContext;

public sealed class SourceGenCliffsParityTests
{
    private static string SerializeCoreWriter<T>(T value, SourceGenCliffsDefaultContext ctx, bool expectFast = true)
    {
        using var sw = new StringWriter();
        using (var w = ctx.Options.CreateCandidateWriter(sw))
        {
            bool handled = ctx.TrySerialize(typeof(T), value, w);
            Assert.Equal(expectFast, handled);
            if (!handled)
                S.Serialize(w, value, ctx);
        }
        return sw.ToString();
    }

    private static async Task<string> SerializePipeWriterAsync<T>(T value, SourceGenCliffsDefaultContext ctx, bool expectFast = true)
    {
        var pipe = new Pipe();
        bool handled = ctx.TrySerializeAsync(typeof(T), value, pipe.Writer, CancellationToken.None, out Task? task);
        Assert.Equal(expectFast, handled);
        if (handled)
            await task!;
        else
            await S.SerializeAsync(pipe.Writer, value, ctx);
        await pipe.Writer.CompleteAsync();
        ReadResult read = await pipe.Reader.ReadAsync();
        string xml = Encoding.UTF8.GetString(read.Buffer.ToArray());
        pipe.Reader.AdvanceTo(read.Buffer.End);
        await pipe.Reader.CompleteAsync();
        return xml;
    }

    private static T DeserializeCoreReader<T>(byte[] utf8, SourceGenCliffsDefaultContext ctx, bool expectFast = true)
    {
        using var sr = new StringReader(Encoding.UTF8.GetString(utf8));
        using var r = ctx.Options.CreateReader(sr);
        r.MoveToContent();
        bool handled = ctx.TryDeserialize(typeof(T), r, out object? obj);
        Assert.Equal(expectFast, handled);
        if (handled)
            return (T)obj!;
        return S.Deserialize<T>(utf8, ctx)!;
    }

    private static async Task<string> AssertAllWriteRoutesMatchAsync<T>(T value, XmlSerializerOptions baseOpts, bool expectCoreWriter = true, bool expectPipe = true)
    {
        var reflOpts = new XmlSerializerOptions(baseOpts);
        var defaultCtx = new SourceGenCliffsDefaultContext(new XmlSerializerOptions(baseOpts));
        var metaCtx = new SourceGenCliffsMetadataContext(new XmlSerializerOptions(baseOpts));

        string reflXml = S.Serialize(value, reflOpts);
        string metaXml = S.Serialize(value, metaCtx);
        Assert.Equal(reflXml, metaXml);

        Assert.True(defaultCtx.TrySerializeToString(typeof(T), value, out string? fastStr));
        Assert.Equal(reflXml, fastStr);

        Assert.True(defaultCtx.TrySerialize(typeof(T), value, out byte[]? fastBytes));
        Assert.Equal(reflXml, Encoding.UTF8.GetString(fastBytes!));

        if (!baseOpts.WriteIndented)
        {
            string coreXml = SerializeCoreWriter(value, defaultCtx, expectFast: expectCoreWriter);
            Assert.Equal(reflXml, coreXml);
        }

        if (expectPipe)
        {
            string pipeXml = await SerializePipeWriterAsync(value, defaultCtx, expectFast: true);
            Assert.Equal(reflXml, pipeXml);
        }

        return reflXml;
    }

    private static (T Reflection, T Metadata, T FastRead, T CoreReader) ReadAllRoutes<T>(
        byte[] utf8,
        XmlSerializerOptions baseOpts,
        bool expectFastRead = true,
        bool expectCoreReader = true)
    {
        var reflOpts = new XmlSerializerOptions(baseOpts);
        var defaultCtx = new SourceGenCliffsDefaultContext(new XmlSerializerOptions(baseOpts));
        var metaCtx = new SourceGenCliffsMetadataContext(new XmlSerializerOptions(baseOpts));

        T refl = S.Deserialize<T>(utf8, reflOpts)!;
        T meta = S.Deserialize<T>(utf8, metaCtx)!;

        bool fastHandled = defaultCtx.TryDeserialize(typeof(T), utf8, out object? fastObj);
        Assert.Equal(expectFastRead, fastHandled);
        T fast = fastHandled ? (T)fastObj! : S.Deserialize<T>(utf8, defaultCtx)!;

        T core = DeserializeCoreReader<T>(utf8, defaultCtx, expectFast: expectCoreReader);
        return (refl, meta, fast, core);
    }

    // =========================================================================
    // 1. Leaf [XmlConverter] Delegation
    // =========================================================================

    [Fact]
    public async Task LeafConverter_BigOrder_AllRoutesEngageAndMatchParity()
    {
        var order = new SgBigOrderWithLeafConverters
        {
            Id = "ORD-1358",
            P01 = "alpha", P02 = "beta & <gamma>", P03 = 10, P04 = -20, P05 = 9_000_000_000L,
            P06 = 123.45m, P07 = true, P08 = 3.5, P09 = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            P10 = new DateTime(2026, 6, 15, 10, 30, 0, DateTimeKind.Utc),
            P11 = SgCliffColor.Blue, P12 = "twelve", P13 = 13, P14 = "fourteen", P15 = 15,
            P16 = "sixteen", P17 = false, P18 = new SgNestedChild { Code = "CH-1", Quantity = 4 },
            P19 = ["a", "b", "c"], P20 = "twenty",
            Total = new SgMoney(99.50m, "EUR"),
            OptionalTotal = null,
            Tag = new SgTypeTag("VIP"),
            Box = new SgBox<string>("boxed"),
            Wrapped = new SgWrapped<int>(77),
        };

        string xml = await AssertAllWriteRoutesMatchAsync(order, new XmlSerializerOptions());
        Assert.Contains("<Total ccy=\"EUR\">99.50</Total>", xml, StringComparison.Ordinal);
        Assert.Contains("<Tag>T:VIP</Tag>", xml, StringComparison.Ordinal);
        Assert.Contains("<Box>boxed</Box>", xml, StringComparison.Ordinal);
        Assert.Contains("<Wrapped>77</Wrapped>", xml, StringComparison.Ordinal);

        // Also test indented FastWrite parity
        string indentedXml = await AssertAllWriteRoutesMatchAsync(order, new XmlSerializerOptions { WriteIndented = true }, expectCoreWriter: false, expectPipe: true);
        Assert.Contains("\n  <Total ccy=\"EUR\">99.50</Total>", indentedXml, StringComparison.Ordinal);

        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        var (refl, meta, fast, core) = ReadAllRoutes<SgBigOrderWithLeafConverters>(utf8, new XmlSerializerOptions());
        foreach (var got in new[] { refl, meta, fast, core })
        {
            Assert.Equal("ORD-1358", got.Id);
            Assert.Equal("beta & <gamma>", got.P02);
            Assert.Equal(SgCliffColor.Blue, got.P11);
            Assert.Equal("CH-1", got.P18?.Code);
            Assert.Equal(["a", "b", "c"], got.P19);
            Assert.Equal(new SgMoney(99.50m, "EUR"), got.Total);
            Assert.Null(got.OptionalTotal);
            Assert.Equal(new SgTypeTag("VIP"), got.Tag);
            Assert.Equal(new SgBox<string>("boxed"), got.Box);
            Assert.Equal(new SgWrapped<int>(77), got.Wrapped);
        }

        // Async stream DeserializeAsync must preserve NotSupportedException contract for custom converters
        var asyncCtx = new SourceGenCliffsDefaultContext(new XmlSerializerOptions());
        await Assert.ThrowsAsync<NotSupportedException>(async () =>
        {
            using var ms = new MemoryStream(utf8);
            _ = await S.DeserializeAsync<SgBigOrderWithLeafConverters>(ms, asyncCtx);
        });
    }

    [Fact]
    public void LeafConverter_SingleExecutionPurity_OnFallback_AndSharedConverterInstance()
    {
        var ctx = new SourceGenCliffsDefaultContext(new XmlSerializerOptions());
        var propInfo = ctx.GetTypeInfo(typeof(SgPurityHostModel))!.Properties.Single(p => string.Equals(p.Name, "Leaf", StringComparison.Ordinal));
        var conv = Assert.IsType<SgCountingLeafConverter>(propInfo.Converter);

        // 1. Valid XML where a later sibling has an attribute (triggers FastRead decline AFTER capturing <Leaf>)
        byte[] fallbackValidXml = "<SgPurityHostModel><Leaf>hello</Leaf><After unknown='1'>42</After></SgPurityHostModel>"u8.ToArray();
        int before = Volatile.Read(ref conv.ReadCalls);
        Assert.False(ctx.TryDeserialize(typeof(SgPurityHostModel), fallbackValidXml, out _));
        Assert.Equal(before, Volatile.Read(ref conv.ReadCalls)); // ZERO converter calls on FastRead decline!

        var parsed = S.Deserialize<SgPurityHostModel>(fallbackValidXml, ctx)!;
        Assert.Equal("C:hello", parsed.Leaf);
        Assert.Equal(42, parsed.After);
        Assert.Equal(before + 1, Volatile.Read(ref conv.ReadCalls)); // Executed EXACTLY ONCE in fallback!

        // 2. Trailing garbage after root triggers AtDocumentEnd failure BEFORE Materialize -> ZERO converter calls!
        byte[] trailingBadXml = "<SgPurityHostModel><Leaf>hello</Leaf><After>5</After></SgPurityHostModel><Extra/>"u8.ToArray();
        before = Volatile.Read(ref conv.ReadCalls);
        Assert.False(ctx.TryDeserialize(typeof(SgPurityHostModel), trailingBadXml, out _));
        Assert.Equal(before, Volatile.Read(ref conv.ReadCalls));

        // 3. Normal fast-path read uses the exact same cached converter instance (count increments by exactly 1)
        byte[] fastXml = "<SgPurityHostModel><Leaf>fast</Leaf><After>9</After></SgPurityHostModel>"u8.ToArray();
        before = Volatile.Read(ref conv.ReadCalls);
        Assert.True(ctx.TryDeserialize(typeof(SgPurityHostModel), fastXml, out object? fastObj));
        var fastModel = Assert.IsType<SgPurityHostModel>(fastObj);
        Assert.Equal("C:fast", fastModel.Leaf);
        Assert.Equal(9, fastModel.After);
        Assert.Equal(before + 1, Volatile.Read(ref conv.ReadCalls));
    }

    [Fact]
    public async Task LeafConverter_Namespaces_IgnoreConditions_AndParameterizedRecord()
    {
        // Namespaces & inherited prefix preservation on read + write
        var nsModel = new SgNamespacedLeafModel { Title = "hi", Payload = "val" };
        _ = await AssertAllWriteRoutesMatchAsync(nsModel, new XmlSerializerOptions(), expectPipe: false);

        byte[] inheritedNsXml = "<Envelope xmlns=\"urn:env\" xmlns:p=\"urn:leaf\"><Title>hi</Title><p:Payload>body</p:Payload></Envelope>"u8.ToArray();
        var (r1, m1, f1, c1) = ReadAllRoutes<SgNamespacedLeafModel>(inheritedNsXml, new XmlSerializerOptions());
        foreach (var got in new[] { r1, m1, f1, c1 })
        {
            Assert.Equal("hi", got.Title);
            Assert.Equal("urn:leaf|urn:leaf|body", got.Payload);
        }

        // Ignore conditions on leaf converters (WhenWritingDefault, WhenWritingNull, WhenWriting, WhenReading, Never, Required)
        var ign = new SgLeafIgnoreModel
        {
            DefaultSkipped = default,
            NullSkipped = null,
            NeverWritten = new SgMoney(1m, "USD"),
            NeverRead = new SgMoney(2m, "USD"),
            AlwaysNil = null,
            RequiredMoney = new SgMoney(5m, "GBP"),
        };
        string ignXml = await AssertAllWriteRoutesMatchAsync(ign, new XmlSerializerOptions { IgnoreNullValues = true }, expectPipe: false);
        Assert.DoesNotContain("DefaultSkipped", ignXml, StringComparison.Ordinal);
        Assert.DoesNotContain("NullSkipped", ignXml, StringComparison.Ordinal);
        Assert.DoesNotContain("NeverWritten", ignXml, StringComparison.Ordinal);
        Assert.Contains("AlwaysNil", ignXml, StringComparison.Ordinal);
        Assert.Contains("RequiredMoney", ignXml, StringComparison.Ordinal);

        // Parameterized record with scalar leaf converter + ApplyDefaultValuesOnRead
        byte[] recXml = "<SgConvertedRecord><Label>gold</Label></SgConvertedRecord>"u8.ToArray();
        var recOpts = new XmlSerializerOptions { ApplyDefaultValuesOnRead = true };
        var (rr, mr, fr, cr) = ReadAllRoutes<SgConvertedRecord>(recXml, recOpts, expectFastRead: true, expectCoreReader: true);
        foreach (var got in new[] { rr, mr, fr, cr })
        {
            Assert.Equal("C:gold", got.Label);
            Assert.Equal("std", got.Tier);
        }
    }

    // =========================================================================
    // 2. PropertyNameCaseInsensitive = true
    // =========================================================================

    [Fact]
    public async Task PropertyNameCaseInsensitive_AsciiUnicode_StrictNamespaces_AndCollisionDecline()
    {
        var ciOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        var ciCtx = new SourceGenCliffsDefaultContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });

        // Write side stays on fast path even when PropertyNameCaseInsensitive = true
        var sample = new SgCaseInsensitiveModel
        {
            Id = 7, ApfelAttr = "green", Name = "Widget", Apfel = "Gala",
            Scoped = "ok", Tags = ["x", "y"], Numbers = [1, 2]
        };
        _ = await AssertAllWriteRoutesMatchAsync(sample, ciOpts);

        // Read ASCII & Unicode case-insensitively on BOTH FastRead & CoreReader
        byte[] mixedXml = Encoding.UTF8.GetBytes(
            "<SgCaseInsensitiveModel iD=\"7\" äPfElAtTr=\"green\"><nAmE>Widget</nAmE><äPfEl>Gala</äPfEl><sCoPeD xmlns=\"urn:strict\">ok</sCoPeD><tAg>x</tAg><TaG>y</TaG><nUmBeRs><Item>1</Item><Item>2</Item></nUmBeRs></SgCaseInsensitiveModel>");
        var (refl, meta, fast, core) = ReadAllRoutes<SgCaseInsensitiveModel>(mixedXml, ciOpts);
        foreach (var got in new[] { refl, meta, fast, core })
        {
            Assert.Equal(7, got.Id);
            Assert.Equal("green", got.ApfelAttr);
            Assert.Equal("Widget", got.Name);
            Assert.Equal("Gala", got.Apfel);
            Assert.Equal("ok", got.Scoped);
            Assert.Equal(["x", "y"], got.Tags);
            Assert.Equal([1, 2], got.Numbers);
        }

        // Namespaces remain strictly case-sensitive: urn:STRICT does not match urn:strict
        byte[] wrongNsXml = Encoding.UTF8.GetBytes("<SgCaseInsensitiveModel><Scoped xmlns=\"urn:STRICT\">bad</Scoped></SgCaseInsensitiveModel>");
        var (rNs, mNs, fNs, cNs) = ReadAllRoutes<SgCaseInsensitiveModel>(wrongNsXml, ciOpts);
        foreach (var got in new[] { rNs, mNs, fNs, cNs })
            Assert.Null(got.Scoped);

        // xml:lang declines FastRead cleanly, handled by CoreReader & full Deserialize
        byte[] langXml = Encoding.UTF8.GetBytes("<SgXmlLangModel xml:lang=\"fr\"><bOdY>bonjour</bOdY></SgXmlLangModel>");
        var (rLang, mLang, fLang, cLang) = ReadAllRoutes<SgXmlLangModel>(langXml, ciOpts, expectFastRead: false, expectCoreReader: true);
        foreach (var got in new[] { rLang, mLang, fLang, cLang })
        {
            Assert.Equal("fr", got.Lang);
            Assert.Equal("bonjour", got.Body);
        }

        // Colliding sibling names decline BOTH FastRead & CoreReader cleanly when PropertyNameCaseInsensitive = true
        byte[] collidingXml = "<SgCollidingCaseModel><Name>A</Name><name>b</name></SgCollidingCaseModel>"u8.ToArray();
        Assert.False(ciCtx.TryDeserialize(typeof(SgCollidingCaseModel), collidingXml, out _));
        using (var sr = new StringReader(Encoding.UTF8.GetString(collidingXml)))
        using (var r = ciCtx.Options.CreateReader(sr))
        {
            r.MoveToContent();
            Assert.False(ciCtx.TryDeserialize(typeof(SgCollidingCaseModel), r, out _));
        }
        // Reflection & SourceGen both reject colliding case-insensitive names identically
        Assert.Throws<InvalidOperationException>(() => S.Deserialize<SgCollidingCaseModel>(collidingXml, ciOpts));
        Assert.Throws<InvalidOperationException>(() => S.Deserialize<SgCollidingCaseModel>(collidingXml, ciCtx));

        // Colliding model STILL uses FastRead & CoreReader when PropertyNameCaseInsensitive = false
        var (rCs, mCs, fCs, cCs) = ReadAllRoutes<SgCollidingCaseModel>(collidingXml, new XmlSerializerOptions());
        foreach (var got in new[] { rCs, mCs, fCs, cCs })
        {
            Assert.Equal("A", got.Upper);
            Assert.Equal("b", got.Lower);
        }
    }

    // =========================================================================
    // 3. UseCollectionPropertyNameAsItemName = true
    // =========================================================================

    [Fact]
    public async Task UseCollectionPropertyNameAsItemName_AllWriteAndReadRoutes_IncludingPipeBatches()
    {
        var model = new SgCollectionItemNameModel
        {
            Tags = Enumerable.Range(0, 40).Select(i => "t" + i).ToList(), // > 32 items exercises async PipeWriter batching
            Entries = [new SgNestedChild { Code = "E1", Quantity = 1 }, new SgNestedChild { Code = "E2", Quantity = 2 }],
            Explicit = [10, 20],
            Flat = ["f1", "f2"],
        };

        var optsOn = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true };
        string xmlOn = await AssertAllWriteRoutesMatchAsync(model, optsOn);
        Assert.Contains("<Tags><Tags>t0</Tags>", xmlOn, StringComparison.Ordinal);
        Assert.Contains("<Entries xmlns=\"urn:col\"><Entries><Code xmlns=\"\">E1</Code>", xmlOn, StringComparison.Ordinal);
        Assert.Contains("<Explicit><Custom xmlns=\"urn:custom\">10</Custom>", xmlOn, StringComparison.Ordinal);
        Assert.Contains("<Flat>f1</Flat><Flat>f2</Flat>", xmlOn, StringComparison.Ordinal);

        var (rOn, mOn, fOn, cOn) = ReadAllRoutes<SgCollectionItemNameModel>(Encoding.UTF8.GetBytes(xmlOn), optsOn);
        foreach (var got in new[] { rOn, mOn, fOn, cOn })
        {
            Assert.Equal(40, got.Tags!.Count);
            Assert.Equal("t39", got.Tags[39]);
            Assert.Equal(2, got.Entries!.Count);
            Assert.Equal("E2", got.Entries[1].Code);
            Assert.Equal([10, 20], got.Explicit);
            Assert.Equal(["f1", "f2"], got.Flat);
        }

        // Verify UseCollectionPropertyNameAsItemName = false stays standard <Item>
        var optsOff = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = false };
        string xmlOff = await AssertAllWriteRoutesMatchAsync(model, optsOff);
        Assert.Contains("<Tags><Item>t0</Item>", xmlOff, StringComparison.Ordinal);
        Assert.Contains("<Entries xmlns=\"urn:col\"><Item xmlns=\"\"><Code>E1</Code>", xmlOff, StringComparison.Ordinal);
        var (rOff, mOff, fOff, cOff) = ReadAllRoutes<SgCollectionItemNameModel>(Encoding.UTF8.GetBytes(xmlOff), optsOff);
        foreach (var got in new[] { rOff, mOff, fOff, cOff })
            Assert.Equal(40, got.Tags!.Count);
    }

    // =========================================================================
    // 4. RespectNullableAnnotations = true
    // =========================================================================

    [Fact]
    public async Task RespectNullableAnnotations_WriteAndReadParity_AcrossAllRoutes()
    {
        var opts = new XmlSerializerOptions { RespectNullableAnnotations = true };
        var defaultCtx = new SourceGenCliffsDefaultContext(new XmlSerializerOptions { RespectNullableAnnotations = true });
        var metaCtx = new SourceGenCliffsMetadataContext(new XmlSerializerOptions { RespectNullableAnnotations = true });

        // Valid non-null instance succeeds on ALL fast routes
        var valid = new SgNullableModel
        {
            ReqAttr = "r",
            OptAttr = null!, // Optional non-nullable attribute null is omitted without throwing!
            NonNullText = "hello",
            NullableText = null,
            DisallowNullCount = 5,
            NonNullChild = new SgNestedChild { Code = "c", Quantity = 1 },
            NonNullList = ["a"],
            NonNullFlat = ["b"],
            IgnoredWhenNull = null!, // WhenWritingNull omits BEFORE nullable check!
            NonNullLeaf = "leaf",
            NullableLeaf = null,
        };
        string validXml = await AssertAllWriteRoutesMatchAsync(valid, opts);
        Assert.DoesNotContain("IgnoredWhenNull", validXml, StringComparison.Ordinal);
        Assert.DoesNotContain("OptAttr", validXml, StringComparison.Ordinal);

        // Write null rejection cases (must throw on Reflection, Metadata, FastWrite, CoreWriter, AND PipeWriter!)
        async Task AssertAllWriteRoutesThrowAsync<T>(T bad, XmlSerializerOptions o)
        {
            var rOpts = new XmlSerializerOptions(o);
            var dCtx = new SourceGenCliffsDefaultContext(new XmlSerializerOptions(o));
            var mCtx = new SourceGenCliffsMetadataContext(new XmlSerializerOptions(o));
            Assert.Throws<XmlProcessingException>(() => S.Serialize(bad, rOpts));
            Assert.Throws<XmlProcessingException>(() => S.Serialize(bad, mCtx));
            Assert.Throws<XmlProcessingException>(() => dCtx.TrySerializeToString(typeof(T), bad, out _));
            Assert.Throws<XmlProcessingException>(() => SerializeCoreWriter(bad, dCtx, expectFast: true));
            await Assert.ThrowsAsync<XmlProcessingException>(() => SerializePipeWriterAsync(bad, dCtx, expectFast: true));
        }

        SgNullableModel CloneValid() => new()
        {
            ReqAttr = "r", OptAttr = "o", NonNullText = "t", NullableText = null, DisallowNullCount = 1,
            NonNullChild = new SgNestedChild { Code = "c", Quantity = 1 }, NonNullList = ["a"],
            NonNullFlat = ["b"], IgnoredWhenNull = "i", NonNullLeaf = "l", NullableLeaf = null,
        };

        var badElem = CloneValid(); badElem.NonNullText = null!;
        await AssertAllWriteRoutesThrowAsync(badElem, opts);

        var badAttr = CloneValid(); badAttr.ReqAttr = null!;
        await AssertAllWriteRoutesThrowAsync(badAttr, opts);

        var badFlat = CloneValid(); badFlat.NonNullFlat = null!;
        await AssertAllWriteRoutesThrowAsync(badFlat, opts);

        var badLeaf = CloneValid(); badLeaf.NonNullLeaf = null!;
        await AssertAllWriteRoutesThrowAsync(badLeaf, opts);

        // Non-nullable element null with IgnoreNullValues = true is omitted without throwing
        _ = await AssertAllWriteRoutesMatchAsync(badElem, new XmlSerializerOptions { RespectNullableAnnotations = true, IgnoreNullValues = true });

        // [XmlText] non-nullable and [DisallowNull] int? [XmlText] reject null on write
        var badText = new SgNullableTextModel { Body = null! };
        Assert.Throws<XmlProcessingException>(() => S.Serialize(badText, opts));
        Assert.Throws<XmlProcessingException>(() => defaultCtx.TrySerializeToString(typeof(SgNullableTextModel), badText, out _));
        Assert.Throws<XmlProcessingException>(() => SerializeCoreWriter(badText, defaultCtx, expectFast: true));

        var badValText = new SgDisallowNullValueTextModel { Count = null };
        Assert.Throws<XmlProcessingException>(() => S.Serialize(badValText, opts));
        Assert.Throws<XmlProcessingException>(() => S.Serialize(badValText, metaCtx));
        Assert.Throws<XmlProcessingException>(() => defaultCtx.TrySerializeToString(typeof(SgDisallowNullValueTextModel), badValText, out _));
        Assert.Throws<XmlProcessingException>(() => SerializeCoreWriter(badValText, defaultCtx, expectFast: true));

        // Read: missing non-nullable element & nullable xsi:nil ALLOWED on fast path
        byte[] okReadXml = "<SgNullableModel ReqAttr=\"r\"><NullableText xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></SgNullableModel>"u8.ToArray();
        var (rOk, mOk, fOk, cOk) = ReadAllRoutes<SgNullableModel>(okReadXml, opts);
        foreach (var got in new[] { rOk, mOk, fOk, cOk })
        {
            Assert.Equal("r", got.ReqAttr);
            Assert.Null(got.NullableText);
        }

        // Read: xsi:nil on non-nullable string or [DisallowNull] int? throws on ALL routes
        byte[] nilNonNullXml = "<SgNullableModel ReqAttr=\"r\"><NonNullText xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></SgNullableModel>"u8.ToArray();
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgNullableModel>(nilNonNullXml, opts));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgNullableModel>(nilNonNullXml, metaCtx));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgNullableModel>(nilNonNullXml, defaultCtx));
        Assert.Throws<XmlProcessingException>(() => DeserializeCoreReader<SgNullableModel>(nilNonNullXml, defaultCtx, expectFast: true));

        byte[] nilDisallowXml = "<SgNullableModel ReqAttr=\"r\"><DisallowNullCount xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></SgNullableModel>"u8.ToArray();
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgNullableModel>(nilDisallowXml, opts));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgNullableModel>(nilDisallowXml, defaultCtx));
        Assert.Throws<XmlProcessingException>(() => DeserializeCoreReader<SgNullableModel>(nilDisallowXml, defaultCtx, expectFast: true));

        // Read: empty [XmlText] on [DisallowNull] int? throws on ALL routes
        byte[] emptyValTextXml = "<SgDisallowNullValueTextModel></SgDisallowNullValueTextModel>"u8.ToArray();
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgDisallowNullValueTextModel>(emptyValTextXml, opts));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgDisallowNullValueTextModel>(emptyValTextXml, defaultCtx));
        Assert.Throws<XmlProcessingException>(() => DeserializeCoreReader<SgDisallowNullValueTextModel>(emptyValTextXml, defaultCtx, expectFast: true));

        // Read: leaf converter returning null for non-nullable property throws on FastRead with EXACTLY ONE converter call!
        var leafProp = defaultCtx.GetTypeInfo(typeof(SgNullableModel))!.Properties.Single(p => string.Equals(p.Name, "NonNullLeaf", StringComparison.Ordinal));
        var nullConv = Assert.IsType<SgNullReturningConverter>(leafProp.Converter);
        byte[] leafNullXml = "<SgNullableModel ReqAttr=\"r\"><NonNullLeaf>x</NonNullLeaf></SgNullableModel>"u8.ToArray();
        int beforeCalls = Volatile.Read(ref nullConv.ReadCalls);
        Assert.Throws<XmlProcessingException>(() => defaultCtx.TryDeserialize(typeof(SgNullableModel), leafNullXml, out _));
        Assert.Equal(beforeCalls + 1, Volatile.Read(ref nullConv.ReadCalls));
    }

    // =========================================================================
    // 5. ApplyDefaultValuesOnRead & [DefaultValue(...)]
    // =========================================================================

    [Fact]
    public async Task DefaultValue_And_ApplyDefaultValuesOnRead_AllWriteAndReadRoutes()
    {
        // 1. Read with ApplyDefaultValuesOnRead = true (unseen members get [DefaultValue]; WhenReading skipped; Required still throws)
        byte[] minimalXml = "<SgDefaultValuesModel><RequiredWithDefault>5</RequiredWithDefault></SgDefaultValuesModel>"u8.ToArray();
        var readOnOpts = new XmlSerializerOptions { ApplyDefaultValuesOnRead = true };
        var (rOn, mOn, fOn, cOn) = ReadAllRoutes<SgDefaultValuesModel>(minimalXml, readOnOpts);
        foreach (var got in new[] { rOn, mOn, fOn, cOn })
        {
            Assert.Equal("en", got.Lang);
            Assert.Equal(42, got.Count);
            Assert.Equal("guest", got.Role);
            Assert.True(got.Enabled);
            Assert.Equal(SgCliffColor.Green, got.Color);
            Assert.Equal(0, got.IgnoredOnRead); // WhenReading is NOT defaulted!
            Assert.Equal(5, got.RequiredWithDefault);
            Assert.Equal("custom", got.CustomWhenDefault);
            Assert.Equal(42, got.NullableWithNonNullDefault);
        }

        // RequiredWithDefault missing still throws even when ApplyDefaultValuesOnRead = true
        byte[] missingReqXml = "<SgDefaultValuesModel />"u8.ToArray();
        var defaultCtxOn = new SourceGenCliffsDefaultContext(new XmlSerializerOptions { ApplyDefaultValuesOnRead = true });
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgDefaultValuesModel>(missingReqXml, readOnOpts));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgDefaultValuesModel>(missingReqXml, defaultCtxOn));
        Assert.Throws<XmlProcessingException>(() => DeserializeCoreReader<SgDefaultValuesModel>(missingReqXml, defaultCtxOn, expectFast: true));

        // ApplyDefaultValuesOnRead = false leaves CLR defaults
        var (rOff, mOff, fOff, cOff) = ReadAllRoutes<SgDefaultValuesModel>(minimalXml, new XmlSerializerOptions { ApplyDefaultValuesOnRead = false });
        foreach (var got in new[] { rOff, mOff, fOff, cOff })
        {
            Assert.Null(got.Lang);
            Assert.Equal(0, got.Count);
            Assert.Null(got.Role);
            Assert.False(got.Enabled);
            Assert.Equal(SgCliffColor.Red, got.Color);
        }

        // Parameterized record with [DefaultValue]
        byte[] emptyRecXml = "<SgDefaultRecord></SgDefaultRecord>"u8.ToArray();
        var (rrOn, mrOn, frOn, crOn) = ReadAllRoutes<SgDefaultRecord>(emptyRecXml, readOnOpts, expectFastRead: true, expectCoreReader: true);
        foreach (var got in new[] { rrOn, mrOn, frOn, crOn })
            Assert.Equal((12, "rec-def"), (got.A, got.B));
        var (rrOff, mrOff, frOff, crOff) = ReadAllRoutes<SgDefaultRecord>(emptyRecXml, new XmlSerializerOptions { ApplyDefaultValuesOnRead = false }, expectFastRead: true, expectCoreReader: true);
        foreach (var got in new[] { rrOff, mrOff, frOff, crOff })
            Assert.Equal((3, "ctor-def"), (got.A, got.B));

        // 2. Write with DefaultIgnoreCondition = WhenWritingDefault:
        //    (a) Members equal to [DefaultValue] are OMITTED
        var atDefaults = new SgDefaultValuesModel
        {
            Lang = "en", Count = 42, Role = "guest", Enabled = true, Color = SgCliffColor.Green,
            IgnoredOnRead = 7, RequiredWithDefault = 99, CustomWhenDefault = "custom", NullableWithNonNullDefault = 42,
        };
        string xmlAtDefaults = await AssertAllWriteRoutesMatchAsync(atDefaults, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }, expectPipe: false);
        Assert.DoesNotContain("Lang=", xmlAtDefaults, StringComparison.Ordinal);
        Assert.DoesNotContain("<Count>", xmlAtDefaults, StringComparison.Ordinal);
        Assert.DoesNotContain("<Role>", xmlAtDefaults, StringComparison.Ordinal);
        Assert.DoesNotContain("<Enabled>", xmlAtDefaults, StringComparison.Ordinal);
        Assert.DoesNotContain("<Color>", xmlAtDefaults, StringComparison.Ordinal);
        Assert.DoesNotContain("<CustomWhenDefault>", xmlAtDefaults, StringComparison.Ordinal);
        Assert.DoesNotContain("<NullableWithNonNullDefault>", xmlAtDefaults, StringComparison.Ordinal);
        // RequiredWithDefault & IgnoredOnRead (WhenReading -> NeverIgnore on write) are still emitted!
        Assert.Contains("<RequiredWithDefault>99</RequiredWithDefault>", xmlAtDefaults, StringComparison.Ordinal);
        Assert.Contains("<IgnoredOnRead>7</IgnoredOnRead>", xmlAtDefaults, StringComparison.Ordinal);

        //    (b) CLR zero/false/null when [DefaultValue] is non-zero/non-null MUST be EMITTED!
        var clrZeros = new SgDefaultValuesModel
        {
            Lang = "", Count = 0, Role = null, Enabled = false, Color = SgCliffColor.Red,
            IgnoredOnRead = 0, RequiredWithDefault = 0, CustomWhenDefault = null, NullableWithNonNullDefault = null,
        };
        string xmlZeros = await AssertAllWriteRoutesMatchAsync(clrZeros, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }, expectPipe: false);
        Assert.Contains("Lang=\"\"", xmlZeros, StringComparison.Ordinal);
        Assert.Contains("<Count>0</Count>", xmlZeros, StringComparison.Ordinal);
        Assert.Contains("<Role xsi:nil=\"true\"", xmlZeros, StringComparison.Ordinal);
        Assert.Contains("<Enabled>false</Enabled>", xmlZeros, StringComparison.Ordinal);
        Assert.Contains("<Color>Red</Color>", xmlZeros, StringComparison.Ordinal);
        Assert.Contains("<CustomWhenDefault xsi:nil=\"true\"", xmlZeros, StringComparison.Ordinal);
        Assert.Contains("<NullableWithNonNullDefault xsi:nil=\"true\"", xmlZeros, StringComparison.Ordinal);

        //    (c) IgnoreNullValues = true (with DefaultIgnoreCondition = Never):
        //        Inherit Role == null is omitted, whereas member-level WhenWritingDefault CustomWhenDefault == null emits xsi:nil!
        string xmlIgnoreNull = await AssertAllWriteRoutesMatchAsync(clrZeros, new XmlSerializerOptions
        {
            IgnoreNullValues = true,
        }, expectPipe: false);
        Assert.DoesNotContain("<Role", xmlIgnoreNull, StringComparison.Ordinal);
        Assert.Contains("<CustomWhenDefault xsi:nil=\"true\"", xmlIgnoreNull, StringComparison.Ordinal);
    }

    // =========================================================================
    // 6. Roslyn SourceGen Snapshot & Zero-Warning Compilation Verification
    // =========================================================================

    [Fact]
    public void RoslynGenerator_EmitsFastPathsForCliffs_AndCompilesWithZeroWarnings()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.ComponentModel;
            using System.Diagnostics.CodeAnalysis;
            using CoreXml;
            using CoreXml.Serialization;

            namespace SnapshotTest;

            public sealed class LeafConv : XmlConverter<string>
            {
                public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
                public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) => writer.WriteString(value);
            }

            [XmlConverter(typeof(ConvertedEnumConv))]
            public enum ConvertedEnum { A, B }

            public sealed class ConvertedEnumConv : XmlConverter<ConvertedEnum>
            {
                public override ConvertedEnum Read(CoreXmlReader reader, XmlSerializerOptions options) => Enum.Parse<ConvertedEnum>(reader.ReadElementContentAsString());
                public override void Write(CoreXmlWriter writer, ConvertedEnum value, XmlSerializerOptions options) => writer.WriteString(value.ToString());
            }

            public sealed class CliffSnapshotModel
            {
                [XmlAttribute("Attr")] [DefaultValue("a")] public string? Attr { get; set; }
                [DefaultValue(7)] public int Num { get; set; }
                [DisallowNull] public int? DisallowCount { get; set; }
                public string RequiredNonNull { get; set; } = "";
                public List<string>? Items { get; set; }
                [XmlConverter(typeof(LeafConv))] public string? Leaf { get; set; }
                public ConvertedEnum Kind { get; set; }
            }

            public sealed record NullDefaultRecord([property: DefaultValue(null)] string? Tag = "init");

            [XmlSerializable(typeof(CliffSnapshotModel))]
            [XmlSerializable(typeof(NullDefaultRecord))]
            public partial class CliffSnapshotContext : XmlSerializerContext;
            """;

        string coreLocation = typeof(XmlSerializerOptions).Assembly.Location;
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, coreLocation, StringComparison.Ordinal))
            .Select(p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(coreLocation))
            .ToArray();

        var compilation = CSharpCompilation.Create(
            "CliffSnapshotAssembly",
            [CSharpSyntaxTree.ParseText(source, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest))],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out var genDiags);
        Assert.Empty(genDiags);

        string generated = Assert.Single(driver.GetRunResult().Results).GeneratedSources.Single().SourceText.ToString();

        // Leaf converter delegation & pending slice capture (UTF-8 fast path + CoreWriter/CoreReader bridges)
        Assert.Contains("FastConverterBridge.TryWriteLeafWithConverter", generated, StringComparison.Ordinal);
        Assert.Contains("FastConverterBridge.ReadLeafWithConverter", generated, StringComparison.Ordinal);
        Assert.Contains("FastConverterBridge.WriteCoreLeafWithConverter", generated, StringComparison.Ordinal);
        Assert.Contains("FastConverterBridge.ReadCoreLeafWithConverter", generated, StringComparison.Ordinal);
        Assert.Contains("TryCaptureCurrentElementSlice", generated, StringComparison.Ordinal);

        // No dead enum helpers emitted for type-level [XmlConverter] enum
        Assert.DoesNotContain("__FormatEnum_ConvertedEnum", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("__ParseEnum_ConvertedEnum", generated, StringComparison.Ordinal);

        // Case-insensitive fast read & no blanket option bailouts
        Assert.Contains("ReadAttributeIgnoreCase", generated, StringComparison.Ordinal);
        Assert.Contains("IsNameIgnoreCase", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Options.PropertyNameCaseInsensitive ||", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Options.RespectNullableAnnotations ||", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Options.UseCollectionPropertyNameAsItemName ||", generated, StringComparison.Ordinal);

        // Inline UseCollectionPropertyNameAsItemName, RespectNullableAnnotations, ApplyDefaultValuesOnRead
        Assert.Contains("Options.UseCollectionPropertyNameAsItemName", generated, StringComparison.Ordinal);
        Assert.Contains("Options.RespectNullableAnnotations", generated, StringComparison.Ordinal);
        Assert.Contains("Options.ApplyDefaultValuesOnRead", generated, StringComparison.Ordinal);

        // Compile generated output with zero warnings (verifying zero CS8607 on [DisallowNull] int? as well!)
        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        Assert.DoesNotContain(emit.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    // =========================================================================
    // 7. Adversarial Review Regressions (Duplicate CI Attrs, CoreWriter/CoreReader Safety, Async Graph)
    // =========================================================================

    [Fact]
    public void PropertyNameCaseInsensitive_DuplicateCaseVariantAttributes_DeclinesFastReadAndThrows()
    {
        var ctx = new SourceGenCliffsDefaultContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        var reflOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };

        // 1. Mapped attribute with duplicate case variants (id="1" ID="2")
        byte[] dupMapped = Encoding.UTF8.GetBytes("<SgCaseInsensitiveModel id=\"1\" ID=\"2\"><Name>x</Name></SgCaseInsensitiveModel>");
        Assert.False(ctx.TryDeserialize(typeof(SgCaseInsensitiveModel), dupMapped, out _));
        var sgEx = Assert.Throws<XmlProcessingException>(() => { _ = S.Deserialize<SgCaseInsensitiveModel>(dupMapped, ctx); });
        var reflEx = Assert.Throws<XmlProcessingException>(() => { _ = S.Deserialize<SgCaseInsensitiveModel>(dupMapped, reflOpts); });
        Assert.Contains("Duplicate member", sgEx.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Duplicate member", reflEx.Message, StringComparison.OrdinalIgnoreCase);
        using (var sr = new StringReader(Encoding.UTF8.GetString(dupMapped)))
        using (var r = ctx.Options.CreateCandidateReader(sr))
        {
            r.MoveToContent();
            var coreEx = Assert.Throws<XmlProcessingException>(() => { _ = ctx.TryDeserialize(typeof(SgCaseInsensitiveModel), r, out _); });
            Assert.Contains("Duplicate member", coreEx.Message, StringComparison.OrdinalIgnoreCase);
        }

        // 2. WhenReading-ignored attribute with duplicate case variants (secret="a" SECRET="b")
        byte[] dupIgnored = Encoding.UTF8.GetBytes("<SgIgnoredAttrCaseInsensitiveModel secret=\"a\" SECRET=\"b\"><Name>x</Name></SgIgnoredAttrCaseInsensitiveModel>");
        Assert.False(ctx.TryDeserialize(typeof(SgIgnoredAttrCaseInsensitiveModel), dupIgnored, out _));
        var sgIgnEx = Assert.Throws<XmlProcessingException>(() => { _ = S.Deserialize<SgIgnoredAttrCaseInsensitiveModel>(dupIgnored, ctx); });
        var reflIgnEx = Assert.Throws<XmlProcessingException>(() => { _ = S.Deserialize<SgIgnoredAttrCaseInsensitiveModel>(dupIgnored, reflOpts); });
        Assert.Contains("Duplicate member", sgIgnEx.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Duplicate member", reflIgnEx.Message, StringComparison.OrdinalIgnoreCase);
        using (var sr = new StringReader(Encoding.UTF8.GetString(dupIgnored)))
        using (var r = ctx.Options.CreateCandidateReader(sr))
        {
            r.MoveToContent();
            var coreIgnEx = Assert.Throws<XmlProcessingException>(() => { _ = ctx.TryDeserialize(typeof(SgIgnoredAttrCaseInsensitiveModel), r, out _); });
            Assert.Contains("Duplicate member", coreIgnEx.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void CoreWriter_LeafConverter_UnbalancedWritesThrowInvalidOperationException()
    {
        var ctx = new SourceGenCliffsDefaultContext(new XmlSerializerOptions());

        // 1. Unclosed child element inside leaf converter
        using (var sw = new StringWriter())
        using (var w = ctx.Options.CreateCandidateWriter(sw))
        {
            Assert.Throws<InvalidOperationException>(() =>
                ctx.TrySerialize(typeof(SgUnclosedElementLeafModel), new SgUnclosedElementLeafModel { Leaf = "bad" }, w));
        }

        // 2. Extra WriteEndElement closing ancestor element
        using (var sw = new StringWriter())
        using (var w = ctx.Options.CreateCandidateWriter(sw))
        {
            Assert.Throws<InvalidOperationException>(() =>
                ctx.TrySerialize(typeof(SgExtraEndElementLeafModel), new SgExtraEndElementLeafModel { Leaf = "bad" }, w));
        }

        // 3. Open attribute left unclosed
        using (var sw = new StringWriter())
        using (var w = ctx.Options.CreateCandidateWriter(sw))
        {
            Assert.Throws<InvalidOperationException>(() =>
                ctx.TrySerialize(typeof(SgUnclosedAttrLeafModel), new SgUnclosedAttrLeafModel { Leaf = "bad" }, w));
        }
    }

    [Fact]
    public void CoreWriter_LeafConverter_RecursiveSerializeEnforcesOptionsMaxDepth()
    {
        var ctx = new SourceGenCliffsDefaultContext(new XmlSerializerOptions());

        // Shallow recursion (Remaining = 2 -> 6 elements deep) succeeds on CoreWriter fast path and matches Reflection.
        var shallow = new SgRecursiveCallbackLeafModel { Remaining = 2 };
        string coreXml = SerializeCoreWriter(shallow, ctx, expectFast: true);
        string reflXml = S.Serialize(shallow, new XmlSerializerOptions());
        Assert.Equal(reflXml, coreXml);

        // Deep recursion (Remaining = 40 -> 82 elements > Options.MaxDepth = 64) throws XmlProcessingException
        // both on candidate writer (maxDepth=64) AND on caller writer with higher writer maxDepth=128!
        var deep = new SgRecursiveCallbackLeafModel { Remaining = 40 };
        using (var sw = new StringWriter())
        using (var w = ctx.Options.CreateCandidateWriter(sw))
        {
            Assert.Throws<XmlProcessingException>(() => ctx.TrySerialize(typeof(SgRecursiveCallbackLeafModel), deep, w));
        }

        var buf = new ArrayBufferWriter<byte>();
        var deepWriter = new CoreXml.Internal.Writer.CoreUtf8XmlWriter(
            buf,
            maxDepth: 128,
            namespaceAware: true,
            documentOperations: true,
            explicitNamespaceDeclarations: true);
        try
        {
            Assert.Throws<XmlProcessingException>(() => ctx.TrySerialize(typeof(SgRecursiveCallbackLeafModel), deep, deepWriter));
        }
        finally
        {
            try { deepWriter.Dispose(); } catch { }
        }
    }

    [Fact]
    public void CoreReader_LeafConverter_EnforcesOptionsMaxDepthOverCallerReaderLimit_AndChecksClosedState()
    {
        var ctx = new SourceGenCliffsDefaultContext(new XmlSerializerOptions());

        // Build XML with 64 nested <N> elements inside <Depth> (total depth 66 > Options.MaxDepth = 64),
        // read through a caller-owned CoreXmlReader whose own MaxDepth is 128!
        var sb = new StringBuilder("<SgDeepNestedLeafModel><Depth>");
        for (int i = 0; i < 64; i++) sb.Append("<N>");
        sb.Append('v');
        for (int i = 0; i < 64; i++) sb.Append("</N>");
        sb.Append("</Depth></SgDeepNestedLeafModel>");
        string deepXml = sb.ToString();

        var generousOpts = new XmlSerializerOptions { MaxDepth = 128 };
        generousOpts.MakeReadOnly();
        using (var sr = new StringReader(deepXml))
        using (var r = generousOpts.CreateCandidateReader(sr))
        {
            r.MoveToContent();
            Assert.Throws<XmlProcessingException>(() => { _ = ctx.TryDeserialize(typeof(SgDeepNestedLeafModel), r, out _); });
        }

        // Direct FastConverterBridge.ReadCoreLeafWithConverter with small Options.MaxDepth = 4 on reader with MaxDepth = 128
        var tightOpts = new XmlSerializerOptions { MaxDepth = 4 };
        tightOpts.MakeReadOnly();
        using (var sr = new StringReader("<SgDeepNestedLeafModel><Depth><N><N><N><N>v</N></N></N></N></Depth></SgDeepNestedLeafModel>"))
        using (var r = generousOpts.CreateCandidateReader(sr))
        {
            r.MoveToContent();
            r.ReadStartElement();
            Assert.Throws<XmlProcessingException>(() =>
                _ = CoreXml.Internal.FastConverterBridge.ReadCoreLeafWithConverter(r, new SgDeepNestedLeafConverter(), currentDepth: 1, tightOpts));
        }

        // Shallow nested element (Depth = 3) succeeds on CoreReader fast path.
        var shallowXml = "<SgDeepNestedLeafModel><Depth><N><N><N>v</N></N></N></Depth></SgDeepNestedLeafModel>";
        using (var sr = new StringReader(shallowXml))
        using (var r = generousOpts.CreateCandidateReader(sr))
        {
            r.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(SgDeepNestedLeafModel), r, out object? val));
            Assert.Equal(3, Assert.IsType<SgDeepNestedLeafModel>(val).Depth);
        }

        // Converter closing the parent reader inside Read must throw InvalidOperationException rather than silently returning.
        using (var sr = new StringReader("<SgClosingReaderLeafModel><Leaf>x</Leaf></SgClosingReaderLeafModel>"))
        using (var r = ctx.Options.CreateCandidateReader(sr))
        {
            r.MoveToContent();
            SgClosingReaderLeafConverter.ParentReaderToClose = r;
            try
            {
                Assert.Throws<InvalidOperationException>(() => { _ = ctx.TryDeserialize(typeof(SgClosingReaderLeafModel), r, out _); });
            }
            finally
            {
                SgClosingReaderLeafConverter.ParentReaderToClose = null;
            }
        }

        // Calling ReadCoreLeafWithConverter on an already-closed reader throws InvalidOperationException immediately.
        using (var sr = new StringReader("<SgDeepNestedLeafModel><Depth>x</Depth></SgDeepNestedLeafModel>"))
        using (var r = generousOpts.CreateCandidateReader(sr))
        {
            r.Close();
            Assert.Throws<InvalidOperationException>(() =>
                _ = CoreXml.Internal.FastConverterBridge.ReadCoreLeafWithConverter(r, new SgDeepNestedLeafConverter(), currentDepth: 1, tightOpts));
        }
    }

    [Fact]
    public async Task DeserializeAsync_NullableSpecificConverterAfterNonNullableSibling_PreservesNotSupportedContract()
    {
        var opts = new XmlSerializerOptions();
        opts.Converters.Add(new SgNullableIntOnlyConverter());
        var ctx = new SourceGenCliffsDefaultContext(opts);

        byte[] xml = Encoding.UTF8.GetBytes("<SgPlainThenNullableModel><Plain>1</Plain><Special>2</Special></SgPlainThenNullableModel>");
        using var ms = new MemoryStream(xml);
        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await S.DeserializeAsync<SgPlainThenNullableModel>(ms, ctx));
    }
}
