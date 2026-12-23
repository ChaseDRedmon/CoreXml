using System.Buffers;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;

namespace CoreXml.Tests;

public sealed class FastCollectionChildItem
{
    [XmlAttribute("code")]
    public string? Code { get; set; }

    public int Quantity { get; set; }
}

public sealed class FastCollectionsMemberDto
{
    public IReadOnlyList<int>? ReadOnlyNumbers { get; set; }
    public IList<string?>? MutableLabels { get; set; }
    public ICollection<Guid>? GuidBag { get; set; }
    public IEnumerable<FastCollectionChildItem>? ItemsSeq { get; set; }
    public IReadOnlyCollection<FastCollectionChildItem>? ReadOnlyItems { get; set; }
    public Collection<long>? ObjectModelLongs { get; set; }
    public HashSet<int>? UniqueIds { get; set; }
    public ISet<string>? InterfaceSet { get; set; }
    public IReadOnlySet<int>? ReadOnlySet { get; set; }
    public ImmutableArray<int> ImmutableScores { get; set; } = [];
    public ImmutableArray<FastCollectionChildItem> ImmutableChildren { get; set; } = [];

    [XmlElement("FlatTag")]
    public ImmutableArray<string> UnwrappedImmutableTags { get; set; } = [];

    [XmlElement("FlatSetVal")]
    public HashSet<int>? UnwrappedSet { get; set; }

    [XmlElement("FlatRoChild")]
    public IReadOnlyList<FastCollectionChildItem>? UnwrappedReadOnlyChildren { get; set; }
}

[DataContract(Name = "DcOrderItem", Namespace = "urn:corexml:dc:1227")]
public sealed class DcCollectionOrderItem
{
    [DataMember(Order = 1)]
    public string? Sku { get; set; }

    [DataMember(Order = 2)]
    public decimal Price { get; set; }
}

[DataContract(Name = "DcBaseKnownItem", Namespace = "urn:corexml:dc:known:1227")]
public class DcBaseKnownItem
{
    [DataMember(Order = 1)]
    public int Id { get; set; }
}

[DataContract(Name = "DcDerivedKnownItem", Namespace = "urn:corexml:dc:known:1227")]
public sealed class DcDerivedKnownItem : DcBaseKnownItem
{
    [DataMember(Order = 2)]
    public string? Extra { get; set; }
}

public enum FastRootCacheEnum
{
    Alpha = 0,
    Beta = 1,
}

internal sealed class UpperPrefixEnumConverter : XmlConverter<FastRootCacheEnum>
{
    public override FastRootCacheEnum Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string text = reader.ReadElementContentAsString();
        return Enum.Parse<FastRootCacheEnum>(text.AsSpan("CUSTOM:".Length));
    }

    public override void Write(CoreXmlWriter writer, FastRootCacheEnum value, XmlSerializerOptions options) =>
        writer.WriteString("CUSTOM:" + value);
}

internal sealed class CountingBackingList<T> : IList<T>
{
    private readonly List<T> _inner;
    public int EnumerationCount { get; private set; }
    public int IndexerReads { get; private set; }

    public CountingBackingList(IEnumerable<T> items) => _inner = new List<T>(items);

    public T this[int index]
    {
        get { IndexerReads++; return _inner[index]; }
        set => _inner[index] = value;
    }

    public int Count => _inner.Count;
    public bool IsReadOnly => false;
    public void Add(T item) => _inner.Add(item);
    public void Clear() => _inner.Clear();
    public bool Contains(T item) => _inner.Contains(item);
    public void CopyTo(T[] array, int arrayIndex) => _inner.CopyTo(array, arrayIndex);
    public IEnumerator<T> GetEnumerator() { EnumerationCount++; return _inner.GetEnumerator(); }
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    public int IndexOf(T item) => _inner.IndexOf(item);
    public void Insert(int index, T item) => _inner.Insert(index, item);
    public bool Remove(T item) => _inner.Remove(item);
    public void RemoveAt(int index) => _inner.RemoveAt(index);
}

