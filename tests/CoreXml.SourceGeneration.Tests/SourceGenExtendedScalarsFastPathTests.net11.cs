using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Numerics;
using System.Text;
using CoreXml.Serialization;
using Microsoft.CodeAnalysis.CSharp;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed partial class SourceGenExtendedScalarsFastPathTests
{
    [Test]
    public void Net11ExtendedNumerics_EmitDirectUtf8FastPath_WithoutP7FBailoutOrFallback()
    {
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Numerics;
            using CoreXml.Serialization;

            public sealed class Net11FastModel
            {
                [XmlAttribute("bf")] public BFloat16 ABf { get; set; }
                [XmlAttribute("d32")] public Decimal32 AD32 { get; set; }
                [XmlAttribute("d64")] public Decimal64 AD64 { get; set; }
                [XmlAttribute("d128")] public Decimal128 AD128 { get; set; }

                public BFloat16 Bf { get; set; }
                public Decimal32 D32 { get; set; }
                public Decimal64 D64 { get; set; }
                public Decimal128 D128 { get; set; }
                public BFloat16? NBf { get; set; }
                public Decimal128? ND128 { get; set; }

                public BFloat16[]? Bfs { get; set; }
                public List<Decimal32>? D32s { get; set; }
                public Decimal64[]? D64s { get; set; }
                public List<Decimal128>? D128s { get; set; }

                [XmlElement("UwBf", IsUnwrapped = true)]
                public List<BFloat16>? UnwrappedBfs { get; set; }
            }

            public sealed class Net11TextModel
            {
                [XmlText] public Decimal128 Value { get; set; }
            }

            [XmlSerializable(typeof(Net11FastModel))]
            [XmlSerializable(typeof(Net11TextModel))]
            public partial class Net11FastCtx : XmlSerializerContext;
            """;

        (_, string generated) = RunGenerator(source, LanguageVersion.Latest);

        generated.ShouldContain("public override bool TrySerialize(",Shouldly.Case.Sensitive);
        generated.ShouldContain("public override bool TryDeserialize(",Shouldly.Case.Sensitive);
        generated.ShouldContain("sb.WriteExtendedNumeric(",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadExtendedNumeric<global::System.Numerics.BFloat16>",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadExtendedNumeric<global::System.Numerics.Decimal32>",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadExtendedNumeric<global::System.Numerics.Decimal64>",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadExtendedNumeric<global::System.Numerics.Decimal128>",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryParseExtendedNumeric<global::System.Numerics.BFloat16>",Shouldly.Case.Sensitive);
        generated.ShouldContain("ParseExtendedNumeric<global::System.Numerics.Decimal128>",Shouldly.Case.Sensitive);
        generated.ShouldContain("__FormatCore_ExtendedNumeric",Shouldly.Case.Sensitive);

        generated.ShouldNotContain("CoreXmlFastHelper.WriteFormattedElement",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.WriteFormattedAttribute",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.WriteTextFormatted",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.ReadElementScalar",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.ParseScalar",Shouldly.Case.Sensitive);
    }

    private static SgNet11NumericEnvelope CreateNet11Sample() => new()
    {
        AttrBf = (BFloat16)2.5f,
        AttrD32 = Decimal32.Parse("12.34", CultureInfo.InvariantCulture),
        AttrD64 = Decimal64.Parse("-98765.125", CultureInfo.InvariantCulture),
        AttrD128 = Decimal128.Parse("12345678901234567890.0005", CultureInfo.InvariantCulture),
        NullableAttrBf = (BFloat16)(-0.5f),
        NullableAttrD128 = null,

        Bf = (BFloat16)1.5f,
        BfZero = default,
        BfNegZero = (BFloat16)(-0.0f),
        BfPosInf = BFloat16.PositiveInfinity,
        BfNegInf = BFloat16.NegativeInfinity,
        BfNaN = BFloat16.NaN,

        D32 = Decimal32.Parse("3.25", CultureInfo.InvariantCulture),
        D32Zero = default,
        D32NegZero = Decimal32.NegativeZero,
        D32PosInf = Decimal32.PositiveInfinity,
        D32NegInf = Decimal32.NegativeInfinity,
        D32NaN = Decimal32.NaN,

        D64 = Decimal64.Parse("123456789.125", CultureInfo.InvariantCulture),
        D64Zero = default,
        D64NegZero = Decimal64.NegativeZero,
        D64PosInf = Decimal64.PositiveInfinity,
        D64NegInf = Decimal64.NegativeInfinity,
        D64NaN = Decimal64.NaN,

        D128 = Decimal128.Parse("98765432109876543210.000125", CultureInfo.InvariantCulture),
        D128Zero = default,
        D128NegZero = Decimal128.NegativeZero,
        D128PosInf = Decimal128.PositiveInfinity,
        D128NegInf = Decimal128.NegativeInfinity,
        D128NaN = Decimal128.NaN,

        NullableBfPresent = (BFloat16)(-0.0f),
        NullableBfNil = null,
        NullableD32Present = Decimal32.Parse("7.5", CultureInfo.InvariantCulture),
        NullableD64Nil = null,
        NullableD128Present = Decimal128.NegativeZero,

        Bfs = [(BFloat16)0.5f, BFloat16.PositiveInfinity, BFloat16.NegativeInfinity],
        D32s = [Decimal32.Parse("1.5", CultureInfo.InvariantCulture), Decimal32.NaN],
        D64s = [Decimal64.NegativeZero, Decimal64.PositiveInfinity],
        D128s = [Decimal128.Parse("-42.125", CultureInfo.InvariantCulture), Decimal128.NegativeInfinity],
        UnwrappedBfs = [(BFloat16)3.0f, (BFloat16)(-4.0f)],
    };
    [TestCase(XmlIgnoreCondition.Never,false)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull,false)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault,false)]
    [TestCase(XmlIgnoreCondition.Never,true)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull,true)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault,true)]
    public async Task Net11ExtendedNumerics_FullParity_AcrossFastPathCorePipeAndSpecialValues(XmlIgnoreCondition ignoreCondition, bool indented)
    {
        var reflOpts = new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented };
        var fastCtx = new SgNet11ExtendedNumericsFastContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });
        var metaCtx = new SgNet11ExtendedNumericsMetadataContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });

        SgNet11NumericEnvelope sample = CreateNet11Sample();
        string reflXml = S.Serialize(sample, reflOpts);
        S.Serialize(sample, metaCtx).ShouldBe(reflXml);

        // 1. Direct UTF-8 byte[] fast path
        fastCtx.TrySerialize(typeof(SgNet11NumericEnvelope), sample, out byte[]? fastBytes).ShouldBeTrue();
        fastBytes.ShouldNotBeNull();
        Encoding.UTF8.GetString(fastBytes).ShouldBe(reflXml);

        // 2. Direct IBufferWriter<byte> fast path
        var abw = new ArrayBufferWriter<byte>();
        fastCtx.TrySerialize(typeof(SgNet11NumericEnvelope), sample, abw).ShouldBeTrue();
        abw.WrittenSpan.ToArray().ShouldBe(fastBytes);

        // 3. Direct Stream fast path
        using (var ms = new MemoryStream())
        {
            fastCtx.TrySerialize(typeof(SgNet11NumericEnvelope), sample, ms).ShouldBeTrue();
            ms.ToArray().ShouldBe(fastBytes);
        }

        // 4. Direct ToString fast path
        fastCtx.TrySerializeToString(typeof(SgNet11NumericEnvelope), sample, out string? fastStr).ShouldBeTrue();
        fastStr.ShouldBe(reflXml);

        // 5. Direct UTF-8 ReadOnlySpan<byte> fast read
        fastCtx.TryDeserialize(typeof(SgNet11NumericEnvelope), fastBytes, out object? fastObj).ShouldBeTrue();
        AssertNet11EnvelopeEqual(sample, fastObj.ShouldBeOfType<SgNet11NumericEnvelope>(), ignoreCondition);

        // 6. CoreXmlWriter / CoreXmlReader + PipeWriter fast paths (non-indented)
        if (!indented)
        {
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            {
                fastCtx.TrySerialize(typeof(SgNet11NumericEnvelope), sample, cw).ShouldBeTrue();
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            cwXml.ShouldBe(reflXml);

            using var cr = fastCtx.Options.CreateReader(new StringReader(cwXml));
            cr.MoveToContent();
            fastCtx.TryDeserialize(typeof(SgNet11NumericEnvelope), cr, out object? coreObj).ShouldBeTrue();
            AssertNet11EnvelopeEqual(sample, coreObj.ShouldBeOfType<SgNet11NumericEnvelope>(), ignoreCondition);

            var pipe = new Pipe();
            fastCtx.TrySerializeAsync(typeof(SgNet11NumericEnvelope), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask).ShouldBeTrue();
            await pipeTask!;
            await pipe.Writer.CompleteAsync();
            var pipeBack = await S.DeserializeAsync<SgNet11NumericEnvelope>(pipe.Reader, fastCtx);
            await pipe.Reader.CompleteAsync();
            AssertNet11EnvelopeEqual(sample, pipeBack.ShouldBeOfType<SgNet11NumericEnvelope>(), ignoreCondition);
        }

        if (ignoreCondition == XmlIgnoreCondition.WhenWritingDefault)
        {
            reflXml.ShouldNotContain("<BfZero",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<BfNegZero",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<D32Zero",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<D32NegZero",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<D64Zero",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<D64NegZero",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<D128Zero",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<D128NegZero",Shouldly.Case.Sensitive);
            reflXml.ShouldContain("<BfNaN>NaN</BfNaN>",Shouldly.Case.Sensitive);
            reflXml.ShouldContain("<D128PosInf>INF</D128PosInf>",Shouldly.Case.Sensitive);
        }
    }

    private static void AssertNet11EnvelopeEqual(SgNet11NumericEnvelope expected, SgNet11NumericEnvelope actual, XmlIgnoreCondition ignoreCondition)
    {
        actual.AttrBf.ShouldBe(expected.AttrBf);
        actual.AttrD32.ShouldBe(expected.AttrD32);
        actual.AttrD64.ShouldBe(expected.AttrD64);
        actual.AttrD128.ShouldBe(expected.AttrD128);
        actual.NullableAttrBf.ShouldBe(expected.NullableAttrBf);
        actual.NullableAttrD128.ShouldBeNull();

        actual.Bf.ShouldBe(expected.Bf);
        BFloat16.IsPositiveInfinity(actual.BfPosInf).ShouldBeTrue();
        BFloat16.IsNegativeInfinity(actual.BfNegInf).ShouldBeTrue();
        BFloat16.IsNaN(actual.BfNaN).ShouldBeTrue();
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            BFloat16.IsNegative(actual.BfNegZero).ShouldBeTrue();

        actual.D32.ShouldBe(expected.D32);
        Decimal32.IsPositiveInfinity(actual.D32PosInf).ShouldBeTrue();
        Decimal32.IsNegativeInfinity(actual.D32NegInf).ShouldBeTrue();
        Decimal32.IsNaN(actual.D32NaN).ShouldBeTrue();
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Decimal32.IsNegative(actual.D32NegZero).ShouldBeTrue();

        actual.D64.ShouldBe(expected.D64);
        Decimal64.IsPositiveInfinity(actual.D64PosInf).ShouldBeTrue();
        Decimal64.IsNegativeInfinity(actual.D64NegInf).ShouldBeTrue();
        Decimal64.IsNaN(actual.D64NaN).ShouldBeTrue();
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Decimal64.IsNegative(actual.D64NegZero).ShouldBeTrue();

        actual.D128.ShouldBe(expected.D128);
        Decimal128.IsPositiveInfinity(actual.D128PosInf).ShouldBeTrue();
        Decimal128.IsNegativeInfinity(actual.D128NegInf).ShouldBeTrue();
        Decimal128.IsNaN(actual.D128NaN).ShouldBeTrue();
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Decimal128.IsNegative(actual.D128NegZero).ShouldBeTrue();

        (actual.NullableBfPresent.HasValue && BFloat16.IsNegative(actual.NullableBfPresent.Value)).ShouldBeTrue();
        actual.NullableBfNil.ShouldBeNull();
        actual.NullableD32Present.ShouldBe(expected.NullableD32Present);
        actual.NullableD64Nil.ShouldBeNull();
        (actual.NullableD128Present.HasValue && Decimal128.IsNegative(actual.NullableD128Present.Value)).ShouldBeTrue();

        actual.Bfs.ShouldBe(expected.Bfs);
        actual.D32s!.Count.ShouldBe(2);
        actual.D32s[0].ShouldBe(expected.D32s![0]);
        Decimal32.IsNaN(actual.D32s[1]).ShouldBeTrue();
        actual.D64s!.Length.ShouldBe(2);
        Decimal64.IsNegative(actual.D64s[0]).ShouldBeTrue();
        Decimal64.IsPositiveInfinity(actual.D64s[1]).ShouldBeTrue();
        actual.D128s.ShouldBe(expected.D128s);
        actual.UnwrappedBfs.ShouldBe(expected.UnwrappedBfs);
    }

    [Test]
    public void Net11ExtendedNumerics_XmlText_InvalidInputs_ZeroAlloc_And_DictionaryKeyBailout()
    {
        var ctx = SgNet11ExtendedNumericsFastContext.Default;

        // [XmlText] non-nullable & nullable round-trip
        var textNode = new SgNet11TextNode { Value = Decimal128.Parse("31415.9265", CultureInfo.InvariantCulture) };
        AssertFastAndCoreTextRoundTrip(ctx, textNode, (a, b) => a.Value == b.Value);

        var nullableText = new SgNet11NullableTextNode { Value = (BFloat16)(-1.5f) };
        AssertFastAndCoreTextRoundTrip(ctx, nullableText, (a, b) => a.Value == b.Value);

        var nullText = new SgNet11NullableTextNode { Value = null };
        ctx.TrySerialize(typeof(SgNet11NullableTextNode), nullText, out byte[]? nullTextBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(nullTextBytes!).ShouldBe("<SgNet11NullableTextNode />");
        S.Deserialize<SgNet11NullableTextNode>(nullTextBytes!, ctx)!.Value.ShouldBeNull();

        // Invalid lexical inputs cleanly decline fast read and throw FormatException matching reflection
        byte[][] badPayloads =
        [
            "<SgNet11FlatModel><Bf>bad</Bf></SgNet11FlatModel>"u8.ToArray(),
            "<SgNet11FlatModel><D32>+INF</D32></SgNet11FlatModel>"u8.ToArray(),
            "<SgNet11FlatModel><D64>not-a-dec</D64></SgNet11FlatModel>"u8.ToArray(),
            "<SgNet11FlatModel><D128>xyz</D128></SgNet11FlatModel>"u8.ToArray(),
            "<SgNet11FlatModel bf=\"bad\" />"u8.ToArray(),
        ];
        foreach (byte[] bad in badPayloads)
        {
            ctx.TryDeserialize(typeof(SgNet11FlatModel), bad, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<SgNet11FlatModel>(bad));
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<SgNet11FlatModel>(bad, ctx));
        }

        // Zero-allocation fast write to reused ArrayBufferWriter<byte>
        var flat = new SgNet11FlatModel
        {
            AttrBf = (BFloat16)1.25f,
            Bf = (BFloat16)(-3.5f),
            D32 = Decimal32.Parse("1.25", CultureInfo.InvariantCulture),
            D64 = Decimal64.Parse("2.5", CultureInfo.InvariantCulture),
            D128 = Decimal128.Parse("99.125", CultureInfo.InvariantCulture),
        };
        var writer = new ArrayBufferWriter<byte>(256);
        byte[] bclProbe = new byte[64];
        for (int i = 0; i < 64; i++)
        {
            writer.Clear();
            ctx.TrySerialize(typeof(SgNet11FlatModel), flat, writer).ShouldBeTrue();
            flat.AttrBf.TryFormat(bclProbe, out _, default, NumberFormatInfo.InvariantInfo);
            flat.Bf.TryFormat(bclProbe, out _, default, NumberFormatInfo.InvariantInfo);
            flat.D32.TryFormat(bclProbe, out _, default, NumberFormatInfo.InvariantInfo);
            flat.D64.TryFormat(bclProbe, out _, default, NumberFormatInfo.InvariantInfo);
            flat.D128.TryFormat(bclProbe, out _, default, NumberFormatInfo.InvariantInfo);
        }
        long bclBefore = GC.GetAllocatedBytesForCurrentThread();
        flat.AttrBf.TryFormat(bclProbe, out _, default, NumberFormatInfo.InvariantInfo);
        flat.Bf.TryFormat(bclProbe, out _, default, NumberFormatInfo.InvariantInfo);
        flat.D32.TryFormat(bclProbe, out _, default, NumberFormatInfo.InvariantInfo);
        flat.D64.TryFormat(bclProbe, out _, default, NumberFormatInfo.InvariantInfo);
        flat.D128.TryFormat(bclProbe, out _, default, NumberFormatInfo.InvariantInfo);
        long bclAlloc = GC.GetAllocatedBytesForCurrentThread() - bclBefore;

        writer.Clear();
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool ok = ctx.TrySerialize(typeof(SgNet11FlatModel), flat, writer);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        ok.ShouldBeTrue();
        (allocated <= bclAlloc).ShouldBeTrue($"Expected zero serializer allocation overhead above BCL TryFormat (allocated={allocated}, bclAlloc={bclAlloc}).");

        // Dictionary with extended numeric key still cleanly declines fast path while round-tripping via metadata
        var dictModel = new SgNet11DictModel
        {
            Map = new Dictionary<BFloat16, string> { [(BFloat16)2.0f] = "two", [BFloat16.PositiveInfinity] = "inf" },
        };
        ctx.TrySerialize(typeof(SgNet11DictModel), dictModel, out _).ShouldBeFalse();
        string dictXml = S.Serialize(dictModel, ctx);
        dictXml.ShouldBe(S.Serialize(dictModel));
        ctx.TryDeserialize(typeof(SgNet11DictModel), Encoding.UTF8.GetBytes(dictXml), out _).ShouldBeFalse();
        var dictBack = S.Deserialize<SgNet11DictModel>(dictXml, ctx)!;
        dictBack.Map![BFloat16.PositiveInfinity].ShouldBe("inf");
    }

    [Test]
    public void Net11ExtendedNumerics_NonCanonicalNonFiniteInputs_MatchAcrossReflectionMetadataAndSourceGen()
    {
        var fastCtx = SgNet11ExtendedNumericsFastContext.Default;
        var metaCtx = SgNet11ExtendedNumericsMetadataContext.Default;

        string[] xmlCases =
        [
            "<SgNet11FlatModel bf=\"Infinity\"><Bf>Infinity</Bf><D32>Infinity</D32><D64>-Infinity</D64><D128>nan</D128></SgNet11FlatModel>",
            "<SgNet11FlatModel bf=\"-Infinity\"><Bf>-Infinity</Bf><D32>-Infinity</D32><D64>nan</D64><D128>Infinity</D128></SgNet11FlatModel>",
            "<SgNet11FlatModel bf=\"nan\"><Bf>nan</Bf><D32>nan</D32><D64>Infinity</D64><D128>-Infinity</D128></SgNet11FlatModel>",
        ];

        foreach (string xml in xmlCases)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);

            // Speculative UTF-8 FastRead cleanly declines non-canonical non-finite tokens.
            fastCtx.TryDeserialize(typeof(SgNet11FlatModel), utf8, out _).ShouldBeFalse();

            // Terminal CoreReader fast path + public Deserialize match Reflection and Metadata identically.
            var refl = S.Deserialize<SgNet11FlatModel>(xml)!;
            var meta = S.Deserialize<SgNet11FlatModel>(xml, metaCtx)!;
            var sg = S.Deserialize<SgNet11FlatModel>(xml, fastCtx)!;

            using var cr = fastCtx.Options.CreateReader(new StringReader(xml));
            cr.MoveToContent();
            fastCtx.TryDeserialize(typeof(SgNet11FlatModel), cr, out object? coreObj).ShouldBeTrue();
            var core = coreObj.ShouldBeOfType<SgNet11FlatModel>();

            foreach (SgNet11FlatModel actual in new[] { meta, sg, core })
            {
                BFloat16.IsPositiveInfinity(actual.AttrBf).ShouldBe(BFloat16.IsPositiveInfinity(refl.AttrBf));
                BFloat16.IsNegativeInfinity(actual.AttrBf).ShouldBe(BFloat16.IsNegativeInfinity(refl.AttrBf));
                BFloat16.IsNaN(actual.AttrBf).ShouldBe(BFloat16.IsNaN(refl.AttrBf));

                BFloat16.IsPositiveInfinity(actual.Bf).ShouldBe(BFloat16.IsPositiveInfinity(refl.Bf));
                BFloat16.IsNegativeInfinity(actual.Bf).ShouldBe(BFloat16.IsNegativeInfinity(refl.Bf));
                BFloat16.IsNaN(actual.Bf).ShouldBe(BFloat16.IsNaN(refl.Bf));

                Decimal32.IsPositiveInfinity(actual.D32).ShouldBe(Decimal32.IsPositiveInfinity(refl.D32));
                Decimal32.IsNegativeInfinity(actual.D32).ShouldBe(Decimal32.IsNegativeInfinity(refl.D32));
                Decimal32.IsNaN(actual.D32).ShouldBe(Decimal32.IsNaN(refl.D32));

                Decimal64.IsPositiveInfinity(actual.D64).ShouldBe(Decimal64.IsPositiveInfinity(refl.D64));
                Decimal64.IsNegativeInfinity(actual.D64).ShouldBe(Decimal64.IsNegativeInfinity(refl.D64));
                Decimal64.IsNaN(actual.D64).ShouldBe(Decimal64.IsNaN(refl.D64));

                Decimal128.IsPositiveInfinity(actual.D128).ShouldBe(Decimal128.IsPositiveInfinity(refl.D128));
                Decimal128.IsNegativeInfinity(actual.D128).ShouldBe(Decimal128.IsNegativeInfinity(refl.D128));
                Decimal128.IsNaN(actual.D128).ShouldBe(Decimal128.IsNaN(refl.D128));
            }
        }

        // Verify all 4 .NET 11 extended numeric types in attribute positions as well.
        const string attrXml = "<SgNet11NumericEnvelope bf=\"Infinity\" d32=\"-Infinity\" d64=\"nan\" d128=\"Infinity\" />";
        fastCtx.TryDeserialize(typeof(SgNet11NumericEnvelope), Encoding.UTF8.GetBytes(attrXml), out _).ShouldBeFalse();
        var attrRefl = S.Deserialize<SgNet11NumericEnvelope>(attrXml)!;
        var attrMeta = S.Deserialize<SgNet11NumericEnvelope>(attrXml, metaCtx)!;
        var attrSg = S.Deserialize<SgNet11NumericEnvelope>(attrXml, fastCtx)!;
        using (var cr = fastCtx.Options.CreateReader(new StringReader(attrXml)))
        {
            cr.MoveToContent();
            fastCtx.TryDeserialize(typeof(SgNet11NumericEnvelope), cr, out object? attrCoreObj).ShouldBeTrue();
            var attrCore = attrCoreObj.ShouldBeOfType<SgNet11NumericEnvelope>();
            foreach (SgNet11NumericEnvelope actual in new[] { attrMeta, attrSg, attrCore })
            {
                BFloat16.IsPositiveInfinity(actual.AttrBf).ShouldBe(BFloat16.IsPositiveInfinity(attrRefl.AttrBf));
                Decimal32.IsNegativeInfinity(actual.AttrD32).ShouldBe(Decimal32.IsNegativeInfinity(attrRefl.AttrD32));
                Decimal64.IsNaN(actual.AttrD64).ShouldBe(Decimal64.IsNaN(attrRefl.AttrD64));
                Decimal128.IsPositiveInfinity(actual.AttrD128).ShouldBe(Decimal128.IsPositiveInfinity(attrRefl.AttrD128));
            }
        }
    }
}

public sealed class SgNet11NumericEnvelope
{
    [XmlAttribute("bf")] public BFloat16 AttrBf { get; set; }
    [XmlAttribute("d32")] public Decimal32 AttrD32 { get; set; }
    [XmlAttribute("d64")] public Decimal64 AttrD64 { get; set; }
    [XmlAttribute("d128")] public Decimal128 AttrD128 { get; set; }
    [XmlAttribute("nbf")] public BFloat16? NullableAttrBf { get; set; }
    [XmlAttribute("nd128")] public Decimal128? NullableAttrD128 { get; set; }

    public BFloat16 Bf { get; set; }
    public BFloat16 BfZero { get; set; }
    public BFloat16 BfNegZero { get; set; }
    public BFloat16 BfPosInf { get; set; }
    public BFloat16 BfNegInf { get; set; }
    public BFloat16 BfNaN { get; set; }

    public Decimal32 D32 { get; set; }
    public Decimal32 D32Zero { get; set; }
    public Decimal32 D32NegZero { get; set; }
    public Decimal32 D32PosInf { get; set; }
    public Decimal32 D32NegInf { get; set; }
    public Decimal32 D32NaN { get; set; }

    public Decimal64 D64 { get; set; }
    public Decimal64 D64Zero { get; set; }
    public Decimal64 D64NegZero { get; set; }
    public Decimal64 D64PosInf { get; set; }
    public Decimal64 D64NegInf { get; set; }
    public Decimal64 D64NaN { get; set; }

    public Decimal128 D128 { get; set; }
    public Decimal128 D128Zero { get; set; }
    public Decimal128 D128NegZero { get; set; }
    public Decimal128 D128PosInf { get; set; }
    public Decimal128 D128NegInf { get; set; }
    public Decimal128 D128NaN { get; set; }

    public BFloat16? NullableBfPresent { get; set; }
    public BFloat16? NullableBfNil { get; set; }
    public Decimal32? NullableD32Present { get; set; }
    public Decimal64? NullableD64Nil { get; set; }
    public Decimal128? NullableD128Present { get; set; }

    public BFloat16[]? Bfs { get; set; }
    public List<Decimal32>? D32s { get; set; }
    public Decimal64[]? D64s { get; set; }
    public List<Decimal128>? D128s { get; set; }

    [XmlElement("UwBf", IsUnwrapped = true)]
    public List<BFloat16>? UnwrappedBfs { get; set; }
}

public sealed class SgNet11FlatModel
{
    [XmlAttribute("bf")] public BFloat16 AttrBf { get; set; }
    public BFloat16 Bf { get; set; }
    public Decimal32 D32 { get; set; }
    public Decimal64 D64 { get; set; }
    public Decimal128 D128 { get; set; }
}

public sealed class SgNet11TextNode
{
    [XmlText] public Decimal128 Value { get; set; }
}

public sealed class SgNet11NullableTextNode
{
    [XmlText] public BFloat16? Value { get; set; }
}

public sealed class SgNet11DictModel
{
    public Dictionary<BFloat16, string>? Map { get; set; }
}

[XmlSerializable(typeof(SgNet11NumericEnvelope))]
[XmlSerializable(typeof(SgNet11FlatModel))]
[XmlSerializable(typeof(SgNet11TextNode))]
[XmlSerializable(typeof(SgNet11NullableTextNode))]
[XmlSerializable(typeof(SgNet11DictModel))]
public partial class SgNet11ExtendedNumericsFastContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(SgNet11NumericEnvelope))]
[XmlSerializable(typeof(SgNet11FlatModel))]
public partial class SgNet11ExtendedNumericsMetadataContext : XmlSerializerContext;
