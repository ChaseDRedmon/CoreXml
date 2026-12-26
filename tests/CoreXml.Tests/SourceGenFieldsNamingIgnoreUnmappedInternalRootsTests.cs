using System.Buffers;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO.Pipelines;
using System.Reflection;
using System.Text;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace CoreXml.Tests;

// ============================================================================
// Feature 1: Mapped public fields
// ============================================================================

public enum SgFieldMode
{
    [XmlEnum("alpha")]
    Alpha = 0,
    [XmlEnum("beta")]
    Beta = 1,
}

public class SgMappedFieldsModel
{
    [XmlPropertyOrder(-1)]
    public int FirstProp { get; set; }

    public string MidProp { get; set; } = string.Empty;

    [XmlPropertyOrder(1)]
    public int LastProp { get; set; }

    [XmlElement("ZetaField")]
    public int ZetaField;

    [XmlElement("alpha_wire")]
    public string AlphaField = string.Empty;

    [XmlElement("NsField", Namespace = "urn:fields")]
    public int? NullableNsField;

    [XmlElement("ModeField")]
    public SgFieldMode ModeField;

    [XmlElement("BinaryField")]
    public byte[]? BinaryField;

    [XmlElement("DateField")]
    public DateOnly DateField;

    [XmlElement("OmitNullField")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public string? OmitNullField;

    [XmlElement("WriteOnlyField")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public int WriteOnlyField = 77;
}

public class SgIncludeMemberFieldModel
{
    [XmlIncludeMember]
    private int _secret = 9;

    public int PublicProp { get; set; }

    public int GetSecret() => _secret;
}

// ============================================================================
// Feature 2: Static naming policies
// ============================================================================

public class SgSnakeContextModel
{
    [XmlAttribute("order_id")]
    public int OrderId { get; set; }

    [XmlAttribute("lang", Namespace = "http://www.w3.org/XML/1998/namespace")]
    public string? Lang { get; set; }

    public string FirstName { get; set; } = string.Empty;

    [XmlElement("ExplicitTag")]
    public string OverrideName { get; set; } = string.Empty;

    [XmlNamingPolicy(XmlKnownNamingPolicy.KebabCaseUpper)]
    public int MemberOverrideCount { get; set; }

    [XmlElement("mapped_field_title")]
    public string MappedFieldTitle = string.Empty;

    [XmlNamingPolicy(XmlKnownNamingPolicy.CamelCase)]
    public string PropCamelOverride { get; set; } = string.Empty;
}

[XmlNamingPolicy(XmlKnownNamingPolicy.KebabCaseLower)]
public class SgKebabTypeModel
{
    [XmlAttribute("client-code")]
    public string ClientCode { get; set; } = string.Empty;

    public decimal TotalAmount { get; set; }

    public int ItemCount { get; set; }
}

[XmlNamingPolicy(XmlKnownNamingPolicy.CamelCase)]
public class SgCamelModel
{
    public string UserName { get; set; } = string.Empty;
}

[XmlNamingPolicy(XmlKnownNamingPolicy.SnakeCaseUpper)]
public class SgSnakeUpperModel
{
    public string AccountNumber { get; set; } = string.Empty;
}

[XmlNamingPolicy(XmlKnownNamingPolicy.KebabCaseUpper)]
public class SgKebabUpperModel
{
    public string RegionCode { get; set; } = string.Empty;
}

[XmlNamingPolicy(XmlKnownNamingPolicy.PascalCase)]
public class SgPascalModel
{
    public string lowerCaseName { get; set; } = string.Empty;
    public string lower_case_name { get; set; } = string.Empty;
}

// ============================================================================
// Feature 3: Ignore conditions (member & type-level)
// ============================================================================

public class SgIgnoreConditionsModel
{
    private int _whenWritingHits;
    private int _whenWritingAttrHits;
    private int _whenWritingColHits;

    [XmlIgnore]
    public int WhenWritingHits => _whenWritingHits;
    [XmlIgnore]
    public int WhenWritingAttrHits => _whenWritingAttrHits;
    [XmlIgnore]
    public int WhenWritingColHits => _whenWritingColHits;

    [XmlIgnore]
    public bool ThrowOnWhenWriting { get; set; }

    [XmlAttribute("always_attr")]
    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public int NeverAttr { get; set; }

    [XmlAttribute("default_attr")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public int DefaultAttr { get; set; }

    [XmlAttribute("omit_attr")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)]
    public int WhenWritingAttr
    {
        get
        {
            _whenWritingAttrHits++;
            if (ThrowOnWhenWriting) throw new InvalidOperationException("attr getter boom");
            return 123;
        }
        set { }
    }

    [XmlAttribute("read_ignore_attr")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public int WhenReadingAttr { get; set; } = 55;

    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public string? NeverNullString { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public int NeverDefaultInt { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public string? OmitNullString { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public int? OmitNullNullableInt { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public int OmitZeroInt { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public int? KeepZeroNullableInt { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public string? KeepEmptyString { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)]
    public string WhenWritingProp
    {
        get
        {
            _whenWritingHits++;
            if (ThrowOnWhenWriting) throw new InvalidOperationException("prop getter boom");
            return _whenWritingBacking;
        }
        set => _whenWritingBacking = value;
    }

    private string _whenWritingBacking = "secret";

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)]
    public List<int>? WhenWritingList
    {
        get
        {
            _whenWritingColHits++;
            if (ThrowOnWhenWriting) throw new InvalidOperationException("list getter boom");
            return [1, 2, 3];
        }
        set { }
    }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public int WhenReadingInt { get; set; } = 88;

    [XmlElement("SkipItem", IsUnwrapped = true)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public List<int>? WhenReadingUnwrapped { get; set; }

    public List<int> StreamTrigger { get; set; } = [10, 20];
}

[XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
public class SgTypeLevelIgnoreNullModel
{
    public string? NullStringOmitted { get; set; }
    public int? NullIntOmitted { get; set; }
    public int ZeroIntKept { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public string? NullStringKept { get; set; }
}

[XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
public class SgTypeLevelIgnoreDefaultModel
{
    public int ZeroOmitted { get; set; }
    public string? NullOmitted { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public int ZeroKept { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public string? NullKept { get; set; }
}

public class SgImmArrayWhenWritingDefaultModel
{
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<int> Items { get; set; } = ImmutableArray.Create(1, 2);
}

// ============================================================================
// Feature 4: [XmlUnmappedMemberHandling] & runtime option precedence
// ============================================================================

[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
public class SgDisallowWithAttrModel
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
public class SgDisallowTextModel
{
    [XmlText]
    public string Body { get; set; } = string.Empty;
}

[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]
public class SgSkipModel
{
    [XmlAttribute("code")]
    public string? Code { get; set; }

    public int Value { get; set; }
    public SgDisallowWithAttrModel? StrictChild { get; set; }
}

[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
public class SgDisallowParentOfSkip
{
    public int Id { get; set; }
    public SgSkipModel? LooseChild { get; set; }
}

public class SgDefaultUnmappedModel
{
    public int Count { get; set; }
    public List<int>? Numbers { get; set; }
    public string? Label { get; set; }
}

// ============================================================================
// Feature 5: Same-assembly internal models & internal context
// ============================================================================

internal enum SgInternalStatus
{
    [XmlEnum("draft")]
    Draft = 0,
    [XmlEnum("live")]
    Live = 1,
}

internal sealed class SgInternalOuter
{
    internal sealed class SgInternalInner
    {
        public int Code { get; set; }
    }
}

internal sealed class SgInternalBox<T>
{
    public T? Payload { get; set; }
}

internal sealed record class SgInternalRecord
{
    public int Id { get; set; }
    public string Label { get; set; } = string.Empty;
}

internal sealed class SgInternalModel
{
    [XmlAttribute("key")]
    public string Key { get; set; } = string.Empty;

    public SgInternalStatus Status { get; set; }
    public SgInternalOuter.SgInternalInner? Inner { get; set; }
    public SgInternalBox<SgInternalOuter.SgInternalInner>? Box { get; set; }

    [XmlElement("InternalField")]
    public int InternalField;
}

[XmlSerializable(typeof(SgInternalModel))]
[XmlSerializable(typeof(SgInternalRecord))]
[XmlSerializable(typeof(SgInternalStatus))]
[XmlSerializable(typeof(List<SgInternalModel>))]
internal sealed partial class SgInternalFastContext : XmlSerializerContext;

// ============================================================================
// Feature 6: Root-level scalars & collections
// ============================================================================

[Flags]
public enum SgRootFlagsEnum
{
    None = 0,
    Read = 1,
    Write = 2,
    Execute = 4,
}

public class SgRootItem
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

// ============================================================================
// Generated contexts
// ============================================================================

[XmlSerializable(typeof(SgMappedFieldsModel))]
[XmlSerializable(typeof(SgIncludeMemberFieldModel))]
[XmlSerializable(typeof(SgIgnoreConditionsModel))]
[XmlSerializable(typeof(SgTypeLevelIgnoreNullModel))]
[XmlSerializable(typeof(SgTypeLevelIgnoreDefaultModel))]
[XmlSerializable(typeof(SgImmArrayWhenWritingDefaultModel))]
[XmlSerializable(typeof(SgDisallowWithAttrModel))]
[XmlSerializable(typeof(SgDisallowTextModel))]
[XmlSerializable(typeof(SgSkipModel))]
[XmlSerializable(typeof(SgDisallowParentOfSkip))]
[XmlSerializable(typeof(SgDefaultUnmappedModel))]
public partial class SgParityFeaturesContext : XmlSerializerContext;

[XmlSourceGenerationOptions(PropertyNamingPolicy = XmlKnownNamingPolicy.SnakeCaseLower)]
[XmlSerializable(typeof(SgSnakeContextModel))]
[XmlSerializable(typeof(SgKebabTypeModel))]
[XmlSerializable(typeof(SgCamelModel))]
[XmlSerializable(typeof(SgSnakeUpperModel))]
[XmlSerializable(typeof(SgKebabUpperModel))]
[XmlSerializable(typeof(SgPascalModel))]
public partial class SgStaticNamingContext : XmlSerializerContext;

[XmlSourceGenerationOptions(UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow)]
[XmlSerializable(typeof(SgSkipModel))]
[XmlSerializable(typeof(SgDefaultUnmappedModel))]
public partial class SgDisallowOptionsContext : XmlSerializerContext;

[XmlSourceGenerationOptions(DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault)]
[XmlSerializable(typeof(SgIgnoreConditionsModel))]
[XmlSerializable(typeof(SgTypeLevelIgnoreNullModel))]
[XmlSerializable(typeof(SgTypeLevelIgnoreDefaultModel))]
public partial class SgWhenWritingDefaultOptionsContext : XmlSerializerContext;

[XmlSerializable(typeof(int))]
[XmlSerializable(typeof(int?))]
[XmlSerializable(typeof(string))]
[XmlSerializable(typeof(DateOnly))]
[XmlSerializable(typeof(Memory<byte>))]
[XmlSerializable(typeof(ReadOnlyMemory<byte>))]
[XmlSerializable(typeof(byte[]))]
[XmlSerializable(typeof(XmlHexBinary))]
[XmlSerializable(typeof(SgRootFlagsEnum))]
[XmlSerializable(typeof(SgRootFlagsEnum?))]
[XmlSerializable(typeof(List<SgRootItem>))]
[XmlSerializable(typeof(SgRootItem[]))]
[XmlSerializable(typeof(IReadOnlyList<SgRootItem>))]
[XmlSerializable(typeof(HashSet<int?>))]
[XmlSerializable(typeof(Collection<long>))]
[XmlSerializable(typeof(ImmutableArray<string>))]
[XmlSerializable(typeof(ImmutableArray<int>?))]
[XmlSerializable(typeof(int[]), TypeInfoPropertyName = "IntArrayInfo")]
public partial class SgRootScalarsAndCollectionsContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(int))]
[XmlSerializable(typeof(List<SgRootItem>))]
public partial class SgRootMetadataOnlyContext : XmlSerializerContext;

// ============================================================================
// Tests
// ============================================================================

public sealed class SourceGenFieldsNamingIgnoreUnmappedInternalRootsTests
{
    private static readonly string s_coreLoc = typeof(XmlSerializerOptions).Assembly.Location;
    private static readonly MetadataReference[] s_refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Distinct(StringComparer.Ordinal)
        .Where(p => !string.Equals(p, s_coreLoc, StringComparison.Ordinal))
        .Select(p => MetadataReference.CreateFromFile(p))
        .Append(MetadataReference.CreateFromFile(s_coreLoc))
        .ToArray();

    private static async Task<string> SerializeViaPipeAsync<T>(XmlSerializerContext ctx, T instance)
    {
        var pipe = new Pipe();
        Assert.True(ctx.TrySerializeAsync(typeof(T), instance, pipe.Writer, CancellationToken.None, out Task? task));
        Assert.NotNull(task);
        await task;
        await pipe.Writer.CompleteAsync();
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await pipe.Reader.ReadAsync();
            foreach (var seg in result.Buffer)
                ms.Write(seg.Span);
            pipe.Reader.AdvanceTo(result.Buffer.End);
            if (result.IsCompleted) break;
        }
        await pipe.Reader.CompleteAsync();
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static (string Xml, T RoundTripped) VerifyFullFastPathRoundTrip<T>(
        XmlSerializerContext ctx,
        T instance,
        XmlSerializerOptions? reflectionOptions = null,
        bool verifyPipe = true,
        bool expectFastRead = true,
        bool expectCoreReader = true,
        bool verifyReserializeMatchesOriginal = true,
        bool useReflectionBaseline = true)
    {
        string expectedXml = useReflectionBaseline
            ? (reflectionOptions is null
                ? XmlSerializer.Serialize(instance)
                : XmlSerializer.Serialize(instance, reflectionOptions))
            : XmlSerializer.Serialize(instance, new XmlSerializerOptions { TypeInfoResolver = ctx }, ctx.GetTypeInfo(typeof(T))!);

        Assert.True(ctx.TrySerialize(typeof(T), instance, out byte[]? fastBytes));
        Assert.NotNull(fastBytes);
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(fastBytes));

        var abw = new ArrayBufferWriter<byte>();
        Assert.True(ctx.TrySerialize(typeof(T), instance, abw));
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(abw.WrittenSpan));

        using (var ms = new MemoryStream())
        {
            Assert.True(ctx.TrySerialize(typeof(T), instance, ms));
            Assert.Equal(expectedXml, Encoding.UTF8.GetString(ms.ToArray()));
        }

        Assert.True(ctx.TrySerializeToString(typeof(T), instance, out string? fastStr));
        Assert.Equal(expectedXml, fastStr);

        using (var cwStream = new MemoryStream())
        {
            using (var cw = ctx.Options.CreateCandidateWriter(cwStream))
                Assert.True(ctx.TrySerialize(typeof(T), instance, cw));
            Assert.Equal(expectedXml, Encoding.UTF8.GetString(cwStream.ToArray()));
        }

        if (verifyPipe)
        {
            string pipeXml = SerializeViaPipeAsync(ctx, instance).GetAwaiter().GetResult();
            Assert.Equal(expectedXml, pipeXml);
        }

        bool fastReadHit = ctx.TryDeserialize(typeof(T), fastBytes, out object? fastObj);
        Assert.Equal(expectFastRead, fastReadHit);

        T roundTripped;
        if (expectFastRead)
        {
            roundTripped = (T)fastObj!;
            if (verifyReserializeMatchesOriginal)
                Assert.Equal(expectedXml, XmlSerializer.Serialize(roundTripped, ctx));
        }
        else
        {
            roundTripped = XmlSerializer.Deserialize<T>(fastBytes, ctx)!;
            if (verifyReserializeMatchesOriginal)
                Assert.Equal(expectedXml, XmlSerializer.Serialize(roundTripped, ctx));
        }

        using (var crStream = new MemoryStream(fastBytes))
        using (var cr = ctx.Options.CreateCandidateReader(crStream))
        {
            Assert.Equal(CoreXmlNodeType.Element, cr.MoveToContent());
            bool coreReadHit = ctx.TryDeserialize(typeof(T), cr, out object? coreObj);
            Assert.Equal(expectCoreReader, coreReadHit);
            if (expectCoreReader)
            {
                T coreCopy = (T)coreObj!;
                if (verifyReserializeMatchesOriginal)
                    Assert.Equal(expectedXml, XmlSerializer.Serialize(coreCopy, ctx));
                else
                    Assert.Equal(XmlSerializer.Serialize(roundTripped, ctx), XmlSerializer.Serialize(coreCopy, ctx));
            }
        }

        return (expectedXml, roundTripped);
    }

    // ------------------------------------------------------------------------
    // 1. Mapped Public Fields
    // ------------------------------------------------------------------------

    [Fact]
    public void MappedPublicFields_FullFastPathParityAndExactOrdering()
    {
        var ctx = SgParityFeaturesContext.Default;
        var model = new SgMappedFieldsModel
        {
            FirstProp = 1,
            MidProp = "mid",
            LastProp = 99,
            ZetaField = 42,
            AlphaField = "a&b",
            NullableNsField = 7,
            ModeField = SgFieldMode.Beta,
            BinaryField = [1, 2, 3, 4],
            DateField = new DateOnly(2026, 12, 25),
            OmitNullField = null,
            WriteOnlyField = 555,
        };

        var (xml, copy) = VerifyFullFastPathRoundTrip(ctx, model, verifyReserializeMatchesOriginal: false);

        // Verify order: FirstProp (-1), MidProp (0), fields sorted ordinal by field name, LastProp (+1)
        int iFirst = xml.IndexOf("<FirstProp>", StringComparison.Ordinal);
        int iMid = xml.IndexOf("<MidProp>", StringComparison.Ordinal);
        int iAlpha = xml.IndexOf("<alpha_wire>", StringComparison.Ordinal);
        int iBin = xml.IndexOf("<BinaryField>", StringComparison.Ordinal);
        int iDate = xml.IndexOf("<DateField>", StringComparison.Ordinal);
        int iMode = xml.IndexOf("<ModeField>", StringComparison.Ordinal);
        int iNs = xml.IndexOf("<NsField xmlns=\"urn:fields\">", StringComparison.Ordinal);
        int iWriteOnly = xml.IndexOf("<WriteOnlyField>555</WriteOnlyField>", StringComparison.Ordinal);
        int iZeta = xml.IndexOf("<ZetaField>", StringComparison.Ordinal);
        int iLast = xml.IndexOf("<LastProp>", StringComparison.Ordinal);

        Assert.True(iFirst < iMid && iMid < iAlpha && iAlpha < iBin && iBin < iDate &&
            iDate < iMode && iMode < iNs && iNs < iWriteOnly &&
            iWriteOnly < iZeta && iZeta < iLast, xml);
        Assert.DoesNotContain("OmitNullField", xml, StringComparison.Ordinal);

        Assert.Equal(1, copy.FirstProp);
        Assert.Equal("mid", copy.MidProp);
        Assert.Equal(99, copy.LastProp);
        Assert.Equal(42, copy.ZetaField);
        Assert.Equal("a&b", copy.AlphaField);
        Assert.Equal(7, copy.NullableNsField);
        Assert.Equal(SgFieldMode.Beta, copy.ModeField);
        Assert.Equal([1, 2, 3, 4], copy.BinaryField);
        Assert.Equal(new DateOnly(2026, 12, 25), copy.DateField);
        // WriteOnlyField has Condition = WhenReading so deserialization preserves default (77)
        Assert.Equal(77, copy.WriteOnlyField);

        // [XmlIncludeMember] private field still safely declines fast path and round-trips via metadata
        var inc = new SgIncludeMemberFieldModel { PublicProp = 3 };
        Assert.False(ctx.TrySerialize(typeof(SgIncludeMemberFieldModel), inc, out _));
        string incXml = XmlSerializer.Serialize(inc, ctx);
        Assert.Contains("<_secret>9</_secret>", incXml, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------
    // 2. Compile-Time Static Naming Policies
    // ------------------------------------------------------------------------

    [Fact]
    public void StaticNamingPolicies_AllSixPoliciesAndPrecedence_HitFastPaths()
    {
        var ctx = SgStaticNamingContext.Default;
        var reflOpts = new XmlSerializerOptions { PropertyNamingPolicy = XmlNamingPolicy.SnakeCaseLower };

        var snake = new SgSnakeContextModel
        {
            OrderId = 7,
            Lang = "en-US",
            FirstName = "Ada",
            OverrideName = "kept",
            MemberOverrideCount = 3,
            MappedFieldTitle = "field-val",
            PropCamelOverride = "camel-val",
        };
        var (snakeXml, snakeCopy) = VerifyFullFastPathRoundTrip(ctx, snake, reflOpts);
        Assert.Equal(
            "<SgSnakeContextModel order_id=\"7\" xml:lang=\"en-US\"><first_name>Ada</first_name><ExplicitTag>kept</ExplicitTag><MEMBER-OVERRIDE-COUNT>3</MEMBER-OVERRIDE-COUNT><propCamelOverride>camel-val</propCamelOverride><mapped_field_title>field-val</mapped_field_title></SgSnakeContextModel>",
            snakeXml);
        Assert.Equal("en-US", snakeCopy.Lang);
        Assert.Equal("camel-val", snakeCopy.PropCamelOverride);

        var (kebabXml, _) = VerifyFullFastPathRoundTrip(ctx, new SgKebabTypeModel { ClientCode = "ACME", TotalAmount = 12.5m, ItemCount = 4 }, reflOpts);
        Assert.Equal("<SgKebabTypeModel client-code=\"ACME\"><total-amount>12.5</total-amount><item-count>4</item-count></SgKebabTypeModel>", kebabXml);

        var (camelXml, _) = VerifyFullFastPathRoundTrip(ctx, new SgCamelModel { UserName = "u" }, reflOpts);
        Assert.Equal("<SgCamelModel><userName>u</userName></SgCamelModel>", camelXml);

        var (snakeUpperXml, _) = VerifyFullFastPathRoundTrip(ctx, new SgSnakeUpperModel { AccountNumber = "A1" }, reflOpts);
        Assert.Equal("<SgSnakeUpperModel><ACCOUNT_NUMBER>A1</ACCOUNT_NUMBER></SgSnakeUpperModel>", snakeUpperXml);

        var (kebabUpperXml, _) = VerifyFullFastPathRoundTrip(ctx, new SgKebabUpperModel { RegionCode = "US" }, reflOpts);
        Assert.Equal("<SgKebabUpperModel><REGION-CODE>US</REGION-CODE></SgKebabUpperModel>", kebabUpperXml);

        var (pascalXml, _) = VerifyFullFastPathRoundTrip(ctx, new SgPascalModel { lowerCaseName = "p", lower_case_name = "q" }, reflOpts);
        Assert.Equal("<SgPascalModel><LowerCaseName>p</LowerCaseName><Lower_Case_Name>q</Lower_Case_Name></SgPascalModel>", pascalXml);
    }

    // ------------------------------------------------------------------------
    // 3. Member & Type-Level [XmlIgnore(Condition = ...)]
    // ------------------------------------------------------------------------

    [Fact]
    public async Task IgnoreConditions_WriteSemantics_GetterSideEffects_And_ReadSemantics()
    {
        var defaultCtx = SgParityFeaturesContext.Default;
        var wwdCtx = SgWhenWritingDefaultOptionsContext.Default;
        var wwdReflOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };

        var m = new SgIgnoreConditionsModel
        {
            NeverAttr = 0,
            DefaultAttr = 0,
            WhenReadingAttr = 55,
            NeverNullString = null,
            NeverDefaultInt = 0,
            OmitNullString = null,
            OmitNullNullableInt = null,
            OmitZeroInt = 0,
            KeepZeroNullableInt = 0,
            KeepEmptyString = "",
            WhenWritingProp = "hidden",
            WhenReadingInt = 88,
            WhenReadingUnwrapped = [1, 2],
            StreamTrigger = [10, 20],
        };

        // Test under Default (Never) options — check getter side-effects fire EXACTLY ONCE per write path
        string expectedDefault = XmlSerializer.Serialize(m);
        Assert.Equal(1, m.WhenWritingHits);
        Assert.Equal(1, m.WhenWritingAttrHits);
        Assert.Equal(1, m.WhenWritingColHits);

        Assert.True(defaultCtx.TrySerialize(typeof(SgIgnoreConditionsModel), m, out byte[]? fastBytes));
        Assert.Equal(expectedDefault, Encoding.UTF8.GetString(fastBytes!));
        Assert.Equal(2, m.WhenWritingHits);
        Assert.Equal(2, m.WhenWritingAttrHits);
        Assert.Equal(2, m.WhenWritingColHits);

        using (var cwStream = new MemoryStream())
        {
            using (var cw = defaultCtx.Options.CreateCandidateWriter(cwStream))
                Assert.True(defaultCtx.TrySerialize(typeof(SgIgnoreConditionsModel), m, cw));
            Assert.Equal(expectedDefault, Encoding.UTF8.GetString(cwStream.ToArray()));
        }
        Assert.Equal(3, m.WhenWritingHits);
        Assert.Equal(3, m.WhenWritingAttrHits);
        Assert.Equal(3, m.WhenWritingColHits);

        string pipeXml = await SerializeViaPipeAsync(defaultCtx, m);
        Assert.Equal(expectedDefault, pipeXml);
        Assert.Equal(4, m.WhenWritingHits);
        Assert.Equal(4, m.WhenWritingAttrHits);
        Assert.Equal(4, m.WhenWritingColHits);

        // Verify exact presence/omission
        Assert.Contains("always_attr=\"0\"", expectedDefault, StringComparison.Ordinal);
        Assert.DoesNotContain("default_attr=", expectedDefault, StringComparison.Ordinal);
        Assert.DoesNotContain("omit_attr=", expectedDefault, StringComparison.Ordinal);
        Assert.Contains("read_ignore_attr=\"55\"", expectedDefault, StringComparison.Ordinal);
        Assert.Contains("<NeverNullString xsi:nil=\"true\"", expectedDefault, StringComparison.Ordinal);
        Assert.Contains("<NeverDefaultInt>0</NeverDefaultInt>", expectedDefault, StringComparison.Ordinal);
        Assert.DoesNotContain("OmitNullString", expectedDefault, StringComparison.Ordinal);
        Assert.DoesNotContain("OmitNullNullableInt", expectedDefault, StringComparison.Ordinal);
        Assert.DoesNotContain("OmitZeroInt", expectedDefault, StringComparison.Ordinal);
        Assert.Contains("<KeepZeroNullableInt>0</KeepZeroNullableInt>", expectedDefault, StringComparison.Ordinal);
        Assert.Contains("<KeepEmptyString />", expectedDefault, StringComparison.Ordinal);
        Assert.DoesNotContain("WhenWritingProp", expectedDefault, StringComparison.Ordinal);
        Assert.DoesNotContain("WhenWritingList", expectedDefault, StringComparison.Ordinal);
        Assert.Contains("<WhenReadingInt>88</WhenReadingInt>", expectedDefault, StringComparison.Ordinal);
        Assert.Contains("<SkipItem>1</SkipItem><SkipItem>2</SkipItem>", expectedDefault, StringComparison.Ordinal);

        // Verify under DefaultIgnoreCondition = WhenWritingDefault: Never & WhenWritingNull(non-nullable int) override global default
        VerifyFullFastPathRoundTrip(wwdCtx, m, wwdReflOpts, verifyReserializeMatchesOriginal: false);

        // Verify WhenWriting getter exception propagates across FastWrite, CoreWriter, and PipeWriter
        var throwing = new SgIgnoreConditionsModel { ThrowOnWhenWriting = true };
        Assert.Throws<InvalidOperationException>(() => defaultCtx.TrySerialize(typeof(SgIgnoreConditionsModel), throwing, out _));
        using (var cwStream = new MemoryStream())
        using (var cw = defaultCtx.Options.CreateCandidateWriter(cwStream))
            Assert.Throws<InvalidOperationException>(() => defaultCtx.TrySerialize(typeof(SgIgnoreConditionsModel), throwing, cw));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SerializeViaPipeAsync(defaultCtx, throwing));

        // Verify WhenReading read semantics on BOTH FastRead and CoreReader:
        // - unparseable attribute & wrapped element & unwrapped items are skipped without throwing or overwriting defaults
        // - WhenWriting property IS deserialized!
        const string readXml =
            "<SgIgnoreConditionsModel read_ignore_attr=\"not-an-int\">" +
            "<WhenWritingProp>loaded-secret</WhenWritingProp>" +
            "<WhenReadingInt>not-a-number</WhenReadingInt>" +
            "<SkipItem>bad1</SkipItem><SkipItem>bad2</SkipItem>" +
            "</SgIgnoreConditionsModel>";
        byte[] readUtf8 = Encoding.UTF8.GetBytes(readXml);

        Assert.True(defaultCtx.TryDeserialize(typeof(SgIgnoreConditionsModel), readUtf8, out object? fastObj));
        var fastRes = Assert.IsType<SgIgnoreConditionsModel>(fastObj);
        Assert.Equal("loaded-secret", fastRes.WhenWritingProp);
        Assert.Equal(55, fastRes.WhenReadingAttr);
        Assert.Equal(88, fastRes.WhenReadingInt);
        Assert.Null(fastRes.WhenReadingUnwrapped);

        using (var crStream = new MemoryStream(readUtf8))
        using (var cr = defaultCtx.Options.CreateCandidateReader(crStream))
        {
            Assert.Equal(CoreXmlNodeType.Element, cr.MoveToContent());
            Assert.True(defaultCtx.TryDeserialize(typeof(SgIgnoreConditionsModel), cr, out object? coreObj));
            var coreRes = Assert.IsType<SgIgnoreConditionsModel>(coreObj);
            Assert.Equal("loaded-secret", coreRes.WhenWritingProp);
            Assert.Equal(55, coreRes.WhenReadingAttr);
            Assert.Equal(88, coreRes.WhenReadingInt);
            Assert.Null(coreRes.WhenReadingUnwrapped);
        }

        // Duplicate WhenReading wrapped element must still reject on both FastRead and CoreReader
        const string dupReadXml = "<SgIgnoreConditionsModel><WhenReadingInt>1</WhenReadingInt><WhenReadingInt>2</WhenReadingInt></SgIgnoreConditionsModel>";
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<SgIgnoreConditionsModel>(dupReadXml, defaultCtx));
        using (var crStream = new MemoryStream(Encoding.UTF8.GetBytes(dupReadXml)))
        using (var cr = defaultCtx.Options.CreateCandidateReader(crStream))
        {
            Assert.Equal(CoreXmlNodeType.Element, cr.MoveToContent());
            Assert.Throws<XmlProcessingException>(() => { _ = defaultCtx.TryDeserialize(typeof(SgIgnoreConditionsModel), cr, out _); });
        }

        // Type-level [XmlIgnore(Condition = WhenWritingNull)] omits null ref/nullable while keeping non-nullable 0 (even under global WhenWritingDefault!)
        var typeNull = new SgTypeLevelIgnoreNullModel { NullStringOmitted = null, NullIntOmitted = null, ZeroIntKept = 0, NullStringKept = null };
        var (tnXml, _) = VerifyFullFastPathRoundTrip(defaultCtx, typeNull);
        Assert.DoesNotContain("NullStringOmitted", tnXml, StringComparison.Ordinal);
        Assert.DoesNotContain("NullIntOmitted", tnXml, StringComparison.Ordinal);
        Assert.Contains("<ZeroIntKept>0</ZeroIntKept>", tnXml, StringComparison.Ordinal);
        Assert.Contains("<NullStringKept xsi:nil=\"true\"", tnXml, StringComparison.Ordinal);
        VerifyFullFastPathRoundTrip(wwdCtx, typeNull, wwdReflOpts);

        // Type-level [XmlIgnore(Condition = WhenWritingDefault)] with Never overrides
        var typeLevel = new SgTypeLevelIgnoreDefaultModel { ZeroOmitted = 0, NullOmitted = null, ZeroKept = 0, NullKept = null };
        var (tlXml, _) = VerifyFullFastPathRoundTrip(defaultCtx, typeLevel);
        Assert.DoesNotContain("ZeroOmitted", tlXml, StringComparison.Ordinal);
        Assert.DoesNotContain("NullOmitted", tlXml, StringComparison.Ordinal);
        Assert.Contains("<ZeroKept>0</ZeroKept>", tlXml, StringComparison.Ordinal);
        Assert.Contains("<NullKept xsi:nil=\"true\"", tlXml, StringComparison.Ordinal);

        // Non-nullable ImmutableArray with WhenWritingDefault bails out of fast write safely and matches Reflection's NotSupportedException
        var imm = new SgImmArrayWhenWritingDefaultModel { Items = ImmutableArray.Create(1, 2) };
        Assert.False(defaultCtx.TrySerialize(typeof(SgImmArrayWhenWritingDefaultModel), imm, out _));
        var reflImmEx = Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(imm));
        var sgImmEx = Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(imm, defaultCtx));
        Assert.Equal(reflImmEx.Message, sgImmEx.Message);
    }

    // ------------------------------------------------------------------------
    // 4. [XmlUnmappedMemberHandling(Disallow | Skip)] & runtime precedence
    // ------------------------------------------------------------------------

    [Fact]
    public void UnmappedMemberHandling_FastPathsAndPrecedence_EnforceElementsAndAttributes()
    {
        var defaultCtx = SgParityFeaturesContext.Default;
        var disallowCtx = SgDisallowOptionsContext.Default;

        // Attributed Disallow model: FastWrite/CoreWriter/PipeWriter engage; FastRead declines attributed Disallow to CoreReader; CoreReader handles it directly!
        var attrStrict = new SgDisallowWithAttrModel { Id = 7, Name = "ok" };
        VerifyFullFastPathRoundTrip(defaultCtx, attrStrict, expectFastRead: false, expectCoreReader: true);

        // Disallow model with no attributes on XML (<SgDisallowWithAttrModel><Name>ok</Name></SgDisallowWithAttrModel>) stays on FastRead!
        byte[] noAttrStrictBytes = Encoding.UTF8.GetBytes("<SgDisallowWithAttrModel><Name>ok</Name></SgDisallowWithAttrModel>");
        Assert.True(defaultCtx.TryDeserialize(typeof(SgDisallowWithAttrModel), noAttrStrictBytes, out object? noAttrObj));
        Assert.Equal("ok", Assert.IsType<SgDisallowWithAttrModel>(noAttrObj).Name);

        // Unknown element & unknown attribute rejected on both Deserialize and CoreReader
        foreach (string badXml in new[]
        {
            "<SgDisallowWithAttrModel id=\"7\"><Name>ok</Name><Unknown>1</Unknown></SgDisallowWithAttrModel>",
            "<SgDisallowWithAttrModel id=\"7\" extra=\"1\"><Name>ok</Name></SgDisallowWithAttrModel>",
        })
        {
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<SgDisallowWithAttrModel>(badXml, defaultCtx));
            using var crStream = new MemoryStream(Encoding.UTF8.GetBytes(badXml));
            using var cr = defaultCtx.Options.CreateCandidateReader(crStream);
            Assert.Equal(CoreXmlNodeType.Element, cr.MoveToContent());
            Assert.Throws<XmlProcessingException>(() => { _ = defaultCtx.TryDeserialize(typeof(SgDisallowWithAttrModel), cr, out _); });
        }

        // Disallow [XmlText] model rejects unexpected child element while allowing valid text
        var textStrict = new SgDisallowTextModel { Body = "hello" };
        VerifyFullFastPathRoundTrip(defaultCtx, textStrict);
        const string badTextXml = "<SgDisallowTextModel>hello<Unexpected /></SgDisallowTextModel>";
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<SgDisallowTextModel>(badTextXml, defaultCtx));
        using (var crStream = new MemoryStream(Encoding.UTF8.GetBytes(badTextXml)))
        using (var cr = defaultCtx.Options.CreateCandidateReader(crStream))
        {
            Assert.Equal(CoreXmlNodeType.Element, cr.MoveToContent());
            Assert.Throws<XmlProcessingException>(() => { _ = defaultCtx.TryDeserialize(typeof(SgDisallowTextModel), cr, out _); });
        }

        // Model-level [XmlUnmappedMemberHandling(Skip)] overrides runtime Options.UnmappedMemberHandling = Disallow
        const string skipExtraXml = "<SgSkipModel code=\"c\" extraAttr=\"ignored\"><Value>11</Value><ExtraElem>ignored</ExtraElem></SgSkipModel>";
        var skipDeser = XmlSerializer.Deserialize<SgSkipModel>(skipExtraXml, disallowCtx)!;
        Assert.Equal("c", skipDeser.Code);
        Assert.Equal(11, skipDeser.Value);
        using (var crStream = new MemoryStream(Encoding.UTF8.GetBytes(skipExtraXml)))
        using (var cr = disallowCtx.Options.CreateCandidateReader(crStream))
        {
            Assert.Equal(CoreXmlNodeType.Element, cr.MoveToContent());
            Assert.True(disallowCtx.TryDeserialize(typeof(SgSkipModel), cr, out object? coreSkip));
            Assert.Equal(11, Assert.IsType<SgSkipModel>(coreSkip).Value);
        }

        // Nested precedence: Disallow parent with Skip child
        const string parentDisallowChildSkipOk = "<SgDisallowParentOfSkip><Id>1</Id><LooseChild extra=\"1\"><Value>2</Value><Noise>x</Noise></LooseChild></SgDisallowParentOfSkip>";
        var nestedOk = XmlSerializer.Deserialize<SgDisallowParentOfSkip>(parentDisallowChildSkipOk, defaultCtx)!;
        Assert.Equal(1, nestedOk.Id);
        Assert.Equal(2, nestedOk.LooseChild!.Value);
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<SgDisallowParentOfSkip>("<SgDisallowParentOfSkip><Id>1</Id><Noise /><LooseChild><Value>2</Value></LooseChild></SgDisallowParentOfSkip>", defaultCtx));

        // Nested precedence: Skip parent with Disallow child
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<SgSkipModel>("<SgSkipModel><Noise /><StrictChild id=\"1\"><Name>a</Name><Bad /></StrictChild></SgSkipModel>", defaultCtx));

        // Runtime Options.UnmappedMemberHandling = Disallow on unattributed model & collection
        var defModel = new SgDefaultUnmappedModel { Count = 5, Numbers = [1, 2], Label = "ok" };
        VerifyFullFastPathRoundTrip(disallowCtx, defModel);
        foreach (string badOptXml in new[]
        {
            "<SgDefaultUnmappedModel><Count>5</Count><Unknown>1</Unknown></SgDefaultUnmappedModel>",
            "<SgDefaultUnmappedModel extra=\"1\"><Count>5</Count></SgDefaultUnmappedModel>",
            "<SgDefaultUnmappedModel><Count extra=\"1\">5</Count></SgDefaultUnmappedModel>",
            "<SgDefaultUnmappedModel><Label xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" extra=\"1\" /></SgDefaultUnmappedModel>",
            "<SgDefaultUnmappedModel><Numbers><Item>1</Item><Wrong>2</Wrong></Numbers></SgDefaultUnmappedModel>",
        })
        {
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<SgDefaultUnmappedModel>(badOptXml, disallowCtx));
            using var crStream = new MemoryStream(Encoding.UTF8.GetBytes(badOptXml));
            using var cr = disallowCtx.Options.CreateCandidateReader(crStream);
            Assert.Equal(CoreXmlNodeType.Element, cr.MoveToContent());
            Assert.Throws<XmlProcessingException>(() => { _ = disallowCtx.TryDeserialize(typeof(SgDefaultUnmappedModel), cr, out _); });
        }
    }

    // ------------------------------------------------------------------------
    // 5. Same-Assembly Internal Models & Internal Contexts
    // ------------------------------------------------------------------------

    [Fact]
    public void InternalContextAndModels_EmitInternalMembers_And_HitAllFastPaths()
    {
        var ctxType = typeof(SgInternalFastContext);
        Assert.True(ctxType.IsNotPublic);
        var defaultProp = ctxType.GetProperty("Default", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        Assert.True(defaultProp.GetMethod!.IsAssembly);
        Assert.False(defaultProp.GetMethod.IsPublic);
        var modelProp = ctxType.GetProperty("SgInternalModel", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        Assert.True(modelProp.GetMethod!.IsAssembly);
        Assert.False(modelProp.GetMethod.IsPublic);

        var ctx = SgInternalFastContext.Default;
        var model = new SgInternalModel
        {
            Key = "k1",
            Status = SgInternalStatus.Live,
            Inner = new SgInternalOuter.SgInternalInner { Code = 12 },
            Box = new SgInternalBox<SgInternalOuter.SgInternalInner> { Payload = new SgInternalOuter.SgInternalInner { Code = 34 } },
            InternalField = 99,
        };
        var (xml, copy) = VerifyFullFastPathRoundTrip(ctx, model, useReflectionBaseline: false);
        Assert.Contains("key=\"k1\"", xml, StringComparison.Ordinal);
        Assert.Contains("<Status>live</Status>", xml, StringComparison.Ordinal);
        Assert.Contains("<InternalField>99</InternalField>", xml, StringComparison.Ordinal);
        Assert.Equal(99, copy.InternalField);
        Assert.Equal(34, copy.Box?.Payload?.Code);

        var rec = new SgInternalRecord { Id = 7, Label = "rec" };
        var (recXml, recCopy) = VerifyFullFastPathRoundTrip(ctx, rec, useReflectionBaseline: false);
        Assert.Equal("<SgInternalRecord><Id>7</Id><Label>rec</Label></SgInternalRecord>", recXml);
        Assert.Equal(rec, recCopy);

        // Internal root enum and internal root list
        VerifyFullFastPathRoundTrip(ctx, SgInternalStatus.Live, verifyPipe: false, useReflectionBaseline: false);
        VerifyFullFastPathRoundTrip(ctx, new List<SgInternalModel> { model }, verifyPipe: false, useReflectionBaseline: false);
    }

    // ------------------------------------------------------------------------
    // 6. Root-Level Scalars & Root-Level Collections
    // ------------------------------------------------------------------------

    [Fact]
    public void RootScalarsAndCollections_MatchReflectionByteForByte_OnAllFastPaths()
    {
        var ctx = SgRootScalarsAndCollectionsContext.Default;

        // Non-empty scalars
        VerifyFullFastPathRoundTrip(ctx, 42, verifyPipe: false);
        VerifyFullFastPathRoundTrip<int?>(ctx, 42, verifyPipe: false);
        VerifyFullFastPathRoundTrip(ctx, "hello <world> & \"friends\"", verifyPipe: false);
        VerifyFullFastPathRoundTrip(ctx, new DateOnly(2026, 12, 25), verifyPipe: false);
        VerifyFullFastPathRoundTrip(ctx, new Memory<byte>([1, 2, 3, 4]), verifyPipe: false);
        VerifyFullFastPathRoundTrip(ctx, new ReadOnlyMemory<byte>([5, 6, 7]), verifyPipe: false);
        VerifyFullFastPathRoundTrip(ctx, new byte[] { 8, 9, 10 }, verifyPipe: false);
        VerifyFullFastPathRoundTrip(ctx, new XmlHexBinary(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }), verifyPipe: false);
        VerifyFullFastPathRoundTrip(ctx, SgRootFlagsEnum.Read | SgRootFlagsEnum.Execute, verifyPipe: false);
        VerifyFullFastPathRoundTrip<SgRootFlagsEnum?>(ctx, SgRootFlagsEnum.Write, verifyPipe: false);

        // Empty self-closing scalars
        var (emptyStrXml, emptyStr) = VerifyFullFastPathRoundTrip(ctx, "", verifyPipe: false);
        Assert.Equal("<String />", emptyStrXml);
        Assert.Equal("", emptyStr);
        var (emptyBytesXml, emptyBytes) = VerifyFullFastPathRoundTrip(ctx, Array.Empty<byte>(), verifyPipe: false);
        Assert.Equal("<Array />", emptyBytesXml);
        Assert.Empty(emptyBytes);
        var (emptyMemXml, emptyMem) = VerifyFullFastPathRoundTrip(ctx, Memory<byte>.Empty, verifyPipe: false);
        Assert.Equal("<Memory />", emptyMemXml);
        Assert.True(emptyMem.IsEmpty);
        var (emptyHexXml, emptyHex) = VerifyFullFastPathRoundTrip(ctx, new XmlHexBinary(ReadOnlyMemory<byte>.Empty), verifyPipe: false);
        Assert.Equal("<XmlHexBinary />", emptyHexXml);
        Assert.True(emptyHex.Bytes.IsEmpty);
        var (noneFlagsXml, noneFlags) = VerifyFullFastPathRoundTrip(ctx, SgRootFlagsEnum.None, verifyPipe: false);
        Assert.Equal("<SgRootFlagsEnum>None</SgRootFlagsEnum>", noneFlagsXml);
        Assert.Equal(SgRootFlagsEnum.None, noneFlags);

        // Root collections
        var items = new List<SgRootItem>
        {
            new() { Id = 1, Name = "One" },
            new() { Id = 2, Name = "Two" },
        };
        var (listXml, listCopy) = VerifyFullFastPathRoundTrip(ctx, items, verifyPipe: false);
        Assert.Equal("<List><Item id=\"1\"><Name>One</Name></Item><Item id=\"2\"><Name>Two</Name></Item></List>", listXml);
        Assert.Equal(2, listCopy.Count);

        var (arrXml, arrCopy) = VerifyFullFastPathRoundTrip(ctx, items.ToArray(), verifyPipe: false);
        Assert.Equal("<Array><Item id=\"1\"><Name>One</Name></Item><Item id=\"2\"><Name>Two</Name></Item></Array>", arrXml);
        Assert.Equal(2, arrCopy.Length);

        VerifyFullFastPathRoundTrip<IReadOnlyList<SgRootItem>>(ctx, items, verifyPipe: false);
        VerifyFullFastPathRoundTrip(ctx, new HashSet<int?> { 1, null, 3 }, verifyPipe: false);
        VerifyFullFastPathRoundTrip(ctx, new Collection<long> { 100L, -200L }, verifyPipe: false);
        VerifyFullFastPathRoundTrip(ctx, ImmutableArray.Create("a", "", "b"), verifyPipe: false);
        VerifyFullFastPathRoundTrip<ImmutableArray<int>?>(ctx, ImmutableArray.Create(7, 8), verifyPipe: false);
        VerifyFullFastPathRoundTrip(ctx, new[] { 10, 20, 30 }, verifyPipe: false);
        Assert.Same(ctx.IntArrayInfo, ctx.GetTypeInfo(typeof(int[])));

        // Empty collections
        var (emptyListXml, emptyList) = VerifyFullFastPathRoundTrip(ctx, new List<SgRootItem>(), verifyPipe: false);
        Assert.Equal("<List />", emptyListXml);
        Assert.Empty(emptyList);
        var (emptyArrXml, emptyArr) = VerifyFullFastPathRoundTrip(ctx, Array.Empty<SgRootItem>(), verifyPipe: false);
        Assert.Equal("<Array />", emptyArrXml);
        Assert.Empty(emptyArr);
        var (emptyImmXml, emptyImm) = VerifyFullFastPathRoundTrip(ctx, ImmutableArray<string>.Empty, verifyPipe: false);
        Assert.Equal("<ImmutableArray />", emptyImmXml);
        Assert.True(emptyImm.IsEmpty);

        // Root null -> xsi:nil (even under IgnoreNullValues / WhenWritingDefault)
        var ignoreNullCtx = new SgRootScalarsAndCollectionsContext(new XmlSerializerOptions { IgnoreNullValues = true });
        foreach (var (t, expectedRoot) in new (Type Type, string Root)[]
        {
            (typeof(int?), "Int32"),
            (typeof(string), "String"),
            (typeof(byte[]), "Array"),
            (typeof(List<SgRootItem>), "List"),
            (typeof(SgRootItem[]), "Array"),
            (typeof(ImmutableArray<int>?), "ImmutableArray"),
        })
        {
            string expectedNil = $"<{expectedRoot} xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />";
            Assert.True(ignoreNullCtx.TrySerialize(t, null, out byte[]? nilBytes));
            Assert.Equal(expectedNil, Encoding.UTF8.GetString(nilBytes!));
            using (var cwStream = new MemoryStream())
            {
                using (var cw = ignoreNullCtx.Options.CreateCandidateWriter(cwStream))
                    Assert.True(ignoreNullCtx.TrySerialize(t, null, cw));
                Assert.Equal(expectedNil, Encoding.UTF8.GetString(cwStream.ToArray()));
            }
            Assert.True(ignoreNullCtx.TryDeserialize(t, nilBytes!, out object? fastNil));
            Assert.Null(fastNil);
            using (var crStream = new MemoryStream(nilBytes!))
            using (var cr = ignoreNullCtx.Options.CreateCandidateReader(crStream))
            {
                Assert.Equal(CoreXmlNodeType.Element, cr.MoveToContent());
                Assert.True(ignoreNullCtx.TryDeserialize(t, cr, out object? coreNil));
                Assert.Null(coreNil);
            }
        }

        // Null on non-nullable value-type root declines TrySerialize and rejects xsi:nil
        Assert.False(ctx.TrySerialize(typeof(int), null, out _));
        Assert.False(ctx.TrySerialize(typeof(ImmutableArray<string>), null, out _));
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<int>("<Int32 xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", ctx));

        // Uninitialized ImmutableArray<T> throws exact InvalidOperationException
        Assert.Throws<InvalidOperationException>(() => ctx.TrySerialize(typeof(ImmutableArray<string>), default(ImmutableArray<string>), out _));

        // Indented root collection matches Reflection byte-for-byte
        var indentedOpts = new XmlSerializerOptions { WriteIndented = true };
        var indentedCtx = new SgRootScalarsAndCollectionsContext(indentedOpts);
        Assert.True(indentedCtx.TrySerializeToString(typeof(List<SgRootItem>), items, out string? indentedFast));
        Assert.Equal(XmlSerializer.Serialize(items, indentedOpts), indentedFast);

        // Metadata-only root context declines fast paths while providing XmlTypeInfo<T>
        var metaCtx = SgRootMetadataOnlyContext.Default;
        Assert.NotNull(metaCtx.GetTypeInfo(typeof(int)));
        Assert.NotNull(metaCtx.GetTypeInfo(typeof(List<SgRootItem>)));
        Assert.NotNull(metaCtx.GetTypeInfo(typeof(SgRootItem)));
        Assert.False(metaCtx.TrySerialize(typeof(int), 42, out _));
        Assert.False(metaCtx.TrySerialize(typeof(List<SgRootItem>), items, out _));
        Assert.False(metaCtx.TrySerialize(typeof(SgRootItem), items[0], out _));
        Assert.False(metaCtx.TryDeserialize(typeof(SgRootItem), "<SgRootItem><Id>1</Id><Name>alpha</Name></SgRootItem>"u8, out _));
        Assert.Equal("<Int32>42</Int32>", XmlSerializer.Serialize(42, metaCtx));
    }

    // ------------------------------------------------------------------------
    // Roslyn Generator Snapshot & Diagnostics Tests
    // ------------------------------------------------------------------------

    [Fact]
    public void GeneratorSnapshots_VerifyFastEmission_InternalVisibility_And_Diagnostics()
    {
        // 1. Internal context with internal models, mapped fields, naming policies, ignore conditions, unmapped handling, and roots
        const string validSrc = """
            using System;
            using System.Collections.Generic;
            using CoreXml;
            using CoreXml.Serialization;
            namespace InternalSnap;
            internal enum Kind { A, B }
            [XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
            internal class Payload
            {
                public string FirstName { get; set; } = "";
                [XmlElement("mapped_count")]
                public int MappedCount;
                [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
                public Kind KindProp { get; set; }
            }
            [XmlSourceGenerationOptions(PropertyNamingPolicy = XmlKnownNamingPolicy.SnakeCaseLower)]
            [XmlSerializable(typeof(Payload))]
            [XmlSerializable(typeof(int[]))]
            [XmlSerializable(typeof(List<Payload>))]
            internal partial class InternalCtx : XmlSerializerContext;
            """;

        var comp = CSharpCompilation.Create(
            "InternalSnapAsm",
            [CSharpSyntaxTree.ParseText(validSrc)],
            s_refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()])
            .RunGeneratorsAndUpdateCompilation(comp, out var outComp, out _);
        var run = driver.GetRunResult();
        Assert.Empty(run.Diagnostics);
        string generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();

        Assert.Contains("internal static global::InternalSnap.InternalCtx Default", generated, StringComparison.Ordinal);
        Assert.Contains("internal global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::InternalSnap.Payload>", generated, StringComparison.Ordinal);
        Assert.Contains("\"first_name\"u8", generated, StringComparison.Ordinal);
        Assert.Contains("\"mapped_count\"u8", generated, StringComparison.Ordinal);
        Assert.Contains("typeof(int[])", generated, StringComparison.Ordinal);
        Assert.Contains("typeof(global::System.Collections.Generic.List<global::InternalSnap.Payload>)", generated, StringComparison.Ordinal);

        using var pe = new MemoryStream();
        var emit = outComp.Emit(pe);
        Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));

