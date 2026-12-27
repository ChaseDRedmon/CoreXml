#pragma warning disable MA0024 // Explicitly verifies BCL EqualityComparer<string>.Default identity on deserialized dictionaries and FrozenSet<string>.
using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Numerics;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;
using CoreXml.Internal;
using CoreXml.Internal.Writer;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class FastPathDictionaryAndModernCollectionsTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    private static XmlSerializerOptions GeneralWriteOptions(XmlSerializerOptions? source = null)
    {
        if (source is null)
            return new XmlSerializerOptions { IgnoreReferenceCycles = true };
        var clone = new XmlSerializerOptions(source);
        clone.ReferenceHandler = null;
        clone.IgnoreReferenceCycles = true;
        return clone;
    }

    private static string SerializeViaCoreWriter(object value, Type type, XmlSerializerOptions options)
    {
        var buf = new ArrayBufferWriter<byte>();
        using var writer = CoreUtf8XmlWriter.Create(buf, options);
        ReflectionFastWrite.TrySerializeToCoreWriter(writer, value, type, options, rootInfo: null).ShouldBeTrue();
        writer.Flush();
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }

    private static T DeserializeViaCoreReader<T>(string xml, XmlSerializerOptions options)
    {
        using var sr = new StringReader(xml);
        using var reader = options.CreateSerializerReader(sr);
        ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(T), options, rootInfo: null, out object? parsed).ShouldBeTrue();
        return (T)parsed!;
    }

    private static async Task<byte[]> SerializeViaPipeAsync<T>(T value, XmlSerializerOptions options)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 4096, resumeWriterThreshold: 2048));
        Task writeTask = Task.Run(async () =>
        {
            await S.SerializeAsync(pipe.Writer, value, options);
            await pipe.Writer.CompleteAsync();
        });
        using var ms = new MemoryStream();
        while (true)
        {
            ReadResult read = await pipe.Reader.ReadAsync();
            foreach (ReadOnlyMemory<byte> seg in read.Buffer)
                ms.Write(seg.Span);
            pipe.Reader.AdvanceTo(read.Buffer.End);
            if (read.IsCompleted) break;
        }
        await pipe.Reader.CompleteAsync();
        await writeTask;
        return ms.ToArray();
    }

    // =========================================================================
    // Test Models
    // =========================================================================

    public enum DictTestStatus
    {
        None = 0,
        Active = 1,
        Archived = 2,
    }

    [Flags]
    public enum DictTestFlags
    {
        None = 0,
        Read = 1,
        Write = 2,
        Exec = 4,
    }

    public sealed class DictChildItem
    {
        [XmlAttribute("code")]
        public string? Code { get; set; }

        public int Score { get; set; }

        public string? Note { get; set; }
    }

    public sealed class DictTextChild
    {
        [XmlAttribute("lang")]
        public string? Lang { get; set; }

        [XmlText]
        public string? Text { get; set; }
    }

    public class DictBaseItem
    {
        public int Id { get; set; }
    }

    public sealed class DictDerivedItem : DictBaseItem
    {
        public string? Extra { get; set; }
    }

    public sealed class PolymorphicDictHolder
    {
        public Dictionary<string, DictBaseItem>? Items { get; set; }
    }

    public sealed class RichDictionaryModel
    {
        [XmlAttribute("id")]
        public string? Id { get; set; }

        public Dictionary<string, int>? IntMap { get; set; }
        public IDictionary<string, string?>? StringMap { get; set; }
        public IReadOnlyDictionary<string, int?>? NullableIntMap { get; set; }
        public FrozenDictionary<string, decimal>? FrozenDecimalMap { get; set; }
        public ImmutableDictionary<string, DictTestStatus>? ImmutableEnumMap { get; set; }
        public IImmutableDictionary<string, DictTestFlags?>? NullableFlagsMap { get; set; }
        public Dictionary<string, byte[]?>? BinaryMap { get; set; }
        public Dictionary<string, Uri?>? UriMap { get; set; }
        public Dictionary<string, Version?>? VersionMap { get; set; }
        public Dictionary<string, DictChildItem?>? ChildMap { get; set; }
        public FrozenDictionary<string, DictTextChild?>? TextChildMap { get; set; }
        public Dictionary<string, List<int>>? ListMap { get; set; }
        public Dictionary<string, FrozenSet<string>>? FrozenSetMap { get; set; }
        public Dictionary<string, Dictionary<string, int>>? NestedDictMap { get; set; }
        public FrozenDictionary<string, FrozenDictionary<string, int>>? FrozenNestedDictMap { get; set; }
        public Dictionary<string, ReadOnlyCollection<DictChildItem>>? ReadOnlyChildListMap { get; set; }
    }

    public sealed class ModernScalarDictionaryModel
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
        public Dictionary<string, XmlQualifiedName?>? QNameMap { get; set; }
        public Dictionary<string, XmlExpandedName?>? ENameMap { get; set; }
        public Dictionary<string, DateOnly>? DateOnlyMap { get; set; }
        public Dictionary<string, TimeOnly>? TimeOnlyMap { get; set; }
        public Dictionary<string, DateTimeOffset>? DtoMap { get; set; }
        public Dictionary<string, Guid>? GuidMap { get; set; }
    }

    [XmlRoot("NsDictEnvelope", Namespace = "urn:env")]
    public sealed class NamespacedDictionaryModel
    {
        [XmlElement("DefaultNsMap", Namespace = "urn:env")]
        public Dictionary<string, string?>? DefaultNsMap { get; set; }

        [XmlElement("CustomNsMap", Namespace = "urn:custom-map")]
        public FrozenDictionary<string, int?>? CustomNsMap { get; set; }

        [XmlElement("EmptyNsMap", Namespace = "")]
        public ImmutableDictionary<string, DictChildItem?>? EmptyNsMap { get; set; }
    }

    public sealed class NullableDictionaryContractModel
    {
        public Dictionary<string, int> RequiredMap { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int>? OptionalMap { get; set; }
        public FrozenSet<string> RequiredSet { get; set; } = FrozenSet<string>.Empty;
        public ReadOnlyCollection<int> RequiredRoList { get; set; } = ReadOnlyCollection<int>.Empty;
    }

    public sealed class ModernCollectionsModel
    {
        public FrozenSet<int>? FrozenInts { get; set; }
        public FrozenSet<string?>? FrozenStrings { get; set; }
        public FrozenSet<int?>? FrozenNullableInts { get; set; }
        public FrozenSet<DictTestStatus>? FrozenEnums { get; set; }
        public FrozenSet<DictChildItem>? FrozenChildren { get; set; }

        public ReadOnlyCollection<int>? RoInts { get; set; }
        public ReadOnlyCollection<string?>? RoStrings { get; set; }
        public ReadOnlyCollection<int?>? RoNullableInts { get; set; }
        public ReadOnlyCollection<DictTestStatus>? RoEnums { get; set; }
        public ReadOnlyCollection<DictChildItem?>? RoChildren { get; set; }

        [XmlArrayItem("Tag")]
        public FrozenSet<string>? NamedFrozenTags { get; set; }

        [XmlArrayItem("Entry")]
        public ReadOnlyCollection<long>? NamedRoLongs { get; set; }

        [XmlElement("FlatFrozen")]
        public FrozenSet<string>? UnwrappedFrozen { get; set; }

        [XmlElement("FlatRo")]
        public ReadOnlyCollection<int>? UnwrappedRo { get; set; }

        [XmlElement("FlatRoChild")]
        public ReadOnlyCollection<DictChildItem>? UnwrappedRoChildren { get; set; }
    }

    public sealed class StreamingDictionaryModel
    {
        [XmlAttribute("id")]
        public string? Id { get; set; }

        public Dictionary<string, int>? IntMap { get; set; }
        public IDictionary<string, string?>? StringMap { get; set; }
        public Dictionary<string, byte[]?>? BinaryMap { get; set; }
        public FrozenDictionary<string, decimal>? FrozenDecimalMap { get; set; }
        public Dictionary<string, DictChildItem?>? ChildMap { get; set; }
        public Dictionary<string, Dictionary<string, int>>? NestedDictMap { get; set; }
    }

    public sealed class CustomHashChild
    {
        public static int HashCalls;

        public int Key { get; set; }
        public string? Label { get; set; }

        public override int GetHashCode()
        {
            Interlocked.Increment(ref HashCalls);
            return Key;
        }

        public override bool Equals(object? obj) => obj is CustomHashChild other && other.Key == Key;
    }

    public sealed class CustomHashFrozenSetEnvelope
    {
        public FrozenSet<CustomHashChild>? Items { get; set; }
        public int Trailing { get; set; }
    }

    public sealed class PurityTrackingDictChild
    {
        public static int CtorCalls;

        public PurityTrackingDictChild() => Interlocked.Increment(ref CtorCalls);

        public string? Name { get; set; }
    }

    public sealed class PurityTrackingDictEnvelope
    {
        public Dictionary<string, PurityTrackingDictChild>? Map { get; set; }
        public int Trailing { get; set; }
    }

    [DataContract(Name = "DcModernEnvelope", Namespace = "urn:dc:modern:1356")]
    public sealed class DcModernCollectionsEnvelope
    {
        [DataMember(Order = 1)]
        public FrozenSet<int>? Codes { get; set; }

        [DataMember(Order = 2)]
        public ReadOnlyCollection<DcCollectionOrderItem>? Orders { get; set; }
    }

    [DataContract(Name = "DcDictEnvelope", Namespace = "urn:dc:dict:1356")]
    public sealed class DcDictionaryEnvelope
    {
        [DataMember(Order = 1)]
        public Dictionary<string, int>? Scores { get; set; }

        [DataMember(Order = 2)]
        public FrozenDictionary<string, string?>? Labels { get; set; }
    }

    private sealed class DelegateKeyPolicy(Func<string, string> convert) : XmlNamingPolicy
    {
        public int Calls { get; private set; }
        public override string ConvertName(string name)
        {
            Calls++;
            return convert(name);
        }
    }

    // =========================================================================
    // 1. Models With Dictionaries: Direct Fast-Path Engagement + Byte Parity
    // =========================================================================

    [Test]
    public async Task ModelDictionaries_AllTypesAndShapes_EngageCompiledInterpretedCoreStreamingAndDeferred_MatchOracleByteForByte()
    {
        var model = new RichDictionaryModel
        {
            Id = "M-1356",
            IntMap = new Dictionary<string, int>(StringComparer.Ordinal) { ["one"] = 1, ["two"] = 2, ["neg"] = -42 },
            StringMap = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["plain"] = "hello",
                ["nil"] = null,
                ["empty"] = string.Empty,
                ["special<&\"'>\r\n\tΩ😀"] = "val<&\"'>\r\n\tΩ😀",
            },
            NullableIntMap = new Dictionary<string, int?>(StringComparer.Ordinal)
            {
                ["some"] = 77,
                ["none"] = null,
            },
            FrozenDecimalMap = new Dictionary<string, decimal>(StringComparer.Ordinal)
            {
                ["tax"] = 12.34m,
                ["zero"] = 0m,
            }.ToFrozenDictionary(),
            ImmutableEnumMap = ImmutableDictionary.CreateRange(new[]
            {
                KeyValuePair.Create("a", DictTestStatus.Active),
                KeyValuePair.Create("b", DictTestStatus.Archived),
            }),
            NullableFlagsMap = ImmutableDictionary.CreateRange(new[]
            {
                KeyValuePair.Create<string, DictTestFlags?>("rw", DictTestFlags.Read | DictTestFlags.Write),
                KeyValuePair.Create<string, DictTestFlags?>("nil", null),
            }),
            BinaryMap = new Dictionary<string, byte[]?>(StringComparer.Ordinal)
            {
                ["bytes"] = [1, 2, 3, 254, 255],
                ["empty"] = [],
                ["nil"] = null,
            },
            UriMap = new Dictionary<string, Uri?>(StringComparer.Ordinal)
            {
                ["home"] = new Uri("https://example.com/a?x=1&y=2"),
                ["nil"] = null,
            },
            VersionMap = new Dictionary<string, Version?>(StringComparer.Ordinal)
            {
                ["v"] = new Version(1, 2, 3, 4),
                ["nil"] = null,
            },
            ChildMap = new Dictionary<string, DictChildItem?>(StringComparer.Ordinal)
            {
                ["first"] = new DictChildItem { Code = "C1", Score = 99, Note = "ok & <fine>" },
                ["empty"] = new DictChildItem(),
                ["nil"] = null,
            },
            TextChildMap = new Dictionary<string, DictTextChild?>(StringComparer.Ordinal)
            {
                ["en"] = new DictTextChild { Lang = "en", Text = "Hello <world>" },
                ["nil"] = null,
            }.ToFrozenDictionary(),
            ListMap = new Dictionary<string, List<int>>(StringComparer.Ordinal)
            {
                ["nums"] = [10, 20, 30],
                ["empty"] = [],
            },
            FrozenSetMap = new Dictionary<string, FrozenSet<string>>(StringComparer.Ordinal)
            {
                ["tags"] = new[] { "x", "y" }.ToFrozenSet(StringComparer.Ordinal),
                ["empty"] = FrozenSet<string>.Empty,
            },
            NestedDictMap = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal)
            {
                ["outer"] = new Dictionary<string, int>(StringComparer.Ordinal) { ["inner"] = 5 },
                ["empty"] = new Dictionary<string, int>(StringComparer.Ordinal),
            },
            FrozenNestedDictMap = new Dictionary<string, FrozenDictionary<string, int>>(StringComparer.Ordinal)
            {
                ["f"] = new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 8 }.ToFrozenDictionary(),
                ["e"] = FrozenDictionary<string, int>.Empty,
            }.ToFrozenDictionary(),
            ReadOnlyChildListMap = new Dictionary<string, ReadOnlyCollection<DictChildItem>>(StringComparer.Ordinal)
            {
                ["ro"] = new ReadOnlyCollection<DictChildItem>([new DictChildItem { Code = "R1", Score = 3 }]),
                ["empty"] = ReadOnlyCollection<DictChildItem>.Empty,
            },
        };

        var fastOpts = new XmlSerializerOptions();
        var oracleOpts = GeneralWriteOptions(fastOpts);
        byte[] oracleBytes = S.SerializeToUtf8Bytes(model, oracleOpts);
        string oracleXml = Encoding.UTF8.GetString(oracleBytes);

        // Warm 4 passes to hit cold interpreted AND compiled DynamicMethod paths on both write and read.
        for (int pass = 0; pass < 4; pass++)
        {
            ReflectionFastWrite.TrySerializeToBytes(model, typeof(RichDictionaryModel), fastOpts, rootInfo: null, out byte[]? fastBytes).ShouldBeTrue();
            Encoding.UTF8.GetString(fastBytes!).ShouldBe(oracleXml);

            ReflectionFastWrite.TrySerializeToString(model, typeof(RichDictionaryModel), fastOpts, rootInfo: null, out string? fastStr).ShouldBeTrue();
            fastStr.ShouldBe(oracleXml);

            using (var ms = new MemoryStream())
            {
                ReflectionFastWrite.TrySerializeToStream(ms, model, typeof(RichDictionaryModel), fastOpts, rootInfo: null).ShouldBeTrue();
                Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(oracleXml);
            }

            var abw = new ArrayBufferWriter<byte>();
            ReflectionFastWrite.TrySerializeToBufferWriterBounded(model, typeof(RichDictionaryModel), fastOpts, rootInfo: null, abw, int.MaxValue).ShouldBeTrue();
            Encoding.UTF8.GetString(abw.WrittenSpan).ShouldBe(oracleXml);

            ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(RichDictionaryModel), fastOpts, rootInfo: null, out object? spanObj).ShouldBeTrue();
            VerifyModel(spanObj.ShouldBeOfType<RichDictionaryModel>());

            ReflectionFastRead.TryDeserializeChars(fastStr.AsSpan(), typeof(RichDictionaryModel), fastOpts, rootInfo: null, out object? charsObj).ShouldBeTrue();
            VerifyModel(charsObj.ShouldBeOfType<RichDictionaryModel>());

            using (var readMs = new MemoryStream(fastBytes!))
            {
                ReflectionFastRead.TryDeserializeStream(readMs, typeof(RichDictionaryModel), fastOpts, rootInfo: null, out object? streamObj).ShouldBeTrue();
                VerifyModel(streamObj.ShouldBeOfType<RichDictionaryModel>());
            }
        }

        // Deferred-interpreted AOT read path
        ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(oracleBytes, typeof(RichDictionaryModel), fastOpts, rootInfo: null, out object? deferredObj).ShouldBeTrue();
        VerifyModel(deferredObj.ShouldBeOfType<RichDictionaryModel>());

        // CoreXmlWriter & CoreXmlReader fast paths
        string coreWriterXml = SerializeViaCoreWriter(model, typeof(RichDictionaryModel), fastOpts);
        coreWriterXml.ShouldBe(oracleXml);
        VerifyModel(DeserializeViaCoreReader<RichDictionaryModel>(coreWriterXml, fastOpts));

        // PipeWriter / Stream async parity (RichDictionaryModel contains [XmlText] child, so also verify StreamingDictionaryModel hits TryGetStreamingPlan!)
        byte[] pipeBytes = await SerializeViaPipeAsync(model, fastOpts);
        Encoding.UTF8.GetString(pipeBytes).ShouldBe(oracleXml);

        var streamModel = new StreamingDictionaryModel
        {
            Id = "S-1356",
            IntMap = model.IntMap,
            StringMap = model.StringMap,
            BinaryMap = model.BinaryMap,
            FrozenDecimalMap = model.FrozenDecimalMap,
            ChildMap = model.ChildMap,
            NestedDictMap = model.NestedDictMap,
        };
        string streamOracleXml = S.Serialize(streamModel, GeneralWriteOptions(fastOpts));
        ReflectionFastWrite.TryGetStreamingPlan(streamModel, typeof(StreamingDictionaryModel), fastOpts, rootInfo: null, out _).ShouldBeTrue();
        byte[] streamPipeBytes = await SerializeViaPipeAsync(streamModel, fastOpts);
        Encoding.UTF8.GetString(streamPipeBytes).ShouldBe(streamOracleXml);

        using (var asyncStream = new MemoryStream())
        {
            await S.SerializeAsync(asyncStream, streamModel, fastOpts);
            Encoding.UTF8.GetString(asyncStream.ToArray()).ShouldBe(streamOracleXml);
        }

        // Indented parity
        var indentedOpts = new XmlSerializerOptions { WriteIndented = true };
        string oracleIndented = S.Serialize(model, GeneralWriteOptions(indentedOpts));
        ReflectionFastWrite.TrySerializeToString(model, typeof(RichDictionaryModel), indentedOpts, rootInfo: null, out string? fastIndented).ShouldBeTrue();
        fastIndented.ShouldBe(oracleIndented);
        byte[] indentedPipe = await SerializeViaPipeAsync(model, indentedOpts);
        Encoding.UTF8.GetString(indentedPipe).ShouldBe(oracleIndented);
        ReflectionFastRead.TryDeserializeSpan(indentedPipe, typeof(RichDictionaryModel), indentedOpts, rootInfo: null, out object? indentedParsed).ShouldBeTrue();
        VerifyModel(indentedParsed.ShouldBeOfType<RichDictionaryModel>());

        static void VerifyModel(RichDictionaryModel m)
        {
            m.Id.ShouldBe("M-1356");
            m.IntMap.ShouldNotBeNull();
            m.IntMap!.Comparer.ShouldBeSameAs(EqualityComparer<string>.Default);
            m.IntMap["one"].ShouldBe(1);
            m.IntMap["two"].ShouldBe(2);
            m.IntMap["neg"].ShouldBe(-42);
            m.StringMap!["plain"].ShouldBe("hello");
            m.StringMap["nil"].ShouldBeNull();
            m.StringMap["empty"].ShouldBe(string.Empty);
            m.StringMap["special<&\"'>\r\n\tΩ😀"].ShouldBe("val<&\"'>\r\n\tΩ😀");
            m.NullableIntMap!["some"].ShouldBe(77);
            m.NullableIntMap["none"].ShouldBeNull();
            m.FrozenDecimalMap!.Comparer.ShouldBeSameAs(EqualityComparer<string>.Default);
            m.FrozenDecimalMap["tax"].ShouldBe(12.34m);
            m.FrozenDecimalMap["zero"].ShouldBe(0m);
            m.ImmutableEnumMap!["a"].ShouldBe(DictTestStatus.Active);
            m.ImmutableEnumMap["b"].ShouldBe(DictTestStatus.Archived);
            m.NullableFlagsMap!["rw"].ShouldBe(DictTestFlags.Read | DictTestFlags.Write);
            m.NullableFlagsMap["nil"].ShouldBeNull();
            m.BinaryMap!["bytes"].ShouldBe([1, 2, 3, 254, 255]);
            (m.BinaryMap["empty"]!).ShouldBeEmpty();
            m.BinaryMap["nil"].ShouldBeNull();
            m.UriMap!["home"].ShouldBe(new Uri("https://example.com/a?x=1&y=2"));
            m.UriMap["nil"].ShouldBeNull();
            m.VersionMap!["v"].ShouldBe(new Version(1, 2, 3, 4));
            m.VersionMap["nil"].ShouldBeNull();
            m.ChildMap!["first"]!.Code.ShouldBe("C1");
            m.ChildMap["first"]!.Score.ShouldBe(99);
            m.ChildMap["first"]!.Note.ShouldBe("ok & <fine>");
            m.ChildMap["empty"].ShouldNotBeNull();
            m.ChildMap["nil"].ShouldBeNull();
            m.TextChildMap!["en"]!.Text.ShouldBe("Hello <world>");
            m.TextChildMap["nil"].ShouldBeNull();
            m.ListMap!["nums"].ShouldBe([10, 20, 30]);
            m.ListMap["empty"].ShouldBeEmpty();
            m.FrozenSetMap!["tags"].SetEquals(["x", "y"]).ShouldBeTrue();
            m.FrozenSetMap["empty"].ShouldBeSameAs(FrozenSet<string>.Empty);
            m.NestedDictMap!["outer"]["inner"].ShouldBe(5);
            m.NestedDictMap["empty"].ShouldBeEmpty();
            m.FrozenNestedDictMap!["f"]["k"].ShouldBe(8);
            m.FrozenNestedDictMap["e"].ShouldBeSameAs(FrozenDictionary<string, int>.Empty);
            m.ReadOnlyChildListMap!["ro"].ShouldHaveSingleItem().Code.ShouldBe("R1");
            m.ReadOnlyChildListMap["empty"].ShouldBeSameAs(ReadOnlyCollection<DictChildItem>.Empty);
        }
    }

    [Test]
    public void ModelDictionaries_ModernBclScalarsAndQNames_EngageFastPathsAndMatchOracleByteForByte()
    {
        var model = new ModernScalarDictionaryModel
        {
            HalfMap = new Dictionary<string, Half>(StringComparer.Ordinal) { ["h"] = (Half)1.5f },
            Int128Map = new Dictionary<string, Int128>(StringComparer.Ordinal) { ["i"] = Int128.Parse("-123456789012345678901234567890", CultureInfo.InvariantCulture) },
            UInt128Map = new Dictionary<string, UInt128>(StringComparer.Ordinal) { ["u"] = UInt128.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture) },
            BigIntMap = new Dictionary<string, BigInteger>(StringComparer.Ordinal) { ["b"] = BigInteger.Parse("99999999999999999999999999999999999999", CultureInfo.InvariantCulture) },
            RuneMap = new Dictionary<string, Rune>(StringComparer.Ordinal) { ["r"] = Rune.GetRuneAt("😀", 0) },
            IpMap = new Dictionary<string, IPAddress?>(StringComparer.Ordinal) { ["v4"] = IPAddress.Parse("192.0.2.1"), ["nil"] = null },
            NetMap = new Dictionary<string, IPNetwork>(StringComparer.Ordinal) { ["net"] = IPNetwork.Parse("10.0.0.0/8") },
            EndPointMap = new Dictionary<string, IPEndPoint?>(StringComparer.Ordinal) { ["ep"] = IPEndPoint.Parse("192.0.2.1:8080"), ["nil"] = null },
            TzMap = new Dictionary<string, TimeZoneInfo?>(StringComparer.Ordinal) { ["utc"] = TimeZoneInfo.Utc, ["nil"] = null },
            CultureMap = new Dictionary<string, CultureInfo?>(StringComparer.Ordinal) { ["inv"] = CultureInfo.InvariantCulture, ["en"] = CultureInfo.GetCultureInfo("en-US"), ["nil"] = null },
            ComplexMap = new Dictionary<string, Complex>(StringComparer.Ordinal) { ["c"] = new Complex(3.5, -2.25) },
            MemMap = new Dictionary<string, Memory<byte>>(StringComparer.Ordinal) { ["m"] = new byte[] { 10, 20 }, ["e"] = Array.Empty<byte>() },
            RomMap = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["r"] = new byte[] { 30, 40 }, ["e"] = Array.Empty<byte>() },
            SegMap = new Dictionary<string, ArraySegment<byte>>(StringComparer.Ordinal) { ["s"] = new ArraySegment<byte>([50, 60]), ["e"] = new ArraySegment<byte>([]) },
            HexMap = new Dictionary<string, XmlHexBinary>(StringComparer.Ordinal) { ["x"] = new XmlHexBinary(new byte[] { 0xAB, 0xCD }), ["e"] = new XmlHexBinary(Array.Empty<byte>()) },
            QNameMap = new Dictionary<string, XmlQualifiedName?>(StringComparer.Ordinal) { ["q"] = new XmlQualifiedName("local", "urn:q"), ["nil"] = null },
            ENameMap = new Dictionary<string, XmlExpandedName?>(StringComparer.Ordinal) { ["e"] = new XmlExpandedName("item", "urn:e"), ["nil"] = null },
            DateOnlyMap = new Dictionary<string, DateOnly>(StringComparer.Ordinal) { ["d"] = new DateOnly(2026, 12, 25) },
            TimeOnlyMap = new Dictionary<string, TimeOnly>(StringComparer.Ordinal) { ["t"] = new TimeOnly(14, 30, 45, 123) },
            DtoMap = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal) { ["dto"] = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.FromHours(2)) },
            GuidMap = new Dictionary<string, Guid>(StringComparer.Ordinal) { ["g"] = Guid.Parse("12345678-1234-1234-1234-1234567890ab") },
        };

        var fastOpts = new XmlSerializerOptions();
        string oracleXml = S.Serialize(model, GeneralWriteOptions(fastOpts));

        for (int pass = 0; pass < 4; pass++)
        {
            ReflectionFastWrite.TrySerializeToBytes(model, typeof(ModernScalarDictionaryModel), fastOpts, rootInfo: null, out byte[]? fastBytes).ShouldBeTrue();
            Encoding.UTF8.GetString(fastBytes!).ShouldBe(oracleXml);

            ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(ModernScalarDictionaryModel), fastOpts, rootInfo: null, out object? parsedObj).ShouldBeTrue();
            Verify(parsedObj.ShouldBeOfType<ModernScalarDictionaryModel>());
        }

        ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(Encoding.UTF8.GetBytes(oracleXml), typeof(ModernScalarDictionaryModel), fastOpts, rootInfo: null, out object? deferredObj).ShouldBeTrue();
        Verify(deferredObj.ShouldBeOfType<ModernScalarDictionaryModel>());

        string coreXml = SerializeViaCoreWriter(model, typeof(ModernScalarDictionaryModel), fastOpts);
        coreXml.ShouldBe(oracleXml);
        Verify(DeserializeViaCoreReader<ModernScalarDictionaryModel>(coreXml, fastOpts));

        static void Verify(ModernScalarDictionaryModel m)
        {
            m.HalfMap!["h"].ShouldBe((Half)1.5f);
            m.Int128Map!["i"].ShouldBe(Int128.Parse("-123456789012345678901234567890", CultureInfo.InvariantCulture));
            m.UInt128Map!["u"].ShouldBe(UInt128.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture));
            m.BigIntMap!["b"].ShouldBe(BigInteger.Parse("99999999999999999999999999999999999999", CultureInfo.InvariantCulture));
            m.RuneMap!["r"].ShouldBe(Rune.GetRuneAt("😀", 0));
            m.IpMap!["v4"].ShouldBe(IPAddress.Parse("192.0.2.1"));
            m.IpMap["nil"].ShouldBeNull();
            m.NetMap!["net"].ShouldBe(IPNetwork.Parse("10.0.0.0/8"));
            m.EndPointMap!["ep"].ShouldBe(IPEndPoint.Parse("192.0.2.1:8080"));
            m.EndPointMap["nil"].ShouldBeNull();
            m.TzMap!["utc"]!.Id.ShouldBe(TimeZoneInfo.Utc.Id);
            m.TzMap["nil"].ShouldBeNull();
            m.CultureMap!["inv"]!.Name.ShouldBe(string.Empty);
            m.CultureMap["en"]!.Name.ShouldBe("en-US");
            m.CultureMap["nil"].ShouldBeNull();
            m.ComplexMap!["c"].ShouldBe(new Complex(3.5, -2.25));
            m.MemMap!["m"].ToArray().ShouldBe([10, 20]);
            m.MemMap["e"].ToArray().ShouldBeEmpty();
            m.RomMap!["r"].ToArray().ShouldBe([30, 40]);
            m.RomMap["e"].ToArray().ShouldBeEmpty();
            m.SegMap!["s"].ToArray().ShouldBe([50, 60]);
            m.SegMap["e"].ToArray().ShouldBeEmpty();
            m.HexMap!["x"].Bytes.ToArray().ShouldBe([0xAB, 0xCD]);
            m.HexMap["e"].Bytes.ToArray().ShouldBeEmpty();
            m.QNameMap!["q"].ShouldBe(new XmlQualifiedName("local", "urn:q"));
            m.QNameMap["nil"].ShouldBeNull();
            m.ENameMap!["e"].ShouldBe(new XmlExpandedName("item", "urn:e"));
            m.ENameMap["nil"].ShouldBeNull();
            m.DateOnlyMap!["d"].ShouldBe(new DateOnly(2026, 12, 25));
            m.TimeOnlyMap!["t"].ShouldBe(new TimeOnly(14, 30, 45, 123));
            m.DtoMap!["dto"].ShouldBe(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.FromHours(2)));
            m.GuidMap!["g"].ShouldBe(Guid.Parse("12345678-1234-1234-1234-1234567890ab"));
        }
    }

    [Test]
    public void NamespacedDictionaries_AndHoistedNamespaces_MatchGeneralOracleByteForByte()
    {
        var model = new NamespacedDictionaryModel
        {
            DefaultNsMap = new Dictionary<string, string?>(StringComparer.Ordinal) { ["k1"] = "v1", ["nil"] = null },
            CustomNsMap = new Dictionary<string, int?>(StringComparer.Ordinal) { ["c1"] = 42, ["c2"] = null }.ToFrozenDictionary(),
            EmptyNsMap = ImmutableDictionary.CreateRange(new[]
            {
                KeyValuePair.Create<string, DictChildItem?>("leaf", new DictChildItem { Code = "L", Score = 7 }),
                KeyValuePair.Create<string, DictChildItem?>("nil", null),
            }),
        };

        // 1. Default namespace (no XmlSerializerNamespaces) -> <Entry key="..." xmlns="">
        var plainOpts = new XmlSerializerOptions();
        string oraclePlain = S.Serialize(model, GeneralWriteOptions(plainOpts));
        for (int pass = 0; pass < 3; pass++)
        {
            ReflectionFastWrite.TrySerializeToBytes(model, typeof(NamespacedDictionaryModel), plainOpts, rootInfo: null, out byte[]? fastBytes).ShouldBeTrue();
            Encoding.UTF8.GetString(fastBytes!).ShouldBe(oraclePlain);
            ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(NamespacedDictionaryModel), plainOpts, rootInfo: null, out object? parsed).ShouldBeTrue();
            var typed = parsed.ShouldBeOfType<NamespacedDictionaryModel>();
            typed.DefaultNsMap!["k1"].ShouldBe("v1");
            typed.DefaultNsMap["nil"].ShouldBeNull();
            typed.CustomNsMap!["c1"].ShouldBe(42);
            typed.CustomNsMap["c2"].ShouldBeNull();
            typed.EmptyNsMap!["leaf"]!.Score.ShouldBe(7);
            typed.EmptyNsMap["nil"].ShouldBeNull();
        }

        // 2. Hoisted XmlSerializerNamespaces with prebound xsi prefix & custom prefix
        var ns = new XmlSerializerNamespaces();
        ns.Add("env", "urn:env");
        ns.Add("cm", "urn:custom-map");
        ns.Add("xsi", Xsi);
        var hoistedOpts = new XmlSerializerOptions { Namespaces = ns };
        string oracleHoisted = S.Serialize(model, GeneralWriteOptions(hoistedOpts));
        for (int pass = 0; pass < 3; pass++)
        {
            ReflectionFastWrite.TrySerializeToBytes(model, typeof(NamespacedDictionaryModel), hoistedOpts, rootInfo: null, out byte[]? fastBytes).ShouldBeTrue();
            Encoding.UTF8.GetString(fastBytes!).ShouldBe(oracleHoisted);
            ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(NamespacedDictionaryModel), hoistedOpts, rootInfo: null, out object? parsed).ShouldBeTrue();
            var typed = parsed.ShouldBeOfType<NamespacedDictionaryModel>();
            typed.DefaultNsMap!["k1"].ShouldBe("v1");
            typed.DefaultNsMap["nil"].ShouldBeNull();
            typed.CustomNsMap!["c1"].ShouldBe(42);
            typed.CustomNsMap["c2"].ShouldBeNull();
        }
    }

    // =========================================================================
    // 2. Root-Level Dictionaries
    // =========================================================================

    [Test]
    public async Task RootDictionaries_AllSupportedTypes_EngageFastWriteReadAndStreaming_MatchOracleByteForByte()
    {
        await VerifyRootDictAsync(new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1, ["b"] = 2 });
        await VerifyRootDictAsync<IDictionary<string, string?>>(new Dictionary<string, string?>(StringComparer.Ordinal) { ["x"] = "val<&>", ["nil"] = null, ["empty"] = "" });
        await VerifyRootDictAsync<IReadOnlyDictionary<string, int?>>(new Dictionary<string, int?>(StringComparer.Ordinal) { ["n"] = null, ["v"] = 9 });
        await VerifyRootDictAsync(new Dictionary<string, decimal>(StringComparer.Ordinal) { ["p"] = 3.14m }.ToFrozenDictionary());
        await VerifyRootDictAsync(ImmutableDictionary.CreateRange(new[] { KeyValuePair.Create("k", DictTestStatus.Active) }));
        await VerifyRootDictAsync<IImmutableDictionary<string, byte[]?>>(ImmutableDictionary.CreateRange(new[] { KeyValuePair.Create<string, byte[]?>("bin", [7, 8, 9]), KeyValuePair.Create<string, byte[]?>("nil", null) }));
        await VerifyRootDictAsync(new Dictionary<string, DictChildItem?>(StringComparer.Ordinal) { ["c"] = new DictChildItem { Code = "A", Score = 5 }, ["nil"] = null });
        await VerifyRootDictAsync(new Dictionary<string, List<int>>(StringComparer.Ordinal) { ["nums"] = [1, 2, 3], ["empty"] = [] });
        await VerifyRootDictAsync(new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal) { ["out"] = new Dictionary<string, int>(StringComparer.Ordinal) { ["in"] = 4 } });

        // Empty singletons & nil roots
        var opts = new XmlSerializerOptions();
        foreach (string empty in new[] { "<FrozenDictionary />", "<FrozenDictionary></FrozenDictionary>" })
        {
            ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(empty), typeof(FrozenDictionary<string, int>), opts, rootInfo: null, out object? obj).ShouldBeTrue();
            obj.ShouldBeSameAs(FrozenDictionary<string, int>.Empty);
        }
        foreach (string empty in new[] { "<ImmutableDictionary />", "<ImmutableDictionary></ImmutableDictionary>" })
        {
            ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(empty), typeof(ImmutableDictionary<string, int>), opts, rootInfo: null, out object? obj).ShouldBeTrue();
            obj.ShouldBeSameAs(ImmutableDictionary<string, int>.Empty);
        }
        byte[] nilRoot = Encoding.UTF8.GetBytes($"<Dictionary xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" />");
        ReflectionFastWrite.TrySerializeToBytes(null, typeof(Dictionary<string, int>), opts, rootInfo: null, out byte[]? fastNil).ShouldBeTrue();
        Encoding.UTF8.GetString(fastNil!).ShouldBe(Encoding.UTF8.GetString(nilRoot));
        ReflectionFastRead.TryDeserializeSpan(nilRoot, typeof(Dictionary<string, int>), opts, rootInfo: null, out object? parsedNil).ShouldBeTrue();
        parsedNil.ShouldBeNull();
    }

    private static async Task VerifyRootDictAsync<T>(T value)
    {
        var fastOpts = new XmlSerializerOptions();
        var oracleOpts = GeneralWriteOptions(fastOpts);
        string oracleXml = S.Serialize(value, oracleOpts);

        for (int pass = 0; pass < 3; pass++)
        {
            ReflectionFastWrite.TrySerializeToBytes(value, typeof(T), fastOpts, rootInfo: null, out byte[]? fastBytes).ShouldBeTrue();
            Encoding.UTF8.GetString(fastBytes!).ShouldBe(oracleXml);

            ReflectionFastWrite.TrySerializeToString(value, typeof(T), fastOpts, rootInfo: null, out string? fastStr).ShouldBeTrue();
            fastStr.ShouldBe(oracleXml);

            using (var ms = new MemoryStream())
            {
                ReflectionFastWrite.TrySerializeToStream(ms, value, typeof(T), fastOpts, rootInfo: null).ShouldBeTrue();
                Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(oracleXml);
            }

            var abw = new ArrayBufferWriter<byte>();
            ReflectionFastWrite.TrySerializeToBufferWriterBounded(value, typeof(T), fastOpts, rootInfo: null, abw, int.MaxValue).ShouldBeTrue();
            Encoding.UTF8.GetString(abw.WrittenSpan).ShouldBe(oracleXml);

            ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(T), fastOpts, rootInfo: null, out object? parsed).ShouldBeTrue();
            S.Serialize((T)parsed!, oracleOpts).ShouldBe(oracleXml);

            ReflectionFastRead.TryDeserializeChars(fastStr.AsSpan(), typeof(T), fastOpts, rootInfo: null, out object? parsedChars).ShouldBeTrue();
            S.Serialize((T)parsedChars!, oracleOpts).ShouldBe(oracleXml);
        }

        string rootName = typeof(T).IsGenericType ? typeof(T).Name.Split('`')[0] : typeof(T).Name;
        ReflectionFastWrite.TryGetStreamingCollectionPlan(value, typeof(T), rootName, string.Empty, fastOpts, rootInfo: null, out _).ShouldBeTrue();
        byte[] pipeBytes = await SerializeViaPipeAsync(value, fastOpts);
        Encoding.UTF8.GetString(pipeBytes).ShouldBe(oracleXml);

        var indentedOpts = new XmlSerializerOptions { WriteIndented = true };
        string oracleIndented = S.Serialize(value, GeneralWriteOptions(indentedOpts));
        ReflectionFastWrite.TrySerializeToString(value, typeof(T), indentedOpts, rootInfo: null, out string? fastIndented).ShouldBeTrue();
        fastIndented.ShouldBe(oracleIndented);
    }

    // =========================================================================
    // 3. DictionaryKeyPolicy, Options, Large Streaming & Polymorphism
    // =========================================================================

    [Test]
    public async Task DictionaryKeyPolicy_EngagesFastWrite_PreservesExactErrorsCollisionsAndPartialStreamOutput()
    {
        var model = new RichDictionaryModel
        {
            IntMap = new Dictionary<string, int>(StringComparer.Ordinal) { ["FirstKey"] = 1, ["SecondKey"] = 2 },
            FrozenDecimalMap = new Dictionary<string, decimal>(StringComparer.Ordinal) { ["TotalAmount"] = 9.5m }.ToFrozenDictionary(),
        };

        var camelOpts = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        string oracleXml = S.Serialize(model, GeneralWriteOptions(camelOpts));

        for (int pass = 0; pass < 3; pass++)
        {
            ReflectionFastWrite.TrySerializeToBytes(model, typeof(RichDictionaryModel), camelOpts, rootInfo: null, out byte[]? fastBytes).ShouldBeTrue();
            Encoding.UTF8.GetString(fastBytes!).ShouldBe(oracleXml);
            oracleXml.ShouldContain("key=\"firstKey\"",Shouldly.Case.Sensitive);
            oracleXml.ShouldContain("key=\"totalAmount\"",Shouldly.Case.Sensitive);
        }

        // Write-only: reading back keeps transformed literal keys
        ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(oracleXml), typeof(RichDictionaryModel), camelOpts, rootInfo: null, out object? readObj).ShouldBeTrue();
        var readModel = readObj.ShouldBeOfType<RichDictionaryModel>();
        readModel.IntMap!.ContainsKey("firstKey").ShouldBeTrue();
        readModel.FrozenDecimalMap!.ContainsKey("totalAmount").ShouldBeTrue();

        // Root dictionary with custom policy
        var customPolicy = new DelegateKeyPolicy(k => "p_" + k);
        var rootPolicyOpts = new XmlSerializerOptions { DictionaryKeyPolicy = customPolicy };
        var rootDict = new Dictionary<string, int>(StringComparer.Ordinal) { ["Alpha"] = 10, ["Beta"] = 20 };
        ReflectionFastWrite.TrySerializeToString(rootDict, typeof(Dictionary<string, int>), rootPolicyOpts, rootInfo: null, out string? rootXml).ShouldBeTrue();
        customPolicy.Calls.ShouldBe(2); // Called once per entry on fast path
        rootXml.ShouldBe(S.Serialize(rootDict, GeneralWriteOptions(rootPolicyOpts)));

        // Transformed key collision throws exact XmlProcessingException (ordinal even with PropertyNameCaseInsensitive)
        var collideOpts = new XmlSerializerOptions
        {
            DictionaryKeyPolicy = new DelegateKeyPolicy(k => k.ToLowerInvariant()),
            PropertyNameCaseInsensitive = true,
        };
        var colliding = new Dictionary<string, int>(StringComparer.Ordinal) { ["Key"] = 1, ["key"] = 2 };
        XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(colliding, collideOpts));
        ex.Message.ShouldBe("Dictionary key naming policy produced duplicate key 'key'.");

        // Null policy return throws exact InvalidOperationException
        var nullPolicyOpts = new XmlSerializerOptions { DictionaryKeyPolicy = new DelegateKeyPolicy(_ => null!) };
        InvalidOperationException nullEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            S.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 }, nullPolicyOpts));
        nullEx.Message.ShouldBe("The dictionary key naming policy returned null.");

        // Throwing policy on MemoryStream retains partial output from prior entry
        var sentinel = new ApplicationException("policy boom");
        var throwOpts = new XmlSerializerOptions
        {
            DictionaryKeyPolicy = new DelegateKeyPolicy(k => string.Equals(k, "b", StringComparison.Ordinal) ? throw sentinel : k),
        };
        using var partialStream = new MemoryStream();
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() =>
            S.Serialize(partialStream, new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1, ["b"] = 2 }, throwOpts)).ShouldBeSameAs(sentinel);
        Encoding.UTF8.GetString(partialStream.ToArray()).ShouldContain("key=\"a\"",Shouldly.Case.Sensitive);

        // Streaming PipeWriter with DictionaryKeyPolicy
        byte[] streamedPolicy = await SerializeViaPipeAsync(model, camelOpts);
        Encoding.UTF8.GetString(streamedPolicy).ShouldBe(oracleXml);
    }

    [Test]
    public async Task LargeDictionaries_StreamingChunkingAndBackpressure_MatchGeneralOracleByteForByte()
    {
        var largeStrings = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (int i = 0; i < 200; i++)
            largeStrings[$"k{i:D4}"] = i == 50 ? new string('Z', 9000) + "<&>" : $"value-{i:D4}";

        var largeBytes = new Dictionary<string, byte[]?>(StringComparer.Ordinal)
        {
            ["huge"] = Enumerable.Range(0, 6000).Select(i => (byte)(i & 0xFF)).ToArray(),
            ["small"] = [1, 2, 3],
            ["nil"] = null,
        };

        var model = new StreamingDictionaryModel { StringMap = largeStrings, BinaryMap = largeBytes };
        var opts = new XmlSerializerOptions();
        string oracleXml = S.Serialize(model, GeneralWriteOptions(opts));

        ReflectionFastWrite.TryGetStreamingPlan(model, typeof(StreamingDictionaryModel), opts, rootInfo: null, out _).ShouldBeTrue();
        byte[] pipeBytes = await SerializeViaPipeAsync(model, opts);
        Encoding.UTF8.GetString(pipeBytes).ShouldBe(oracleXml);

        using var asyncMs = new MemoryStream();
        await S.SerializeAsync(asyncMs, model, opts);
        Encoding.UTF8.GetString(asyncMs.ToArray()).ShouldBe(oracleXml);

        ReflectionFastRead.TryDeserializeSpan(pipeBytes, typeof(StreamingDictionaryModel), opts, rootInfo: null, out object? parsedObj).ShouldBeTrue();
        var parsed = parsedObj.ShouldBeOfType<StreamingDictionaryModel>();
        parsed.StringMap!.Count.ShouldBe(200);
        parsed.StringMap["k0050"].ShouldBe(largeStrings["k0050"]);
        parsed.BinaryMap!["huge"].ShouldBe(largeBytes["huge"]);
    }

    [Test]
    public void Options_WhenWritingNull_WhenWritingDefault_RespectNullable_CaseInsensitive_AndPolymorphismRejection()
    {
        // WhenWritingNull & WhenWritingDefault
        var sparse = new RichDictionaryModel
        {
            IntMap = null,
            StringMap = new Dictionary<string, string?>(StringComparer.Ordinal) { ["k"] = null, ["e"] = "" },
            FrozenDecimalMap = FrozenDictionary<string, decimal>.Empty,
            ChildMap = new Dictionary<string, DictChildItem?>(StringComparer.Ordinal)
            {
                ["c"] = new DictChildItem { Code = null, Score = 0, Note = null },
                ["n"] = null,
            },
        };
        foreach (XmlIgnoreCondition cond in new[] { XmlIgnoreCondition.WhenWritingNull, XmlIgnoreCondition.WhenWritingDefault })
        {
            var opts = new XmlSerializerOptions { DefaultIgnoreCondition = cond };
            string oracle = S.Serialize(sparse, GeneralWriteOptions(opts));
            for (int pass = 0; pass < 3; pass++)
            {
                ReflectionFastWrite.TrySerializeToBytes(sparse, typeof(RichDictionaryModel), opts, rootInfo: null, out byte[]? fastBytes).ShouldBeTrue();
                Encoding.UTF8.GetString(fastBytes!).ShouldBe(oracle);
            }
            oracle.ShouldNotContain("<IntMap",Shouldly.Case.Sensitive);
            oracle.ShouldContain("<FrozenDecimalMap />",Shouldly.Case.Sensitive);
            oracle.ShouldContain("key=\"k\"",Shouldly.Case.Sensitive);
        }

        // RespectNullableAnnotations = true
        var nullableOpts = new XmlSerializerOptions { RespectNullableAnnotations = true };
        var nullViolation = new NullableDictionaryContractModel { RequiredMap = null! };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(nullViolation, nullableOpts));

        byte[] nilRequiredMap = Encoding.UTF8.GetBytes($"<NullableDictionaryContractModel><RequiredMap xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" /></NullableDictionaryContractModel>");
        ReflectionFastRead.TryDeserializeSpan(nilRequiredMap, typeof(NullableDictionaryContractModel), nullableOpts, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<NullableDictionaryContractModel>(nilRequiredMap, nullableOpts));

        byte[] nilRequiredSet = Encoding.UTF8.GetBytes($"<NullableDictionaryContractModel><RequiredSet xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" /></NullableDictionaryContractModel>");
        ReflectionFastRead.TryDeserializeSpan(nilRequiredSet, typeof(NullableDictionaryContractModel), nullableOpts, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<NullableDictionaryContractModel>(nilRequiredSet, nullableOpts));

        byte[] nilRequiredRo = Encoding.UTF8.GetBytes($"<NullableDictionaryContractModel><RequiredRoList xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" /></NullableDictionaryContractModel>");
        ReflectionFastRead.TryDeserializeSpan(nilRequiredRo, typeof(NullableDictionaryContractModel), nullableOpts, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<NullableDictionaryContractModel>(nilRequiredRo, nullableOpts));

        byte[] nilOptional = Encoding.UTF8.GetBytes($"<NullableDictionaryContractModel><OptionalMap xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" /></NullableDictionaryContractModel>");
        ReflectionFastRead.TryDeserializeSpan(nilOptional, typeof(NullableDictionaryContractModel), nullableOpts, rootInfo: null, out object? optParsed).ShouldBeTrue();
        optParsed.ShouldBeOfType<NullableDictionaryContractModel>().OptionalMap.ShouldBeNull();

        // PropertyNameCaseInsensitive = true matches property name case-insensitively while keys stay case-sensitive ordinal
        var ciOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        byte[] ciXml = "<RichDictionaryModel><intmap><Entry key=\"A\"><Value>1</Value></Entry><Entry key=\"a\"><Value>2</Value></Entry></intmap></RichDictionaryModel>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(ciXml, typeof(RichDictionaryModel), ciOpts, rootInfo: null, out object? ciObj).ShouldBeTrue();
        var ciModel = ciObj.ShouldBeOfType<RichDictionaryModel>();
        ciModel.IntMap!["A"].ShouldBe(1);
        ciModel.IntMap["a"].ShouldBe(2);

        // Polymorphic derived subtype in NestedDictionary must throw on both cold and warmed compiled fast paths
        var baseHolder = new PolymorphicDictHolder { Items = new Dictionary<string, DictBaseItem>(StringComparer.Ordinal) { ["ok"] = new DictBaseItem { Id = 1 } } };
        var derivedHolder = new PolymorphicDictHolder { Items = new Dictionary<string, DictBaseItem>(StringComparer.Ordinal) { ["bad"] = new DictDerivedItem { Id = 2, Extra = "x" } } };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(derivedHolder));
        for (int i = 0; i < 4; i++)
            ReflectionFastWrite.TrySerializeToBytes(baseHolder, typeof(PolymorphicDictHolder), new XmlSerializerOptions(), rootInfo: null, out _).ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(derivedHolder));
    }

    // =========================================================================
    // 4. FrozenSet<T> & ReadOnlyCollection<T> (Models + Roots)
    // =========================================================================

    [Test]
    public async Task FrozenSetAndReadOnlyCollection_ModelsAndRoots_EngageAllFastPathsAndMatchOracleByteForByte()
    {
        var model = new ModernCollectionsModel
        {
            FrozenInts = new[] { 10, 20, 30 }.ToFrozenSet(),
            FrozenStrings = new[] { "alpha", null, string.Empty, "Ω<&>" }.ToFrozenSet(),
            FrozenNullableInts = new int?[] { 1, null, 2 }.ToFrozenSet(),
            FrozenEnums = new[] { DictTestStatus.Active, DictTestStatus.Archived }.ToFrozenSet(),
            FrozenChildren = new[] { new DictChildItem { Code = "FC1", Score = 5 } }.ToFrozenSet(),
            RoInts = new ReadOnlyCollection<int>([7, 8, 9]),
            RoStrings = new ReadOnlyCollection<string?>(["x", null, "", "y<&>"]),
            RoNullableInts = new ReadOnlyCollection<int?>([null, 42]),
            RoEnums = new ReadOnlyCollection<DictTestStatus>([DictTestStatus.None, DictTestStatus.Active]),
            RoChildren = new ReadOnlyCollection<DictChildItem?>([new DictChildItem { Code = "RC1", Score = 11 }, null]),
            NamedFrozenTags = new[] { "t1", "t2" }.ToFrozenSet(StringComparer.Ordinal),
            NamedRoLongs = new ReadOnlyCollection<long>([100L, 200L]),
            UnwrappedFrozen = new[] { "u1", "u2" }.ToFrozenSet(StringComparer.Ordinal),
            UnwrappedRo = new ReadOnlyCollection<int>([55, 66]),
            UnwrappedRoChildren = new ReadOnlyCollection<DictChildItem>([new DictChildItem { Code = "UR1", Score = 3 }]),
        };

        var fastOpts = new XmlSerializerOptions();
        string oracleXml = S.Serialize(model, GeneralWriteOptions(fastOpts));

        for (int pass = 0; pass < 4; pass++)
        {
            ReflectionFastWrite.TrySerializeToBytes(model, typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out byte[]? fastBytes).ShouldBeTrue();
            Encoding.UTF8.GetString(fastBytes!).ShouldBe(oracleXml);

            ReflectionFastWrite.TrySerializeToString(model, typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out string? fastStr).ShouldBeTrue();
            fastStr.ShouldBe(oracleXml);

            ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out object? parsedObj).ShouldBeTrue();
            VerifyModern(parsedObj.ShouldBeOfType<ModernCollectionsModel>());
        }

        // Deferred-interpreted AOT read path
        ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(Encoding.UTF8.GetBytes(oracleXml), typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out object? deferredObj).ShouldBeTrue();
        VerifyModern(deferredObj.ShouldBeOfType<ModernCollectionsModel>());

        // CoreWriter / CoreReader fast paths
        string coreXml = SerializeViaCoreWriter(model, typeof(ModernCollectionsModel), fastOpts);
        coreXml.ShouldBe(oracleXml);
        VerifyModern(DeserializeViaCoreReader<ModernCollectionsModel>(coreXml, fastOpts));

        // Streaming PipeWriter
        ReflectionFastWrite.TryGetStreamingPlan(model, typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out _).ShouldBeTrue();
        byte[] pipeBytes = await SerializeViaPipeAsync(model, fastOpts);
        Encoding.UTF8.GetString(pipeBytes).ShouldBe(oracleXml);

        // Empty singletons on model properties (compiled + deferred + CoreReader)
        byte[] emptyPropsXml = "<ModernCollectionsModel><FrozenInts /><RoInts></RoInts><FrozenStrings></FrozenStrings><RoChildren /></ModernCollectionsModel>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(emptyPropsXml, typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out object? emptySpanObj).ShouldBeTrue();
        var emptySpan = emptySpanObj.ShouldBeOfType<ModernCollectionsModel>();
        emptySpan.FrozenInts.ShouldBeSameAs(FrozenSet<int>.Empty);
        emptySpan.RoInts.ShouldBeSameAs(ReadOnlyCollection<int>.Empty);
        emptySpan.FrozenStrings.ShouldBeSameAs(FrozenSet<string?>.Empty);
        emptySpan.RoChildren.ShouldBeSameAs(ReadOnlyCollection<DictChildItem?>.Empty);

        ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(emptyPropsXml, typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out object? emptyDefObj).ShouldBeTrue();
        var emptyDef = emptyDefObj.ShouldBeOfType<ModernCollectionsModel>();
        emptyDef.FrozenInts.ShouldBeSameAs(FrozenSet<int>.Empty);
        emptyDef.RoInts.ShouldBeSameAs(ReadOnlyCollection<int>.Empty);

        var emptyCore = DeserializeViaCoreReader<ModernCollectionsModel>(Encoding.UTF8.GetString(emptyPropsXml), fastOpts);
        emptyCore.FrozenInts.ShouldBeSameAs(FrozenSet<int>.Empty);
        emptyCore.RoInts.ShouldBeSameAs(ReadOnlyCollection<int>.Empty);

        // UseCollectionPropertyNameAsItemName
        var propNameOpts = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true };
        string oraclePropName = S.Serialize(model, GeneralWriteOptions(propNameOpts));
        ReflectionFastWrite.TrySerializeToString(model, typeof(ModernCollectionsModel), propNameOpts, rootInfo: null, out string? fastPropName).ShouldBeTrue();
        fastPropName.ShouldBe(oraclePropName);
        ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(fastPropName!), typeof(ModernCollectionsModel), propNameOpts, rootInfo: null, out object? propNameParsed).ShouldBeTrue();
        VerifyModern(propNameParsed.ShouldBeOfType<ModernCollectionsModel>());

        // Root FrozenSet<T> & ReadOnlyCollection<T> (scalars + nested + empty + nil + DataContract + streaming)
        await VerifyRootModernCollectionAsync(new[] { 1, 2, 3 }.ToFrozenSet(), fastOpts);
        await VerifyRootModernCollectionAsync(new[] { new DictChildItem { Code = "A", Score = 1 } }.ToFrozenSet(), fastOpts);
        await VerifyRootModernCollectionAsync(new ReadOnlyCollection<string?>(["a", null, "b"]), fastOpts);
        await VerifyRootModernCollectionAsync(new ReadOnlyCollection<DictChildItem>([new DictChildItem { Code = "B", Score = 2 }]), fastOpts);

        ReflectionFastRead.TryDeserializeSpan("<FrozenSet />"u8, typeof(FrozenSet<int>), fastOpts, rootInfo: null, out object? emptyRootFs).ShouldBeTrue();
        emptyRootFs.ShouldBeSameAs(FrozenSet<int>.Empty);
        ReflectionFastRead.TryDeserializeSpan("<ReadOnlyCollection />"u8, typeof(ReadOnlyCollection<int>), fastOpts, rootInfo: null, out object? emptyRootRo).ShouldBeTrue();
        emptyRootRo.ShouldBeSameAs(ReadOnlyCollection<int>.Empty);

        // DataContract FrozenSet & ReadOnlyCollection
        var dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        var dcEnv = new DcModernCollectionsEnvelope
        {
            Codes = new[] { 10, 20 }.ToFrozenSet(),
            Orders = new ReadOnlyCollection<DcCollectionOrderItem>([new DcCollectionOrderItem { Sku = "S1", Price = 5.5m }]),
        };
        string dcOracle = S.Serialize(dcEnv, GeneralWriteOptions(dcOpts));
        ReflectionFastWrite.TrySerializeToBytes(dcEnv, typeof(DcModernCollectionsEnvelope), dcOpts, rootInfo: null, out byte[]? dcFastBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(dcFastBytes!).ShouldBe(dcOracle);
        ReflectionFastRead.TryDeserializeSpan(dcFastBytes!, typeof(DcModernCollectionsEnvelope), dcOpts, rootInfo: null, out object? dcParsedObj).ShouldBeTrue();
        var dcParsed = dcParsedObj.ShouldBeOfType<DcModernCollectionsEnvelope>();
        dcParsed.Codes!.SetEquals([10, 20]).ShouldBeTrue();
        (dcParsed.Orders!).ShouldHaveSingleItem().Sku.ShouldBe("S1");

        // ReadOnlyCollection<T> wrapping custom CountingBackingList<T> enumerates ONCE
        var backing = new CountingBackingList<int>([1, 2, 3]);
        var wrapped = new ModernCollectionsModel { RoInts = new ReadOnlyCollection<int>(backing) };
        using (var ms = new MemoryStream())
            await S.SerializeAsync(ms, wrapped);
        backing.EnumerationCount.ShouldBe(1);
        backing.IndexerReads.ShouldBe(0);

        static void VerifyModern(ModernCollectionsModel m)
        {
            m.FrozenInts!.SetEquals([10, 20, 30]).ShouldBeTrue();
            m.FrozenStrings!.Comparer.ShouldBeSameAs(EqualityComparer<string>.Default);
            m.FrozenStrings.SetEquals(["alpha", null, string.Empty, "Ω<&>"]).ShouldBeTrue();
            m.FrozenNullableInts!.SetEquals([1, null, 2]).ShouldBeTrue();
            m.FrozenEnums!.SetEquals([DictTestStatus.Active, DictTestStatus.Archived]).ShouldBeTrue();
            (m.FrozenChildren!).ShouldHaveSingleItem().Code.ShouldBe("FC1");
            m.RoInts.ShouldBe([7, 8, 9]);
            m.RoStrings.ShouldBe(["x", null, "", "y<&>"]);
            m.RoNullableInts.ShouldBe([null, 42]);
            m.RoEnums.ShouldBe([DictTestStatus.None, DictTestStatus.Active]);
            m.RoChildren!.Count.ShouldBe(2);
            m.RoChildren[0]!.Code.ShouldBe("RC1");
            m.RoChildren[1].ShouldBeNull();
            m.NamedFrozenTags!.SetEquals(["t1", "t2"]).ShouldBeTrue();
            m.NamedRoLongs.ShouldBe([100L, 200L]);
            m.UnwrappedFrozen!.SetEquals(["u1", "u2"]).ShouldBeTrue();
            m.UnwrappedRo.ShouldBe([55, 66]);
            (m.UnwrappedRoChildren!).ShouldHaveSingleItem().Code.ShouldBe("UR1");
        }
    }

    private static async Task VerifyRootModernCollectionAsync<T>(T value, XmlSerializerOptions opts)
    {
        string oracleXml = S.Serialize(value, GeneralWriteOptions(opts));
        for (int pass = 0; pass < 3; pass++)
        {
            ReflectionFastWrite.TrySerializeToBytes(value, typeof(T), opts, rootInfo: null, out byte[]? fastBytes).ShouldBeTrue();
            Encoding.UTF8.GetString(fastBytes!).ShouldBe(oracleXml);

            ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(T), opts, rootInfo: null, out object? parsed).ShouldBeTrue();
            S.Serialize((T)parsed!, GeneralWriteOptions(opts)).ShouldBe(oracleXml);
        }

        string rootName = typeof(T).IsGenericType ? typeof(T).Name.Split('`')[0] : typeof(T).Name;
        ReflectionFastWrite.TryGetStreamingCollectionPlan(value, typeof(T), rootName, string.Empty, opts, rootInfo: null, out _).ShouldBeTrue();
        byte[] pipeBytes = await SerializeViaPipeAsync(value, opts);
        Encoding.UTF8.GetString(pipeBytes).ShouldBe(oracleXml);
    }

    // =========================================================================
    // 5. Security, Purity, Duplicate-Key Rejection & DataContract Clean Decline
    // =========================================================================

    [Test]
    public void SecurityAndPurity_DuplicateKeys_MalformedEntries_Quotas_AndDeferredHashing()
    {
        var opts = new XmlSerializerOptions();

        // 1. Duplicate keys rejected across scalar, string?, nullable, nested, collection, root, compiled, deferred, and CoreReader
        string[] dupCases =
        [
            "<RichDictionaryModel><IntMap><Entry key=\"a\"><Value>1</Value></Entry><Entry key=\"a\"><Value>2</Value></Entry></IntMap></RichDictionaryModel>",
            "<RichDictionaryModel><StringMap><Entry key=\"a\"><Value>x</Value></Entry><Entry key=\"a\"><Value>y</Value></Entry></StringMap></RichDictionaryModel>",
            "<RichDictionaryModel><NullableIntMap><Entry key=\"a\"><Value>1</Value></Entry><Entry key=\"a\"><Value xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" /></Entry></NullableIntMap></RichDictionaryModel>",
            "<RichDictionaryModel><ChildMap><Entry key=\"a\"><Value><Score>1</Score></Value></Entry><Entry key=\"a\"><Value><Score>2</Score></Value></Entry></ChildMap></RichDictionaryModel>",
            "<RichDictionaryModel><ListMap><Entry key=\"a\"><Value><Item>1</Item></Value></Entry><Entry key=\"a\"><Value><Item>2</Item></Value></Entry></ListMap></RichDictionaryModel>",
        ];

        // Warm compiled plan first
        byte[] warm = "<RichDictionaryModel><IntMap><Entry key=\"k\"><Value>1</Value></Entry></IntMap></RichDictionaryModel>"u8.ToArray();
        for (int i = 0; i < 4; i++)
            ReflectionFastRead.TryDeserializeSpan(warm, typeof(RichDictionaryModel), opts, rootInfo: null, out _).ShouldBeTrue();

        foreach (string dupXml in dupCases)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(dupXml);
            ReflectionFastRead.TryDeserializeSpan(utf8, typeof(RichDictionaryModel), opts, rootInfo: null, out _).ShouldBeFalse();
            ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(utf8, typeof(RichDictionaryModel), opts, rootInfo: null, out _).ShouldBeFalse();
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RichDictionaryModel>(dupXml, opts));
            ex.Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);

            // CoreXmlReader fast path throws exact same exception
            using var sr = new StringReader(dupXml);
            using var reader = opts.CreateSerializerReader(sr);
            XmlProcessingException coreEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(RichDictionaryModel), opts, rootInfo: null, out _));
            coreEx.Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);
        }

        // Root duplicate key
        byte[] rootDup = "<FrozenDictionary><Entry key=\"x\"><Value>1</Value></Entry><Entry key=\"x\"><Value>2</Value></Entry></FrozenDictionary>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(rootDup, typeof(FrozenDictionary<string, int>), opts, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, int>>(rootDup, opts)).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);

        // 2. Malformed dictionary entries decline cleanly and throw XmlProcessingException
        string[] malformedCases =
        [
            $"<RichDictionaryModel><IntMap><Entry key=\"a\" xmlns:xsi=\"{Xsi}\" xsi:nil=\"false\"><Value>1</Value></Entry></IntMap></RichDictionaryModel>",
            $"<RichDictionaryModel><IntMap><Entry key=\"a\" xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /></IntMap></RichDictionaryModel>",
            "<RichDictionaryModel><IntMap><Entry><Value>1</Value></Entry></IntMap></RichDictionaryModel>",
            "<RichDictionaryModel><IntMap><Entry key=\"a\" /></IntMap></RichDictionaryModel>",
            "<RichDictionaryModel><IntMap><Entry key=\"a\"><Value>1</Value><Value>2</Value></Entry></IntMap></RichDictionaryModel>",
            $"<RichDictionaryModel><IntMap><Entry key=\"a\"><Value xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /></Entry></IntMap></RichDictionaryModel>",
            "<RichDictionaryModel><IntMap><Entry key=\"a\"><Value>1</Value></Entry></IntMap>",
        ];
        foreach (string badXml in malformedCases)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(badXml);
            ReflectionFastRead.TryDeserializeSpan(utf8, typeof(RichDictionaryModel), opts, rootInfo: null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RichDictionaryModel>(badXml, opts));
        }

        // Non-nullable value-type Memory<byte> rejects xsi:nil="true"
        byte[] nilMem = Encoding.UTF8.GetBytes($"<ModernScalarDictionaryModel><MemMap><Entry key=\"a\"><Value xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /></Entry></MemMap></ModernScalarDictionaryModel>");
        ReflectionFastRead.TryDeserializeSpan(nilMem, typeof(ModernScalarDictionaryModel), opts, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ModernScalarDictionaryModel>(nilMem, opts));

        // Invalid UTF-8 bytes decline cleanly
        byte[] invalidUtf8 = [0x3C, (byte)'D', (byte)'i', (byte)'c', (byte)'t', (byte)'>', 0xFF, 0xFE];
        ReflectionFastRead.TryDeserializeSpan(invalidUtf8, typeof(Dictionary<string, string?>), opts, rootInfo: null, out _).ShouldBeFalse();

        // 3. Disallow unmapped attributes on <Entry> & unmapped sibling elements
        var disallowOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        byte[] extraAttrEntry = "<RichDictionaryModel><IntMap><Entry key=\"a\" extra=\"1\"><Value>1</Value></Entry></IntMap></RichDictionaryModel>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(extraAttrEntry, typeof(RichDictionaryModel), disallowOpts, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RichDictionaryModel>(extraAttrEntry, disallowOpts));

        byte[] unknownChild = "<RichDictionaryModel><IntMap><Other>9</Other><Entry key=\"a\"><Value>1</Value></Entry></IntMap></RichDictionaryModel>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(unknownChild, typeof(RichDictionaryModel), disallowOpts, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RichDictionaryModel>(unknownChild, disallowOpts));
        // Skip mode skips unknown sibling element and reads valid entry!
        ReflectionFastRead.TryDeserializeSpan(unknownChild, typeof(RichDictionaryModel), opts, rootInfo: null, out object? skippedObj).ShouldBeTrue();
        skippedObj.ShouldBeOfType<RichDictionaryModel>().IntMap!["a"].ShouldBe(1);

        // 4. MaxDepth and MaxCharactersInDocument
        var shallowOpts = new XmlSerializerOptions { MaxDepth = 2 };
        byte[] rootDictBytes = "<Dictionary><Entry key=\"a\"><Value>1</Value></Entry></Dictionary>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(rootDictBytes, typeof(Dictionary<string, int>), shallowOpts, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Dictionary<string, int>>(rootDictBytes, shallowOpts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 }, shallowOpts));

        var tightCharsOpts = new XmlSerializerOptions { MaxCharactersInDocument = rootDictBytes.Length - 1 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Dictionary<string, int>>(rootDictBytes, tightCharsOpts));

        // 5. Purity: FrozenSet<CustomHashChild> with custom GetHashCode defers hashing; malformed trailing XML invokes zero GetHashCode calls on fast decline
        CustomHashChild.HashCalls = 0;
        byte[] validCustomHash = "<CustomHashFrozenSetEnvelope><Items><Item><Key>1</Key><Label>a</Label></Item><Item><Key>1</Key><Label>b</Label></Item></Items><Trailing>7</Trailing></CustomHashFrozenSetEnvelope>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(validCustomHash, typeof(CustomHashFrozenSetEnvelope), opts, rootInfo: null, out object? chObj).ShouldBeTrue();
        var chEnv = chObj.ShouldBeOfType<CustomHashFrozenSetEnvelope>();
        (chEnv.Items!).ShouldHaveSingleItem();
        chEnv.Trailing.ShouldBe(7);
        (CustomHashChild.HashCalls > 0).ShouldBeTrue();

        CustomHashChild.HashCalls = 0;
        byte[] malformedTrailingHash = "<CustomHashFrozenSetEnvelope><Items><Item><Key>1</Key><Label>a</Label></Item></Items><Trailing>not-an-int</Trailing></CustomHashFrozenSetEnvelope>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(malformedTrailingHash, typeof(CustomHashFrozenSetEnvelope), opts, rootInfo: null, out _).ShouldBeFalse();
        CustomHashChild.HashCalls.ShouldBe(0);

        // Purity: Deferred dictionary read does not construct values when trailing XML is malformed
        PurityTrackingDictChild.CtorCalls = 0;
        byte[] malformedTrailingDict = "<PurityTrackingDictEnvelope><Map><Entry key=\"a\"><Value><Name>ok</Name></Value></Entry></Map><Trailing>bad</Trailing></PurityTrackingDictEnvelope>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(malformedTrailingDict, typeof(PurityTrackingDictEnvelope), opts, rootInfo: null, out _).ShouldBeFalse();
        PurityTrackingDictChild.CtorCalls.ShouldBe(0);
    }

    [Test]
    public void DataContractDictionaries_DeclineStandardFastPathCleanly_AndRoundTripWithExactDataContractWireFormat()
    {
        var dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        var dcEnv = new DcDictionaryEnvelope
        {
            Scores = new Dictionary<string, int>(StringComparer.Ordinal) { ["x"] = 10 },
            Labels = new Dictionary<string, string?>(StringComparer.Ordinal) { ["k"] = "v", ["nil"] = null }.ToFrozenDictionary(),
        };

        // DataContractDictionaryConverterFactory owns DataContract dictionaries; standard fast path must decline cleanly!
        ReflectionFastWrite.TrySerializeToBytes(dcEnv, typeof(DcDictionaryEnvelope), dcOpts, rootInfo: null, out _).ShouldBeFalse();
        ReflectionFastWrite.TrySerializeToBytes(dcEnv.Scores, typeof(Dictionary<string, int>), dcOpts, rootInfo: null, out _).ShouldBeFalse();
        ReflectionFastWrite.TrySerializeToBytes(dcEnv.Labels, typeof(FrozenDictionary<string, string?>), dcOpts, rootInfo: null, out _).ShouldBeFalse();

        string dcXml = S.Serialize(dcEnv, dcOpts);
        dcXml.ShouldContain("KeyValueOfstringint",Shouldly.Case.Sensitive);
        dcXml.ShouldContain("KeyValueOfstringstring",Shouldly.Case.Sensitive);
        ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(dcXml), typeof(DcDictionaryEnvelope), dcOpts, rootInfo: null, out _).ShouldBeFalse();

        DcDictionaryEnvelope? roundTripped = S.Deserialize<DcDictionaryEnvelope>(dcXml, dcOpts);
        roundTripped.ShouldNotBeNull();
        roundTripped!.Scores!["x"].ShouldBe(10);
        roundTripped.Labels!["k"].ShouldBe("v");
        roundTripped.Labels["nil"].ShouldBeNull();
    }

    // =========================================================================
    // 6. Independent-Review Regression Tests (Findings #1-#5)
    // =========================================================================

