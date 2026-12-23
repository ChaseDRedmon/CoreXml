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

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(FastCollectionsMemberDto))]
[XmlSerializable(typeof(List<FastCollectionChildItem>))]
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

        Assert.Throws<InvalidOperationException>(() => XmlSerializer.SerializeToUtf8Bytes(uninitializedDto));

        var whenWritingDefaultOpts = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
        };
        Assert.Throws<NotSupportedException>(() => XmlSerializer.SerializeToUtf8Bytes(new FastCollectionsMemberDto(), whenWritingDefaultOpts));

        byte[] nilImmutableXml = "<FastCollectionsMemberDto><ImmutableScores xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></FastCollectionsMemberDto>"u8.ToArray();
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FastCollectionsMemberDto>(nilImmutableXml));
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
