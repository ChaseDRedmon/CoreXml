using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// --- Models for Issue #1205 expanded source-generator fast-path eligibility ---

public enum SgOrderStatus
{
    [XmlEnum("pending")]
    Pending = 0,
    [XmlEnum("in-progress")]
    InProgress = 1,
    ActiveAlias = 1,
    [System.Xml.Serialization.XmlEnum("shipped")]
    Shipped = 2,
}

public enum SgULongCode : ulong
{
    Zero = 0,
    One = 1,
    BigSafe = 1000,
}

[Flags]
public enum SgFlagsMask
{
    None = 0,
    Read = 1,
    Write = 2,
}

public enum SgUnsafeCharEnum
{
    [XmlEnum("a&b")]
    Amp = 0,
}

public record class SgMutableOrderRecord
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    public string Title { get; set; } = string.Empty;
    public SgOrderStatus Status { get; set; }
    public SgOrderStatus? PreviousStatus { get; set; }
    public List<SgOrderStatus> History { get; set; } = [];
    public SgOrderStatus[] Tags { get; set; } = [];
}

public record class SgPositionalItemRecord(int Id, string Name, SgOrderStatus Status = SgOrderStatus.InProgress);

public class SgOuterContainer
{
    public class NestedOrder
    {
        public int Code { get; set; }
        public Middle.LeafNote? Note { get; set; }
    }

    public class Middle
    {
        public class LeafNote
        {
            [XmlText]
            public SgOrderStatus Level { get; set; }
        }
    }
}

public class SgGenericOuter<T>
{
    public class NestedItem
    {
        public T Value { get; set; } = default!;
    }
}

public class SgApiResponse<T>
{
    public int Code { get; set; }
    public T? Data { get; set; }
}

[XmlRoot("PagedResult")]
public class SgPagedResult<T>
{
    public int Total { get; set; }
    public List<T> Items { get; set; } = [];
}

public class SgAuditBase
{
    public string CreatedBy { get; set; } = "system";
    [XmlAttribute("ver")]
    public int Version { get; set; }
}

public class SgEntityBase : SgAuditBase
{
    public int Id { get; set; }
}

public class SgConcreteInvoice : SgEntityBase
{
    public decimal Amount { get; set; }
    public SgOrderStatus Status { get; set; }
}

public class SgSubInvoice : SgConcreteInvoice
{
    public string Extra { get; set; } = "sub";
}

public class SgShadowingDerived : SgAuditBase
{
    public new string CreatedBy = "shadow-field-untouched";
    public int Sequence { get; set; }
}

public class SgGenericBase<T>
{
    public T Key { get; set; } = default!;
}

public class SgDerivedFromGeneric : SgGenericBase<string>
{
    public int Rank { get; set; }
}

public class SgRequiredAndInitModel
{
    [XmlAttribute("code")]
    public required string Code { get; init; }

    public required int Count { get; init; }

    public string Region { get; init; } = "us-east";

    public SgOrderStatus Status { get; init; } = SgOrderStatus.Shipped;
}

public class SgXmlRequiredModel
{
    [XmlAttribute("key")]
    [XmlRequired]
    public string Key { get; set; } = string.Empty;

    [XmlRequired]
    public string Body { get; set; } = string.Empty;
}

public class SgULongEnumHolder
{
    public SgULongCode Code { get; set; }
}

public class SgFlagsHolder
{
    public SgFlagsMask Mask { get; set; }
}

public class SgUnsafeEnumHolder
{
    public SgUnsafeCharEnum Value { get; set; }
}

