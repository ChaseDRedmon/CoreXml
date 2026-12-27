using System.Buffers;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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
    [Test]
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
            ReflectionFastWrite.TrySerializeToBytes(dto, typeof(FastCollectionsMemberDto), fastOptions, rootInfo: null, out byte[]? fastBytes).ShouldBeTrue();
            byte[] oracleBytes = XmlSerializer.SerializeToUtf8Bytes(dto, oracleOptions);
            Encoding.UTF8.GetString(fastBytes!).ShouldBe(Encoding.UTF8.GetString(oracleBytes));

            ReflectionFastRead.TryDeserializeSpan(fastBytes!, typeof(FastCollectionsMemberDto), fastOptions, rootInfo: null, out object? fastObj).ShouldBeTrue();
            var parsed = fastObj.ShouldBeOfType<FastCollectionsMemberDto>();
            parsed.ReadOnlyNumbers.ShouldBe([10, 20, 30]);
            parsed.MutableLabels.ShouldBe(["alpha", null, string.Empty, "Ω & <beta>"]);
            parsed.GuidBag.ShouldBe([g1, g2]);
            parsed.ItemsSeq!.Count().ShouldBe(2);
            (parsed.ReadOnlyItems!).ShouldHaveSingleItem();
            parsed.ObjectModelLongs.ShouldBe([100L, 200L, 300L]);
            parsed.UniqueIds!.SetEquals([5, 10, 15]).ShouldBeTrue();
            parsed.InterfaceSet!.SetEquals(["s1", "s2"]).ShouldBeTrue();
            parsed.ReadOnlySet!.Count.ShouldBe(2);
            parsed.ImmutableScores.AsSpan().ToArray().ShouldBe([1, 2, 3, 4]);
            parsed.ImmutableChildren.ShouldHaveSingleItem();
            parsed.ImmutableChildren[0].Code.ShouldBe("IMM1");
            parsed.UnwrappedImmutableTags.AsSpan().ToArray().ShouldBe(["t1", "t2"]);
            parsed.UnwrappedSet!.SetEquals([77, 88]).ShouldBeTrue();
            (parsed.UnwrappedReadOnlyChildren!).ShouldHaveSingleItem();
            parsed.UnwrappedReadOnlyChildren![0].Code.ShouldBe("UW1");
        }

        // Also verify Metadata-mode source-gen context and CoreXmlWriter / CoreXmlReader routes.
        byte[] metaBytes = XmlSerializer.SerializeToUtf8Bytes(dto, FastPathCollectionsMetadataContext.Default);
        var metaParsed = XmlSerializer.Deserialize<FastCollectionsMemberDto>(metaBytes.AsSpan(), FastPathCollectionsMetadataContext.Default);
        metaParsed.ShouldNotBeNull();
        metaParsed!.ImmutableScores.AsSpan().ToArray().ShouldBe([1, 2, 3, 4]);
    }

    [Test]
    public void MemberCollections_ImmutableArrayEdgeCases_DefaultInstanceNilAndWhenWritingDefault_PreserveGeneralContracts()
    {
        var uninitializedDto = new FastCollectionsMemberDto
        {
            ImmutableScores = default, // IsDefault == true
        };

        // Cold (interpreted) and warmed (compiled DynamicMethod + root compact writers) must throw InvalidOperationException, not NullReferenceException.
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.SerializeToUtf8Bytes(uninitializedDto));
        for (int i = 0; i < 4; i++)
            _ = XmlSerializer.SerializeToUtf8Bytes(new FastCollectionsMemberDto { ImmutableScores = [1, 2] });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.SerializeToUtf8Bytes(uninitializedDto));

        ImmutableArray<int> defaultIntRoot = default;
        ImmutableArray<string?> defaultStrRoot = default;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.SerializeToUtf8Bytes(defaultIntRoot));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.SerializeToUtf8Bytes(defaultStrRoot));

        var whenWritingDefaultOpts = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
        };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.SerializeToUtf8Bytes(new FastCollectionsMemberDto(), whenWritingDefaultOpts));

        byte[] nilImmutableXml = "<FastCollectionsMemberDto><ImmutableScores xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></FastCollectionsMemberDto>"u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<FastCollectionsMemberDto>(nilImmutableXml));
    }

    [Test]
    public async Task RootCaches_IsolateDataContractResolverOptions_CustomResolvers_AndInvalidXmlSpace()
    {
        // Invalid xml:space on root scalar must decline FastXmlReader and surface XmlProcessingException.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<string>("<String xml:space='invalid'>a</String>"u8));
        XmlSerializer.Deserialize<string>("<String xml:space='preserve'>a</String>"u8).ShouldBe("a");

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
        roundTripped.ShouldNotBeNull();
        var derived = (roundTripped!).ShouldHaveSingleItem().ShouldBeOfType<DcDerivedKnownItem>();
        derived.Extra.ShouldBe("ok");

        // Caching a scalar root under default options must not bypass a later custom converter,
        // and rejecting under XmlEdition.Fourth must not poison later XmlEdition.Fifth calls.
        _ = XmlSerializer.Serialize(FastRootCacheEnum.Alpha);
        var modifiedOpts = new XmlSerializerOptions
        {
            Converters = { new UpperPrefixEnumConverter() },
        };
        string customXml = XmlSerializer.Serialize(FastRootCacheEnum.Alpha, modifiedOpts);
        customXml.ShouldContain("CUSTOM:Alpha",Shouldly.Case.Sensitive);
        XmlSerializer.Deserialize<FastRootCacheEnum>(customXml, modifiedOpts).ShouldBe(FastRootCacheEnum.Alpha);

        var fourthOpts = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        var fifthItems = new List<FifthEditionPropChild> { new() { X = 7 } };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(fifthItems, fourthOpts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<List<FifthEditionPropChild>>("<List><Item><Fifth\u037FProp>7</Fifth\u037FProp></Item></List>"u8, fourthOpts));
        List<FifthEditionPropChild>? fifthRoundTripped = XmlSerializer.Deserialize<List<FifthEditionPropChild>>(XmlSerializer.Serialize(fifthItems));
        fifthRoundTripped.ShouldNotBeNull();
        (fifthRoundTripped!).ShouldHaveSingleItem().X.ShouldBe(7);

        // Collection<T> wrapping a caller-supplied IList<T> must enumerate once rather than double-enumerating for budget estimation.
        var backing = new CountingBackingList<long>([10L, 20L, 30L]);
        var wrappedCol = new Collection<long>(backing);
        using var asyncStream = new MemoryStream();
        await XmlSerializer.SerializeAsync(asyncStream, new FastCollectionsMemberDto { ObjectModelLongs = wrappedCol });
        backing.EnumerationCount.ShouldBe(1);
        backing.IndexerReads.ShouldBe(0);
    }

    [Test]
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

    [Test]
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
        Encoding.UTF8.GetString(fastBytes).ShouldBe(Encoding.UTF8.GetString(oracleBytes));

        string fastString = XmlSerializer.Serialize(value, fastOpts);
        fastString.ShouldBe(oracleString);

        var abw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(abw, value, fastOpts);
        abw.WrittenSpan.ToArray().ShouldBe(oracleBytes);

        using var ms = new MemoryStream();
        XmlSerializer.Serialize(ms, value, fastOpts);
        ms.ToArray().ShouldBe(oracleBytes);

        T? fromBytes = XmlSerializer.Deserialize<T>(fastBytes.AsSpan(), fastOpts);
        T? fromString = XmlSerializer.Deserialize<T>(fastString, fastOpts);
        T? fromChars = XmlSerializer.Deserialize<T>(fastString.AsSpan(), fastOpts);
        ms.Position = 0;
        T? fromStream = XmlSerializer.Deserialize<T>(ms, fastOpts);

        fromBytes.ShouldBe(value);
        fromString.ShouldBe(value);
        fromChars.ShouldBe(value);
        fromStream.ShouldBe(value);
    }

    private static void CheckRootCollectionRoundTrip<T>(T value, XmlSerializerOptions? options = null)
    {
        XmlSerializerOptions fastOpts = options ?? new XmlSerializerOptions();
        XmlSerializerOptions oracleOpts = CloneWithGeneralOracle(fastOpts);

        byte[] oracleBytes = XmlSerializer.SerializeToUtf8Bytes(value, oracleOpts);
        string oracleString = XmlSerializer.Serialize(value, oracleOpts);

        byte[] fastBytes = XmlSerializer.SerializeToUtf8Bytes(value, fastOpts);
        Encoding.UTF8.GetString(fastBytes).ShouldBe(Encoding.UTF8.GetString(oracleBytes));

        string fastString = XmlSerializer.Serialize(value, fastOpts);
        fastString.ShouldBe(oracleString);

        if (!fastOpts.WriteIndented)
        {
            var abw = new ArrayBufferWriter<byte>();
            XmlSerializer.Serialize(abw, value, fastOpts);
            abw.WrittenSpan.ToArray().ShouldBe(oracleBytes);
        }

        using var ms = new MemoryStream();
        XmlSerializer.Serialize(ms, value, fastOpts);
        ms.ToArray().ShouldBe(oracleBytes);

        T? fromBytes = XmlSerializer.Deserialize<T>(fastBytes.AsSpan(), fastOpts);
        T? fromString = XmlSerializer.Deserialize<T>(fastString, fastOpts);
        T? fromChars = XmlSerializer.Deserialize<T>(fastString.AsSpan(), fastOpts);
        ms.Position = 0;
        T? fromStream = XmlSerializer.Deserialize<T>(ms, fastOpts);

        // Verify re-serializing each deserialized result produces identical canonical XML!
        XmlSerializer.Serialize(fromBytes, oracleOpts).ShouldBe(oracleString);
        XmlSerializer.Serialize(fromString, oracleOpts).ShouldBe(oracleString);
        XmlSerializer.Serialize(fromChars, oracleOpts).ShouldBe(oracleString);
        XmlSerializer.Serialize(fromStream, oracleOpts).ShouldBe(oracleString);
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
