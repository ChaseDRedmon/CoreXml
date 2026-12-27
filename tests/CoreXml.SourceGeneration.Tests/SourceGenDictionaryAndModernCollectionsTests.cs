#pragma warning disable MA0002 // Test inputs construct dictionaries/sets/maps with default or ordinal comparers to test serialization parity.
#pragma warning disable MA0024 // Explicitly verifies BCL EqualityComparer<string>.Default identity on deserialized dictionaries and FrozenSet<string>.
#pragma warning disable CXML2051 // Explicitly tests GenerationMode.Metadata parity alongside GenerationMode.Default.
using System.Buffers;
using System.Collections;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Numerics;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// =========================================================================
// Source-Generated Models & Contexts for #1356
// =========================================================================

public enum SgDictStatus
{
    None = 0,
    Active = 1,
    [XmlEnum("archived-v2")]
    Archived = 2,
}

[Flags]
public enum SgDictFlags
{
    None = 0,
    Read = 1,
    Write = 2,
    Exec = 4,
}

public sealed class SgDictChild
{
    [XmlAttribute("code")]
    public string? Code { get; set; }

    public int Score { get; set; }

    public string? Note { get; set; }
}

public sealed class SgDictTextChild
{
    [XmlAttribute("lang")]
    public string? Lang { get; set; }

    [XmlText]
    public string? Text { get; set; }
}

public class SgDictBaseItem
{
    public int Id { get; set; }
}

public sealed class SgDictDerivedItem : SgDictBaseItem
{
    public string? Extra { get; set; }
}

public sealed class SgPolymorphicDictHolder
{
    public Dictionary<string, SgDictBaseItem>? Items { get; set; }
}

public sealed class SgRichDictEnvelope
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    public Dictionary<string, int>? IntMap { get; set; }
    public IDictionary<string, string?>? StringMap { get; set; }
    public IReadOnlyDictionary<string, int?>? NullableIntMap { get; set; }
    public FrozenDictionary<string, decimal>? FrozenDecimalMap { get; set; }
    public ImmutableDictionary<string, SgDictStatus>? ImmutableEnumMap { get; set; }
    public Dictionary<string, SgDictFlags?>? NullableFlagsMap { get; set; }
    public Dictionary<string, byte[]?>? BinaryMap { get; set; }
    public Dictionary<string, Uri?>? UriMap { get; set; }
    public Dictionary<string, Version?>? VersionMap { get; set; }
    public Dictionary<string, SgDictChild?>? ChildMap { get; set; }
    public FrozenDictionary<string, SgDictTextChild?>? TextChildMap { get; set; }
    public Dictionary<string, List<int>>? ListMap { get; set; }
    public Dictionary<string, FrozenSet<string>>? FrozenSetMap { get; set; }
    public Dictionary<string, ReadOnlyCollection<SgDictChild>>? ReadOnlyChildListMap { get; set; }
    public Dictionary<string, ImmutableArray<int>>? ImmArrayMap { get; set; }
    public Dictionary<string, ImmutableArray<int>?>? NullableImmArrayMap { get; set; }
    public Dictionary<string, Dictionary<string, int>>? NestedDictMap { get; set; }
    public FrozenDictionary<string, FrozenDictionary<string, int>>? FrozenNestedDictMap { get; set; }
}

public sealed class SgModernScalarDictModel
{
    public Dictionary<string, Half>? HalfMap { get; set; }
    public Dictionary<string, Int128>? Int128Map { get; set; }
    public Dictionary<string, UInt128>? UInt128Map { get; set; }
    public Dictionary<string, BigInteger>? BigIntMap { get; set; }
    public Dictionary<string, Rune>? RuneMap { get; set; }
    public Dictionary<string, IPAddress?>? IpMap { get; set; }
    public Dictionary<string, IPNetwork>? NetMap { get; set; }
    public Dictionary<string, IPEndPoint?>? EndPointMap { get; set; }
    public Dictionary<string, TimeZoneInfo?>? TzMap { get; set; }
    public Dictionary<string, CultureInfo?>? CultureMap { get; set; }
    public Dictionary<string, Complex>? ComplexMap { get; set; }
    public Dictionary<string, Memory<byte>>? MemMap { get; set; }
    public Dictionary<string, ReadOnlyMemory<byte>>? RomMap { get; set; }
    public Dictionary<string, ArraySegment<byte>>? SegMap { get; set; }
    public Dictionary<string, XmlHexBinary>? HexMap { get; set; }
    public Dictionary<string, DateOnly>? DateOnlyMap { get; set; }
    public Dictionary<string, TimeOnly>? TimeOnlyMap { get; set; }
    public Dictionary<string, DateTimeOffset>? DtoMap { get; set; }
    public Dictionary<string, Guid>? GuidMap { get; set; }
    public Dictionary<string, XmlQualifiedName?>? QNameMap { get; set; }
    public Dictionary<string, XmlExpandedName?>? ENameMap { get; set; }
}

[XmlRoot("SgNsDictEnvelope", Namespace = "urn:sg-env")]
public sealed class SgNamespacedDictModel
{
    [XmlElement("DefaultNsMap", Namespace = "urn:sg-env")]
    public Dictionary<string, string?>? DefaultNsMap { get; set; }

    [XmlElement("CustomNsMap", Namespace = "urn:sg-custom-map")]
    public FrozenDictionary<string, int?>? CustomNsMap { get; set; }

    [XmlElement("EmptyNsMap", Namespace = "")]
    public ImmutableDictionary<string, SgDictChild?>? EmptyNsMap { get; set; }
}

public sealed class SgNullableContractModel
{
    public Dictionary<string, int> RequiredMap { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, int>? OptionalMap { get; set; }
    public FrozenSet<string> RequiredSet { get; set; } = FrozenSet<string>.Empty;
    public ReadOnlyCollection<int> RequiredRoList { get; set; } = ReadOnlyCollection<int>.Empty;

    [DefaultValue("default-tag")]
    public string Tag { get; set; } = "init";
}

public sealed class SgModernCollectionsModel
{
    public FrozenSet<int>? FrozenInts { get; set; }
    public FrozenSet<string?>? FrozenStrings { get; set; }
    public FrozenSet<int?>? FrozenNullableInts { get; set; }
    public FrozenSet<SgDictStatus>? FrozenEnums { get; set; }
    public FrozenSet<SgDictChild>? FrozenChildren { get; set; }

    public ReadOnlyCollection<int>? RoInts { get; set; }
    public ReadOnlyCollection<string?>? RoStrings { get; set; }
    public ReadOnlyCollection<int?>? RoNullableInts { get; set; }
    public ReadOnlyCollection<SgDictStatus>? RoEnums { get; set; }
    public ReadOnlyCollection<SgDictChild?>? RoChildren { get; set; }

    [XmlArrayItem("Tag")]
    public FrozenSet<string>? NamedFrozenTags { get; set; }

    [XmlArrayItem("Entry")]
    public ReadOnlyCollection<long>? NamedRoLongs { get; set; }

    [XmlElement("FlatFrozen")]
    public FrozenSet<string>? UnwrappedFrozen { get; set; }

    [XmlElement("FlatRo")]
    public ReadOnlyCollection<int>? UnwrappedRo { get; set; }

    [XmlElement("FlatRoChild")]
    public ReadOnlyCollection<SgDictChild>? UnwrappedRoChildren { get; set; }
}

public sealed class SgSingleEnumRoModel
{
    public ReadOnlyCollection<string>? Items { get; set; }
}

public sealed class SgStreamingDictModel
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    public Dictionary<string, int>? IntMap { get; set; }
    public IDictionary<string, string?>? StringMap { get; set; }
    public FrozenDictionary<string, decimal>? FrozenDecimalMap { get; set; }
    public Dictionary<string, SgDictChild?>? ChildMap { get; set; }
    public Dictionary<string, Dictionary<string, int>>? NestedDictMap { get; set; }
}

public sealed class SgDeepNestedDictModel
{
    // Depth 5 (exceeds MaxNestedFastDictionaryValueDepth == 4) -> must cleanly decline fast path and use metadata/general fallback.
    public Dictionary<string, Dictionary<string, Dictionary<string, Dictionary<string, Dictionary<string, Dictionary<string, int>>>>>>? Deep { get; set; }
}

public sealed class SgPurityDictChild
{
    public static int CtorCalls;

    public SgPurityDictChild() => Interlocked.Increment(ref CtorCalls);

    public string? Name { get; set; }
}

public sealed class SgPurityDictEnvelope
{
    public Dictionary<string, SgPurityDictChild>? Map { get; set; }
    public int Trailing { get; set; }
}

public sealed class SgCustomHashChild
{
    public static int HashCalls;
    public static int EqualsCalls;

    public int Key { get; set; }
    public string? Label { get; set; }

    public override int GetHashCode()
    {
        Interlocked.Increment(ref HashCalls);
        return Key;
    }

    public override bool Equals(object? obj)
    {
        Interlocked.Increment(ref EqualsCalls);
        return obj is SgCustomHashChild other && other.Key == Key;
    }
}

public sealed class SgPurityFrozenSetEnvelope
{
    public FrozenSet<SgCustomHashChild>? Items { get; set; }
    public int Trailing { get; set; }
}

[DataContract(Name = "SgDcDictStatus", Namespace = "urn:sg:dc:1356")]
public enum SgDcDictStatus
{
    [EnumMember(Value = "draft")]
    Draft = 0,
    [EnumMember(Value = "live")]
    Live = 1,
}

[DataContract(Name = "SgDcChild", Namespace = "urn:sg:dc:1356")]
public sealed class SgDcChild
{
    [DataMember(Order = 1)]
    public string? Code { get; set; }

    [DataMember(Order = 2)]
    public int Amount { get; set; }
}

[DataContract(Name = "SgDcChildWithBuffer", Namespace = "urn:sg:dc:1356")]
public sealed class SgDcChildWithBuffer
{
    [DataMember(Order = 1)]
    public string? Label { get; set; }

    [DataMember(Order = 2)]
    public List<SgDcChild>? SubItems { get; set; }
}

[DataContract(Name = "SgDcDictWithBufferedChildEnvelope", Namespace = "urn:sg:dc:1356")]
public sealed class SgDcDictWithBufferedChildEnvelope
{
    [DataMember(Order = 1)]
    public Dictionary<string, SgDcChildWithBuffer?>? ByName { get; set; }

    [DataMember(Order = 2)]
    public Dictionary<int, SgDcChildWithBuffer?>? ById { get; set; }
}

[DataContract(Name = "SgDcDictAndModernEnvelope", Namespace = "urn:sg:dc:1356")]
public sealed class SgDcDictAndModernEnvelope
{
    [DataMember(Order = 1)]
    public Dictionary<string, int>? Scores { get; set; }

    [DataMember(Order = 2)]
    public Dictionary<int, string?>? IndexedLabels { get; set; }

    [DataMember(Order = 3)]
    public IDictionary<string, SgDcChild?>? Children { get; set; }

    [DataMember(Order = 4)]
    public IReadOnlyDictionary<string, SgDcDictStatus>? Statuses { get; set; }

    [DataMember(Order = 5)]
    public FrozenDictionary<string, DateTimeOffset>? Timestamps { get; set; }

    [DataMember(Order = 6)]
    public ImmutableDictionary<string, decimal?>? Adjustments { get; set; }

    [DataMember(Order = 7)]
    public FrozenSet<int>? Codes { get; set; }

    [DataMember(Order = 8)]
    public ReadOnlyCollection<SgDcChild>? OrderedChildren { get; set; }

    [DataMember(Order = 9, EmitDefaultValue = false)]
    public Dictionary<string, string>? OptionalMeta { get; set; }
}

