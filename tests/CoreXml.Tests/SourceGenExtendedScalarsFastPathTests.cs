using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed partial class SourceGenExtendedScalarsFastPathTests
{
    private static readonly MetadataReference[] s_references = BuildReferences();

    private static MetadataReference[] BuildReferences()
    {
        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        return ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, corePath, StringComparison.Ordinal))
            .Select(p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(corePath))
            .ToArray();
    }

    private static (Compilation Output, string Generated) RunGenerator(string source, LanguageVersion language = LanguageVersion.Latest)
    {
        var parseOptions = new CSharpParseOptions(language);
        var compilation = CSharpCompilation.Create(
            "ExtScalarProbe_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parseOptions, path: "input.cs", encoding: Encoding.UTF8)],
            s_references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out var genDiags);
        Assert.Empty(genDiags.Where(d => d.Severity >= DiagnosticSeverity.Warning));

        var result = Assert.Single(driver.GetRunResult().Results);
        Assert.Null(result.Exception);
        string generated = string.Concat(result.GeneratedSources.Select(s => s.SourceText.ToString()));

        var compileErrors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Empty(compileErrors);
        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return (output, generated);
    }

    [Fact]
    public void ExtendedScalars_EmitDirectUtf8FastPath_WithoutReflectionScalarFallback()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using CoreXml;
            using CoreXml.Serialization;

            public sealed class ExtModel
            {
                [XmlAttribute("ch")] public char AChar { get; set; }
                [XmlAttribute("h")] public Half AHalf { get; set; }
                [XmlAttribute("i128")] public Int128 AInt128 { get; set; }
                [XmlAttribute("u128")] public UInt128 AUInt128 { get; set; }
                [XmlAttribute("d")] public DateOnly ADate { get; set; }
                [XmlAttribute("t")] public TimeOnly ATime { get; set; }
                [XmlAttribute("u")] public Uri? AUri { get; set; }
                [XmlAttribute("v")] public Version? AVer { get; set; }
                [XmlAttribute("x")] public XmlHexBinary AHex { get; set; }
                [XmlAttribute("m")] public Memory<byte> AMem { get; set; }
                [XmlAttribute("r")] public ReadOnlyMemory<byte> ARom { get; set; }

                public char EChar { get; set; }
                public Half EHalf { get; set; }
                public Int128 EInt128 { get; set; }
                public UInt128 EUInt128 { get; set; }
                public DateOnly EDate { get; set; }
                public TimeOnly ETime { get; set; }
                public Uri? EUri { get; set; }
                public Version? EVer { get; set; }
                public XmlHexBinary EHex { get; set; }
                public Memory<byte> EMem { get; set; }
                public ReadOnlyMemory<byte> ERom { get; set; }
                public byte[]? RawBytes { get; set; }

                public Half? NHalf { get; set; }
                public XmlHexBinary? NHex { get; set; }
                public Memory<byte>? NMem { get; set; }
                public ReadOnlyMemory<byte>? NRom { get; set; }

                public Half[]? Halfs { get; set; }
                public List<DateOnly>? Dates { get; set; }
                public Uri?[]? Uris { get; set; }
                public List<Version?>? Versions { get; set; }
                public List<XmlHexBinary>? Hexes { get; set; }
                public Memory<byte>[]? Mems { get; set; }
                public List<ReadOnlyMemory<byte>>? Roms { get; set; }

                [XmlElement("UwUri", IsUnwrapped = true)]
                public List<Uri?>? UnwrappedUris { get; set; }
            }

            public sealed class ExtTextHex
            {
                [XmlText] public XmlHexBinary Payload { get; set; }
            }

            [XmlSerializable(typeof(ExtModel))]
            [XmlSerializable(typeof(ExtTextHex))]
            public partial class ExtCtx : XmlSerializerContext;
            """;

        (_, string generated) = RunGenerator(source, LanguageVersion.Latest);

        Assert.Contains("public override bool TrySerialize(", generated, StringComparison.Ordinal);
        Assert.Contains("public override bool TryDeserialize(", generated, StringComparison.Ordinal);
        Assert.Contains("sb.WriteFormat(", generated, StringComparison.Ordinal);
        Assert.Contains("sb.WriteHex(", generated, StringComparison.Ordinal);
        Assert.Contains("sb.WriteBase64(", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadChar", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadHalf", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadInt128", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadUInt128", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadDateOnly", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadTimeOnly", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadHexBinary", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadMemoryByte", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadReadOnlyMemoryByte", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadVersion", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.TryParseUri", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.ParseChar", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.ParseHalf", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.ParseInt128", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.ParseUInt128", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.ParseDateOnly", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.ParseTimeOnly", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.ParseHexBinary", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.ParseMemoryByte", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.ParseReadOnlyMemoryByte", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.ParseUri", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.ParseVersion", generated, StringComparison.Ordinal);
        Assert.Contains("__FormatCore_Half", generated, StringComparison.Ordinal);
        Assert.Contains("__FormatCore_HexBinary", generated, StringComparison.Ordinal);
        Assert.Contains("__FormatCore_Base64Memory", generated, StringComparison.Ordinal);
        Assert.Contains("AppendEscapedAttr", generated, StringComparison.Ordinal);

        Assert.DoesNotContain("CoreXmlFastHelper.WriteFormattedElement", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.WriteFormattedAttribute", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.WriteTextFormatted", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.ReadElementScalar", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.ParseScalar", generated, StringComparison.Ordinal);

        // Also confirm C# 10 consumer compilation has no WriteBase64(byte[]) overload ambiguity (CS0121).
        const string cs10Source = """
            #nullable enable
            using System;
            using CoreXml;
            using CoreXml.Serialization;

            public sealed class Cs10Base64Model
            {
                public byte[]? Bytes { get; set; }
                public Memory<byte> Mem { get; set; }
                public ReadOnlyMemory<byte> Rom { get; set; }
                public XmlHexBinary Hex { get; set; }
            }

            [XmlSerializable(typeof(Cs10Base64Model))]
            public partial class Cs10Base64Ctx : XmlSerializerContext { }
            """;
        RunGenerator(cs10Source, LanguageVersion.CSharp10);
    }

    [Fact]
    public void UriOnlyAttributeModel_EmitsAppendEscapedAttr_AndCompilesCleanly()
    {
        const string source = """
            #nullable enable
            using System;
            using CoreXml.Serialization;

            public sealed class UriOnlyAttrModel
            {
                [XmlAttribute("href")]
                public Uri? Href { get; set; }
                public int Count { get; set; }
            }

            [XmlSerializable(typeof(UriOnlyAttrModel))]
            public partial class UriOnlyAttrCtx : XmlSerializerContext;
            """;

        (_, string generated) = RunGenerator(source, LanguageVersion.Latest);
        Assert.Contains("private static void AppendEscapedAttr(", generated, StringComparison.Ordinal);
        Assert.Contains("AppendEscapedAttr(ref sb,", generated, StringComparison.Ordinal);
    }

    private static SgExtendedScalarsEnvelope CreateSampleEnvelope() => new()
    {
        AttrChar = 'Ω',
        AttrHalf = (Half)3.5f,
        AttrInt128 = ((Int128)(-1) << 100) + 12345,
        AttrUInt128 = ((UInt128)1 << 110) + 67890,
        AttrDate = new DateOnly(2026, 12, 23),
        AttrTime = new TimeOnly(14, 35, 59, 123, 456),
        AttrHex = new XmlHexBinary("DEADBEEF"u8.ToArray()),
        AttrMem = new Memory<byte>([1, 2, 3, 4, 5]),
        AttrRom = new ReadOnlyMemory<byte>([9, 8, 7]),
        AttrUri = new Uri("https://example.test/api?a=1&b=2", UriKind.Absolute),
        AttrVersion = new Version(10, 2, 3, 4),
        NullableAttrChar = 'Z',
        NullableAttrTime = new TimeOnly(9, 15, 0),
        NullableAttrHalf = null,

        ElemChar = '\u2603',
        ElemCharZero = '\0',
        ElemHalf = (Half)(-12.25f),
        ElemHalfZero = Half.Zero,
        ElemHalfPosInf = Half.PositiveInfinity,
        ElemHalfNegInf = Half.NegativeInfinity,
        ElemHalfNaN = Half.NaN,
        ElemHalfNegZero = Half.NegativeZero,
        ElemInt128 = Int128.MinValue + 7,
        ElemInt128Zero = Int128.Zero,
        ElemUInt128 = UInt128.MaxValue - 7,
        ElemUInt128Zero = UInt128.Zero,
        ElemDate = new DateOnly(1999, 1, 31),
        ElemDateDefault = default,
        ElemTime = new TimeOnly(23, 59, 59, 999, 999),
        ElemTimeDefault = default,
        ElemHex = new XmlHexBinary(new byte[] { 0x00, 0xAB, 0xCD, 0xEF }),
        ElemHexEmpty = new XmlHexBinary(Array.Empty<byte>()),
        ElemMem = new Memory<byte>([10, 20, 30, 40]),
        ElemMemEmptyArray = new Memory<byte>(Array.Empty<byte>()),
        ElemMemDefault = default,
        ElemRom = new ReadOnlyMemory<byte>([99, 100, 101]),
        ElemRomEmptyArray = new ReadOnlyMemory<byte>(Array.Empty<byte>()),
        ElemRomDefault = default,
        ElemUri = new Uri("/relative/path?x=1&y=two", UriKind.Relative),
        ElemUriEmpty = new Uri(string.Empty, UriKind.Relative),
        ElemUriNil = null,
        ElemVersion = new Version(1, 0),
        ElemVersionNil = null,

        NullableCharPresent = 'A',
        NullableCharNil = null,
        NullableHalfPresent = (Half)1.25f,
        NullableInt128Nil = null,
        NullableUInt128Present = (UInt128)42,
        NullableDatePresent = new DateOnly(2025, 6, 15),
        NullableTimeNil = null,
        NullableHexPresent = new XmlHexBinary(new byte[] { 0xCA, 0xFE }),
        NullableMemPresent = new Memory<byte>([7, 7, 7]),
        NullableRomNil = null,

        HalfArray = [(Half)0.5f, Half.PositiveInfinity, Half.NegativeInfinity],
        DateList = [new DateOnly(2020, 2, 29), new DateOnly(2026, 1, 1)],
        UriArray = [new Uri("urn:corexml:test", UriKind.Absolute), null, new Uri(string.Empty, UriKind.Relative), new Uri("rel/item?a=1&b=2", UriKind.Relative)],
        VersionList = [new Version(2, 1, 0), null, new Version(3, 4)],
        HexList = [new XmlHexBinary(new byte[] { 0x01, 0x02 }), new XmlHexBinary(Array.Empty<byte>())],
        MemArray = [new Memory<byte>([11, 22]), new Memory<byte>(Array.Empty<byte>())],
        RomList = [new ReadOnlyMemory<byte>([33, 44]), new ReadOnlyMemory<byte>(Array.Empty<byte>())],
        UnwrappedUris = [new Uri("urn:one", UriKind.Absolute), null, new Uri(string.Empty, UriKind.Relative), new Uri("two&three", UriKind.Relative)],
        UnwrappedHexes = [new XmlHexBinary(new byte[] { 0xAB }), new XmlHexBinary(Array.Empty<byte>())],
    };

    [Theory]
    [InlineData(XmlIgnoreCondition.Never, false)]
    [InlineData(XmlIgnoreCondition.WhenWritingNull, false)]
    [InlineData(XmlIgnoreCondition.WhenWritingDefault, false)]
    [InlineData(XmlIgnoreCondition.Never, true)]
    [InlineData(XmlIgnoreCondition.WhenWritingNull, true)]
    [InlineData(XmlIgnoreCondition.WhenWritingDefault, true)]
    public void All11ExtendedScalars_FullParity_AcrossFastPathCoreAndMetadata(XmlIgnoreCondition ignoreCondition, bool indented)
    {
        var reflOpts = new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented };
        var fastCtx = new SgExtendedScalarsFastContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });
        var metaCtx = new SgExtendedScalarsMetadataContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });

        SgExtendedScalarsEnvelope sample = CreateSampleEnvelope();
        string reflXml = S.Serialize(sample, reflOpts);
        string metaXml = S.Serialize(sample, metaCtx);
        Assert.Equal(reflXml, metaXml);

        // 1. Direct UTF-8 byte[] fast path
        Assert.True(fastCtx.TrySerialize(typeof(SgExtendedScalarsEnvelope), sample, out byte[]? fastBytes));
        Assert.NotNull(fastBytes);
        Assert.Equal(reflXml, Encoding.UTF8.GetString(fastBytes));

        // 2. Direct IBufferWriter<byte> fast path
        var abw = new ArrayBufferWriter<byte>();
        Assert.True(fastCtx.TrySerialize(typeof(SgExtendedScalarsEnvelope), sample, abw));
        Assert.Equal(fastBytes, abw.WrittenSpan.ToArray());

        // 3. Direct Stream fast path
        using (var ms = new MemoryStream())
        {
            Assert.True(fastCtx.TrySerialize(typeof(SgExtendedScalarsEnvelope), sample, ms));
            Assert.Equal(fastBytes, ms.ToArray());
        }

        // 4. Direct ToString fast path
        Assert.True(fastCtx.TrySerializeToString(typeof(SgExtendedScalarsEnvelope), sample, out string? fastStr));
        Assert.Equal(reflXml, fastStr);

        // 5. Direct UTF-8 ReadOnlySpan<byte> fast read
        Assert.True(fastCtx.TryDeserialize(typeof(SgExtendedScalarsEnvelope), fastBytes, out object? fastObj));
        AssertEnvelopeEqual(sample, Assert.IsType<SgExtendedScalarsEnvelope>(fastObj), ignoreCondition);

        // 6. Direct CoreXmlWriter & CoreXmlReader fast paths (non-indented for CoreXmlWriter)
        if (!indented)
        {
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            {
                Assert.True(fastCtx.TrySerialize(typeof(SgExtendedScalarsEnvelope), sample, cw));
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            Assert.Equal(reflXml, cwXml);

            using var cr = fastCtx.Options.CreateReader(new StringReader(cwXml));
            cr.MoveToContent();
            Assert.True(fastCtx.TryDeserialize(typeof(SgExtendedScalarsEnvelope), cr, out object? coreObj));
            AssertEnvelopeEqual(sample, Assert.IsType<SgExtendedScalarsEnvelope>(coreObj), ignoreCondition);
        }

        if (ignoreCondition == XmlIgnoreCondition.WhenWritingDefault)
        {
            Assert.DoesNotContain("<ElemCharZero", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<ElemHalfZero", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<ElemHalfNegZero", reflXml, StringComparison.Ordinal);
            Assert.Contains("<ElemHalfNaN>NaN</ElemHalfNaN>", reflXml, StringComparison.Ordinal);
            Assert.Contains("<ElemHalfPosInf>INF</ElemHalfPosInf>", reflXml, StringComparison.Ordinal);
            Assert.Contains("<ElemHalfNegInf>-INF</ElemHalfNegInf>", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<ElemInt128Zero", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<ElemUInt128Zero", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<ElemDateDefault", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<ElemTimeDefault", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<ElemHexEmpty", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<ElemMemDefault", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<ElemRomDefault", reflXml, StringComparison.Ordinal);
            Assert.Contains("<ElemMemEmptyArray />", reflXml, StringComparison.Ordinal);
            Assert.Contains("<ElemRomEmptyArray />", reflXml, StringComparison.Ordinal);
        }
    }

    private static void AssertEnvelopeEqual(SgExtendedScalarsEnvelope expected, SgExtendedScalarsEnvelope actual, XmlIgnoreCondition ignoreCondition)
    {
        Assert.Equal(expected.AttrChar, actual.AttrChar);
        Assert.Equal(expected.AttrHalf, actual.AttrHalf);
        Assert.Equal(expected.AttrInt128, actual.AttrInt128);
        Assert.Equal(expected.AttrUInt128, actual.AttrUInt128);
        Assert.Equal(expected.AttrDate, actual.AttrDate);
        Assert.Equal(expected.AttrTime, actual.AttrTime);
        Assert.Equal(expected.AttrHex, actual.AttrHex);
        Assert.Equal(expected.AttrMem.ToArray(), actual.AttrMem.ToArray());
        Assert.Equal(expected.AttrRom.ToArray(), actual.AttrRom.ToArray());
        Assert.Equal(expected.AttrUri, actual.AttrUri);
        Assert.Equal(expected.AttrVersion, actual.AttrVersion);
        Assert.Equal(expected.NullableAttrChar, actual.NullableAttrChar);
        Assert.Equal(expected.NullableAttrTime, actual.NullableAttrTime);
        Assert.Null(actual.NullableAttrHalf);

        Assert.Equal(expected.ElemChar, actual.ElemChar);
        Assert.Equal(expected.ElemHalf, actual.ElemHalf);
        Assert.True(Half.IsPositiveInfinity(actual.ElemHalfPosInf));
        Assert.True(Half.IsNegativeInfinity(actual.ElemHalfNegInf));
        Assert.True(Half.IsNaN(actual.ElemHalfNaN));
        Assert.Equal(Half.Zero, actual.ElemHalfNegZero);
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Assert.True(Half.IsNegative(actual.ElemHalfNegZero));
        Assert.Equal(expected.ElemInt128, actual.ElemInt128);
        Assert.Equal(expected.ElemUInt128, actual.ElemUInt128);
        Assert.Equal(expected.ElemDate, actual.ElemDate);
        Assert.Equal(expected.ElemTime, actual.ElemTime);
        Assert.Equal(expected.ElemHex, actual.ElemHex);
        Assert.Empty(actual.ElemHexEmpty.Bytes.ToArray());
        Assert.Equal(expected.ElemMem.ToArray(), actual.ElemMem.ToArray());
        Assert.Empty(actual.ElemMemEmptyArray.ToArray());
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Assert.False(actual.ElemMemEmptyArray.Equals(default));
        Assert.Equal(expected.ElemRom.ToArray(), actual.ElemRom.ToArray());
        Assert.Empty(actual.ElemRomEmptyArray.ToArray());
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Assert.False(actual.ElemRomEmptyArray.Equals(default));
        Assert.Equal(expected.ElemUri, actual.ElemUri);
        Assert.Equal(expected.ElemUriEmpty, actual.ElemUriEmpty);
        Assert.Null(actual.ElemUriNil);
        Assert.Equal(expected.ElemVersion, actual.ElemVersion);
        Assert.Null(actual.ElemVersionNil);

        Assert.Equal(expected.NullableCharPresent, actual.NullableCharPresent);
        Assert.Null(actual.NullableCharNil);
        Assert.Equal(expected.NullableHalfPresent, actual.NullableHalfPresent);
        Assert.Null(actual.NullableInt128Nil);
        Assert.Equal(expected.NullableUInt128Present, actual.NullableUInt128Present);
        Assert.Equal(expected.NullableDatePresent, actual.NullableDatePresent);
        Assert.Null(actual.NullableTimeNil);
        Assert.Equal(expected.NullableHexPresent, actual.NullableHexPresent);
        Assert.Equal(expected.NullableMemPresent!.Value.ToArray(), actual.NullableMemPresent!.Value.ToArray());
        Assert.Null(actual.NullableRomNil);

        Assert.Equal(expected.HalfArray, actual.HalfArray);
        Assert.Equal(expected.DateList, actual.DateList);
        Assert.Equal(expected.UriArray, actual.UriArray);
        Assert.Equal(expected.VersionList, actual.VersionList);
        Assert.Equal(expected.HexList, actual.HexList);
        Assert.Equal(2, actual.MemArray!.Length);
        Assert.Equal(expected.MemArray![0].ToArray(), actual.MemArray[0].ToArray());
        Assert.Empty(actual.MemArray[1].ToArray());
        Assert.Equal(2, actual.RomList!.Count);
        Assert.Equal(expected.RomList![0].ToArray(), actual.RomList[0].ToArray());
        Assert.Empty(actual.RomList[1].ToArray());
        Assert.Equal(expected.UnwrappedUris, actual.UnwrappedUris);
        Assert.Equal(expected.UnwrappedHexes, actual.UnwrappedHexes);
    }

    [Fact]
    public void PropertyLevelWhenWritingNull_UriAndVersion_MatchReflectionOnFastWriteAndCoreWriter()
    {
        var model = new SgPropertyIgnoreUriVerModel { OptionalUri = null, OptionalVersion = null, AlwaysEmitUri = null };
        var ctx = SgExtendedScalarsFastContext.Default;
        string expected = S.Serialize(model);

        Assert.True(ctx.TrySerialize(typeof(SgPropertyIgnoreUriVerModel), model, out byte[]? fastBytes));
        Assert.Equal(expected, Encoding.UTF8.GetString(fastBytes!));
        Assert.DoesNotContain("OptionalUri", expected, StringComparison.Ordinal);
        Assert.DoesNotContain("OptionalVersion", expected, StringComparison.Ordinal);
        Assert.Contains("AlwaysEmitUri", expected, StringComparison.Ordinal);

        using var ms = new MemoryStream();
        using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(ms))
        {
            Assert.True(ctx.TrySerialize(typeof(SgPropertyIgnoreUriVerModel), model, cw));
            cw.Flush();
        }
        Assert.Equal(expected, Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Fact]
    public void EmptySelfClosingAndTimeOnlyEdgeCases_EngageFastReadWithParity()
    {
        var ctx = SgExtendedScalarsFastContext.Default;
        const string emptyXml = "<SgEmptyScalarModel><U /><H /><M /><R /></SgEmptyScalarModel>";

        Assert.True(ctx.TryDeserialize(typeof(SgEmptyScalarModel), Encoding.UTF8.GetBytes(emptyXml), out object? fastObj));
        var fast = Assert.IsType<SgEmptyScalarModel>(fastObj);
        Assert.Equal(new Uri(string.Empty, UriKind.Relative), fast.U);
        Assert.True(fast.H.Bytes.IsEmpty);
        Assert.True(fast.M.IsEmpty);
        Assert.False(fast.M.Equals(default));
        Assert.True(fast.R.IsEmpty);
        Assert.False(fast.R.Equals(default));

        using (var cr = ctx.Options.CreateReader(new StringReader(emptyXml)))
        {
            cr.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(SgEmptyScalarModel), cr, out object? coreObj));
            var core = Assert.IsType<SgEmptyScalarModel>(coreObj);
            Assert.Equal(new Uri(string.Empty, UriKind.Relative), core.U);
            Assert.True(core.H.Bytes.IsEmpty);
            Assert.True(core.M.IsEmpty);
            Assert.False(core.M.Equals(default));
            Assert.True(core.R.IsEmpty);
            Assert.False(core.R.Equals(default));
        }

        // Write back should re-emit self-closing empty tags.
        Assert.True(ctx.TrySerialize(typeof(SgEmptyScalarModel), fast, out byte[]? rewritten));
        Assert.Equal(emptyXml, Encoding.UTF8.GetString(rewritten!));
        Assert.Equal(S.Serialize(fast), Encoding.UTF8.GetString(rewritten!));

        // TimeOnly 24:00:00 and character-entity edge cases.
        byte[] timeXml = "<SgTimeOnlyEdgeModel t=\"24:00:00\"><EndOfDay>24:00:00</EndOfDay><EndOfDayFractional>24:00:00.0000000</EndOfDayFractional><ShortFraction>08:09:10.5&#x30;</ShortFraction></SgTimeOnlyEdgeModel>"u8.ToArray();
        Assert.True(ctx.TryDeserialize(typeof(SgTimeOnlyEdgeModel), timeXml, out object? timeObj));
        var tDoc = Assert.IsType<SgTimeOnlyEdgeModel>(timeObj);
        Assert.Equal(TimeOnly.MinValue, tDoc.AttrTime);
        Assert.Equal(TimeOnly.MinValue, tDoc.EndOfDay);
        Assert.Equal(TimeOnly.MinValue, tDoc.EndOfDayFractional);
        Assert.Equal(new TimeOnly(8, 9, 10, 500), tDoc.ShortFraction);
    }

    [Fact]
    public void UriEscapingAndInvalidCharacters_MatchReflectionAcrossFastWriteAndCoreWriter()
    {
        var ctx = SgExtendedScalarsFastContext.Default;

        var escaped = new SgUriEscapingModel
        {
            Attr = new Uri("https://example.test/q?a=1&b=\"2\"&c='3'&d=<x>", UriKind.Absolute),
            Elem = new Uri("path?a=1&b=<tag>&c=>&d=\"q\"", UriKind.Relative),
        };
        string reflXml = S.Serialize(escaped);
        Assert.True(ctx.TrySerialize(typeof(SgUriEscapingModel), escaped, out byte[]? fastBytes));
        Assert.Equal(reflXml, Encoding.UTF8.GetString(fastBytes!));

        using (var ms = new MemoryStream())
        {
            using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(ms))
            {
                Assert.True(ctx.TrySerialize(typeof(SgUriEscapingModel), escaped, cw));
                cw.Flush();
            }
            Assert.Equal(reflXml, Encoding.UTF8.GetString(ms.ToArray()));
        }

        Assert.True(ctx.TryDeserialize(typeof(SgUriEscapingModel), fastBytes!, out object? backObj));
        var back = Assert.IsType<SgUriEscapingModel>(backObj);
        Assert.Equal(escaped.Attr, back.Attr);
        Assert.Equal(escaped.Elem, back.Elem);

        // Invalid XML control character & unpaired surrogate in Uri element and attribute.
        foreach (SgUriEscapingModel bad in new[]
        {
            new SgUriEscapingModel { Elem = new Uri("a\u0001b", UriKind.Relative) },
            new SgUriEscapingModel { Attr = new Uri("a\u0001b", UriKind.Relative) },
            new SgUriEscapingModel { Elem = new Uri("a\uD800b", UriKind.Relative) },
            new SgUriEscapingModel { Attr = new Uri("a\uD800b", UriKind.Relative) },
        })
        {
            var reflEx = Assert.Throws<ArgumentException>(() => S.SerializeToUtf8Bytes(bad));
            var fastEx = Assert.Throws<ArgumentException>(() => ctx.TrySerialize(typeof(SgUriEscapingModel), bad, out _));
            Assert.Equal(reflEx.Message, fastEx.Message);
            Assert.Equal(reflEx.ParamName, fastEx.ParamName);

            using var cwStream = new MemoryStream();
            using CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwStream);
            var cwEx = Assert.Throws<ArgumentException>(() => ctx.TrySerialize(typeof(SgUriEscapingModel), bad, cw));
            Assert.Equal(reflEx.Message, cwEx.Message);
            Assert.Equal(reflEx.ParamName, cwEx.ParamName);
        }
    }

    [Fact]
    public void XmlText_ExtendedScalars_RoundTripAndEmptyNullableThrowParity()
    {
        var ctx = SgExtendedScalarsFastContext.Default;

        // Non-nullable [XmlText] round-trips (fast UTF-8 & CoreWriter/CoreReader).
        var hexNode = new SgTextHexNode { Ver = new Version(4, 2, 0), Payload = new XmlHexBinary(new byte[] { 0xFE, 0xED, 0xFA, 0xCE }) };
        AssertFastAndCoreTextRoundTrip(ctx, hexNode, (a, b) => a.Ver == b.Ver && a.Payload.Equals(b.Payload));

        var uriNode = new SgTextUriNode { Link = new Uri("https://example.test/x?a=1&b=2", UriKind.Absolute) };
        AssertFastAndCoreTextRoundTrip(ctx, uriNode, (a, b) => a.Link == b.Link);

        var memNode = new SgTextMemNode { Payload = new Memory<byte>([1, 2, 3, 4]) };
        AssertFastAndCoreTextRoundTrip(ctx, memNode, (a, b) => a.Payload.Span.SequenceEqual(b.Payload.Span));

        var romNode = new SgTextRomNode { Payload = new ReadOnlyMemory<byte>([5, 6, 7]) };
        AssertFastAndCoreTextRoundTrip(ctx, romNode, (a, b) => a.Payload.Span.SequenceEqual(b.Payload.Span));

        // Non-nullable empty [XmlText] emits <Node></Node> on both FastWrite and CoreWriter.
        foreach (object emptyNonNull in new object[]
        {
            new SgTextHexNode { Payload = new XmlHexBinary(Array.Empty<byte>()) },
            new SgTextMemNode { Payload = new Memory<byte>(Array.Empty<byte>()) },
            new SgTextRomNode { Payload = new ReadOnlyMemory<byte>(Array.Empty<byte>()) },
            new SgTextUriNode { Link = new Uri(string.Empty, UriKind.Relative) },
        })
        {
            string expected = S.Serialize(emptyNonNull, emptyNonNull.GetType());
            Assert.Contains("></", expected, StringComparison.Ordinal);

            Assert.True(ctx.TrySerialize(emptyNonNull.GetType(), emptyNonNull, out byte[]? fastBytes));
            Assert.Equal(expected, Encoding.UTF8.GetString(fastBytes!));

            using var ms = new MemoryStream();
            using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(ms))
            {
                Assert.True(ctx.TrySerialize(emptyNonNull.GetType(), emptyNonNull, cw));
                cw.Flush();
            }
            Assert.Equal(expected, Encoding.UTF8.GetString(ms.ToArray()));
        }

        // Nullable [XmlText] non-empty round-trip + null self-closing + empty value throws exact XmlProcessingException.
        var presentNullableHex = new SgNullableTextHexNode { Payload = new XmlHexBinary(new byte[] { 0xAB, 0xCD }) };
        AssertFastAndCoreTextRoundTrip(ctx, presentNullableHex, (a, b) => a.Payload.Equals(b.Payload));

        var presentNullableMem = new SgNullableTextMemNode { Payload = new Memory<byte>([9, 8, 7]) };
        AssertFastAndCoreTextRoundTrip(ctx, presentNullableMem, (a, b) => a.Payload!.Value.Span.SequenceEqual(b.Payload!.Value.Span));

        var presentNullableRom = new SgNullableTextRomNode { Payload = new ReadOnlyMemory<byte>([4, 5]) };
        AssertFastAndCoreTextRoundTrip(ctx, presentNullableRom, (a, b) => a.Payload!.Value.Span.SequenceEqual(b.Payload!.Value.Span));

        foreach (object nullText in new object[]
        {
            new SgNullableTextHexNode { Payload = null },
            new SgNullableTextMemNode { Payload = null },
            new SgNullableTextRomNode { Payload = null },
        })
        {
            string expected = S.Serialize(nullText, nullText.GetType());
            Assert.True(ctx.TrySerialize(nullText.GetType(), nullText, out byte[]? fastBytes));
            Assert.Equal(expected, Encoding.UTF8.GetString(fastBytes!));
        }

        foreach (object emptyNullable in new object[]
        {
            new SgNullableTextHexNode { Payload = new XmlHexBinary(Array.Empty<byte>()) },
            new SgNullableTextMemNode { Payload = new Memory<byte>(Array.Empty<byte>()) },
            new SgNullableTextRomNode { Payload = new ReadOnlyMemory<byte>(Array.Empty<byte>()) },
        })
        {
            var reflEx = Assert.Throws<XmlProcessingException>(() => S.Serialize(emptyNullable, emptyNullable.GetType()));
            Assert.Equal("Empty nullable text 'Payload' would read as null; use an element member.", reflEx.Message);

            var fastEx = Assert.Throws<XmlProcessingException>(() => ctx.TrySerialize(emptyNullable.GetType(), emptyNullable, out _));
            Assert.Equal(reflEx.Message, fastEx.Message);

            using var ms = new MemoryStream();
            using CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(ms);
            var cwEx = Assert.Throws<XmlProcessingException>(() => ctx.TrySerialize(emptyNullable.GetType(), emptyNullable, cw));
            Assert.Equal(reflEx.Message, cwEx.Message);
        }

        // Nullable [XmlText] read parity: <Node /> and <Node></Node> -> null; <Node> </Node> -> present empty value!
        Assert.Null(S.Deserialize<SgNullableTextMemNode>("<SgNullableTextMemNode />", ctx)!.Payload);
        const string emptyMemXml = "<SgNullableTextMemNode></SgNullableTextMemNode>";
        Assert.True(ctx.TryDeserialize(typeof(SgNullableTextMemNode), Encoding.UTF8.GetBytes(emptyMemXml), out object? emptyMemObj));
        Assert.Null(Assert.IsType<SgNullableTextMemNode>(emptyMemObj).Payload);
        using (var cr = ctx.Options.CreateReader(new StringReader(emptyMemXml)))
        {
            cr.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(SgNullableTextMemNode), cr, out object? emptyMemCoreObj));
            Assert.Null(Assert.IsType<SgNullableTextMemNode>(emptyMemCoreObj).Payload);
        }
        const string emptyRomXml = "<SgNullableTextRomNode></SgNullableTextRomNode>";
        Assert.True(ctx.TryDeserialize(typeof(SgNullableTextRomNode), Encoding.UTF8.GetBytes(emptyRomXml), out object? emptyRomObj));
        Assert.Null(Assert.IsType<SgNullableTextRomNode>(emptyRomObj).Payload);
        using (var cr = ctx.Options.CreateReader(new StringReader(emptyRomXml)))
        {
            cr.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(SgNullableTextRomNode), cr, out object? emptyRomCoreObj));
            Assert.Null(Assert.IsType<SgNullableTextRomNode>(emptyRomCoreObj).Payload);
        }

        const string spaceMemXml = "<SgNullableTextMemNode> </SgNullableTextMemNode>";
        Assert.True(ctx.TryDeserialize(typeof(SgNullableTextMemNode), Encoding.UTF8.GetBytes(spaceMemXml), out object? spaceMemObj));
        var spaceMem = Assert.IsType<SgNullableTextMemNode>(spaceMemObj);
        Assert.True(spaceMem.Payload.HasValue);
        Assert.True(spaceMem.Payload.Value.IsEmpty);

        using (var cr = ctx.Options.CreateReader(new StringReader(spaceMemXml)))
        {
            cr.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(SgNullableTextMemNode), cr, out object? spaceMemCoreObj));
            var spaceMemCore = Assert.IsType<SgNullableTextMemNode>(spaceMemCoreObj);
            Assert.True(spaceMemCore.Payload.HasValue);
            Assert.True(spaceMemCore.Payload.Value.IsEmpty);
        }

        const string spaceRomXml = "<SgNullableTextRomNode> </SgNullableTextRomNode>";
        Assert.True(ctx.TryDeserialize(typeof(SgNullableTextRomNode), Encoding.UTF8.GetBytes(spaceRomXml), out object? spaceRomObj));
        var spaceRom = Assert.IsType<SgNullableTextRomNode>(spaceRomObj);
        Assert.True(spaceRom.Payload.HasValue);
        Assert.True(spaceRom.Payload.Value.IsEmpty);

        const string spaceHexXml = "<SgNullableTextHexNode> </SgNullableTextHexNode>";
        Assert.True(ctx.TryDeserialize(typeof(SgNullableTextHexNode), Encoding.UTF8.GetBytes(spaceHexXml), out object? spaceHexObj));
        var spaceHex = Assert.IsType<SgNullableTextHexNode>(spaceHexObj);
        Assert.True(spaceHex.Payload.HasValue);
        Assert.True(spaceHex.Payload.Value.Bytes.IsEmpty);
    }

    private static void AssertFastAndCoreTextRoundTrip<T>(XmlSerializerContext ctx, T sample, Func<T, T, bool> equals)
        where T : class
    {
        string expected = S.Serialize(sample);
        Assert.True(ctx.TrySerialize(typeof(T), sample, out byte[]? fastBytes));
        Assert.Equal(expected, Encoding.UTF8.GetString(fastBytes!));

        Assert.True(ctx.TryDeserialize(typeof(T), fastBytes!, out object? fastBack));
        Assert.True(equals(sample, Assert.IsType<T>(fastBack)));

        using var ms = new MemoryStream();
        using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(ms))
        {
            Assert.True(ctx.TrySerialize(typeof(T), sample, cw));
            cw.Flush();
        }
        Assert.Equal(expected, Encoding.UTF8.GetString(ms.ToArray()));

        using var cr = ctx.Options.CreateReader(new StringReader(expected));
        cr.MoveToContent();
        Assert.True(ctx.TryDeserialize(typeof(T), cr, out object? coreBack));
        Assert.True(equals(sample, Assert.IsType<T>(coreBack)));
    }

    [Fact]
    public void InvalidLexicalValuesAndControlBytes_DeclineFastReadWithExactExceptionParity()
    {
        var ctx = SgExtendedScalarsFastContext.Default;
        (byte[] Xml, Type ExpectedException)[] cases =
        [
            ("<SgInvalidTargetModel><C>999999</C></SgInvalidTargetModel>"u8.ToArray(), typeof(OverflowException)),
            ("<SgInvalidTargetModel><C>+65</C></SgInvalidTargetModel>"u8.ToArray(), typeof(FormatException)),
            ("<SgInvalidTargetModel><H>not-a-half</H></SgInvalidTargetModel>"u8.ToArray(), typeof(FormatException)),
            ("<SgInvalidTargetModel><H>+INF</H></SgInvalidTargetModel>"u8.ToArray(), typeof(FormatException)),
            ("<SgInvalidTargetModel><I>abc</I></SgInvalidTargetModel>"u8.ToArray(), typeof(FormatException)),
            ("<SgInvalidTargetModel><U>-1</U></SgInvalidTargetModel>"u8.ToArray(), typeof(OverflowException)),
            ("<SgInvalidTargetModel><D>2026-13-45</D></SgInvalidTargetModel>"u8.ToArray(), typeof(FormatException)),
            ("<SgInvalidTargetModel><T>25:00:00</T></SgInvalidTargetModel>"u8.ToArray(), typeof(FormatException)),
            ("<SgInvalidTargetModel><L>http://[::1</L></SgInvalidTargetModel>"u8.ToArray(), typeof(UriFormatException)),
            ("<SgInvalidTargetModel><V>1</V></SgInvalidTargetModel>"u8.ToArray(), typeof(ArgumentException)),
            ("<SgInvalidTargetModel><V>1.2.3.4.5</V></SgInvalidTargetModel>"u8.ToArray(), typeof(ArgumentException)),
            ("<SgInvalidTargetModel><V>1.abc</V></SgInvalidTargetModel>"u8.ToArray(), typeof(FormatException)),
            ("<SgInvalidTargetModel><X>ABC</X></SgInvalidTargetModel>"u8.ToArray(), typeof(FormatException)),
            ("<SgInvalidTargetModel><X>ZZZZ</X></SgInvalidTargetModel>"u8.ToArray(), typeof(FormatException)),
            ("<SgInvalidTargetModel><M>not!base64</M></SgInvalidTargetModel>"u8.ToArray(), typeof(FormatException)),
            ("<SgInvalidTargetModel><R>A===</R></SgInvalidTargetModel>"u8.ToArray(), typeof(FormatException)),
            ([.."<SgInvalidTargetModel><H>1.5"u8, 0x00, .."</H></SgInvalidTargetModel>"u8], typeof(XmlProcessingException)),
            ([.."<SgInvalidTargetModel><I>"u8, 0x0B, .."42</I></SgInvalidTargetModel>"u8], typeof(XmlProcessingException)),
            ([.."<SgInvalidTargetModel><U>7"u8, 0x0C, .."</U></SgInvalidTargetModel>"u8], typeof(XmlProcessingException)),
        ];

        foreach ((byte[] xml, Type expectedException) in cases)
        {
            Assert.False(ctx.TryDeserialize(typeof(SgInvalidTargetModel), xml, out _));
            Exception reflEx = Assert.Throws(expectedException, () => S.Deserialize<SgInvalidTargetModel>(xml));
            Exception sgEx = Assert.Throws(expectedException, () => S.Deserialize<SgInvalidTargetModel>(xml, ctx));
            Assert.Equal(reflEx.GetType(), sgEx.GetType());
        }
    }

    [Fact]
    public async Task PipeWriter_SmallFastPathAndLargeVariableLengthStreaming_RoundTripCleanly()
    {
        var ctx = SgExtendedScalarsFastContext.Default;

        // 1. Small flat model engages fast TrySerializeAsync on PipeWriter.
        var small = new SgPipeVarLenModel
        {
            AttrUri = new Uri("https://example.test/small", UriKind.Absolute),
            ElemUri = new Uri("/rel/small", UriKind.Relative),
            Hex = new XmlHexBinary(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }),
            Mem = new Memory<byte>([1, 2, 3, 4]),
            Rom = new ReadOnlyMemory<byte>([5, 6, 7, 8]),
        };
        var smallPipe = new Pipe();
        Assert.True(ctx.TrySerializeAsync(typeof(SgPipeVarLenModel), small, smallPipe.Writer, CancellationToken.None, out Task? smallTask));
        await smallTask!;
        await smallPipe.Writer.CompleteAsync();
        var smallBack = await S.DeserializeAsync<SgPipeVarLenModel>(smallPipe.Reader, ctx);
        await smallPipe.Reader.CompleteAsync();
        Assert.NotNull(smallBack);
        Assert.Equal(small.AttrUri, smallBack!.AttrUri);
        Assert.Equal(small.ElemUri, smallBack.ElemUri);
        Assert.Equal(small.Hex, smallBack.Hex);
        Assert.Equal(small.Mem.ToArray(), smallBack.Mem.ToArray());
        Assert.Equal(small.Rom.ToArray(), smallBack.Rom.ToArray());

        // 2. Oversized variable-length extended scalars (element & attribute) decline small-pipe shortcut cleanly
        //    and round-trip cleanly via SerializeAsync / DeserializeAsync.
        byte[] largeHex = new byte[2500];
        byte[] largeMem = new byte[4000];
        byte[] largeRom = new byte[4000];
        for (int i = 0; i < largeHex.Length; i++) largeHex[i] = (byte)(i * 17 + 3);
        for (int i = 0; i < largeMem.Length; i++) largeMem[i] = (byte)(i * 31 + 7);
        for (int i = 0; i < largeRom.Length; i++) largeRom[i] = (byte)(i * 13 + 11);

        SgPipeVarLenModel[] largeCases =
        [
            new SgPipeVarLenModel { ElemUri = new Uri("https://example.test/?" + new string('q', 4500), UriKind.Absolute) },
            new SgPipeVarLenModel { AttrUri = new Uri("https://example.test/?" + new string('a', 4500), UriKind.Absolute) },
            new SgPipeVarLenModel { Hex = new XmlHexBinary(largeHex) },
            new SgPipeVarLenModel { Mem = new Memory<byte>(largeMem) },
            new SgPipeVarLenModel { Rom = new ReadOnlyMemory<byte>(largeRom) },
        ];

        foreach (SgPipeVarLenModel large in largeCases)
        {
            var probePipe = new Pipe();
            Assert.False(ctx.TrySerializeAsync(typeof(SgPipeVarLenModel), large, probePipe.Writer, CancellationToken.None, out _));
            await probePipe.Writer.CompleteAsync();
            await probePipe.Reader.CompleteAsync();

            string expected = S.Serialize(large);
            var streamPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 1024, resumeWriterThreshold: 512));
            Task writeTask = Task.Run(async () =>
            {
                await S.SerializeAsync(streamPipe.Writer, large, ctx);
                await streamPipe.Writer.CompleteAsync();
            });
            var streamed = await S.DeserializeAsync<SgPipeVarLenModel>(streamPipe.Reader, ctx);
            await streamPipe.Reader.CompleteAsync();
            await writeTask;

            Assert.NotNull(streamed);
            Assert.Equal(expected, S.Serialize(streamed!, ctx));
        }

        // 3. Collection model with variable-length extended scalars streams via chunked batch PipeWriter fast path.
        var colModel = new SgPipeVarLenCollectionModel
        {
            Uris = [new Uri("https://example.test/1?a=1&b=2", UriKind.Absolute), null, new Uri(string.Empty, UriKind.Relative)],
            Hexes = [new XmlHexBinary(new byte[] { 0x01, 0x02 }), new XmlHexBinary(Array.Empty<byte>())],
            Mems = [new Memory<byte>([10, 20]), new Memory<byte>(Array.Empty<byte>())],
            Roms = [new ReadOnlyMemory<byte>([30, 40]), new ReadOnlyMemory<byte>(Array.Empty<byte>())],
        };
        string colExpected = S.Serialize(colModel);
        var colPipe = new Pipe();
        Assert.True(ctx.TrySerializeAsync(typeof(SgPipeVarLenCollectionModel), colModel, colPipe.Writer, CancellationToken.None, out Task? colTask));
        await colTask!;
        await colPipe.Writer.CompleteAsync();
        var colBack = await S.DeserializeAsync<SgPipeVarLenCollectionModel>(colPipe.Reader, ctx);
        await colPipe.Reader.CompleteAsync();
        Assert.Equal(colExpected, S.Serialize(colBack!, ctx));
    }

    [Fact]
    public void ValueTypeExtendedScalars_FastWriteToBufferWriter_ZeroAllocations()
    {
        var ctx = SgExtendedScalarsFastContext.Default;
        var sample = new SgValueExtendedScalarsModel
        {
            C = 'Z',
            H = (Half)1.5f,
            I = (Int128)9876543210,
            U = (UInt128)1234567890,
            D = new DateOnly(2026, 12, 25),
            T = new TimeOnly(12, 34, 56, 789),
            X = new XmlHexBinary(new byte[] { 0x01, 0xAB, 0xCD, 0xEF }),
            M = new Memory<byte>([1, 2, 3, 4, 5, 6]),
            R = new ReadOnlyMemory<byte>([7, 8, 9, 10]),
        };

        var writer = new ArrayBufferWriter<byte>(512);
        // Warm up JIT + static state + buffer capacity.
        for (int i = 0; i < 8; i++)
        {
            writer.Clear();
            Assert.True(ctx.TrySerialize(typeof(SgValueExtendedScalarsModel), sample, writer));
        }

        writer.Clear();
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool ok = ctx.TrySerialize(typeof(SgValueExtendedScalarsModel), sample, writer);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(ok);
        Assert.Equal(0L, allocated);
        Assert.Equal(S.Serialize(sample), Encoding.UTF8.GetString(writer.WrittenSpan));
    }
}

public sealed class SgExtendedScalarsEnvelope
{
    [XmlAttribute("ch")] public char AttrChar { get; set; }
    [XmlAttribute("half")] public Half AttrHalf { get; set; }
    [XmlAttribute("i128")] public Int128 AttrInt128 { get; set; }
    [XmlAttribute("u128")] public UInt128 AttrUInt128 { get; set; }
    [XmlAttribute("date")] public DateOnly AttrDate { get; set; }
    [XmlAttribute("time")] public TimeOnly AttrTime { get; set; }
    [XmlAttribute("hex")] public XmlHexBinary AttrHex { get; set; }
    [XmlAttribute("mem")] public Memory<byte> AttrMem { get; set; }
    [XmlAttribute("rom")] public ReadOnlyMemory<byte> AttrRom { get; set; }
    [XmlAttribute("uri")] public Uri? AttrUri { get; set; }
    [XmlAttribute("ver")] public Version? AttrVersion { get; set; }
    [XmlAttribute("nch")] public char? NullableAttrChar { get; set; }
    [XmlAttribute("ntime")] public TimeOnly? NullableAttrTime { get; set; }
    [XmlAttribute("nhalf")] public Half? NullableAttrHalf { get; set; }

    public char ElemChar { get; set; }
    public char ElemCharZero { get; set; }
    public Half ElemHalf { get; set; }
    public Half ElemHalfZero { get; set; }
    public Half ElemHalfPosInf { get; set; }
    public Half ElemHalfNegInf { get; set; }
    public Half ElemHalfNaN { get; set; }
    public Half ElemHalfNegZero { get; set; }
    public Int128 ElemInt128 { get; set; }
    public Int128 ElemInt128Zero { get; set; }
    public UInt128 ElemUInt128 { get; set; }
    public UInt128 ElemUInt128Zero { get; set; }
    public DateOnly ElemDate { get; set; }
    public DateOnly ElemDateDefault { get; set; }
    public TimeOnly ElemTime { get; set; }
    public TimeOnly ElemTimeDefault { get; set; }
    public XmlHexBinary ElemHex { get; set; }
    public XmlHexBinary ElemHexEmpty { get; set; }
    public Memory<byte> ElemMem { get; set; }
    public Memory<byte> ElemMemEmptyArray { get; set; } = new(Array.Empty<byte>());
    public Memory<byte> ElemMemDefault { get; set; }
    public ReadOnlyMemory<byte> ElemRom { get; set; }
    public ReadOnlyMemory<byte> ElemRomEmptyArray { get; set; } = new(Array.Empty<byte>());
    public ReadOnlyMemory<byte> ElemRomDefault { get; set; }
    public Uri? ElemUri { get; set; }
    public Uri? ElemUriEmpty { get; set; }
    public Uri? ElemUriNil { get; set; }
    public Version? ElemVersion { get; set; }
    public Version? ElemVersionNil { get; set; }

    public char? NullableCharPresent { get; set; }
    public char? NullableCharNil { get; set; }
    public Half? NullableHalfPresent { get; set; }
    public Int128? NullableInt128Nil { get; set; }
    public UInt128? NullableUInt128Present { get; set; }
    public DateOnly? NullableDatePresent { get; set; }
    public TimeOnly? NullableTimeNil { get; set; }
    public XmlHexBinary? NullableHexPresent { get; set; }
    public Memory<byte>? NullableMemPresent { get; set; }
    public ReadOnlyMemory<byte>? NullableRomNil { get; set; }

    public Half[]? HalfArray { get; set; }
    public List<DateOnly>? DateList { get; set; }
    public Uri?[]? UriArray { get; set; }
    public List<Version?>? VersionList { get; set; }
    public List<XmlHexBinary>? HexList { get; set; }
    public Memory<byte>[]? MemArray { get; set; }
    public List<ReadOnlyMemory<byte>>? RomList { get; set; }

    [XmlElement("UnwrappedUri", IsUnwrapped = true)]
    public List<Uri?>? UnwrappedUris { get; set; }

    [XmlElement("UnwrappedHex", IsUnwrapped = true)]
    public XmlHexBinary[]? UnwrappedHexes { get; set; }
}

public sealed class SgPropertyIgnoreUriVerModel
{
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public Uri? OptionalUri { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public Version? OptionalVersion { get; set; }

    public Uri? AlwaysEmitUri { get; set; }
}

public sealed class SgEmptyScalarModel
{
    public Uri? U { get; set; }
    public XmlHexBinary H { get; set; }
    public Memory<byte> M { get; set; }
    public ReadOnlyMemory<byte> R { get; set; }
}

public sealed class SgTimeOnlyEdgeModel
{
    [XmlAttribute("t")] public TimeOnly AttrTime { get; set; }
    public TimeOnly EndOfDay { get; set; }
    public TimeOnly EndOfDayFractional { get; set; }
    public TimeOnly ShortFraction { get; set; }
}

public sealed class SgUriEscapingModel
{
    [XmlAttribute("attr")] public Uri? Attr { get; set; }
    public Uri? Elem { get; set; }
}

public sealed class SgTextHexNode
{
    [XmlAttribute("v")] public Version? Ver { get; set; }
    [XmlText] public XmlHexBinary Payload { get; set; }
}

public sealed class SgTextUriNode
{
    [XmlText] public Uri? Link { get; set; }
}

public sealed class SgTextMemNode
{
    [XmlText] public Memory<byte> Payload { get; set; }
}

public sealed class SgTextRomNode
{
    [XmlText] public ReadOnlyMemory<byte> Payload { get; set; }
}

public sealed class SgNullableTextHexNode
{
    [XmlText] public XmlHexBinary? Payload { get; set; }
}

public sealed class SgNullableTextMemNode
{
    [XmlText] public Memory<byte>? Payload { get; set; }
}

public sealed class SgNullableTextRomNode
{
    [XmlText] public ReadOnlyMemory<byte>? Payload { get; set; }
}

public sealed class SgInvalidTargetModel
{
    public char C { get; set; }
    public Half H { get; set; }
    public Int128 I { get; set; }
    public UInt128 U { get; set; }
    public DateOnly D { get; set; }
    public TimeOnly T { get; set; }
    public Uri? L { get; set; }
    public Version? V { get; set; }
    public XmlHexBinary X { get; set; }
    public Memory<byte> M { get; set; }
    public ReadOnlyMemory<byte> R { get; set; }
}

public sealed class SgPipeVarLenModel
{
    [XmlAttribute("au")] public Uri? AttrUri { get; set; }
    public Uri? ElemUri { get; set; }
    public XmlHexBinary Hex { get; set; }
    public Memory<byte> Mem { get; set; }
    public ReadOnlyMemory<byte> Rom { get; set; }
}

public sealed class SgPipeVarLenCollectionModel
{
    public List<Uri?>? Uris { get; set; }
    public List<XmlHexBinary>? Hexes { get; set; }
    public Memory<byte>[]? Mems { get; set; }
    public List<ReadOnlyMemory<byte>>? Roms { get; set; }
}

public sealed class SgValueExtendedScalarsModel
{
    public char C { get; set; }
    public Half H { get; set; }
    public Int128 I { get; set; }
    public UInt128 U { get; set; }
    public DateOnly D { get; set; }
    public TimeOnly T { get; set; }
    public XmlHexBinary X { get; set; }
    public Memory<byte> M { get; set; }
    public ReadOnlyMemory<byte> R { get; set; }
}

[XmlSerializable(typeof(SgExtendedScalarsEnvelope))]
[XmlSerializable(typeof(SgPropertyIgnoreUriVerModel))]
[XmlSerializable(typeof(SgEmptyScalarModel))]
[XmlSerializable(typeof(SgTimeOnlyEdgeModel))]
[XmlSerializable(typeof(SgUriEscapingModel))]
[XmlSerializable(typeof(SgTextHexNode))]
[XmlSerializable(typeof(SgTextUriNode))]
[XmlSerializable(typeof(SgTextMemNode))]
[XmlSerializable(typeof(SgTextRomNode))]
[XmlSerializable(typeof(SgNullableTextHexNode))]
[XmlSerializable(typeof(SgNullableTextMemNode))]
[XmlSerializable(typeof(SgNullableTextRomNode))]
[XmlSerializable(typeof(SgInvalidTargetModel))]
[XmlSerializable(typeof(SgPipeVarLenModel))]
[XmlSerializable(typeof(SgPipeVarLenCollectionModel))]
[XmlSerializable(typeof(SgValueExtendedScalarsModel))]
public partial class SgExtendedScalarsFastContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(SgExtendedScalarsEnvelope))]
public partial class SgExtendedScalarsMetadataContext : XmlSerializerContext;