        // 2. Public context referencing an internal model must still fail with CXMLG002
        const string badPublicCtxSrc = """
            using CoreXml.Serialization;
            internal class SecretModel { public int X { get; set; } }
            [XmlSerializable(typeof(SecretModel))]
            public partial class PublicCtx : XmlSerializerContext;
            """;
        var badPubRun = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()])
            .RunGenerators(CSharpCompilation.Create("BadPub", [CSharpSyntaxTree.ParseText(badPublicCtxSrc)], s_refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))).GetRunResult();
        Assert.Contains(badPubRun.Diagnostics, d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal));

        // 3. Multi-dimensional array and opaque struct array still emit CXMLG001
        const string badArraySrc = """
            using CoreXml.Serialization;
            public struct OpaqueVal { public int X; }
            [XmlSerializable(typeof(OpaqueVal[]))]
            public partial class BadArrCtx : XmlSerializerContext;
            """;
        var badArrRun = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()])
            .RunGenerators(CSharpCompilation.Create("BadArr", [CSharpSyntaxTree.ParseText(badArraySrc)], s_refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))).GetRunResult();
        Assert.Contains(badArrRun.Diagnostics, d => string.Equals(d.Id, "CXMLG001", StringComparison.Ordinal));
    }

    [Fact]
    public void TypeLevelWhenReading_WithInitOnlyOrParameterizedCtor_EmitsCxmlg002WithoutCrashing()
    {
        // 1. Type-level WhenReading on init-only property must emit CXMLG002 (no KeyNotFoundException / CS8785 crash)
        const string initSrc = """
            using CoreXml.Serialization;
            [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
            public class InitModel
            {
                public int Id { get; init; }
            }
            [XmlSerializable(typeof(InitModel))]
            public partial class InitCtx : XmlSerializerContext;
            """;
        var initRun = RunGenerator(initSrc, "InitWhenReadingAsm", out _);
        Assert.Null(Assert.Single(initRun.Results).Exception);
        Assert.Contains(initRun.Diagnostics, d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal));
        Assert.Empty(Assert.Single(initRun.Results).GeneratedSources);

        // 2. Type-level WhenReading on positional record must emit CXMLG002
        const string recordSrc = """
            using CoreXml.Serialization;
            [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
            public record class PosRec(int Id);
            [XmlSerializable(typeof(PosRec))]
            public partial class PosRecCtx : XmlSerializerContext;
            """;
        var recRun = RunGenerator(recordSrc, "PosRecWhenReadingAsm", out _);
        Assert.Null(Assert.Single(recRun.Results).Exception);
        Assert.Contains(recRun.Diagnostics, d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal));
        Assert.Empty(Assert.Single(recRun.Results).GeneratedSources);

        // 3. Init-only member explicitly overriding type-level WhenReading with Never still compiles cleanly
        const string overrideSrc = """
            using CoreXml.Serialization;
            [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
            public class InitOverrideModel
            {
                [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
                public int Id { get; init; }
                public string? Note { get; set; }
            }
            [XmlSerializable(typeof(InitOverrideModel))]
            public partial class InitOverrideCtx : XmlSerializerContext;
            """;
        var overrideRun = RunGenerator(overrideSrc, "InitOverrideAsm", out var overrideComp);
        Assert.Empty(overrideRun.Diagnostics);
        using var pe = new MemoryStream();
        var emit = overrideComp.Emit(pe);
        Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
    }

    [Fact]
    public void FileLocalContextsAndModels_EmitCleanDiagnosticsInsteadOfUncompilableSource()
    {
        // 1. file-local context emits CXMLG001
        const string fileCtxSrc = """
            using CoreXml.Serialization;
            public class GoodModel { public int X { get; set; } }
            [XmlSerializable(typeof(GoodModel))]
            file partial class FileCtx : XmlSerializerContext;
            """;
        var fileCtxRun = RunGenerator(fileCtxSrc, "FileCtxAsm", out _);
        Assert.Contains(fileCtxRun.Diagnostics, d => string.Equals(d.Id, "CXMLG001", StringComparison.Ordinal));
        Assert.Empty(Assert.Single(fileCtxRun.Results).GeneratedSources);

        // 2. internal context referencing file-local model emits CXMLG002
        const string fileModelSrc = """
            using CoreXml.Serialization;
            file class FileModel { public int X { get; set; } }
            [XmlSerializable(typeof(FileModel))]
            internal partial class Ctx : XmlSerializerContext;
            """;
        var fileModelRun = RunGenerator(fileModelSrc, "FileModelAsm", out _);
        Assert.Contains(fileModelRun.Diagnostics, d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal));
        Assert.Empty(Assert.Single(fileModelRun.Results).GeneratedSources);

        // 3. internal context referencing file-local enum emits CXMLG002
        const string fileEnumSrc = """
            using CoreXml.Serialization;
            file enum FileEnum { A, B }
            [XmlSerializable(typeof(FileEnum))]
            internal partial class Ctx : XmlSerializerContext;
            """;
        var fileEnumRun = RunGenerator(fileEnumSrc, "FileEnumAsm", out _);
        Assert.Contains(fileEnumRun.Diagnostics, d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal));
        Assert.Empty(Assert.Single(fileEnumRun.Results).GeneratedSources);

        // 4. internal context referencing public nested class inside file-local outer emits CXMLG002
        const string fileNestedSrc = """
            using CoreXml.Serialization;
            file class FileOuter { public class Inner { public int X { get; set; } } }
            [XmlSerializable(typeof(FileOuter.Inner))]
            internal partial class Ctx : XmlSerializerContext;
            """;
        var fileNestedRun = RunGenerator(fileNestedSrc, "FileNestedAsm", out _);
        Assert.Contains(fileNestedRun.Diagnostics, d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal));
        Assert.Empty(Assert.Single(fileNestedRun.Results).GeneratedSources);

        // 5. internal context referencing array of file-local model emits CXMLG001
        const string fileArrSrc = """
            using CoreXml.Serialization;
            file class FileItem { public int X { get; set; } }
            [XmlSerializable(typeof(FileItem[]))]
            internal partial class Ctx : XmlSerializerContext;
            """;
        var fileArrRun = RunGenerator(fileArrSrc, "FileArrAsm", out _);
        Assert.Contains(fileArrRun.Diagnostics, d => string.Equals(d.Id, "CXMLG001", StringComparison.Ordinal));
        Assert.Empty(Assert.Single(fileArrRun.Results).GeneratedSources);
    }

    [Fact]
    public void MetadataModeRootCollections_DoNotEmitFastPathsForTransitiveItemModels()
    {
        // Pure GenerationMode.Metadata context with root scalar + root collection of model
        const string metaOnlySrc = """
            using System.Collections.Generic;
            using CoreXml.Serialization;
            public class MetaItem { public int Id { get; set; } public string Name { get; set; } = ""; }
            [XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
            [XmlSerializable(typeof(int))]
            [XmlSerializable(typeof(List<MetaItem>))]
            public partial class MetaRootCtx : XmlSerializerContext;
            """;
        var metaRun = RunGenerator(metaOnlySrc, "MetaRootAsm", out var metaComp);
        Assert.Empty(metaRun.Diagnostics);
        string metaGenerated = Assert.Single(Assert.Single(metaRun.Results).GeneratedSources).SourceText.ToString();
        Assert.DoesNotContain("SupportsFastDeserialize", metaGenerated, StringComparison.Ordinal);
        Assert.DoesNotContain("TrySerialize(", metaGenerated, StringComparison.Ordinal);
        Assert.DoesNotContain("TryDeserialize(", metaGenerated, StringComparison.Ordinal);
        Assert.DoesNotContain("TrySerializeAsync(", metaGenerated, StringComparison.Ordinal);
        Assert.DoesNotContain("Pending", metaGenerated, StringComparison.Ordinal);
        using (var pe = new MemoryStream())
        {
            var emit = metaComp.Emit(pe);
            Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
        }

        // Mixed mode: Metadata root collection + Default standalone model keeps fast path ONLY for Default model
        const string mixedSrc = """
            using System.Collections.Generic;
            using CoreXml.Serialization;
            public class MetaOnlyItem { public int Id { get; set; } }
            public class FastModel { public int Count { get; set; } }
            [XmlSerializable(typeof(List<MetaOnlyItem>), GenerationMode = XmlSourceGenerationMode.Metadata)]
            [XmlSerializable(typeof(FastModel), GenerationMode = XmlSourceGenerationMode.Default)]
            public partial class MixedRootCtx : XmlSerializerContext;
            """;
        var mixedRun = RunGenerator(mixedSrc, "MixedRootAsm", out var mixedComp);
        Assert.Empty(mixedRun.Diagnostics);
        string mixedGenerated = Assert.Single(Assert.Single(mixedRun.Results).GeneratedSources).SourceText.ToString();
        Assert.Contains("Pendingglobal_003A_003AFastModel", mixedGenerated, StringComparison.Ordinal);
        Assert.DoesNotContain("Pendingglobal_003A_003AMetaOnlyItem", mixedGenerated, StringComparison.Ordinal);
        Assert.DoesNotContain("Writeglobal_003A_003AMetaOnlyItem", mixedGenerated, StringComparison.Ordinal);
        Assert.DoesNotContain("Readglobal_003A_003AMetaOnlyItem", mixedGenerated, StringComparison.Ordinal);
        using (var pe = new MemoryStream())
        {
            var emit = mixedComp.Emit(pe);
            Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
        }
    }

    [Theory]
    [InlineData("typeof(int[])", "MyInts", false)]
    [InlineData("typeof(int[])", "MyInts", true)]
    [InlineData("typeof(System.Collections.Generic.List<int>)", "MyList", false)]
    [InlineData("typeof(System.Collections.Generic.List<int>)", "MyList", true)]
    public void DuplicateRootRegistration_ConflictingExplicitAndImplicitNames_ReportsCxmlg003RegardlessOfOrder(
        string typeOfExpr, string explicitName, bool explicitFirst)
    {
        string firstAttr = explicitFirst
            ? $"[XmlSerializable({typeOfExpr}, TypeInfoPropertyName = \"{explicitName}\")]"
            : $"[XmlSerializable({typeOfExpr})]";
        string secondAttr = explicitFirst
            ? $"[XmlSerializable({typeOfExpr})]"
            : $"[XmlSerializable({typeOfExpr}, TypeInfoPropertyName = \"{explicitName}\")]";
        string src = $$"""
            using CoreXml.Serialization;
            {{firstAttr}}
            {{secondAttr}}
            public partial class DupRootCtx : XmlSerializerContext;
            """;
        var run = RunGenerator(src, "DupRootConflictAsm", out _);
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, "CXMLG003", StringComparison.Ordinal));
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DuplicateRootRegistration_MatchingImplicitAndExplicitName_SucceedsInBothOrders(bool explicitFirst)
    {
        string firstAttr = explicitFirst
            ? "[XmlSerializable(typeof(int[]), TypeInfoPropertyName = \"Int32Array\")]"
            : "[XmlSerializable(typeof(int[]))]";
        string secondAttr = explicitFirst
            ? "[XmlSerializable(typeof(int[]))]"
            : "[XmlSerializable(typeof(int[]), TypeInfoPropertyName = \"Int32Array\")]";
        string src = $$"""
            using CoreXml.Serialization;
            {{firstAttr}}
            {{secondAttr}}
            public partial class MatchRootCtx : XmlSerializerContext;
            """;
        var run = RunGenerator(src, "DupRootMatchAsm", out var comp);
        Assert.Empty(run.Diagnostics);
        using var pe = new MemoryStream();
        var emit = comp.Emit(pe);
        Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
    }

    [Fact]
    public void MemberLevelWhenWritingNull_OnNonNullableValueTypeMappedField_EmitsCxmlg002_WhileTypeLevelSucceeds()
    {
        // Member-level WhenWritingNull on non-nullable int mapped field must emit CXMLG002
        const string badFieldSrc = """
            using CoreXml.Serialization;
            public class BadFieldModel
            {
                [XmlElement("v")]
                [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
                public int ValueField;
            }
            [XmlSerializable(typeof(BadFieldModel))]
            public partial class BadFieldCtx : XmlSerializerContext;
            """;
        var badRun = RunGenerator(badFieldSrc, "BadFieldWhenWritingNullAsm", out _);
        Assert.Contains(badRun.Diagnostics, d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal));
        Assert.Empty(Assert.Single(badRun.Results).GeneratedSources);

        // Type-level WhenWritingNull on class with non-nullable int mapped field falls back to Never and compiles cleanly
        const string okTypeLevelSrc = """
            using CoreXml.Serialization;
            [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
            public class OkTypeLevelFieldModel
            {
                [XmlElement("v")]
                public int ValueField;
                [XmlElement("s")]
                public string? TextField;
            }
            [XmlSerializable(typeof(OkTypeLevelFieldModel))]
            public partial class OkTypeLevelFieldCtx : XmlSerializerContext;
            """;
        var okRun = RunGenerator(okTypeLevelSrc, "OkTypeLevelFieldAsm", out var okComp);
        Assert.Empty(okRun.Diagnostics);
        using var pe = new MemoryStream();
        var emit = okComp.Emit(pe);
        Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
    }

    private static GeneratorDriverRunResult RunGenerator(string source, string assemblyName, out Compilation updatedCompilation)
    {
        var comp = CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source)],
            s_refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()])
            .RunGeneratorsAndUpdateCompilation(comp, out updatedCompilation, out _);
        return driver.GetRunResult();
    }
}
