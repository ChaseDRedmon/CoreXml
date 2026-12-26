using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Numerics;
using System.Text;
using CoreXml.Serialization;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed partial class SourceGenExtendedScalarsFastPathTests
{
    [Fact]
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

        Assert.Contains("public override bool TrySerialize(", generated, StringComparison.Ordinal);
        Assert.Contains("public override bool TryDeserialize(", generated, StringComparison.Ordinal);
        Assert.Contains("sb.WriteExtendedNumeric(", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadExtendedNumeric<global::System.Numerics.BFloat16>", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadExtendedNumeric<global::System.Numerics.Decimal32>", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadExtendedNumeric<global::System.Numerics.Decimal64>", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadExtendedNumeric<global::System.Numerics.Decimal128>", generated, StringComparison.Ordinal);
        Assert.Contains("TryParseExtendedNumeric<global::System.Numerics.BFloat16>", generated, StringComparison.Ordinal);
        Assert.Contains("ParseExtendedNumeric<global::System.Numerics.Decimal128>", generated, StringComparison.Ordinal);
        Assert.Contains("__FormatCore_ExtendedNumeric", generated, StringComparison.Ordinal);

        Assert.DoesNotContain("CoreXmlFastHelper.WriteFormattedElement", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.WriteFormattedAttribute", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.WriteTextFormatted", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.ReadElementScalar", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.ParseScalar", generated, StringComparison.Ordinal);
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

    [Theory]
    [InlineData(XmlIgnoreCondition.Never, false)]
    [InlineData(XmlIgnoreCondition.WhenWritingNull, false)]
    [InlineData(XmlIgnoreCondition.WhenWritingDefault, false)]
    [InlineData(XmlIgnoreCondition.Never, true)]
    [InlineData(XmlIgnoreCondition.WhenWritingNull, true)]
    [InlineData(XmlIgnoreCondition.WhenWritingDefault, true)]
    public async Task Net11ExtendedNumerics_FullParity_AcrossFastPathCorePipeAndSpecialValues(XmlIgnoreCondition ignoreCondition, bool indented)
    {
        var reflOpts = new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented };
        var fastCtx = new SgNet11ExtendedNumericsFastContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });
        var metaCtx = new SgNet11ExtendedNumericsMetadataContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });

        SgNet11NumericEnvelope sample = CreateNet11Sample();
        string reflXml = S.Serialize(sample, reflOpts);
        Assert.Equal(reflXml, S.Serialize(sample, metaCtx));

        // 1. Direct UTF-8 byte[] fast path
        Assert.True(fastCtx.TrySerialize(typeof(SgNet11NumericEnvelope), sample, out byte[]? fastBytes));
        Assert.NotNull(fastBytes);
        Assert.Equal(reflXml, Encoding.UTF8.GetString(fastBytes));

        // 2. Direct IBufferWriter<byte> fast path
        var abw = new ArrayBufferWriter<byte>();
        Assert.True(fastCtx.TrySerialize(typeof(SgNet11NumericEnvelope), sample, abw));
        Assert.Equal(fastBytes, abw.WrittenSpan.ToArray());

        // 3. Direct Stream fast path
        using (var ms = new MemoryStream())
        {
            Assert.True(fastCtx.TrySerialize(typeof(SgNet11NumericEnvelope), sample, ms));
            Assert.Equal(fastBytes, ms.ToArray());
        }

        // 4. Direct ToString fast path
        Assert.True(fastCtx.TrySerializeToString(typeof(SgNet11NumericEnvelope), sample, out string? fastStr));
        Assert.Equal(reflXml, fastStr);

        // 5. Direct UTF-8 ReadOnlySpan<byte> fast read
        Assert.True(fastCtx.TryDeserialize(typeof(SgNet11NumericEnvelope), fastBytes, out object? fastObj));
        AssertNet11EnvelopeEqual(sample, Assert.IsType<SgNet11NumericEnvelope>(fastObj), ignoreCondition);

        // 6. CoreXmlWriter / CoreXmlReader + PipeWriter fast paths (non-indented)
        if (!indented)
        {
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            {
                Assert.True(fastCtx.TrySerialize(typeof(SgNet11NumericEnvelope), sample, cw));
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            Assert.Equal(reflXml, cwXml);

            using var cr = fastCtx.Options.CreateReader(new StringReader(cwXml));
            cr.MoveToContent();
            Assert.True(fastCtx.TryDeserialize(typeof(SgNet11NumericEnvelope), cr, out object? coreObj));
            AssertNet11EnvelopeEqual(sample, Assert.IsType<SgNet11NumericEnvelope>(coreObj), ignoreCondition);

            var pipe = new Pipe();
            Assert.True(fastCtx.TrySerializeAsync(typeof(SgNet11NumericEnvelope), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask));
            await pipeTask!;
            await pipe.Writer.CompleteAsync();
            var pipeBack = await S.DeserializeAsync<SgNet11NumericEnvelope>(pipe.Reader, fastCtx);
            await pipe.Reader.CompleteAsync();
            AssertNet11EnvelopeEqual(sample, Assert.IsType<SgNet11NumericEnvelope>(pipeBack), ignoreCondition);
        }

        if (ignoreCondition == XmlIgnoreCondition.WhenWritingDefault)
        {
            Assert.DoesNotContain("<BfZero", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<BfNegZero", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<D32Zero", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<D32NegZero", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<D64Zero", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<D64NegZero", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<D128Zero", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<D128NegZero", reflXml, StringComparison.Ordinal);
            Assert.Contains("<BfNaN>NaN</BfNaN>", reflXml, StringComparison.Ordinal);
            Assert.Contains("<D128PosInf>INF</D128PosInf>", reflXml, StringComparison.Ordinal);
        }
    }

    private static void AssertNet11EnvelopeEqual(SgNet11NumericEnvelope expected, SgNet11NumericEnvelope actual, XmlIgnoreCondition ignoreCondition)
    {
        Assert.Equal(expected.AttrBf, actual.AttrBf);
        Assert.Equal(expected.AttrD32, actual.AttrD32);
        Assert.Equal(expected.AttrD64, actual.AttrD64);
        Assert.Equal(expected.AttrD128, actual.AttrD128);
        Assert.Equal(expected.NullableAttrBf, actual.NullableAttrBf);
        Assert.Null(actual.NullableAttrD128);

        Assert.Equal(expected.Bf, actual.Bf);
        Assert.True(BFloat16.IsPositiveInfinity(actual.BfPosInf));
        Assert.True(BFloat16.IsNegativeInfinity(actual.BfNegInf));
        Assert.True(BFloat16.IsNaN(actual.BfNaN));
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Assert.True(BFloat16.IsNegative(actual.BfNegZero));

        Assert.Equal(expected.D32, actual.D32);
        Assert.True(Decimal32.IsPositiveInfinity(actual.D32PosInf));
        Assert.True(Decimal32.IsNegativeInfinity(actual.D32NegInf));
        Assert.True(Decimal32.IsNaN(actual.D32NaN));
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Assert.True(Decimal32.IsNegative(actual.D32NegZero));

        Assert.Equal(expected.D64, actual.D64);
        Assert.True(Decimal64.IsPositiveInfinity(actual.D64PosInf));
        Assert.True(Decimal64.IsNegativeInfinity(actual.D64NegInf));
        Assert.True(Decimal64.IsNaN(actual.D64NaN));
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Assert.True(Decimal64.IsNegative(actual.D64NegZero));

        Assert.Equal(expected.D128, actual.D128);
        Assert.True(Decimal128.IsPositiveInfinity(actual.D128PosInf));
        Assert.True(Decimal128.IsNegativeInfinity(actual.D128NegInf));
        Assert.True(Decimal128.IsNaN(actual.D128NaN));
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Assert.True(Decimal128.IsNegative(actual.D128NegZero));

        Assert.True(actual.NullableBfPresent.HasValue && BFloat16.IsNegative(actual.NullableBfPresent.Value));
        Assert.Null(actual.NullableBfNil);
        Assert.Equal(expected.NullableD32Present, actual.NullableD32Present);
        Assert.Null(actual.NullableD64Nil);
        Assert.True(actual.NullableD128Present.HasValue && Decimal128.IsNegative(actual.NullableD128Present.Value));

        Assert.Equal(expected.Bfs, actual.Bfs);
        Assert.Equal(2, actual.D32s!.Count);
        Assert.Equal(expected.D32s![0], actual.D32s[0]);
        Assert.True(Decimal32.IsNaN(actual.D32s[1]));
        Assert.Equal(2, actual.D64s!.Length);
        Assert.True(Decimal64.IsNegative(actual.D64s[0]));
        Assert.True(Decimal64.IsPositiveInfinity(actual.D64s[1]));
        Assert.Equal(expected.D128s, actual.D128s);
        Assert.Equal(expected.UnwrappedBfs, actual.UnwrappedBfs);
    }

    [Fact]
    public void Net11ExtendedNumerics_XmlText_InvalidInputs_ZeroAlloc_And_DictionaryKeyBailout()
    {
        var ctx = SgNet11ExtendedNumericsFastContext.Default;

        // [XmlText] non-nullable & nullable round-trip
        var textNode = new SgNet11TextNode { Value = Decimal128.Parse("31415.9265", CultureInfo.InvariantCulture) };
        AssertFastAndCoreTextRoundTrip(ctx, textNode, (a, b) => a.Value == b.Value);

        var nullableText = new SgNet11NullableTextNode { Value = (BFloat16)(-1.5f) };
        AssertFastAndCoreTextRoundTrip(ctx, nullableText, (a, b) => a.Value == b.Value);

        var nullText = new SgNet11NullableTextNode { Value = null };
        Assert.True(ctx.TrySerialize(typeof(SgNet11NullableTextNode), nullText, out byte[]? nullTextBytes));
        Assert.Equal("<SgNet11NullableTextNode />", Encoding.UTF8.GetString(nullTextBytes!));
        Assert.Null(S.Deserialize<SgNet11NullableTextNode>(nullTextBytes!, ctx)!.Value);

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
            Assert.False(ctx.TryDeserialize(typeof(SgNet11FlatModel), bad, out _));
            Assert.Throws<FormatException>(() => S.Deserialize<SgNet11FlatModel>(bad));
            Assert.Throws<FormatException>(() => S.Deserialize<SgNet11FlatModel>(bad, ctx));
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
            Assert.True(ctx.TrySerialize(typeof(SgNet11FlatModel), flat, writer));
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
        Assert.True(ok);
        Assert.True(allocated <= bclAlloc, $"Expected zero serializer allocation overhead above BCL TryFormat (allocated={allocated}, bclAlloc={bclAlloc}).");

        // Dictionary with extended numeric key still cleanly declines fast path while round-tripping via metadata
        var dictModel = new SgNet11DictModel
        {
            Map = new Dictionary<BFloat16, string> { [(BFloat16)2.0f] = "two", [BFloat16.PositiveInfinity] = "inf" },
        };
        Assert.False(ctx.TrySerialize(typeof(SgNet11DictModel), dictModel, out _));
        string dictXml = S.Serialize(dictModel, ctx);
        Assert.Equal(S.Serialize(dictModel), dictXml);
        Assert.False(ctx.TryDeserialize(typeof(SgNet11DictModel), Encoding.UTF8.GetBytes(dictXml), out _));
        var dictBack = S.Deserialize<SgNet11DictModel>(dictXml, ctx)!;
        Assert.Equal("inf", dictBack.Map![BFloat16.PositiveInfinity]);
    }

    [Fact]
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
            Assert.False(fastCtx.TryDeserialize(typeof(SgNet11FlatModel), utf8, out _));

            // Terminal CoreReader fast path + public Deserialize match Reflection and Metadata identically.
            var refl = S.Deserialize<SgNet11FlatModel>(xml)!;
            var meta = S.Deserialize<SgNet11FlatModel>(xml, metaCtx)!;
            var sg = S.Deserialize<SgNet11FlatModel>(xml, fastCtx)!;

            using var cr = fastCtx.Options.CreateReader(new StringReader(xml));
            cr.MoveToContent();
            Assert.True(fastCtx.TryDeserialize(typeof(SgNet11FlatModel), cr, out object? coreObj));
            var core = Assert.IsType<SgNet11FlatModel>(coreObj);

            foreach (SgNet11FlatModel actual in new[] { meta, sg, core })
            {
                Assert.Equal(BFloat16.IsPositiveInfinity(refl.AttrBf), BFloat16.IsPositiveInfinity(actual.AttrBf));
                Assert.Equal(BFloat16.IsNegativeInfinity(refl.AttrBf), BFloat16.IsNegativeInfinity(actual.AttrBf));
                Assert.Equal(BFloat16.IsNaN(refl.AttrBf), BFloat16.IsNaN(actual.AttrBf));

                Assert.Equal(BFloat16.IsPositiveInfinity(refl.Bf), BFloat16.IsPositiveInfinity(actual.Bf));
                Assert.Equal(BFloat16.IsNegativeInfinity(refl.Bf), BFloat16.IsNegativeInfinity(actual.Bf));
                Assert.Equal(BFloat16.IsNaN(refl.Bf), BFloat16.IsNaN(actual.Bf));

                Assert.Equal(Decimal32.IsPositiveInfinity(refl.D32), Decimal32.IsPositiveInfinity(actual.D32));
                Assert.Equal(Decimal32.IsNegativeInfinity(refl.D32), Decimal32.IsNegativeInfinity(actual.D32));
                Assert.Equal(Decimal32.IsNaN(refl.D32), Decimal32.IsNaN(actual.D32));

                Assert.Equal(Decimal64.IsPositiveInfinity(refl.D64), Decimal64.IsPositiveInfinity(actual.D64));
                Assert.Equal(Decimal64.IsNegativeInfinity(refl.D64), Decimal64.IsNegativeInfinity(actual.D64));
                Assert.Equal(Decimal64.IsNaN(refl.D64), Decimal64.IsNaN(actual.D64));

                Assert.Equal(Decimal128.IsPositiveInfinity(refl.D128), Decimal128.IsPositiveInfinity(actual.D128));
                Assert.Equal(Decimal128.IsNegativeInfinity(refl.D128), Decimal128.IsNegativeInfinity(actual.D128));
                Assert.Equal(Decimal128.IsNaN(refl.D128), Decimal128.IsNaN(actual.D128));
            }
        }

        // Verify all 4 .NET 11 extended numeric types in attribute positions as well.
        const string attrXml = "<SgNet11NumericEnvelope bf=\"Infinity\" d32=\"-Infinity\" d64=\"nan\" d128=\"Infinity\" />";
        Assert.False(fastCtx.TryDeserialize(typeof(SgNet11NumericEnvelope), Encoding.UTF8.GetBytes(attrXml), out _));
        var attrRefl = S.Deserialize<SgNet11NumericEnvelope>(attrXml)!;
        var attrMeta = S.Deserialize<SgNet11NumericEnvelope>(attrXml, metaCtx)!;
        var attrSg = S.Deserialize<SgNet11NumericEnvelope>(attrXml, fastCtx)!;
        using (var cr = fastCtx.Options.CreateReader(new StringReader(attrXml)))
        {
            cr.MoveToContent();
            Assert.True(fastCtx.TryDeserialize(typeof(SgNet11NumericEnvelope), cr, out object? attrCoreObj));
            var attrCore = Assert.IsType<SgNet11NumericEnvelope>(attrCoreObj);
            foreach (SgNet11NumericEnvelope actual in new[] { attrMeta, attrSg, attrCore })
            {
                Assert.Equal(BFloat16.IsPositiveInfinity(attrRefl.AttrBf), BFloat16.IsPositiveInfinity(actual.AttrBf));
                Assert.Equal(Decimal32.IsNegativeInfinity(attrRefl.AttrD32), Decimal32.IsNegativeInfinity(actual.AttrD32));
                Assert.Equal(Decimal64.IsNaN(attrRefl.AttrD64), Decimal64.IsNaN(actual.AttrD64));
                Assert.Equal(Decimal128.IsPositiveInfinity(attrRefl.AttrD128), Decimal128.IsPositiveInfinity(actual.AttrD128));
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
