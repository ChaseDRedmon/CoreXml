using System.Buffers;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;
#if NET11_0_OR_GREATER
using System.Numerics;
#endif

namespace CoreXml.Tests;

// --- Models & Contexts for Issue #1349 (SourceGen direct UTF-8 fast-path for set/collection containers and nullable collection items) ---

[Flags]
public enum SgColFlags
{
    Read = 1,
    Write = 2,
    Execute = 4,
}

public enum SgColStatus
{
    [XmlEnum("ok")]
    Ok = 0,
    [XmlEnum("warn")]
    Warn = 1,
    [XmlEnum("err")]
    Err = 2,
}

public sealed class SgColChild
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    public int Qty { get; set; }
}

// > 16 elements so PendingSgColBigChild is a class (exercises !UsesPendingBuffer nested path)
public sealed class SgColBigChild
{
    public int F01 { get; set; }
    public int F02 { get; set; }
    public int F03 { get; set; }
    public int F04 { get; set; }
    public int F05 { get; set; }
    public int F06 { get; set; }
    public int F07 { get; set; }
    public int F08 { get; set; }
    public int F09 { get; set; }
    public int F10 { get; set; }
    public int F11 { get; set; }
    public int F12 { get; set; }
    public int F13 { get; set; }
    public int F14 { get; set; }
    public int F15 { get; set; }
    public int F16 { get; set; }
    public int F17 { get; set; }
}

public sealed class SgColAllContainersModel
{
    public IReadOnlyCollection<int>? ReadOnlyInts { get; set; }
    public Collection<long>? ObjModelLongs { get; set; }
    public HashSet<int>? UniqueIds { get; set; }
    public ISet<string>? InterfaceSet { get; set; }
    public IReadOnlySet<int>? ReadOnlySet { get; set; }
    public ImmutableArray<int> ImmScores { get; set; } = [];
    public ImmutableArray<int>? NullableImmScores { get; set; }

    public IReadOnlyCollection<SgColChild>? ReadOnlyChildren { get; set; }
    public Collection<SgColChild>? ObjModelChildren { get; set; }
    public HashSet<SgColChild>? SetChildren { get; set; }
    public ImmutableArray<SgColChild> ImmChildren { get; set; } = [];
    public ImmutableArray<SgColChild>? NullableImmChildren { get; set; }
    public ImmutableArray<SgColBigChild>? NullableImmBigChildren { get; set; }

    [XmlElement("FlatImm", IsUnwrapped = true)]
    public ImmutableArray<string> UnwrappedImmTags { get; set; } = [];

    [XmlElement("FlatNullImm", IsUnwrapped = true)]
    public ImmutableArray<int>? UnwrappedNullableImm { get; set; }

    [XmlElement("FlatSet", IsUnwrapped = true)]
    public HashSet<int>? UnwrappedSet { get; set; }

    [XmlElement("FlatCol", IsUnwrapped = true)]
    public Collection<SgColChild>? UnwrappedObjModelChildren { get; set; }

    [XmlElement("FlatRo", IsUnwrapped = true)]
    public IReadOnlyCollection<SgColChild>? UnwrappedReadOnlyChildren { get; set; }
}

[XmlRoot("CustomContainers", Namespace = "urn:sg1349:root")]
public sealed class SgColCustomNamesAndNsModel
{
    [XmlArray("Scores", Namespace = "urn:sg1349:arr")]
    [XmlArrayItem("Score", Namespace = "urn:sg1349:item")]
    public ImmutableArray<int?> CustomImmNullableInts { get; set; } = [];

    [XmlArray("UniqueDates", Namespace = "urn:sg1349:root")]
    [XmlArrayItem("Day", Namespace = "urn:sg1349:root")]
    public HashSet<DateOnly?> SameNsSetDates { get; set; } = [];

    [XmlArray("WrappedCols", Namespace = "urn:sg1349:root")]
    [XmlArrayItem("Entry", Namespace = "")]
    public Collection<string?> UnboundItems { get; set; } = [];

    [XmlElement("FlatFlag", Namespace = "urn:sg1349:flat", IsUnwrapped = true)]
    public ImmutableArray<SgColFlags?>? UnwrappedNsFlags { get; set; }

    [XmlElement("FlatChild", Namespace = "urn:sg1349:child", IsUnwrapped = true)]
    public IReadOnlyCollection<SgColChild>? UnwrappedNsChildren { get; set; }
}

public sealed class SgColNullableItemsModel
{
    public int?[]? NullableIntArray { get; set; }
    public List<DateOnly?>? NullableDateList { get; set; }
    public HashSet<Guid?>? NullableGuidSet { get; set; }
    public ISet<long?>? NullableLongISet { get; set; }
    public IReadOnlySet<SgColStatus?>? NullableStatusRoSet { get; set; }
    public Collection<Half?>? NullableHalfCollection { get; set; }
    public IReadOnlyCollection<TimeOnly?>? NullableTimeRoCollection { get; set; }
    public ImmutableArray<SgColFlags?>? NullableImmFlags { get; set; }
    public List<XmlHexBinary?>? NullableHexList { get; set; }
    public List<Memory<byte>?>? NullableMemList { get; set; }
    public List<ReadOnlyMemory<byte>?>? NullableRomList { get; set; }
    public List<string?>? NullableStringList { get; set; }
    public List<Uri?>? NullableUriList { get; set; }
    public List<Version?>? NullableVersionList { get; set; }
    public List<byte[]?>? NullableByteArrayList { get; set; }
    public byte[]?[]? NullableByteArrayArray { get; set; }

    [XmlElement("UwInt", IsUnwrapped = true)]
    public int?[]? UnwrappedNullableInts { get; set; }

    [XmlElement("UwStr", IsUnwrapped = true)]
    public List<string?>? UnwrappedNullableStrings { get; set; }

    [XmlElement("UwBin", IsUnwrapped = true)]
    public List<byte[]?>? UnwrappedNullableBins { get; set; }

    [XmlElement("UwFlag", IsUnwrapped = true)]
    public ImmutableArray<SgColFlags?>? UnwrappedNullableFlags { get; set; }
}

// Model with ONLY nullable ImmutableArray<T>? (no non-nullable ImmutableArray<T>) -> stays on fast path under WhenWritingDefault!
public sealed class SgColOnlyNullableImmModel
{
    public int Zero { get; set; }
    public ImmutableArray<int>? MaybeScores { get; set; }
    public HashSet<string?>? Tags { get; set; }
    public Collection<int?>? Values { get; set; }
}

// Model with non-nullable ImmutableArray<T> -> bails out under WhenWritingDefault so XmlSerializer throws NotSupportedException
public sealed class SgColNonNullableImmModel
{
    public ImmutableArray<int> Scores { get; set; } = ImmutableArray.Create(42);
    public ImmutableArray<int>? MaybeScores { get; set; } = ImmutableArray.Create(43);
    public ImmutableArray<SgColChild> Children { get; set; } = [];
    public ImmutableArray<SgColChild>? MaybeChildren { get; set; }
}

// Parent reaching a child with non-nullable ImmutableArray<T> -> also bails out under WhenWritingDefault
public sealed class SgColParentOfNonNullableImmModel
{
    public int Id { get; set; }
    public SgColNonNullableImmModel? Inner { get; set; }
}

