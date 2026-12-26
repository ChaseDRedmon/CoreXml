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
using Xunit;
using S = CoreXml.XmlSerializer;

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
        Assert.True(ReflectionFastWrite.TrySerializeToCoreWriter(writer, value, type, options, rootInfo: null));
        writer.Flush();
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }

    private static T DeserializeViaCoreReader<T>(string xml, XmlSerializerOptions options)
    {
        using var sr = new StringReader(xml);
        using var reader = options.CreateSerializerReader(sr);
        Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(T), options, rootInfo: null, out object? parsed));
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

    [Fact]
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
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(model, typeof(RichDictionaryModel), fastOpts, rootInfo: null, out byte[]? fastBytes));
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(fastBytes!));

            Assert.True(ReflectionFastWrite.TrySerializeToString(model, typeof(RichDictionaryModel), fastOpts, rootInfo: null, out string? fastStr));
            Assert.Equal(oracleXml, fastStr);

            using (var ms = new MemoryStream())
            {
                Assert.True(ReflectionFastWrite.TrySerializeToStream(ms, model, typeof(RichDictionaryModel), fastOpts, rootInfo: null));
                Assert.Equal(oracleXml, Encoding.UTF8.GetString(ms.ToArray()));
            }

            var abw = new ArrayBufferWriter<byte>();
            Assert.True(ReflectionFastWrite.TrySerializeToBufferWriterBounded(model, typeof(RichDictionaryModel), fastOpts, rootInfo: null, abw, int.MaxValue));
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(abw.WrittenSpan));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(RichDictionaryModel), fastOpts, rootInfo: null, out object? spanObj));
            VerifyModel(Assert.IsType<RichDictionaryModel>(spanObj));

            Assert.True(ReflectionFastRead.TryDeserializeChars(fastStr.AsSpan(), typeof(RichDictionaryModel), fastOpts, rootInfo: null, out object? charsObj));
            VerifyModel(Assert.IsType<RichDictionaryModel>(charsObj));

            using (var readMs = new MemoryStream(fastBytes!))
            {
                Assert.True(ReflectionFastRead.TryDeserializeStream(readMs, typeof(RichDictionaryModel), fastOpts, rootInfo: null, out object? streamObj));
                VerifyModel(Assert.IsType<RichDictionaryModel>(streamObj));
            }
        }

        // Deferred-interpreted AOT read path
        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(oracleBytes, typeof(RichDictionaryModel), fastOpts, rootInfo: null, out object? deferredObj));
        VerifyModel(Assert.IsType<RichDictionaryModel>(deferredObj));

        // CoreXmlWriter & CoreXmlReader fast paths
        string coreWriterXml = SerializeViaCoreWriter(model, typeof(RichDictionaryModel), fastOpts);
        Assert.Equal(oracleXml, coreWriterXml);
        VerifyModel(DeserializeViaCoreReader<RichDictionaryModel>(coreWriterXml, fastOpts));

        // PipeWriter / Stream async parity (RichDictionaryModel contains [XmlText] child, so also verify StreamingDictionaryModel hits TryGetStreamingPlan!)
        byte[] pipeBytes = await SerializeViaPipeAsync(model, fastOpts);
        Assert.Equal(oracleXml, Encoding.UTF8.GetString(pipeBytes));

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
        Assert.True(ReflectionFastWrite.TryGetStreamingPlan(streamModel, typeof(StreamingDictionaryModel), fastOpts, rootInfo: null, out _));
        byte[] streamPipeBytes = await SerializeViaPipeAsync(streamModel, fastOpts);
        Assert.Equal(streamOracleXml, Encoding.UTF8.GetString(streamPipeBytes));

        using (var asyncStream = new MemoryStream())
        {
            await S.SerializeAsync(asyncStream, streamModel, fastOpts);
            Assert.Equal(streamOracleXml, Encoding.UTF8.GetString(asyncStream.ToArray()));
        }

        // Indented parity
        var indentedOpts = new XmlSerializerOptions { WriteIndented = true };
        string oracleIndented = S.Serialize(model, GeneralWriteOptions(indentedOpts));
        Assert.True(ReflectionFastWrite.TrySerializeToString(model, typeof(RichDictionaryModel), indentedOpts, rootInfo: null, out string? fastIndented));
        Assert.Equal(oracleIndented, fastIndented);
        byte[] indentedPipe = await SerializeViaPipeAsync(model, indentedOpts);
        Assert.Equal(oracleIndented, Encoding.UTF8.GetString(indentedPipe));
        Assert.True(ReflectionFastRead.TryDeserializeSpan(indentedPipe, typeof(RichDictionaryModel), indentedOpts, rootInfo: null, out object? indentedParsed));
        VerifyModel(Assert.IsType<RichDictionaryModel>(indentedParsed));

        static void VerifyModel(RichDictionaryModel m)
        {
            Assert.Equal("M-1356", m.Id);
            Assert.NotNull(m.IntMap);
            Assert.Same(EqualityComparer<string>.Default, m.IntMap!.Comparer);
            Assert.Equal(1, m.IntMap["one"]);
            Assert.Equal(2, m.IntMap["two"]);
            Assert.Equal(-42, m.IntMap["neg"]);
            Assert.Equal("hello", m.StringMap!["plain"]);
            Assert.Null(m.StringMap["nil"]);
            Assert.Equal(string.Empty, m.StringMap["empty"]);
            Assert.Equal("val<&\"'>\r\n\tΩ😀", m.StringMap["special<&\"'>\r\n\tΩ😀"]);
            Assert.Equal(77, m.NullableIntMap!["some"]);
            Assert.Null(m.NullableIntMap["none"]);
            Assert.Same(EqualityComparer<string>.Default, m.FrozenDecimalMap!.Comparer);
            Assert.Equal(12.34m, m.FrozenDecimalMap["tax"]);
            Assert.Equal(0m, m.FrozenDecimalMap["zero"]);
            Assert.Equal(DictTestStatus.Active, m.ImmutableEnumMap!["a"]);
            Assert.Equal(DictTestStatus.Archived, m.ImmutableEnumMap["b"]);
            Assert.Equal(DictTestFlags.Read | DictTestFlags.Write, m.NullableFlagsMap!["rw"]);
            Assert.Null(m.NullableFlagsMap["nil"]);
            Assert.Equal([1, 2, 3, 254, 255], m.BinaryMap!["bytes"]);
            Assert.Empty(m.BinaryMap["empty"]!);
            Assert.Null(m.BinaryMap["nil"]);
            Assert.Equal(new Uri("https://example.com/a?x=1&y=2"), m.UriMap!["home"]);
            Assert.Null(m.UriMap["nil"]);
            Assert.Equal(new Version(1, 2, 3, 4), m.VersionMap!["v"]);
            Assert.Null(m.VersionMap["nil"]);
            Assert.Equal("C1", m.ChildMap!["first"]!.Code);
            Assert.Equal(99, m.ChildMap["first"]!.Score);
            Assert.Equal("ok & <fine>", m.ChildMap["first"]!.Note);
            Assert.NotNull(m.ChildMap["empty"]);
            Assert.Null(m.ChildMap["nil"]);
            Assert.Equal("Hello <world>", m.TextChildMap!["en"]!.Text);
            Assert.Null(m.TextChildMap["nil"]);
            Assert.Equal([10, 20, 30], m.ListMap!["nums"]);
            Assert.Empty(m.ListMap["empty"]);
            Assert.True(m.FrozenSetMap!["tags"].SetEquals(["x", "y"]));
            Assert.Same(FrozenSet<string>.Empty, m.FrozenSetMap["empty"]);
            Assert.Equal(5, m.NestedDictMap!["outer"]["inner"]);
            Assert.Empty(m.NestedDictMap["empty"]);
            Assert.Equal(8, m.FrozenNestedDictMap!["f"]["k"]);
            Assert.Same(FrozenDictionary<string, int>.Empty, m.FrozenNestedDictMap["e"]);
            Assert.Equal("R1", Assert.Single(m.ReadOnlyChildListMap!["ro"]).Code);
            Assert.Same(ReadOnlyCollection<DictChildItem>.Empty, m.ReadOnlyChildListMap["empty"]);
        }
    }

    [Fact]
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
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(model, typeof(ModernScalarDictionaryModel), fastOpts, rootInfo: null, out byte[]? fastBytes));
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(fastBytes!));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(ModernScalarDictionaryModel), fastOpts, rootInfo: null, out object? parsedObj));
            Verify(Assert.IsType<ModernScalarDictionaryModel>(parsedObj));
        }

        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(Encoding.UTF8.GetBytes(oracleXml), typeof(ModernScalarDictionaryModel), fastOpts, rootInfo: null, out object? deferredObj));
        Verify(Assert.IsType<ModernScalarDictionaryModel>(deferredObj));

        string coreXml = SerializeViaCoreWriter(model, typeof(ModernScalarDictionaryModel), fastOpts);
        Assert.Equal(oracleXml, coreXml);
        Verify(DeserializeViaCoreReader<ModernScalarDictionaryModel>(coreXml, fastOpts));

        static void Verify(ModernScalarDictionaryModel m)
        {
            Assert.Equal((Half)1.5f, m.HalfMap!["h"]);
            Assert.Equal(Int128.Parse("-123456789012345678901234567890", CultureInfo.InvariantCulture), m.Int128Map!["i"]);
            Assert.Equal(UInt128.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture), m.UInt128Map!["u"]);
            Assert.Equal(BigInteger.Parse("99999999999999999999999999999999999999", CultureInfo.InvariantCulture), m.BigIntMap!["b"]);
            Assert.Equal(Rune.GetRuneAt("😀", 0), m.RuneMap!["r"]);
            Assert.Equal(IPAddress.Parse("192.0.2.1"), m.IpMap!["v4"]);
            Assert.Null(m.IpMap["nil"]);
            Assert.Equal(IPNetwork.Parse("10.0.0.0/8"), m.NetMap!["net"]);
            Assert.Equal(IPEndPoint.Parse("192.0.2.1:8080"), m.EndPointMap!["ep"]);
            Assert.Null(m.EndPointMap["nil"]);
            Assert.Equal(TimeZoneInfo.Utc.Id, m.TzMap!["utc"]!.Id);
            Assert.Null(m.TzMap["nil"]);
            Assert.Equal(string.Empty, m.CultureMap!["inv"]!.Name);
            Assert.Equal("en-US", m.CultureMap["en"]!.Name);
            Assert.Null(m.CultureMap["nil"]);
            Assert.Equal(new Complex(3.5, -2.25), m.ComplexMap!["c"]);
            Assert.Equal([10, 20], m.MemMap!["m"].ToArray());
            Assert.Empty(m.MemMap["e"].ToArray());
            Assert.Equal([30, 40], m.RomMap!["r"].ToArray());
            Assert.Empty(m.RomMap["e"].ToArray());
            Assert.Equal([50, 60], m.SegMap!["s"].ToArray());
            Assert.Empty(m.SegMap["e"].ToArray());
            Assert.Equal([0xAB, 0xCD], m.HexMap!["x"].Bytes.ToArray());
            Assert.Empty(m.HexMap["e"].Bytes.ToArray());
            Assert.Equal(new XmlQualifiedName("local", "urn:q"), m.QNameMap!["q"]);
            Assert.Null(m.QNameMap["nil"]);
            Assert.Equal(new XmlExpandedName("item", "urn:e"), m.ENameMap!["e"]);
            Assert.Null(m.ENameMap["nil"]);
            Assert.Equal(new DateOnly(2026, 12, 25), m.DateOnlyMap!["d"]);
            Assert.Equal(new TimeOnly(14, 30, 45, 123), m.TimeOnlyMap!["t"]);
            Assert.Equal(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.FromHours(2)), m.DtoMap!["dto"]);
            Assert.Equal(Guid.Parse("12345678-1234-1234-1234-1234567890ab"), m.GuidMap!["g"]);
        }
    }

    [Fact]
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
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(model, typeof(NamespacedDictionaryModel), plainOpts, rootInfo: null, out byte[]? fastBytes));
            Assert.Equal(oraclePlain, Encoding.UTF8.GetString(fastBytes!));
            Assert.True(ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(NamespacedDictionaryModel), plainOpts, rootInfo: null, out object? parsed));
            var typed = Assert.IsType<NamespacedDictionaryModel>(parsed);
            Assert.Equal("v1", typed.DefaultNsMap!["k1"]);
            Assert.Null(typed.DefaultNsMap["nil"]);
            Assert.Equal(42, typed.CustomNsMap!["c1"]);
            Assert.Null(typed.CustomNsMap["c2"]);
            Assert.Equal(7, typed.EmptyNsMap!["leaf"]!.Score);
            Assert.Null(typed.EmptyNsMap["nil"]);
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
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(model, typeof(NamespacedDictionaryModel), hoistedOpts, rootInfo: null, out byte[]? fastBytes));
            Assert.Equal(oracleHoisted, Encoding.UTF8.GetString(fastBytes!));
            Assert.True(ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(NamespacedDictionaryModel), hoistedOpts, rootInfo: null, out object? parsed));
            var typed = Assert.IsType<NamespacedDictionaryModel>(parsed);
            Assert.Equal("v1", typed.DefaultNsMap!["k1"]);
            Assert.Null(typed.DefaultNsMap["nil"]);
            Assert.Equal(42, typed.CustomNsMap!["c1"]);
            Assert.Null(typed.CustomNsMap["c2"]);
        }
    }

    // =========================================================================
    // 2. Root-Level Dictionaries
    // =========================================================================

    [Fact]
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
            Assert.True(ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(empty), typeof(FrozenDictionary<string, int>), opts, rootInfo: null, out object? obj));
            Assert.Same(FrozenDictionary<string, int>.Empty, obj);
        }
        foreach (string empty in new[] { "<ImmutableDictionary />", "<ImmutableDictionary></ImmutableDictionary>" })
        {
            Assert.True(ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(empty), typeof(ImmutableDictionary<string, int>), opts, rootInfo: null, out object? obj));
            Assert.Same(ImmutableDictionary<string, int>.Empty, obj);
        }
        byte[] nilRoot = Encoding.UTF8.GetBytes($"<Dictionary xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" />");
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(null, typeof(Dictionary<string, int>), opts, rootInfo: null, out byte[]? fastNil));
        Assert.Equal(Encoding.UTF8.GetString(nilRoot), Encoding.UTF8.GetString(fastNil!));
        Assert.True(ReflectionFastRead.TryDeserializeSpan(nilRoot, typeof(Dictionary<string, int>), opts, rootInfo: null, out object? parsedNil));
        Assert.Null(parsedNil);
    }

    private static async Task VerifyRootDictAsync<T>(T value)
    {
        var fastOpts = new XmlSerializerOptions();
        var oracleOpts = GeneralWriteOptions(fastOpts);
        string oracleXml = S.Serialize(value, oracleOpts);

        for (int pass = 0; pass < 3; pass++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(value, typeof(T), fastOpts, rootInfo: null, out byte[]? fastBytes));
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(fastBytes!));

            Assert.True(ReflectionFastWrite.TrySerializeToString(value, typeof(T), fastOpts, rootInfo: null, out string? fastStr));
            Assert.Equal(oracleXml, fastStr);

            using (var ms = new MemoryStream())
            {
                Assert.True(ReflectionFastWrite.TrySerializeToStream(ms, value, typeof(T), fastOpts, rootInfo: null));
                Assert.Equal(oracleXml, Encoding.UTF8.GetString(ms.ToArray()));
            }

            var abw = new ArrayBufferWriter<byte>();
            Assert.True(ReflectionFastWrite.TrySerializeToBufferWriterBounded(value, typeof(T), fastOpts, rootInfo: null, abw, int.MaxValue));
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(abw.WrittenSpan));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(T), fastOpts, rootInfo: null, out object? parsed));
            Assert.Equal(oracleXml, S.Serialize((T)parsed!, oracleOpts));

            Assert.True(ReflectionFastRead.TryDeserializeChars(fastStr.AsSpan(), typeof(T), fastOpts, rootInfo: null, out object? parsedChars));
            Assert.Equal(oracleXml, S.Serialize((T)parsedChars!, oracleOpts));
        }

        string rootName = typeof(T).IsGenericType ? typeof(T).Name.Split('`')[0] : typeof(T).Name;
        Assert.True(ReflectionFastWrite.TryGetStreamingCollectionPlan(value, typeof(T), rootName, string.Empty, fastOpts, rootInfo: null, out _));
        byte[] pipeBytes = await SerializeViaPipeAsync(value, fastOpts);
        Assert.Equal(oracleXml, Encoding.UTF8.GetString(pipeBytes));

        var indentedOpts = new XmlSerializerOptions { WriteIndented = true };
        string oracleIndented = S.Serialize(value, GeneralWriteOptions(indentedOpts));
        Assert.True(ReflectionFastWrite.TrySerializeToString(value, typeof(T), indentedOpts, rootInfo: null, out string? fastIndented));
        Assert.Equal(oracleIndented, fastIndented);
    }

    // =========================================================================
    // 3. DictionaryKeyPolicy, Options, Large Streaming & Polymorphism
    // =========================================================================

    [Fact]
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
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(model, typeof(RichDictionaryModel), camelOpts, rootInfo: null, out byte[]? fastBytes));
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(fastBytes!));
            Assert.Contains("key=\"firstKey\"", oracleXml, StringComparison.Ordinal);
            Assert.Contains("key=\"totalAmount\"", oracleXml, StringComparison.Ordinal);
        }

        // Write-only: reading back keeps transformed literal keys
        Assert.True(ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(oracleXml), typeof(RichDictionaryModel), camelOpts, rootInfo: null, out object? readObj));
        var readModel = Assert.IsType<RichDictionaryModel>(readObj);
        Assert.True(readModel.IntMap!.ContainsKey("firstKey"));
        Assert.True(readModel.FrozenDecimalMap!.ContainsKey("totalAmount"));

        // Root dictionary with custom policy
        var customPolicy = new DelegateKeyPolicy(k => "p_" + k);
        var rootPolicyOpts = new XmlSerializerOptions { DictionaryKeyPolicy = customPolicy };
        var rootDict = new Dictionary<string, int>(StringComparer.Ordinal) { ["Alpha"] = 10, ["Beta"] = 20 };
        Assert.True(ReflectionFastWrite.TrySerializeToString(rootDict, typeof(Dictionary<string, int>), rootPolicyOpts, rootInfo: null, out string? rootXml));
        Assert.Equal(2, customPolicy.Calls); // Called once per entry on fast path
        Assert.Equal(S.Serialize(rootDict, GeneralWriteOptions(rootPolicyOpts)), rootXml);

        // Transformed key collision throws exact XmlProcessingException (ordinal even with PropertyNameCaseInsensitive)
        var collideOpts = new XmlSerializerOptions
        {
            DictionaryKeyPolicy = new DelegateKeyPolicy(k => k.ToLowerInvariant()),
            PropertyNameCaseInsensitive = true,
        };
        var colliding = new Dictionary<string, int>(StringComparer.Ordinal) { ["Key"] = 1, ["key"] = 2 };
        XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => S.Serialize(colliding, collideOpts));
        Assert.Equal("Dictionary key naming policy produced duplicate key 'key'.", ex.Message);

        // Null policy return throws exact InvalidOperationException
        var nullPolicyOpts = new XmlSerializerOptions { DictionaryKeyPolicy = new DelegateKeyPolicy(_ => null!) };
        InvalidOperationException nullEx = Assert.Throws<InvalidOperationException>(() =>
            S.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 }, nullPolicyOpts));
        Assert.Equal("The dictionary key naming policy returned null.", nullEx.Message);

        // Throwing policy on MemoryStream retains partial output from prior entry
        var sentinel = new ApplicationException("policy boom");
        var throwOpts = new XmlSerializerOptions
        {
            DictionaryKeyPolicy = new DelegateKeyPolicy(k => string.Equals(k, "b", StringComparison.Ordinal) ? throw sentinel : k),
        };
        using var partialStream = new MemoryStream();
        Assert.Same(sentinel, Assert.Throws<ApplicationException>(() =>
            S.Serialize(partialStream, new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1, ["b"] = 2 }, throwOpts)));
        Assert.Contains("key=\"a\"", Encoding.UTF8.GetString(partialStream.ToArray()), StringComparison.Ordinal);

        // Streaming PipeWriter with DictionaryKeyPolicy
        byte[] streamedPolicy = await SerializeViaPipeAsync(model, camelOpts);
        Assert.Equal(oracleXml, Encoding.UTF8.GetString(streamedPolicy));
    }

    [Fact]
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

        Assert.True(ReflectionFastWrite.TryGetStreamingPlan(model, typeof(StreamingDictionaryModel), opts, rootInfo: null, out _));
        byte[] pipeBytes = await SerializeViaPipeAsync(model, opts);
        Assert.Equal(oracleXml, Encoding.UTF8.GetString(pipeBytes));

        using var asyncMs = new MemoryStream();
        await S.SerializeAsync(asyncMs, model, opts);
        Assert.Equal(oracleXml, Encoding.UTF8.GetString(asyncMs.ToArray()));

        Assert.True(ReflectionFastRead.TryDeserializeSpan(pipeBytes, typeof(StreamingDictionaryModel), opts, rootInfo: null, out object? parsedObj));
        var parsed = Assert.IsType<StreamingDictionaryModel>(parsedObj);
        Assert.Equal(200, parsed.StringMap!.Count);
        Assert.Equal(largeStrings["k0050"], parsed.StringMap["k0050"]);
        Assert.Equal(largeBytes["huge"], parsed.BinaryMap!["huge"]);
    }

    [Fact]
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
                Assert.True(ReflectionFastWrite.TrySerializeToBytes(sparse, typeof(RichDictionaryModel), opts, rootInfo: null, out byte[]? fastBytes));
                Assert.Equal(oracle, Encoding.UTF8.GetString(fastBytes!));
            }
            Assert.DoesNotContain("<IntMap", oracle, StringComparison.Ordinal);
            Assert.Contains("<FrozenDecimalMap />", oracle, StringComparison.Ordinal);
            Assert.Contains("key=\"k\"", oracle, StringComparison.Ordinal);
        }

        // RespectNullableAnnotations = true
        var nullableOpts = new XmlSerializerOptions { RespectNullableAnnotations = true };
        var nullViolation = new NullableDictionaryContractModel { RequiredMap = null! };
        Assert.Throws<XmlProcessingException>(() => S.Serialize(nullViolation, nullableOpts));

        byte[] nilRequiredMap = Encoding.UTF8.GetBytes($"<NullableDictionaryContractModel><RequiredMap xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" /></NullableDictionaryContractModel>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(nilRequiredMap, typeof(NullableDictionaryContractModel), nullableOpts, rootInfo: null, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<NullableDictionaryContractModel>(nilRequiredMap, nullableOpts));

        byte[] nilRequiredSet = Encoding.UTF8.GetBytes($"<NullableDictionaryContractModel><RequiredSet xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" /></NullableDictionaryContractModel>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(nilRequiredSet, typeof(NullableDictionaryContractModel), nullableOpts, rootInfo: null, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<NullableDictionaryContractModel>(nilRequiredSet, nullableOpts));

        byte[] nilRequiredRo = Encoding.UTF8.GetBytes($"<NullableDictionaryContractModel><RequiredRoList xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" /></NullableDictionaryContractModel>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(nilRequiredRo, typeof(NullableDictionaryContractModel), nullableOpts, rootInfo: null, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<NullableDictionaryContractModel>(nilRequiredRo, nullableOpts));

        byte[] nilOptional = Encoding.UTF8.GetBytes($"<NullableDictionaryContractModel><OptionalMap xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" /></NullableDictionaryContractModel>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(nilOptional, typeof(NullableDictionaryContractModel), nullableOpts, rootInfo: null, out object? optParsed));
        Assert.Null(Assert.IsType<NullableDictionaryContractModel>(optParsed).OptionalMap);

        // PropertyNameCaseInsensitive = true matches property name case-insensitively while keys stay case-sensitive ordinal
        var ciOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        byte[] ciXml = "<RichDictionaryModel><intmap><Entry key=\"A\"><Value>1</Value></Entry><Entry key=\"a\"><Value>2</Value></Entry></intmap></RichDictionaryModel>"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpan(ciXml, typeof(RichDictionaryModel), ciOpts, rootInfo: null, out object? ciObj));
        var ciModel = Assert.IsType<RichDictionaryModel>(ciObj);
        Assert.Equal(1, ciModel.IntMap!["A"]);
        Assert.Equal(2, ciModel.IntMap["a"]);

        // Polymorphic derived subtype in NestedDictionary must throw on both cold and warmed compiled fast paths
        var baseHolder = new PolymorphicDictHolder { Items = new Dictionary<string, DictBaseItem>(StringComparer.Ordinal) { ["ok"] = new DictBaseItem { Id = 1 } } };
        var derivedHolder = new PolymorphicDictHolder { Items = new Dictionary<string, DictBaseItem>(StringComparer.Ordinal) { ["bad"] = new DictDerivedItem { Id = 2, Extra = "x" } } };
        Assert.Throws<NotSupportedException>(() => S.Serialize(derivedHolder));
        for (int i = 0; i < 4; i++)
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(baseHolder, typeof(PolymorphicDictHolder), new XmlSerializerOptions(), rootInfo: null, out _));
        Assert.Throws<NotSupportedException>(() => S.Serialize(derivedHolder));
    }

    // =========================================================================
    // 4. FrozenSet<T> & ReadOnlyCollection<T> (Models + Roots)
    // =========================================================================

    [Fact]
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
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(model, typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out byte[]? fastBytes));
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(fastBytes!));

            Assert.True(ReflectionFastWrite.TrySerializeToString(model, typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out string? fastStr));
            Assert.Equal(oracleXml, fastStr);

            Assert.True(ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out object? parsedObj));
            VerifyModern(Assert.IsType<ModernCollectionsModel>(parsedObj));
        }

        // Deferred-interpreted AOT read path
        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(Encoding.UTF8.GetBytes(oracleXml), typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out object? deferredObj));
        VerifyModern(Assert.IsType<ModernCollectionsModel>(deferredObj));

        // CoreWriter / CoreReader fast paths
        string coreXml = SerializeViaCoreWriter(model, typeof(ModernCollectionsModel), fastOpts);
        Assert.Equal(oracleXml, coreXml);
        VerifyModern(DeserializeViaCoreReader<ModernCollectionsModel>(coreXml, fastOpts));

        // Streaming PipeWriter
        Assert.True(ReflectionFastWrite.TryGetStreamingPlan(model, typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out _));
        byte[] pipeBytes = await SerializeViaPipeAsync(model, fastOpts);
        Assert.Equal(oracleXml, Encoding.UTF8.GetString(pipeBytes));

        // Empty singletons on model properties (compiled + deferred + CoreReader)
        byte[] emptyPropsXml = "<ModernCollectionsModel><FrozenInts /><RoInts></RoInts><FrozenStrings></FrozenStrings><RoChildren /></ModernCollectionsModel>"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpan(emptyPropsXml, typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out object? emptySpanObj));
        var emptySpan = Assert.IsType<ModernCollectionsModel>(emptySpanObj);
        Assert.Same(FrozenSet<int>.Empty, emptySpan.FrozenInts);
        Assert.Same(ReadOnlyCollection<int>.Empty, emptySpan.RoInts);
        Assert.Same(FrozenSet<string?>.Empty, emptySpan.FrozenStrings);
        Assert.Same(ReadOnlyCollection<DictChildItem?>.Empty, emptySpan.RoChildren);

        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(emptyPropsXml, typeof(ModernCollectionsModel), fastOpts, rootInfo: null, out object? emptyDefObj));
        var emptyDef = Assert.IsType<ModernCollectionsModel>(emptyDefObj);
        Assert.Same(FrozenSet<int>.Empty, emptyDef.FrozenInts);
        Assert.Same(ReadOnlyCollection<int>.Empty, emptyDef.RoInts);

        var emptyCore = DeserializeViaCoreReader<ModernCollectionsModel>(Encoding.UTF8.GetString(emptyPropsXml), fastOpts);
        Assert.Same(FrozenSet<int>.Empty, emptyCore.FrozenInts);
        Assert.Same(ReadOnlyCollection<int>.Empty, emptyCore.RoInts);

        // UseCollectionPropertyNameAsItemName
        var propNameOpts = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true };
        string oraclePropName = S.Serialize(model, GeneralWriteOptions(propNameOpts));
        Assert.True(ReflectionFastWrite.TrySerializeToString(model, typeof(ModernCollectionsModel), propNameOpts, rootInfo: null, out string? fastPropName));
        Assert.Equal(oraclePropName, fastPropName);
        Assert.True(ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(fastPropName!), typeof(ModernCollectionsModel), propNameOpts, rootInfo: null, out object? propNameParsed));
        VerifyModern(Assert.IsType<ModernCollectionsModel>(propNameParsed));

        // Root FrozenSet<T> & ReadOnlyCollection<T> (scalars + nested + empty + nil + DataContract + streaming)
        await VerifyRootModernCollectionAsync(new[] { 1, 2, 3 }.ToFrozenSet(), fastOpts);
        await VerifyRootModernCollectionAsync(new[] { new DictChildItem { Code = "A", Score = 1 } }.ToFrozenSet(), fastOpts);
        await VerifyRootModernCollectionAsync(new ReadOnlyCollection<string?>(["a", null, "b"]), fastOpts);
        await VerifyRootModernCollectionAsync(new ReadOnlyCollection<DictChildItem>([new DictChildItem { Code = "B", Score = 2 }]), fastOpts);

        Assert.True(ReflectionFastRead.TryDeserializeSpan("<FrozenSet />"u8, typeof(FrozenSet<int>), fastOpts, rootInfo: null, out object? emptyRootFs));
        Assert.Same(FrozenSet<int>.Empty, emptyRootFs);
        Assert.True(ReflectionFastRead.TryDeserializeSpan("<ReadOnlyCollection />"u8, typeof(ReadOnlyCollection<int>), fastOpts, rootInfo: null, out object? emptyRootRo));
        Assert.Same(ReadOnlyCollection<int>.Empty, emptyRootRo);

        // DataContract FrozenSet & ReadOnlyCollection
        var dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        var dcEnv = new DcModernCollectionsEnvelope
        {
            Codes = new[] { 10, 20 }.ToFrozenSet(),
            Orders = new ReadOnlyCollection<DcCollectionOrderItem>([new DcCollectionOrderItem { Sku = "S1", Price = 5.5m }]),
        };
        string dcOracle = S.Serialize(dcEnv, GeneralWriteOptions(dcOpts));
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(dcEnv, typeof(DcModernCollectionsEnvelope), dcOpts, rootInfo: null, out byte[]? dcFastBytes));
        Assert.Equal(dcOracle, Encoding.UTF8.GetString(dcFastBytes!));
        Assert.True(ReflectionFastRead.TryDeserializeSpan(dcFastBytes!, typeof(DcModernCollectionsEnvelope), dcOpts, rootInfo: null, out object? dcParsedObj));
        var dcParsed = Assert.IsType<DcModernCollectionsEnvelope>(dcParsedObj);
        Assert.True(dcParsed.Codes!.SetEquals([10, 20]));
        Assert.Equal("S1", Assert.Single(dcParsed.Orders!).Sku);

        // ReadOnlyCollection<T> wrapping custom CountingBackingList<T> enumerates ONCE
        var backing = new CountingBackingList<int>([1, 2, 3]);
        var wrapped = new ModernCollectionsModel { RoInts = new ReadOnlyCollection<int>(backing) };
        using (var ms = new MemoryStream())
            await S.SerializeAsync(ms, wrapped);
        Assert.Equal(1, backing.EnumerationCount);
        Assert.Equal(0, backing.IndexerReads);

        static void VerifyModern(ModernCollectionsModel m)
        {
            Assert.True(m.FrozenInts!.SetEquals([10, 20, 30]));
            Assert.Same(EqualityComparer<string>.Default, m.FrozenStrings!.Comparer);
            Assert.True(m.FrozenStrings.SetEquals(["alpha", null, string.Empty, "Ω<&>"]));
            Assert.True(m.FrozenNullableInts!.SetEquals([1, null, 2]));
            Assert.True(m.FrozenEnums!.SetEquals([DictTestStatus.Active, DictTestStatus.Archived]));
            Assert.Equal("FC1", Assert.Single(m.FrozenChildren!).Code);
            Assert.Equal([7, 8, 9], m.RoInts);
            Assert.Equal(["x", null, "", "y<&>"], m.RoStrings);
            Assert.Equal([null, 42], m.RoNullableInts);
            Assert.Equal([DictTestStatus.None, DictTestStatus.Active], m.RoEnums);
            Assert.Equal(2, m.RoChildren!.Count);
            Assert.Equal("RC1", m.RoChildren[0]!.Code);
            Assert.Null(m.RoChildren[1]);
            Assert.True(m.NamedFrozenTags!.SetEquals(["t1", "t2"]));
            Assert.Equal([100L, 200L], m.NamedRoLongs);
            Assert.True(m.UnwrappedFrozen!.SetEquals(["u1", "u2"]));
            Assert.Equal([55, 66], m.UnwrappedRo);
            Assert.Equal("UR1", Assert.Single(m.UnwrappedRoChildren!).Code);
        }
    }

    private static async Task VerifyRootModernCollectionAsync<T>(T value, XmlSerializerOptions opts)
    {
        string oracleXml = S.Serialize(value, GeneralWriteOptions(opts));
        for (int pass = 0; pass < 3; pass++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(value, typeof(T), opts, rootInfo: null, out byte[]? fastBytes));
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(fastBytes!));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(T), opts, rootInfo: null, out object? parsed));
            Assert.Equal(oracleXml, S.Serialize((T)parsed!, GeneralWriteOptions(opts)));
        }

        string rootName = typeof(T).IsGenericType ? typeof(T).Name.Split('`')[0] : typeof(T).Name;
        Assert.True(ReflectionFastWrite.TryGetStreamingCollectionPlan(value, typeof(T), rootName, string.Empty, opts, rootInfo: null, out _));
        byte[] pipeBytes = await SerializeViaPipeAsync(value, opts);
        Assert.Equal(oracleXml, Encoding.UTF8.GetString(pipeBytes));
    }

    // =========================================================================
    // 5. Security, Purity, Duplicate-Key Rejection & DataContract Clean Decline
    // =========================================================================

    [Fact]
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
            Assert.True(ReflectionFastRead.TryDeserializeSpan(warm, typeof(RichDictionaryModel), opts, rootInfo: null, out _));

        foreach (string dupXml in dupCases)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(dupXml);
            Assert.False(ReflectionFastRead.TryDeserializeSpan(utf8, typeof(RichDictionaryModel), opts, rootInfo: null, out _));
            Assert.False(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(utf8, typeof(RichDictionaryModel), opts, rootInfo: null, out _));
            XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize<RichDictionaryModel>(dupXml, opts));
            Assert.Contains("Duplicate dictionary key", ex.Message, StringComparison.Ordinal);

            // CoreXmlReader fast path throws exact same exception
            using var sr = new StringReader(dupXml);
            using var reader = opts.CreateSerializerReader(sr);
            XmlProcessingException coreEx = Assert.Throws<XmlProcessingException>(() =>
                ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(RichDictionaryModel), opts, rootInfo: null, out _));
            Assert.Contains("Duplicate dictionary key", coreEx.Message, StringComparison.Ordinal);
        }

        // Root duplicate key
        byte[] rootDup = "<FrozenDictionary><Entry key=\"x\"><Value>1</Value></Entry><Entry key=\"x\"><Value>2</Value></Entry></FrozenDictionary>"u8.ToArray();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(rootDup, typeof(FrozenDictionary<string, int>), opts, rootInfo: null, out _));
        Assert.Contains("Duplicate dictionary key", Assert.Throws<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, int>>(rootDup, opts)).Message, StringComparison.Ordinal);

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
            Assert.False(ReflectionFastRead.TryDeserializeSpan(utf8, typeof(RichDictionaryModel), opts, rootInfo: null, out _));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<RichDictionaryModel>(badXml, opts));
        }

        // Non-nullable value-type Memory<byte> rejects xsi:nil="true"
        byte[] nilMem = Encoding.UTF8.GetBytes($"<ModernScalarDictionaryModel><MemMap><Entry key=\"a\"><Value xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /></Entry></MemMap></ModernScalarDictionaryModel>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(nilMem, typeof(ModernScalarDictionaryModel), opts, rootInfo: null, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ModernScalarDictionaryModel>(nilMem, opts));

        // Invalid UTF-8 bytes decline cleanly
        byte[] invalidUtf8 = [0x3C, (byte)'D', (byte)'i', (byte)'c', (byte)'t', (byte)'>', 0xFF, 0xFE];
        Assert.False(ReflectionFastRead.TryDeserializeSpan(invalidUtf8, typeof(Dictionary<string, string?>), opts, rootInfo: null, out _));

        // 3. Disallow unmapped attributes on <Entry> & unmapped sibling elements
        var disallowOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        byte[] extraAttrEntry = "<RichDictionaryModel><IntMap><Entry key=\"a\" extra=\"1\"><Value>1</Value></Entry></IntMap></RichDictionaryModel>"u8.ToArray();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(extraAttrEntry, typeof(RichDictionaryModel), disallowOpts, rootInfo: null, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<RichDictionaryModel>(extraAttrEntry, disallowOpts));

        byte[] unknownChild = "<RichDictionaryModel><IntMap><Other>9</Other><Entry key=\"a\"><Value>1</Value></Entry></IntMap></RichDictionaryModel>"u8.ToArray();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(unknownChild, typeof(RichDictionaryModel), disallowOpts, rootInfo: null, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<RichDictionaryModel>(unknownChild, disallowOpts));
        // Skip mode skips unknown sibling element and reads valid entry!
        Assert.True(ReflectionFastRead.TryDeserializeSpan(unknownChild, typeof(RichDictionaryModel), opts, rootInfo: null, out object? skippedObj));
        Assert.Equal(1, Assert.IsType<RichDictionaryModel>(skippedObj).IntMap!["a"]);

        // 4. MaxDepth and MaxCharactersInDocument
        var shallowOpts = new XmlSerializerOptions { MaxDepth = 2 };
        byte[] rootDictBytes = "<Dictionary><Entry key=\"a\"><Value>1</Value></Entry></Dictionary>"u8.ToArray();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(rootDictBytes, typeof(Dictionary<string, int>), shallowOpts, rootInfo: null, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<Dictionary<string, int>>(rootDictBytes, shallowOpts));
        Assert.Throws<XmlProcessingException>(() => S.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 }, shallowOpts));

        var tightCharsOpts = new XmlSerializerOptions { MaxCharactersInDocument = rootDictBytes.Length - 1 };
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<Dictionary<string, int>>(rootDictBytes, tightCharsOpts));

        // 5. Purity: FrozenSet<CustomHashChild> with custom GetHashCode defers hashing; malformed trailing XML invokes zero GetHashCode calls on fast decline
        CustomHashChild.HashCalls = 0;
        byte[] validCustomHash = "<CustomHashFrozenSetEnvelope><Items><Item><Key>1</Key><Label>a</Label></Item><Item><Key>1</Key><Label>b</Label></Item></Items><Trailing>7</Trailing></CustomHashFrozenSetEnvelope>"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpan(validCustomHash, typeof(CustomHashFrozenSetEnvelope), opts, rootInfo: null, out object? chObj));
        var chEnv = Assert.IsType<CustomHashFrozenSetEnvelope>(chObj);
        Assert.Single(chEnv.Items!);
        Assert.Equal(7, chEnv.Trailing);
        Assert.True(CustomHashChild.HashCalls > 0);

        CustomHashChild.HashCalls = 0;
        byte[] malformedTrailingHash = "<CustomHashFrozenSetEnvelope><Items><Item><Key>1</Key><Label>a</Label></Item></Items><Trailing>not-an-int</Trailing></CustomHashFrozenSetEnvelope>"u8.ToArray();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(malformedTrailingHash, typeof(CustomHashFrozenSetEnvelope), opts, rootInfo: null, out _));
        Assert.Equal(0, CustomHashChild.HashCalls);

        // Purity: Deferred dictionary read does not construct values when trailing XML is malformed
        PurityTrackingDictChild.CtorCalls = 0;
        byte[] malformedTrailingDict = "<PurityTrackingDictEnvelope><Map><Entry key=\"a\"><Value><Name>ok</Name></Value></Entry></Map><Trailing>bad</Trailing></PurityTrackingDictEnvelope>"u8.ToArray();
        Assert.False(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(malformedTrailingDict, typeof(PurityTrackingDictEnvelope), opts, rootInfo: null, out _));
        Assert.Equal(0, PurityTrackingDictChild.CtorCalls);
    }

    [Fact]
    public void DataContractDictionaries_DeclineStandardFastPathCleanly_AndRoundTripWithExactDataContractWireFormat()
    {
        var dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        var dcEnv = new DcDictionaryEnvelope
        {
            Scores = new Dictionary<string, int>(StringComparer.Ordinal) { ["x"] = 10 },
            Labels = new Dictionary<string, string?>(StringComparer.Ordinal) { ["k"] = "v", ["nil"] = null }.ToFrozenDictionary(),
        };

        // DataContractDictionaryConverterFactory owns DataContract dictionaries; standard fast path must decline cleanly!
        Assert.False(ReflectionFastWrite.TrySerializeToBytes(dcEnv, typeof(DcDictionaryEnvelope), dcOpts, rootInfo: null, out _));
        Assert.False(ReflectionFastWrite.TrySerializeToBytes(dcEnv.Scores, typeof(Dictionary<string, int>), dcOpts, rootInfo: null, out _));
        Assert.False(ReflectionFastWrite.TrySerializeToBytes(dcEnv.Labels, typeof(FrozenDictionary<string, string?>), dcOpts, rootInfo: null, out _));

        string dcXml = S.Serialize(dcEnv, dcOpts);
        Assert.Contains("KeyValueOfstringint", dcXml, StringComparison.Ordinal);
        Assert.Contains("KeyValueOfstringstring", dcXml, StringComparison.Ordinal);
        Assert.False(ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(dcXml), typeof(DcDictionaryEnvelope), dcOpts, rootInfo: null, out _));

        DcDictionaryEnvelope? roundTripped = S.Deserialize<DcDictionaryEnvelope>(dcXml, dcOpts);
        Assert.NotNull(roundTripped);
        Assert.Equal(10, roundTripped!.Scores!["x"]);
        Assert.Equal("v", roundTripped.Labels!["k"]);
        Assert.Null(roundTripped.Labels["nil"]);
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

    [Fact]
    public void ReviewRegressions_GenuineFrozenSetGuard_RootListDictPolicyStream_IEquatablePurity_StreamingRootName_AndBudgetPolymorphism()
    {
        var opts = new XmlSerializerOptions();

        // Finding #1: IsGenuineBclFrozenSet guard in all 8 compiled sequence helpers accepts all BCL FrozenSet implementations and rejects non-BCL types
        Assert.True(ReflectionFastCommon.IsGenuineBclFrozenSet(FrozenSet<int>.Empty.GetType()));
        Assert.True(ReflectionFastCommon.IsGenuineBclFrozenSet(new[] { 1 }.ToFrozenSet().GetType()));
        Assert.True(ReflectionFastCommon.IsGenuineBclFrozenSet(new[] { 1, 2, 3, 4, 5 }.ToFrozenSet().GetType()));
        Assert.True(ReflectionFastCommon.IsGenuineBclFrozenSet(new[] { "a", "b", "c" }.ToFrozenSet(StringComparer.Ordinal).GetType()));
        Assert.True(ReflectionFastCommon.IsGenuineBclFrozenSet(new[] { new DictChildItem { Code = "C" } }.ToFrozenSet().GetType()));
        Assert.False(ReflectionFastCommon.IsGenuineBclFrozenSet(typeof(HashSet<int>)));
        Assert.False(ReflectionFastCommon.IsGenuineBclFrozenSet(typeof(List<string>)));
        Assert.False(ReflectionFastCommon.IsGenuineBclFrozenSet(typeof(ModernCollectionsModel)));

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
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(warmModel, typeof(ModernCollectionsModel), opts, rootInfo: null, out byte[]? fastWarm));
            Assert.Equal(oracleWarm, Encoding.UTF8.GetString(fastWarm!));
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
            Assert.False(ReflectionFastWrite.TrySerializeToStream(probeMs, listData, typeof(List<ModelWithSmallDict>), fastPolicyOpts, rootInfo: null));

        using var fastStream = new MemoryStream();
        using var oracleStream = new MemoryStream();
        Assert.Same(sentinel, Assert.Throws<ApplicationException>(() => S.Serialize(fastStream, listData, fastPolicyOpts)));
        Assert.Same(sentinel, Assert.Throws<ApplicationException>(() => S.Serialize(oracleStream, listData, oraclePolicyOpts)));
        string fastPartial = Encoding.UTF8.GetString(fastStream.ToArray());
        string oraclePartial = Encoding.UTF8.GetString(oracleStream.ToArray());
        Assert.Contains("key=\"p_ok\"", fastPartial, StringComparison.Ordinal);
        Assert.Equal(oraclePartial, fastPartial);

        // Finding #3: IEquatable<T>-only type in FrozenSet<T> must force deferred materialization for read purity
        Assert.False(ReflectionFastCommon.HasDefaultObjectEquality(typeof(EquatableOnlyChild)));
        EquatableOnlyChild.EqualsCalls = 0;
        byte[] validEq = "<EquatableOnlyFrozenSetEnvelope><Items><Item><Key>1</Key><Label>a</Label></Item><Item><Key>2</Key><Label>b</Label></Item></Items><Trailing>5</Trailing></EquatableOnlyFrozenSetEnvelope>"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpan(validEq, typeof(EquatableOnlyFrozenSetEnvelope), opts, rootInfo: null, out object? eqObj));
        var eqEnv = Assert.IsType<EquatableOnlyFrozenSetEnvelope>(eqObj);
        Assert.Equal(2, eqEnv.Items!.Count);
        Assert.Equal(5, eqEnv.Trailing);

        EquatableOnlyChild.EqualsCalls = 0;
        byte[] badEq = "<EquatableOnlyFrozenSetEnvelope><Items><Item><Key>1</Key><Label>a</Label></Item><Item><Key>1</Key><Label>b</Label></Item></Items><Trailing>not-an-int</Trailing></EquatableOnlyFrozenSetEnvelope>"u8.ToArray();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(badEq, typeof(EquatableOnlyFrozenSetEnvelope), opts, rootInfo: null, out _));
        Assert.Equal(0, EquatableOnlyChild.EqualsCalls);

        // Finding #4: TryGetStreamingCollectionPlan must reject rootName/rootNs mismatches for root dictionaries
        var rootDict = new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 1 };
        Assert.True(ReflectionFastWrite.TryGetStreamingCollectionPlan(rootDict, typeof(Dictionary<string, int>), "Dictionary", string.Empty, opts, rootInfo: null, out _));
        Assert.False(ReflectionFastWrite.TryGetStreamingCollectionPlan(rootDict, typeof(Dictionary<string, int>), "CustomRoot", string.Empty, opts, rootInfo: null, out _));
        Assert.False(ReflectionFastWrite.TryGetStreamingCollectionPlan(rootDict, typeof(Dictionary<string, int>), "Dictionary", "urn:mismatch", opts, rootInfo: null, out _));

        // Finding #5: EstimateWithinBudget must reject polymorphic derived values in NestedDictionary without evaluating child plan getters
        var validPolyHolder = new BudgetPolymorphicDictHolder
        {
            Items = new Dictionary<string, BudgetBaseItem>(StringComparer.Ordinal) { ["b"] = new BudgetBaseItem { Label = "ok" } },
        };
        Assert.True(ReflectionFastWrite.IsBoundedFastWriteCandidate(validPolyHolder, typeof(BudgetPolymorphicDictHolder), opts, 4096));

        var polyHolder = new BudgetPolymorphicDictHolder
        {
            Items = new Dictionary<string, BudgetBaseItem>(StringComparer.Ordinal) { ["d"] = new BudgetDerivedThrowingItem() },
        };
        Assert.False(ReflectionFastWrite.IsBoundedFastWriteCandidate(polyHolder, typeof(BudgetPolymorphicDictHolder), opts, 4096));
        Assert.Throws<NotSupportedException>(() => S.Serialize(polyHolder, opts));
    }
}
