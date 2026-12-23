using System.ComponentModel;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;

namespace CoreXml.Tests;

public sealed class GeneralPathOptimizationTests
{
    // Polymorphic model stays on general XmlSerializer ReadObject/WriteObjectBody path
    // and has >12 elements (exercising Utf8MemberLookup hash buckets) plus scalar attributes.
    [XmlDerivedType(typeof(RichScalarDerived), "RichScalarDerived")]
    public abstract class RichScalarBase
    {
        [XmlAttribute("AttrInt")] public int AttrInt { get; set; }
        [XmlAttribute("AttrBool")] public bool AttrBool { get; set; }
        [XmlAttribute("AttrDouble")] public double AttrDouble { get; set; }
        [XmlAttribute("AttrOptInt")] public int? AttrOptInt { get; set; }
        [XmlAttribute("AttrGuid")] public Guid AttrGuid { get; set; }

        public bool B { get; set; }
        public byte U8 { get; set; }
        public sbyte I8 { get; set; }
        public short I16 { get; set; }
        public ushort U16 { get; set; }
        public int I32 { get; set; }
        public uint U32 { get; set; }
        public long I64 { get; set; }
        public ulong U64 { get; set; }
        public float F32 { get; set; }
        public double F64 { get; set; }
        public decimal Dec { get; set; }
        public Guid Id { get; set; }
        public DateTime When { get; set; }
        public DateTimeOffset Offset { get; set; }
        public TimeSpan Span { get; set; }

        public int? OptI32 { get; set; }
        public bool? OptBool { get; set; }
        public decimal? OptDec { get; set; }
        public DateTime? OptWhen { get; set; }
        public Guid? OptGuid { get; set; }
    }

    public sealed class RichScalarDerived : RichScalarBase
    {
        public string? Note { get; set; }
    }

    [DataContract(Name = "RefNode", Namespace = "http://schemas.example.com/genpath", IsReference = true)]
    [KnownType(typeof(ExtendedRefNode))]
    public class RefNode : IExtensibleDataObject
    {
        public ExtensionDataObject? ExtensionData { get; set; }

        [DataMember(Order = 1)] public int Id { get; set; }
        [DataMember(Order = 2)] public long Sequence { get; set; }
        [DataMember(Order = 3)] public decimal Amount { get; set; }
        [DataMember(Order = 4)] public bool Active { get; set; }
        [DataMember(Order = 5)] public double Ratio { get; set; }
        [DataMember(Order = 6)] public DateTime CreatedUtc { get; set; }
        [DataMember(Order = 7)] public DateTimeOffset RecordedAt { get; set; }
        [DataMember(Order = 8)] public TimeSpan Duration { get; set; }
        [DataMember(Order = 9)] public int? OptionalCode { get; set; }
        [DataMember(Order = 10)] public RefNode? Peer { get; set; }
    }

    [DataContract(Name = "ExtendedRefNode", Namespace = "http://schemas.example.com/genpath", IsReference = true)]
    public sealed class ExtendedRefNode : RefNode
    {
        [DataMember(Order = 1)] public Guid CorrelationId { get; set; }
        [DataMember(Order = 2)] public ushort Flags { get; set; }
    }

    public sealed class CallbackAndDefaultModel : IXmlOnSerializing, IXmlOnDeserialized
    {
        public int SerializingCalls;
        public int DeserializedCalls;

        public void OnSerializing() => SerializingCalls++;

        public void OnDeserialized() => DeserializedCalls++;

        [DefaultValue(42)]
        public int ExplicitDefault { get; set; } = 42;

        public int PlainDefault { get; set; }
        public int? NullableVal { get; set; }
        public int Suppressed { get; set; } = 7;

        [XmlAttribute("AttrCount")]
        public int AttrCount { get; set; }

        [XmlElement("Label", typeof(string))]
        [XmlElement("Code", typeof(int))]
        public object? Choice { get; set; }
    }

    public sealed class UnicodeMemberModel : IXmlOnDeserialized
    {
        public void OnDeserialized() => Touched = true;

        [XmlIgnore]
        public bool Touched { get; set; }

