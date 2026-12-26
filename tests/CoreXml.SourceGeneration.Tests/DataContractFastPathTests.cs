using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;

namespace CoreXml.Tests;

public sealed class DataContractFastPathTests
{
    [DataContract(Name = "DcFastItem", Namespace = "urn:dc:fast")]
    public sealed class DcFastItem
    {
        [DataMember(Order = 0)]
        public int Id { get; set; }

        [DataMember(Order = 1)]
        public string? Name { get; set; }

        [DataMember(Order = 2)]
        public decimal Price { get; set; }
    }

    [DataContract(Name = "DcFastOrder", Namespace = "urn:dc:fast")]
    public sealed class DcFastOrder
    {
        [DataMember(Order = 0, IsRequired = true)]
        public string? Customer { get; set; }

        [DataMember(Order = 1)]
        public string? Notes { get; set; }

        [DataMember(Order = 2)]
        public DcFastItem? Primary { get; set; }

        [DataMember(Order = 3)]
        public List<DcFastItem>? Items { get; set; }

        [DataMember(Order = 4)]
        public int[]? Scores { get; set; }
    }

    [DataContract(Name = "DcDtoWithOffset", Namespace = "urn:dc:fast")]
    public sealed class DcDtoWithOffset
    {
        [DataMember(Order = 0)]
        public string? Label { get; set; }

        [DataMember(Order = 1)]
        public DateTimeOffset Timestamp { get; set; }
    }

    [DataContract(Name = "DcDtoWithOffsetList", Namespace = "urn:dc:fast")]
    public sealed class DcDtoWithOffsetList
    {
        [DataMember(Order = 0)]
        public List<DateTimeOffset>? Stamps { get; set; }
    }

    [DataContract(Name = "DcRefNode", Namespace = "urn:dc:fast", IsReference = true)]
    public sealed class DcRefNode
    {
        [DataMember(Order = 0)]
        public string? Label { get; set; }
    }

    [DataContract(Name = "DcRefHolder", Namespace = "urn:dc:fast")]
    public sealed class DcRefHolder
    {
        [DataMember(Order = 0)]
        public DcRefNode? First { get; set; }

        [DataMember(Order = 1)]
        public DcRefNode? Second { get; set; }
    }

    [DataContract(Name = "DcEmitDefaultFalse", Namespace = "urn:dc:fast")]
    public sealed class DcEmitDefaultFalse
    {
        [DataMember(Order = 0, EmitDefaultValue = false)]
        public int Count { get; set; }

        [DataMember(Order = 1)]
        public string? Title { get; set; }
    }

    [DataContract(Name = "DcReadonlyField", Namespace = "urn:dc:fast")]
    public sealed class DcReadonlyField
    {
        [DataMember(Name = "Code", Order = 0)]
        private readonly string? _code;

        [DataMember(Name = "Count", Order = 1)]
        private int _count;

        public DcReadonlyField()
        {
        }

        public DcReadonlyField(string? code, int count)
        {
            _code = code;
            _count = count;
        }

        public string? Code => _code;
        public int Count => _count;
    }