[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
public class SgStrictUnmappedModel
{
    public int Value { get; set; }
}

public class SgCallbackModel : IXmlOnSerializing
{
    public int Value { get; set; }
    public int CallbackCount;
    public void OnSerializing() => CallbackCount++;
}

// --- Round-1 Review P1/P2 Regression Models ---

public class SgRequiredNullableIntText
{
    [XmlText]
    [XmlRequired]
    public int? Value { get; set; }
}

public class SgRequiredNullableIntTextHost
{
    public SgRequiredNullableIntText? Child { get; set; }
}

public class SgCSharpRequiredNullableEnumText
{
    [XmlText]
    public required SgOrderStatus? Level { get; init; }
}

public class SgMethodStaticNestedHide : SgAuditBase
{
    public new string CreatedBy() => "method-shadow";
    public new static int Version = 999;
    public int Sequence { get; set; }
}

public class SgNestedTypeHide : SgAuditBase
{
    public new class CreatedBy { }
    public int Sequence { get; set; }
}

public enum SgSByteBoundary : sbyte
{
    Min = sbyte.MinValue,
    Zero = 0,
    Max = sbyte.MaxValue,
}

public enum SgLongBoundary : long
{
    Min = long.MinValue,
    [Obsolete("Legacy member")]
    LegacyZero = 0,
    Max = long.MaxValue,
}

public enum SgUIntBoundary : uint
{
    Zero = 0,
    Max = uint.MaxValue,
}

public enum SgULongMaxSafe : ulong
{
    Zero = 0,
    MaxSafe = long.MaxValue,
}

public enum SgNonZeroDefaultEnum
{
    One = 1,
    Two = 2,
}

public class SgNestedEnumOwner
{
    public enum InnerState
    {
        Alpha = 0,
        Beta = 1,
    }
}

public class SgEnumBoundaryHolder
{
    public SgSByteBoundary SB { get; set; }
    public SgLongBoundary LB { get; set; }
    public SgUIntBoundary UI { get; set; }
    public SgULongMaxSafe UL { get; set; }
    [XmlAttribute("inner")]
    public SgNestedEnumOwner.InnerState Inner { get; set; }
}

public class SgNonZeroEnumHolder
{
    public SgNonZeroDefaultEnum Value { get; set; }
}

public class SgRequiredMutableAndSetsReqBase
{
    public string BaseInit { get; init; } = "base-seed";
}

public class SgRequiredMutableDerived : SgRequiredMutableAndSetsReqBase
{
    public new string BaseInit = "shadow-field";
    public required string MutableReq { get; set; }
    public int Optional { get; init; } = 77;
}

public class SgSetsRequiredCtorModel
{
    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    public SgSetsRequiredCtorModel()
    {
        Name = "ctor-seeded";
    }

    public required string Name { get; set; }
    public int Count { get; init; } = 12;
}

[XmlSerializable(typeof(SgMutableOrderRecord))]
[XmlSerializable(typeof(SgPositionalItemRecord))]
[XmlSerializable(typeof(SgOuterContainer.NestedOrder))]
[XmlSerializable(typeof(SgGenericOuter<int>.NestedItem), TypeInfoPropertyName = "GenericOuterIntNested")]
[XmlSerializable(typeof(SgApiResponse<SgMutableOrderRecord>), TypeInfoPropertyName = "OrderApiResponse")]
[XmlSerializable(typeof(SgApiResponse<int>), TypeInfoPropertyName = "IntApiResponse")]
[XmlSerializable(typeof(SgPagedResult<SgOuterContainer.NestedOrder>), TypeInfoPropertyName = "PagedNestedOrders")]
[XmlSerializable(typeof(SgConcreteInvoice))]
[XmlSerializable(typeof(SgShadowingDerived))]
[XmlSerializable(typeof(SgDerivedFromGeneric))]
[XmlSerializable(typeof(SgRequiredAndInitModel))]
[XmlSerializable(typeof(SgXmlRequiredModel))]
[XmlSerializable(typeof(SgULongEnumHolder))]
[XmlSerializable(typeof(SgFlagsHolder))]
[XmlSerializable(typeof(SgUnsafeEnumHolder))]
[XmlSerializable(typeof(SgStrictUnmappedModel))]
[XmlSerializable(typeof(SgCallbackModel))]
[XmlSerializable(typeof(SgRequiredNullableIntText))]
[XmlSerializable(typeof(SgRequiredNullableIntTextHost))]
[XmlSerializable(typeof(SgMethodStaticNestedHide))]
[XmlSerializable(typeof(SgNestedTypeHide))]
[XmlSerializable(typeof(SgEnumBoundaryHolder))]
[XmlSerializable(typeof(SgNonZeroEnumHolder))]
public partial class SgFastPathEligibilityContext : XmlSerializerContext;

[XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]
[XmlSerializable(typeof(SgRequiredAndInitModel))]
[XmlSerializable(typeof(SgApiResponse<SgRequiredAndInitModel>), TypeInfoPropertyName = "RequiredInitResponse")]
[XmlSerializable(typeof(SgCSharpRequiredNullableEnumText))]
[XmlSerializable(typeof(SgRequiredMutableDerived))]
[XmlSerializable(typeof(SgSetsRequiredCtorModel))]
public partial class SgPreserveInitFastContext : XmlSerializerContext;

public sealed class SourceGenFastPathEligibilityTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> s_refs = CoreXml.TestSupport.RoslynTestReferences.Full;

    private static (string Xml, T RoundTripped) VerifyFullFastPathRoundTrip<T>(
        XmlSerializerContext context,
        T instance,
        bool expectCoreReaderFastPath = true,
        XmlSerializerOptions? reflectionOptions = null)
    {
        // 1. Reflection baseline
        string expectedXml = reflectionOptions is null
            ? XmlSerializer.Serialize(instance)
            : XmlSerializer.Serialize(instance, reflectionOptions);

        // 2. Direct FastWrite: byte[], IBufferWriter<byte>, Stream, ToString
        context.TrySerialize(typeof(T), instance, out byte[]? fastBytes).ShouldBeTrue();
        fastBytes.ShouldNotBeNull();
        Encoding.UTF8.GetString(fastBytes).ShouldBe(expectedXml);

        var abw = new ArrayBufferWriter<byte>();
        context.TrySerialize(typeof(T), instance, abw).ShouldBeTrue();
        Encoding.UTF8.GetString(abw.WrittenSpan).ShouldBe(expectedXml);

        using (var ms = new MemoryStream())
        {
            context.TrySerialize(typeof(T), instance, ms).ShouldBeTrue();
            Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expectedXml);
        }

        context.TrySerializeToString(typeof(T), instance, out string? fastStr).ShouldBeTrue();
        fastStr.ShouldBe(expectedXml);

        // 3. Direct CoreXmlWriter fast path
        using (var cwStream = new MemoryStream())
        {
            using (var cw = context.Options.CreateCandidateWriter(cwStream))
            {
                context.TrySerialize(typeof(T), instance, cw).ShouldBeTrue();
            }
            Encoding.UTF8.GetString(cwStream.ToArray()).ShouldBe(expectedXml);
        }

        // 4. Direct FastRead: ReadOnlySpan<byte>
        context.TryDeserialize(typeof(T), fastBytes, out object? fastObj).ShouldBeTrue();
        T roundTripped = fastObj.ShouldBeOfType<T>();
        XmlSerializer.Serialize(roundTripped, context).ShouldBe(expectedXml);

        // 5. Direct CoreXmlReader fast path
        using (var crStream = new MemoryStream(fastBytes))
        using (var cr = context.Options.CreateCandidateReader(crStream))
        {
            cr.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            bool coreReadHit = context.TryDeserialize(typeof(T), cr, out object? coreObj);
            coreReadHit.ShouldBe(expectCoreReaderFastPath);
            if (expectCoreReaderFastPath)
            {
                T coreCopy = coreObj.ShouldBeOfType<T>();
                XmlSerializer.Serialize(coreCopy, context).ShouldBe(expectedXml);
            }
        }

        return (expectedXml, roundTripped);
    }

    [Test]
    public async Task RecordClass_MutableAndPositional_HitFastPathsAndPipeStreaming()
    {
        var ctx = SgFastPathEligibilityContext.Default;
        var mutable = new SgMutableOrderRecord
        {
            Id = 42,
            Title = "Order <A&B>",
            Status = SgOrderStatus.ActiveAlias, // alias of InProgress (1): must emit "in-progress"
            PreviousStatus = SgOrderStatus.Shipped,
            History = [SgOrderStatus.Pending, SgOrderStatus.InProgress, SgOrderStatus.Shipped],
            Tags = [SgOrderStatus.Shipped, SgOrderStatus.Pending],
        };

        var (xml, copy) = VerifyFullFastPathRoundTrip(ctx, mutable);
        xml.ShouldContain("<Status>in-progress</Status>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<PreviousStatus>shipped</PreviousStatus>",Shouldly.Case.Sensitive);
        copy.Id.ShouldBe(42);
        copy.Title.ShouldBe("Order <A&B>");
        copy.Status.ShouldBe(SgOrderStatus.InProgress);
        copy.PreviousStatus.ShouldBe(SgOrderStatus.Shipped);
        copy.History.ShouldBe(mutable.History);
        copy.Tags.ShouldBe(mutable.Tags);

        // Alias wire name reads back into the shared enum value
        byte[] aliasXml = Encoding.UTF8.GetBytes("<SgMutableOrderRecord id=\"7\"><Title>T</Title><Status>ActiveAlias</Status><PreviousStatus xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><History /><Tags /></SgMutableOrderRecord>");
        ctx.TryDeserialize(typeof(SgMutableOrderRecord), aliasXml, out object? aliasObj).ShouldBeTrue();
        var aliasCopy = aliasObj.ShouldBeOfType<SgMutableOrderRecord>();
        aliasCopy.Status.ShouldBe(SgOrderStatus.InProgress);
        aliasCopy.PreviousStatus.ShouldBeNull();

        // PipeWriter streaming fast path for collection-bearing record
        var pipe = new Pipe();
        await XmlSerializer.SerializeAsync(pipe.Writer, mutable, ctx);
        await pipe.Writer.CompleteAsync();
        var readRes = await pipe.Reader.ReadAsync();
        Encoding.UTF8.GetString(readRes.Buffer).ShouldBe(xml);
        await pipe.Reader.CompleteAsync();

        // Positional record class (uses ScalarCtorOrInitializer on both FastRead and CoreReader)
        var positional = new SgPositionalItemRecord(99, "Widget", SgOrderStatus.Shipped);
        var (posXml, posCopy) = VerifyFullFastPathRoundTrip(ctx, positional, expectCoreReaderFastPath: true);
        posCopy.ShouldBe(positional);

        // Positional record default parameter preserved when omitted on wire
        byte[] omittedDefaultXml = Encoding.UTF8.GetBytes("<SgPositionalItemRecord><Id>12</Id><Name>Minimal</Name></SgPositionalItemRecord>");
        ctx.TryDeserialize(typeof(SgPositionalItemRecord), omittedDefaultXml, out object? defObj).ShouldBeTrue();
        defObj.ShouldBeOfType<SgPositionalItemRecord>().ShouldBe(new SgPositionalItemRecord(12, "Minimal", SgOrderStatus.InProgress));
    }

    [Test]
    public void NestedClasses_And_ClosedGenerics_HitFastPathsWithExactWireParity()
    {
        var ctx = SgFastPathEligibilityContext.Default;

        var nested = new SgOuterContainer.NestedOrder
        {
            Code = 501,
            Note = new SgOuterContainer.Middle.LeafNote { Level = SgOrderStatus.Shipped },
        };
        var (_, nestedCopy) = VerifyFullFastPathRoundTrip(ctx, nested);
        nestedCopy.Code.ShouldBe(501);
        nestedCopy.Note!.Level.ShouldBe(SgOrderStatus.Shipped);

        var genericOuterNested = new SgGenericOuter<int>.NestedItem { Value = 777 };
        var (genNestedXml, genNestedCopy) = VerifyFullFastPathRoundTrip(ctx, genericOuterNested);
        genNestedXml.ShouldBe("<NestedItem><Value>777</Value></NestedItem>");
        genNestedCopy.Value.ShouldBe(777);

        // Closed generic without [XmlRoot] uses Reflection-matching encoded root name <SgApiResponse_x0060_1>
        var intResp = new SgApiResponse<int> { Code = 200, Data = 1234 };
        var (intRespXml, intRespCopy) = VerifyFullFastPathRoundTrip(ctx, intResp);
        intRespXml.ShouldStartWith("<SgApiResponse_x0060_1>",Shouldly.Case.Sensitive);
        intRespCopy.Code.ShouldBe(200);
        intRespCopy.Data.ShouldBe(1234);

        var orderResp = new SgApiResponse<SgMutableOrderRecord>
        {
            Code = 201,
            Data = new SgMutableOrderRecord { Id = 3, Title = "Wrapped", Status = SgOrderStatus.Pending },
        };
        var (_, orderRespCopy) = VerifyFullFastPathRoundTrip(ctx, orderResp);
        orderRespCopy.Code.ShouldBe(201);
        orderRespCopy.Data!.Title.ShouldBe("Wrapped");

        // Closed generic with [XmlRoot("PagedResult")] and List<NestedOrder>
        var paged = new SgPagedResult<SgOuterContainer.NestedOrder>
        {
            Total = 2,
            Items =
            [
                new SgOuterContainer.NestedOrder { Code = 1, Note = new SgOuterContainer.Middle.LeafNote { Level = SgOrderStatus.Pending } },
                new SgOuterContainer.NestedOrder { Code = 2, Note = new SgOuterContainer.Middle.LeafNote { Level = SgOrderStatus.InProgress } },
            ],
        };
        var (pagedXml, pagedCopy) = VerifyFullFastPathRoundTrip(ctx, paged);
        pagedXml.ShouldStartWith("<PagedResult>",Shouldly.Case.Sensitive);
        pagedCopy.Total.ShouldBe(2);
        pagedCopy.Items.Count.ShouldBe(2);
        pagedCopy.Items[1].Note!.Level.ShouldBe(SgOrderStatus.InProgress);
    }

    [Test]
    public async Task InheritedClasses_GenericBase_And_ShadowedMembers_HitFastPathsSafely()
    {
        var ctx = SgFastPathEligibilityContext.Default;

        var invoice = new SgConcreteInvoice
        {
            CreatedBy = "alice",
            Version = 4,
            Id = 88,
            Amount = 199.95m,
            Status = SgOrderStatus.Shipped,
        };
        var (invXml, invCopy) = VerifyFullFastPathRoundTrip(ctx, invoice);
        invCopy.CreatedBy.ShouldBe("alice");
        invCopy.Version.ShouldBe(4);
        invCopy.Id.ShouldBe(88);
        invCopy.Amount.ShouldBe(199.95m);
        invCopy.Status.ShouldBe(SgOrderStatus.Shipped);

        // Runtime subtype of concrete inherited class must NOT truncate on fast path
        var sub = new SgSubInvoice { CreatedBy = "bob", Version = 1, Id = 9, Amount = 1m };
        ctx.TrySerialize(typeof(SgConcreteInvoice), sub, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize<SgConcreteInvoice>(sub, ctx));

        // Shadowed base property via `new` field must access base property without touching shadow field
        var shadowed = new SgShadowingDerived { Version = 2, Sequence = 15 };
        ((SgAuditBase)shadowed).CreatedBy = "base-owner";
        var (shadowXml, shadowCopy) = VerifyFullFastPathRoundTrip(ctx, shadowed);
        shadowXml.ShouldContain("<CreatedBy>base-owner</CreatedBy>",Shouldly.Case.Sensitive);
        ((SgAuditBase)shadowCopy).CreatedBy.ShouldBe("base-owner");
        shadowCopy.CreatedBy.ShouldBe("shadow-field-untouched");
        shadowCopy.Sequence.ShouldBe(15);

        // PipeWriter path on shadowed inherited class
        var pipe = new Pipe();
        await XmlSerializer.SerializeAsync(pipe.Writer, shadowed, ctx);
        await pipe.Writer.CompleteAsync();
        var pipeRes = await pipe.Reader.ReadAsync();
        Encoding.UTF8.GetString(pipeRes.Buffer).ShouldBe(shadowXml);
        await pipe.Reader.CompleteAsync();

        // Derived from closed generic base class
        var derivedGeneric = new SgDerivedFromGeneric { Key = "k-42", Rank = 7 };
        var (_, derivedGenericCopy) = VerifyFullFastPathRoundTrip(ctx, derivedGeneric);
        derivedGenericCopy.Key.ShouldBe("k-42");
        derivedGenericCopy.Rank.ShouldBe(7);
    }

    [Test]
    public void Required_And_InitOnly_Properties_HitFastPaths_InBothLegacyAndPreserveModes()
    {
        var model = new SgRequiredAndInitModel
        {
            Code = "C-100",
            Count = 5,
            Region = "eu-west",
            Status = SgOrderStatus.InProgress,
        };

        // 1. Legacy mode (PreserveInitOnlyPropertyDefaults = false; both FastRead and CoreReader hit!)
        var preserveReflOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };
        var legacyCtx = SgFastPathEligibilityContext.Default;
        var (legacyXml, legacyCopy) = VerifyFullFastPathRoundTrip(legacyCtx, model, expectCoreReaderFastPath: true, reflectionOptions: preserveReflOpts);
        legacyCopy.Code.ShouldBe("C-100");
        legacyCopy.Count.ShouldBe(5);
        legacyCopy.Region.ShouldBe("eu-west");
        legacyCopy.Status.ShouldBe(SgOrderStatus.InProgress);

        // Omitting non-required init-only properties in legacy mode overwrites seeds with default(T)
        byte[] partialXml = Encoding.UTF8.GetBytes("<SgRequiredAndInitModel code=\"C-2\"><Count>9</Count></SgRequiredAndInitModel>");
        legacyCtx.TryDeserialize(typeof(SgRequiredAndInitModel), partialXml, out object? legacyPartialObj).ShouldBeTrue();
        var legacyPartial = legacyPartialObj.ShouldBeOfType<SgRequiredAndInitModel>();
        legacyPartial.Code.ShouldBe("C-2");
        legacyPartial.Count.ShouldBe(9);
        legacyPartial.Region.ShouldBeNull();
        legacyPartial.Status.ShouldBe(SgOrderStatus.Pending);

        // Missing C# required member fails fast path and throws XmlProcessingException end-to-end
        byte[] missingReqXml = Encoding.UTF8.GetBytes("<SgRequiredAndInitModel code=\"C-2\"><Region>ap</Region></SgRequiredAndInitModel>");
        legacyCtx.TryDeserialize(typeof(SgRequiredAndInitModel), missingReqXml, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<SgRequiredAndInitModel>(missingReqXml, legacyCtx));

        // 2. PreserveInitOnlyPropertyDefaults = true mode (both FastRead AND CoreReader hit!)
        var preserveCtx = SgPreserveInitFastContext.Default;
        var (_, preserveFullCopy) = VerifyFullFastPathRoundTrip(preserveCtx, model, expectCoreReaderFastPath: true, reflectionOptions: preserveReflOpts);
        XmlSerializer.Serialize(preserveFullCopy, preserveCtx).ShouldBe(legacyXml);

        // Omitted init-only properties preserve their seeded defaults ("us-east", Shipped) on both FastRead and CoreReader
        preserveCtx.TryDeserialize(typeof(SgRequiredAndInitModel), partialXml, out object? preservePartialObj).ShouldBeTrue();
        var preservePartial = preservePartialObj.ShouldBeOfType<SgRequiredAndInitModel>();
        preservePartial.Code.ShouldBe("C-2");
        preservePartial.Count.ShouldBe(9);
        preservePartial.Region.ShouldBe("us-east");
        preservePartial.Status.ShouldBe(SgOrderStatus.Shipped);

        using (var ms = new MemoryStream(partialXml))
        using (var cr = preserveCtx.Options.CreateCandidateReader(ms))
        {
            cr.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            preserveCtx.TryDeserialize(typeof(SgRequiredAndInitModel), cr, out object? corePreserveObj).ShouldBeTrue();
            var corePreserve = corePreserveObj.ShouldBeOfType<SgRequiredAndInitModel>();
            corePreserve.Region.ShouldBe("us-east");
            corePreserve.Status.ShouldBe(SgOrderStatus.Shipped);
        }

        // Closed generic wrapping required/init model under PreserveInitOnlyPropertyDefaults = true
        var wrapped = new SgApiResponse<SgRequiredAndInitModel> { Code = 200, Data = model };
        VerifyFullFastPathRoundTrip(preserveCtx, wrapped, expectCoreReaderFastPath: true, reflectionOptions: preserveReflOpts);

        // Missing C# required member under PreserveInitOnlyPropertyDefaults = true throws on both FastRead and CoreReader
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<SgRequiredAndInitModel>(missingReqXml, preserveCtx));
        using (var ms = new MemoryStream(missingReqXml))
        using (var cr = preserveCtx.Options.CreateCandidateReader(ms))
        {
            cr.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { _ = preserveCtx.TryDeserialize(typeof(SgRequiredAndInitModel), cr, out _); });
        }

        // [XmlRequired] attributes & elements
        var reqModel = new SgXmlRequiredModel { Key = "k1", Body = "hello" };
        VerifyFullFastPathRoundTrip(legacyCtx, reqModel);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(new SgXmlRequiredModel { Key = null!, Body = "b" }, legacyCtx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<SgXmlRequiredModel>("<SgXmlRequiredModel><Body>b</Body></SgXmlRequiredModel>", legacyCtx));
    }

    [Test]
    public void EnumFastPath_Errors_WhenWritingDefault_And_UnsupportedFallbacks_MatchReflection()
    {
        var ctx = SgFastPathEligibilityContext.Default;

        // WhenWritingDefault omits default enum value (0)
        var omitCtx = new SgFastPathEligibilityContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        var defaultStatusRec = new SgMutableOrderRecord { Id = 1, Title = "x", Status = SgOrderStatus.Pending };
        string expectedOmit = XmlSerializer.Serialize(defaultStatusRec, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        omitCtx.TrySerializeToString(typeof(SgMutableOrderRecord), defaultStatusRec, out string? actualOmit).ShouldBeTrue();
        actualOmit.ShouldBe(expectedOmit);
        actualOmit!.ShouldNotContain("<Status>",Shouldly.Case.Sensitive);

        // Undefined enum value throws InvalidOperationException with exact reflection message
        var badStatusRec = new SgMutableOrderRecord { Id = 1, Title = "x", Status = (SgOrderStatus)999 };
        var reflEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(badStatusRec));
        var fastEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ctx.TrySerialize(typeof(SgMutableOrderRecord), badStatusRec, out _));
        fastEx.Message.ShouldBe(reflEx.Message);

        // ulong enum > long.MaxValue throws OverflowException matching reflection
        var overflowHolder = new SgULongEnumHolder { Code = (SgULongCode)ulong.MaxValue };
        ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => XmlSerializer.Serialize(overflowHolder));
        ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => ctx.TrySerialize(typeof(SgULongEnumHolder), overflowHolder, out _));
        VerifyFullFastPathRoundTrip(ctx, new SgULongEnumHolder { Code = SgULongCode.BigSafe });

        // Unknown enum wire token fails fast path and throws InvalidOperationException + XmlProcessingException inner
        byte[] unknownEnumXml = Encoding.UTF8.GetBytes("<SgMutableOrderRecord id=\"1\"><Title>x</Title><Status>NotAValue</Status><PreviousStatus xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><History /><Tags /></SgMutableOrderRecord>");
        ctx.TryDeserialize(typeof(SgMutableOrderRecord), unknownEnumXml, out _).ShouldBeFalse();
        var readReflEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Deserialize<SgMutableOrderRecord>(unknownEnumXml));
        var readGenEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Deserialize<SgMutableOrderRecord>(unknownEnumXml, ctx));
        readGenEx.Message.ShouldBe(readReflEx.Message);
        readGenEx.InnerException.ShouldBeOfType<XmlProcessingException>();

        using (var ms = new MemoryStream(unknownEnumXml))
        using (var cr = ctx.Options.CreateCandidateReader(ms))
        {
            cr.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            var coreReadEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { _ = ctx.TryDeserialize(typeof(SgMutableOrderRecord), cr, out _); });
            coreReadEx.Message.ShouldBe(readReflEx.Message);
            coreReadEx.InnerException.ShouldBeOfType<XmlProcessingException>();
        }

        // [Flags] enums and XML-escaped [XmlEnum] wire names now engage full SourceGen fast paths (#1348)
        var flags = new SgFlagsHolder { Mask = SgFlagsMask.Read | SgFlagsMask.Write };
        var (flagsXml, flagsCopy) = VerifyFullFastPathRoundTrip(ctx, flags);
        flagsXml.ShouldBe("<SgFlagsHolder><Mask>Read Write</Mask></SgFlagsHolder>");
        flagsCopy.Mask.ShouldBe(flags.Mask);

        var unsafeEnum = new SgUnsafeEnumHolder { Value = SgUnsafeCharEnum.Amp };
        var (unsafeXml, unsafeCopy) = VerifyFullFastPathRoundTrip(ctx, unsafeEnum);
        unsafeXml.ShouldBe("<SgUnsafeEnumHolder><Value>a&amp;b</Value></SgUnsafeEnumHolder>");
        unsafeCopy.Value.ShouldBe(SgUnsafeCharEnum.Amp);

        // [XmlUnmappedMemberHandling(Disallow)] now engages full SourceGen fast paths (#1350)
        var strict = new SgStrictUnmappedModel { Value = 5 };
        var (strictXml, strictCopy) = VerifyFullFastPathRoundTrip(ctx, strict);
        strictXml.ShouldBe("<SgStrictUnmappedModel><Value>5</Value></SgStrictUnmappedModel>");
        strictCopy.Value.ShouldBe(5);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<SgStrictUnmappedModel>("<SgStrictUnmappedModel><Value>5</Value><Extra>1</Extra></SgStrictUnmappedModel>", ctx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<SgStrictUnmappedModel>("<SgStrictUnmappedModel extra=\"1\"><Value>5</Value></SgStrictUnmappedModel>", ctx));
        using (var crStream = new MemoryStream(Encoding.UTF8.GetBytes("<SgStrictUnmappedModel><Value>5</Value><Extra>1</Extra></SgStrictUnmappedModel>")))
        using (var cr = ctx.Options.CreateCandidateReader(crStream))
        {
            cr.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { _ = ctx.TryDeserialize(typeof(SgStrictUnmappedModel), cr, out _); });
        }
        using (var crStream = new MemoryStream(Encoding.UTF8.GetBytes("<SgStrictUnmappedModel extra=\"1\"><Value>5</Value></SgStrictUnmappedModel>")))
        using (var cr = ctx.Options.CreateCandidateReader(crStream))
        {
            cr.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { _ = ctx.TryDeserialize(typeof(SgStrictUnmappedModel), cr, out _); });
        }

        // Remaining unsupported constructs cleanly decline fast path and fall back with exact runtime semantics
        var cb = new SgCallbackModel { Value = 9 };
        ctx.TrySerialize(typeof(SgCallbackModel), cb, out _).ShouldBeFalse();
        _ = XmlSerializer.Serialize(cb, ctx);
        cb.CallbackCount.ShouldBe(1);
    }

    [Test]
    public void GeneratorSnapshot_EmitsZeroReflectionEnumHelpers_And_RejectsNonPublicNestedAndMutualGrowingGenerics()
    {
        const string validSrc = """
            using System.Collections.Generic;
            using CoreXml.Serialization;
            namespace Snap;
            public enum State { [XmlEnum("ok")] Ok = 0, Fail = 1 }
            public record class Envelope<T> { public T? Body { get; init; } public State State { get; init; } }
            public class Outer { public class Payload { public int Id { get; set; } } }
            [XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]
            [XmlSerializable(typeof(Envelope<Outer.Payload>))]
            public partial class SnapContext : XmlSerializerContext;
            """;

        var comp = CSharpCompilation.Create(
            "SnapGen",
            [CSharpSyntaxTree.ParseText(validSrc)],
            s_refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(comp, out var outComp, out _);
        var run = driver.GetRunResult();
        run.Diagnostics.ShouldBeEmpty();
        string generated = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();

        // NativeAOT / zero-reflection check on fast enum & generic/nested fast paths
        generated.ShouldContain("__WriteEnumUtf8_",Shouldly.Case.Sensitive);
        generated.ShouldContain("__FormatEnum_",Shouldly.Case.Sensitive);
        generated.ShouldContain("__TryParseEnum_",Shouldly.Case.Sensitive);
        generated.ShouldContain("__ParseEnum_",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("Enum.Parse",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("Scalar.FormatEnum",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("Scalar.ParseEnum",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.WriteFormattedElement",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.ParseScalar",Shouldly.Case.Sensitive);

        using var pe = new MemoryStream();
        var emit = outComp.Emit(pe);
        emit.Success.ShouldBeTrue(string.Join('\n', emit.Diagnostics));

        // Non-public outer containing type must still be rejected (CXMLG002)
        const string nonPublicNestedSrc = """
            using CoreXml.Serialization;
            internal class HiddenOuter { public class PublicInner { public int X { get; set; } } }
            [XmlSerializable(typeof(HiddenOuter.PublicInner))]
            public partial class BadNestedContext : XmlSerializerContext;
            """;
        var badNestedComp = CSharpCompilation.Create("BadNested", [CSharpSyntaxTree.ParseText(nonPublicNestedSrc)], s_refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var badNestedRun = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()])
            .RunGenerators(badNestedComp).GetRunResult();
        badNestedRun.Diagnostics.Any(d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal)).ShouldBeTrue();

        // Mutual infinitely growing generics A<T> -> B<List<T>> -> A<U> must be rejected (CXMLG002) without hanging
        const string mutualGrowingSrc = """
            using System.Collections.Generic;
            using CoreXml.Serialization;
            public class MutualA<T> { public MutualB<List<T>>? Next { get; set; } }
            public class MutualB<U> { public MutualA<U>? Back { get; set; } }
            [XmlSerializable(typeof(MutualA<int>))]
            public partial class BadMutualContext : XmlSerializerContext;
            """;
        var badMutualComp = CSharpCompilation.Create("BadMutual", [CSharpSyntaxTree.ParseText(mutualGrowingSrc)], s_refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var badMutualRun = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()])
            .RunGenerators(badMutualComp).GetRunResult();
        badMutualRun.Diagnostics.Any(d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal)).ShouldBeTrue();

        // Growing generic cycle routed through a polymorphic [XmlDerivedType(typeof(Impl<>))] base must be rejected (CXMLG002)
        const string polyGrowingSrc = """
            using System.Collections.Generic;
            using CoreXml.Serialization;
            public class Branch<T> { public Poly<List<T>>? Left { get; set; } public Poly<T[]>? Right { get; set; } }
            [XmlDerivedType(typeof(PolyImpl<>))]
            public abstract class Poly<U> { }
            public class PolyImpl<U> : Poly<U> { public Branch<U>? Back { get; set; } }
            [XmlSerializable(typeof(Branch<int>))]
            public partial class BadPolyMutualContext : XmlSerializerContext;
            """;
        var badPolyComp = CSharpCompilation.Create("BadPolyMutual", [CSharpSyntaxTree.ParseText(polyGrowingSrc)], s_refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var badPolyRun = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()])
            .RunGenerators(badPolyComp).GetRunResult();
        badPolyRun.Diagnostics.Any(d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal)).ShouldBeTrue();
        badPolyRun.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }

    [Test]
    public void RequiredNullableValueText_ThrowsOnNullAcrossFastWriteAndCoreWriter_AndRoundTripsNonNull()
    {
        var ctx = SgFastPathEligibilityContext.Default;
        var preserveCtx = SgPreserveInitFastContext.Default;
        var preserveOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };

        // 1. [XmlRequired] [XmlText] int?
        VerifyFullFastPathRoundTrip(ctx, new SgRequiredNullableIntText { Value = 42 });
        VerifyFullFastPathRoundTrip(ctx, new SgRequiredNullableIntTextHost { Child = new SgRequiredNullableIntText { Value = 7 } });

        var nullRoot = new SgRequiredNullableIntText { Value = null };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(nullRoot));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TrySerialize(typeof(SgRequiredNullableIntText), nullRoot, out _));
        using (var ms = new MemoryStream())
        using (var cw = ctx.Options.CreateCandidateWriter(ms))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { _ = ctx.TrySerialize(typeof(SgRequiredNullableIntText), nullRoot, cw); });
        }

        var nullChildHost = new SgRequiredNullableIntTextHost { Child = new SgRequiredNullableIntText { Value = null } };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(nullChildHost));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TrySerialize(typeof(SgRequiredNullableIntTextHost), nullChildHost, out _));

        // 2. C# required [XmlText] SgOrderStatus? under PreserveInitOnlyPropertyDefaults = true
        VerifyFullFastPathRoundTrip(preserveCtx, new SgCSharpRequiredNullableEnumText { Level = SgOrderStatus.Shipped }, reflectionOptions: preserveOpts);
        var nullEnumText = new SgCSharpRequiredNullableEnumText { Level = null };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(nullEnumText, preserveOpts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => preserveCtx.TrySerialize(typeof(SgCSharpRequiredNullableEnumText), nullEnumText, out _));
        using (var ms = new MemoryStream())
        using (var cw = preserveCtx.Options.CreateCandidateWriter(ms))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { _ = preserveCtx.TrySerialize(typeof(SgCSharpRequiredNullableEnumText), nullEnumText, cw); });
        }
    }

    [Test]
    public void NonFieldShadowing_InternalBaseFallback_EnumBoundaries_And_PreserveInitVariations()
    {
        var ctx = SgFastPathEligibilityContext.Default;
        var preserveCtx = SgPreserveInitFastContext.Default;
        var preserveOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };

        // Method + static hiding and nested-type hiding hit fast paths cleanly
        var mHide = new SgMethodStaticNestedHide { Sequence = 3 };
        ((SgAuditBase)mHide).CreatedBy = "m-owner";
        ((SgAuditBase)mHide).Version = 8;
        var (_, mCopy) = VerifyFullFastPathRoundTrip(ctx, mHide);
        ((SgAuditBase)mCopy).CreatedBy.ShouldBe("m-owner");
        ((SgAuditBase)mCopy).Version.ShouldBe(8);
        mCopy.CreatedBy().ShouldBe("method-shadow");

        var nHide = new SgNestedTypeHide { Sequence = 4 };
        ((SgAuditBase)nHide).CreatedBy = "n-owner";
        var (_, nCopy) = VerifyFullFastPathRoundTrip(ctx, nHide);
        ((SgAuditBase)nCopy).CreatedBy.ShouldBe("n-owner");

        // Enum boundary values (sbyte.MinValue, long.MinValue, [Obsolete] field, uint.MaxValue, ulong long.MaxValue, nested enum)
        var boundaries = new SgEnumBoundaryHolder
        {
            SB = SgSByteBoundary.Min,
            LB = SgLongBoundary.Min,
            UI = SgUIntBoundary.Max,
            UL = SgULongMaxSafe.MaxSafe,
            Inner = SgNestedEnumOwner.InnerState.Beta,
        };
        var (_, bCopy) = VerifyFullFastPathRoundTrip(ctx, boundaries);
        bCopy.SB.ShouldBe(SgSByteBoundary.Min);
        bCopy.LB.ShouldBe(SgLongBoundary.Min);
        bCopy.UI.ShouldBe(SgUIntBoundary.Max);
        bCopy.UL.ShouldBe(SgULongMaxSafe.MaxSafe);
        bCopy.Inner.ShouldBe(SgNestedEnumOwner.InnerState.Beta);

        // Nested enum WriteDisplay ("CoreXml.Tests.SgNestedEnumOwner.InnerState") vs ShortName ("InnerState")
        var badNestedEnum = new SgEnumBoundaryHolder { Inner = (SgNestedEnumOwner.InnerState)77 };
        var reflNestedWriteEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(badNestedEnum));
        var fastNestedWriteEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ctx.TrySerialize(typeof(SgEnumBoundaryHolder), badNestedEnum, out _));
        fastNestedWriteEx.Message.ShouldBe(reflNestedWriteEx.Message);
        fastNestedWriteEx.Message.ShouldContain("SgNestedEnumOwner.InnerState",Shouldly.Case.Sensitive);

        byte[] badNestedReadXml = Encoding.UTF8.GetBytes("<SgEnumBoundaryHolder inner=\"Bogus\"><SB>Min</SB><LB>Min</LB><UI>Zero</UI><UL>Zero</UL></SgEnumBoundaryHolder>");
        var reflNestedReadEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Deserialize<SgEnumBoundaryHolder>(badNestedReadXml));
        using (var ms = new MemoryStream(badNestedReadXml))
        using (var cr = ctx.Options.CreateCandidateReader(ms))
        {
            cr.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            var coreNestedReadEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { _ = ctx.TryDeserialize(typeof(SgEnumBoundaryHolder), cr, out _); });
            coreNestedReadEx.Message.ShouldBe(reflNestedReadEx.Message);
            coreNestedReadEx.Message.ShouldContain("for InnerState.",Shouldly.Case.Sensitive);
        }

        // WhenWritingDefault omits default (0) even when 0 is not a declared enum member
        var omitCtx = new SgFastPathEligibilityContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        var nonZeroDefault = new SgNonZeroEnumHolder { Value = default };
        string expectedNonZeroOmit = XmlSerializer.Serialize(nonZeroDefault, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        omitCtx.TrySerializeToString(typeof(SgNonZeroEnumHolder), nonZeroDefault, out string? actualNonZeroOmit).ShouldBeTrue();
        actualNonZeroOmit.ShouldBe(expectedNonZeroOmit);
        actualNonZeroOmit!.ShouldNotContain("<Value>",Shouldly.Case.Sensitive);

        // PreserveInitOnlyPropertyDefaults = true with required mutable { get; set; } + shadowed base init-only
        var reqMut = new SgRequiredMutableDerived { MutableReq = "req-val", Optional = 99 };
        VerifyFullFastPathRoundTrip(preserveCtx, reqMut, reflectionOptions: preserveOpts);
        byte[] wireBaseInitXml = Encoding.UTF8.GetBytes("<SgRequiredMutableDerived><MutableReq>req-val</MutableReq><Optional>99</Optional><BaseInit>from-wire</BaseInit></SgRequiredMutableDerived>");
        preserveCtx.TryDeserialize(typeof(SgRequiredMutableDerived), wireBaseInitXml, out object? wireBaseObj).ShouldBeTrue();
        var wireBase = wireBaseObj.ShouldBeOfType<SgRequiredMutableDerived>();
        ((SgRequiredMutableAndSetsReqBase)wireBase).BaseInit.ShouldBe("from-wire");
        wireBase.BaseInit.ShouldBe("shadow-field");
        byte[] partialMutXml = Encoding.UTF8.GetBytes("<SgRequiredMutableDerived><MutableReq>only-req</MutableReq></SgRequiredMutableDerived>");
        preserveCtx.TryDeserialize(typeof(SgRequiredMutableDerived), partialMutXml, out object? partialMutObj).ShouldBeTrue();
        var partialMut = partialMutObj.ShouldBeOfType<SgRequiredMutableDerived>();
        partialMut.MutableReq.ShouldBe("only-req");
        ((SgRequiredMutableAndSetsReqBase)partialMut).BaseInit.ShouldBe("base-seed");
        partialMut.BaseInit.ShouldBe("shadow-field");
        partialMut.Optional.ShouldBe(77);

        // [SetsRequiredMembers] parameterless ctor under PreserveInitOnlyPropertyDefaults = true
        var setsReq = new SgSetsRequiredCtorModel { Name = "explicit", Count = 21 };
        VerifyFullFastPathRoundTrip(preserveCtx, setsReq, reflectionOptions: preserveOpts);
        byte[] setsReqPartial = Encoding.UTF8.GetBytes("<SgSetsRequiredCtorModel><Name>wire-name</Name></SgSetsRequiredCtorModel>");
        preserveCtx.TryDeserialize(typeof(SgSetsRequiredCtorModel), setsReqPartial, out object? setsReqObj).ShouldBeTrue();
        var setsReqCopy = setsReqObj.ShouldBeOfType<SgSetsRequiredCtorModel>();
        setsReqCopy.Name.ShouldBe("wire-name");
        setsReqCopy.Count.ShouldBe(12);
    }
}
