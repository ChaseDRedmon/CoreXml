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
using Xunit;
using S = CoreXml.XmlSerializer;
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
            "ColProbe_" + Guid.NewGuid().ToString("N"),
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
        Assert.DoesNotContain(emit.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
        return (output, generated);
    }

    [Fact]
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

        Assert.Contains("public override bool TrySerialize(", generated, StringComparison.Ordinal);
        Assert.Contains("public override bool TryDeserialize(", generated, StringComparison.Ordinal);
        Assert.Contains("public override bool TrySerializeAsync(", generated, StringComparison.Ordinal);
        Assert.Contains("__ToCollection<T>", generated, StringComparison.Ordinal);
        Assert.Contains("__ToHashSet<T>", generated, StringComparison.Ordinal);
        Assert.Contains("__ToImmutableArray<T>", generated, StringComparison.Ordinal);
        Assert.Contains("__AsImmutableArray<T>", generated, StringComparison.Ordinal);
        Assert.Contains("ImmutableCollectionsMarshal.AsImmutableArray", generated, StringComparison.Ordinal);
        Assert.Contains(".IsDefault", generated, StringComparison.Ordinal);
        Assert.Contains("(int)Options.DefaultIgnoreCondition", generated, StringComparison.Ordinal);

        Assert.DoesNotContain("global::CoreXml.Serialization.XmlIgnoreCondition.", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.WriteFormattedElement", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.WriteFormattedAttribute", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.WriteTextFormatted", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.ReadElementScalar", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.ParseScalar", generated, StringComparison.Ordinal);

        // Verify C# 10 consumer compiles cleanly without warnings or errors too.
        RunGenerator(source, LanguageVersion.CSharp10);

        // Verify shadowed ImmutableCollectionsMarshal still compiles cleanly via CreateRange fallback.
        const string shadowMarshal = source + "\nnamespace System.Runtime.InteropServices { public static class ImmutableCollectionsMarshal { } }";
        (_, string shadowGen) = RunGenerator(shadowMarshal, LanguageVersion.Latest);
        Assert.Contains("ImmutableArray.CreateRange", shadowGen, StringComparison.Ordinal);
        Assert.DoesNotContain("ImmutableCollectionsMarshal.AsImmutableArray", shadowGen, StringComparison.Ordinal);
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

    [Theory]
    [InlineData(XmlIgnoreCondition.Never, false)]
    [InlineData(XmlIgnoreCondition.WhenWritingNull, false)]
    [InlineData(XmlIgnoreCondition.Never, true)]
    [InlineData(XmlIgnoreCondition.WhenWritingNull, true)]
    public async Task AllSixNewContainers_WrappedAndUnwrapped_FullParityAcrossAllFastPaths(XmlIgnoreCondition ignoreCondition, bool indented)
    {
        var opts = new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented };
        var fastCtx = new SgColFastContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });
        var metaCtx = new SgColMetadataContext(new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition, WriteIndented = indented });

        SgColAllContainersModel sample = CreateAllContainersSample();
        string expectedXml = S.Serialize(sample, opts);
        Assert.Equal(expectedXml, S.Serialize(sample, metaCtx));

        // 1. FastWrite: byte[], IBufferWriter<byte>, Stream, ToString
        Assert.True(fastCtx.TrySerialize(typeof(SgColAllContainersModel), sample, out byte[]? fastBytes));
        Assert.NotNull(fastBytes);
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(fastBytes));

        var abw = new ArrayBufferWriter<byte>();
        Assert.True(fastCtx.TrySerialize(typeof(SgColAllContainersModel), sample, abw));
        Assert.Equal(fastBytes, abw.WrittenSpan.ToArray());

        using (var ms = new MemoryStream())
        {
            Assert.True(fastCtx.TrySerialize(typeof(SgColAllContainersModel), sample, ms));
            Assert.Equal(fastBytes, ms.ToArray());
        }

        Assert.True(fastCtx.TrySerializeToString(typeof(SgColAllContainersModel), sample, out string? fastStr));
        Assert.Equal(expectedXml, fastStr);

        // 2. PipeWriter fast path (both small and chunked)
        Assert.Equal(expectedXml, await SerializeViaFastPipeAsync(fastCtx, sample));

        // 3. FastRead (UTF-8 ReadOnlySpan<byte>)
        Assert.True(fastCtx.TryDeserialize(typeof(SgColAllContainersModel), fastBytes, out object? fastObj));
        AssertAllContainersEqual(sample, Assert.IsType<SgColAllContainersModel>(fastObj));

        // 4. CoreWriter & CoreReader (non-indented)
        if (!indented)
        {
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            {
                Assert.True(fastCtx.TrySerialize(typeof(SgColAllContainersModel), sample, cw));
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            Assert.Equal(expectedXml, cwXml);

            using var cr = fastCtx.Options.CreateReader(new StringReader(cwXml));
            cr.MoveToContent();
            Assert.True(fastCtx.TryDeserialize(typeof(SgColAllContainersModel), cr, out object? coreObj));
            AssertAllContainersEqual(sample, Assert.IsType<SgColAllContainersModel>(coreObj));
        }
    }

    private static void AssertAllContainersEqual(SgColAllContainersModel expected, SgColAllContainersModel actual)
    {
        Assert.Equal(expected.ReadOnlyInts, actual.ReadOnlyInts);
        Assert.IsType<Collection<long>>(actual.ObjModelLongs);
        Assert.Equal(expected.ObjModelLongs, actual.ObjModelLongs);
        Assert.IsType<HashSet<int>>(actual.UniqueIds);
        Assert.True(actual.UniqueIds!.SetEquals(expected.UniqueIds!));
        Assert.IsType<HashSet<string>>(actual.InterfaceSet);
        Assert.True(actual.InterfaceSet!.SetEquals(expected.InterfaceSet!));
        Assert.IsType<HashSet<int>>(actual.ReadOnlySet);
        Assert.Equal(expected.ReadOnlySet!.Order(), actual.ReadOnlySet!.Order());
        Assert.False(actual.ImmScores.IsDefault);
        Assert.Equal(expected.ImmScores.ToArray(), actual.ImmScores.ToArray());
        Assert.True(actual.NullableImmScores.HasValue && !actual.NullableImmScores.Value.IsDefault);
        Assert.Equal(expected.NullableImmScores!.Value.ToArray(), actual.NullableImmScores.Value.ToArray());

        Assert.Single(actual.ReadOnlyChildren!);
        Assert.Equal("r1", actual.ReadOnlyChildren!.First().Id);
        Assert.Equal(2, actual.ObjModelChildren!.Count);
        Assert.Equal("o2", actual.ObjModelChildren[1].Id);
        Assert.Single(actual.SetChildren!);
        Assert.Equal("s1", actual.SetChildren!.Single().Id);
        Assert.False(actual.ImmChildren.IsDefault);
        Assert.Equal("i1", Assert.Single(actual.ImmChildren).Id);
        Assert.True(actual.NullableImmChildren.HasValue && !actual.NullableImmChildren.Value.IsDefault);
        Assert.Equal("ni1", Assert.Single(actual.NullableImmChildren.Value).Id);
        Assert.True(actual.NullableImmBigChildren.HasValue && !actual.NullableImmBigChildren.Value.IsDefault);
        Assert.Equal(29, Assert.Single(actual.NullableImmBigChildren.Value).F17);

        Assert.False(actual.UnwrappedImmTags.IsDefault);
        Assert.Equal(expected.UnwrappedImmTags.ToArray(), actual.UnwrappedImmTags.ToArray());
        Assert.True(actual.UnwrappedNullableImm.HasValue);
        Assert.Equal(expected.UnwrappedNullableImm!.Value.ToArray(), actual.UnwrappedNullableImm.Value.ToArray());
        Assert.True(actual.UnwrappedSet!.SetEquals(expected.UnwrappedSet!));
        Assert.Equal("uo1", Assert.Single(actual.UnwrappedObjModelChildren!).Id);
        Assert.Equal("ur1", Assert.Single(actual.UnwrappedReadOnlyChildren!).Id);
    }

    [Theory]
    [InlineData(XmlIgnoreCondition.Never, false)]
    [InlineData(XmlIgnoreCondition.WhenWritingNull, false)]
    [InlineData(XmlIgnoreCondition.WhenWritingDefault, false)]
    [InlineData(XmlIgnoreCondition.Never, true)]
    [InlineData(XmlIgnoreCondition.WhenWritingNull, true)]
    [InlineData(XmlIgnoreCondition.WhenWritingDefault, true)]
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
        Assert.Equal(expectedXml, S.Serialize(sample, metaCtx));

        // FastWrite (byte[], IBufferWriter, Stream, ToString)
        Assert.True(fastCtx.TrySerialize(typeof(SgColNullableItemsModel), sample, out byte[]? fastBytes));
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(fastBytes!));

        var abw = new ArrayBufferWriter<byte>();
        Assert.True(fastCtx.TrySerialize(typeof(SgColNullableItemsModel), sample, abw));
        Assert.Equal(fastBytes, abw.WrittenSpan.ToArray());

        Assert.True(fastCtx.TrySerializeToString(typeof(SgColNullableItemsModel), sample, out string? fastStr));
        Assert.Equal(expectedXml, fastStr);

        // PipeWriter fast path
        Assert.Equal(expectedXml, await SerializeViaFastPipeAsync(fastCtx, sample));

        // FastRead
        Assert.True(fastCtx.TryDeserialize(typeof(SgColNullableItemsModel), fastBytes!, out object? fastObj));
        AssertNullableItemsEqual(sample, Assert.IsType<SgColNullableItemsModel>(fastObj));

        // CoreWriter + CoreReader (non-indented)
        if (!indented)
        {
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            {
                Assert.True(fastCtx.TrySerialize(typeof(SgColNullableItemsModel), sample, cw));
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            Assert.Equal(expectedXml, cwXml);

            using var cr = fastCtx.Options.CreateReader(new StringReader(cwXml));
            cr.MoveToContent();
            Assert.True(fastCtx.TryDeserialize(typeof(SgColNullableItemsModel), cr, out object? coreObj));
            AssertNullableItemsEqual(sample, Assert.IsType<SgColNullableItemsModel>(coreObj));
        }
    }

    private static void AssertNullableItemsEqual(SgColNullableItemsModel expected, SgColNullableItemsModel actual)
    {
        Assert.Equal(expected.NullableIntArray, actual.NullableIntArray);
        Assert.Equal(expected.NullableDateList, actual.NullableDateList);
        Assert.True(actual.NullableGuidSet!.SetEquals(expected.NullableGuidSet!));
        Assert.True(actual.NullableLongISet!.SetEquals(expected.NullableLongISet!));
        Assert.Equal(expected.NullableStatusRoSet!.Count, actual.NullableStatusRoSet!.Count);
        foreach (var st in expected.NullableStatusRoSet!) Assert.Contains(st, actual.NullableStatusRoSet!);
        Assert.Equal(expected.NullableHalfCollection, actual.NullableHalfCollection);
        Assert.Equal(expected.NullableTimeRoCollection, actual.NullableTimeRoCollection);
        Assert.Equal(expected.NullableImmFlags!.Value.ToArray(), actual.NullableImmFlags!.Value.ToArray());

        Assert.Equal(3, actual.NullableHexList!.Count);
        Assert.Equal(expected.NullableHexList![0], actual.NullableHexList[0]);
        Assert.Null(actual.NullableHexList[1]);
        Assert.True(actual.NullableHexList[2].HasValue && actual.NullableHexList[2]!.Value.Bytes.IsEmpty);

        Assert.Equal(3, actual.NullableMemList!.Count);
        Assert.Equal(expected.NullableMemList![0]!.Value.ToArray(), actual.NullableMemList[0]!.Value.ToArray());
        Assert.Null(actual.NullableMemList[1]);
        Assert.True(actual.NullableMemList[2].HasValue && actual.NullableMemList[2]!.Value.IsEmpty);

        Assert.Equal(3, actual.NullableRomList!.Count);
        Assert.Equal(expected.NullableRomList![0]!.Value.ToArray(), actual.NullableRomList[0]!.Value.ToArray());
        Assert.Null(actual.NullableRomList[1]);
        Assert.True(actual.NullableRomList[2].HasValue && actual.NullableRomList[2]!.Value.IsEmpty);

        Assert.Equal(expected.NullableStringList, actual.NullableStringList);
        Assert.Equal(expected.NullableUriList, actual.NullableUriList);
        Assert.Equal(expected.NullableVersionList, actual.NullableVersionList);

        Assert.Equal(3, actual.NullableByteArrayList!.Count);
        Assert.Equal(expected.NullableByteArrayList![0], actual.NullableByteArrayList[0]);
        Assert.Null(actual.NullableByteArrayList[1]);
        Assert.Empty(actual.NullableByteArrayList[2]!);

        Assert.Equal(3, actual.NullableByteArrayArray!.Length);
        Assert.Equal(expected.NullableByteArrayArray![0], actual.NullableByteArrayArray[0]);
        Assert.Null(actual.NullableByteArrayArray[1]);
        Assert.Empty(actual.NullableByteArrayArray[2]!);

        Assert.Equal(expected.UnwrappedNullableInts, actual.UnwrappedNullableInts);
        Assert.Equal(expected.UnwrappedNullableStrings, actual.UnwrappedNullableStrings);
        Assert.Equal(3, actual.UnwrappedNullableBins!.Count);
        Assert.Equal(expected.UnwrappedNullableBins![0], actual.UnwrappedNullableBins[0]);
        Assert.Null(actual.UnwrappedNullableBins[1]);
        Assert.Empty(actual.UnwrappedNullableBins[2]!);
        Assert.Equal(expected.UnwrappedNullableFlags!.Value.ToArray(), actual.UnwrappedNullableFlags!.Value.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
        Assert.Equal(expectedXml, S.Serialize(sample, metaCtx));

        Assert.True(fastCtx.TrySerialize(typeof(SgColCustomNamesAndNsModel), sample, out byte[]? fastBytes));
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(fastBytes!));

        Assert.Equal(expectedXml, await SerializeViaFastPipeAsync(fastCtx, sample));

        Assert.True(fastCtx.TryDeserialize(typeof(SgColCustomNamesAndNsModel), fastBytes!, out object? fastObj));
        var parsed = Assert.IsType<SgColCustomNamesAndNsModel>(fastObj);
        Assert.Equal([1, null, 2], parsed.CustomImmNullableInts.ToArray());
        Assert.True(parsed.SameNsSetDates.SetEquals([new DateOnly(2026, 5, 1), null]));
        Assert.Equal([null, "", "val"], parsed.UnboundItems);
        Assert.Equal([SgColFlags.Read, null, SgColFlags.Write | SgColFlags.Execute], parsed.UnwrappedNsFlags!.Value.ToArray());
        Assert.Equal("c1", Assert.Single(parsed.UnwrappedNsChildren!).Id);

        if (!indented)
        {
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            {
                Assert.True(fastCtx.TrySerialize(typeof(SgColCustomNamesAndNsModel), sample, cw));
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            Assert.Equal(expectedXml, cwXml);

            using var cr = fastCtx.Options.CreateReader(new StringReader(cwXml));
            cr.MoveToContent();
            Assert.True(fastCtx.TryDeserialize(typeof(SgColCustomNamesAndNsModel), cr, out object? coreObj));
            var coreParsed = Assert.IsType<SgColCustomNamesAndNsModel>(coreObj);
            Assert.Equal([1, null, 2], coreParsed.CustomImmNullableInts.ToArray());
            Assert.Equal([null, "", "val"], coreParsed.UnboundItems);
        }
    }

    [Fact]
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
            Assert.True(fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), utf8, out object? raw));
            var parsed = Assert.IsType<SgColNonNullableImmModel>(raw);
            Assert.False(parsed.Scores.IsDefault);
            Assert.Empty(parsed.Scores);
            Assert.True(parsed.MaybeScores.HasValue && !parsed.MaybeScores.Value.IsDefault && parsed.MaybeScores.Value.IsEmpty);
            Assert.False(parsed.Children.IsDefault);
            Assert.Empty(parsed.Children);
            Assert.True(parsed.MaybeChildren.HasValue && !parsed.MaybeChildren.Value.IsDefault && parsed.MaybeChildren.Value.IsEmpty);

            using var cr = fastCtx.Options.CreateReader(new StringReader(emptyXml));
            cr.MoveToContent();
            Assert.True(fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), cr, out object? coreRaw));
            var coreParsed = Assert.IsType<SgColNonNullableImmModel>(coreRaw);
            Assert.False(coreParsed.Scores.IsDefault);
            Assert.True(coreParsed.MaybeScores.HasValue && !coreParsed.MaybeScores.Value.IsDefault);
            Assert.False(coreParsed.Children.IsDefault);
            Assert.True(coreParsed.MaybeChildren.HasValue && !coreParsed.MaybeChildren.Value.IsDefault);
        }

        // 2. Absent elements preserve property initializers
        byte[] absentXml = "<SgColNonNullableImmModel></SgColNonNullableImmModel>"u8.ToArray();
        Assert.True(fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), absentXml, out object? absentObj));
        var absent = Assert.IsType<SgColNonNullableImmModel>(absentObj);
        Assert.Equal([42], absent.Scores.ToArray());
        Assert.Equal([43], absent.MaybeScores!.Value.ToArray());

        // 3. xsi:nil="true" on nullable ImmutableArray<T>? (scalar AND PendingBuffer struct child AND class child) -> null on FastRead & CoreReader
        const string nilNullableXml =
            "<SgColAllContainersModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<NullableImmScores xsi:nil=\"true\" /><NullableImmChildren xsi:nil=\"true\" /><NullableImmBigChildren xsi:nil=\"true\" />" +
            "</SgColAllContainersModel>";
        Assert.True(fastCtx.TryDeserialize(typeof(SgColAllContainersModel), Encoding.UTF8.GetBytes(nilNullableXml), out object? nilNullableObj));
        var nilNullable = Assert.IsType<SgColAllContainersModel>(nilNullableObj);
        Assert.Null(nilNullable.NullableImmScores);
        Assert.Null(nilNullable.NullableImmChildren);
        Assert.Null(nilNullable.NullableImmBigChildren);

        using (var cr = fastCtx.Options.CreateReader(new StringReader(nilNullableXml)))
        {
            cr.MoveToContent();
            Assert.True(fastCtx.TryDeserialize(typeof(SgColAllContainersModel), cr, out object? coreNilObj));
            var coreNil = Assert.IsType<SgColAllContainersModel>(coreNilObj);
            Assert.Null(coreNil.NullableImmScores);
            Assert.Null(coreNil.NullableImmChildren);
            Assert.Null(coreNil.NullableImmBigChildren);
        }

        // 4. xsi:nil="true" on non-nullable ImmutableArray<T> -> FastRead declines, public Deserialize & CoreReader throw XmlProcessingException
        const string nilNonNullableXml =
            "<SgColNonNullableImmModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Scores xsi:nil=\"true\" /></SgColNonNullableImmModel>";
        byte[] nilNonNullableUtf8 = Encoding.UTF8.GetBytes(nilNonNullableXml);
        Assert.False(fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), nilNonNullableUtf8, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgColNonNullableImmModel>(nilNonNullableUtf8, fastCtx));
        using (var cr = fastCtx.Options.CreateReader(new StringReader(nilNonNullableXml)))
        {
            cr.MoveToContent();
            Assert.Throws<XmlProcessingException>(() => fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), cr, out _));
        }

        // 5. default(ImmutableArray<T>) throws InvalidOperationException (NEVER NullReferenceException!) on FastWrite, CoreWriter, PipeStream (wrapped & unwrapped, nullable & non-nullable)
        var defaultNonNullable = new SgColNonNullableImmModel { Scores = default };
        Assert.Throws<InvalidOperationException>(() => fastCtx.TrySerialize(typeof(SgColNonNullableImmModel), defaultNonNullable, out byte[]? _));
        using (var cwStream = new MemoryStream())
        using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            Assert.Throws<InvalidOperationException>(() => fastCtx.TrySerialize(typeof(SgColNonNullableImmModel), defaultNonNullable, cw));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SerializeViaFastPipeAsync(fastCtx, defaultNonNullable));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SerializeViaFastPipeAsync(
            new SgColFastContext(new XmlSerializerOptions { DefaultBufferSize = 128 }), defaultNonNullable));

        var defaultInsideNullable = new SgColOnlyNullableImmModel { MaybeScores = default(ImmutableArray<int>) };
        Assert.Throws<InvalidOperationException>(() => fastCtx.TrySerialize(typeof(SgColOnlyNullableImmModel), defaultInsideNullable, out byte[]? _));
        using (var cwStream = new MemoryStream())
        using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            Assert.Throws<InvalidOperationException>(() => fastCtx.TrySerialize(typeof(SgColOnlyNullableImmModel), defaultInsideNullable, cw));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SerializeViaFastPipeAsync(fastCtx, defaultInsideNullable));

        var defaultUnwrapped = new SgColUnwrappedDefaultImmModel { UnwrappedImm = default };
        Assert.Throws<InvalidOperationException>(() => fastCtx.TrySerialize(typeof(SgColUnwrappedDefaultImmModel), defaultUnwrapped, out byte[]? _));
        using (var cwStream = new MemoryStream())
        using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
            Assert.Throws<InvalidOperationException>(() => fastCtx.TrySerialize(typeof(SgColUnwrappedDefaultImmModel), defaultUnwrapped, cw));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SerializeViaFastPipeAsync(fastCtx, defaultUnwrapped));

        // 6. Ownership isolation: two deserializations produce distinct underlying arrays
        byte[] scoresXml = "<SgColNonNullableImmModel><Scores><Item>1</Item><Item>2</Item></Scores></SgColNonNullableImmModel>"u8.ToArray();
        Assert.True(fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), scoresXml, out object? aObj));
        Assert.True(fastCtx.TryDeserialize(typeof(SgColNonNullableImmModel), scoresXml, out object? bObj));
        var aArr = ((SgColNonNullableImmModel)aObj!).Scores;
        var bArr = ((SgColNonNullableImmModel)bObj!).Scores;
        Assert.NotSame(ImmutableCollectionsMarshal.AsArray(aArr), ImmutableCollectionsMarshal.AsArray(bArr));
    }

    [Fact]
    public async Task ImmutableArray_WhenWritingDefault_BailsOutForReachableNonNullable_AndKeepsSiblingsAndNullableOnlyOnFastPath()
    {
        var wwdOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        var wwdCtx = new SgColFastContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });

        // 1. Direct non-nullable ImmutableArray model bails out on FastWrite, CoreWriter, PipeStream -> XmlSerializer throws NotSupportedException
        var nonNullModel = new SgColNonNullableImmModel { Scores = [1, 2] };
        Assert.False(wwdCtx.TrySerialize(typeof(SgColNonNullableImmModel), nonNullModel, out byte[]? _));
        Assert.False(wwdCtx.TrySerialize(typeof(SgColNonNullableImmModel), nonNullModel, new ArrayBufferWriter<byte>()));
        using (var cwStream = new MemoryStream())
        using (CoreXmlWriter cw = wwdCtx.Options.CreateCandidateWriter(cwStream))
            Assert.False(wwdCtx.TrySerialize(typeof(SgColNonNullableImmModel), nonNullModel, cw));
        Assert.False(wwdCtx.TrySerializeAsync(typeof(SgColNonNullableImmModel), nonNullModel, new Pipe().Writer, CancellationToken.None, out _));

        Assert.Throws<NotSupportedException>(() => S.Serialize(nonNullModel, wwdOpts));
        Assert.Throws<NotSupportedException>(() => S.Serialize(nonNullModel, wwdCtx));

        // 2. Parent reaching non-nullable ImmutableArray child also bails out -> throws NotSupportedException when child is non-null
        var parentModel = new SgColParentOfNonNullableImmModel { Id = 1, Inner = nonNullModel };
        Assert.False(wwdCtx.TrySerialize(typeof(SgColParentOfNonNullableImmModel), parentModel, out byte[]? _));
        Assert.False(wwdCtx.TrySerializeAsync(typeof(SgColParentOfNonNullableImmModel), parentModel, new Pipe().Writer, CancellationToken.None, out _));
        Assert.Throws<NotSupportedException>(() => S.Serialize(parentModel, wwdOpts));
        Assert.Throws<NotSupportedException>(() => S.Serialize(parentModel, wwdCtx));

        // 3. Model with ONLY nullable ImmutableArray<T>? STILL hits fast path under WhenWritingDefault!
        var nullableOnly = new SgColOnlyNullableImmModel { Zero = 0, MaybeScores = null, Tags = new(["a"], StringComparer.Ordinal), Values = [1, null] };
        string expectedNullableOnly = S.Serialize(nullableOnly, wwdOpts);
        Assert.True(wwdCtx.TrySerialize(typeof(SgColOnlyNullableImmModel), nullableOnly, out byte[]? noBytes));
        Assert.Equal(expectedNullableOnly, Encoding.UTF8.GetString(noBytes!));
        Assert.DoesNotContain("MaybeScores", expectedNullableOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("Zero", expectedNullableOnly, StringComparison.Ordinal);
        Assert.Equal(expectedNullableOnly, await SerializeViaFastPipeAsync(wwdCtx, nullableOnly));

        // 4. Plain sibling model in the SAME context STILL hits fast path under WhenWritingDefault!
        var sibling = new SgColPlainSiblingModel { Count = 0, Ids = [1, 2] };
        string expectedSibling = S.Serialize(sibling, wwdOpts);
        Assert.True(wwdCtx.TrySerialize(typeof(SgColPlainSiblingModel), sibling, out byte[]? sibBytes));
        Assert.Equal(expectedSibling, Encoding.UTF8.GetString(sibBytes!));
        Assert.Equal(expectedSibling, await SerializeViaFastPipeAsync(wwdCtx, sibling));
    }

    [Fact]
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
        Assert.Equal(expected, streamed);

        Assert.True(fastCtx.TryDeserialize(typeof(SgColLargeStreamingModel), Encoding.UTF8.GetBytes(streamed), out object? backObj));
        var back = Assert.IsType<SgColLargeStreamingModel>(backObj);
        Assert.Equal(500, back.BigSet!.Count);
        Assert.True(back.BigSet.SetEquals(large.BigSet));
        Assert.Equal(400, back.BigImm.Length);
        Assert.Equal(large.BigImm.ToArray(), back.BigImm.ToArray());
        Assert.Equal(large.BigObjModel, back.BigObjModel);
        Assert.Equal(large.BigRoNullable, back.BigRoNullable);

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
        Assert.Equal(1, backing.EnumerationCount);
        Assert.Equal(0, backing.IndexerReads);
    }

    [Fact]
    public void StrictNilRejection_NonSelfClosingWhitespaceNil_Deduplication_IsNullableFalse_AndInitOnly()
    {
        var fastCtx = SgColFastContext.Default;

        // 1. Non-nullable value-type items reject xsi:nil="true" cleanly
        const string badIntNil = "<SgColStrictValueItemsModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Ints><Item xsi:nil=\"true\" /></Ints></SgColStrictValueItemsModel>";
        Assert.False(fastCtx.TryDeserialize(typeof(SgColStrictValueItemsModel), Encoding.UTF8.GetBytes(badIntNil), out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgColStrictValueItemsModel>(badIntNil, fastCtx));

        const string badDateNil = "<SgColStrictValueItemsModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Dates><Item xsi:nil=\"true\" /></Dates></SgColStrictValueItemsModel>";
        Assert.False(fastCtx.TryDeserialize(typeof(SgColStrictValueItemsModel), Encoding.UTF8.GetBytes(badDateNil), out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgColStrictValueItemsModel>(badDateNil, fastCtx));

        // 2. Non-self-closing xsi:nil="true" with whitespace inside nullable item + HashSet deduplication
        const string wsNilAndDupXml =
            "<SgColNullableItemsModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<NullableIntArray><Item>1</Item><Item xsi:nil=\"true\">   </Item><Item>2</Item></NullableIntArray>" +
            "<NullableLongISet><Item>5</Item><Item>5</Item><Item xsi:nil=\"true\" /><Item xsi:nil=\"true\" /></NullableLongISet>" +
            "</SgColNullableItemsModel>";
        Assert.True(fastCtx.TryDeserialize(typeof(SgColNullableItemsModel), Encoding.UTF8.GetBytes(wsNilAndDupXml), out object? wsObj));
        var wsParsed = Assert.IsType<SgColNullableItemsModel>(wsObj);
        Assert.Equal([1, null, 2], wsParsed.NullableIntArray);
        Assert.Equal(2, wsParsed.NullableLongISet!.Count);
        Assert.True(wsParsed.NullableLongISet.SetEquals([5L, null]));

        // 3. [XmlArrayItem(IsNullable = false)] and [XmlArray(IsNullable = false)] engage the direct fast path and match reflection
        var nonNullItemAttr = new SgColNonNullableArrayItemAttrModel { Values = [1, null, 2] };
        Assert.True(fastCtx.TrySerialize(typeof(SgColNonNullableArrayItemAttrModel), nonNullItemAttr, out byte[]? nonNullItemBytes));
        string expectedNoNilItems = S.Serialize(nonNullItemAttr);
        Assert.Equal(expectedNoNilItems, Encoding.UTF8.GetString(nonNullItemBytes!));
        Assert.Equal(expectedNoNilItems, S.Serialize(nonNullItemAttr, fastCtx));
        Assert.DoesNotContain("xsi:nil", expectedNoNilItems, StringComparison.Ordinal);
        Assert.True(fastCtx.TryDeserialize(typeof(SgColNonNullableArrayItemAttrModel), nonNullItemBytes!, out object? nonNullItemBackObj));
        var nonNullItemBack = Assert.IsType<SgColNonNullableArrayItemAttrModel>(nonNullItemBackObj);
        Assert.Equal([1, 2], nonNullItemBack.Values);

        var nonNullArrayAttr = new SgColNonNullableArrayAttrModel { Nums = null };
        Assert.True(fastCtx.TrySerialize(typeof(SgColNonNullableArrayAttrModel), nonNullArrayAttr, out byte[]? nonNullArrayBytes));
        string expectedNoNilArray = S.Serialize(nonNullArrayAttr);
        Assert.Equal(expectedNoNilArray, Encoding.UTF8.GetString(nonNullArrayBytes!));
        Assert.Equal(expectedNoNilArray, S.Serialize(nonNullArrayAttr, fastCtx));
        Assert.True(fastCtx.TryDeserialize(typeof(SgColNonNullableArrayAttrModel), nonNullArrayBytes!, out object? nonNullArrayBackObj));
        var nonNullArrayBack = Assert.IsType<SgColNonNullableArrayAttrModel>(nonNullArrayBackObj);
        Assert.Null(nonNullArrayBack.Nums);

        // 4. PreserveInitOnlyPropertyDefaults with ImmutableArray, HashSet, Collection
        var initCtx = SgColInitOnlyFastContext.Default;
        var initSample = new SgColInitOnlyModel
        {
            RequiredImm = [10, 20],
            Tags = new(["a", null], StringComparer.Ordinal),
            Numbers = [1, null, 3],
        };
        Assert.True(initCtx.TrySerialize(typeof(SgColInitOnlyModel), initSample, out byte[]? initBytes));
        Assert.Equal(S.Serialize(initSample, initCtx.Options), Encoding.UTF8.GetString(initBytes!));
        Assert.True(initCtx.TryDeserialize(typeof(SgColInitOnlyModel), initBytes!, out object? initObj));
        var initBack = Assert.IsType<SgColInitOnlyModel>(initObj);
        Assert.Equal([10, 20], initBack.RequiredImm.ToArray());
        Assert.True(initBack.Tags.SetEquals(["a", null]));
        Assert.Equal([1, null, 3], initBack.Numbers);

        // Omitting optional init-only HashSet/Collection preserves their initializer defaults
        byte[] minimalInitXml = "<SgColInitOnlyModel><RequiredImm><Item>5</Item></RequiredImm></SgColInitOnlyModel>"u8.ToArray();
        Assert.True(initCtx.TryDeserialize(typeof(SgColInitOnlyModel), minimalInitXml, out object? minInitObj));
        var minInit = Assert.IsType<SgColInitOnlyModel>(minInitObj);
        Assert.Equal([5], minInit.RequiredImm.ToArray());
        Assert.True(minInit.Tags.SetEquals(["default-tag"]));
        Assert.Equal([99], minInit.Numbers);
    }

#if NET11_0_OR_GREATER
    [Fact]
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
        Assert.Equal(expected, S.Serialize(sample, metaCtx));

        Assert.True(fastCtx.TrySerialize(typeof(SgColNet11NullableNumericItemsModel), sample, out byte[]? fastBytes));
        Assert.Equal(expected, Encoding.UTF8.GetString(fastBytes!));

        Assert.Equal(expected, await SerializeViaFastPipeAsync(fastCtx, sample));

        Assert.True(fastCtx.TryDeserialize(typeof(SgColNet11NullableNumericItemsModel), fastBytes!, out object? fastObj));
        var back = Assert.IsType<SgColNet11NullableNumericItemsModel>(fastObj);
        Assert.Equal(sample.Dec64s, back.Dec64s);
        Assert.Equal(sample.Bf16s!.Value.ToArray(), back.Bf16s!.Value.ToArray());
        Assert.True(back.Dec32Set!.SetEquals(sample.Dec32Set!));
        Assert.Equal(sample.Dec128Col, back.Dec128Col);
        Assert.Equal(sample.UnwrappedDec64s, back.UnwrappedDec64s);

        using var cwStream = new MemoryStream();
        using (CoreXmlWriter cw = fastCtx.Options.CreateCandidateWriter(cwStream))
        {
            Assert.True(fastCtx.TrySerialize(typeof(SgColNet11NullableNumericItemsModel), sample, cw));
            cw.Flush();
        }
        string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
        Assert.Equal(expected, cwXml);

        using var cr = fastCtx.Options.CreateReader(new StringReader(cwXml));
        cr.MoveToContent();
        Assert.True(fastCtx.TryDeserialize(typeof(SgColNet11NullableNumericItemsModel), cr, out object? coreObj));
        var coreBack = Assert.IsType<SgColNet11NullableNumericItemsModel>(coreObj);
        Assert.Equal(sample.Dec64s, coreBack.Dec64s);
        Assert.Equal(sample.Dec128Col, coreBack.Dec128Col);
    }
#endif

    private static async Task<string> SerializeViaFastPipeAsync<T>(XmlSerializerContext ctx, T value)
    {
        var pipe = new Pipe();
        Assert.True(ctx.TrySerializeAsync(typeof(T), value, pipe.Writer, CancellationToken.None, out Task? task));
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
