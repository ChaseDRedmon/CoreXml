using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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

    [Test]
    public void WithNamespace_PreservesMetadataAndClrProperty_AndValidatesReservedNamespaces()
    {
        XmlTypeInfo info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(ModifierTargetDto))!;
        XmlPropertyInfo tagsProp = info.Properties.Single(p => string.Equals(p.Name, "Tags", StringComparison.Ordinal))
            .WithCollectionItem("Tag", "urn:orig");
        tagsProp.ClrProperty.ShouldNotBeNull();

        tagsProp.WithNamespace(tagsProp.NamespaceUri).ShouldBeSameAs(tagsProp);

        XmlPropertyInfo updated = tagsProp.WithNamespace("urn:rewritten");
        updated.NamespaceUri.ShouldBe("urn:rewritten");
        updated.ClrProperty.ShouldBeSameAs(tagsProp.ClrProperty);
        updated.CollectionItemName.ShouldBe("Tag");
        updated.CollectionItemNamespace.ShouldBe("urn:orig");
        updated.Order.ShouldBe(tagsProp.Order);
        updated.IsRequired.ShouldBe(tagsProp.IsRequired);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => tagsProp.WithNamespace(null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => tagsProp.WithNamespace("http://www.w3.org/2000/xmlns/"));

        var nilAttr = new XmlPropertyInfo("nil", typeof(string), static _ => null, null, XmlMemberKind.Attribute);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => nilAttr.WithNamespace("http://www.w3.org/2001/XMLSchema-instance"));

        var idAttr = new XmlPropertyInfo("Id", typeof(string), static _ => null, null, XmlMemberKind.Attribute);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => idAttr.WithNamespace(XmlReferenceHandler.DataContractReferenceNamespace));

        var refAttr = new XmlPropertyInfo("ref", typeof(string), static _ => null, null, XmlMemberKind.Attribute);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => refAttr.WithNamespace(XmlReferenceHandler.ReferenceNamespace));
    }

    [Test]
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

        ReflectionFastWrite.TryGetEligiblePlan(dto, typeof(ModifierTargetDto), options, rootInfo: null, out var writePlan).ShouldBeTrue();
        writePlan.ShouldNotBeNull();
        (writePlan!.CanPrecompute).ShouldBeTrue();

        for (int i = 0; i < 4; i++)
        {
            var abw = new ArrayBufferWriter<byte>();
            XmlSerializer.Serialize(abw, dto, options);
            string xml = Encoding.UTF8.GetString(abw.WrittenSpan);
            xml.ShouldContain("<PartRoot xmlns=\"urn:soap:body\">",Shouldly.Case.Sensitive);
            xml.ShouldContain("<string>x</string>",Shouldly.Case.Sensitive);

            ReflectionFastRead.TryDeserializeSpan(abw.WrittenSpan, typeof(ModifierTargetDto), options, rootInfo: null, out object? parsedObj).ShouldBeTrue();
            var parsed = parsedObj.ShouldBeOfType<ModifierTargetDto>();
            parsed.Id.ShouldBe(7);
            parsed.Name.ShouldBe("Alice");
            parsed.Tags.ShouldBe(["x", "y"]);
        }
    }

    [Test]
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

        ReflectionFastWrite.TryGetEligiblePlan(order, typeof(DcFastOrder), options, rootInfo: null, out var writePlan).ShouldBeTrue();
        writePlan.ShouldNotBeNull();
        (writePlan!.CanPrecompute).ShouldBeTrue();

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
            utf8.ShouldBe(oracleBytes);

            var abw = new ArrayBufferWriter<byte>();
            XmlSerializer.Serialize(abw, order, options);
            abw.WrittenSpan.ToArray().ShouldBe(oracleBytes);

            ReflectionFastRead.TryDeserializeSpan(utf8.AsSpan(), typeof(DcFastOrder), options, rootInfo: null, out object? parsedObj).ShouldBeTrue();
            var parsed = parsedObj.ShouldBeOfType<DcFastOrder>();
            parsed.Customer.ShouldBe("Contoso & Co");
            parsed.Notes.ShouldBeNull();
            parsed.Primary.ShouldNotBeNull();
            parsed.Primary!.Id.ShouldBe(1);
            parsed.Primary.Price.ShouldBe(19.95m);
            parsed.Items.ShouldNotBeNull();
            parsed.Items!.Count.ShouldBe(2);
            parsed.Items[1].Name.ShouldBe("Widget B");
            parsed.Items[1].Price.ShouldBe(99.00m);
            parsed.Scores.ShouldNotBeNull();
            (parsed.Scores!).ShouldBe([1, 2, 3]);
        }
    }

    [Test]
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
            ReflectionFastRead.TryDeserializeSpan(utf8.AsSpan(), typeof(DcFastOrder), options, rootInfo: null, out object? parsedObj).ShouldBeTrue();
            var order = parsedObj.ShouldBeOfType<DcFastOrder>();
            order.Customer.ShouldBe("Fabrikam");
            order.Notes.ShouldBeNull();
            order.Primary!.Id.ShouldBe(5);
            order.Primary.Name.ShouldBe("Lead");
            order.Primary.Price.ShouldBe(4.25m);
            order.Items!.Count.ShouldBe(2);
            order.Items[1].Name.ShouldBe("Two");
            order.Scores.ShouldNotBeNull();
            (order.Scores!).ShouldBe([7, 9]);
        }

        // Unbound prefix must decline fast path and throw via general reader.
        byte[] unboundPrefix = Encoding.UTF8.GetBytes(
            "<d4p1:DcFastOrder xmlns:d4p1=\"urn:dc:fast\"><bogus:Customer>Fail</bogus:Customer></d4p1:DcFastOrder>");
        ReflectionFastRead.TryDeserializeSpan(unboundPrefix.AsSpan(), typeof(DcFastOrder), options, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<DcFastOrder>(unboundPrefix.AsSpan(), options));

        // Missing IsRequired member must decline fast path and throw via general reader.
        byte[] missingRequired = Encoding.UTF8.GetBytes(
            "<d4p1:DcFastOrder xmlns:d4p1=\"urn:dc:fast\"><d4p1:Notes>no customer</d4p1:Notes></d4p1:DcFastOrder>");
        ReflectionFastRead.TryDeserializeSpan(missingRequired.AsSpan(), typeof(DcFastOrder), options, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<DcFastOrder>(missingRequired.AsSpan(), options));
    }

    [Test]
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
        ReflectionFastWrite.TryGetEligiblePlan(dtoOffset, typeof(DcDtoWithOffset), options, rootInfo: null, out _).ShouldBeTrue();
        for (int i = 0; i < 4; i++)
        {
            byte[] offsetBytes = XmlSerializer.SerializeToUtf8Bytes(dtoOffset, options);
            string offsetXml = Encoding.UTF8.GetString(offsetBytes);
            offsetXml.ShouldContain("<DateTime",Shouldly.Case.Sensitive);
            offsetXml.ShouldContain("<OffsetMinutes",Shouldly.Case.Sensitive);
            ReflectionFastRead.TryDeserializeSpan(offsetBytes.AsSpan(), typeof(DcDtoWithOffset), options, rootInfo: null, out object? fastOffsetObj).ShouldBeTrue();
            var fastOffset = fastOffsetObj.ShouldBeOfType<DcDtoWithOffset>();
            fastOffset.Label.ShouldBe(dtoOffset.Label);
            fastOffset.Timestamp.ShouldBe(dtoOffset.Timestamp);
            DcDtoWithOffset roundOffset = XmlSerializer.Deserialize<DcDtoWithOffset>(offsetBytes.AsSpan(), options)!;
            roundOffset.Timestamp.ShouldBe(dtoOffset.Timestamp);
        }

        // 2. List<DateTimeOffset> must also engage ReflectionFastWrite & ReflectionFastRead with DataContract <DateTime> + <OffsetMinutes>.
        var dtoOffsetList = new DcDtoWithOffsetList { Stamps = [dtoOffset.Timestamp] };
        ReflectionFastWrite.TryGetEligiblePlan(dtoOffsetList, typeof(DcDtoWithOffsetList), options, rootInfo: null, out _).ShouldBeTrue();
        for (int i = 0; i < 4; i++)
        {
            byte[] listOffsetBytes = XmlSerializer.SerializeToUtf8Bytes(dtoOffsetList, options);
            Encoding.UTF8.GetString(listOffsetBytes).ShouldContain("<OffsetMinutes",Shouldly.Case.Sensitive);
            ReflectionFastRead.TryDeserializeSpan(listOffsetBytes.AsSpan(), typeof(DcDtoWithOffsetList), options, rootInfo: null, out object? fastListObj).ShouldBeTrue();
            var fastList = fastListObj.ShouldBeOfType<DcDtoWithOffsetList>();
            (fastList.Stamps!).ShouldHaveSingleItem();
            fastList.Stamps![0].ShouldBe(dtoOffset.Timestamp);
            DcDtoWithOffsetList roundListOffset = XmlSerializer.Deserialize<DcDtoWithOffsetList>(listOffsetBytes.AsSpan(), options)!;
            (roundListOffset.Stamps!).ShouldHaveSingleItem();
            roundListOffset.Stamps![0].ShouldBe(dtoOffset.Timestamp);
        }

        // 3. [DataContract(IsReference = true)] nested child must emit z:Id / z:Ref and round-trip identity.
        var shared = new DcRefNode { Label = "shared" };
        var holder = new DcRefHolder { First = shared, Second = shared };
        ReflectionFastWrite.TryGetEligiblePlan(holder, typeof(DcRefHolder), options, rootInfo: null, out _).ShouldBeFalse();
        byte[] refBytes = XmlSerializer.SerializeToUtf8Bytes(holder, options);
        string refXml = Encoding.UTF8.GetString(refBytes);
        refXml.ShouldContain(":Id=",Shouldly.Case.Sensitive);
        refXml.ShouldContain(":Ref=",Shouldly.Case.Sensitive);
        DcRefHolder roundHolder = XmlSerializer.Deserialize<DcRefHolder>(refBytes.AsSpan(), options)!;
        roundHolder.Second.ShouldBeSameAs(roundHolder.First);

        // 4. [DataMember(EmitDefaultValue = false)] omits default 0 on write via ReflectionFastWrite.
        var emitFalse = new DcEmitDefaultFalse { Count = 0, Title = "ok" };
        ReflectionFastWrite.TryGetEligiblePlan(emitFalse, typeof(DcEmitDefaultFalse), options, rootInfo: null, out _).ShouldBeTrue();
        for (int i = 0; i < 4; i++)
        {
            string emitXml = XmlSerializer.Serialize(emitFalse, options);
            emitXml.ShouldNotContain("<Count>",Shouldly.Case.Sensitive);
            emitXml.ShouldContain("<Title>ok</Title>",Shouldly.Case.Sensitive);
        }

        // 5. Incoming XML with z:Id / z:Ref or xsi:type on a non-IsReference / non-polymorphic type
        //    must decline ReflectionFastRead so the general reader validates them.
        byte[] withXsiType = Encoding.UTF8.GetBytes(
            "<DcFastItem xmlns=\"urn:dc:fast\" xmlns:i=\"http://www.w3.org/2001/XMLSchema-instance\" i:type=\"DcFastItem\"><Id>1</Id><Name>n</Name><Price>2</Price></DcFastItem>");
        ReflectionFastRead.TryDeserializeSpan(withXsiType.AsSpan(), typeof(DcFastItem), options, rootInfo: null, out _).ShouldBeFalse();

        byte[] withZId = Encoding.UTF8.GetBytes(
            "<DcFastItem xmlns=\"urn:dc:fast\" xmlns:z=\"http://schemas.microsoft.com/2003/10/Serialization/\" z:Id=\"1\"><Id>1</Id><Name>n</Name><Price>2</Price></DcFastItem>");
        ReflectionFastRead.TryDeserializeSpan(withZId.AsSpan(), typeof(DcFastItem), options, rootInfo: null, out _).ShouldBeFalse();
    }

    [Test]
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

        ReflectionFastWrite.TryGetEligiblePlan(item, typeof(DcFastItem), neverOpts, rootInfo: null, out _).ShouldBeTrue();
        string neverXml = XmlSerializer.Serialize(item, neverOpts);
        neverXml.ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);

        // DataMember(EmitDefaultValue = true) maps to IgnoreCondition.Never, which overrides DefaultIgnoreCondition.WhenWritingNull
        // per member inside FastWritePlan without poisoning shared XmlTypeInfo metadata across different options.
        ReflectionFastWrite.TryGetEligiblePlan(item, typeof(DcFastItem), whenNullOpts, rootInfo: null, out _).ShouldBeTrue();
        for (int i = 0; i < 4; i++)
        {
            string whenNullXml = XmlSerializer.Serialize(item, whenNullOpts);
            whenNullXml.ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        }
    }

    [Test]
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
        ReflectionFastWrite.TrySerializeToBufferWriterBounded(
            order, typeof(DcFastOrder), options, rootInfo: null, chunked, int.MaxValue).ShouldBeTrue();
        chunked.ToArray().ShouldBe(expected);
        (chunked.Calls > 100).ShouldBeTrue();

        DcFastOrder parsed = XmlSerializer.Deserialize<DcFastOrder>(expected.AsSpan(), options)!;
        parsed.Items!.Count.ShouldBe(300);
        parsed.Items[299].Name.ShouldBe("Item-299");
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

    [Test]
    public void DataContractResolver_ReadonlyAndMutablePrivateFields_RoundTrip()
    {
        XmlSerializerOptions options = DataContractXmlTypeInfoResolver.CreateOptions();
        options.MakeReadOnly();

        var original = new DcReadonlyField("RO-42", 99);
        byte[] bytes = XmlSerializer.SerializeToUtf8Bytes(original, options);
        DcReadonlyField roundTripped = XmlSerializer.Deserialize<DcReadonlyField>(bytes.AsSpan(), options)!;
        roundTripped.Code.ShouldBe("RO-42");
        roundTripped.Count.ShouldBe(99);
    }

    [Test]
    public void DataContractResolver_StructWithMutableFields_RoundTripsWithoutDataLoss()
    {
        XmlSerializerOptions options = DataContractXmlTypeInfoResolver.CreateOptions();
        options.MakeReadOnly();

        var original = new DcStructWithFields { X = 42, Label = "box-check" };
        byte[] bytes = XmlSerializer.SerializeToUtf8Bytes(original, options);
        DcStructWithFields roundTripped = XmlSerializer.Deserialize<DcStructWithFields>(bytes.AsSpan(), options);
        roundTripped.X.ShouldBe(42);
        roundTripped.Label.ShouldBe("box-check");
    }

    [Test]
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

            asyncXml.ShouldBe(syncXml);
            asyncXml.ShouldContain("<Name xsi:nil=\"true\"",Shouldly.Case.Sensitive);
            asyncXml.ShouldContain("<Note xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        }
    }

    [Test]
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
            ReflectionFastRead.TryDeserializeSpan(shadowedBytes.AsSpan(), typeof(DcFastOrder), options, rootInfo: null, out object? obj).ShouldBeTrue();
            var parsed = obj.ShouldBeOfType<DcFastOrder>();
            parsed.Customer.ShouldBe("Before");
            parsed.Notes.ShouldBe("After");
        }

        // Literal tab in xmlns:p declaration must decline fast reader and normalize via general reader.
        byte[] tabNsXml = Encoding.UTF8.GetBytes(
            "<p:DcFastItem xmlns:p=\"urn:dc:\tfast\"><p:Id>1</p:Id></p:DcFastItem>");
        ReflectionFastRead.TryDeserializeSpan(tabNsXml.AsSpan(), typeof(DcFastItem), options, rootInfo: null, out _).ShouldBeFalse();

        // Pre-bound xml: prefix declines fast reader and is skipped as an unmapped element by the general reader.
        byte[] xmlPrefixBytes = Encoding.UTF8.GetBytes(
            "<p:DcFastItem xmlns:p=\"urn:dc:fast\"><xml:Id>1</xml:Id></p:DcFastItem>");
        ReflectionFastRead.TryDeserializeSpan(xmlPrefixBytes.AsSpan(), typeof(DcFastItem), options, rootInfo: null, out _).ShouldBeFalse();
        DcFastItem xmlPrefixItem = XmlSerializer.Deserialize<DcFastItem>(xmlPrefixBytes.AsSpan(), options)!;
        xmlPrefixItem.Id.ShouldBe(0);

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
            ReflectionFastRead.TryDeserializeSpan(badBytes.AsSpan(), typeof(DcFastItem), options, rootInfo: null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<DcFastItem>(badBytes.AsSpan(), options));
        }
    }

    [Test]
    public void DataContractResolver_NullableOffsetPrivatePropertyPolymorphismAndThrowingAccessors_BehaveCorrectly()
    {
        XmlSerializerOptions options = DataContractXmlTypeInfoResolver.CreateOptions();
        options.MakeReadOnly();

        // Nullable DateTimeOffset?
        var nullableOffset = new DcNullableOffsetDto
        {
            OptionalStamp = new DateTimeOffset(2026, 7, 1, 8, 0, 0, TimeSpan.FromHours(2))
        };
        ReflectionFastWrite.TryGetEligiblePlan(nullableOffset, typeof(DcNullableOffsetDto), options, rootInfo: null, out _).ShouldBeTrue();
        for (int i = 0; i < 4; i++)
        {
            byte[] nullableBytes = XmlSerializer.SerializeToUtf8Bytes(nullableOffset, options);
            Encoding.UTF8.GetString(nullableBytes).ShouldContain("<OffsetMinutes",Shouldly.Case.Sensitive);
            ReflectionFastRead.TryDeserializeSpan(nullableBytes.AsSpan(), typeof(DcNullableOffsetDto), options, rootInfo: null, out object? fastNullableObj).ShouldBeTrue();
            fastNullableObj.ShouldBeOfType<DcNullableOffsetDto>().OptionalStamp.ShouldBe(nullableOffset.OptionalStamp);
            DcNullableOffsetDto roundNullable = XmlSerializer.Deserialize<DcNullableOffsetDto>(nullableBytes.AsSpan(), options)!;
            roundNullable.OptionalStamp.ShouldBe(nullableOffset.OptionalStamp);
        }

        // Private [DataMember] auto-property
        var priv = new DcPrivatePropDto("top-secret");
        byte[] privBytes = XmlSerializer.SerializeToUtf8Bytes(priv, options);
        DcPrivatePropDto roundPriv = XmlSerializer.Deserialize<DcPrivatePropDto>(privBytes.AsSpan(), options)!;
        roundPriv.ReadSecret().ShouldBe("top-secret");

        // Polymorphic [KnownType]
        DcPolyBase poly = new DcPolyDerived { Id = 7, Extra = "derived-val" };
        ReflectionFastWrite.TryGetEligiblePlan(poly, typeof(DcPolyBase), options, rootInfo: null, out _).ShouldBeTrue();
        ReflectionFastWrite.TrySerializeToBytes(poly, typeof(DcPolyBase), options, rootInfo: null, out byte[]? fastPolyBytes).ShouldBeTrue();
        byte[] polyBytes = XmlSerializer.SerializeToUtf8Bytes(poly, options);
        fastPolyBytes.ShouldBe(polyBytes);
        Encoding.UTF8.GetString(polyBytes).ShouldContain(":type=",Shouldly.Case.Sensitive);
        ReflectionFastRead.TryDeserializeSpan(polyBytes.AsSpan(), typeof(DcPolyBase), options, rootInfo: null, out object? fastPolyObj).ShouldBeTrue();
        var fastRoundPoly = fastPolyObj.ShouldBeOfType<DcPolyDerived>();
        fastRoundPoly.Id.ShouldBe(7);
        fastRoundPoly.Extra.ShouldBe("derived-val");
        var roundPoly = XmlSerializer.Deserialize<DcPolyBase>(polyBytes.AsSpan(), options).ShouldBeOfType<DcPolyDerived>();
        roundPoly.Id.ShouldBe(7);
        roundPoly.Extra.ShouldBe("derived-val");

        // TargetInvocationException parity for throwing DataContract constructor / getter / setter
        XmlTypeInfo throwingInfo = options.TypeInfoResolver!.GetTypeInfo(typeof(DcThrowingDto))!;
        try
        {
            DcThrowingDto.ThrowInCtor = true;
            var ctorEx = ShouldlyTestExtensions.ShouldThrowExact<System.Reflection.TargetInvocationException>(() => throwingInfo.CreateObject!());
            ctorEx.InnerException.ShouldBeOfType<InvalidOperationException>();
        }
        finally
        {
            DcThrowingDto.ThrowInCtor = false;
        }

        var throwingInstance = new DcThrowingDto { ThrowOnGet = true, ThrowOnSet = true };
        var getEx = ShouldlyTestExtensions.ShouldThrowExact<System.Reflection.TargetInvocationException>(() => throwingInfo.Properties[0].Get(throwingInstance));
        getEx.InnerException.ShouldBeOfType<InvalidOperationException>();
        var setEx = ShouldlyTestExtensions.ShouldThrowExact<System.Reflection.TargetInvocationException>(() => throwingInfo.Properties[0].Set!(throwingInstance, "x"));
        setEx.InnerException.ShouldBeOfType<InvalidOperationException>();
    }
}