// Sibling model with no ImmutableArray at all -> must NOT be affected by WhenWritingDefault bailout of sibling models
public sealed class SgColPlainSiblingModel
{
    public int Count { get; set; }
    public HashSet<int>? Ids { get; set; }
}

// Large streaming model for PipeWriter chunked flush verification (including HashSet struct enumerator safety!)
public sealed class SgColLargeStreamingModel
{
    public HashSet<int>? BigSet { get; set; }
    public ImmutableArray<int> BigImm { get; set; } = [];
    public Collection<long>? BigObjModel { get; set; }
    public IReadOnlyCollection<int?>? BigRoNullable { get; set; }
}

// [XmlArrayItem(IsNullable = false)] and [XmlArray(IsNullable = false)] must decline fast path and preserve contract
public sealed class SgColNonNullableArrayItemAttrModel
{
    [XmlArrayItem("Val", IsNullable = false)]
    public List<int?> Values { get; set; } = [];
}

public sealed class SgColNonNullableArrayAttrModel
{
    [XmlArray("Nums", IsNullable = false)]
    public List<int>? Nums { get; set; }
}

// Init-only + required with PreserveInitOnlyPropertyDefaults
public sealed class SgColInitOnlyModel
{
    public required ImmutableArray<int> RequiredImm { get; init; }
    public HashSet<string?> Tags { get; init; } = new(["default-tag"], StringComparer.Ordinal);
    public Collection<int?> Numbers { get; init; } = [99];
}

// Unwrapped non-nullable ImmutableArray<int> for default(ImmutableArray<int>) throw test
public sealed class SgColUnwrappedDefaultImmModel
{
    [XmlElement("Num", IsUnwrapped = true)]
    public ImmutableArray<int> UnwrappedImm { get; set; }
}

// Non-nullable value-type items for nil rejection tests
public sealed class SgColStrictValueItemsModel
{
    public List<int> Ints { get; set; } = [];
    public ImmutableArray<DateOnly> Dates { get; set; } = [];
}

#if NET11_0_OR_GREATER
public sealed class SgColNet11NullableNumericItemsModel
{
    public List<Decimal64?>? Dec64s { get; set; }
    public ImmutableArray<BFloat16?>? Bf16s { get; set; }
    public HashSet<Decimal32?>? Dec32Set { get; set; }
    public Collection<Decimal128?>? Dec128Col { get; set; }

    [XmlElement("UwD64", IsUnwrapped = true)]
    public IReadOnlyCollection<Decimal64?>? UnwrappedDec64s { get; set; }
}

[XmlSerializable(typeof(SgColNet11NullableNumericItemsModel))]
public partial class SgColNet11FastContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(SgColNet11NullableNumericItemsModel))]
public partial class SgColNet11MetadataContext : XmlSerializerContext;
#endif

[XmlSerializable(typeof(SgColChild))]
[XmlSerializable(typeof(SgColBigChild))]
[XmlSerializable(typeof(SgColAllContainersModel))]
[XmlSerializable(typeof(SgColCustomNamesAndNsModel))]
[XmlSerializable(typeof(SgColNullableItemsModel))]
[XmlSerializable(typeof(SgColOnlyNullableImmModel))]
[XmlSerializable(typeof(SgColNonNullableImmModel))]
[XmlSerializable(typeof(SgColParentOfNonNullableImmModel))]
[XmlSerializable(typeof(SgColPlainSiblingModel))]
[XmlSerializable(typeof(SgColLargeStreamingModel))]
[XmlSerializable(typeof(SgColNonNullableArrayItemAttrModel))]
[XmlSerializable(typeof(SgColNonNullableArrayAttrModel))]
[XmlSerializable(typeof(SgColUnwrappedDefaultImmModel))]
[XmlSerializable(typeof(SgColStrictValueItemsModel))]
public partial class SgColFastContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(SgColChild))]
[XmlSerializable(typeof(SgColBigChild))]
[XmlSerializable(typeof(SgColAllContainersModel))]
[XmlSerializable(typeof(SgColCustomNamesAndNsModel))]
[XmlSerializable(typeof(SgColNullableItemsModel))]
[XmlSerializable(typeof(SgColOnlyNullableImmModel))]
[XmlSerializable(typeof(SgColNonNullableImmModel))]
[XmlSerializable(typeof(SgColParentOfNonNullableImmModel))]
[XmlSerializable(typeof(SgColPlainSiblingModel))]
[XmlSerializable(typeof(SgColLargeStreamingModel))]
public partial class SgColMetadataContext : XmlSerializerContext;

[XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]
[XmlSerializable(typeof(SgColInitOnlyModel))]
public partial class SgColInitOnlyFastContext : XmlSerializerContext;