[XmlSerializable(typeof(SgRichDictEnvelope))]
[XmlSerializable(typeof(SgModernScalarDictModel))]
[XmlSerializable(typeof(SgNamespacedDictModel))]
[XmlSerializable(typeof(SgNullableContractModel))]
[XmlSerializable(typeof(SgModernCollectionsModel))]
[XmlSerializable(typeof(SgSingleEnumRoModel))]
[XmlSerializable(typeof(SgStreamingDictModel))]
[XmlSerializable(typeof(SgPolymorphicDictHolder))]
[XmlSerializable(typeof(SgDeepNestedDictModel))]
[XmlSerializable(typeof(SgPurityDictEnvelope))]
[XmlSerializable(typeof(SgPurityFrozenSetEnvelope))]
public partial class SgDictDefaultContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(SgRichDictEnvelope))]
[XmlSerializable(typeof(SgModernScalarDictModel))]
[XmlSerializable(typeof(SgNamespacedDictModel))]
[XmlSerializable(typeof(SgNullableContractModel))]
[XmlSerializable(typeof(SgModernCollectionsModel))]
[XmlSerializable(typeof(SgSingleEnumRoModel))]
[XmlSerializable(typeof(SgStreamingDictModel))]
[XmlSerializable(typeof(SgPolymorphicDictHolder))]
[XmlSerializable(typeof(SgDeepNestedDictModel))]
[XmlSerializable(typeof(SgPurityDictEnvelope))]
[XmlSerializable(typeof(SgPurityFrozenSetEnvelope))]
public partial class SgDictMetadataContext : XmlSerializerContext;

[XmlSerializable(typeof(Dictionary<string, int>))]
[XmlSerializable(typeof(IDictionary<string, string?>))]
[XmlSerializable(typeof(IReadOnlyDictionary<string, SgDictChild?>))]
[XmlSerializable(typeof(FrozenDictionary<string, decimal>))]
[XmlSerializable(typeof(ImmutableDictionary<string, SgDictStatus>))]
[XmlSerializable(typeof(Dictionary<string, Dictionary<string, int>>))]
[XmlSerializable(typeof(FrozenSet<int>))]
[XmlSerializable(typeof(FrozenSet<SgDictChild>))]
[XmlSerializable(typeof(ReadOnlyCollection<int>))]
[XmlSerializable(typeof(ReadOnlyCollection<SgDictChild>))]
public partial class SgRootDictAndCollectionContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(Dictionary<string, int>))]
[XmlSerializable(typeof(IDictionary<string, string?>))]
[XmlSerializable(typeof(IReadOnlyDictionary<string, SgDictChild?>))]
[XmlSerializable(typeof(FrozenDictionary<string, decimal>))]
[XmlSerializable(typeof(ImmutableDictionary<string, SgDictStatus>))]
[XmlSerializable(typeof(Dictionary<string, Dictionary<string, int>>))]
[XmlSerializable(typeof(FrozenSet<int>))]
[XmlSerializable(typeof(FrozenSet<SgDictChild>))]
[XmlSerializable(typeof(ReadOnlyCollection<int>))]
[XmlSerializable(typeof(ReadOnlyCollection<SgDictChild>))]
public partial class SgRootDictAndCollectionMetadataContext : XmlSerializerContext;

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(SgDcDictAndModernEnvelope))]
[XmlSerializable(typeof(SgDcDictWithBufferedChildEnvelope))]
public partial class SgDcDictAndModernDefaultContext : XmlSerializerContext;

[XmlSourceGenerationOptions(UseDataContractAttributes = true, GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(SgDcDictAndModernEnvelope))]
[XmlSerializable(typeof(SgDcDictWithBufferedChildEnvelope))]
public partial class SgDcDictAndModernMetadataContext : XmlSerializerContext;

