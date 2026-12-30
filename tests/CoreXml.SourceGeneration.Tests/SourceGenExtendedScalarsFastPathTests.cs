using System.Buffers;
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

public sealed partial class SourceGenExtendedScalarsFastPathTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> s_references = CoreXml.TestSupport.RoslynTestReferences.Full;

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
        genDiags.Where(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeEmpty();

        var result = driver.GetRunResult().Results.ShouldHaveSingleItem();
        result.Exception.ShouldBeNull();
        string generated = string.Concat(result.GeneratedSources.Select(s => s.SourceText.ToString()));

        var compileErrors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        compileErrors.ShouldBeEmpty();
        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        emit.Success.ShouldBeTrue(string.Join("\n", emit.Diagnostics));
        return (output, generated);
    }

    [Test]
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

        generated.ShouldContain("public override bool TrySerialize(",Shouldly.Case.Sensitive);
        generated.ShouldContain("public override bool TryDeserialize(",Shouldly.Case.Sensitive);
        generated.ShouldContain("sb.WriteFormat(",Shouldly.Case.Sensitive);
        generated.ShouldContain("sb.WriteHex(",Shouldly.Case.Sensitive);
        generated.ShouldContain("sb.WriteBase64(",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadChar",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadHalf",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadInt128",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadUInt128",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadDateOnly",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadTimeOnly",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadHexBinary",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadMemoryByte",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadReadOnlyMemoryByte",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadVersion",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.TryParseUri",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.ParseChar",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.ParseHalf",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.ParseInt128",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.ParseUInt128",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.ParseDateOnly",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.ParseTimeOnly",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.ParseHexBinary",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.ParseMemoryByte",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.ParseReadOnlyMemoryByte",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.ParseUri",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.ParseVersion",Shouldly.Case.Sensitive);
        generated.ShouldContain("__FormatCore_Half",Shouldly.Case.Sensitive);
        generated.ShouldContain("__FormatCore_HexBinary",Shouldly.Case.Sensitive);
        generated.ShouldContain("__FormatCore_Base64Memory",Shouldly.Case.Sensitive);
        generated.ShouldContain("AppendEscapedAttr",Shouldly.Case.Sensitive);

        generated.ShouldNotContain("CoreXmlFastHelper.WriteFormattedElement",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.WriteFormattedAttribute",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.WriteTextFormatted",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.ReadElementScalar",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.ParseScalar",Shouldly.Case.Sensitive);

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

    [Test]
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
        SyntaxNode generatedRoot = CSharpSyntaxTree.ParseText(generated).GetRoot();
        var helper = generatedRoot.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>()
            .Where(m => string.Equals(m.Identifier.ValueText, "AppendEscapedAttr", StringComparison.Ordinal))
            .ShouldHaveSingleItem();
        helper.Modifiers.Any(m => m.IsKind(SyntaxKind.PrivateKeyword)).ShouldBeTrue();
        helper.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)).ShouldBeTrue();
        helper.ReturnType.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.PredefinedTypeSyntax>().Keyword.IsKind(SyntaxKind.VoidKeyword).ShouldBeTrue();
        generatedRoot.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>()
            .Any(inv => string.Equals(inv.Expression.ToString(), "AppendEscapedAttr", StringComparison.Ordinal) &&
                        inv.ArgumentList.Arguments.Count >= 1 &&
                        inv.ArgumentList.Arguments[0].RefKindKeyword.IsKind(SyntaxKind.RefKeyword) &&
                        string.Equals(inv.ArgumentList.Arguments[0].Expression.ToString(), "sb", StringComparison.Ordinal))
            .ShouldBeTrue();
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
    [TestCase(XmlIgnoreCondition.Never,false)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull,false)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault,false)]
    [TestCase(XmlIgnoreCondition.Never,true)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull,true)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault,true)]
    public void All11ExtendedScalars_FullParity_AcrossFastPathCoreAndMetadata(XmlIgnoreCondition ignoreCondition, bool indented)
    {
        var reflOpts = new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented };
        var fastCtx = new SgExtendedScalarsFastContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });
        var metaCtx = new SgExtendedScalarsMetadataContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });

        SgExtendedScalarsEnvelope sample = CreateSampleEnvelope();
        string reflXml = S.Serialize(sample, reflOpts);
        string metaXml = S.Serialize(sample, metaCtx);
        metaXml.ShouldBe(reflXml);

        // 1. Direct UTF-8 byte[] fast path
        fastCtx.TrySerialize(typeof(SgExtendedScalarsEnvelope), sample, out byte[]? fastBytes).ShouldBeTrue();
        fastBytes.ShouldNotBeNull();
        Encoding.UTF8.GetString(fastBytes).ShouldBe(reflXml);

        // 2. Direct IBufferWriter<byte> fast path
        var abw = new ArrayBufferWriter<byte>();
        fastCtx.TrySerialize(typeof(SgExtendedScalarsEnvelope), sample, abw).ShouldBeTrue();
        abw.WrittenSpan.ToArray().ShouldBe(fastBytes);

        // 3. Direct Stream fast path
        using (var ms = new MemoryStream())
        {
            fastCtx.TrySerialize(typeof(SgExtendedScalarsEnvelope), sample, ms).ShouldBeTrue();
            ms.ToArray().ShouldBe(fastBytes);
        }

        // 4. Direct ToString fast path
        fastCtx.TrySerializeToString(typeof(SgExtendedScalarsEnvelope), sample, out string? fastStr).ShouldBeTrue();
        fastStr.ShouldBe(reflXml);

        // 5. Direct UTF-8 ReadOnlySpan<byte> fast read
        fastCtx.TryDeserialize(typeof(SgExtendedScalarsEnvelope), fastBytes, out object? fastObj).ShouldBeTrue();
        AssertEnvelopeEqual(sample, fastObj.ShouldBeOfType<SgExtendedScalarsEnvelope>(), ignoreCondition);

        // 6. Direct CoreXmlWriter & CoreXmlReader fast paths (non-indented for CoreXmlWriter)
        if (!indented)
        {
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            {
                fastCtx.TrySerialize(typeof(SgExtendedScalarsEnvelope), sample, cw).ShouldBeTrue();
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            cwXml.ShouldBe(reflXml);

            using var cr = fastCtx.Options.CreateReader(new StringReader(cwXml));
            cr.MoveToContent();
            fastCtx.TryDeserialize(typeof(SgExtendedScalarsEnvelope), cr, out object? coreObj).ShouldBeTrue();
            AssertEnvelopeEqual(sample, coreObj.ShouldBeOfType<SgExtendedScalarsEnvelope>(), ignoreCondition);
        }

        if (ignoreCondition == XmlIgnoreCondition.WhenWritingDefault)
        {
            reflXml.ShouldNotContain("<ElemCharZero",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<ElemHalfZero",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<ElemHalfNegZero",Shouldly.Case.Sensitive);
            reflXml.ShouldContain("<ElemHalfNaN>NaN</ElemHalfNaN>",Shouldly.Case.Sensitive);
            reflXml.ShouldContain("<ElemHalfPosInf>INF</ElemHalfPosInf>",Shouldly.Case.Sensitive);
            reflXml.ShouldContain("<ElemHalfNegInf>-INF</ElemHalfNegInf>",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<ElemInt128Zero",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<ElemUInt128Zero",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<ElemDateDefault",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<ElemTimeDefault",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<ElemHexEmpty",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<ElemMemDefault",Shouldly.Case.Sensitive);
            reflXml.ShouldNotContain("<ElemRomDefault",Shouldly.Case.Sensitive);
            reflXml.ShouldContain("<ElemMemEmptyArray />",Shouldly.Case.Sensitive);
            reflXml.ShouldContain("<ElemRomEmptyArray />",Shouldly.Case.Sensitive);
        }
    }

    private static void AssertEnvelopeEqual(SgExtendedScalarsEnvelope expected, SgExtendedScalarsEnvelope actual, XmlIgnoreCondition ignoreCondition)
    {
        actual.AttrChar.ShouldBe(expected.AttrChar);
        actual.AttrHalf.ShouldBe(expected.AttrHalf);
        actual.AttrInt128.ShouldBe(expected.AttrInt128);
        actual.AttrUInt128.ShouldBe(expected.AttrUInt128);
        actual.AttrDate.ShouldBe(expected.AttrDate);
        actual.AttrTime.ShouldBe(expected.AttrTime);
        actual.AttrHex.ShouldBe(expected.AttrHex);
        actual.AttrMem.ToArray().ShouldBe(expected.AttrMem.ToArray());
        actual.AttrRom.ToArray().ShouldBe(expected.AttrRom.ToArray());
        actual.AttrUri.ShouldBe(expected.AttrUri);
        actual.AttrVersion.ShouldBe(expected.AttrVersion);
        actual.NullableAttrChar.ShouldBe(expected.NullableAttrChar);
        actual.NullableAttrTime.ShouldBe(expected.NullableAttrTime);
        actual.NullableAttrHalf.ShouldBeNull();

        actual.ElemChar.ShouldBe(expected.ElemChar);
        actual.ElemHalf.ShouldBe(expected.ElemHalf);
        Half.IsPositiveInfinity(actual.ElemHalfPosInf).ShouldBeTrue();
        Half.IsNegativeInfinity(actual.ElemHalfNegInf).ShouldBeTrue();
        Half.IsNaN(actual.ElemHalfNaN).ShouldBeTrue();
        actual.ElemHalfNegZero.ShouldBe(Half.Zero);
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Half.IsNegative(actual.ElemHalfNegZero).ShouldBeTrue();
        actual.ElemInt128.ShouldBe(expected.ElemInt128);
        actual.ElemUInt128.ShouldBe(expected.ElemUInt128);
        actual.ElemDate.ShouldBe(expected.ElemDate);
        actual.ElemTime.ShouldBe(expected.ElemTime);
        actual.ElemHex.ShouldBe(expected.ElemHex);
        actual.ElemHexEmpty.Bytes.ToArray().ShouldBeEmpty();
        actual.ElemMem.ToArray().ShouldBe(expected.ElemMem.ToArray());
        actual.ElemMemEmptyArray.ToArray().ShouldBeEmpty();
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            actual.ElemMemEmptyArray.Equals(default).ShouldBeFalse();
        actual.ElemRom.ToArray().ShouldBe(expected.ElemRom.ToArray());
        actual.ElemRomEmptyArray.ToArray().ShouldBeEmpty();
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            actual.ElemRomEmptyArray.Equals(default).ShouldBeFalse();
        actual.ElemUri.ShouldBe(expected.ElemUri);
        actual.ElemUriEmpty.ShouldBe(expected.ElemUriEmpty);
        actual.ElemUriNil.ShouldBeNull();
        actual.ElemVersion.ShouldBe(expected.ElemVersion);
        actual.ElemVersionNil.ShouldBeNull();

        actual.NullableCharPresent.ShouldBe(expected.NullableCharPresent);
        actual.NullableCharNil.ShouldBeNull();
        actual.NullableHalfPresent.ShouldBe(expected.NullableHalfPresent);
        actual.NullableInt128Nil.ShouldBeNull();
        actual.NullableUInt128Present.ShouldBe(expected.NullableUInt128Present);
        actual.NullableDatePresent.ShouldBe(expected.NullableDatePresent);
        actual.NullableTimeNil.ShouldBeNull();
        actual.NullableHexPresent.ShouldBe(expected.NullableHexPresent);
        actual.NullableMemPresent!.Value.ToArray().ShouldBe(expected.NullableMemPresent!.Value.ToArray());
        actual.NullableRomNil.ShouldBeNull();

        actual.HalfArray.ShouldBe(expected.HalfArray);
        actual.DateList.ShouldBe(expected.DateList);
        actual.UriArray.ShouldBe(expected.UriArray);
        actual.VersionList.ShouldBe(expected.VersionList);
        actual.HexList.ShouldBe(expected.HexList);
        actual.MemArray!.Length.ShouldBe(2);
        actual.MemArray[0].ToArray().ShouldBe(expected.MemArray![0].ToArray());
        actual.MemArray[1].ToArray().ShouldBeEmpty();
        actual.RomList!.Count.ShouldBe(2);
        actual.RomList[0].ToArray().ShouldBe(expected.RomList![0].ToArray());
        actual.RomList[1].ToArray().ShouldBeEmpty();
        actual.UnwrappedUris.ShouldBe(expected.UnwrappedUris);
        actual.UnwrappedHexes.ShouldBe(expected.UnwrappedHexes);
    }

    [Test]
    public void PropertyLevelWhenWritingNull_UriAndVersion_MatchReflectionOnFastWriteAndCoreWriter()
    {
        var model = new SgPropertyIgnoreUriVerModel { OptionalUri = null, OptionalVersion = null, AlwaysEmitUri = null };
        var ctx = SgExtendedScalarsFastContext.Default;
        string expected = S.Serialize(model);

        ctx.TrySerialize(typeof(SgPropertyIgnoreUriVerModel), model, out byte[]? fastBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(fastBytes!).ShouldBe(expected);
        expected.ShouldNotContain("OptionalUri",Shouldly.Case.Sensitive);
        expected.ShouldNotContain("OptionalVersion",Shouldly.Case.Sensitive);
        expected.ShouldContain("AlwaysEmitUri",Shouldly.Case.Sensitive);

        using var ms = new MemoryStream();
        using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(ms))
        {
            ctx.TrySerialize(typeof(SgPropertyIgnoreUriVerModel), model, cw).ShouldBeTrue();
            cw.Flush();
        }
        Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expected);
    }

    [Test]
    public void EmptySelfClosingAndTimeOnlyEdgeCases_EngageFastReadWithParity()
    {
        var ctx = SgExtendedScalarsFastContext.Default;
        const string emptyXml = "<SgEmptyScalarModel><U /><H /><M /><R /></SgEmptyScalarModel>";

        ctx.TryDeserialize(typeof(SgEmptyScalarModel), Encoding.UTF8.GetBytes(emptyXml), out object? fastObj).ShouldBeTrue();
        var fast = fastObj.ShouldBeOfType<SgEmptyScalarModel>();
        fast.U.ShouldBe(new Uri(string.Empty, UriKind.Relative));
        fast.H.Bytes.IsEmpty.ShouldBeTrue();
        fast.M.IsEmpty.ShouldBeTrue();
        fast.M.Equals(default).ShouldBeFalse();
        fast.R.IsEmpty.ShouldBeTrue();
        fast.R.Equals(default).ShouldBeFalse();

        using (var cr = ctx.Options.CreateReader(new StringReader(emptyXml)))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(SgEmptyScalarModel), cr, out object? coreObj).ShouldBeTrue();
            var core = coreObj.ShouldBeOfType<SgEmptyScalarModel>();
            core.U.ShouldBe(new Uri(string.Empty, UriKind.Relative));
            core.H.Bytes.IsEmpty.ShouldBeTrue();
            core.M.IsEmpty.ShouldBeTrue();
            core.M.Equals(default).ShouldBeFalse();
            core.R.IsEmpty.ShouldBeTrue();
            core.R.Equals(default).ShouldBeFalse();
        }

        // Write back should re-emit self-closing empty tags.
        ctx.TrySerialize(typeof(SgEmptyScalarModel), fast, out byte[]? rewritten).ShouldBeTrue();
        Encoding.UTF8.GetString(rewritten!).ShouldBe(emptyXml);
        Encoding.UTF8.GetString(rewritten!).ShouldBe(S.Serialize(fast));

        // TimeOnly 24:00:00 and character-entity edge cases.
        byte[] timeXml = "<SgTimeOnlyEdgeModel t=\"24:00:00\"><EndOfDay>24:00:00</EndOfDay><EndOfDayFractional>24:00:00.0000000</EndOfDayFractional><ShortFraction>08:09:10.5&#x30;</ShortFraction></SgTimeOnlyEdgeModel>"u8.ToArray();
        ctx.TryDeserialize(typeof(SgTimeOnlyEdgeModel), timeXml, out object? timeObj).ShouldBeTrue();
        var tDoc = timeObj.ShouldBeOfType<SgTimeOnlyEdgeModel>();
        tDoc.AttrTime.ShouldBe(TimeOnly.MinValue);
        tDoc.EndOfDay.ShouldBe(TimeOnly.MinValue);
        tDoc.EndOfDayFractional.ShouldBe(TimeOnly.MinValue);
        tDoc.ShortFraction.ShouldBe(new TimeOnly(8, 9, 10, 500));
    }

    [Test]
    public void UriEscapingAndInvalidCharacters_MatchReflectionAcrossFastWriteAndCoreWriter()
    {
        var ctx = SgExtendedScalarsFastContext.Default;

        var escaped = new SgUriEscapingModel
        {
            Attr = new Uri("https://example.test/q?a=1&b=\"2\"&c='3'&d=<x>", UriKind.Absolute),
            Elem = new Uri("path?a=1&b=<tag>&c=>&d=\"q\"", UriKind.Relative),
        };
        string reflXml = S.Serialize(escaped);
        ctx.TrySerialize(typeof(SgUriEscapingModel), escaped, out byte[]? fastBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(fastBytes!).ShouldBe(reflXml);

        using (var ms = new MemoryStream())
        {
            using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(ms))
            {
                ctx.TrySerialize(typeof(SgUriEscapingModel), escaped, cw).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(reflXml);
        }

        ctx.TryDeserialize(typeof(SgUriEscapingModel), fastBytes!, out object? backObj).ShouldBeTrue();
        var back = backObj.ShouldBeOfType<SgUriEscapingModel>();
        back.Attr.ShouldBe(escaped.Attr);
        back.Elem.ShouldBe(escaped.Elem);

        // Invalid XML control character & unpaired surrogate in Uri element and attribute.
        foreach (SgUriEscapingModel bad in new[]
        {
            new SgUriEscapingModel { Elem = new Uri("a\u0001b", UriKind.Relative) },
            new SgUriEscapingModel { Attr = new Uri("a\u0001b", UriKind.Relative) },
            new SgUriEscapingModel { Elem = new Uri("a\uD800b", UriKind.Relative) },
            new SgUriEscapingModel { Attr = new Uri("a\uD800b", UriKind.Relative) },
        })
        {
            var reflEx = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.SerializeToUtf8Bytes(bad));
            var fastEx = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ctx.TrySerialize(typeof(SgUriEscapingModel), bad, out _));
            fastEx.Message.ShouldBe(reflEx.Message);
            fastEx.ParamName.ShouldBe(reflEx.ParamName);

            using var cwStream = new MemoryStream();
            using CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwStream);
            var cwEx = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ctx.TrySerialize(typeof(SgUriEscapingModel), bad, cw));
            cwEx.Message.ShouldBe(reflEx.Message);
            cwEx.ParamName.ShouldBe(reflEx.ParamName);
        }
    }

    [Test]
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
            expected.ShouldContain("></",Shouldly.Case.Sensitive);

            ctx.TrySerialize(emptyNonNull.GetType(), emptyNonNull, out byte[]? fastBytes).ShouldBeTrue();
            Encoding.UTF8.GetString(fastBytes!).ShouldBe(expected);

            using var ms = new MemoryStream();
            using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(ms))
            {
                ctx.TrySerialize(emptyNonNull.GetType(), emptyNonNull, cw).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expected);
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
            ctx.TrySerialize(nullText.GetType(), nullText, out byte[]? fastBytes).ShouldBeTrue();
            Encoding.UTF8.GetString(fastBytes!).ShouldBe(expected);
        }

        foreach (object emptyNullable in new object[]
        {
            new SgNullableTextHexNode { Payload = new XmlHexBinary(Array.Empty<byte>()) },
            new SgNullableTextMemNode { Payload = new Memory<byte>(Array.Empty<byte>()) },
            new SgNullableTextRomNode { Payload = new ReadOnlyMemory<byte>(Array.Empty<byte>()) },
        })
        {
            var reflEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(emptyNullable, emptyNullable.GetType()));
            reflEx.Message.ShouldBe("Empty nullable text 'Payload' would read as null; use an element member.");

            var fastEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TrySerialize(emptyNullable.GetType(), emptyNullable, out _));
            fastEx.Message.ShouldBe(reflEx.Message);

            using var ms = new MemoryStream();
            using CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(ms);
            var cwEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TrySerialize(emptyNullable.GetType(), emptyNullable, cw));
            cwEx.Message.ShouldBe(reflEx.Message);
        }

        // Nullable [XmlText] read parity: <Node /> and <Node></Node> -> null; <Node> </Node> -> present empty value!
        S.Deserialize<SgNullableTextMemNode>("<SgNullableTextMemNode />", ctx)!.Payload.ShouldBeNull();
        const string emptyMemXml = "<SgNullableTextMemNode></SgNullableTextMemNode>";
        ctx.TryDeserialize(typeof(SgNullableTextMemNode), Encoding.UTF8.GetBytes(emptyMemXml), out object? emptyMemObj).ShouldBeTrue();
        emptyMemObj.ShouldBeOfType<SgNullableTextMemNode>().Payload.ShouldBeNull();
        using (var cr = ctx.Options.CreateReader(new StringReader(emptyMemXml)))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(SgNullableTextMemNode), cr, out object? emptyMemCoreObj).ShouldBeTrue();
            emptyMemCoreObj.ShouldBeOfType<SgNullableTextMemNode>().Payload.ShouldBeNull();
        }
        const string emptyRomXml = "<SgNullableTextRomNode></SgNullableTextRomNode>";
        ctx.TryDeserialize(typeof(SgNullableTextRomNode), Encoding.UTF8.GetBytes(emptyRomXml), out object? emptyRomObj).ShouldBeTrue();
        emptyRomObj.ShouldBeOfType<SgNullableTextRomNode>().Payload.ShouldBeNull();
        using (var cr = ctx.Options.CreateReader(new StringReader(emptyRomXml)))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(SgNullableTextRomNode), cr, out object? emptyRomCoreObj).ShouldBeTrue();
            emptyRomCoreObj.ShouldBeOfType<SgNullableTextRomNode>().Payload.ShouldBeNull();
        }

        const string spaceMemXml = "<SgNullableTextMemNode> </SgNullableTextMemNode>";
        ctx.TryDeserialize(typeof(SgNullableTextMemNode), Encoding.UTF8.GetBytes(spaceMemXml), out object? spaceMemObj).ShouldBeTrue();
        var spaceMem = spaceMemObj.ShouldBeOfType<SgNullableTextMemNode>();
        spaceMem.Payload.HasValue.ShouldBeTrue();
        spaceMem.Payload.Value.IsEmpty.ShouldBeTrue();

        using (var cr = ctx.Options.CreateReader(new StringReader(spaceMemXml)))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(SgNullableTextMemNode), cr, out object? spaceMemCoreObj).ShouldBeTrue();
            var spaceMemCore = spaceMemCoreObj.ShouldBeOfType<SgNullableTextMemNode>();
            spaceMemCore.Payload.HasValue.ShouldBeTrue();
            spaceMemCore.Payload.Value.IsEmpty.ShouldBeTrue();
        }

        const string spaceRomXml = "<SgNullableTextRomNode> </SgNullableTextRomNode>";
        ctx.TryDeserialize(typeof(SgNullableTextRomNode), Encoding.UTF8.GetBytes(spaceRomXml), out object? spaceRomObj).ShouldBeTrue();
        var spaceRom = spaceRomObj.ShouldBeOfType<SgNullableTextRomNode>();
        spaceRom.Payload.HasValue.ShouldBeTrue();
        spaceRom.Payload.Value.IsEmpty.ShouldBeTrue();

        const string spaceHexXml = "<SgNullableTextHexNode> </SgNullableTextHexNode>";
        ctx.TryDeserialize(typeof(SgNullableTextHexNode), Encoding.UTF8.GetBytes(spaceHexXml), out object? spaceHexObj).ShouldBeTrue();
        var spaceHex = spaceHexObj.ShouldBeOfType<SgNullableTextHexNode>();
        spaceHex.Payload.HasValue.ShouldBeTrue();
        spaceHex.Payload.Value.Bytes.IsEmpty.ShouldBeTrue();
    }

    private static void AssertFastAndCoreTextRoundTrip<T>(XmlSerializerContext ctx, T sample, Func<T, T, bool> equals)
        where T : class
    {
        string expected = S.Serialize(sample);
        ctx.TrySerialize(typeof(T), sample, out byte[]? fastBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(fastBytes!).ShouldBe(expected);

        ctx.TryDeserialize(typeof(T), fastBytes!, out object? fastBack).ShouldBeTrue();
        equals(sample, fastBack.ShouldBeOfType<T>()).ShouldBeTrue();

        using var ms = new MemoryStream();
        using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(ms))
        {
            ctx.TrySerialize(typeof(T), sample, cw).ShouldBeTrue();
            cw.Flush();
        }
        Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expected);

        using var cr = ctx.Options.CreateReader(new StringReader(expected));
        cr.MoveToContent();
        ctx.TryDeserialize(typeof(T), cr, out object? coreBack).ShouldBeTrue();
        equals(sample, coreBack.ShouldBeOfType<T>()).ShouldBeTrue();
    }

    [Test]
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
            ctx.TryDeserialize(typeof(SgInvalidTargetModel), xml, out _).ShouldBeFalse();
            Exception reflEx = ShouldlyTestExtensions.ShouldThrowExact(expectedException,() => S.Deserialize<SgInvalidTargetModel>(xml));
            Exception sgEx = ShouldlyTestExtensions.ShouldThrowExact(expectedException,() => S.Deserialize<SgInvalidTargetModel>(xml, ctx));
            sgEx.GetType().ShouldBe(reflEx.GetType());
        }
    }

    [Test]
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
        ctx.TrySerializeAsync(typeof(SgPipeVarLenModel), small, smallPipe.Writer, CancellationToken.None, out Task? smallTask).ShouldBeTrue();
        await smallTask!;
        await smallPipe.Writer.CompleteAsync();
        var smallBack = await S.DeserializeAsync<SgPipeVarLenModel>(smallPipe.Reader, ctx);
        await smallPipe.Reader.CompleteAsync();
        smallBack.ShouldNotBeNull();
        (smallBack!.AttrUri).ShouldBe(small.AttrUri);
        smallBack.ElemUri.ShouldBe(small.ElemUri);
        smallBack.Hex.ShouldBe(small.Hex);
        smallBack.Mem.ToArray().ShouldBe(small.Mem.ToArray());
        smallBack.Rom.ToArray().ShouldBe(small.Rom.ToArray());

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
            ctx.TrySerializeAsync(typeof(SgPipeVarLenModel), large, probePipe.Writer, CancellationToken.None, out _).ShouldBeFalse();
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

            streamed.ShouldNotBeNull();
            S.Serialize(streamed!, ctx).ShouldBe(expected);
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
        ctx.TrySerializeAsync(typeof(SgPipeVarLenCollectionModel), colModel, colPipe.Writer, CancellationToken.None, out Task? colTask).ShouldBeTrue();
        await colTask!;
        await colPipe.Writer.CompleteAsync();
        var colBack = await S.DeserializeAsync<SgPipeVarLenCollectionModel>(colPipe.Reader, ctx);
        await colPipe.Reader.CompleteAsync();
        S.Serialize(colBack!, ctx).ShouldBe(colExpected);
    }

    [Test]
    [NonParallelizable]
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
        // Warm up JIT + static state + buffer capacity, retrying up to 3 steady-state windows.
        long minAllocated = long.MaxValue;
        bool ok = false;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            for (int i = 0; i < 40; i++)
            {
                writer.Clear();
                ctx.TrySerialize(typeof(SgValueExtendedScalarsModel), sample, writer).ShouldBeTrue();
            }

            writer.Clear();
            long before = GC.GetAllocatedBytesForCurrentThread();
            ok = ctx.TrySerialize(typeof(SgValueExtendedScalarsModel), sample, writer);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated < minAllocated)
                minAllocated = allocated;
            if (minAllocated == 0L)
                break;
        }

        ok.ShouldBeTrue();
        minAllocated.ShouldBe(0L);
        Encoding.UTF8.GetString(writer.WrittenSpan).ShouldBe(S.Serialize(sample));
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