#pragma warning disable CA1067 // Intentionally implements IEquatable<T> without overriding object.Equals/GetHashCode to test HasDefaultObjectEquality.
    public sealed class EquatableOnlyChild : IEquatable<EquatableOnlyChild>
    {
        public static int EqualsCalls;

        public int Key { get; set; }
        public string? Label { get; set; }

        public bool Equals(EquatableOnlyChild? other)
        {
            Interlocked.Increment(ref EqualsCalls);
            return other is not null && Key == other.Key;
        }
    }
#pragma warning restore CA1067

    public sealed class EquatableOnlyFrozenSetEnvelope
    {
        public FrozenSet<EquatableOnlyChild>? Items { get; set; }
        public int Trailing { get; set; }
    }

    public sealed class ModelWithSmallDict
    {
        public string? Name { get; set; }
        public Dictionary<string, int>? Map { get; set; }
    }

    public class BudgetBaseItem
    {
        public virtual string? Label { get; set; }
    }

    public sealed class BudgetDerivedThrowingItem : BudgetBaseItem
    {
        public override string? Label
        {
            get => throw new InvalidOperationException("Must not be evaluated during budget estimation.");
            set { }
        }
    }

    public sealed class BudgetPolymorphicDictHolder
    {
        public Dictionary<string, BudgetBaseItem>? Items { get; set; }
    }

    [Test]
    public void ReviewRegressions_GenuineFrozenSetGuard_RootListDictPolicyStream_IEquatablePurity_StreamingRootName_AndBudgetPolymorphism()
    {
        var opts = new XmlSerializerOptions();

        // Finding #1: IsGenuineBclFrozenSet guard in all 8 compiled sequence helpers accepts all BCL FrozenSet implementations and rejects non-BCL types
        ReflectionFastCommon.IsGenuineBclFrozenSet(FrozenSet<int>.Empty.GetType()).ShouldBeTrue();
        ReflectionFastCommon.IsGenuineBclFrozenSet(new[] { 1 }.ToFrozenSet().GetType()).ShouldBeTrue();
        ReflectionFastCommon.IsGenuineBclFrozenSet(new[] { 1, 2, 3, 4, 5 }.ToFrozenSet().GetType()).ShouldBeTrue();
        ReflectionFastCommon.IsGenuineBclFrozenSet(new[] { "a", "b", "c" }.ToFrozenSet(StringComparer.Ordinal).GetType()).ShouldBeTrue();
        ReflectionFastCommon.IsGenuineBclFrozenSet(new[] { new DictChildItem { Code = "C" } }.ToFrozenSet().GetType()).ShouldBeTrue();
        ReflectionFastCommon.IsGenuineBclFrozenSet(typeof(HashSet<int>)).ShouldBeFalse();
        ReflectionFastCommon.IsGenuineBclFrozenSet(typeof(List<string>)).ShouldBeFalse();
        ReflectionFastCommon.IsGenuineBclFrozenSet(typeof(ModernCollectionsModel)).ShouldBeFalse();

        var warmModel = new ModernCollectionsModel
        {
            FrozenInts = new[] { 10, 20 }.ToFrozenSet(),
            FrozenStrings = new string?[] { "right1", "right2" }.ToFrozenSet(StringComparer.Ordinal),
            FrozenNullableInts = new int?[] { 1, null }.ToFrozenSet(),
            FrozenChildren = new[] { new DictChildItem { Code = "GOOD", Score = 7 } }.ToFrozenSet(),
        };
        string oracleWarm = S.Serialize(warmModel, GeneralWriteOptions(opts));
        for (int i = 0; i < 4; i++)
        {
            ReflectionFastWrite.TrySerializeToBytes(warmModel, typeof(ModernCollectionsModel), opts, rootInfo: null, out byte[]? fastWarm).ShouldBeTrue();
            Encoding.UTF8.GetString(fastWarm!).ShouldBe(oracleWarm);
        }

        // Finding #2: Root List<ModelWithDict> on MemoryStream under throwing DictionaryKeyPolicy must preserve partial stream output parity
        var sentinel = new ApplicationException("root list policy boom");
        var listData = new List<ModelWithSmallDict>
        {
            new() { Name = "first", Map = new Dictionary<string, int>(StringComparer.Ordinal) { ["ok"] = 1 } },
            new() { Name = "second", Map = new Dictionary<string, int>(StringComparer.Ordinal) { ["boom"] = 2 } },
        };
        var fastPolicyOpts = new XmlSerializerOptions
        {
            DictionaryKeyPolicy = new DelegateKeyPolicy(k => string.Equals(k, "boom", StringComparison.Ordinal) ? throw sentinel : "p_" + k),
        };
        var oraclePolicyOpts = GeneralWriteOptions(new XmlSerializerOptions
        {
            DictionaryKeyPolicy = new DelegateKeyPolicy(k => string.Equals(k, "boom", StringComparison.Ordinal) ? throw sentinel : "p_" + k),
        });

        using (var probeMs = new MemoryStream())
            ReflectionFastWrite.TrySerializeToStream(probeMs, listData, typeof(List<ModelWithSmallDict>), fastPolicyOpts, rootInfo: null).ShouldBeFalse();

        using var fastStream = new MemoryStream();
        using var oracleStream = new MemoryStream();
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Serialize(fastStream, listData, fastPolicyOpts)).ShouldBeSameAs(sentinel);
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Serialize(oracleStream, listData, oraclePolicyOpts)).ShouldBeSameAs(sentinel);
        string fastPartial = Encoding.UTF8.GetString(fastStream.ToArray());
        string oraclePartial = Encoding.UTF8.GetString(oracleStream.ToArray());
        fastPartial.ShouldContain("key=\"p_ok\"",Shouldly.Case.Sensitive);
        fastPartial.ShouldBe(oraclePartial);

        // Finding #3: IEquatable<T>-only type in FrozenSet<T> must force deferred materialization for read purity
        ReflectionFastCommon.HasDefaultObjectEquality(typeof(EquatableOnlyChild)).ShouldBeFalse();
        EquatableOnlyChild.EqualsCalls = 0;
        byte[] validEq = "<EquatableOnlyFrozenSetEnvelope><Items><Item><Key>1</Key><Label>a</Label></Item><Item><Key>2</Key><Label>b</Label></Item></Items><Trailing>5</Trailing></EquatableOnlyFrozenSetEnvelope>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(validEq, typeof(EquatableOnlyFrozenSetEnvelope), opts, rootInfo: null, out object? eqObj).ShouldBeTrue();
        var eqEnv = eqObj.ShouldBeOfType<EquatableOnlyFrozenSetEnvelope>();
        eqEnv.Items!.Count.ShouldBe(2);
        eqEnv.Trailing.ShouldBe(5);

        EquatableOnlyChild.EqualsCalls = 0;
        byte[] badEq = "<EquatableOnlyFrozenSetEnvelope><Items><Item><Key>1</Key><Label>a</Label></Item><Item><Key>1</Key><Label>b</Label></Item></Items><Trailing>not-an-int</Trailing></EquatableOnlyFrozenSetEnvelope>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(badEq, typeof(EquatableOnlyFrozenSetEnvelope), opts, rootInfo: null, out _).ShouldBeFalse();
        EquatableOnlyChild.EqualsCalls.ShouldBe(0);

        // Finding #4: TryGetStreamingCollectionPlan must reject rootName/rootNs mismatches for root dictionaries
        var rootDict = new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 1 };
        ReflectionFastWrite.TryGetStreamingCollectionPlan(rootDict, typeof(Dictionary<string, int>), "Dictionary", string.Empty, opts, rootInfo: null, out _).ShouldBeTrue();
        ReflectionFastWrite.TryGetStreamingCollectionPlan(rootDict, typeof(Dictionary<string, int>), "CustomRoot", string.Empty, opts, rootInfo: null, out _).ShouldBeFalse();
        ReflectionFastWrite.TryGetStreamingCollectionPlan(rootDict, typeof(Dictionary<string, int>), "Dictionary", "urn:mismatch", opts, rootInfo: null, out _).ShouldBeFalse();

        // Finding #5: EstimateWithinBudget must reject polymorphic derived values in NestedDictionary without evaluating child plan getters
        var validPolyHolder = new BudgetPolymorphicDictHolder
        {
            Items = new Dictionary<string, BudgetBaseItem>(StringComparer.Ordinal) { ["b"] = new BudgetBaseItem { Label = "ok" } },
        };
        ReflectionFastWrite.IsBoundedFastWriteCandidate(validPolyHolder, typeof(BudgetPolymorphicDictHolder), opts, 4096).ShouldBeTrue();

        var polyHolder = new BudgetPolymorphicDictHolder
        {
            Items = new Dictionary<string, BudgetBaseItem>(StringComparer.Ordinal) { ["d"] = new BudgetDerivedThrowingItem() },
        };
        ReflectionFastWrite.IsBoundedFastWriteCandidate(polyHolder, typeof(BudgetPolymorphicDictHolder), opts, 4096).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(polyHolder, opts));
    }
}