        [XmlElement("Café")]
        public int Cafe { get; set; }

        [XmlAttribute("Ärger")]
        public int Aerger { get; set; }

        public int Plain { get; set; }
    }

    public sealed class IgnorePolicyModel : IXmlOnDeserialized
    {
        public void OnDeserialized() { }

        [XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)]
        public int WriteIgnored { get; set; }

        [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
        public int ReadIgnored { get; set; }

        [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
        public int ZeroIgnored { get; set; }

        [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
        public int? NullIgnored { get; set; }

        [XmlAttribute("AttrZeroIgnored")]
        [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
        public int AttrZeroIgnored { get; set; }

        [XmlAttribute("AttrNullIgnored")]
        [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
        public int? AttrNullIgnored { get; set; }
    }

    public sealed class NonNullSlotModel : IXmlOnDeserialized
    {
        public void OnDeserialized() { }

        [XmlRequired]
        public int RequiredVal { get; set; }

        [XmlRequired]
        public int? RequiredNullable { get; set; }

        [XmlAttribute("RequiredNullableAttr")]
        [XmlRequired]
        public int? RequiredNullableAttr { get; set; }
    }

    private static RichScalarDerived CreateRichSample() => new()
    {
        AttrInt = -42,
        AttrBool = true,
        AttrDouble = 3.25,
        AttrOptInt = 99,
        AttrGuid = Guid.Parse("12345678-9abc-def0-1234-56789abcdef0"),
        B = true,
        U8 = 250,
        I8 = -120,
        I16 = -32000,
        U16 = 65000,
        I32 = -123456789,
        U32 = 3456789012U,
        I64 = -987654321012345L,
        U64 = 18446744073709551610UL,
        F32 = -1.5f,
        F64 = double.PositiveInfinity,
        Dec = 1234567890.123456m,
        Id = Guid.Parse("abcdef01-2345-6789-abcd-ef0123456789"),
        When = new DateTime(2026, 4, 15, 13, 45, 30, DateTimeKind.Utc),
        Offset = new DateTimeOffset(2026, 4, 15, 13, 45, 30, TimeSpan.FromHours(-5)),
        Span = TimeSpan.FromMinutes(95) + TimeSpan.FromMilliseconds(250),
        OptI32 = 0,
        OptBool = null,
        OptDec = -0.05m,
        OptWhen = null,
        OptGuid = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"),
        Note = "polymorphic-general-path"
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PolymorphicAll16ScalarsAndAttributes_RoundTripViaUtf8AndString(bool indented)
    {
        var opts = new XmlSerializerOptions { WriteIndented = indented };
        RichScalarBase sample = CreateRichSample();

        byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(sample, opts);
        string xml = XmlSerializer.Serialize(sample, opts);
        Assert.Equal(xml, Encoding.UTF8.GetString(utf8));

        // Round-trip via XmlByteReader (UTF-8 lookup + UTF-8 scalar peek) and StandardXmlReader (string)
        RichScalarBase? fromBytes = XmlSerializer.Deserialize<RichScalarBase>(utf8.AsSpan(), opts);
        RichScalarBase? fromText = XmlSerializer.Deserialize<RichScalarBase>(xml, opts);

        foreach (RichScalarBase? actual in new[] { fromBytes, fromText })
        {
            var d = Assert.IsType<RichScalarDerived>(actual);
            var expected = (RichScalarDerived)sample;
            Assert.Equal(expected.AttrInt, d.AttrInt);
            Assert.Equal(expected.AttrBool, d.AttrBool);
            Assert.Equal(expected.AttrDouble, d.AttrDouble);
            Assert.Equal(expected.AttrOptInt, d.AttrOptInt);
            Assert.Equal(expected.AttrGuid, d.AttrGuid);
            Assert.Equal(expected.B, d.B);
            Assert.Equal(expected.U8, d.U8);
            Assert.Equal(expected.I8, d.I8);
            Assert.Equal(expected.I16, d.I16);
            Assert.Equal(expected.U16, d.U16);
            Assert.Equal(expected.I32, d.I32);
            Assert.Equal(expected.U32, d.U32);
            Assert.Equal(expected.I64, d.I64);
            Assert.Equal(expected.U64, d.U64);
            Assert.Equal(expected.F32, d.F32);
            Assert.Equal(expected.F64, d.F64);
            Assert.Equal(expected.Dec, d.Dec);
            Assert.Equal(expected.Id, d.Id);
            Assert.Equal(expected.When, d.When);
            Assert.Equal(expected.Offset, d.Offset);
            Assert.Equal(expected.Span, d.Span);
            Assert.Equal(expected.OptI32, d.OptI32);
            Assert.Equal(expected.OptBool, d.OptBool);
            Assert.Equal(expected.OptDec, d.OptDec);
            Assert.Equal(expected.OptWhen, d.OptWhen);
            Assert.Equal(expected.OptGuid, d.OptGuid);
            Assert.Equal(expected.Note, d.Note);
        }
    }

    [Fact]
    public void DataContractIsReferenceExtensibleAndDateTimeOffsetConverter_PreservesWireFormatAndGraph()
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();
        var root = new ExtendedRefNode
        {
            Id = 101,
            Sequence = 9001L,
            Amount = 49.95m,
            Active = true,
            Ratio = 0.75,
            CreatedUtc = new DateTime(2026, 3, 20, 10, 0, 0, DateTimeKind.Utc),
            RecordedAt = new DateTimeOffset(2026, 3, 20, 10, 0, 0, TimeSpan.FromHours(2)),
            Duration = TimeSpan.FromSeconds(125),
            OptionalCode = 7,
            CorrelationId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            Flags = 512,
        };
        var peer = new RefNode
        {
            Id = 202,
            Sequence = 9002L,
            Amount = 10.00m,
            Active = false,
            Ratio = -0.25,
            CreatedUtc = new DateTime(2026, 3, 21, 11, 0, 0, DateTimeKind.Utc),
            RecordedAt = new DateTimeOffset(2026, 3, 21, 11, 0, 0, TimeSpan.FromHours(-4)),
            Duration = TimeSpan.FromMinutes(3),
            OptionalCode = null,
            Peer = root
        };
        root.Peer = peer;

        byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes<RefNode>(root, opts);
        string xml = Encoding.UTF8.GetString(utf8);

        // DateTimeOffset MUST use DataContractDateTimeOffsetConverter (composite <DateTime>/<OffsetMinutes>), not ISO-8601 scalar!
        Assert.Contains("OffsetMinutes", xml, StringComparison.Ordinal);

        RefNode? rt = XmlSerializer.Deserialize<RefNode>(utf8.AsSpan(), opts);
        var ext = Assert.IsType<ExtendedRefNode>(rt);
        Assert.Equal(101, ext.Id);
        Assert.Equal(9001L, ext.Sequence);
        Assert.Equal(49.95m, ext.Amount);
        Assert.True(ext.Active);
        Assert.Equal(0.75, ext.Ratio);
        Assert.Equal(root.CreatedUtc, ext.CreatedUtc);
        Assert.Equal(root.RecordedAt, ext.RecordedAt);
        Assert.Equal(root.Duration, ext.Duration);
        Assert.Equal(7, ext.OptionalCode);
        Assert.Equal(root.CorrelationId, ext.CorrelationId);
        Assert.Equal((ushort)512, ext.Flags);

        Assert.NotNull(ext.Peer);
        Assert.Equal(202, ext.Peer!.Id);
        Assert.Null(ext.Peer.OptionalCode);
        Assert.Equal(peer.RecordedAt, ext.Peer.RecordedAt);
        Assert.Same(ext, ext.Peer.Peer);
    }

    [Fact]
    public void CallbacksShouldSerializeExplicitDefaultAndXmlChoice_PreserveExactSemantics()
    {
        var resolver = new ReflectionXmlTypeInfoResolver();
        var opts = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
            TypeInfoResolver = resolver.WithAddedModifier(info =>
            {
                if (info.Type != typeof(CallbackAndDefaultModel)) return info;
                var updated = info.Properties.Select(p =>
                    string.Equals(p.Name, nameof(CallbackAndDefaultModel.Suppressed), StringComparison.Ordinal)
                        ? new XmlPropertyInfo(p.Name, p.PropertyType, p.Get, p.Set, p.Kind, p.NamespaceUri, p.IsRequired, p.Order,
                            static (owner, _) => ((CallbackAndDefaultModel)owner).Suppressed != 7)
                          { ClrProperty = p.ClrProperty }
                        : p);
                return new XmlTypeInfo(info.Type, info.RootName.Name, info.CreateObject, updated, info.RootName.Namespace,
                    info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized);
            })
        };
        var model = new CallbackAndDefaultModel
        {
            ExplicitDefault = 42, // equals [DefaultValue(42)] -> MUST be omitted
            PlainDefault = 0,     // equals default(int) -> omitted
            NullableVal = 0,      // non-null Nullable<int> == 0 -> MUST NOT be omitted under WhenWritingDefault
            Suppressed = 7,       // ShouldSerialize returns false -> omitted
            AttrCount = 5,
            Choice = 123
        };

        byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(model, opts);
        string xml = Encoding.UTF8.GetString(utf8);
        Assert.Equal(1, model.SerializingCalls);
        Assert.DoesNotContain("ExplicitDefault", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("PlainDefault", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("Suppressed", xml, StringComparison.Ordinal);
        Assert.Contains("<NullableVal>0</NullableVal>", xml, StringComparison.Ordinal);
        Assert.Contains("AttrCount=\"5\"", xml, StringComparison.Ordinal);
        Assert.Contains("<Code>123</Code>", xml, StringComparison.Ordinal);

        CallbackAndDefaultModel? rt = XmlSerializer.Deserialize<CallbackAndDefaultModel>(utf8.AsSpan(), opts);
        Assert.NotNull(rt);
        Assert.Equal(1, rt!.DeserializedCalls);
        Assert.Equal(0, rt.NullableVal);
        Assert.Equal(5, rt.AttrCount);
        Assert.Equal(123, rt.Choice);
    }

    [Fact]
    public void CaseInsensitiveAsciiAndUnicodeUtf8Lookup_MatchesGeneralPath()
    {
        var opts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        byte[] xml = Encoding.UTF8.GetBytes("<UnicodeMemberModel ärger=\"19\"><café>77</café><pLaIn>88</pLaIn></UnicodeMemberModel>");

        UnicodeMemberModel? result = XmlSerializer.Deserialize<UnicodeMemberModel>(xml.AsSpan(), opts);
        Assert.NotNull(result);
        Assert.True(result!.Touched);
        Assert.Equal(77, result.Cafe);
        Assert.Equal(19, result.Aerger);
        Assert.Equal(88, result.Plain);
    }

    [Fact]
    public void DefaultElementNamespaceOverride_MatchesUnqualifiedMembersAndRejectsEmptyNs()
    {
        var opts = new XmlSerializerOptions();
        var rootOverride = new XmlRootOverride("UnicodeMemberModel", "urn:override-ns") { DefaultElementNamespace = "urn:override-ns" };
        const string validXmlStr = "<UnicodeMemberModel xmlns=\"urn:override-ns\"><Plain>55</Plain></UnicodeMemberModel>";
        byte[] validXml = Encoding.UTF8.GetBytes(validXmlStr);

        UnicodeMemberModel? okStr = XmlSerializer.Deserialize<UnicodeMemberModel>(validXmlStr, rootOverride, opts);
        Assert.NotNull(okStr);
        Assert.Equal(55, okStr!.Plain);

        using (var byteReader = new Internal.Reader.XmlByteReader(validXml, validXml.Length, opts, normalizeParserFailures: true, validatedUtf8: true))
        {
            UnicodeMemberModel? okBytes = XmlSerializer.Deserialize<UnicodeMemberModel>(byteReader, rootOverride, opts);
            Assert.NotNull(okBytes);
            Assert.Equal(55, okBytes!.Plain);
        }

        var strictOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        const string emptyNsChildStr = "<UnicodeMemberModel xmlns=\"urn:override-ns\"><Plain xmlns=\"\">55</Plain></UnicodeMemberModel>";
        byte[] emptyNsChild = Encoding.UTF8.GetBytes(emptyNsChildStr);
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<UnicodeMemberModel>(emptyNsChildStr, rootOverride, strictOpts));
        using (var byteReader = new Internal.Reader.XmlByteReader(emptyNsChild, emptyNsChild.Length, strictOpts, normalizeParserFailures: true, validatedUtf8: true))
        {
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<UnicodeMemberModel>(byteReader, rootOverride, strictOpts));
        }
    }

    [Fact]
    public void Utf8ScalarPeekFallbacks_EntitiesCommentsCdataWhitespaceAndNil()
    {
        var opts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        // Mix of entity-escaped attributes, whitespace-padded elements, comments, CDATA, and xsi:nil="false"/"true"
        byte[] xml = Encoding.UTF8.GetBytes(
            """
            <RichScalarBase xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                            xsi:type="RichScalarDerived"
                            AttrInt="&#x2D;12"
                            AttrBool="  1  "
                            AttrOptInt=" 34 "
                            AttrGuid="123456789abcdef0123456789abcdef0">
              <I32>  42<!-- comment -->  </I32>
              <I64><![CDATA[ 999 ]]></I64>
              <U16>&#x31;23</U16>
              <OptI32 xsi:nil="false">7</OptI32>
              <OptBool xsi:nil="true" />
              <OptDec xsi:nil="true">   </OptDec>
              <Id>{12345678-9abc-def0-1234-56789abcdef0}</Id>
              <F64>  -0  </F64>
            </RichScalarBase>
            """);

        RichScalarBase? result = XmlSerializer.Deserialize<RichScalarBase>(xml.AsSpan(), opts);
        var d = Assert.IsType<RichScalarDerived>(result);
        Assert.Equal(-12, d.AttrInt);
        Assert.True(d.AttrBool);
        Assert.Equal(34, d.AttrOptInt);
        Assert.Equal(Guid.Parse("12345678-9abc-def0-1234-56789abcdef0"), d.AttrGuid);
        Assert.Equal(42, d.I32);
        Assert.Equal(999L, d.I64);
        Assert.Equal((ushort)123, d.U16);
        Assert.Equal(7, d.OptI32);
        Assert.Null(d.OptBool);
        Assert.Null(d.OptDec);
        Assert.Equal(Guid.Parse("12345678-9abc-def0-1234-56789abcdef0"), d.Id);
        Assert.True(double.IsNegative(d.F64) && d.F64 == 0d);
    }

    [Fact]
    public void ErrorSemantics_InvalidFormatNilOnNonNullableEmptyNullableUnmappedAndDuplicates()
    {
        var opts = new XmlSerializerOptions
        {
            UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
            UseXsiTypeDiscriminator = true
        };

        // Unsigned leading '+' rejects
        byte[] plusUint = Encoding.UTF8.GetBytes(
            "<RichScalarBase xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"RichScalarDerived\"><U32>+5</U32></RichScalarBase>");
        Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<RichScalarBase>(plusUint.AsSpan(), opts));

        // Empty non-nil nullable throws FormatException
        byte[] emptyNullable = Encoding.UTF8.GetBytes(
            "<RichScalarBase xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"RichScalarDerived\"><OptI32 /></RichScalarBase>");
        Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<RichScalarBase>(emptyNullable.AsSpan(), opts));

        // xsi:nil="true" on non-nullable value type throws XmlProcessingException
        byte[] nilOnInt = Encoding.UTF8.GetBytes(
            "<RichScalarBase xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"RichScalarDerived\"><I32 xsi:nil=\"true\" /></RichScalarBase>");
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<RichScalarBase>(nilOnInt.AsSpan(), opts));

        // Unmapped attribute on scalar element throws XmlProcessingException under Disallow
        byte[] extraAttrOnScalar = Encoding.UTF8.GetBytes(
            "<RichScalarBase xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"RichScalarDerived\"><I32 extra=\"1\">10</I32></RichScalarBase>");
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<RichScalarBase>(extraAttrOnScalar.AsSpan(), opts));