public sealed class SourceGenDictionaryAndModernCollectionsTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> s_references = CoreXml.TestSupport.RoslynTestReferences.Full;

    private sealed class DelegateKeyPolicy(Func<string, string> convert) : XmlNamingPolicy
    {
        public override string ConvertName(string name) => convert(name);
    }

    private sealed class CountingList<T>(IList<T> inner) : IList<T>
    {
        public int GetEnumeratorCalls { get; private set; }
        public int IndexerCalls { get; private set; }

        public T this[int index]
        {
            get { IndexerCalls++; return inner[index]; }
            set => inner[index] = value;
        }

        public int Count => inner.Count;
        public bool IsReadOnly => true;
        public void Add(T item) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public bool Contains(T item) => inner.Contains(item);
        public void CopyTo(T[] array, int arrayIndex) => inner.CopyTo(array, arrayIndex);
        public int IndexOf(T item) => inner.IndexOf(item);
        public void Insert(int index, T item) => throw new NotSupportedException();
        public bool Remove(T item) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();

        public IEnumerator<T> GetEnumerator()
        {
            GetEnumeratorCalls++;
            return inner.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static async Task<(string Xml, int ReadChunks)> SerializeSmallPipeAsync<T>(
        T value,
        XmlSerializerContext ctx,
        bool expectFastPipe)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 1024, resumeWriterThreshold: 512));
        int chunks = 0;
        Task writeTask = Task.Run(async () =>
        {
            try
            {
                if (expectFastPipe)
                {
                    ctx.TrySerializeAsync(typeof(T), value, pipe.Writer, CancellationToken.None, out Task? fastTask).ShouldBeTrue();
                    _ = fastTask.ShouldNotBeNull();
                    await fastTask!;
                }
                else
                {
                    await S.SerializeAsync(pipe.Writer, value, ctx);
                }
            }
            finally
            {
                await pipe.Writer.CompleteAsync();
            }
        });

        using var ms = new MemoryStream();
        while (true)
        {
            ReadResult read = await pipe.Reader.ReadAsync();
            if (!read.Buffer.IsEmpty)
            {
                chunks++;
                foreach (ReadOnlyMemory<byte> seg in read.Buffer)
                    ms.Write(seg.Span);
            }
            pipe.Reader.AdvanceTo(read.Buffer.End);
            if (read.IsCompleted) break;
        }
        await pipe.Reader.CompleteAsync();
        await writeTask;
        return (Encoding.UTF8.GetString(ms.ToArray()), chunks);
    }

    private static SgRichDictEnvelope CreateRichEnvelope() => new()
    {
        Id = "ENV-1356",
        IntMap = new Dictionary<string, int>
        {
            ["one"] = 1,
            ["a&b<\"'>"] = -42,
            [""] = 0,
        },
        StringMap = new Dictionary<string, string?>
        {
            ["hello"] = "world & <xml>",
            ["empty"] = string.Empty,
            ["missing"] = null,
        },
        NullableIntMap = new Dictionary<string, int?>
        {
            ["present"] = 99,
            ["absent"] = null,
        },
        FrozenDecimalMap = new Dictionary<string, decimal>
        {
            ["tax"] = 19.95m,
            ["zero"] = 0m,
        }.ToFrozenDictionary(),
        ImmutableEnumMap = ImmutableDictionary<string, SgDictStatus>.Empty
            .Add("a", SgDictStatus.Active)
            .Add("b", SgDictStatus.Archived),
        NullableFlagsMap = new Dictionary<string, SgDictFlags?>
        {
            ["rw"] = SgDictFlags.Read | SgDictFlags.Write,
            ["nil"] = null,
        },
        BinaryMap = new Dictionary<string, byte[]?>
        {
            ["raw"] = [1, 2, 3, 254, 255],
            ["empty"] = [],
            ["nil"] = null,
        },
        UriMap = new Dictionary<string, Uri?>
        {
            ["abs"] = new Uri("https://example.test/a?x=1&y=2", UriKind.Absolute),
            ["rel"] = new Uri("/rel/item", UriKind.Relative),
            ["nil"] = null,
        },
        VersionMap = new Dictionary<string, Version?>
        {
            ["v"] = new Version(10, 0, 16, 1),
            ["nil"] = null,
        },
        ChildMap = new Dictionary<string, SgDictChild?>
        {
            ["c1"] = new SgDictChild { Code = "A1", Score = 7, Note = "ok" },
            ["empty"] = new SgDictChild(),
            ["nil"] = null,
        },
        TextChildMap = new Dictionary<string, SgDictTextChild?>
        {
            ["t1"] = new SgDictTextChild { Lang = "en", Text = "hello" },
            ["nil"] = null,
        }.ToFrozenDictionary(),
        ListMap = new Dictionary<string, List<int>>
        {
            ["nums"] = [10, 20, 30],
            ["empty"] = [],
        },
        FrozenSetMap = new Dictionary<string, FrozenSet<string>>
        {
            ["tags"] = new[] { "alpha", "beta" }.ToFrozenSet(StringComparer.Ordinal),
            ["empty"] = FrozenSet<string>.Empty,
        },
        ReadOnlyChildListMap = new Dictionary<string, ReadOnlyCollection<SgDictChild>>
        {
            ["rows"] = new([new SgDictChild { Code = "R1", Score = 5, Note = "n" }]),
            ["empty"] = ReadOnlyCollection<SgDictChild>.Empty,
        },
        ImmArrayMap = new Dictionary<string, ImmutableArray<int>>
        {
            ["arr"] = [7, 8],
            ["empty"] = ImmutableArray<int>.Empty,
        },
        NullableImmArrayMap = new Dictionary<string, ImmutableArray<int>?>
        {
            ["arr"] = [3, 4],
            ["nil"] = null,
        },
        NestedDictMap = new Dictionary<string, Dictionary<string, int>>
        {
            ["outer"] = new() { ["inner"] = 123 },
            ["empty"] = new(),
        },
        FrozenNestedDictMap = new Dictionary<string, FrozenDictionary<string, int>>
        {
            ["f-outer"] = new Dictionary<string, int> { ["k"] = 55 }.ToFrozenDictionary(),
            ["f-empty"] = FrozenDictionary<string, int>.Empty,
        }.ToFrozenDictionary(),
    };

    private static void AssertRichEnvelopeEqual(SgRichDictEnvelope expected, SgRichDictEnvelope actual)
    {
        actual.Id.ShouldBe(expected.Id);
        actual.IntMap.ShouldNotBeNull();
        actual.IntMap!.Comparer.ShouldBeSameAs(EqualityComparer<string>.Default);
        actual.IntMap.ShouldBe(expected.IntMap);
        actual.StringMap.ShouldBe(expected.StringMap);
        actual.NullableIntMap.ShouldBe(expected.NullableIntMap);
        actual.FrozenDecimalMap!.Count.ShouldBe(expected.FrozenDecimalMap!.Count);
        foreach (var kv in expected.FrozenDecimalMap) actual.FrozenDecimalMap[kv.Key].ShouldBe(kv.Value);
        actual.ImmutableEnumMap!.Count.ShouldBe(expected.ImmutableEnumMap!.Count);
        foreach (var kv in expected.ImmutableEnumMap) actual.ImmutableEnumMap[kv.Key].ShouldBe(kv.Value);
        actual.NullableFlagsMap.ShouldBe(expected.NullableFlagsMap);
        actual.BinaryMap!["raw"].ShouldBe(expected.BinaryMap!["raw"]);
        actual.BinaryMap["empty"].ShouldBe(expected.BinaryMap["empty"]);
        actual.BinaryMap["nil"].ShouldBeNull();
        actual.UriMap.ShouldBe(expected.UriMap);
        actual.VersionMap.ShouldBe(expected.VersionMap);

        actual.ChildMap!["c1"]!.Code.ShouldBe("A1");
        actual.ChildMap["c1"]!.Score.ShouldBe(7);
        actual.ChildMap["c1"]!.Note.ShouldBe("ok");
        actual.ChildMap["empty"].ShouldNotBeNull();
        actual.ChildMap["nil"].ShouldBeNull();

        actual.TextChildMap!["t1"]!.Lang.ShouldBe("en");
        actual.TextChildMap["t1"]!.Text.ShouldBe("hello");
        actual.TextChildMap["nil"].ShouldBeNull();

        actual.ListMap!["nums"].ShouldBe(expected.ListMap!["nums"]);
        actual.ListMap["empty"].ShouldBeEmpty();
        actual.FrozenSetMap!["tags"].SetEquals(expected.FrozenSetMap!["tags"]).ShouldBeTrue();
        actual.FrozenSetMap["empty"].ShouldBeSameAs(FrozenSet<string>.Empty);

        actual.ReadOnlyChildListMap!["rows"].ShouldHaveSingleItem();
        actual.ReadOnlyChildListMap["rows"][0].Code.ShouldBe("R1");
        actual.ReadOnlyChildListMap["empty"].ShouldBeSameAs(ReadOnlyCollection<SgDictChild>.Empty);

        expected.ImmArrayMap!["arr"].SequenceEqual(actual.ImmArrayMap!["arr"]).ShouldBeTrue();
        (actual.ImmArrayMap["empty"].IsEmpty && !actual.ImmArrayMap["empty"].IsDefault).ShouldBeTrue();
        expected.NullableImmArrayMap!["arr"]!.Value.SequenceEqual(actual.NullableImmArrayMap!["arr"]!.Value).ShouldBeTrue();
        actual.NullableImmArrayMap["nil"].ShouldBeNull();

        actual.NestedDictMap!["outer"]["inner"].ShouldBe(123);
        actual.NestedDictMap["empty"].ShouldBeEmpty();
        actual.FrozenNestedDictMap!["f-outer"]["k"].ShouldBe(55);
        actual.FrozenNestedDictMap["f-empty"].ShouldBeSameAs(FrozenDictionary<string, int>.Empty);
    }
    [TestCase(XmlIgnoreCondition.Never,false)]
    [TestCase(XmlIgnoreCondition.Never,true)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull,false)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault,false)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault,true)]
    public async Task RichDictionaryEnvelope_DirectFastPath_MatchesReflectionAndMetadata_AcrossAllIoPaths(
        XmlIgnoreCondition ignoreCondition,
        bool writeIndented)
    {
        var baseOpts = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = ignoreCondition,
            WriteIndented = writeIndented,
            DefaultBufferSize = 512,
        };
        var defaultCtx = new SgDictDefaultContext(new XmlSerializerOptions(baseOpts));
        var metaCtx = new SgDictMetadataContext(new XmlSerializerOptions(baseOpts));
        var reflOpts = new XmlSerializerOptions(baseOpts);
        reflOpts.MakeReadOnly();

        SgRichDictEnvelope sample = CreateRichEnvelope();
        string expectedXml = S.Serialize(sample, reflOpts);

        // Metadata mode parity
        metaCtx.TrySerialize(typeof(SgRichDictEnvelope), sample, out _).ShouldBeFalse();
        S.Serialize(sample, metaCtx).ShouldBe(expectedXml);
        AssertRichEnvelopeEqual(sample, S.Deserialize<SgRichDictEnvelope>(expectedXml, metaCtx)!);

        // Direct TrySerialize: byte[], IBufferWriter<byte>, Stream, string
        defaultCtx.TrySerialize(typeof(SgRichDictEnvelope), sample, out byte[]? utf8).ShouldBeTrue();
        utf8.ShouldNotBeNull();
        Encoding.UTF8.GetString(utf8!).ShouldBe(expectedXml);

        var abw = new ArrayBufferWriter<byte>();
        defaultCtx.TrySerialize(typeof(SgRichDictEnvelope), sample, abw).ShouldBeTrue();
        Encoding.UTF8.GetString(abw.WrittenSpan).ShouldBe(expectedXml);

        using (var ms = new MemoryStream())
        {
            defaultCtx.TrySerialize(typeof(SgRichDictEnvelope), sample, ms).ShouldBeTrue();
            Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expectedXml);
        }

        defaultCtx.TrySerializeToString(typeof(SgRichDictEnvelope), sample, out string? xmlStr).ShouldBeTrue();
        xmlStr.ShouldBe(expectedXml);

        // Direct CoreXmlWriter (when !WriteIndented)
        if (!writeIndented)
        {
            using var cwMs = new MemoryStream();
            using (CoreXmlWriter cw = defaultCtx.Options.CreateCandidateWriter(cwMs))
            {
                defaultCtx.TrySerialize(typeof(SgRichDictEnvelope), sample, cw).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(cwMs.ToArray()).ShouldBe(expectedXml);
        }

        // Direct PipeWriter
        (string pipeXml, _) = await SerializeSmallPipeAsync(sample, defaultCtx, expectFastPipe: true);
        pipeXml.ShouldBe(expectedXml);

        // Direct TryDeserialize (UTF-8 span)
        defaultCtx.TryDeserialize(typeof(SgRichDictEnvelope), utf8!, out object? fastBack).ShouldBeTrue();
        AssertRichEnvelopeEqual(sample, fastBack.ShouldBeOfType<SgRichDictEnvelope>());

        // Direct TryDeserialize (CoreXmlReader)
        using (CoreXmlReader cr = defaultCtx.Options.CreateReader(new StringReader(expectedXml)))
        {
            cr.MoveToContent();
            defaultCtx.TryDeserialize(typeof(SgRichDictEnvelope), cr, out object? coreBack).ShouldBeTrue();
            AssertRichEnvelopeEqual(sample, coreBack.ShouldBeOfType<SgRichDictEnvelope>());
        }
    }

    [Test]
    public void EmptyAndNilDictionaries_PreserveEmptySingletons_AndRejectNilNonNullableValues()
    {
        var ctx = SgDictDefaultContext.Default;
        var emptySample = new SgRichDictEnvelope
        {
            Id = "EMPTY",
            IntMap = [],
            FrozenDecimalMap = FrozenDictionary<string, decimal>.Empty,
            ImmutableEnumMap = ImmutableDictionary<string, SgDictStatus>.Empty,
            ChildMap = null,
        };

        string expected = S.Serialize(emptySample);
        ctx.TrySerialize(typeof(SgRichDictEnvelope), emptySample, out byte[]? utf8).ShouldBeTrue();
        Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

        ctx.TryDeserialize(typeof(SgRichDictEnvelope), utf8!, out object? backObj).ShouldBeTrue();
        var back = backObj.ShouldBeOfType<SgRichDictEnvelope>();
        back.IntMap.ShouldNotBeNull();
        (back.IntMap!).ShouldBeEmpty();
        back.FrozenDecimalMap.ShouldBeSameAs(FrozenDictionary<string, decimal>.Empty);
        back.ImmutableEnumMap.ShouldBeSameAs(ImmutableDictionary<string, SgDictStatus>.Empty);
        back.ChildMap.ShouldBeNull();

        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(expected)))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(SgRichDictEnvelope), cr, out object? coreObj).ShouldBeTrue();
            var coreBack = coreObj.ShouldBeOfType<SgRichDictEnvelope>();
            coreBack.FrozenDecimalMap.ShouldBeSameAs(FrozenDictionary<string, decimal>.Empty);
            coreBack.ImmutableEnumMap.ShouldBeSameAs(ImmutableDictionary<string, SgDictStatus>.Empty);
            coreBack.ChildMap.ShouldBeNull();
        }

        // xsi:nil="true" on non-nullable int value or non-nullable ImmutableArray<int> must fail matching general engine.
        byte[] nilIntVal = Encoding.UTF8.GetBytes($"<SgRichDictEnvelope><IntMap><Entry key=\"a\"><Value xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" /></Entry></IntMap></SgRichDictEnvelope>");
        ctx.TryDeserialize(typeof(SgRichDictEnvelope), nilIntVal, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgRichDictEnvelope>(nilIntVal, ctx));

        byte[] nilImmVal = Encoding.UTF8.GetBytes($"<SgRichDictEnvelope><ImmArrayMap><Entry key=\"a\"><Value xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" /></Entry></ImmArrayMap></SgRichDictEnvelope>");
        ctx.TryDeserialize(typeof(SgRichDictEnvelope), nilImmVal, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgRichDictEnvelope>(nilImmVal, ctx));
    }

    // =========================================================================
    // 2. Modern BCL Scalars & Prefix-Aware QNames inside Dictionaries
    // =========================================================================

    [Test]
    public void ModernBclScalarsAndQNamesInDictionaries_EngageFastPath_AndPreservePrefixScope()
    {
        var ctx = SgDictDefaultContext.Default;
        var metaCtx = SgDictMetadataContext.Default;

        var sample = new SgModernScalarDictModel
        {
            HalfMap = new() { ["h"] = (Half)3.5f },
            Int128Map = new() { ["i"] = ((Int128)(-1) << 80) + 17 },
            UInt128Map = new() { ["u"] = ((UInt128)1 << 90) + 99 },
            BigIntMap = new() { ["b"] = BigInteger.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture) },
            RuneMap = new() { ["r"] = new Rune(0x1F600) },
            IpMap = new() { ["ip"] = IPAddress.Parse("2001:db8::42"), ["nil"] = null },
            NetMap = new() { ["net"] = new IPNetwork(IPAddress.Parse("10.0.0.0"), 8) },
            EndPointMap = new() { ["ep"] = new IPEndPoint(IPAddress.Loopback, 8443), ["nil"] = null },
            TzMap = new() { ["tz"] = TimeZoneInfo.Utc, ["nil"] = null },
            CultureMap = new() { ["inv"] = CultureInfo.InvariantCulture, ["en"] = CultureInfo.GetCultureInfo("en-US"), ["nil"] = null },
            ComplexMap = new() { ["c"] = new Complex(1.5, -2.25) },
            MemMap = new() { ["m"] = new Memory<byte>(new byte[] { 1, 2, 3 }) },
            RomMap = new() { ["r"] = new ReadOnlyMemory<byte>(new byte[] { 4, 5 }) },
            SegMap = new() { ["s"] = new ArraySegment<byte>(new byte[] { 9, 10, 11, 12 }, 1, 2) },
            HexMap = new() { ["x"] = new XmlHexBinary(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }) },
            DateOnlyMap = new() { ["d"] = new DateOnly(2026, 12, 26) },
            TimeOnlyMap = new() { ["t"] = new TimeOnly(14, 30, 45, 123) },
            DtoMap = new() { ["o"] = new DateTimeOffset(2026, 12, 26, 10, 20, 30, TimeSpan.FromHours(-5)) },
            GuidMap = new() { ["g"] = Guid.Parse("12345678-1234-1234-1234-1234567890ab") },
            QNameMap = new() { ["q"] = new XmlQualifiedName("Local", "urn:sg-q1"), ["nil"] = null },
            ENameMap = new() { ["e"] = new XmlExpandedName("Exp", "urn:sg-q2"), ["nil"] = null },
        };

        string expected = S.Serialize(sample);
        S.Serialize(sample, metaCtx).ShouldBe(expected);

        ctx.TrySerialize(typeof(SgModernScalarDictModel), sample, out byte[]? utf8).ShouldBeTrue();
        Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

        using (var cwMs = new MemoryStream())
        {
            using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwMs))
            {
                ctx.TrySerialize(typeof(SgModernScalarDictModel), sample, cw).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(cwMs.ToArray()).ShouldBe(expected);
        }

        // Round-trip via CoreXmlReader (always engages even with inline xmlns:q1 on <Value>)
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(expected)))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(SgModernScalarDictModel), cr, out object? coreObj).ShouldBeTrue();
            var coreBack = coreObj.ShouldBeOfType<SgModernScalarDictModel>();
            coreBack.BigIntMap!["b"].ShouldBe(sample.BigIntMap["b"]);
            coreBack.RuneMap!["r"].ShouldBe(sample.RuneMap["r"]);
            coreBack.IpMap!["ip"].ShouldBe(sample.IpMap["ip"]);
            coreBack.QNameMap!["q"].ShouldBe(sample.QNameMap["q"]);
            coreBack.ENameMap!["e"].ShouldBe(sample.ENameMap["e"]);
        }

        // Prefix declared on <Entry> must stay in scope for <Value> on BOTH UTF-8 FastRead and CoreXmlReader!
        byte[] entryScopedQName =
            "<SgModernScalarDictModel><QNameMap><Entry key=\"k\" xmlns:p=\"urn:entry-scope\"><Value>p:Item</Value></Entry></QNameMap><ENameMap><Entry key=\"e\" xmlns:q=\"urn:entry-exp\"><Value>q:Node</Value></Entry></ENameMap></SgModernScalarDictModel>"u8.ToArray();
        ctx.TryDeserialize(typeof(SgModernScalarDictModel), entryScopedQName, out object? fastQObj).ShouldBeTrue();
        var fastQ = fastQObj.ShouldBeOfType<SgModernScalarDictModel>();
        fastQ.QNameMap!["k"].ShouldBe(new XmlQualifiedName("Item", "urn:entry-scope"));
        fastQ.ENameMap!["e"].ShouldBe(new XmlExpandedName("Node", "urn:entry-exp"));

        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(Encoding.UTF8.GetString(entryScopedQName))))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(SgModernScalarDictModel), cr, out object? crQObj).ShouldBeTrue();
            var crQ = crQObj.ShouldBeOfType<SgModernScalarDictModel>();
            crQ.QNameMap!["k"].ShouldBe(new XmlQualifiedName("Item", "urn:entry-scope"));
            crQ.ENameMap!["e"].ShouldBe(new XmlExpandedName("Node", "urn:entry-exp"));
        }
    }

    // =========================================================================
    // 3. Root Dictionaries & Root Modern Collections
    // =========================================================================

    [Test]
    public void RootDictionariesAndModernCollections_EngageFastPath_AndMatchReflectionAndMetadata()
    {
        var ctx = SgRootDictAndCollectionContext.Default;
        var metaCtx = SgRootDictAndCollectionMetadataContext.Default;

        void VerifyRoot<T>(T value, Action<T> verify)
        {
            string expected = S.Serialize(value);
            S.Serialize(value, metaCtx).ShouldBe(expected);

            ctx.TrySerialize(typeof(T), value, out byte[]? utf8).ShouldBeTrue();
            Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

            var abw = new ArrayBufferWriter<byte>();
            ctx.TrySerialize(typeof(T), value, abw).ShouldBeTrue();
            Encoding.UTF8.GetString(abw.WrittenSpan).ShouldBe(expected);

            using (var cwMs = new MemoryStream())
            {
                using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwMs))
                {
                    ctx.TrySerialize(typeof(T), value, cw).ShouldBeTrue();
                    cw.Flush();
                }
                Encoding.UTF8.GetString(cwMs.ToArray()).ShouldBe(expected);
            }

            ctx.TryDeserialize(typeof(T), utf8!, out object? fastBack).ShouldBeTrue();
            verify(fastBack.ShouldBeAssignableTo<T>()!);

            using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(expected)))
            {
                cr.MoveToContent();
                ctx.TryDeserialize(typeof(T), cr, out object? coreBack).ShouldBeTrue();
                verify(coreBack.ShouldBeAssignableTo<T>()!);
            }
        }

        VerifyRoot(new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 }, d =>
        {
            d.Comparer.ShouldBeSameAs(EqualityComparer<string>.Default);
            d["b"].ShouldBe(2);
        });
        VerifyRoot<IDictionary<string, string?>>(new Dictionary<string, string?> { ["k"] = "v", ["n"] = null }, d =>
        {
            d["k"].ShouldBe("v");
            d["n"].ShouldBeNull();
        });
        VerifyRoot<IReadOnlyDictionary<string, SgDictChild?>>(
            new Dictionary<string, SgDictChild?> { ["c"] = new SgDictChild { Code = "X", Score = 9 }, ["n"] = null },
            d => { d["c"]!.Code.ShouldBe("X"); d["n"].ShouldBeNull(); });
        VerifyRoot(new Dictionary<string, decimal> { ["p"] = 3.14m }.ToFrozenDictionary(), d => d["p"].ShouldBe(3.14m));
        VerifyRoot(FrozenDictionary<string, decimal>.Empty, d => d.ShouldBeSameAs(FrozenDictionary<string, decimal>.Empty));
        VerifyRoot(ImmutableDictionary<string, SgDictStatus>.Empty.Add("s", SgDictStatus.Archived), d => d["s"].ShouldBe(SgDictStatus.Archived));
        VerifyRoot(ImmutableDictionary<string, SgDictStatus>.Empty, d => d.ShouldBeSameAs(ImmutableDictionary<string, SgDictStatus>.Empty));
        VerifyRoot(new Dictionary<string, Dictionary<string, int>> { ["o"] = new() { ["i"] = 7 } }, d => d["o"]["i"].ShouldBe(7));

        VerifyRoot(new[] { 10, 20, 30 }.ToFrozenSet(), s => s.SetEquals([10, 20, 30]).ShouldBeTrue());
        VerifyRoot(FrozenSet<int>.Empty, s => s.ShouldBeSameAs(FrozenSet<int>.Empty));
        VerifyRoot(new[] { new SgDictChild { Code = "F1", Score = 1 } }.ToFrozenSet(), s => s.ShouldHaveSingleItem());
        VerifyRoot(new ReadOnlyCollection<int>([4, 5, 6]), r => r.ShouldBe([4, 5, 6]));
        VerifyRoot(ReadOnlyCollection<int>.Empty, r => r.ShouldBeSameAs(ReadOnlyCollection<int>.Empty));
        VerifyRoot(new ReadOnlyCollection<SgDictChild>([new SgDictChild { Code = "R1", Score = 2 }]), r => r.ShouldHaveSingleItem().Code.ShouldBe("R1"));

        // Root dictionary with DictionaryKeyPolicy
        var policyOpts = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        var policyCtx = new SgRootDictAndCollectionContext(new XmlSerializerOptions(policyOpts));
        var rootMap = new Dictionary<string, int> { ["FirstKey"] = 1, ["SecondKey"] = 2 };
        string expectedPolicy = S.Serialize(rootMap, policyOpts);
        policyCtx.TrySerialize(typeof(Dictionary<string, int>), rootMap, out byte[]? policyUtf8).ShouldBeTrue();
        Encoding.UTF8.GetString(policyUtf8!).ShouldBe(expectedPolicy);
        // Stream fast write declines when DictionaryKeyPolicy is set (partial-stream parity)
        using var streamCheck = new MemoryStream();
        policyCtx.TrySerialize(typeof(Dictionary<string, int>), rootMap, streamCheck).ShouldBeFalse();
        streamCheck.Length.ShouldBe(0);
        S.Serialize(streamCheck, rootMap, policyCtx);
        Encoding.UTF8.GetString(streamCheck.ToArray()).ShouldBe(expectedPolicy);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task NamespacedDictionaries_EmitEmptyXmlnsOnEntry_AndRoundTripOnFastPaths(bool writeIndented)
    {
        var opts = new XmlSerializerOptions { WriteIndented = writeIndented };
        var ctx = new SgDictDefaultContext(new XmlSerializerOptions(opts));
        var metaCtx = new SgDictMetadataContext(new XmlSerializerOptions(opts));

        var sample = new SgNamespacedDictModel
        {
            DefaultNsMap = new() { ["k1"] = "v1", ["k2"] = null },
            CustomNsMap = new Dictionary<string, int?> { ["c"] = 7, ["n"] = null }.ToFrozenDictionary(),
            EmptyNsMap = ImmutableDictionary<string, SgDictChild?>.Empty.Add("e", new SgDictChild { Code = "E1", Score = 3 }),
        };

        string expected = S.Serialize(sample, opts);
        S.Serialize(sample, metaCtx).ShouldBe(expected);
        expected.ShouldContain("<Entry key=\"k1\" xmlns=\"\">",Shouldly.Case.Sensitive);

        ctx.TrySerialize(typeof(SgNamespacedDictModel), sample, out byte[]? utf8).ShouldBeTrue();
        Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

        (string pipeXml, _) = await SerializeSmallPipeAsync(sample, ctx, expectFastPipe: true);
        pipeXml.ShouldBe(expected);

        if (!writeIndented)
        {
            using var cwMs = new MemoryStream();
            using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwMs))
            {
                ctx.TrySerialize(typeof(SgNamespacedDictModel), sample, cw).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(cwMs.ToArray()).ShouldBe(expected);
        }

        ctx.TryDeserialize(typeof(SgNamespacedDictModel), utf8!, out object? backObj).ShouldBeTrue();
        var back = backObj.ShouldBeOfType<SgNamespacedDictModel>();
        back.DefaultNsMap!["k1"].ShouldBe("v1");
        back.DefaultNsMap["k2"].ShouldBeNull();
        back.CustomNsMap!["c"].ShouldBe(7);
        back.CustomNsMap["n"].ShouldBeNull();
        back.EmptyNsMap!["e"]!.Code.ShouldBe("E1");

        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(expected)))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(SgNamespacedDictModel), cr, out object? coreObj).ShouldBeTrue();
            var coreBack = coreObj.ShouldBeOfType<SgNamespacedDictModel>();
            coreBack.DefaultNsMap!["k1"].ShouldBe("v1");
            coreBack.EmptyNsMap!["e"]!.Code.ShouldBe("E1");
        }
    }

    // =========================================================================
    // 5. DictionaryKeyPolicy Transform, Collision, Null Return & Stream Parity
    // =========================================================================

    [Test]
    public async Task DictionaryKeyPolicy_TransformCollisionAndNullReturn_MatchGeneralEngineAcrossAllWriters()
    {
        var camelOpts = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        var camelCtx = new SgDictDefaultContext(new XmlSerializerOptions(camelOpts));
        var model = new SgStreamingDictModel
        {
            Id = "KP-1",
            IntMap = new() { ["FirstScore"] = 10, ["SecondScore"] = 20 },
            FrozenDecimalMap = new Dictionary<string, decimal> { ["TaxAmount"] = 5.5m }.ToFrozenDictionary(),
        };

        string expected = S.Serialize(model, camelOpts);
        expected.ShouldContain("key=\"firstScore\"",Shouldly.Case.Sensitive);
        expected.ShouldContain("key=\"taxAmount\"",Shouldly.Case.Sensitive);

        camelCtx.TrySerialize(typeof(SgStreamingDictModel), model, out byte[]? utf8).ShouldBeTrue();
        Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

        camelCtx.TrySerializeToString(typeof(SgStreamingDictModel), model, out string? xmlStr).ShouldBeTrue();
        xmlStr.ShouldBe(expected);

        using (var cwMs = new MemoryStream())
        {
            using (CoreXmlWriter cw = camelCtx.Options.CreateCandidateWriter(cwMs))
            {
                camelCtx.TrySerialize(typeof(SgStreamingDictModel), model, cw).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(cwMs.ToArray()).ShouldBe(expected);
        }

        (string pipeXml, _) = await SerializeSmallPipeAsync(model, camelCtx, expectFastPipe: true);
        pipeXml.ShouldBe(expected);

        // Stream fast write declines for dictionary-containing model when DictionaryKeyPolicy is active (partial-stream parity)
        using (var ms = new MemoryStream())
        {
            camelCtx.TrySerialize(typeof(SgStreamingDictModel), model, ms).ShouldBeFalse();
            ms.Length.ShouldBe(0);
            S.Serialize(ms, model, camelCtx);
            Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expected);
        }

        // Collision -> XmlProcessingException across General, FastWrite, CoreXmlWriter, and PipeWriter
        var collidingModel = new SgStreamingDictModel
        {
            IntMap = new() { ["Alpha"] = 1, ["alpha"] = 2 },
        };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(collidingModel, camelOpts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => camelCtx.TrySerialize(typeof(SgStreamingDictModel), collidingModel, out _));
        using (var cwMs = new MemoryStream())
        using (CoreXmlWriter cw = camelCtx.Options.CreateCandidateWriter(cwMs))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => camelCtx.TrySerialize(typeof(SgStreamingDictModel), collidingModel, cw));
        }
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => SerializeSmallPipeAsync(collidingModel, camelCtx, expectFastPipe: true));

        // Null return from policy -> InvalidOperationException across General, FastWrite, CoreXmlWriter, and PipeWriter
        var nullPolicyOpts = new XmlSerializerOptions { DictionaryKeyPolicy = new DelegateKeyPolicy(_ => null!) };
        var nullPolicyCtx = new SgDictDefaultContext(new XmlSerializerOptions(nullPolicyOpts));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(model, nullPolicyOpts));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => nullPolicyCtx.TrySerialize(typeof(SgStreamingDictModel), model, out _));
        using (var cwMs = new MemoryStream())
        using (CoreXmlWriter cw = nullPolicyCtx.Options.CreateCandidateWriter(cwMs))
        {
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => nullPolicyCtx.TrySerialize(typeof(SgStreamingDictModel), model, cw));
        }
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => SerializeSmallPipeAsync(model, nullPolicyCtx, expectFastPipe: true));
    }

    // =========================================================================
    // 6. Security, Options, Depth Bounds, Polymorphism & Fallback Purity
    // =========================================================================

    [Test]
    public void DictionarySecurityAndOptions_DuplicatesXsiNilCaseSensitivityUnmappedNullableAndMaxDepth()
    {
        var ctx = SgDictDefaultContext.Default;

        // Duplicate keys: FastRead declines, CoreReader & S.Deserialize throw XmlProcessingException
        const string dupXml = "<SgRichDictEnvelope><IntMap><Entry key=\"dup\"><Value>1</Value></Entry><Entry key=\"dup\"><Value>2</Value></Entry></IntMap></SgRichDictEnvelope>";
        ctx.TryDeserialize(typeof(SgRichDictEnvelope), Encoding.UTF8.GetBytes(dupXml), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgRichDictEnvelope>(dupXml, ctx));
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(dupXml)))
        {
            cr.MoveToContent();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TryDeserialize(typeof(SgRichDictEnvelope), cr, out _));
        }

        // xsi:nil on <Entry> (even xsi:nil="false") is rejected
        string entryNilXml = $"<SgRichDictEnvelope><IntMap><Entry key=\"a\" xsi:nil=\"false\" xmlns:xsi=\"{Xsi}\"><Value>1</Value></Entry></IntMap></SgRichDictEnvelope>";
        ctx.TryDeserialize(typeof(SgRichDictEnvelope), Encoding.UTF8.GetBytes(entryNilXml), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgRichDictEnvelope>(entryNilXml, ctx));
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(entryNilXml)))
        {
            cr.MoveToContent();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TryDeserialize(typeof(SgRichDictEnvelope), cr, out _));
        }

        // PropertyNameCaseInsensitive = true matches property <iNtMaP>, while <Entry>/<Value> stay strictly Ordinal
        var ciCtx = new SgDictDefaultContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        byte[] ciPropOk = "<SgRichDictEnvelope><iNtMaP><Entry key=\"k\"><Value>7</Value></Entry></iNtMaP></SgRichDictEnvelope>"u8.ToArray();
        ciCtx.TryDeserialize(typeof(SgRichDictEnvelope), ciPropOk, out object? ciObj).ShouldBeTrue();
        ciObj.ShouldBeOfType<SgRichDictEnvelope>().IntMap!["k"].ShouldBe(7);

        byte[] ciBadEntry = "<SgRichDictEnvelope><IntMap><entry key=\"k\"><Value>7</Value></entry></IntMap></SgRichDictEnvelope>"u8.ToArray();
        ciCtx.TryDeserialize(typeof(SgRichDictEnvelope), ciBadEntry, out _).ShouldBeFalse();
        // General engine skips unknown <entry> (leaving IntMap empty), matching Reflection!
        var ciGeneral = S.Deserialize<SgRichDictEnvelope>(ciBadEntry, ciCtx)!;
        (ciGeneral.IntMap!).ShouldBeEmpty();

        byte[] ciBadValue = "<SgRichDictEnvelope><IntMap><Entry key=\"k\"><value>7</value></Entry></IntMap></SgRichDictEnvelope>"u8.ToArray();
        ciCtx.TryDeserialize(typeof(SgRichDictEnvelope), ciBadValue, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgRichDictEnvelope>(ciBadValue, ciCtx));

        // UnmappedMemberHandling.Disallow rejects unknown attribute on <Entry>
        var disallowCtx = new SgDictDefaultContext(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        const string unmappedAttrXml = "<SgRichDictEnvelope><IntMap><Entry key=\"k\" extra=\"1\"><Value>5</Value></Entry></IntMap></SgRichDictEnvelope>";
        disallowCtx.TryDeserialize(typeof(SgRichDictEnvelope), Encoding.UTF8.GetBytes(unmappedAttrXml), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgRichDictEnvelope>(unmappedAttrXml, disallowCtx));
        using (CoreXmlReader cr = disallowCtx.Options.CreateReader(new StringReader(unmappedAttrXml)))
        {
            cr.MoveToContent();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => disallowCtx.TryDeserialize(typeof(SgRichDictEnvelope), cr, out _));
        }

        // RespectNullableAnnotations & ApplyDefaultValuesOnRead
        var rnCtx = new SgDictDefaultContext(new XmlSerializerOptions
        {
            RespectNullableAnnotations = true,
            ApplyDefaultValuesOnRead = true,
        });
        string nilRequiredMap = $"<SgNullableContractModel><RequiredMap xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" /></SgNullableContractModel>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgNullableContractModel>(nilRequiredMap, rnCtx));
        using (CoreXmlReader cr = rnCtx.Options.CreateReader(new StringReader(nilRequiredMap)))
        {
            cr.MoveToContent();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => rnCtx.TryDeserialize(typeof(SgNullableContractModel), cr, out _));
        }
        byte[] validNullable = "<SgNullableContractModel><RequiredMap><Entry key=\"x\"><Value>1</Value></Entry></RequiredMap><RequiredSet><Item>a</Item></RequiredSet><RequiredRoList><Item>2</Item></RequiredRoList></SgNullableContractModel>"u8.ToArray();
        rnCtx.TryDeserialize(typeof(SgNullableContractModel), validNullable, out object? rnObj).ShouldBeTrue();
        var rnModel = rnObj.ShouldBeOfType<SgNullableContractModel>();
        rnModel.RequiredMap["x"].ShouldBe(1);
        rnModel.Tag.ShouldBe("default-tag");

        // MaxDepth enforcement on nested dictionary
        var shallowOpts = new XmlSerializerOptions { MaxDepth = 3 };
        var shallowCtx = new SgDictDefaultContext(new XmlSerializerOptions(shallowOpts));
        const string nestedXml = "<SgRichDictEnvelope><NestedDictMap><Entry key=\"a\"><Value><Entry key=\"b\"><Value>1</Value></Entry></Value></Entry></NestedDictMap></SgRichDictEnvelope>";
        shallowCtx.TryDeserialize(typeof(SgRichDictEnvelope), Encoding.UTF8.GetBytes(nestedXml), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgRichDictEnvelope>(nestedXml, shallowCtx));

        // Depth > 4 dictionary gracefully declines fast paths and round-trips via Metadata/General engine
        var deepModel = new SgDeepNestedDictModel
        {
            Deep = new() { ["a"] = new() { ["b"] = new() { ["c"] = new() { ["d"] = new() { ["e"] = new() { ["f"] = 42 } } } } } },
        };
        ctx.TrySerialize(typeof(SgDeepNestedDictModel), deepModel, out _).ShouldBeFalse();
        string deepXml = S.Serialize(deepModel, ctx);
        deepXml.ShouldBe(S.Serialize(deepModel));
        ctx.TryDeserialize(typeof(SgDeepNestedDictModel), Encoding.UTF8.GetBytes(deepXml), out _).ShouldBeFalse();
        S.Deserialize<SgDeepNestedDictModel>(deepXml, ctx)!.Deep!["a"]["b"]["c"]["d"]["e"]["f"].ShouldBe(42);

        // Polymorphic runtime-type guard for dictionary values (no silent slicing)
        var polyHolder = new SgPolymorphicDictHolder
        {
            Items = new() { ["derived"] = new SgDictDerivedItem { Id = 1, Extra = "secret" } },
        };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(polyHolder));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ctx.TrySerialize(typeof(SgPolymorphicDictHolder), polyHolder, out _));
    }

    [Test]
    public void FallbackPurity_MalformedTrailingXml_NeverMaterializesDictChildrenOrCallsFrozenSetHash()
    {
        var ctx = SgDictDefaultContext.Default;

        // Dictionary child constructor MUST NOT run when trailing XML is malformed
        Interlocked.Exchange(ref SgPurityDictChild.CtorCalls, 0);
        byte[] badDictXml = "<SgPurityDictEnvelope><Map><Entry key=\"a\"><Value><Name>one</Name></Value></Entry></Map><Trailing>1</Trailing></Wrong>"u8.ToArray();
        ctx.TryDeserialize(typeof(SgPurityDictEnvelope), badDictXml, out _).ShouldBeFalse();
        Volatile.Read(ref SgPurityDictChild.CtorCalls).ShouldBe(0);

        // FrozenSet<T> GetHashCode/Equals MUST NOT run when trailing XML is malformed
        Interlocked.Exchange(ref SgCustomHashChild.HashCalls, 0);
        Interlocked.Exchange(ref SgCustomHashChild.EqualsCalls, 0);
        byte[] badSetXml = "<SgPurityFrozenSetEnvelope><Items><Item><Key>1</Key><Label>a</Label></Item><Item><Key>2</Key><Label>b</Label></Item></Items><Trailing>1</Trailing></Wrong>"u8.ToArray();
        ctx.TryDeserialize(typeof(SgPurityFrozenSetEnvelope), badSetXml, out _).ShouldBeFalse();
        Volatile.Read(ref SgCustomHashChild.HashCalls).ShouldBe(0);
        Volatile.Read(ref SgCustomHashChild.EqualsCalls).ShouldBe(0);
    }

    [Test]
    public async Task LargeDictionary_StreamsAcrossMultiplePipeChunks_AndRoundTrips()
    {
        var opts = new XmlSerializerOptions { DefaultBufferSize = 512 };
        var ctx = new SgDictDefaultContext(new XmlSerializerOptions(opts));

        var bigIntMap = new Dictionary<string, int>(400);
        var bigStrMap = new Dictionary<string, string?>(200);
        for (int i = 0; i < 400; i++)
            bigIntMap["key_" + i.ToString(CultureInfo.InvariantCulture)] = i * 3;
        for (int i = 0; i < 200; i++)
            bigStrMap["s_" + i.ToString(CultureInfo.InvariantCulture)] = new string('x', 40) + i.ToString(CultureInfo.InvariantCulture);

        var model = new SgStreamingDictModel
        {
            Id = "STREAM-400",
            IntMap = bigIntMap,
            StringMap = bigStrMap,
            ChildMap = new() { ["c"] = new SgDictChild { Code = "C", Score = 1, Note = "ok" } },
            NestedDictMap = new() { ["n"] = new() { ["k"] = 99 } },
        };

        string expected = S.Serialize(model);
        (string pipeXml, int chunks) = await SerializeSmallPipeAsync(model, ctx, expectFastPipe: true);
        pipeXml.ShouldBe(expected);
        (chunks > 1).ShouldBeTrue($"Expected multi-chunk PipeWriter output, observed {chunks} chunk(s).");

        var readPipe = new Pipe();
        await readPipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(pipeXml));
        await readPipe.Writer.CompleteAsync();
        SgStreamingDictModel? back = await S.DeserializeAsync<SgStreamingDictModel>(readPipe.Reader, ctx);
        await readPipe.Reader.CompleteAsync();
        back.ShouldNotBeNull();
        back!.IntMap!.Count.ShouldBe(400);
        back.IntMap["key_399"].ShouldBe(399 * 3);
        back.StringMap!.Count.ShouldBe(200);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task FrozenSetAndReadOnlyCollection_ModelPropertiesAndUnwrapped_EngageFastPaths(bool writeIndented)
    {
        var opts = new XmlSerializerOptions { WriteIndented = writeIndented };
        var ctx = new SgDictDefaultContext(new XmlSerializerOptions(opts));
        var metaCtx = new SgDictMetadataContext(new XmlSerializerOptions(opts));

        var sample = new SgModernCollectionsModel
        {
            FrozenInts = new[] { 1, 2, 3 }.ToFrozenSet(),
            FrozenStrings = new string?[] { "a", null, "b" }.ToFrozenSet(),
            FrozenNullableInts = new int?[] { 10, null, 20 }.ToFrozenSet(),
            FrozenEnums = new[] { SgDictStatus.Active, SgDictStatus.Archived }.ToFrozenSet(),
            FrozenChildren = new[] { new SgDictChild { Code = "FC", Score = 4 } }.ToFrozenSet(),
            RoInts = new([4, 5, 6]),
            RoStrings = new(["x", null, "y"]),
            RoNullableInts = new([7, null, 8]),
            RoEnums = new([SgDictStatus.Archived]),
            RoChildren = new([new SgDictChild { Code = "RC", Score = 8 }]),
            NamedFrozenTags = new[] { "t1", "t2" }.ToFrozenSet(),
            NamedRoLongs = new([100L, 200L]),
            UnwrappedFrozen = new[] { "u1", "u2" }.ToFrozenSet(),
            UnwrappedRo = new([11, 12]),
            UnwrappedRoChildren = new([new SgDictChild { Code = "UW", Score = 9 }]),
        };

        string expected = S.Serialize(sample, opts);
        S.Serialize(sample, metaCtx).ShouldBe(expected);

        ctx.TrySerialize(typeof(SgModernCollectionsModel), sample, out byte[]? utf8).ShouldBeTrue();
        Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

        (string pipeXml, _) = await SerializeSmallPipeAsync(sample, ctx, expectFastPipe: true);
        pipeXml.ShouldBe(expected);

        if (!writeIndented)
        {
            using var cwMs = new MemoryStream();
            using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwMs))
            {
                ctx.TrySerialize(typeof(SgModernCollectionsModel), sample, cw).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(cwMs.ToArray()).ShouldBe(expected);
        }

        ctx.TryDeserialize(typeof(SgModernCollectionsModel), utf8!, out object? backObj).ShouldBeTrue();
        var back = backObj.ShouldBeOfType<SgModernCollectionsModel>();
        back.FrozenInts!.SetEquals([1, 2, 3]).ShouldBeTrue();
        back.RoInts.ShouldBe([4, 5, 6]);
        back.RoStrings.ShouldBe(["x", null, "y"]);
        back.RoNullableInts.ShouldBe([7, null, 8]);
        (back.RoChildren!).ShouldHaveSingleItem()!.Code.ShouldBe("RC");
        back.NamedRoLongs.ShouldBe([100L, 200L]);
        back.UnwrappedFrozen!.SetEquals(["u1", "u2"]).ShouldBeTrue();
        back.UnwrappedRo.ShouldBe([11, 12]);
        (back.UnwrappedRoChildren!).ShouldHaveSingleItem().Code.ShouldBe("UW");

        // ReadOnlyCollection<SgDictChild?> containing an xsi:nil item round-trips cleanly via CoreXmlReader & fallback!
        var withNilChild = new SgModernCollectionsModel
        {
            RoChildren = new([new SgDictChild { Code = "RC1", Score = 8 }, null]),
        };
        ctx.TrySerialize(typeof(SgModernCollectionsModel), withNilChild, out byte[]? nilChildUtf8).ShouldBeTrue();
        Encoding.UTF8.GetString(nilChildUtf8!).ShouldBe(S.Serialize(withNilChild, opts));
        var nilChildRt = S.Deserialize<SgModernCollectionsModel>(nilChildUtf8!, ctx)!;
        nilChildRt.RoChildren!.Count.ShouldBe(2);
        nilChildRt.RoChildren[0]!.Code.ShouldBe("RC1");
        nilChildRt.RoChildren[1].ShouldBeNull();
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(Encoding.UTF8.GetString(nilChildUtf8!))))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(SgModernCollectionsModel), cr, out object? coreNilObj).ShouldBeTrue();
            var coreNil = coreNilObj.ShouldBeOfType<SgModernCollectionsModel>();
            coreNil.RoChildren!.Count.ShouldBe(2);
            coreNil.RoChildren[1].ShouldBeNull();
        }

        // Empty singletons preserved on read
        var emptySample = new SgModernCollectionsModel
        {
            FrozenInts = FrozenSet<int>.Empty,
            RoInts = ReadOnlyCollection<int>.Empty,
        };
        ctx.TrySerialize(typeof(SgModernCollectionsModel), emptySample, out byte[]? emptyUtf8).ShouldBeTrue();
        ctx.TryDeserialize(typeof(SgModernCollectionsModel), emptyUtf8!, out object? emptyBackObj).ShouldBeTrue();
        var emptyBack = emptyBackObj.ShouldBeOfType<SgModernCollectionsModel>();
        emptyBack.FrozenInts.ShouldBeSameAs(FrozenSet<int>.Empty);
        emptyBack.RoInts.ShouldBeSameAs(ReadOnlyCollection<int>.Empty);
    }

    [Test]
    public async Task ReadOnlyCollection_SingleEnumerationPreservedAcrossAllWriters()
    {
        var ctx = SgDictDefaultContext.Default;

        // FastWrite (byte[])
        var list1 = new CountingList<string>(["a", "b", "c"]);
        var m1 = new SgSingleEnumRoModel { Items = new ReadOnlyCollection<string>(list1) };
        ctx.TrySerialize(typeof(SgSingleEnumRoModel), m1, out _).ShouldBeTrue();
        list1.GetEnumeratorCalls.ShouldBe(1);
        list1.IndexerCalls.ShouldBe(0);

        // CoreXmlWriter
        var list2 = new CountingList<string>(["a", "b", "c"]);
        var m2 = new SgSingleEnumRoModel { Items = new ReadOnlyCollection<string>(list2) };
        using (var cwMs = new MemoryStream())
        using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwMs))
        {
            ctx.TrySerialize(typeof(SgSingleEnumRoModel), m2, cw).ShouldBeTrue();
            cw.Flush();
        }
        list2.GetEnumeratorCalls.ShouldBe(1);
        list2.IndexerCalls.ShouldBe(0);

        // PipeWriter
        var list3 = new CountingList<string>(["a", "b", "c"]);
        var m3 = new SgSingleEnumRoModel { Items = new ReadOnlyCollection<string>(list3) };
        await SerializeSmallPipeAsync(m3, ctx, expectFastPipe: true);
        list3.GetEnumeratorCalls.ShouldBe(1);
        list3.IndexerCalls.ShouldBe(0);
    }

    // =========================================================================
    // 8. DataContract Dictionaries + FrozenSet<T> + ReadOnlyCollection<T>
    // =========================================================================

    [Test]
    public async Task DataContractDictionariesAndModernCollections_DirectFastPath_MatchesMetadataAndReflection()
    {
        var defaultCtx = SgDcDictAndModernDefaultContext.Default;
        var metaCtx = SgDcDictAndModernMetadataContext.Default;
        var reflOpts = DataContractXmlTypeInfoResolver.CreateOptions();

        var sample = new SgDcDictAndModernEnvelope
        {
            Scores = new() { ["alice"] = 10, ["bob"] = 25 },
            IndexedLabels = new() { [1] = "one", [2] = null },
            Children = new Dictionary<string, SgDcChild?>
            {
                ["first"] = new SgDcChild { Code = "C1", Amount = 42 },
                ["empty"] = null,
            },
            Statuses = new Dictionary<string, SgDcDictStatus>
            {
                ["s1"] = SgDcDictStatus.Draft,
                ["s2"] = SgDcDictStatus.Live,
            },
            Timestamps = new Dictionary<string, DateTimeOffset>
            {
                ["t1"] = new DateTimeOffset(2026, 9, 15, 13, 45, 30, TimeSpan.FromMinutes(-300)),
            }.ToFrozenDictionary(),
            Adjustments = ImmutableDictionary<string, decimal?>.Empty
                .Add("a", 1.25m)
                .Add("b", null),
            Codes = new[] { 100, 200 }.ToFrozenSet(),
            OrderedChildren = new([new SgDcChild { Code = "O1", Amount = 7 }]),
            OptionalMeta = null,
        };

        string expected = S.Serialize(sample, metaCtx);
        expected.ShouldNotContain("<OptionalMeta",Shouldly.Case.Sensitive);
        expected.ShouldContain("http://schemas.microsoft.com/2003/10/Serialization/Arrays",Shouldly.Case.Sensitive);

        // Reflection parity for standard DC dictionary types (Scores/IndexedLabels/Children/Statuses/Codes/OrderedChildren)
        var reflCompatible = new SgDcDictAndModernEnvelope
        {
            Scores = sample.Scores,
            IndexedLabels = sample.IndexedLabels,
            Children = sample.Children,
            Statuses = sample.Statuses,
            Codes = sample.Codes,
            OrderedChildren = sample.OrderedChildren,
        };
        string reflXml = S.Serialize(reflCompatible, reflOpts);
        defaultCtx.TrySerialize(typeof(SgDcDictAndModernEnvelope), reflCompatible, out byte[]? reflCompatFast).ShouldBeTrue();
        Encoding.UTF8.GetString(reflCompatFast!).ShouldBe(reflXml);

        // Direct fast-path engagement on full sample (including FrozenDictionary & ImmutableDictionary!)
        defaultCtx.TrySerialize(typeof(SgDcDictAndModernEnvelope), sample, out byte[]? utf8).ShouldBeTrue();
        Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

        (string pipeXml, _) = await SerializeSmallPipeAsync(sample, defaultCtx, expectFastPipe: true);
        pipeXml.ShouldBe(expected);

        // Direct fast-path read round-trip
        defaultCtx.TryDeserialize(typeof(SgDcDictAndModernEnvelope), utf8!, out object? backObj).ShouldBeTrue();
        var back = backObj.ShouldBeOfType<SgDcDictAndModernEnvelope>();
        back.Scores!["alice"].ShouldBe(10);
        back.IndexedLabels![1].ShouldBe("one");
        back.IndexedLabels[2].ShouldBeNull();
        back.Children!["first"]!.Code.ShouldBe("C1");
        back.Children["empty"].ShouldBeNull();
        back.Statuses!["s2"].ShouldBe(SgDcDictStatus.Live);
        back.Timestamps!["t1"].ShouldBe(sample.Timestamps!["t1"]);
        back.Adjustments!["a"].ShouldBe(1.25m);
        back.Adjustments["b"].ShouldBeNull();
        back.Codes!.SetEquals([100, 200]).ShouldBeTrue();
        (back.OrderedChildren!).ShouldHaveSingleItem().Code.ShouldBe("O1");

        // Out-of-order <Value> before <Key> inside <KeyValueOf...> must engage fast read and match metadata!
        const string outOfOrderXml =
            "<SgDcDictAndModernEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\" xmlns:i=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<Scores><a:KeyValueOfstringint><a:Value>77</a:Value><a:Key>rev</a:Key></a:KeyValueOfstringint></Scores>" +
            "</SgDcDictAndModernEnvelope>";
        defaultCtx.TryDeserialize(typeof(SgDcDictAndModernEnvelope), Encoding.UTF8.GetBytes(outOfOrderXml), out object? revObj).ShouldBeTrue();
        revObj.ShouldBeOfType<SgDcDictAndModernEnvelope>().Scores!["rev"].ShouldBe(77);

        // Duplicate key in DC dictionary declines fast read and throws via general engine
        const string dcDupXml =
            "<SgDcDictAndModernEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<Scores><a:KeyValueOfstringint><a:Key>d</a:Key><a:Value>1</a:Value></a:KeyValueOfstringint><a:KeyValueOfstringint><a:Key>d</a:Key><a:Value>2</a:Value></a:KeyValueOfstringint></Scores>" +
            "</SgDcDictAndModernEnvelope>";
        defaultCtx.TryDeserialize(typeof(SgDcDictAndModernEnvelope), Encoding.UTF8.GetBytes(dcDupXml), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgDcDictAndModernEnvelope>(dcDupXml, defaultCtx));

        // WriteIndented = true gracefully declines DC dict fast write to preserve exact metadata indented layout parity
        var indentOpts1 = new XmlSerializerOptions(defaultCtx.Options) { TypeInfoResolver = null, WriteIndented = true };
        var indentOpts2 = new XmlSerializerOptions(metaCtx.Options) { TypeInfoResolver = null, WriteIndented = true };
        var indentDcCtx = new SgDcDictAndModernDefaultContext(indentOpts1);
        var indentMetaCtx = new SgDcDictAndModernMetadataContext(indentOpts2);
        indentDcCtx.TrySerialize(typeof(SgDcDictAndModernEnvelope), sample, out _).ShouldBeFalse();
        S.Serialize(sample, indentDcCtx).ShouldBe(S.Serialize(sample, indentMetaCtx));
    }

    [Test]
    public void DataContractDictionary_MidEntryFailuresWithBufferedChildValues_CleanUpWithoutLeaks()
    {
        var defaultCtx = SgDcDictAndModernDefaultContext.Default;
        var metaCtx = SgDcDictAndModernMetadataContext.Default;

        // Valid out-of-order <Value> (owning a PendingBuffer<PendingSgDcChild>) before <Key> engages fast read
        const string validOutOfOrder =
            "<SgDcDictWithBufferedChildEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\" xmlns:i=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<ByName><a:KeyValueOfstringSgDcChildWithBuffer><a:Value><Label>buf-ok</Label><SubItems><SgDcChild><Code>S1</Code><Amount>3</Amount></SgDcChild><SgDcChild><Code>S2</Code><Amount>4</Amount></SgDcChild></SubItems></a:Value><a:Key>k1</a:Key></a:KeyValueOfstringSgDcChildWithBuffer></ByName>" +
            "<ById><a:KeyValueOfintSgDcChildWithBuffer><a:Value><Label>id-ok</Label><SubItems><SgDcChild><Code>I1</Code><Amount>9</Amount></SgDcChild></SubItems></a:Value><a:Key>42</a:Key></a:KeyValueOfintSgDcChildWithBuffer></ById>" +
            "</SgDcDictWithBufferedChildEnvelope>";

        defaultCtx.TryDeserialize(typeof(SgDcDictWithBufferedChildEnvelope), Encoding.UTF8.GetBytes(validOutOfOrder), out object? validObj).ShouldBeTrue();
        var valid = validObj.ShouldBeOfType<SgDcDictWithBufferedChildEnvelope>();
        valid.ByName!["k1"]!.Label.ShouldBe("buf-ok");
        valid.ByName["k1"]!.SubItems!.Count.ShouldBe(2);
        valid.ByName["k1"]!.SubItems![1].Code.ShouldBe("S2");
        valid.ById![42]!.Label.ShouldBe("id-ok");
        (valid.ById[42]!.SubItems!).ShouldHaveSingleItem().Code.ShouldBe("I1");

        // Matches Metadata mode round-trip
        var metaValid = S.Deserialize<SgDcDictWithBufferedChildEnvelope>(validOutOfOrder, metaCtx)!;
        metaValid.ByName!["k1"]!.SubItems!.Count.ShouldBe(valid.ByName["k1"]!.SubItems!.Count);

        // Mid-entry failures AFTER <Value> has populated a rented PendingBuffer MUST dispose __dv cleanly!
        string[] malformedMidEntryDocs =
        [
            // <Value> then <Key i:nil="true"/>
            "<SgDcDictWithBufferedChildEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\" xmlns:i=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<ByName><a:KeyValueOfstringSgDcChildWithBuffer><a:Value><Label>leak1</Label><SubItems><SgDcChild><Code>X</Code><Amount>1</Amount></SgDcChild></SubItems></a:Value><a:Key i:nil=\"true\" /></a:KeyValueOfstringSgDcChildWithBuffer></ByName>" +
            "</SgDcDictWithBufferedChildEnvelope>",

            // <Value> then unparseable int <Key>
            "<SgDcDictWithBufferedChildEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<ById><a:KeyValueOfintSgDcChildWithBuffer><a:Value><Label>leak2</Label><SubItems><SgDcChild><Code>X</Code><Amount>1</Amount></SgDcChild></SubItems></a:Value><a:Key>not-an-int</a:Key></a:KeyValueOfintSgDcChildWithBuffer></ById>" +
            "</SgDcDictWithBufferedChildEnvelope>",

            // Duplicate <Value> after first <Value> allocated PendingBuffer
            "<SgDcDictWithBufferedChildEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<ByName><a:KeyValueOfstringSgDcChildWithBuffer><a:Value><Label>v1</Label><SubItems><SgDcChild><Code>A</Code><Amount>1</Amount></SgDcChild></SubItems></a:Value><a:Value><Label>v2</Label></a:Value><a:Key>k</a:Key></a:KeyValueOfstringSgDcChildWithBuffer></ByName>" +
            "</SgDcDictWithBufferedChildEnvelope>",

            // Duplicate <Key> after <Value>
            "<SgDcDictWithBufferedChildEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<ByName><a:KeyValueOfstringSgDcChildWithBuffer><a:Value><Label>v1</Label><SubItems><SgDcChild><Code>A</Code><Amount>1</Amount></SgDcChild></SubItems></a:Value><a:Key>k1</a:Key><a:Key>k2</a:Key></a:KeyValueOfstringSgDcChildWithBuffer></ByName>" +
            "</SgDcDictWithBufferedChildEnvelope>",

            // Missing <Key> after <Value>
            "<SgDcDictWithBufferedChildEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<ByName><a:KeyValueOfstringSgDcChildWithBuffer><a:Value><Label>v1</Label><SubItems><SgDcChild><Code>A</Code><Amount>1</Amount></SgDcChild></SubItems></a:Value></a:KeyValueOfstringSgDcChildWithBuffer></ByName>" +
            "</SgDcDictWithBufferedChildEnvelope>",

            // Duplicate dictionary key on second entry whose <Value> owns PendingBuffer
            "<SgDcDictWithBufferedChildEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<ByName><a:KeyValueOfstringSgDcChildWithBuffer><a:Key>dup</a:Key><a:Value><Label>v1</Label><SubItems><SgDcChild><Code>A</Code><Amount>1</Amount></SgDcChild></SubItems></a:Value></a:KeyValueOfstringSgDcChildWithBuffer>" +
            "<a:KeyValueOfstringSgDcChildWithBuffer><a:Value><Label>v2</Label><SubItems><SgDcChild><Code>B</Code><Amount>2</Amount></SgDcChild></SubItems></a:Value><a:Key>dup</a:Key></a:KeyValueOfstringSgDcChildWithBuffer></ByName>" +
            "</SgDcDictWithBufferedChildEnvelope>",

            // Truncated entry right after <Value> populated PendingBuffer
            "<SgDcDictWithBufferedChildEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<ByName><a:KeyValueOfstringSgDcChildWithBuffer><a:Value><Label>trunc</Label><SubItems><SgDcChild><Code>T</Code><Amount>1</Amount></SgDcChild></SubItems></a:Value><a:Key>k1</a:Key>",
        ];

        for (int iter = 0; iter < 50; iter++)
        {
            foreach (string badDoc in malformedMidEntryDocs)
            {
                defaultCtx.TryDeserialize(typeof(SgDcDictWithBufferedChildEnvelope), Encoding.UTF8.GetBytes(badDoc), out _).ShouldBeFalse();
            }
        }

        // Verify valid deserialization still works cleanly after repeated mid-entry failures
        defaultCtx.TryDeserialize(typeof(SgDcDictWithBufferedChildEnvelope), Encoding.UTF8.GetBytes(validOutOfOrder), out object? postStressObj).ShouldBeTrue();
        postStressObj.ShouldBeOfType<SgDcDictWithBufferedChildEnvelope>().ByName!["k1"]!.Label.ShouldBe("buf-ok");
    }

    [Test]
    public void DataContractDictionary_TruncatedAndTextOrCDataInterleavedEntries_DeclineCleanly()
    {
        var defaultCtx = SgDcDictAndModernDefaultContext.Default;

        string[] malformedDocs =
        [
            // Truncated inside outer dictionary (missing </Scores></SgDcDictAndModernEnvelope>)
            "<SgDcDictAndModernEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<Scores><a:KeyValueOfstringint><a:Key>a</a:Key><a:Value>1</a:Value></a:KeyValueOfstringint>",

            // Truncated inside <KeyValueOfstringint> after <Key> and <Value> (missing </a:KeyValueOfstringint>)
            "<SgDcDictAndModernEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<Scores><a:KeyValueOfstringint><a:Key>a</a:Key><a:Value>1</a:Value>",

            // Non-whitespace text interleaved in outer dictionary before entry
            "<SgDcDictAndModernEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<Scores>stray-text<a:KeyValueOfstringint><a:Key>a</a:Key><a:Value>1</a:Value></a:KeyValueOfstringint></Scores>" +
            "</SgDcDictAndModernEnvelope>",

            // Non-whitespace text interleaved inside <KeyValueOfstringint>
            "<SgDcDictAndModernEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<Scores><a:KeyValueOfstringint><a:Key>a</a:Key>stray-text<a:Value>1</a:Value></a:KeyValueOfstringint></Scores>" +
            "</SgDcDictAndModernEnvelope>",

            // CDATA interleaved inside <KeyValueOfstringint>
            "<SgDcDictAndModernEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<Scores><a:KeyValueOfstringint><a:Key>a</a:Key><![CDATA[injected]]><a:Value>1</a:Value></a:KeyValueOfstringint></Scores>" +
            "</SgDcDictAndModernEnvelope>",

            // CDATA interleaved in outer dictionary
            "<SgDcDictAndModernEnvelope xmlns=\"urn:sg:dc:1356\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<Scores><![CDATA[outer]]><a:KeyValueOfstringint><a:Key>a</a:Key><a:Value>1</a:Value></a:KeyValueOfstringint></Scores>" +
            "</SgDcDictAndModernEnvelope>",
        ];

        foreach (string doc in malformedDocs)
        {
            defaultCtx.TryDeserialize(typeof(SgDcDictAndModernEnvelope), Encoding.UTF8.GetBytes(doc), out _).ShouldBeFalse();
        }

        // Truncated documents must also throw XmlProcessingException through the full Deserialize pipeline
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgDcDictAndModernEnvelope>(malformedDocs[0], defaultCtx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgDcDictAndModernEnvelope>(malformedDocs[1], defaultCtx));
    }

    private sealed class DuplicateEntryKeyCoreXmlReader(CoreXmlReader inner) : CoreXmlReader
    {
        private bool _replayingDuplicateKey;

        public override CoreXmlNodeType NodeType => _replayingDuplicateKey ? CoreXmlNodeType.Attribute : inner.NodeType;
        public override string Name => _replayingDuplicateKey ? "key" : inner.Name;
        public override string LocalName => _replayingDuplicateKey ? "key" : inner.LocalName;
        public override string Prefix => _replayingDuplicateKey ? string.Empty : inner.Prefix;
        public override string NamespaceURI => _replayingDuplicateKey ? string.Empty : inner.NamespaceURI;
        public override string Value => _replayingDuplicateKey ? "dup-attr-key" : inner.Value;
        public override string BaseURI => inner.BaseURI;
        public override int Depth => inner.Depth;
        public override int AttributeCount => inner.AttributeCount;
        public override bool HasAttributes => inner.HasAttributes;
        public override bool HasValue => _replayingDuplicateKey || inner.HasValue;
        public override bool IsEmptyElement => inner.IsEmptyElement;
        public override bool IsDefault => inner.IsDefault;
        public override char QuoteChar => inner.QuoteChar;
        public override string XmlLang => inner.XmlLang;
        public override CoreXmlSpace XmlSpace => inner.XmlSpace;
        public override bool EOF => inner.EOF;
        public override CoreXmlReadState ReadState => inner.ReadState;
        public override CoreXmlNameTable NameTable => inner.NameTable;
        public override string? GetAttribute(string name) => inner.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);
        public override string GetAttribute(int i) => inner.GetAttribute(i);
        public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? ns) => inner.MoveToAttribute(name, ns);
        public override void MoveToAttribute(int i) => inner.MoveToAttribute(i);
        public override bool MoveToFirstAttribute()
        {
            _replayingDuplicateKey = false;
            return inner.MoveToFirstAttribute();
        }
        public override bool MoveToNextAttribute()
        {
            if (!_replayingDuplicateKey && inner.NamespaceURI.Length == 0 && string.Equals(inner.LocalName, "key", StringComparison.Ordinal))
            {
                _replayingDuplicateKey = true;
                return true;
            }
            _replayingDuplicateKey = false;
            return inner.MoveToNextAttribute();
        }
        public override bool MoveToElement()
        {
            _replayingDuplicateKey = false;
            return inner.MoveToElement();
        }
        public override bool ReadAttributeValue() => inner.ReadAttributeValue();
        public override void ResolveEntity() => inner.ResolveEntity();
        public override bool Read()
        {
            _replayingDuplicateKey = false;
            return inner.Read();
        }
        public override Task<bool> ReadAsync()
        {
            _replayingDuplicateKey = false;
            return inner.ReadAsync();
        }
        public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
        public override string? LookupPrefix(string namespaceName) => inner.LookupPrefix(namespaceName);
        public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => inner.GetNamespacesInScope(scope);
        public override void Close() => inner.Close();
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    [Test]
    public void CoreReader_DuplicateKeyAttributeOnCustomReader_ThrowsXmlProcessingException()
    {
        var ctx = SgRootDictAndCollectionContext.Default;
        string xml = S.Serialize(new Dictionary<string, int> { ["first"] = 1 }, ctx);
        using CoreXmlReader inner = ctx.Options.CreateReader(new StringReader(xml));
        using var dupReader = new DuplicateEntryKeyCoreXmlReader(inner);
        dupReader.MoveToContent();
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TryDeserialize(typeof(Dictionary<string, int>), dupReader, out _));
        ex.Message.ShouldContain("Duplicate 'key' attribute",Shouldly.Case.Sensitive);
    }

    [Test]
    public void DataContractDictionary_AnnotatedGenericValueTypes_CompileZeroWarnings()
    {
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using CoreXml.Serialization;

            namespace TestAnnotatedGenericDcDict
            {
                [DataContract(Namespace = "urn:dc:generic-box")]
                public sealed class GenericBox<T>
                {
                    [DataMember(Order = 1)]
                    public T? Item { get; set; }
                }

                [DataContract(Namespace = "urn:dc:generic-box")]
                public sealed class AnnotatedDcDictHolder
                {
                    [DataMember(Order = 1)]
                    public Dictionary<int, GenericBox<string?>>? IntMap { get; set; }

                    [DataMember(Order = 2)]
                    public Dictionary<string, GenericBox<string?>>? StringMap { get; set; }
                }

                [XmlSourceGenerationOptions(UseDataContractAttributes = true)]
                [XmlSerializable(typeof(AnnotatedDcDictHolder))]
                public partial class AnnotatedDcDictCtx : XmlSerializerContext { }
            }
            """;

        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(
            "AnnotatedDcDictZeroWarnings",
            [CSharpSyntaxTree.ParseText(source, parseOptions, path: "input.cs", encoding: Encoding.UTF8)],
            s_references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                generalDiagnosticOption: ReportDiagnostic.Error));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out var genDiags);
        genDiags.ShouldBeEmpty();

        using var pe = new MemoryStream();
        var emit = updated.Emit(pe);
        emit.Success.ShouldBeTrue(string.Join("\n", emit.Diagnostics));
        emit.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
    }
    [TestCase(LanguageVersion.Latest,true)]
    [TestCase(LanguageVersion.CSharp10,true)]
    [TestCase(LanguageVersion.CSharp10,false)]
    public void SourceGenerator_EmitsZeroWarnings_AcrossLanguageVersionsAndNullableModes(
        LanguageVersion langVersion,
        bool nullableEnable)
    {
        string nullableSuffix = nullableEnable ? "?" : "";
        string source = $$"""
            #nullable {{(nullableEnable ? "enable" : "disable")}}
            namespace TestConsumer
            {
                public sealed class Leaf { public int N { get; set; } }
                public sealed class Doc
                {
                    public global::System.Collections.Generic.Dictionary<string, int>{{nullableSuffix}} A { get; set; }
                    public global::System.Collections.Frozen.FrozenDictionary<string, Leaf>{{nullableSuffix}} B { get; set; }
                    public global::System.Collections.Immutable.ImmutableDictionary<string, string>{{nullableSuffix}} C { get; set; }
                    public global::System.Collections.Frozen.FrozenSet<int>{{nullableSuffix}} D { get; set; }
                    public global::System.Collections.ObjectModel.ReadOnlyCollection<Leaf>{{nullableSuffix}} E { get; set; }
                }

                [global::System.Runtime.Serialization.DataContract(Namespace = "urn:dc:comp")]
                public sealed class DcDoc
                {
                    [global::System.Runtime.Serialization.DataMember(Order = 1)]
                    public global::System.Collections.Frozen.FrozenDictionary<string, int>{{nullableSuffix}} Map { get; set; }
                    [global::System.Runtime.Serialization.DataMember(Order = 2)]
                    public global::System.Collections.Frozen.FrozenSet<string>{{nullableSuffix}} Set { get; set; }
                    [global::System.Runtime.Serialization.DataMember(Order = 3)]
                    public global::System.Collections.ObjectModel.ReadOnlyCollection<int>{{nullableSuffix}} Ro { get; set; }
                }

                [global::CoreXml.Serialization.XmlSerializable(typeof(Doc))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(global::System.Collections.Frozen.FrozenDictionary<string, Leaf>))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(global::System.Collections.Frozen.FrozenSet<int>))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(global::System.Collections.ObjectModel.ReadOnlyCollection<Leaf>))]
                public partial class Ctx : global::CoreXml.Serialization.XmlSerializerContext { }

                [global::CoreXml.Serialization.XmlSourceGenerationOptions(UseDataContractAttributes = true)]
                [global::CoreXml.Serialization.XmlSerializable(typeof(DcDoc))]
                public partial class DcCtx : global::CoreXml.Serialization.XmlSerializerContext { }
            }
            """;

        var parseOptions = new CSharpParseOptions(langVersion);
        var compilation = CSharpCompilation.Create(
            "SgDict1356_" + langVersion + "_" + nullableEnable,
            [CSharpSyntaxTree.ParseText(source, parseOptions, path: "input.cs", encoding: Encoding.UTF8)],
            s_references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: nullableEnable ? NullableContextOptions.Enable : NullableContextOptions.Disable,
                generalDiagnosticOption: ReportDiagnostic.Error));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out var genDiags);
        genDiags.ShouldBeEmpty();

        using var pe = new MemoryStream();
        var emit = updated.Emit(pe);
        emit.Success.ShouldBeTrue(string.Join("\n", emit.Diagnostics));
        emit.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();

        string generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()));
        generated.ShouldContain("TryReadDictionaryEntryKey",Shouldly.Case.Sensitive);
        generated.ShouldContain("ToFrozenSet",Shouldly.Case.Sensitive);
        generated.ShouldContain("ToFrozenDictionary",Shouldly.Case.Sensitive);
    }

    [Test]
    public void DownlevelCoreXml_WithoutTryReadDictionaryEntryKey_DegradesGracefullyWithoutWarnings()
    {
        // Minimal down-level CoreXml stub lacking FastXmlReader.TryReadDictionaryEntryKey and typed DictionaryKeyPolicy.
        const string downlevelCoreSource = """
            #nullable enable
            using System;

            namespace CoreXml
            {
                public static class XmlSerializer { }
                public enum Xml10Edition { Fifth = 0, Fourth = 1 }
                public sealed class XmlSerializerOptions
                {
                    public Xml10Edition XmlEdition { get; set; }
                    public bool WriteIndented { get; set; }
                    public bool IgnoreNullValues { get; set; }
                    public CoreXml.Serialization.XmlIgnoreCondition DefaultIgnoreCondition { get; set; }
                    public bool RespectRequiredConstructorParameters { get; set; }
                    public bool RespectNullableAnnotations { get; set; }
                    public bool PropertyNameCaseInsensitive { get; set; }
                    public bool ApplyDefaultValuesOnRead { get; set; }
                    public int MaxDepth { get; set; } = 64;
                    public int MaxCharactersInDocument { get; set; } = 10_000_000;
                    public object? DictionaryKeyPolicy { get; set; }
                    public int UnmappedMemberHandling { get; set; }
                    public System.Collections.Generic.List<object> Converters { get; } = new();
                }
                public sealed class XmlProcessingException : Exception
                {
                    public XmlProcessingException(string message) : base(message) { }
                }
            }
            namespace CoreXml.Serialization
            {
                public enum XmlSourceGenerationMode { Default = 0, Metadata = 1 }
                public enum XmlIgnoreCondition { Never = 0, Always = 1, WhenWritingDefault = 2, WhenWritingNull = 3 }
                [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
                public sealed class XmlSerializableAttribute : Attribute { public XmlSerializableAttribute(Type type) { } }
                [AttributeUsage(AttributeTargets.Class)]
                public sealed class XmlSourceGenerationOptionsAttribute : Attribute { }
                public abstract class XmlSerializerContext
                {
                    protected XmlSerializerContext() { }
                    protected XmlSerializerContext(XmlSerializerOptions? options) { }
                    public XmlSerializerOptions Options { get; } = new();
                    protected virtual XmlSerializerOptions? CreateGeneratedOptions() => null;
                    public virtual bool TrySerialize(Type type, object? value, out byte[]? bytes) { bytes = null; return false; }
                    public virtual bool TryDeserialize(Type type, ReadOnlySpan<byte> xml, out object? value) { value = null; return false; }
                    public abstract Metadata.XmlTypeInfo? GetTypeInfo(Type type);
                }
            }
            namespace CoreXml.Serialization.Metadata
            {
                public enum XmlMemberKind { Element = 0, Attribute = 1, Text = 2 }
                public abstract class XmlTypeInfo { }
                public sealed class XmlTypeInfo<T> : XmlTypeInfo
                {
                    public XmlTypeInfo(string rootName, Func<object>? create, XmlPropertyInfo[] properties, string ns) { }
                }
                public sealed class XmlPropertyInfo
                {
                    public XmlPropertyInfo(string name, Type propertyType, Func<object, object?> get, Action<object, object?>? set, XmlMemberKind kind = XmlMemberKind.Element, string namespaceUri = "", bool isRequired = false, int order = 0, Func<object, object?, bool>? shouldSerialize = null, bool isGetNullable = true, bool isSetNullable = true) { }
                }
            }
            namespace CoreXml.Internal
            {
                public ref struct FastUtf8Buffer
                {
                    public FastUtf8Buffer(Span<byte> initial) { }
                    public int Length { get; set; }
                    public void Write(ReadOnlySpan<byte> utf8) { }
                    public void WriteByte(byte b) { }
                    public void WriteFormat(int v) { }
                    public byte[] ToArray() => Array.Empty<byte>();
                    public void Dispose() { }
                }
                public struct StackBuffer512<T> { public Span<T> AsSpan() => default; }
                public static class FastXmlEscape
                {
                    public static void WriteText(ref FastUtf8Buffer sb, string s) { }
                    public static void WriteAttribute(ref FastUtf8Buffer sb, string s) { }
                }
                public static class FastWriteValidation { public static void Validate(string s) { } }
                public ref struct FastXmlReader
                {
                    public FastXmlReader(ReadOnlySpan<byte> utf8) { }
                    public bool StructuralError => false;
                    public bool HasAttributes => false;
                    public bool HasNamespacePrefix => false;
                    public bool IsSelfClosing => false;
                    public string? NamespaceUri => null;
                    public ReadOnlySpan<byte> SkipRootOpenTag() => default;
                    public bool IsNilElement() => false;
                    public bool AtDocumentEnd() => true;
                    public bool NextTag(out ReadOnlySpan<byte> tag) { tag = default; return false; }
                    public string ReadText() => string.Empty;
                }
                public static class FastScalar { public static int ParseInt32(string s) => 0; }
                public static class XmlThrowHelper { public static void ThrowPolymorphismNotSupported() { } }
            }
            """;

        var bclOnlyRefs = CoreXml.TestSupport.RoslynTestReferences.WithoutCore;

        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var coreComp = CSharpCompilation.Create(
            "CoreXml",
            [CSharpSyntaxTree.ParseText(downlevelCoreSource, parseOptions)],
            bclOnlyRefs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var corePe = new MemoryStream();
        var coreEmit = coreComp.Emit(corePe);
        coreEmit.Success.ShouldBeTrue(string.Join("\n", coreEmit.Diagnostics));
        MetadataReference downlevelCoreRef = MetadataReference.CreateFromImage(corePe.ToArray());

        const string consumerSource = """
            #nullable enable
            using System.Collections.Frozen;
            using System.Collections.Generic;
            using System.Collections.ObjectModel;
            using CoreXml.Serialization;

            public sealed class DownlevelDictDoc
            {
                public Dictionary<string, int>? Map { get; set; }
                public FrozenDictionary<string, string>? FrozenMap { get; set; }
                public FrozenSet<int>? Set { get; set; }
                public ReadOnlyCollection<int>? Ro { get; set; }
            }

            [XmlSerializable(typeof(DownlevelDictDoc))]
            [XmlSerializable(typeof(FrozenDictionary<string, int>))]
            public partial class DownlevelDictCtx : XmlSerializerContext { }
            """;

        var compilation = CSharpCompilation.Create(
            "DownlevelDictConsumer",
            [CSharpSyntaxTree.ParseText(consumerSource, parseOptions)],
            bclOnlyRefs.Append(downlevelCoreRef),
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                generalDiagnosticOption: ReportDiagnostic.Error));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out var genDiags);
        genDiags.ShouldBeEmpty();

        using var pe = new MemoryStream();
        var emit = updated.Emit(pe);
        emit.Success.ShouldBeTrue(string.Join("\n", emit.Diagnostics));
        emit.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();

        string generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()));
        generated.ShouldContain("GetTypeInfo",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("TryReadDictionaryEntryKey",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("TryDeserialize(",Shouldly.Case.Sensitive);
    }
}