    public sealed class ModifierTargetDto
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<string>? Tags { get; set; }
    }

    private sealed class DelegatingContext(IXmlTypeInfoResolver inner) : XmlSerializerContext(null)
    {
        private readonly ConcurrentDictionary<Type, XmlTypeInfo?> _cache = new();

        public override XmlTypeInfo? GetTypeInfo(Type type) =>
            _cache.GetOrAdd(type, static (t, r) => r.GetTypeInfo(t), inner);
    }

    private sealed class SmallChunkBufferWriter(int maxChunk) : IBufferWriter<byte>, IDisposable
    {
        private readonly MemoryStream _stream = new();
        private readonly byte[] _scratch = new byte[maxChunk];

        public int Calls { get; private set; }

        public void Advance(int count) => _stream.Write(_scratch, 0, count);

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            Calls++;
            return _scratch;
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            Calls++;
            return _scratch;
        }

        public byte[] ToArray() => _stream.ToArray();

        public void Dispose() => _stream.Dispose();
    }

    [Fact]
    public void WithNamespace_PreservesMetadataAndClrProperty_AndValidatesReservedNamespaces()
    {
        XmlTypeInfo info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(ModifierTargetDto))!;
        XmlPropertyInfo tagsProp = info.Properties.Single(p => string.Equals(p.Name, "Tags", StringComparison.Ordinal))
            .WithCollectionItem("Tag", "urn:orig");
        Assert.NotNull(tagsProp.ClrProperty);

        Assert.Same(tagsProp, tagsProp.WithNamespace(tagsProp.NamespaceUri));

        XmlPropertyInfo updated = tagsProp.WithNamespace("urn:rewritten");
        Assert.Equal("urn:rewritten", updated.NamespaceUri);
        Assert.Same(tagsProp.ClrProperty, updated.ClrProperty);
        Assert.Equal("Tag", updated.CollectionItemName);
        Assert.Equal("urn:orig", updated.CollectionItemNamespace);
        Assert.Equal(tagsProp.Order, updated.Order);
        Assert.Equal(tagsProp.IsRequired, updated.IsRequired);

        Assert.Throws<ArgumentNullException>(() => tagsProp.WithNamespace(null!));
        Assert.Throws<ArgumentException>(() => tagsProp.WithNamespace("http://www.w3.org/2000/xmlns/"));

        var nilAttr = new XmlPropertyInfo("nil", typeof(string), static _ => null, null, XmlMemberKind.Attribute);
        Assert.Throws<ArgumentException>(() => nilAttr.WithNamespace("http://www.w3.org/2001/XMLSchema-instance"));

        var idAttr = new XmlPropertyInfo("Id", typeof(string), static _ => null, null, XmlMemberKind.Attribute);
        Assert.Throws<ArgumentException>(() => idAttr.WithNamespace(XmlReferenceHandler.DataContractReferenceNamespace));

        var refAttr = new XmlPropertyInfo("ref", typeof(string), static _ => null, null, XmlMemberKind.Attribute);
        Assert.Throws<ArgumentException>(() => refAttr.WithNamespace(XmlReferenceHandler.ReferenceNamespace));
    }

    [Fact]
    public void WithNamespace_InTypeModifier_StaysOnReflectionFastWriteAndRead()
    {
        IXmlTypeInfoResolver modified = XmlTypeInfoResolver.WithAddedModifier(
            ReflectionXmlTypeInfoResolver.Instance,
            info =>
            {
                var props = new List<XmlPropertyInfo>(info.Properties.Count);
                for (int i = 0; i < info.Properties.Count; i++)
                {
                    XmlPropertyInfo p = info.Properties[i].WithNamespace("urn:soap:body");
                    if (string.Equals(p.Name, "Tags", StringComparison.Ordinal))
                        p = p.WithCollectionItem("string", "urn:soap:body");
                    props.Add(p);
                }
                return new XmlTypeInfo(info.Type, "PartRoot", info.CreateObject, props, "urn:soap:body");
            });

        var options = new XmlSerializerOptions { TypeInfoResolver = new DelegatingContext(modified) };
        options.MakeReadOnly();

        var dto = new ModifierTargetDto { Id = 7, Name = "Alice", Tags = ["x", "y"] };

        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(dto, typeof(ModifierTargetDto), options, rootInfo: null, out var writePlan));
        Assert.NotNull(writePlan);
        Assert.True(writePlan!.CanPrecompute);

        for (int i = 0; i < 4; i++)
        {
            var abw = new ArrayBufferWriter<byte>();
            XmlSerializer.Serialize(abw, dto, options);
            string xml = Encoding.UTF8.GetString(abw.WrittenSpan);
            Assert.Contains("<PartRoot xmlns=\"urn:soap:body\">", xml, StringComparison.Ordinal);
            Assert.Contains("<string>x</string>", xml, StringComparison.Ordinal);

            Assert.True(ReflectionFastRead.TryDeserializeSpan(abw.WrittenSpan, typeof(ModifierTargetDto), options, rootInfo: null, out object? parsedObj));
            var parsed = Assert.IsType<ModifierTargetDto>(parsedObj);
            Assert.Equal(7, parsed.Id);
            Assert.Equal("Alice", parsed.Name);
            Assert.Equal(["x", "y"], parsed.Tags);
        }
    }

    [Fact]
    public void DataContractResolver_NestedAndCollectionDto_UsesFastWriteAndFastReadAcrossColdAndCompiledCalls()
    {
        XmlSerializerOptions options = DataContractXmlTypeInfoResolver.CreateOptions();
        options.MakeReadOnly();

        var order = new DcFastOrder
        {
            Customer = "Contoso & Co",
            Notes = null,
            Primary = new DcFastItem { Id = 1, Name = "Primary", Price = 19.95m },
            Items =
            [
                new DcFastItem { Id = 10, Name = "Widget A", Price = 12.50m },
                new DcFastItem { Id = 20, Name = "Widget B", Price = 99.00m }
            ],
            Scores = [1, 2, 3]
        };

        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(order, typeof(DcFastOrder), options, rootInfo: null, out var writePlan));
        Assert.NotNull(writePlan);
        Assert.True(writePlan!.CanPrecompute);

        // Reference oracle via general CoreXmlWriter path (WriteIndented = false, forced via CoreXmlWriter).
        byte[] oracleBytes;
        using (var ms = new MemoryStream())
        {
            using (CoreXmlWriter w = options.CreateCandidateWriter(ms))
            {
                XmlSerializer.Serialize(w, order, options);
            }
            oracleBytes = ms.ToArray();
        }

        // 5 iterations exercise interpreted (hit 1) and compiled DynamicMethod (hits 2..5).
        for (int iter = 0; iter < 5; iter++)
        {
            byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(order, options);
            Assert.Equal(oracleBytes, utf8);

            var abw = new ArrayBufferWriter<byte>();
            XmlSerializer.Serialize(abw, order, options);
            Assert.Equal(oracleBytes, abw.WrittenSpan.ToArray());

            Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8.AsSpan(), typeof(DcFastOrder), options, rootInfo: null, out object? parsedObj));
            var parsed = Assert.IsType<DcFastOrder>(parsedObj);
            Assert.Equal("Contoso & Co", parsed.Customer);
            Assert.Null(parsed.Notes);
            Assert.NotNull(parsed.Primary);
            Assert.Equal(1, parsed.Primary!.Id);
            Assert.Equal(19.95m, parsed.Primary.Price);
            Assert.NotNull(parsed.Items);
            Assert.Equal(2, parsed.Items!.Count);
            Assert.Equal("Widget B", parsed.Items[1].Name);
            Assert.Equal(99.00m, parsed.Items[1].Price);
            Assert.NotNull(parsed.Scores);
            Assert.Equal([1, 2, 3], parsed.Scores!);
        }
    }

    [Fact]
    public void DataContractFastRead_PrefixedWcfWireXml_MatchesAndHandlesShadowingNilAndUnboundPrefix()
    {
        XmlSerializerOptions options = DataContractXmlTypeInfoResolver.CreateOptions();
        options.MakeReadOnly();

        // Mirrors WCF DataContractSerializer wire output with hoisted namespace prefixes, nil element,
        // unknown prefixed element, and nested prefix rebinding.
        const string prefixedXml =
            """
            <d4p1:DcFastOrder xmlns:d4p1="urn:dc:fast" xmlns:i="http://www.w3.org/2001/XMLSchema-instance" xmlns:a="http://schemas.microsoft.com/2003/10/Serialization/Arrays">
              <d4p1:Customer>Fabrikam</d4p1:Customer>
              <d4p1:Notes i:nil="true" />
              <d4p1:UnknownExtra><d4p1:Nested>skip-me</d4p1:Nested></d4p1:UnknownExtra>
              <d4p1:Primary xmlns:p2="urn:dc:fast">
                <p2:Id>5</p2:Id>
                <p2:Name>Lead</p2:Name>
                <p2:Price>4.25</p2:Price>
              </d4p1:Primary>
              <d4p1:Items>
                <d4p1:DcFastItem>
                  <d4p1:Id>11</d4p1:Id>
                  <d4p1:Name>One</d4p1:Name>
                  <d4p1:Price>1.50</d4p1:Price>
                </d4p1:DcFastItem>
                <d4p1:DcFastItem>
                  <d4p1:Id>12</d4p1:Id>
                  <d4p1:Name>Two</d4p1:Name>
                  <d4p1:Price>2.75</d4p1:Price>
                </d4p1:DcFastItem>
              </d4p1:Items>
              <d4p1:Scores>
                <a:int>7</a:int>
                <a:int>9</a:int>
              </d4p1:Scores>
            </d4p1:DcFastOrder>
            """;

        byte[] utf8 = Encoding.UTF8.GetBytes(prefixedXml);

        // Run 4 times to cover both interpreted and compiled DynamicMethod readers.
        for (int i = 0; i < 4; i++)
        {
            Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8.AsSpan(), typeof(DcFastOrder), options, rootInfo: null, out object? parsedObj));
            var order = Assert.IsType<DcFastOrder>(parsedObj);
            Assert.Equal("Fabrikam", order.Customer);
            Assert.Null(order.Notes);
            Assert.Equal(5, order.Primary!.Id);
            Assert.Equal("Lead", order.Primary.Name);
            Assert.Equal(4.25m, order.Primary.Price);
            Assert.Equal(2, order.Items!.Count);
            Assert.Equal("Two", order.Items[1].Name);
            Assert.NotNull(order.Scores);
            Assert.Equal([7, 9], order.Scores!);
        }

        // Unbound prefix must decline fast path and throw via general reader.
        byte[] unboundPrefix = Encoding.UTF8.GetBytes(
            "<d4p1:DcFastOrder xmlns:d4p1=\"urn:dc:fast\"><bogus:Customer>Fail</bogus:Customer></d4p1:DcFastOrder>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(unboundPrefix.AsSpan(), typeof(DcFastOrder), options, rootInfo: null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<DcFastOrder>(unboundPrefix.AsSpan(), options));

        // Missing IsRequired member must decline fast path and throw via general reader.
        byte[] missingRequired = Encoding.UTF8.GetBytes(
            "<d4p1:DcFastOrder xmlns:d4p1=\"urn:dc:fast\"><d4p1:Notes>no customer</d4p1:Notes></d4p1:DcFastOrder>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(missingRequired.AsSpan(), typeof(DcFastOrder), options, rootInfo: null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<DcFastOrder>(missingRequired.AsSpan(), options));
    }

    [Fact]
    public void DataContractFastPath_DateTimeOffsetAndIsReferenceAndEmitDefaultFalse_FallBackCorrectly()
    {
        XmlSerializerOptions options = DataContractXmlTypeInfoResolver.CreateOptions();
        options.MakeReadOnly();

        // 1. DateTimeOffset property must engage ReflectionFastWrite & ReflectionFastRead with DataContract <DateTime> + <OffsetMinutes>.
        var dtoOffset = new DcDtoWithOffset
        {
            Label = "utc-5",
            Timestamp = new DateTimeOffset(2026, 6, 15, 10, 30, 0, TimeSpan.FromHours(-5))
        };
        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(dtoOffset, typeof(DcDtoWithOffset), options, rootInfo: null, out _));
        for (int i = 0; i < 4; i++)
        {
            byte[] offsetBytes = XmlSerializer.SerializeToUtf8Bytes(dtoOffset, options);
            string offsetXml = Encoding.UTF8.GetString(offsetBytes);
            Assert.Contains("<DateTime", offsetXml, StringComparison.Ordinal);
            Assert.Contains("<OffsetMinutes", offsetXml, StringComparison.Ordinal);
            Assert.True(ReflectionFastRead.TryDeserializeSpan(offsetBytes.AsSpan(), typeof(DcDtoWithOffset), options, rootInfo: null, out object? fastOffsetObj));
            var fastOffset = Assert.IsType<DcDtoWithOffset>(fastOffsetObj);
            Assert.Equal(dtoOffset.Label, fastOffset.Label);
            Assert.Equal(dtoOffset.Timestamp, fastOffset.Timestamp);
            DcDtoWithOffset roundOffset = XmlSerializer.Deserialize<DcDtoWithOffset>(offsetBytes.AsSpan(), options)!;
            Assert.Equal(dtoOffset.Timestamp, roundOffset.Timestamp);
        }

        // 2. List<DateTimeOffset> must also engage ReflectionFastWrite & ReflectionFastRead with DataContract <DateTime> + <OffsetMinutes>.
        var dtoOffsetList = new DcDtoWithOffsetList { Stamps = [dtoOffset.Timestamp] };
        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(dtoOffsetList, typeof(DcDtoWithOffsetList), options, rootInfo: null, out _));
        for (int i = 0; i < 4; i++)
        {
            byte[] listOffsetBytes = XmlSerializer.SerializeToUtf8Bytes(dtoOffsetList, options);
            Assert.Contains("<OffsetMinutes", Encoding.UTF8.GetString(listOffsetBytes), StringComparison.Ordinal);
            Assert.True(ReflectionFastRead.TryDeserializeSpan(listOffsetBytes.AsSpan(), typeof(DcDtoWithOffsetList), options, rootInfo: null, out object? fastListObj));
            var fastList = Assert.IsType<DcDtoWithOffsetList>(fastListObj);
            Assert.Single(fastList.Stamps!);
            Assert.Equal(dtoOffset.Timestamp, fastList.Stamps![0]);
            DcDtoWithOffsetList roundListOffset = XmlSerializer.Deserialize<DcDtoWithOffsetList>(listOffsetBytes.AsSpan(), options)!;
            Assert.Single(roundListOffset.Stamps!);
            Assert.Equal(dtoOffset.Timestamp, roundListOffset.Stamps![0]);
        }

        // 3. [DataContract(IsReference = true)] nested child must emit z:Id / z:Ref and round-trip identity.
        var shared = new DcRefNode { Label = "shared" };
        var holder = new DcRefHolder { First = shared, Second = shared };
        Assert.False(ReflectionFastWrite.TryGetEligiblePlan(holder, typeof(DcRefHolder), options, rootInfo: null, out _));
        byte[] refBytes = XmlSerializer.SerializeToUtf8Bytes(holder, options);
        string refXml = Encoding.UTF8.GetString(refBytes);
        Assert.Contains(":Id=", refXml, StringComparison.Ordinal);
        Assert.Contains(":Ref=", refXml, StringComparison.Ordinal);
        DcRefHolder roundHolder = XmlSerializer.Deserialize<DcRefHolder>(refBytes.AsSpan(), options)!;
        Assert.Same(roundHolder.First, roundHolder.Second);

        // 4. [DataMember(EmitDefaultValue = false)] omits default 0 on write via ReflectionFastWrite.
        var emitFalse = new DcEmitDefaultFalse { Count = 0, Title = "ok" };
        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(emitFalse, typeof(DcEmitDefaultFalse), options, rootInfo: null, out _));
        for (int i = 0; i < 4; i++)
        {
            string emitXml = XmlSerializer.Serialize(emitFalse, options);
            Assert.DoesNotContain("<Count>", emitXml, StringComparison.Ordinal);
            Assert.Contains("<Title>ok</Title>", emitXml, StringComparison.Ordinal);
        }

        // 5. Incoming XML with z:Id / z:Ref or xsi:type on a non-IsReference / non-polymorphic type
        //    must decline ReflectionFastRead so the general reader validates them.
        byte[] withXsiType = Encoding.UTF8.GetBytes(
            "<DcFastItem xmlns=\"urn:dc:fast\" xmlns:i=\"http://www.w3.org/2001/XMLSchema-instance\" i:type=\"DcFastItem\"><Id>1</Id><Name>n</Name><Price>2</Price></DcFastItem>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(withXsiType.AsSpan(), typeof(DcFastItem), options, rootInfo: null, out _));

        byte[] withZId = Encoding.UTF8.GetBytes(
            "<DcFastItem xmlns=\"urn:dc:fast\" xmlns:z=\"http://schemas.microsoft.com/2003/10/Serialization/\" z:Id=\"1\"><Id>1</Id><Name>n</Name><Price>2</Price></DcFastItem>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(withZId.AsSpan(), typeof(DcFastItem), options, rootInfo: null, out _));
    }

    [Fact]
    public void ExplicitNeverIgnoreCondition_DoesNotPoisonSharedTypeInfoAcrossDifferentOptions()
    {
        // Share the same DataContractXmlTypeInfoResolver instance across two XmlSerializerOptions:
        // first with DefaultIgnoreCondition.Never (populates FastWritePlan), then WhenWritingNull.
        var sharedResolver = new DataContractXmlTypeInfoResolver();
        var neverOpts = new XmlSerializerOptions
        {
            TypeInfoResolver = sharedResolver,
            DefaultIgnoreCondition = XmlIgnoreCondition.Never
        };
        neverOpts.MakeReadOnly();

        var whenNullOpts = new XmlSerializerOptions
        {
            TypeInfoResolver = sharedResolver,
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull
        };
        whenNullOpts.MakeReadOnly();

        var item = new DcFastItem { Id = 1, Name = null, Price = 2m };

        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(item, typeof(DcFastItem), neverOpts, rootInfo: null, out _));
        string neverXml = XmlSerializer.Serialize(item, neverOpts);
        Assert.Contains("xsi:nil=\"true\"", neverXml, StringComparison.Ordinal);

        // DataMember(EmitDefaultValue = true) maps to IgnoreCondition.Never, which overrides DefaultIgnoreCondition.WhenWritingNull
        // per member inside FastWritePlan without poisoning shared XmlTypeInfo metadata across different options.
        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(item, typeof(DcFastItem), whenNullOpts, rootInfo: null, out _));
        for (int i = 0; i < 4; i++)
        {
            string whenNullXml = XmlSerializer.Serialize(item, whenNullOpts);
            Assert.Contains("xsi:nil=\"true\"", whenNullXml, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void BufferWriterUnboundedFastWrite_HandlesLargeCollectionBeyond256AndSmallChunks()
    {
        XmlSerializerOptions options = DataContractXmlTypeInfoResolver.CreateOptions();
        options.MakeReadOnly();

        var items = new List<DcFastItem>(300);
        for (int i = 0; i < 300; i++)
            items.Add(new DcFastItem { Id = i, Name = $"Item-{i:D3}", Price = i + 0.25m });

        var order = new DcFastOrder
        {
            Customer = "BulkOrder",
            Items = items,
            Scores = [10, 20]
        };

        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(order, options);

        // Verify TrySerializeToBufferWriterBounded succeeds for >256 items when maxBytes == int.MaxValue,
        // and copies cleanly across small chunks.
        using var chunked = new SmallChunkBufferWriter(maxChunk: 13);
        Assert.True(ReflectionFastWrite.TrySerializeToBufferWriterBounded(
            order, typeof(DcFastOrder), options, rootInfo: null, chunked, int.MaxValue));
        Assert.Equal(expected, chunked.ToArray());
        Assert.True(chunked.Calls > 100);

        DcFastOrder parsed = XmlSerializer.Deserialize<DcFastOrder>(expected.AsSpan(), options)!;
        Assert.Equal(300, parsed.Items!.Count);
        Assert.Equal("Item-299", parsed.Items[299].Name);
    }

    [DataContract(Name = "DcStructWithFields", Namespace = "urn:dc:fast")]
    public struct DcStructWithFields
    {
        [DataMember(Name = "X", Order = 0)]
        public int X;

        [DataMember(Name = "Label", Order = 1)]
        public string? Label;
    }

    public sealed class StreamingRequiredItem
    {
        [XmlRequired]
        public string? Name { get; set; }

        [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
        public string? Note { get; set; }

        public int Value { get; set; }
    }

    [DataContract(Name = "DcNullableOffsetDto", Namespace = "urn:dc:fast")]
    public sealed class DcNullableOffsetDto
    {
        [DataMember(Order = 0)]
        public DateTimeOffset? OptionalStamp { get; set; }
    }

    [DataContract(Name = "DcPrivatePropDto", Namespace = "urn:dc:fast")]
    public sealed class DcPrivatePropDto
    {
        [DataMember(Name = "Secret", Order = 0)]
        private string? SecretValue { get; set; }

        public DcPrivatePropDto()
        {
        }

        public DcPrivatePropDto(string? secret) => SecretValue = secret;

        public string? ReadSecret() => SecretValue;
    }

    [DataContract(Name = "DcPolyBase", Namespace = "urn:dc:fast")]
    [KnownType(typeof(DcPolyDerived))]
    public class DcPolyBase
    {
        [DataMember(Order = 0)]
        public int Id { get; set; }
    }

    [DataContract(Name = "DcPolyDerived", Namespace = "urn:dc:fast")]
    public sealed class DcPolyDerived : DcPolyBase
    {
        [DataMember(Order = 0)]
        public string? Extra { get; set; }
    }

    [DataContract(Name = "DcThrowingDto", Namespace = "urn:dc:fast")]
    public sealed class DcThrowingDto
    {
        public static bool ThrowInCtor { get; set; }
        public bool ThrowOnGet { get; set; }
        public bool ThrowOnSet { get; set; }

        public DcThrowingDto()
        {
            if (ThrowInCtor)
                throw new InvalidOperationException("ctor-boom");
        }

        [DataMember(Order = 0)]
        public string? Payload
        {
            get => ThrowOnGet ? throw new InvalidOperationException("get-boom") : "ok";
            set
            {
                if (ThrowOnSet)
                    throw new InvalidOperationException("set-boom");
            }
        }
    }

    [Fact]
    public void DataContractResolver_ReadonlyAndMutablePrivateFields_RoundTrip()
    {
        XmlSerializerOptions options = DataContractXmlTypeInfoResolver.CreateOptions();
        options.MakeReadOnly();

        var original = new DcReadonlyField("RO-42", 99);
        byte[] bytes = XmlSerializer.SerializeToUtf8Bytes(original, options);
        DcReadonlyField roundTripped = XmlSerializer.Deserialize<DcReadonlyField>(bytes.AsSpan(), options)!;
        Assert.Equal("RO-42", roundTripped.Code);
        Assert.Equal(99, roundTripped.Count);
    }

    [Fact]
    public void DataContractResolver_StructWithMutableFields_RoundTripsWithoutDataLoss()
    {
        XmlSerializerOptions options = DataContractXmlTypeInfoResolver.CreateOptions();
        options.MakeReadOnly();

        var original = new DcStructWithFields { X = 42, Label = "box-check" };
        byte[] bytes = XmlSerializer.SerializeToUtf8Bytes(original, options);
        DcStructWithFields roundTripped = XmlSerializer.Deserialize<DcStructWithFields>(bytes.AsSpan(), options);
        Assert.Equal(42, roundTripped.X);
        Assert.Equal("box-check", roundTripped.Label);
    }

    [Fact]
    public async Task StreamingCollectionAsync_RespectsRequiredAndExplicitNeverUnderWhenWritingNullAndIgnoreNullValues()
    {
        var items = new List<StreamingRequiredItem>
        {
            new() { Name = null, Note = null, Value = 0 }
        };

        var whenNullOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
        var legacyNullOpts = new XmlSerializerOptions { IgnoreNullValues = true };

        foreach (XmlSerializerOptions opts in new[] { whenNullOpts, legacyNullOpts })
        {
            string syncXml = XmlSerializer.Serialize(items, opts);
            using var ms = new MemoryStream();
            await XmlSerializer.SerializeAsync(ms, items, opts);
            string asyncXml = Encoding.UTF8.GetString(ms.ToArray());

            Assert.Equal(syncXml, asyncXml);
            Assert.Contains("<Name xsi:nil=\"true\"", asyncXml, StringComparison.Ordinal);
            Assert.Contains("<Note xsi:nil=\"true\"", asyncXml, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PrefixedFastRead_HandlesSamePrefixShadowingWhitespaceNormalizedNsDeclAndMalformedQNames()
    {
        XmlSerializerOptions options = DataContractXmlTypeInfoResolver.CreateOptions();
        options.MakeReadOnly();

        // Same prefix 'p' shadowed on container and self-closing child, restored for subsequent siblings.
        const string shadowedXml =
            """
            <p:DcFastOrder xmlns:p="urn:dc:fast">
              <p:Customer>Before</p:Customer>
              <p:Shadowed xmlns:p="urn:other"><p:Inner>skip</p:Inner></p:Shadowed>
              <p:SelfShadow xmlns:p="urn:other" />
              <p:Notes>After</p:Notes>
            </p:DcFastOrder>
            """;
        byte[] shadowedBytes = Encoding.UTF8.GetBytes(shadowedXml);
        for (int i = 0; i < 3; i++)
        {
            Assert.True(ReflectionFastRead.TryDeserializeSpan(shadowedBytes.AsSpan(), typeof(DcFastOrder), options, rootInfo: null, out object? obj));
            var parsed = Assert.IsType<DcFastOrder>(obj);
            Assert.Equal("Before", parsed.Customer);
            Assert.Equal("After", parsed.Notes);
        }

        // Literal tab in xmlns:p declaration must decline fast reader and normalize via general reader.
        byte[] tabNsXml = Encoding.UTF8.GetBytes(
            "<p:DcFastItem xmlns:p=\"urn:dc:\tfast\"><p:Id>1</p:Id></p:DcFastItem>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(tabNsXml.AsSpan(), typeof(DcFastItem), options, rootInfo: null, out _));

        // Pre-bound xml: prefix declines fast reader and is skipped as an unmapped element by the general reader.
        byte[] xmlPrefixBytes = Encoding.UTF8.GetBytes(
            "<p:DcFastItem xmlns:p=\"urn:dc:fast\"><xml:Id>1</xml:Id></p:DcFastItem>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(xmlPrefixBytes.AsSpan(), typeof(DcFastItem), options, rootInfo: null, out _));
        DcFastItem xmlPrefixItem = XmlSerializer.Deserialize<DcFastItem>(xmlPrefixBytes.AsSpan(), options)!;
        Assert.Equal(0, xmlPrefixItem.Id);

        // Malformed QNames must decline fast reader and throw via general reader.
        string[] malformed =
        [
            "<p:DcFastItem xmlns:p=\"urn:dc:fast\"><p:a:b>1</p:a:b></p:DcFastItem>",
            "<p:DcFastItem xmlns:p=\"urn:dc:fast\"><:Id>1</:Id></p:DcFastItem>",
            "<p:DcFastItem xmlns:p=\"urn:dc:fast\"><p:>1</p:></p:DcFastItem>",
            "<p:DcFastItem xmlns:p=\"urn:dc:fast\"><xmlns:Id>1</xmlns:Id></p:DcFastItem>"
        ];
        foreach (string bad in malformed)
        {
            byte[] badBytes = Encoding.UTF8.GetBytes(bad);
            Assert.False(ReflectionFastRead.TryDeserializeSpan(badBytes.AsSpan(), typeof(DcFastItem), options, rootInfo: null, out _));
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<DcFastItem>(badBytes.AsSpan(), options));
        }
    }

    [Fact]
    public void DataContractResolver_NullableOffsetPrivatePropertyPolymorphismAndThrowingAccessors_BehaveCorrectly()
    {
        XmlSerializerOptions options = DataContractXmlTypeInfoResolver.CreateOptions();
        options.MakeReadOnly();

        // Nullable DateTimeOffset?
        var nullableOffset = new DcNullableOffsetDto
        {
            OptionalStamp = new DateTimeOffset(2026, 7, 1, 8, 0, 0, TimeSpan.FromHours(2))
        };
        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(nullableOffset, typeof(DcNullableOffsetDto), options, rootInfo: null, out _));
        for (int i = 0; i < 4; i++)
        {
            byte[] nullableBytes = XmlSerializer.SerializeToUtf8Bytes(nullableOffset, options);
            Assert.Contains("<OffsetMinutes", Encoding.UTF8.GetString(nullableBytes), StringComparison.Ordinal);
            Assert.True(ReflectionFastRead.TryDeserializeSpan(nullableBytes.AsSpan(), typeof(DcNullableOffsetDto), options, rootInfo: null, out object? fastNullableObj));
            Assert.Equal(nullableOffset.OptionalStamp, Assert.IsType<DcNullableOffsetDto>(fastNullableObj).OptionalStamp);
            DcNullableOffsetDto roundNullable = XmlSerializer.Deserialize<DcNullableOffsetDto>(nullableBytes.AsSpan(), options)!;
            Assert.Equal(nullableOffset.OptionalStamp, roundNullable.OptionalStamp);
        }

        // Private [DataMember] auto-property
        var priv = new DcPrivatePropDto("top-secret");
        byte[] privBytes = XmlSerializer.SerializeToUtf8Bytes(priv, options);
        DcPrivatePropDto roundPriv = XmlSerializer.Deserialize<DcPrivatePropDto>(privBytes.AsSpan(), options)!;
        Assert.Equal("top-secret", roundPriv.ReadSecret());

        // Polymorphic [KnownType]
        DcPolyBase poly = new DcPolyDerived { Id = 7, Extra = "derived-val" };
        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(poly, typeof(DcPolyBase), options, rootInfo: null, out _));
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(poly, typeof(DcPolyBase), options, rootInfo: null, out byte[]? fastPolyBytes));
        byte[] polyBytes = XmlSerializer.SerializeToUtf8Bytes(poly, options);
        Assert.Equal(polyBytes, fastPolyBytes);
        Assert.Contains(":type=", Encoding.UTF8.GetString(polyBytes), StringComparison.Ordinal);
        Assert.True(ReflectionFastRead.TryDeserializeSpan(polyBytes.AsSpan(), typeof(DcPolyBase), options, rootInfo: null, out object? fastPolyObj));
        var fastRoundPoly = Assert.IsType<DcPolyDerived>(fastPolyObj);
        Assert.Equal(7, fastRoundPoly.Id);
        Assert.Equal("derived-val", fastRoundPoly.Extra);
        var roundPoly = Assert.IsType<DcPolyDerived>(XmlSerializer.Deserialize<DcPolyBase>(polyBytes.AsSpan(), options));
        Assert.Equal(7, roundPoly.Id);
        Assert.Equal("derived-val", roundPoly.Extra);

        // TargetInvocationException parity for throwing DataContract constructor / getter / setter
        XmlTypeInfo throwingInfo = options.TypeInfoResolver!.GetTypeInfo(typeof(DcThrowingDto))!;
        try
        {
            DcThrowingDto.ThrowInCtor = true;
            var ctorEx = Assert.Throws<System.Reflection.TargetInvocationException>(() => throwingInfo.CreateObject!());
            Assert.IsType<InvalidOperationException>(ctorEx.InnerException);
        }
        finally
        {
            DcThrowingDto.ThrowInCtor = false;
        }

        var throwingInstance = new DcThrowingDto { ThrowOnGet = true, ThrowOnSet = true };
        var getEx = Assert.Throws<System.Reflection.TargetInvocationException>(() => throwingInfo.Properties[0].Get(throwingInstance));
        Assert.IsType<InvalidOperationException>(getEx.InnerException);
        var setEx = Assert.Throws<System.Reflection.TargetInvocationException>(() => throwingInfo.Properties[0].Set!(throwingInstance, "x"));
        Assert.IsType<InvalidOperationException>(setEx.InnerException);
    }
}