        // Duplicate element throws XmlProcessingException
        byte[] duplicateElem = Encoding.UTF8.GetBytes(
            "<RichScalarBase xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"RichScalarDerived\"><I32>1</I32><I32>2</I32></RichScalarBase>");
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<RichScalarBase>(duplicateElem.AsSpan(), opts));
    }

    [Fact]
    public void IgnoreConditionsAndRequiredNullableValidation_MatchGeneralPath()
    {
        var opts = new XmlSerializerOptions();
        var model = new IgnorePolicyModel
        {
            WriteIgnored = 11,
            ReadIgnored = 22,
            ZeroIgnored = 0,
            NullIgnored = null,
            AttrZeroIgnored = 0,
            AttrNullIgnored = null
        };

        string xml = XmlSerializer.Serialize(model, opts);
        Assert.DoesNotContain("WriteIgnored", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("ZeroIgnored", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("NullIgnored", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("AttrZeroIgnored", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("AttrNullIgnored", xml, StringComparison.Ordinal);
        Assert.Contains("<ReadIgnored>22</ReadIgnored>", xml, StringComparison.Ordinal);

        // Read ignores ReadIgnored even when present
        byte[] input = Encoding.UTF8.GetBytes("<IgnorePolicyModel AttrZeroIgnored=\"9\"><ReadIgnored>99</ReadIgnored><WriteIgnored>5</WriteIgnored></IgnorePolicyModel>");
        IgnorePolicyModel? rt = XmlSerializer.Deserialize<IgnorePolicyModel>(input.AsSpan(), opts);
        Assert.NotNull(rt);
        Assert.Equal(0, rt!.ReadIgnored);
        Assert.Equal(5, rt.WriteIgnored);
        Assert.Equal(9, rt.AttrZeroIgnored);

        // Required null attribute throws on write; required nullable element writes xsi:nil="true"
        var badAttr = new NonNullSlotModel { RequiredVal = 1, RequiredNullable = null, RequiredNullableAttr = null };
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(badAttr, opts));

        var okReq = new NonNullSlotModel { RequiredVal = 1, RequiredNullable = null, RequiredNullableAttr = 3 };
        string reqXml = XmlSerializer.Serialize(okReq, opts);
        Assert.Contains("RequiredNullableAttr=\"3\"", reqXml, StringComparison.Ordinal);
        Assert.Contains("RequiredNullable", reqXml, StringComparison.Ordinal);
        Assert.Contains("xsi:nil=\"true\"", reqXml, StringComparison.Ordinal);
    }

    [DataContract(Namespace = "urn:vauto")]
    public class VirtualAutoBase
    {
        [DataMember] public virtual int? Count { get; set; }
        [DataMember] public virtual int Score { get; set; }
    }

    [DataContract(Namespace = "urn:vauto")]
    public sealed class VirtualAutoDerived : VirtualAutoBase
    {
        public int GetterCalls { get; private set; }
        public bool ThrowOnGet { get; set; }
        public bool ThrowOnSet { get; set; }
        private int _score;

        public override int? Count
        {
            get
            {
                GetterCalls++;
                return null;
            }
            set { }
        }

        public override int Score
        {
            get
            {
                if (ThrowOnGet) throw new InvalidOperationException("boom-get");
                return _score;
            }
            set
            {
                if (ThrowOnSet) throw new InvalidOperationException("boom-set");
                _score = value;
            }
        }
    }

    public sealed class SpaceAttrModel
    {
        [XmlAttribute("space")] public int Space { get; set; }
    }

    public sealed class WideNamespaceHashModel : IXmlOnDeserialized
    {
        public bool Touched { get; private set; }
        public void OnDeserialized() => Touched = true;

        [XmlElement("Dup", Namespace = "urn:ns:a")] public int DupA { get; set; }
        [XmlElement("Dup", Namespace = "urn:ns:b")] public int DupB { get; set; }
        [XmlElement("P1", Namespace = "urn:ns:a")] public int P1 { get; set; }
        [XmlElement("P2", Namespace = "urn:ns:a")] public int P2 { get; set; }
        [XmlElement("P3", Namespace = "urn:ns:a")] public int P3 { get; set; }
        [XmlElement("P4", Namespace = "urn:ns:a")] public int P4 { get; set; }
        [XmlElement("P5", Namespace = "urn:ns:a")] public int P5 { get; set; }
        [XmlElement("P6", Namespace = "urn:ns:a")] public int P6 { get; set; }
        [XmlElement("P7", Namespace = "urn:ns:a")] public int P7 { get; set; }
        [XmlElement("P8", Namespace = "urn:ns:a")] public int P8 { get; set; }
        [XmlElement("P9", Namespace = "urn:ns:a")] public int P9 { get; set; }
        [XmlElement("P10", Namespace = "urn:ns:a")] public int P10 { get; set; }
        [XmlElement("P11", Namespace = "urn:ns:a")] public int P11 { get; set; }
        [XmlElement("P12", Namespace = "urn:ns:a")] public int P12 { get; set; }
        [XmlElement("P13", Namespace = "urn:ns:a")] public int P13 { get; set; }
    }

    [Fact]
    public void VirtualAutoPropertyOverrides_WithNamespaceSpaceClone_AndPrefixedHashBuckets_PreserveContracts()
    {
        // 1. Overridden virtual auto-property on DataContract hierarchy preserves TargetInvocationException
        //    and invokes overridden getter only once even when options.Namespaces is populated.
        XmlSerializerOptions dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        dcOpts.Namespaces = new XmlSerializerNamespaces();
        dcOpts.Namespaces.Add("v", "urn:vauto");
        var derived = new VirtualAutoDerived { Score = 5 };
        string xml = XmlSerializer.Serialize(derived, dcOpts);
        Assert.Equal(1, derived.GetterCalls);
        Assert.Contains("Score", xml, StringComparison.Ordinal);

        derived.ThrowOnGet = true;
        var getEx = Assert.Throws<System.Reflection.TargetInvocationException>(() => XmlSerializer.Serialize(derived, dcOpts));
        Assert.IsType<InvalidOperationException>(getEx.InnerException);

        // 2. XmlPropertyInfo.WithNamespace("http://www.w3.org/XML/1998/namespace") on a cached "space" attribute
        //    must NOT inherit a pre-cached TypedScalarSlot from the empty-namespace source property.
        var spaceTypeInfo = CoreXml.Serialization.Metadata.ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(SpaceAttrModel))!;
        var srcInfo = spaceTypeInfo.Properties.Single(p => string.Equals(p.Name, "space", StringComparison.Ordinal));
        Assert.NotNull(srcInfo.GetOrCreateTypedScalarSlot());
        var xmlSpaceClone = srcInfo.WithNamespace("http://www.w3.org/XML/1998/namespace");
        Assert.Null(xmlSpaceClone.GetOrCreateTypedScalarSlot());

        // 3. Prefixed scalar elements, close-tag whitespace, mismatched close prefix, and >12-element
        //    same-local-name different-namespace hash-bucket probing.
        byte[] prefixedBucketXml = Encoding.UTF8.GetBytes(
            "<WideNamespaceHashModel xmlns:a=\"urn:ns:a\" xmlns:b=\"urn:ns:b\">" +
            "<a:Dup>11</a:Dup  \t\n>" +
            "<b:Dup>22</b:Dup>" +
            "<a:P13>130</a:P13>" +
            "</WideNamespaceHashModel>");
        var wide = XmlSerializer.Deserialize<WideNamespaceHashModel>(prefixedBucketXml.AsSpan(), new XmlSerializerOptions());
        Assert.NotNull(wide);
        Assert.True(wide!.Touched);
        Assert.Equal(11, wide.DupA);
        Assert.Equal(22, wide.DupB);
        Assert.Equal(130, wide.P13);

        byte[] mismatchedPrefixClose = Encoding.UTF8.GetBytes(
            "<WideNamespaceHashModel xmlns:a=\"urn:ns:a\" xmlns:b=\"urn:ns:b\"><a:Dup>11</b:Dup></WideNamespaceHashModel>");
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<WideNamespaceHashModel>(mismatchedPrefixClose.AsSpan(), new XmlSerializerOptions()));
    }
}