public sealed class SourceGenCollectionsAndNullableItemsFastPathTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> s_references = CoreXml.TestSupport.RoslynTestReferences.Full;

    private static (Compilation Output, string Generated) RunGenerator(string source, LanguageVersion language = LanguageVersion.Latest)
    {
        var parseOptions = new CSharpParseOptions(language);
        var compilation = CSharpCompilation.Create(
            "ColProbe_" + Guid.NewGuid().ToString("N"),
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
        emit.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();
        return (output, generated);
    }

    [Test]
    public void Snapshot_AllNewContainersAndNullableItems_EmitDirectUtf8FastPath_WithoutFallbacksOrEnumIdentityCoupling()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Collections.ObjectModel;
            using CoreXml;
            using CoreXml.Serialization;

            [Flags]
            public enum ProbeFlags { A = 1, B = 2 }

            public sealed class ProbeChild
            {
                public int X { get; set; }
            }

            public sealed class ProbeAll
            {
                public IReadOnlyCollection<int?>? RoInts { get; set; }
                public Collection<Half?>? ObjHalfs { get; set; }
                public HashSet<Guid?>? SetGuids { get; set; }
                public ISet<string?>? ISetStrings { get; set; }
                public IReadOnlySet<DateOnly?>? RoSetDates { get; set; }
                public ImmutableArray<ProbeFlags?> ImmFlags { get; set; } = ImmutableArray<ProbeFlags?>.Empty;
                public ImmutableArray<ProbeChild>? MaybeImmChildren { get; set; }
                public int?[]? IntArr { get; set; }
                public List<Uri?>? Uris { get; set; }
                public List<byte[]?>? Bins { get; set; }

                [XmlElement("Uw", IsUnwrapped = true)]
                public ImmutableArray<int?>? UnwrappedImm { get; set; }
            }

            [XmlSerializable(typeof(ProbeAll))]
            [XmlSerializable(typeof(ProbeChild))]
            public partial class ProbeCtx : XmlSerializerContext { }
            """;

        (_, string generated) = RunGenerator(source, LanguageVersion.Latest);

        generated.ShouldContain("public override bool TrySerialize(",Shouldly.Case.Sensitive);
        generated.ShouldContain("public override bool TryDeserialize(",Shouldly.Case.Sensitive);
        generated.ShouldContain("public override bool TrySerializeAsync(",Shouldly.Case.Sensitive);
        generated.ShouldContain("__ToCollection<T>",Shouldly.Case.Sensitive);
        generated.ShouldContain("__ToHashSet<T>",Shouldly.Case.Sensitive);
        generated.ShouldContain("__ToImmutableArray<T>",Shouldly.Case.Sensitive);
        generated.ShouldContain("__AsImmutableArray<T>",Shouldly.Case.Sensitive);
        generated.ShouldContain("ImmutableCollectionsMarshal.AsImmutableArray",Shouldly.Case.Sensitive);
        generated.ShouldContain(".IsDefault",Shouldly.Case.Sensitive);
        generated.ShouldContain("(int)Options.DefaultIgnoreCondition",Shouldly.Case.Sensitive);

        generated.ShouldNotContain("global::CoreXml.Serialization.XmlIgnoreCondition.",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.WriteFormattedElement",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.WriteFormattedAttribute",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.WriteTextFormatted",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.ReadElementScalar",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.ParseScalar",Shouldly.Case.Sensitive);

        // Verify C# 10 consumer compiles cleanly without warnings or errors too.
        RunGenerator(source, LanguageVersion.CSharp10);

        // Verify shadowed ImmutableCollectionsMarshal still compiles cleanly via CreateRange fallback.
        const string shadowMarshal = source + "\nnamespace System.Runtime.InteropServices { public static class ImmutableCollectionsMarshal { } }";
        (_, string shadowGen) = RunGenerator(shadowMarshal, LanguageVersion.Latest);
        shadowGen.ShouldContain("ImmutableArray.CreateRange",Shouldly.Case.Sensitive);
        shadowGen.ShouldNotContain("ImmutableCollectionsMarshal.AsImmutableArray",Shouldly.Case.Sensitive);
    }

    private static SgColAllContainersModel CreateAllContainersSample() => new()
    {
        ReadOnlyInts = [10, 20, 30],
        ObjModelLongs = new Collection<long>([100L, -200L, 300L]),
        UniqueIds = [5, 10, 15],
        InterfaceSet = new HashSet<string>(["alpha", "beta<&>"], StringComparer.Ordinal),
        ReadOnlySet = new HashSet<int>([42, 99]),
        ImmScores = [1, 2, 3, 4],
        NullableImmScores = [7, 8],
        ReadOnlyChildren = [new SgColChild { Id = "r1", Qty = 1 }],
        ObjModelChildren = new Collection<SgColChild>([new SgColChild { Id = "o1", Qty = 2 }, new SgColChild { Id = "o2", Qty = 3 }]),
        SetChildren = [new SgColChild { Id = "s1", Qty = 4 }],
        ImmChildren = [new SgColChild { Id = "i1", Qty = 5 }],
        NullableImmChildren = [new SgColChild { Id = "ni1", Qty = 6 }],
        NullableImmBigChildren = [new SgColBigChild { F01 = 11, F17 = 29 }],
        UnwrappedImmTags = ["u1", "", "u2<&>"],
        UnwrappedNullableImm = [55, 66],
        UnwrappedSet = [77, 88],
        UnwrappedObjModelChildren = new Collection<SgColChild>([new SgColChild { Id = "uo1", Qty = 9 }]),
        UnwrappedReadOnlyChildren = [new SgColChild { Id = "ur1", Qty = 10 }],
    };
    [TestCase(XmlIgnoreCondition.Never,false)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull,false)]
    [TestCase(XmlIgnoreCondition.Never,true)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull,true)]
    public async Task AllSixNewContainers_WrappedAndUnwrapped_FullParityAcrossAllFastPaths(XmlIgnoreCondition ignoreCondition, bool indented)
    {
        var opts = new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented };
        var fastCtx = new SgColFastContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });
        var metaCtx = new SgColMetadataContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });

        SgColAllContainersModel sample = CreateAllContainersSample();
        string expectedXml = S.Serialize(sample, opts);
        S.Serialize(sample, metaCtx).ShouldBe(expectedXml);

        // 1. FastWrite: byte[], IBufferWriter<byte>, Stream, ToString
        fastCtx.TrySerialize(typeof(SgColAllContainersModel), sample, out byte[]? fastBytes).ShouldBeTrue();
        fastBytes.ShouldNotBeNull();
        Encoding.UTF8.GetString(fastBytes).ShouldBe(expectedXml);

        var abw = new ArrayBufferWriter<byte>();
        fastCtx.TrySerialize(typeof(SgColAllContainersModel), sample, abw).ShouldBeTrue();
        abw.WrittenSpan.ToArray().ShouldBe(fastBytes);

        using (var ms = new MemoryStream())
        {
            fastCtx.TrySerialize(typeof(SgColAllContainersModel), sample, ms).ShouldBeTrue();
            ms.ToArray().ShouldBe(fastBytes);
        }

        fastCtx.TrySerializeToString(typeof(SgColAllContainersModel), sample, out string? fastStr).ShouldBeTrue();
        fastStr.ShouldBe(expectedXml);

        // 2. PipeWriter fast path (both small and chunked)
        (await SerializeViaFastPipeAsync(fastCtx, sample)).ShouldBe(expectedXml);

        // 3. FastRead (UTF-8 ReadOnlySpan<byte>)
        fastCtx.TryDeserialize(typeof(SgColAllContainersModel), fastBytes, out object? fastObj).ShouldBeTrue();
        AssertAllContainersEqual(sample, fastObj.ShouldBeOfType<SgColAllContainersModel>());

        // 4. CoreWriter & CoreReader (non-indented)
        if (!indented)
        {
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            {
                fastCtx.TrySerialize(typeof(SgColAllContainersModel), sample, cw).ShouldBeTrue();
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            cwXml.ShouldBe(expectedXml);

            using var cr = fastCtx.Options.CreateReader(new StringReader(cwXml));
            cr.MoveToContent();
            fastCtx.TryDeserialize(typeof(SgColAllContainersModel), cr, out object? coreObj).ShouldBeTrue();
            AssertAllContainersEqual(sample, coreObj.ShouldBeOfType<SgColAllContainersModel>());
        }
    }

    private static void AssertAllContainersEqual(SgColAllContainersModel expected, SgColAllContainersModel actual)
    {
        actual.ReadOnlyInts.ShouldBe(expected.ReadOnlyInts);
        actual.ObjModelLongs.ShouldBeOfType<Collection<long>>();
        actual.ObjModelLongs.ShouldBe(expected.ObjModelLongs);
        actual.UniqueIds.ShouldBeOfType<HashSet<int>>();
        actual.UniqueIds!.SetEquals(expected.UniqueIds!).ShouldBeTrue();
        actual.InterfaceSet.ShouldBeOfType<HashSet<string>>();
        actual.InterfaceSet!.SetEquals(expected.InterfaceSet!).ShouldBeTrue();
        actual.ReadOnlySet.ShouldBeOfType<HashSet<int>>();
        actual.ReadOnlySet!.Order().ShouldBe(expected.ReadOnlySet!.Order());
        actual.ImmScores.IsDefault.ShouldBeFalse();
        actual.ImmScores.ToArray().ShouldBe(expected.ImmScores.ToArray());
        (actual.NullableImmScores.HasValue && !actual.NullableImmScores.Value.IsDefault).ShouldBeTrue();
        actual.NullableImmScores.Value.ToArray().ShouldBe(expected.NullableImmScores!.Value.ToArray());

        (actual.ReadOnlyChildren!).ShouldHaveSingleItem();
        actual.ReadOnlyChildren!.First().Id.ShouldBe("r1");
        actual.ObjModelChildren!.Count.ShouldBe(2);
        actual.ObjModelChildren[1].Id.ShouldBe("o2");
        (actual.SetChildren!).ShouldHaveSingleItem();
        actual.SetChildren!.Single().Id.ShouldBe("s1");
        actual.ImmChildren.IsDefault.ShouldBeFalse();
        actual.ImmChildren.ShouldHaveSingleItem().Id.ShouldBe("i1");
        (actual.NullableImmChildren.HasValue && !actual.NullableImmChildren.Value.IsDefault).ShouldBeTrue();
        actual.NullableImmChildren.Value.ShouldHaveSingleItem().Id.ShouldBe("ni1");
        (actual.NullableImmBigChildren.HasValue && !actual.NullableImmBigChildren.Value.IsDefault).ShouldBeTrue();
        actual.NullableImmBigChildren.Value.ShouldHaveSingleItem().F17.ShouldBe(29);

        actual.UnwrappedImmTags.IsDefault.ShouldBeFalse();
        actual.UnwrappedImmTags.ToArray().ShouldBe(expected.UnwrappedImmTags.ToArray());
        actual.UnwrappedNullableImm.HasValue.ShouldBeTrue();
        actual.UnwrappedNullableImm.Value.ToArray().ShouldBe(expected.UnwrappedNullableImm!.Value.ToArray());
        actual.UnwrappedSet!.SetEquals(expected.UnwrappedSet!).ShouldBeTrue();
        (actual.UnwrappedObjModelChildren!).ShouldHaveSingleItem().Id.ShouldBe("uo1");
        (actual.UnwrappedReadOnlyChildren!).ShouldHaveSingleItem().Id.ShouldBe("ur1");
    }
    [TestCase(XmlIgnoreCondition.Never,false)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull,false)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault,false)]
    [TestCase(XmlIgnoreCondition.Never,true)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull,true)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault,true)]
    public async Task NullableValueTypeAndReferenceScalarCollectionItems_FullParityAcrossAllFastPaths(XmlIgnoreCondition ignoreCondition, bool indented)
    {
        var g1 = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var g2 = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var sample = new SgColNullableItemsModel
        {
            NullableIntArray = [1, null, 0, -42, null],
            NullableDateList = [new DateOnly(2026, 12, 25), null, new DateOnly(2000, 1, 1)],
            NullableGuidSet = [g1, null, g2],
            NullableLongISet = new HashSet<long?>([100L, null, -999L]),
            NullableStatusRoSet = new HashSet<SgColStatus?>([SgColStatus.Ok, null, SgColStatus.Err]),
            NullableHalfCollection = new Collection<Half?>([(Half)1.5f, null, Half.PositiveInfinity, Half.NegativeInfinity]),
            NullableTimeRoCollection = [new TimeOnly(9, 15, 30, 500), null],
            NullableImmFlags = [SgColFlags.Read | SgColFlags.Execute, null, (SgColFlags)0, SgColFlags.Write],
            NullableHexList = [new XmlHexBinary(new byte[] { 0xDE, 0xAD }), null, new XmlHexBinary(Array.Empty<byte>())],
            NullableMemList = [new Memory<byte>([1, 2, 3]), null, new Memory<byte>(Array.Empty<byte>())],
            NullableRomList = [new ReadOnlyMemory<byte>([4, 5]), null, new ReadOnlyMemory<byte>(Array.Empty<byte>())],
            NullableStringList = ["hello", null, "", "a & <b/>"],
            NullableUriList = [new Uri("https://example.test/a?b=1&c=2", UriKind.Absolute), null, new Uri("", UriKind.Relative)],
            NullableVersionList = [new Version(1, 2, 3), null, new Version(4, 5)],
            NullableByteArrayList = [[1, 2, 3], null, Array.Empty<byte>()],
            NullableByteArrayArray = [[9, 8], null, Array.Empty<byte>()],
            UnwrappedNullableInts = [7, null, 9],
            UnwrappedNullableStrings = ["x", null, "", "y"],
            UnwrappedNullableBins = [[0xAA, 0xBB], null, Array.Empty<byte>()],
            UnwrappedNullableFlags = [SgColFlags.Read, null, (SgColFlags)0],
        };

        var opts = new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented };
        var fastCtx = new SgColFastContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });
        var metaCtx = new SgColMetadataContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });

        string expectedXml = S.Serialize(sample, opts);
        S.Serialize(sample, metaCtx).ShouldBe(expectedXml);

        // FastWrite (byte[], IBufferWriter, Stream, ToString)
        fastCtx.TrySerialize(typeof(SgColNullableItemsModel), sample, out byte[]? fastBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(fastBytes!).ShouldBe(expectedXml);

        var abw = new ArrayBufferWriter<byte>();
        fastCtx.TrySerialize(typeof(SgColNullableItemsModel), sample, abw).ShouldBeTrue();
        abw.WrittenSpan.ToArray().ShouldBe(fastBytes);

        fastCtx.TrySerializeToString(typeof(SgColNullableItemsModel), sample, out string? fastStr).ShouldBeTrue();
        fastStr.ShouldBe(expectedXml);

        // PipeWriter fast path
        (await SerializeViaFastPipeAsync(fastCtx, sample)).ShouldBe(expectedXml);

        // FastRead
        fastCtx.TryDeserialize(typeof(SgColNullableItemsModel), fastBytes!, out object? fastObj).ShouldBeTrue();
        AssertNullableItemsEqual(sample, fastObj.ShouldBeOfType<SgColNullableItemsModel>());

        // CoreWriter + CoreReader (non-indented)
        if (!indented)
        {
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            {
                fastCtx.TrySerialize(typeof(SgColNullableItemsModel), sample, cw).ShouldBeTrue();
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            cwXml.ShouldBe(expectedXml);

            using var cr = fastCtx.Options.CreateReader(new StringReader(cwXml));
            cr.MoveToContent();
            fastCtx.TryDeserialize(typeof(SgColNullableItemsModel), cr, out object? coreObj).ShouldBeTrue();
            AssertNullableItemsEqual(sample, coreObj.ShouldBeOfType<SgColNullableItemsModel>());
        }
    }

    private static void AssertNullableItemsEqual(SgColNullableItemsModel expected, SgColNullableItemsModel actual)
    {
        actual.NullableIntArray.ShouldBe(expected.NullableIntArray);
        actual.NullableDateList.ShouldBe(expected.NullableDateList);
        actual.NullableGuidSet!.SetEquals(expected.NullableGuidSet!).ShouldBeTrue();
        actual.NullableLongISet!.SetEquals(expected.NullableLongISet!).ShouldBeTrue();
        actual.NullableStatusRoSet!.Count.ShouldBe(expected.NullableStatusRoSet!.Count);
        foreach (var st in expected.NullableStatusRoSet!) (actual.NullableStatusRoSet!).ShouldContain(st);
        actual.NullableHalfCollection.ShouldBe(expected.NullableHalfCollection);
        actual.NullableTimeRoCollection.ShouldBe(expected.NullableTimeRoCollection);
        actual.NullableImmFlags!.Value.ToArray().ShouldBe(expected.NullableImmFlags!.Value.ToArray());

        actual.NullableHexList!.Count.ShouldBe(3);
        actual.NullableHexList[0].ShouldBe(expected.NullableHexList![0]);
        actual.NullableHexList[1].ShouldBeNull();
        (actual.NullableHexList[2].HasValue && actual.NullableHexList[2]!.Value.Bytes.IsEmpty).ShouldBeTrue();

        actual.NullableMemList!.Count.ShouldBe(3);
        actual.NullableMemList[0]!.Value.ToArray().ShouldBe(expected.NullableMemList![0]!.Value.ToArray());
        actual.NullableMemList[1].ShouldBeNull();
        (actual.NullableMemList[2].HasValue && actual.NullableMemList[2]!.Value.IsEmpty).ShouldBeTrue();

        actual.NullableRomList!.Count.ShouldBe(3);
        actual.NullableRomList[0]!.Value.ToArray().ShouldBe(expected.NullableRomList![0]!.Value.ToArray());
        actual.NullableRomList[1].ShouldBeNull();
        (actual.NullableRomList[2].HasValue && actual.NullableRomList[2]!.Value.IsEmpty).ShouldBeTrue();

        actual.NullableStringList.ShouldBe(expected.NullableStringList);
        actual.NullableUriList.ShouldBe(expected.NullableUriList);
        actual.NullableVersionList.ShouldBe(expected.NullableVersionList);

        actual.NullableByteArrayList!.Count.ShouldBe(3);
        actual.NullableByteArrayList[0].ShouldBe(expected.NullableByteArrayList![0]);
        actual.NullableByteArrayList[1].ShouldBeNull();
        (actual.NullableByteArrayList[2]!).ShouldBeEmpty();

        actual.NullableByteArrayArray!.Length.ShouldBe(3);
        actual.NullableByteArrayArray[0].ShouldBe(expected.NullableByteArrayArray![0]);
        actual.NullableByteArrayArray[1].ShouldBeNull();
        (actual.NullableByteArrayArray[2]!).ShouldBeEmpty();

        actual.UnwrappedNullableInts.ShouldBe(expected.UnwrappedNullableInts);
        actual.UnwrappedNullableStrings.ShouldBe(expected.UnwrappedNullableStrings);
        actual.UnwrappedNullableBins!.Count.ShouldBe(3);
        actual.UnwrappedNullableBins[0].ShouldBe(expected.UnwrappedNullableBins![0]);
        actual.UnwrappedNullableBins[1].ShouldBeNull();
        (actual.UnwrappedNullableBins[2]!).ShouldBeEmpty();
        actual.UnwrappedNullableFlags!.Value.ToArray().ShouldBe(expected.UnwrappedNullableFlags!.Value.ToArray());
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task CustomXmlArrayAndXmlArrayItemNamesAndNamespaces_WithNewContainersAndNullableItems_ExecuteFastPath(bool indented)
    {
        var sample = new SgColCustomNamesAndNsModel
        {
            CustomImmNullableInts = [1, null, 2],
            SameNsSetDates = [new DateOnly(2026, 5, 1), null],
            UnboundItems = new Collection<string?>([null, "", "val"]),
            UnwrappedNsFlags = [SgColFlags.Read, null, SgColFlags.Write | SgColFlags.Execute],
            UnwrappedNsChildren = [new SgColChild { Id = "c1", Qty = 3 }],
        };

        var opts = new XmlSerializerOptions { WriteIndented = indented };
        var fastCtx = new SgColFastContext(new XmlSerializerOptions { WriteIndented = indented });
        var metaCtx = new SgColMetadataContext(new XmlSerializerOptions { WriteIndented = indented });

        string expectedXml = S.Serialize(sample, opts);
        S.Serialize(sample, metaCtx).ShouldBe(expectedXml);

        fastCtx.TrySerialize(typeof(SgColCustomNamesAndNsModel), sample, out byte[]? fastBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(fastBytes!).ShouldBe(expectedXml);

        (await SerializeViaFastPipeAsync(fastCtx, sample)).ShouldBe(expectedXml);

        fastCtx.TryDeserialize(typeof(SgColCustomNamesAndNsModel), fastBytes!, out object? fastObj).ShouldBeTrue();
        var parsed = fastObj.ShouldBeOfType<SgColCustomNamesAndNsModel>();
        parsed.CustomImmNullableInts.ToArray().ShouldBe([1, null, 2]);
        parsed.SameNsSetDates.SetEquals([new DateOnly(2026, 5, 1), null]).ShouldBeTrue();
        parsed.UnboundItems.ShouldBe([null, "", "val"]);
        parsed.UnwrappedNsFlags!.Value.ToArray().ShouldBe([SgColFlags.Read, null, SgColFlags.Write | SgColFlags.Execute]);
        (parsed.UnwrappedNsChildren!).ShouldHaveSingleItem().Id.ShouldBe("c1");

        if (!indented)
        {
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            {
                fastCtx.TrySerialize(typeof(SgColCustomNamesAndNsModel), sample, cw).ShouldBeTrue();
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            cwXml.ShouldBe(expectedXml);

            using var cr = fastCtx.Options.CreateReader(new StringReader(cwXml));
            cr.MoveToContent();
            fastCtx.TryDeserialize(typeof(SgColCustomNamesAndNsModel), cr, out object? coreObj).ShouldBeTrue();
            var coreParsed = coreObj.ShouldBeOfType<SgColCustomNamesAndNsModel>();
            coreParsed.CustomImmNullableInts.ToArray().ShouldBe([1, null, 2]);
            coreParsed.UnboundItems.ShouldBe([null, "", "val"]);
        }
    }

    [Test]
    public async Task ImmutableArray_EmptyVsAbsentVsNilVsDefaultThrow_AndOwnershipIsolation()
    {
        var fastCtx = SgColFastContext.Default;

        // 1. Empty self-closing & empty open/close -> ImmutableArray<T>.Empty (IsDefault == false!) for scalar AND struct-pending nested children
        foreach (string emptyXml in new[]
        {
            "<SgColNonNullableImmModel><Scores /><MaybeScores /><Children /><MaybeChildren /></SgColNonNullableImmModel>",
            "<SgColNonNullableImmModel><Scores></Scores><MaybeScores></MaybeScores><Children></Children><MaybeChildren></MaybeChildren></SgColNonNullableImmModel>",
        })
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(emptyXml);
            fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), utf8, out object? raw).ShouldBeTrue();
            var parsed = raw.ShouldBeOfType<SgColNonNullableImmModel>();
            parsed.Scores.IsDefault.ShouldBeFalse();
            parsed.Scores.ShouldBeEmpty();
            (parsed.MaybeScores.HasValue && !parsed.MaybeScores.Value.IsDefault && parsed.MaybeScores.Value.IsEmpty).ShouldBeTrue();
            parsed.Children.IsDefault.ShouldBeFalse();
            parsed.Children.ShouldBeEmpty();
            (parsed.MaybeChildren.HasValue && !parsed.MaybeChildren.Value.IsDefault && parsed.MaybeChildren.Value.IsEmpty).ShouldBeTrue();

            using var cr = fastCtx.Options.CreateReader(new StringReader(emptyXml));
            cr.MoveToContent();
            fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), cr, out object? coreRaw).ShouldBeTrue();
            var coreParsed = coreRaw.ShouldBeOfType<SgColNonNullableImmModel>();
            coreParsed.Scores.IsDefault.ShouldBeFalse();
            (coreParsed.MaybeScores.HasValue && !coreParsed.MaybeScores.Value.IsDefault).ShouldBeTrue();
            coreParsed.Children.IsDefault.ShouldBeFalse();
            (coreParsed.MaybeChildren.HasValue && !coreParsed.MaybeChildren.Value.IsDefault).ShouldBeTrue();
        }

        // 2. Absent elements preserve property initializers
        byte[] absentXml = "<SgColNonNullableImmModel></SgColNonNullableImmModel>"u8.ToArray();
        fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), absentXml, out object? absentObj).ShouldBeTrue();
        var absent = absentObj.ShouldBeOfType<SgColNonNullableImmModel>();
        absent.Scores.ToArray().ShouldBe([42]);
        absent.MaybeScores!.Value.ToArray().ShouldBe([43]);

        // 3. xsi:nil="true" on nullable ImmutableArray<T>? (scalar AND PendingBuffer struct child AND class child) -> null on FastRead & CoreReader
        const string nilNullableXml =
            "<SgColAllContainersModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<NullableImmScores xsi:nil=\"true\" /><NullableImmChildren xsi:nil=\"true\" /><NullableImmBigChildren xsi:nil=\"true\" />" +
            "</SgColAllContainersModel>";
        fastCtx.TryDeserialize(typeof(SgColAllContainersModel), Encoding.UTF8.GetBytes(nilNullableXml), out object? nilNullableObj).ShouldBeTrue();
        var nilNullable = nilNullableObj.ShouldBeOfType<SgColAllContainersModel>();
        nilNullable.NullableImmScores.ShouldBeNull();
        nilNullable.NullableImmChildren.ShouldBeNull();
        nilNullable.NullableImmBigChildren.ShouldBeNull();

        using (var cr = fastCtx.Options.CreateReader(new StringReader(nilNullableXml)))
        {
            cr.MoveToContent();
            fastCtx.TryDeserialize(typeof(SgColAllContainersModel), cr, out object? coreNilObj).ShouldBeTrue();
            var coreNil = coreNilObj.ShouldBeOfType<SgColAllContainersModel>();
            coreNil.NullableImmScores.ShouldBeNull();
            coreNil.NullableImmChildren.ShouldBeNull();
            coreNil.NullableImmBigChildren.ShouldBeNull();
        }

        // 4. xsi:nil="true" on non-nullable ImmutableArray<T> -> FastRead declines, public Deserialize & CoreReader throw XmlProcessingException
        const string nilNonNullableXml =
            "<SgColNonNullableImmModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Scores xsi:nil=\"true\" /></SgColNonNullableImmModel>";
        byte[] nilNonNullableUtf8 = Encoding.UTF8.GetBytes(nilNonNullableXml);
        fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), nilNonNullableUtf8, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgColNonNullableImmModel>(nilNonNullableUtf8, fastCtx));
        using (var cr = fastCtx.Options.CreateReader(new StringReader(nilNonNullableXml)))
        {
            cr.MoveToContent();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), cr, out _));
        }

        // 5. default(ImmutableArray<T>) throws InvalidOperationException (NEVER NullReferenceException!) on FastWrite, CoreWriter, PipeStream (wrapped & unwrapped, nullable & non-nullable)
        var defaultNonNullable = new SgColNonNullableImmModel { Scores = default };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => fastCtx.TrySerialize(typeof(SgColNonNullableImmModel), defaultNonNullable, out byte[]? _));
        using (var cwStream = new MemoryStream())
        using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => fastCtx.TrySerialize(typeof(SgColNonNullableImmModel), defaultNonNullable, cw));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => SerializeViaFastPipeAsync(fastCtx, defaultNonNullable));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => SerializeViaFastPipeAsync(
            new SgColFastContext(new XmlSerializerOptions { DefaultBufferSize = 128 }), defaultNonNullable));

        var defaultInsideNullable = new SgColOnlyNullableImmModel { MaybeScores = default(ImmutableArray<int>) };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => fastCtx.TrySerialize(typeof(SgColOnlyNullableImmModel), defaultInsideNullable, out byte[]? _));
        using (var cwStream = new MemoryStream())
        using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => fastCtx.TrySerialize(typeof(SgColOnlyNullableImmModel), defaultInsideNullable, cw));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => SerializeViaFastPipeAsync(fastCtx, defaultInsideNullable));

        var defaultUnwrapped = new SgColUnwrappedDefaultImmModel { UnwrappedImm = default };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => fastCtx.TrySerialize(typeof(SgColUnwrappedDefaultImmModel), defaultUnwrapped, out byte[]? _));
        using (var cwStream = new MemoryStream())
        using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => fastCtx.TrySerialize(typeof(SgColUnwrappedDefaultImmModel), defaultUnwrapped, cw));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => SerializeViaFastPipeAsync(fastCtx, defaultUnwrapped));

        // 6. Ownership isolation: two deserializations produce distinct underlying arrays
        byte[] scoresXml = "<SgColNonNullableImmModel><Scores><Item>1</Item><Item>2</Item></Scores></SgColNonNullableImmModel>"u8.ToArray();
        fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), scoresXml, out object? aObj).ShouldBeTrue();
        fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), scoresXml, out object? bObj).ShouldBeTrue();
        var aArr = ((SgColNonNullableImmModel)aObj!).Scores;
        var bArr = ((SgColNonNullableImmModel)bObj!).Scores;
        ImmutableCollectionsMarshal.AsArray(bArr).ShouldNotBeSameAs(ImmutableCollectionsMarshal.AsArray(aArr));
    }

    [Test]
    public async Task ImmutableArray_WhenWritingDefault_BailsOutForReachableNonNullable_AndKeepsSiblingsAndNullableOnlyOnFastPath()
    {
        var wwdOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        var wwdCtx = new SgColFastContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });

        // 1. Direct non-nullable ImmutableArray model bails out on FastWrite, CoreWriter, PipeStream -> XmlSerializer throws NotSupportedException
        var nonNullModel = new SgColNonNullableImmModel { Scores = [1, 2] };
        wwdCtx.TrySerialize(typeof(SgColNonNullableImmModel), nonNullModel, out byte[]? _).ShouldBeFalse();
        wwdCtx.TrySerialize(typeof(SgColNonNullableImmModel), nonNullModel, new ArrayBufferWriter<byte>()).ShouldBeFalse();
        using (var cwStream = new MemoryStream())
        using (CoreXmlWriter cw = wwdCtx.Options.CreateCandidateWriter(cwStream))
            wwdCtx.TrySerialize(typeof(SgColNonNullableImmModel), nonNullModel, cw).ShouldBeFalse();
        wwdCtx.TrySerializeAsync(typeof(SgColNonNullableImmModel), nonNullModel, new Pipe().Writer, CancellationToken.None, out _).ShouldBeFalse();

        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(nonNullModel, wwdOpts));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(nonNullModel, wwdCtx));

        // 2. Parent reaching non-nullable ImmutableArray child also bails out -> throws NotSupportedException when child is non-null
        var parentModel = new SgColParentOfNonNullableImmModel { Id = 1, Inner = nonNullModel };
        wwdCtx.TrySerialize(typeof(SgColParentOfNonNullableImmModel), parentModel, out byte[]? _).ShouldBeFalse();
        wwdCtx.TrySerializeAsync(typeof(SgColParentOfNonNullableImmModel), parentModel, new Pipe().Writer, CancellationToken.None, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(parentModel, wwdOpts));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(parentModel, wwdCtx));

        // 3. Model with ONLY nullable ImmutableArray<T>? STILL hits fast path under WhenWritingDefault!
        var nullableOnly = new SgColOnlyNullableImmModel { Zero = 0, MaybeScores = null, Tags = new(["a"], StringComparer.Ordinal), Values = [1, null] };
        string expectedNullableOnly = S.Serialize(nullableOnly, wwdOpts);
        wwdCtx.TrySerialize(typeof(SgColOnlyNullableImmModel), nullableOnly, out byte[]? noBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(noBytes!).ShouldBe(expectedNullableOnly);
        expectedNullableOnly.ShouldNotContain("MaybeScores",Shouldly.Case.Sensitive);
        expectedNullableOnly.ShouldNotContain("Zero",Shouldly.Case.Sensitive);
        (await SerializeViaFastPipeAsync(wwdCtx, nullableOnly)).ShouldBe(expectedNullableOnly);

        // 4. Plain sibling model in the SAME context STILL hits fast path under WhenWritingDefault!
        var sibling = new SgColPlainSiblingModel { Count = 0, Ids = [1, 2] };
        string expectedSibling = S.Serialize(sibling, wwdOpts);
        wwdCtx.TrySerialize(typeof(SgColPlainSiblingModel), sibling, out byte[]? sibBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(sibBytes!).ShouldBe(expectedSibling);
        (await SerializeViaFastPipeAsync(wwdCtx, sibling)).ShouldBe(expectedSibling);
    }

    [Test]
    public async Task LargeChunkedPipeStreaming_HashSetImmutableArrayCollectionAndReadOnlyCollection_MatchReflectionAndEnumerateOnce()
    {
        var large = new SgColLargeStreamingModel
        {
            BigSet = new HashSet<int>(Enumerable.Range(0, 500)),
            BigImm = ImmutableArray.CreateRange(Enumerable.Range(1000, 400)),
            BigObjModel = new Collection<long>(Enumerable.Range(0, 300).Select(i => (long)i * 7L).ToList()),
            BigRoNullable = Enumerable.Range(0, 250).Select(i => i % 5 == 0 ? (int?)null : i).ToArray(),
        };

        // Small DefaultBufferSize forces many async flush chunks — specifically catches HashSet<T>.Enumerator struct copy bugs!
        var fastCtx = new SgColFastContext(new XmlSerializerOptions { DefaultBufferSize = 128 });
        string expected = S.Serialize(large);
        string streamed = await SerializeViaFastPipeAsync(fastCtx, large);
        streamed.ShouldBe(expected);

        fastCtx.TryDeserialize(typeof(SgColLargeStreamingModel), Encoding.UTF8.GetBytes(streamed), out object? backObj).ShouldBeTrue();
        var back = backObj.ShouldBeOfType<SgColLargeStreamingModel>();
        back.BigSet!.Count.ShouldBe(500);
        back.BigSet.SetEquals(large.BigSet).ShouldBeTrue();
        back.BigImm.Length.ShouldBe(400);
        back.BigImm.ToArray().ShouldBe(large.BigImm.ToArray());
        back.BigObjModel.ShouldBe(large.BigObjModel);
        back.BigRoNullable.ShouldBe(large.BigRoNullable);

        // Verify Collection<T> wrapping custom IList<T> enumerates once with zero indexer reads over PipeWriter
        var backing = new CountingBackingList<long>([10L, 20L, 30L]);
        var wrapped = new SgColLargeStreamingModel
        {
            BigSet = [1],
            BigImm = [2],
            BigObjModel = new Collection<long>(backing),
            BigRoNullable = [3],
        };
        _ = await SerializeViaFastPipeAsync(SgColFastContext.Default, wrapped);
        backing.EnumerationCount.ShouldBe(1);
        backing.IndexerReads.ShouldBe(0);
    }

    [Test]
    public void StrictNilRejection_NonSelfClosingWhitespaceNil_Deduplication_IsNullableFalse_AndInitOnly()
    {
        var fastCtx = SgColFastContext.Default;

        // 1. Non-nullable value-type items reject xsi:nil="true" cleanly
        const string badIntNil = "<SgColStrictValueItemsModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Ints><Item xsi:nil=\"true\" /></Ints></SgColStrictValueItemsModel>";
        fastCtx.TryDeserialize(typeof(SgColStrictValueItemsModel), Encoding.UTF8.GetBytes(badIntNil), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgColStrictValueItemsModel>(badIntNil, fastCtx));

        const string badDateNil = "<SgColStrictValueItemsModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Dates><Item xsi:nil=\"true\" /></Dates></SgColStrictValueItemsModel>";
        fastCtx.TryDeserialize(typeof(SgColStrictValueItemsModel), Encoding.UTF8.GetBytes(badDateNil), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgColStrictValueItemsModel>(badDateNil, fastCtx));

        // 2. Non-self-closing xsi:nil="true" with whitespace inside nullable item + HashSet deduplication
        const string wsNilAndDupXml =
            "<SgColNullableItemsModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<NullableIntArray><Item>1</Item><Item xsi:nil=\"true\">   </Item><Item>2</Item></NullableIntArray>" +
            "<NullableLongISet><Item>5</Item><Item>5</Item><Item xsi:nil=\"true\" /><Item xsi:nil=\"true\" /></NullableLongISet>" +
            "</SgColNullableItemsModel>";
        fastCtx.TryDeserialize(typeof(SgColNullableItemsModel), Encoding.UTF8.GetBytes(wsNilAndDupXml), out object? wsObj).ShouldBeTrue();
        var wsParsed = wsObj.ShouldBeOfType<SgColNullableItemsModel>();
        wsParsed.NullableIntArray.ShouldBe([1, null, 2]);
        wsParsed.NullableLongISet!.Count.ShouldBe(2);
        wsParsed.NullableLongISet.SetEquals([5L, null]).ShouldBeTrue();

        // 3. [XmlArrayItem(IsNullable = false)] and [XmlArray(IsNullable = false)] engage the direct fast path and match reflection
        var nonNullItemAttr = new SgColNonNullableArrayItemAttrModel { Values = [1, null, 2] };
        fastCtx.TrySerialize(typeof(SgColNonNullableArrayItemAttrModel), nonNullItemAttr, out byte[]? nonNullItemBytes).ShouldBeTrue();
        string expectedNoNilItems = S.Serialize(nonNullItemAttr);
        Encoding.UTF8.GetString(nonNullItemBytes!).ShouldBe(expectedNoNilItems);
        S.Serialize(nonNullItemAttr, fastCtx).ShouldBe(expectedNoNilItems);
        expectedNoNilItems.ShouldNotContain("xsi:nil",Shouldly.Case.Sensitive);
        fastCtx.TryDeserialize(typeof(SgColNonNullableArrayItemAttrModel), nonNullItemBytes!, out object? nonNullItemBackObj).ShouldBeTrue();
        var nonNullItemBack = nonNullItemBackObj.ShouldBeOfType<SgColNonNullableArrayItemAttrModel>();
        nonNullItemBack.Values.ShouldBe([1, 2]);

        var nonNullArrayAttr = new SgColNonNullableArrayAttrModel { Nums = null };
        fastCtx.TrySerialize(typeof(SgColNonNullableArrayAttrModel), nonNullArrayAttr, out byte[]? nonNullArrayBytes).ShouldBeTrue();
        string expectedNoNilArray = S.Serialize(nonNullArrayAttr);
        Encoding.UTF8.GetString(nonNullArrayBytes!).ShouldBe(expectedNoNilArray);
        S.Serialize(nonNullArrayAttr, fastCtx).ShouldBe(expectedNoNilArray);
        fastCtx.TryDeserialize(typeof(SgColNonNullableArrayAttrModel), nonNullArrayBytes!, out object? nonNullArrayBackObj).ShouldBeTrue();
        var nonNullArrayBack = nonNullArrayBackObj.ShouldBeOfType<SgColNonNullableArrayAttrModel>();
        nonNullArrayBack.Nums.ShouldBeNull();

        // 4. PreserveInitOnlyPropertyDefaults with ImmutableArray, HashSet, Collection
        var initCtx = SgColInitOnlyFastContext.Default;
        var initSample = new SgColInitOnlyModel
        {
            RequiredImm = [10, 20],
            Tags = new(["a", null], StringComparer.Ordinal),
            Numbers = [1, null, 3],
        };
        initCtx.TrySerialize(typeof(SgColInitOnlyModel), initSample, out byte[]? initBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(initBytes!).ShouldBe(S.Serialize(initSample, initCtx.Options));
        initCtx.TryDeserialize(typeof(SgColInitOnlyModel), initBytes!, out object? initObj).ShouldBeTrue();
        var initBack = initObj.ShouldBeOfType<SgColInitOnlyModel>();
        initBack.RequiredImm.ToArray().ShouldBe([10, 20]);
        initBack.Tags.SetEquals(["a", null]).ShouldBeTrue();
        initBack.Numbers.ShouldBe([1, null, 3]);

        // Omitting optional init-only HashSet/Collection preserves their initializer defaults
        byte[] minimalInitXml = "<SgColInitOnlyModel><RequiredImm><Item>5</Item></RequiredImm></SgColInitOnlyModel>"u8.ToArray();
        initCtx.TryDeserialize(typeof(SgColInitOnlyModel), minimalInitXml, out object? minInitObj).ShouldBeTrue();
        var minInit = minInitObj.ShouldBeOfType<SgColInitOnlyModel>();
        minInit.RequiredImm.ToArray().ShouldBe([5]);
        minInit.Tags.SetEquals(["default-tag"]).ShouldBeTrue();
        minInit.Numbers.ShouldBe([99]);
    }

#if NET11_0_OR_GREATER
    [Test]
    public async Task Net11_NullableExtendedNumericItemsInAllNewContainers_ExecuteFastPathWithFullParity()
    {
        var sample = new SgColNet11NullableNumericItemsModel
        {
            Dec64s = [Decimal64.Parse("12.5", CultureInfo.InvariantCulture), null, Decimal64.PositiveInfinity],
            Bf16s = [(BFloat16)1.5f, null, BFloat16.NegativeInfinity],
            Dec32Set = [Decimal32.Parse("3.25", CultureInfo.InvariantCulture), null],
            Dec128Col = new Collection<Decimal128?>([Decimal128.Parse("-99.125", CultureInfo.InvariantCulture), null]),
            UnwrappedDec64s = [Decimal64.Parse("42.0", CultureInfo.InvariantCulture), null],
        };

        var fastCtx = SgColNet11FastContext.Default;
        var metaCtx = SgColNet11MetadataContext.Default;
        string expected = S.Serialize(sample);
        S.Serialize(sample, metaCtx).ShouldBe(expected);

        fastCtx.TrySerialize(typeof(SgColNet11NullableNumericItemsModel), sample, out byte[]? fastBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(fastBytes!).ShouldBe(expected);

        (await SerializeViaFastPipeAsync(fastCtx, sample)).ShouldBe(expected);

        fastCtx.TryDeserialize(typeof(SgColNet11NullableNumericItemsModel), fastBytes!, out object? fastObj).ShouldBeTrue();
        var back = fastObj.ShouldBeOfType<SgColNet11NullableNumericItemsModel>();
        back.Dec64s.ShouldBe(sample.Dec64s);
        (back.Bf16s!.Value.ToArray()).ShouldBe(sample.Bf16s!.Value.ToArray());
        (back.Dec32Set!.SetEquals(sample.Dec32Set!)).ShouldBeTrue();
        back.Dec128Col.ShouldBe(sample.Dec128Col);
        back.UnwrappedDec64s.ShouldBe(sample.UnwrappedDec64s);

        using var cwStream = new MemoryStream();
        using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
        {
            fastCtx.TrySerialize(typeof(SgColNet11NullableNumericItemsModel), sample, cw).ShouldBeTrue();
            cw.Flush();
        }
        string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
        cwXml.ShouldBe(expected);

        using var cr = fastCtx.Options.CreateReader(new StringReader(cwXml));
        cr.MoveToContent();
        fastCtx.TryDeserialize(typeof(SgColNet11NullableNumericItemsModel), cr, out object? coreObj).ShouldBeTrue();
        var coreBack = coreObj.ShouldBeOfType<SgColNet11NullableNumericItemsModel>();
        coreBack.Dec64s.ShouldBe(sample.Dec64s);
        coreBack.Dec128Col.ShouldBe(sample.Dec128Col);
    }
#endif

    private static async Task<string> SerializeViaFastPipeAsync<T>(XmlSerializerContext ctx, T value)
    {
        var pipe = new Pipe();
        ctx.TrySerializeAsync(typeof(T), value, pipe.Writer, CancellationToken.None, out Task? task).ShouldBeTrue();
        await task!;
        await pipe.Writer.CompleteAsync();
        var sb = new StringBuilder();
        while (true)
        {
            ReadResult res = await pipe.Reader.ReadAsync();
            sb.Append(Encoding.UTF8.GetString(res.Buffer));
            pipe.Reader.AdvanceTo(res.Buffer.End);
            if (res.IsCompleted) break;
        }
        await pipe.Reader.CompleteAsync();
        return sb.ToString();
    }
}