public sealed class FifthEditionPropChild
{
    [XmlElement("Fifth\u037FProp")]
    public int X { get; set; }
}

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(FastCollectionsMemberDto))]
[XmlSerializable(typeof(FastCollectionChildItem))]
public partial class FastPathCollectionsMetadataContext : XmlSerializerContext;

public sealed class FastPathCollectionsAndRootsTests
{
    [Fact]
    public void MemberCollections_AllInterfacesAndBclCollections_UseCompiledFastWriteAndFastRead_AndMatchGeneralOracle()
    {
        var g1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var g2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var dto = new FastCollectionsMemberDto
        {
            ReadOnlyNumbers = [10, 20, 30], // Backed by int[] at runtime under IReadOnlyList<int>
            MutableLabels = new List<string?> { "alpha", null, string.Empty, "Ω & <beta>" },
            GuidBag = new Collection<Guid>([g1, g2]),
            ItemsSeq = new[]
            {
                new FastCollectionChildItem { Code = "A1", Quantity = 3 },
                new FastCollectionChildItem { Code = "B2", Quantity = 7 },
            },
            ReadOnlyItems = new List<FastCollectionChildItem>
            {
                new() { Code = "C3", Quantity = 11 },
            },
            ObjectModelLongs = new Collection<long>([100L, 200L, 300L]),
            UniqueIds = [5, 10, 15],
            InterfaceSet = new HashSet<string>(["s1", "s2"], StringComparer.Ordinal),
            ReadOnlySet = new HashSet<int>([42, 99]),
            ImmutableScores = [1, 2, 3, 4],
            ImmutableChildren =
            [
                new FastCollectionChildItem { Code = "IMM1", Quantity = 8 },
            ],
            UnwrappedImmutableTags = ["t1", "t2"],
            UnwrappedSet = [77, 88],
            UnwrappedReadOnlyChildren =
            [
                new FastCollectionChildItem { Code = "UW1", Quantity = 99 },
            ],
        };

        var fastOptions = new XmlSerializerOptions { TypeInfoResolver = new ReflectionXmlTypeInfoResolver() };
        var oracleOptions = new XmlSerializerOptions
        {
            TypeInfoResolver = new ReflectionXmlTypeInfoResolver(),
            IgnoreReferenceCycles = true,
        };

        // Warm twice to trigger DynamicMethod compilation on both ReflectionFastWrite and ReflectionFastRead.
        for (int pass = 0; pass < 3; pass++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(dto, typeof(FastCollectionsMemberDto), fastOptions, rootInfo: null, out byte[]? fastBytes));
            byte[] oracleBytes = XmlSerializer.SerializeToUtf8Bytes(dto, oracleOptions);
            Assert.Equal(Encoding.UTF8.GetString(oracleBytes), Encoding.UTF8.GetString(fastBytes!));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(FastCollectionsMemberDto), fastOptions, rootInfo: null, out object? fastObj));
            var parsed = Assert.IsType<FastCollectionsMemberDto>(fastObj);
            Assert.Equal([10, 20, 30], parsed.ReadOnlyNumbers);
            Assert.Equal(["alpha", null, string.Empty, "Ω & <beta>"], parsed.MutableLabels);
            Assert.Equal([g1, g2], parsed.GuidBag);
            Assert.Equal(2, parsed.ItemsSeq!.Count());
            Assert.Single(parsed.ReadOnlyItems!);
            Assert.Equal([100L, 200L, 300L], parsed.ObjectModelLongs);
            Assert.True(parsed.UniqueIds!.SetEquals([5, 10, 15]));
            Assert.True(parsed.InterfaceSet!.SetEquals(["s1", "s2"]));
            Assert.Equal(2, parsed.ReadOnlySet!.Count);
            Assert.Equal([1, 2, 3, 4], parsed.ImmutableScores.AsSpan().ToArray());
            Assert.Single(parsed.ImmutableChildren);
            Assert.Equal("IMM1", parsed.ImmutableChildren[0].Code);
            Assert.Equal(["t1", "t2"], parsed.UnwrappedImmutableTags.AsSpan().ToArray());
            Assert.True(parsed.UnwrappedSet!.SetEquals([77, 88]));
            Assert.Single(parsed.UnwrappedReadOnlyChildren!);
            Assert.Equal("UW1", parsed.UnwrappedReadOnlyChildren![0].Code);
        }

        // Also verify Metadata-mode source-gen context and CoreXmlWriter / CoreXmlReader routes.
        byte[] metaBytes = XmlSerializer.SerializeToUtf8Bytes(dto, FastPathCollectionsMetadataContext.Default);
        var metaParsed = XmlSerializer.Deserialize<FastCollectionsMemberDto>(metaBytes.AsSpan(), FastPathCollectionsMetadataContext.Default);
        Assert.NotNull(metaParsed);
        Assert.Equal([1, 2, 3, 4], metaParsed!.ImmutableScores.AsSpan().ToArray());
    }

    [Fact]
    public void MemberCollections_ImmutableArrayEdgeCases_DefaultInstanceNilAndWhenWritingDefault_PreserveGeneralContracts()
    {
        var uninitializedDto = new FastCollectionsMemberDto
        {
            ImmutableScores = default, // IsDefault == true
        };

        // Cold (interpreted) and warmed (compiled DynamicMethod + root compact writers) must throw InvalidOperationException, not NullReferenceException.
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.SerializeToUtf8Bytes(uninitializedDto));
        for (int i = 0; i < 4; i++)
            _ = XmlSerializer.SerializeToUtf8Bytes(new FastCollectionsMemberDto { ImmutableScores = [1, 2] });
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.SerializeToUtf8Bytes(uninitializedDto));

        ImmutableArray<int> defaultIntRoot = default;
        ImmutableArray<string?> defaultStrRoot = default;
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.SerializeToUtf8Bytes(defaultIntRoot));
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.SerializeToUtf8Bytes(defaultStrRoot));

        var whenWritingDefaultOpts = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
        };
        Assert.Throws<NotSupportedException>(() => XmlSerializer.SerializeToUtf8Bytes(new FastCollectionsMemberDto(), whenWritingDefaultOpts));

        byte[] nilImmutableXml = "<FastCollectionsMemberDto><ImmutableScores xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></FastCollectionsMemberDto>"u8.ToArray();
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FastCollectionsMemberDto>(nilImmutableXml));
    }

    [Fact]
    public async Task RootCaches_IsolateDataContractResolverOptions_CustomResolvers_AndInvalidXmlSpace()
    {
        // Invalid xml:space on root scalar must decline FastXmlReader and surface XmlProcessingException.
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<string>("<String xml:space='invalid'>a</String>"u8));
        Assert.Equal("a", XmlSerializer.Deserialize<string>("<String xml:space='preserve'>a</String>"u8));

        // Two DataContractXmlTypeInfoResolver instances with distinct KnownTypes must not share root collection cache entries.
        var dcNoKnown = DataContractXmlTypeInfoResolver.CreateOptions();
        var dcWithKnown = DataContractXmlTypeInfoResolver.CreateOptions(new XmlDataContractOptions
        {
            KnownTypes = { typeof(DcDerivedKnownItem) },
        });
        _ = XmlSerializer.SerializeToUtf8Bytes(new List<DcBaseKnownItem> { new() { Id = 1 } }, dcNoKnown);
        byte[] polyBytes = XmlSerializer.SerializeToUtf8Bytes(
            new List<DcBaseKnownItem> { new DcDerivedKnownItem { Id = 2, Extra = "ok" } },
            dcWithKnown);
        List<DcBaseKnownItem>? roundTripped = XmlSerializer.Deserialize<List<DcBaseKnownItem>>(polyBytes.AsSpan(), dcWithKnown);
        Assert.NotNull(roundTripped);
        var derived = Assert.IsType<DcDerivedKnownItem>(Assert.Single(roundTripped!));
        Assert.Equal("ok", derived.Extra);

        // Caching a scalar root under default options must not bypass a later custom converter,
        // and rejecting under XmlEdition.Fourth must not poison later XmlEdition.Fifth calls.
        _ = XmlSerializer.Serialize(FastRootCacheEnum.Alpha);
        var modifiedOpts = new XmlSerializerOptions
        {
            Converters = { new UpperPrefixEnumConverter() },
        };
        string customXml = XmlSerializer.Serialize(FastRootCacheEnum.Alpha, modifiedOpts);
        Assert.Contains("CUSTOM:Alpha", customXml, StringComparison.Ordinal);
        Assert.Equal(FastRootCacheEnum.Alpha, XmlSerializer.Deserialize<FastRootCacheEnum>(customXml, modifiedOpts));

        var fourthOpts = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        var fifthItems = new List<FifthEditionPropChild> { new() { X = 7 } };
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(fifthItems, fourthOpts));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<List<FifthEditionPropChild>>("<List><Item><Fifth\u037FProp>7</Fifth\u037FProp></Item></List>"u8, fourthOpts));
        List<FifthEditionPropChild>? fifthRoundTripped = XmlSerializer.Deserialize<List<FifthEditionPropChild>>(XmlSerializer.Serialize(fifthItems));
        Assert.NotNull(fifthRoundTripped);
        Assert.Equal(7, Assert.Single(fifthRoundTripped!).X);

        // Collection<T> wrapping a caller-supplied IList<T> must enumerate once rather than double-enumerating for budget estimation.
        var backing = new CountingBackingList<long>([10L, 20L, 30L]);
        var wrappedCol = new Collection<long>(backing);
        using var asyncStream = new MemoryStream();
        await XmlSerializer.SerializeAsync(asyncStream, new FastCollectionsMemberDto { ObjectModelLongs = wrappedCol });
        Assert.Equal(1, backing.EnumerationCount);
        Assert.Equal(0, backing.IndexerReads);
    }

    [Fact]
    public void RootScalars_AcrossBytesBufferWriterStringSpanAndStream_MatchGeneralOracleByteForByte()
    {
        CheckRootRoundTrip(42);
        CheckRootRoundTrip(0, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        CheckRootRoundTrip<int?>(null, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull });
        CheckRootRoundTrip<int?>(99);
        CheckRootRoundTrip("Ω & <Co>");
        CheckRootRoundTrip(string.Empty);
        CheckRootRoundTrip<string?>(null);
        CheckRootRoundTrip(new byte[] { 1, 2, 3, 4 });
        CheckRootRoundTrip(Array.Empty<byte>());
        CheckRootRoundTrip('K');
        CheckRootRoundTrip(Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"));
        CheckRootRoundTrip(new DateOnly(2026, 12, 23));
        CheckRootRoundTrip(new TimeOnly(9, 15, 30, 500));

        // DataContract root scalar naming (<int xmlns="http://schemas.microsoft.com/2003/10/Serialization/">42</int>)
        var dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        CheckRootRoundTrip(42, dcOpts);
        CheckRootRoundTrip("dc-root-string", dcOpts);
    }

    [Fact]
    public void RootCollections_ArraysListsInterfacesSetsCollectionsImmutableAndDataContract_MatchGeneralOracleByteForByte()
    {
        var items = new List<FastCollectionChildItem>
        {
            new() { Code = "R1", Quantity = 10 },
            new() { Code = "R2", Quantity = 20 },
        };

        CheckRootCollectionRoundTrip(items);
        CheckRootCollectionRoundTrip(items.ToArray());
        CheckRootCollectionRoundTrip<IReadOnlyList<FastCollectionChildItem>>(items);
        CheckRootCollectionRoundTrip(new Collection<int>([7, 8, 9]));
        CheckRootCollectionRoundTrip(new HashSet<string>(["x", "y"], StringComparer.Ordinal));
        CheckRootCollectionRoundTrip(ImmutableArray.Create(100, 200, 300));
        CheckRootCollectionRoundTrip(new List<string?> { "a", null, string.Empty, "b" });
        CheckRootCollectionRoundTrip<List<int>?>(null);
        CheckRootCollectionRoundTrip(new List<int>());
        CheckRootCollectionRoundTrip(items, new XmlSerializerOptions { WriteIndented = true });

        // DataContract ArrayOfDcOrderItem root naming + DcOrderItem item naming
        var dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        var dcOrders = new List<DcCollectionOrderItem>
        {
            new() { Sku = "SKU-1", Price = 19.95m },
            new() { Sku = "SKU-2", Price = 42.50m },
        };
        CheckRootCollectionRoundTrip(dcOrders, dcOpts);
    }

    private static void CheckRootRoundTrip<T>(T value, XmlSerializerOptions? options = null)
    {
        XmlSerializerOptions fastOpts = options ?? new XmlSerializerOptions();
        XmlSerializerOptions oracleOpts = CloneWithGeneralOracle(fastOpts);

        byte[] oracleBytes = XmlSerializer.SerializeToUtf8Bytes(value, oracleOpts);
        string oracleString = XmlSerializer.Serialize(value, oracleOpts);

        byte[] fastBytes = XmlSerializer.SerializeToUtf8Bytes(value, fastOpts);
        Assert.Equal(Encoding.UTF8.GetString(oracleBytes), Encoding.UTF8.GetString(fastBytes));

        string fastString = XmlSerializer.Serialize(value, fastOpts);
        Assert.Equal(oracleString, fastString);

        var abw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(abw, value, fastOpts);
        Assert.Equal(oracleBytes, abw.WrittenSpan.ToArray());

        using var ms = new MemoryStream();
        XmlSerializer.Serialize(ms, value, fastOpts);
        Assert.Equal(oracleBytes, ms.ToArray());

        T? fromBytes = XmlSerializer.Deserialize<T>(fastBytes.AsSpan(), fastOpts);
        T? fromString = XmlSerializer.Deserialize<T>(fastString, fastOpts);
        T? fromChars = XmlSerializer.Deserialize<T>(fastString.AsSpan(), fastOpts);
        ms.Position = 0;
        T? fromStream = XmlSerializer.Deserialize<T>(ms, fastOpts);

        Assert.Equal(value, fromBytes);
        Assert.Equal(value, fromString);
        Assert.Equal(value, fromChars);
        Assert.Equal(value, fromStream);
    }

    private static void CheckRootCollectionRoundTrip<T>(T value, XmlSerializerOptions? options = null)
    {
        XmlSerializerOptions fastOpts = options ?? new XmlSerializerOptions();
        XmlSerializerOptions oracleOpts = CloneWithGeneralOracle(fastOpts);

        byte[] oracleBytes = XmlSerializer.SerializeToUtf8Bytes(value, oracleOpts);
        string oracleString = XmlSerializer.Serialize(value, oracleOpts);

        byte[] fastBytes = XmlSerializer.SerializeToUtf8Bytes(value, fastOpts);
        Assert.Equal(Encoding.UTF8.GetString(oracleBytes), Encoding.UTF8.GetString(fastBytes));

        string fastString = XmlSerializer.Serialize(value, fastOpts);
        Assert.Equal(oracleString, fastString);

        if (!fastOpts.WriteIndented)
        {
            var abw = new ArrayBufferWriter<byte>();
            XmlSerializer.Serialize(abw, value, fastOpts);
            Assert.Equal(oracleBytes, abw.WrittenSpan.ToArray());
        }

        using var ms = new MemoryStream();
        XmlSerializer.Serialize(ms, value, fastOpts);
        Assert.Equal(oracleBytes, ms.ToArray());

        T? fromBytes = XmlSerializer.Deserialize<T>(fastBytes.AsSpan(), fastOpts);
        T? fromString = XmlSerializer.Deserialize<T>(fastString, fastOpts);
        T? fromChars = XmlSerializer.Deserialize<T>(fastString.AsSpan(), fastOpts);
        ms.Position = 0;
        T? fromStream = XmlSerializer.Deserialize<T>(ms, fastOpts);

        // Verify re-serializing each deserialized result produces identical canonical XML!
        Assert.Equal(oracleString, XmlSerializer.Serialize(fromBytes, oracleOpts));
        Assert.Equal(oracleString, XmlSerializer.Serialize(fromString, oracleOpts));
        Assert.Equal(oracleString, XmlSerializer.Serialize(fromChars, oracleOpts));
        Assert.Equal(oracleString, XmlSerializer.Serialize(fromStream, oracleOpts));
    }

    private static XmlSerializerOptions CloneWithGeneralOracle(XmlSerializerOptions src)
    {
        var clone = new XmlSerializerOptions(src)
        {
            RespectNullableAnnotations = true,
        };
        return clone;
    }
}
