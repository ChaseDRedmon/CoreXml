using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;

namespace CoreXml.Tests;

public sealed class FastPathAllScalarsTests
{
    private sealed class UnusedSentinel;

    private sealed class UnusedSentinelConverter : XmlConverter<UnusedSentinel>
    {
        public override UnusedSentinel? Read(CoreXmlReader reader, XmlSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(CoreXmlWriter writer, UnusedSentinel value, XmlSerializerOptions options) =>
            throw new NotSupportedException();
    }

    private static XmlSerializerOptions CreateGeneralOracleOptions(XmlIgnoreCondition ignoreCondition = XmlIgnoreCondition.Never)
    {
        var options = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = ignoreCondition,
        };
        options.Converters.Add(new UnusedSentinelConverter());
        options.MakeReadOnly();
        return options;
    }

    [Flags]
    public enum ExtendedAccessFlags
    {
        None = 0,
        [XmlEnum("read")]
        Read = 1,
        [XmlEnum("write")]
        Write = 2,
        [XmlEnum("α&β")]
        UnicodeEscaped = 4,
        [XmlEnum("read-write")]
        ReadWrite = Read | Write,
    }

    [Flags]
    public enum FlagsWithoutZeroMember
    {
        Alpha = 1,
        Beta = 2,
    }

    [DataContract]
    public enum DcOrderState
    {
        [EnumMember(Value = "pending-review")]
        Pending = 0,

        [EnumMember(Value = "approved&ready")]
        Approved = 1,

        [EnumMember]
        Shipped = 2,

        Excluded = 99,
    }

    [DataContract]
    [Flags]
    public enum DcFeatureFlags : uint
    {
        [EnumMember(Value = "none")]
        None = 0,

        [EnumMember(Value = "audit")]
        Audit = 1,

        [EnumMember(Value = "encrypt")]
        Encrypt = 2,

        [EnumMember(Value = "compress")]
        Compress = 4,

        [EnumMember(Value = "secure-bundle")]
        SecureBundle = Audit | Encrypt,
    }

    public enum PlainNonDataContractEnum
    {
        First = 0,
        Second = 1,
    }

    public sealed class AllExpandedScalarsEnvelope
    {
        [XmlAttribute("ch")]
        public char AttrChar { get; set; }

        [XmlAttribute("half")]
        public Half AttrHalf { get; set; }

        [XmlAttribute("i128")]
        public Int128 AttrInt128 { get; set; }

        [XmlAttribute("u128")]
        public UInt128 AttrUInt128 { get; set; }

        [XmlAttribute("date")]
        public DateOnly AttrDate { get; set; }

        [XmlAttribute("time")]
        public TimeOnly AttrTime { get; set; }

        [XmlAttribute("hex")]
        public XmlHexBinary AttrHex { get; set; }

        [XmlAttribute("mem")]
        public Memory<byte> AttrMem { get; set; }

        [XmlAttribute("rom")]
        public ReadOnlyMemory<byte> AttrRom { get; set; }

        [XmlAttribute("uri")]
        public Uri? AttrUri { get; set; }

        [XmlAttribute("ver")]
        public Version? AttrVersion { get; set; }

        [XmlAttribute("flags")]
        public ExtendedAccessFlags AttrFlags { get; set; }

        [XmlAttribute("nch")]
        public char? NullableAttrChar { get; set; }

        [XmlAttribute("ntime")]
        public TimeOnly? NullableAttrTime { get; set; }

        [XmlAttribute("nflags")]
        public ExtendedAccessFlags? NullableAttrFlags { get; set; }

        public char ElemChar { get; set; }
        public Half ElemHalf { get; set; }
        public Half ElemHalfPosInf { get; set; }
        public Half ElemHalfNegInf { get; set; }
        public Half ElemHalfNaN { get; set; }
        public Half ElemHalfNegZero { get; set; }
        public Int128 ElemInt128 { get; set; }
        public UInt128 ElemUInt128 { get; set; }
        public DateOnly ElemDate { get; set; }
        public TimeOnly ElemTime { get; set; }
        public XmlHexBinary ElemHex { get; set; }
        public XmlHexBinary ElemHexEmpty { get; set; }
        public Memory<byte> ElemMem { get; set; }
        public Memory<byte> ElemMemEmptyArray { get; set; } = new(Array.Empty<byte>());
        public Memory<byte> ElemMemDefault { get; set; }
        public ReadOnlyMemory<byte> ElemRom { get; set; }
        public Uri? ElemUri { get; set; }
        public Uri? ElemUriEmpty { get; set; }
        public Uri? ElemUriNil { get; set; }
        public Version? ElemVersion { get; set; }
        public Version? ElemVersionNil { get; set; }
        public ExtendedAccessFlags ElemFlagsComposite { get; set; }
        public ExtendedAccessFlags ElemFlagsExact { get; set; }
        public FlagsWithoutZeroMember ElemFlagsZeroNoMember { get; set; }

        public char? NullableCharPresent { get; set; }
        public char? NullableCharNil { get; set; }
        public Half? NullableHalfPresent { get; set; }
        public Int128? NullableInt128Nil { get; set; }
        public UInt128? NullableUInt128Present { get; set; }
        public DateOnly? NullableDatePresent { get; set; }
        public TimeOnly? NullableTimeNil { get; set; }
        public XmlHexBinary? NullableHexPresent { get; set; }
        public Memory<byte>? NullableMemPresent { get; set; }
        public ReadOnlyMemory<byte>? NullableRomNil { get; set; }
        public ExtendedAccessFlags? NullableFlagsPresent { get; set; }
        public ExtendedAccessFlags? NullableFlagsNil { get; set; }

        public Half[]? HalfArray { get; set; }
        public List<DateOnly>? DateList { get; set; }
        public Uri?[]? UriArray { get; set; }
        public List<Version?>? VersionList { get; set; }
        public ExtendedAccessFlags[]? FlagsArray { get; set; }
        public List<XmlHexBinary>? HexList { get; set; }
        public Memory<byte>[]? MemArray { get; set; }
        public List<TimeOnly?>? NullableTimeList { get; set; }

        [XmlElement("UnwrappedUri", IsUnwrapped = true)]
        public List<Uri?>? UnwrappedUris { get; set; }

        [XmlElement("UnwrappedFlag", IsUnwrapped = true)]
        public ExtendedAccessFlags[]? UnwrappedFlags { get; set; }
    }

    private static AllExpandedScalarsEnvelope CreateSampleEnvelope() => new()
    {
        AttrChar = 'Ω',
        AttrHalf = (Half)3.5f,
        AttrInt128 = ((Int128)(-1) << 100) + 12345,
        AttrUInt128 = ((UInt128)1 << 110) + 67890,
        AttrDate = new DateOnly(2026, 12, 23),
        AttrTime = new TimeOnly(14, 35, 59, 123, 456),
        AttrHex = new XmlHexBinary("DEADBEEF"u8.ToArray()),
        AttrMem = new Memory<byte>([1, 2, 3, 4, 5]),
        AttrRom = new ReadOnlyMemory<byte>([9, 8, 7]),
        AttrUri = new Uri("https://example.test/api?a=1&b=2", UriKind.Absolute),
        AttrVersion = new Version(10, 2, 3, 4),
        AttrFlags = ExtendedAccessFlags.Read | ExtendedAccessFlags.UnicodeEscaped,
        NullableAttrChar = 'Z',
        NullableAttrTime = new TimeOnly(9, 15, 0),
        NullableAttrFlags = ExtendedAccessFlags.ReadWrite,

        ElemChar = '\u2603',
        ElemHalf = (Half)(-12.25f),
        ElemHalfPosInf = Half.PositiveInfinity,
        ElemHalfNegInf = Half.NegativeInfinity,
        ElemHalfNaN = Half.NaN,
        ElemHalfNegZero = Half.NegativeZero,
        ElemInt128 = Int128.MinValue + 7,
        ElemUInt128 = UInt128.MaxValue - 7,
        ElemDate = new DateOnly(1999, 1, 31),
        ElemTime = new TimeOnly(23, 59, 59, 999, 999),
        ElemHex = new XmlHexBinary(new byte[] { 0x00, 0xAB, 0xCD, 0xEF }),
        ElemHexEmpty = new XmlHexBinary(Array.Empty<byte>()),
        ElemMem = new Memory<byte>([10, 20, 30, 40]),
        ElemMemEmptyArray = new Memory<byte>(Array.Empty<byte>()),
        ElemMemDefault = default,
        ElemRom = new ReadOnlyMemory<byte>([99, 100, 101]),
        ElemUri = new Uri("/relative/path?x=1&y=two", UriKind.Relative),
        ElemUriEmpty = new Uri(string.Empty, UriKind.Relative),
        ElemUriNil = null,
        ElemVersion = new Version(1, 0),
        ElemVersionNil = null,
        ElemFlagsComposite = ExtendedAccessFlags.Write | ExtendedAccessFlags.UnicodeEscaped,
        ElemFlagsExact = ExtendedAccessFlags.ReadWrite,
        ElemFlagsZeroNoMember = default,

        NullableCharPresent = 'A',
        NullableCharNil = null,
        NullableHalfPresent = (Half)1.25f,
        NullableInt128Nil = null,
        NullableUInt128Present = (UInt128)42,
        NullableDatePresent = new DateOnly(2025, 6, 15),
        NullableTimeNil = null,
        NullableHexPresent = new XmlHexBinary(new byte[] { 0xCA, 0xFE }),
        NullableMemPresent = new Memory<byte>([7, 7, 7]),
        NullableRomNil = null,
        NullableFlagsPresent = ExtendedAccessFlags.UnicodeEscaped,
        NullableFlagsNil = null,

        HalfArray = [(Half)0.5f, Half.PositiveInfinity, Half.NegativeInfinity],
        DateList = [new DateOnly(2020, 2, 29), new DateOnly(2026, 1, 1)],
        UriArray = [new Uri("urn:corexml:test", UriKind.Absolute), null, new Uri("rel/item", UriKind.Relative)],
        VersionList = [new Version(2, 1, 0), null, new Version(3, 4)],
        FlagsArray = [ExtendedAccessFlags.None, ExtendedAccessFlags.Read | ExtendedAccessFlags.Write, ExtendedAccessFlags.Read | ExtendedAccessFlags.UnicodeEscaped],
        HexList = [new XmlHexBinary(new byte[] { 0x01, 0x02 }), new XmlHexBinary(Array.Empty<byte>())],
        MemArray = [new Memory<byte>([11, 22]), new Memory<byte>(Array.Empty<byte>())],
        NullableTimeList = [new TimeOnly(0, 0, 0), null, new TimeOnly(12, 30, 45)],
        UnwrappedUris = [new Uri("urn:one", UriKind.Absolute), new Uri("two&three", UriKind.Relative)],
        UnwrappedFlags = [ExtendedAccessFlags.Read, ExtendedAccessFlags.Write | ExtendedAccessFlags.UnicodeEscaped],
    };

    [Theory]
    [InlineData(XmlIgnoreCondition.Never)]
    [InlineData(XmlIgnoreCondition.WhenWritingNull)]
    [InlineData(XmlIgnoreCondition.WhenWritingDefault)]
    public void AllExpandedScalars_FastWriteAndFastRead_MatchGeneralPath_AcrossInterpretedAndCompiledPasses(XmlIgnoreCondition ignoreCondition)
    {
        var fastOptions = new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition };
        fastOptions.MakeReadOnly();
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions(ignoreCondition);

        AllExpandedScalarsEnvelope sample = CreateSampleEnvelope();
        string expectedXml = XmlSerializer.Serialize(sample, oracleOptions);

        // Run 4 iterations so hits 1-2 test Interpreted and hits 3-4 test DynamicMethod Compiled!
        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(sample, typeof(AllExpandedScalarsEnvelope), fastOptions, rootInfo: null, out byte[]? utf8));
            Assert.NotNull(utf8);
            Assert.Equal(expectedXml, Encoding.UTF8.GetString(utf8));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8, typeof(AllExpandedScalarsEnvelope), fastOptions, rootInfo: null, out object? parsedObj));
            var parsed = Assert.IsType<AllExpandedScalarsEnvelope>(parsedObj);
            AssertEnvelopeEqual(sample, parsed, ignoreCondition);

            // Also verify CoreXmlWriter and CoreXmlReader fast paths.
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastOptions.CreateCandidateWriter(cwStream))
            {
                Assert.True(ReflectionFastWrite.TrySerializeToCoreWriter(cw, sample, typeof(AllExpandedScalarsEnvelope), fastOptions, rootInfo: null));
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            Assert.Equal(expectedXml, cwXml);

            using var cr = fastOptions.CreateReader(new StringReader(cwXml));
            Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(AllExpandedScalarsEnvelope), fastOptions, rootInfo: null, out object? coreParsedObj));
            var coreParsed = Assert.IsType<AllExpandedScalarsEnvelope>(coreParsedObj);
            AssertEnvelopeEqual(sample, coreParsed, ignoreCondition);
        }

        if (ignoreCondition == XmlIgnoreCondition.WhenWritingDefault)
        {
            // default(Memory<byte>) must be omitted under WhenWritingDefault, while new Memory<byte>(Array.Empty<byte>()) is NOT default(Memory<byte>) and is emitted!
            Assert.DoesNotContain("<ElemMemDefault", expectedXml, StringComparison.Ordinal);
            Assert.Contains("<ElemMemEmptyArray />", expectedXml, StringComparison.Ordinal);
        }
    }

    private static void AssertEnvelopeEqual(AllExpandedScalarsEnvelope expected, AllExpandedScalarsEnvelope actual, XmlIgnoreCondition ignoreCondition)
    {
        Assert.Equal(expected.AttrChar, actual.AttrChar);
        Assert.Equal(expected.AttrHalf, actual.AttrHalf);
        Assert.Equal(expected.AttrInt128, actual.AttrInt128);
        Assert.Equal(expected.AttrUInt128, actual.AttrUInt128);
        Assert.Equal(expected.AttrDate, actual.AttrDate);
        Assert.Equal(expected.AttrTime, actual.AttrTime);
        Assert.Equal(expected.AttrHex, actual.AttrHex);
        Assert.Equal(expected.AttrMem.ToArray(), actual.AttrMem.ToArray());
        Assert.Equal(expected.AttrRom.ToArray(), actual.AttrRom.ToArray());
        Assert.Equal(expected.AttrUri, actual.AttrUri);
        Assert.Equal(expected.AttrVersion, actual.AttrVersion);
        Assert.Equal(expected.AttrFlags, actual.AttrFlags);
        Assert.Equal(expected.NullableAttrChar, actual.NullableAttrChar);
        Assert.Equal(expected.NullableAttrTime, actual.NullableAttrTime);
        Assert.Equal(expected.NullableAttrFlags, actual.NullableAttrFlags);

        Assert.Equal(expected.ElemChar, actual.ElemChar);
        Assert.Equal(expected.ElemHalf, actual.ElemHalf);
        Assert.True(Half.IsPositiveInfinity(actual.ElemHalfPosInf));
        Assert.True(Half.IsNegativeInfinity(actual.ElemHalfNegInf));
        Assert.True(Half.IsNaN(actual.ElemHalfNaN));
        Assert.Equal(Half.Zero, actual.ElemHalfNegZero);
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Assert.True(Half.IsNegative(actual.ElemHalfNegZero));
        Assert.Equal(expected.ElemInt128, actual.ElemInt128);
        Assert.Equal(expected.ElemUInt128, actual.ElemUInt128);
        Assert.Equal(expected.ElemDate, actual.ElemDate);
        Assert.Equal(expected.ElemTime, actual.ElemTime);
        Assert.Equal(expected.ElemHex, actual.ElemHex);
        Assert.Empty(actual.ElemHexEmpty.Bytes.ToArray());
        Assert.Equal(expected.ElemMem.ToArray(), actual.ElemMem.ToArray());
        Assert.Empty(actual.ElemMemEmptyArray.ToArray());
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Assert.False(actual.ElemMemEmptyArray.Equals(default));
        Assert.Equal(expected.ElemRom.ToArray(), actual.ElemRom.ToArray());
        Assert.Equal(expected.ElemUri, actual.ElemUri);
        Assert.Equal(expected.ElemUriEmpty, actual.ElemUriEmpty);
        Assert.Null(actual.ElemUriNil);
        Assert.Equal(expected.ElemVersion, actual.ElemVersion);
        Assert.Null(actual.ElemVersionNil);
        Assert.Equal(expected.ElemFlagsComposite, actual.ElemFlagsComposite);
        Assert.Equal(expected.ElemFlagsExact, actual.ElemFlagsExact);
        Assert.Equal(default(FlagsWithoutZeroMember), actual.ElemFlagsZeroNoMember);

        Assert.Equal(expected.NullableCharPresent, actual.NullableCharPresent);
        Assert.Null(actual.NullableCharNil);
        Assert.Equal(expected.NullableHalfPresent, actual.NullableHalfPresent);
        Assert.Null(actual.NullableInt128Nil);
        Assert.Equal(expected.NullableUInt128Present, actual.NullableUInt128Present);
        Assert.Equal(expected.NullableDatePresent, actual.NullableDatePresent);
        Assert.Null(actual.NullableTimeNil);
        Assert.Equal(expected.NullableHexPresent, actual.NullableHexPresent);
        Assert.Equal(expected.NullableMemPresent!.Value.ToArray(), actual.NullableMemPresent!.Value.ToArray());
        Assert.Null(actual.NullableRomNil);
        Assert.Equal(expected.NullableFlagsPresent, actual.NullableFlagsPresent);
        Assert.Null(actual.NullableFlagsNil);

        Assert.Equal(expected.HalfArray, actual.HalfArray);
        Assert.Equal(expected.DateList, actual.DateList);
        Assert.Equal(expected.UriArray, actual.UriArray);
        Assert.Equal(expected.VersionList, actual.VersionList);
        Assert.Equal(expected.FlagsArray, actual.FlagsArray);
        Assert.Equal(expected.HexList, actual.HexList);
        Assert.Equal(2, actual.MemArray!.Length);
        Assert.Equal(expected.MemArray![0].ToArray(), actual.MemArray[0].ToArray());
        Assert.Empty(actual.MemArray[1].ToArray());
        Assert.Equal(expected.NullableTimeList, actual.NullableTimeList);
        Assert.Equal(expected.UnwrappedUris, actual.UnwrappedUris);
        Assert.Equal(expected.UnwrappedFlags, actual.UnwrappedFlags);
    }

    public sealed class TimeOnlyEdgeDoc
    {
        [XmlAttribute("t")]
        public TimeOnly AttrTime { get; set; }
        public TimeOnly EndOfDay { get; set; }
        public TimeOnly EndOfDayFractional { get; set; }
        public TimeOnly ShortFraction { get; set; }
    }

    [Fact]
    public void TimeOnly_EndOfDay240000_AndEntityEscapedInputs_ParseIdenticallyOnFastRead()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        byte[] xml = "<TimeOnlyEdgeDoc t=\"24:00:00\"><EndOfDay>24:00:00</EndOfDay><EndOfDayFractional>24:00:00.0000000</EndOfDayFractional><ShortFraction>08:09:10.5&#x30;</ShortFraction></TimeOnlyEdgeDoc>"u8.ToArray();

        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastRead.TryDeserializeSpan(xml, typeof(TimeOnlyEdgeDoc), options, rootInfo: null, out object? obj));
            var doc = Assert.IsType<TimeOnlyEdgeDoc>(obj);
            Assert.Equal(TimeOnly.MinValue, doc.AttrTime);
            Assert.Equal(TimeOnly.MinValue, doc.EndOfDay);
            Assert.Equal(TimeOnly.MinValue, doc.EndOfDayFractional);
            Assert.Equal(new TimeOnly(8, 9, 10, 500), doc.ShortFraction);
        }
    }

    [DataContract(Namespace = "urn:corexml:dc:enums")]
    public sealed class DataContractEnumEnvelope
    {
        [DataMember(Order = 1)]
        public DcOrderState State { get; set; }

        [DataMember(Order = 2)]
        public DcOrderState? NullableState { get; set; }

        [DataMember(Order = 3)]
        public DcFeatureFlags Features { get; set; }

        [DataMember(Order = 4)]
        public DcFeatureFlags[]? FeatureHistory { get; set; }

        [DataMember(Order = 5)]
        public List<DcOrderState>? StateList { get; set; }

        [DataMember(Order = 6)]
        public PlainNonDataContractEnum Plain { get; set; }
    }

    [Fact]
    public void DataContractEnums_FastWriteAndFastRead_MatchGeneralDataContractPath()
    {
        XmlSerializerOptions fastDcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        fastDcOptions.MakeReadOnly();

        XmlSerializerOptions oracleDcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        oracleDcOptions.Converters.Add(new UnusedSentinelConverter());
        oracleDcOptions.MakeReadOnly();

        var sample = new DataContractEnumEnvelope
        {
            State = DcOrderState.Approved,
            NullableState = null,
            Features = DcFeatureFlags.Audit | DcFeatureFlags.Encrypt | DcFeatureFlags.Compress,
            FeatureHistory = [DcFeatureFlags.None, DcFeatureFlags.SecureBundle, DcFeatureFlags.Compress],
            StateList = [DcOrderState.Pending, DcOrderState.Approved, DcOrderState.Shipped],
            Plain = PlainNonDataContractEnum.Second,
        };

        string expectedXml = XmlSerializer.Serialize(sample, oracleDcOptions);
        Assert.Contains("approved&amp;ready", expectedXml, StringComparison.Ordinal);
        Assert.Contains("compress secure-bundle", expectedXml, StringComparison.Ordinal);

        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(sample, typeof(DataContractEnumEnvelope), fastDcOptions, rootInfo: null, out byte[]? utf8));
            Assert.NotNull(utf8);
            Assert.Equal(expectedXml, Encoding.UTF8.GetString(utf8));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8, typeof(DataContractEnumEnvelope), fastDcOptions, rootInfo: null, out object? parsedObj));
            var parsed = Assert.IsType<DataContractEnumEnvelope>(parsedObj);
            Assert.Equal(sample.State, parsed.State);
            Assert.Null(parsed.NullableState);
            Assert.Equal(sample.Features, parsed.Features);
            Assert.Equal(sample.FeatureHistory, parsed.FeatureHistory);
            Assert.Equal(sample.StateList, parsed.StateList);
            Assert.Equal(sample.Plain, parsed.Plain);
        }

        // Unmapped [DataContract] enum member without [EnumMember] must throw XmlProcessingException on write.
        var invalid = new DataContractEnumEnvelope { State = DcOrderState.Excluded };
        for (int iter = 0; iter < 4; iter++)
        {
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(invalid, fastDcOptions));
        }
    }

    public sealed class TextHexNode
    {
        [XmlAttribute("v")]
        public Version? Ver { get; set; }

        [XmlText]
        public XmlHexBinary Payload { get; set; }
    }

    public sealed class NullableTextMemNode
    {
        [XmlText]
        public Memory<byte>? Payload { get; set; }
    }

    public sealed class NullableTextFlagsNode
    {
        [XmlText]
        public FlagsWithoutZeroMember? Payload { get; set; }
    }

    [Fact]
    public void XmlText_ExpandedScalars_RoundTripAndRejectEmptyNullableValueText()
    {
        var fastOptions = new XmlSerializerOptions();
        fastOptions.MakeReadOnly();
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions();

        var node = new TextHexNode
        {
            Ver = new Version(4, 2, 0),
            Payload = new XmlHexBinary(new byte[] { 0xFE, 0xED, 0xFA, 0xCE }),
        };

        string expected = XmlSerializer.Serialize(node, oracleOptions);
        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(node, typeof(TextHexNode), fastOptions, rootInfo: null, out byte[]? utf8));
            Assert.Equal(expected, Encoding.UTF8.GetString(utf8!));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(TextHexNode), fastOptions, rootInfo: null, out object? obj));
            var parsed = Assert.IsType<TextHexNode>(obj);
            Assert.Equal(node.Ver, parsed.Ver);
            Assert.Equal(node.Payload, parsed.Payload);
        }

        // Empty formatted value on nullable [XmlText] must throw XmlProcessingException matching general path.
        var emptyMem = new NullableTextMemNode { Payload = new Memory<byte>(Array.Empty<byte>()) };
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(emptyMem, oracleOptions));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(emptyMem, fastOptions));

        var emptyFlags = new NullableTextFlagsNode { Payload = default(FlagsWithoutZeroMember) };
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(emptyFlags, oracleOptions));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(emptyFlags, fastOptions));
    }

    public sealed class NonNullableTextMemNode
    {
        [XmlText]
        public Memory<byte> Payload { get; set; }
    }

    public sealed class NonNullableTextRomNode
    {
        [XmlText]
        public ReadOnlyMemory<byte> Payload { get; set; }
    }

    public sealed class NullableTextRomNode
    {
        [XmlText]
        public ReadOnlyMemory<byte>? Payload { get; set; }
    }

    [Fact]
    public void NullableMemoryXmlText_WhitespaceVsSelfClosingAndEmpty_PreservesHasValueParityAcrossSpanAndCoreReader()
    {
        var fastOptions = new XmlSerializerOptions();
        fastOptions.MakeReadOnly();
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions();

        // Non-nullable empty [XmlText] Memory<byte> and ReadOnlyMemory<byte> must emit <Elem></Elem> on both UTF-8 and CoreWriter fast paths.
        var emptyNonNullMem = new NonNullableTextMemNode();
        string expectedNonNullMemXml = XmlSerializer.Serialize(emptyNonNullMem, oracleOptions);
        Assert.Equal("<NonNullableTextMemNode></NonNullableTextMemNode>", expectedNonNullMemXml);
        using (var ms = new MemoryStream())
        {
            using (CoreXmlWriter cw = fastOptions.CreateCandidateWriter(ms))
            {
                Assert.True(ReflectionFastWrite.TrySerializeToCoreWriter(cw, emptyNonNullMem, typeof(NonNullableTextMemNode), fastOptions, rootInfo: null));
                cw.Flush();
            }
            Assert.Equal(expectedNonNullMemXml, Encoding.UTF8.GetString(ms.ToArray()));
        }

        var emptyNonNullRom = new NonNullableTextRomNode();
        string expectedNonNullRomXml = XmlSerializer.Serialize(emptyNonNullRom, oracleOptions);
        Assert.Equal("<NonNullableTextRomNode></NonNullableTextRomNode>", expectedNonNullRomXml);
        using (var ms = new MemoryStream())
        {
            using (CoreXmlWriter cw = fastOptions.CreateCandidateWriter(ms))
            {
                Assert.True(ReflectionFastWrite.TrySerializeToCoreWriter(cw, emptyNonNullRom, typeof(NonNullableTextRomNode), fastOptions, rootInfo: null));
                cw.Flush();
            }
            Assert.Equal(expectedNonNullRomXml, Encoding.UTF8.GetString(ms.ToArray()));
        }

        for (int iter = 0; iter < 4; iter++)
        {
            // Self-closing and empty tags deserialize as null (HasValue == false).
            foreach (string emptyXml in new[] { "<NullableTextMemNode />", "<NullableTextMemNode></NullableTextMemNode>" })
            {
                Assert.True(ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(emptyXml), typeof(NullableTextMemNode), fastOptions, rootInfo: null, out object? obj));
                Assert.Null(Assert.IsType<NullableTextMemNode>(obj).Payload);

                using var cr = fastOptions.CreateReader(new StringReader(emptyXml));
                Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(NullableTextMemNode), fastOptions, rootInfo: null, out object? crObj));
                Assert.Null(Assert.IsType<NullableTextMemNode>(crObj).Payload);
            }

            // Whitespace-only body is non-empty text that Base64-decodes to a present 0-byte Memory<byte> (HasValue == true, IsEmpty == true).
            const string spaceXml = "<NullableTextMemNode> </NullableTextMemNode>";
            Assert.True(ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(spaceXml), typeof(NullableTextMemNode), fastOptions, rootInfo: null, out object? spaceObj));
            var spaceMem = Assert.IsType<NullableTextMemNode>(spaceObj);
            Assert.True(spaceMem.Payload.HasValue);
            Assert.True(spaceMem.Payload.Value.IsEmpty);
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(spaceMem, fastOptions));

            using var spaceCr = fastOptions.CreateReader(new StringReader(spaceXml));
            Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(spaceCr, typeof(NullableTextMemNode), fastOptions, rootInfo: null, out object? spaceCrObj));
            var spaceCrMem = Assert.IsType<NullableTextMemNode>(spaceCrObj);
            Assert.True(spaceCrMem.Payload.HasValue);
            Assert.True(spaceCrMem.Payload.Value.IsEmpty);

            const string spaceRomXml = "<NullableTextRomNode> </NullableTextRomNode>";
            Assert.True(ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(spaceRomXml), typeof(NullableTextRomNode), fastOptions, rootInfo: null, out object? romObj));
            var spaceRom = Assert.IsType<NullableTextRomNode>(romObj);
            Assert.True(spaceRom.Payload.HasValue);
            Assert.True(spaceRom.Payload.Value.IsEmpty);
        }
    }

    public enum SpecialLexicalEnum
    {
        [XmlEnum("a]]>b")]
        CdataClose = 0,
        [XmlEnum("a\nb")]
        NewLine = 1,
        [XmlEnum("a\rb")]
        CarriageReturn = 2,
    }

    public sealed class StrictXml10ScalarDoc
    {
        public Half H { get; set; }
        public Int128 I { get; set; }
        public UInt128 U { get; set; }
        public SpecialLexicalEnum E { get; set; }
    }

    [Fact]
    public void MalformedControlBytes_AndEnumCdataCloseOrCrNormalization_EnforceXml10RulesOnFastRead()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();

        byte[][] invalidPayloads =
        [
            [.."<StrictXml10ScalarDoc><H>1.5"u8, 0x00, .."</H><I>1</I><U>1</U><E>a&#xA;b</E></StrictXml10ScalarDoc>"u8],
            [.."<StrictXml10ScalarDoc><H>1.5</H><I>42"u8, 0x00, .."</I><U>1</U><E>a&#xA;b</E></StrictXml10ScalarDoc>"u8],
            [.."<StrictXml10ScalarDoc><H>1.5</H><I>"u8, 0x0B, .."42</I><U>1</U><E>a&#xA;b</E></StrictXml10ScalarDoc>"u8],
            [.."<StrictXml10ScalarDoc><H>1.5</H><I>42</I><U>7"u8, 0x0C, .."</U><E>a&#xA;b</E></StrictXml10ScalarDoc>"u8],
            "<StrictXml10ScalarDoc><H>1.5</H><I>1</I><U>1</U><E>a]]>b</E></StrictXml10ScalarDoc>"u8.ToArray(),
        ];

        for (int iter = 0; iter < 4; iter++)
        {
            foreach (byte[] bad in invalidPayloads)
            {
                Assert.False(ReflectionFastRead.TryDeserializeSpan(bad, typeof(StrictXml10ScalarDoc), options, rootInfo: null, out _));
                Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<StrictXml10ScalarDoc>(bad, options));
            }

            // Literal CR (\r) and CRLF (\r\n) in element text must normalize to LF (\n), matching NewLine (not CarriageReturn).
            byte[] crXml = "<StrictXml10ScalarDoc><H>1.5</H><I>1</I><U>1</U><E>a\r\nb</E></StrictXml10ScalarDoc>"u8.ToArray();
            Assert.True(ReflectionFastRead.TryDeserializeSpan(crXml, typeof(StrictXml10ScalarDoc), options, rootInfo: null, out object? parsedObj));
            Assert.Equal(SpecialLexicalEnum.NewLine, Assert.IsType<StrictXml10ScalarDoc>(parsedObj).E);
        }
    }

    public sealed class MixedAttributeAndElementEnumDoc
    {
        [XmlAttribute("attrState")]
        public DcOrderState AttrState { get; set; }

        public DcOrderState ElemState { get; set; }
    }

    [Fact]
    public void DataContractEnumConverter_AppliesOnlyToElements_LeavingXmlAttributeOnStandardScalarCodec()
    {
        var fastOptions = new XmlSerializerOptions();
        fastOptions.Converters.Add(DataContractEnumConverterFactory.Instance);
        fastOptions.MakeReadOnly();

        var oracleOptions = new XmlSerializerOptions();
        oracleOptions.Converters.Add(DataContractEnumConverterFactory.Instance);
        oracleOptions.Converters.Add(new UnusedSentinelConverter());
        oracleOptions.MakeReadOnly();

        var doc = new MixedAttributeAndElementEnumDoc
        {
            AttrState = DcOrderState.Pending,
            ElemState = DcOrderState.Pending,
        };

        string expected = XmlSerializer.Serialize(doc, oracleOptions);
        // Attribute uses standard Scalar enum member name ("Pending"), while element uses DataContract [EnumMember] ("pending-review").
        Assert.Contains("attrState=\"Pending\"", expected, StringComparison.Ordinal);
        Assert.Contains("<ElemState>pending-review</ElemState>", expected, StringComparison.Ordinal);

        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(doc, typeof(MixedAttributeAndElementEnumDoc), fastOptions, rootInfo: null, out byte[]? utf8));
            Assert.Equal(expected, Encoding.UTF8.GetString(utf8!));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(MixedAttributeAndElementEnumDoc), fastOptions, rootInfo: null, out object? parsedObj));
            var parsed = Assert.IsType<MixedAttributeAndElementEnumDoc>(parsedObj);
            Assert.Equal(DcOrderState.Pending, parsed.AttrState);
            Assert.Equal(DcOrderState.Pending, parsed.ElemState);
        }
    }

    public sealed class LargeStreamingScalarsEnvelope
    {
        public Memory<byte> BinaryA { get; set; }
        public ReadOnlyMemory<byte> BinaryB { get; set; }
        public XmlHexBinary Hex { get; set; }
        public Uri? LargeUri { get; set; }
    }

    [Fact]
    public async Task AsyncPipeAndStream_LargeVariableLengthScalars_RoundTripOnStreamingFastPath()
    {
        var fastOptions = new XmlSerializerOptions { DefaultBufferSize = 256 };
        fastOptions.MakeReadOnly();
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions();

        byte[] rawA = new byte[6000];
        byte[] rawB = new byte[5000];
        byte[] rawHex = new byte[3000];
        for (int i = 0; i < rawA.Length; i++) rawA[i] = (byte)(i * 31 + 7);
        for (int i = 0; i < rawB.Length; i++) rawB[i] = (byte)(i * 17 + 3);
        for (int i = 0; i < rawHex.Length; i++) rawHex[i] = (byte)(i * 13 + 11);

        var sample = new LargeStreamingScalarsEnvelope
        {
            BinaryA = rawA,
            BinaryB = rawB,
            Hex = new XmlHexBinary(rawHex),
            LargeUri = new Uri("https://example.test/stream?" + new string('q', 4096) + "&tail=ok", UriKind.Absolute),
        };

        string expected = XmlSerializer.Serialize(sample, oracleOptions);

        var pipe = new Pipe();
        Task writeTask = Task.Run(async () =>
        {
            await XmlSerializer.SerializeAsync(pipe.Writer, sample, fastOptions);
            await pipe.Writer.CompleteAsync();
        });

        LargeStreamingScalarsEnvelope? fromPipe = await XmlSerializer.DeserializeAsync<LargeStreamingScalarsEnvelope>(pipe.Reader, fastOptions);
        await pipe.Reader.CompleteAsync();
        await writeTask;

        Assert.NotNull(fromPipe);
        Assert.Equal(rawA, fromPipe.BinaryA.ToArray());
        Assert.Equal(rawB, fromPipe.BinaryB.ToArray());
        Assert.Equal(new XmlHexBinary(rawHex), fromPipe.Hex);
        Assert.Equal(sample.LargeUri, fromPipe.LargeUri);

        using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, sample, fastOptions);
        Assert.Equal(expected, Encoding.UTF8.GetString(ms.ToArray()));
    }

#if NET11_0_OR_GREATER
    public sealed class Net11ExtendedNumericsEnvelope
    {
        [XmlAttribute("bf")]
        public System.Numerics.BFloat16 AttrBFloat { get; set; }

        [XmlAttribute("d32")]
        public System.Numerics.Decimal32 AttrDec32 { get; set; }

        [XmlAttribute("d64")]
        public System.Numerics.Decimal64 AttrDec64 { get; set; }

        [XmlAttribute("d128")]
        public System.Numerics.Decimal128 AttrDec128 { get; set; }

        public System.Numerics.BFloat16 ElemBFloat { get; set; }
        public System.Numerics.BFloat16 ElemBFloatInf { get; set; }
        public System.Numerics.BFloat16 ElemBFloatNegInf { get; set; }
        public System.Numerics.BFloat16 ElemBFloatNaN { get; set; }
        public System.Numerics.Decimal32 ElemDec32 { get; set; }
        public System.Numerics.Decimal64 ElemDec64 { get; set; }
        public System.Numerics.Decimal128 ElemDec128 { get; set; }

        public System.Numerics.BFloat16? NullableBFloatPresent { get; set; }
        public System.Numerics.Decimal64? NullableDec64Nil { get; set; }
        public System.Numerics.Decimal32[]? Dec32Array { get; set; }
        public List<System.Numerics.Decimal128>? Dec128List { get; set; }
    }

    [Theory]
    [InlineData(XmlIgnoreCondition.Never)]
    [InlineData(XmlIgnoreCondition.WhenWritingDefault)]
    public void Net11ExtendedNumerics_FastWriteAndFastRead_MatchGeneralPath(XmlIgnoreCondition ignoreCondition)
    {
        var fastOptions = new XmlSerializerOptions { DefaultIgnoreCondition = ignoreCondition };
        fastOptions.MakeReadOnly();
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions(ignoreCondition);

        var sample = new Net11ExtendedNumericsEnvelope
        {
            AttrBFloat = (System.Numerics.BFloat16)2.5f,
            AttrDec32 = System.Numerics.Decimal32.Parse("123.45", System.Globalization.CultureInfo.InvariantCulture),
            AttrDec64 = System.Numerics.Decimal64.Parse("-9876543.21", System.Globalization.CultureInfo.InvariantCulture),
            AttrDec128 = System.Numerics.Decimal128.Parse("12345678901234567890.12345", System.Globalization.CultureInfo.InvariantCulture),
            ElemBFloat = (System.Numerics.BFloat16)(-7.5f),
            ElemBFloatInf = System.Numerics.BFloat16.PositiveInfinity,
            ElemBFloatNegInf = System.Numerics.BFloat16.NegativeInfinity,
            ElemBFloatNaN = System.Numerics.BFloat16.NaN,
            ElemDec32 = System.Numerics.Decimal32.Zero,
            ElemDec64 = System.Numerics.Decimal64.Parse("42.005", System.Globalization.CultureInfo.InvariantCulture),
            ElemDec128 = System.Numerics.Decimal128.Parse("-0.000000125", System.Globalization.CultureInfo.InvariantCulture),
            NullableBFloatPresent = (System.Numerics.BFloat16)1.0f,
            NullableDec64Nil = null,
            Dec32Array = [System.Numerics.Decimal32.Parse("1.5", System.Globalization.CultureInfo.InvariantCulture), System.Numerics.Decimal32.Parse("-2.5", System.Globalization.CultureInfo.InvariantCulture)],
            Dec128List = [System.Numerics.Decimal128.Parse("99999.99", System.Globalization.CultureInfo.InvariantCulture)],
        };

        string expectedXml = XmlSerializer.Serialize(sample, oracleOptions);

        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(sample, typeof(Net11ExtendedNumericsEnvelope), fastOptions, rootInfo: null, out byte[]? utf8));
            Assert.Equal(expectedXml, Encoding.UTF8.GetString(utf8!));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(Net11ExtendedNumericsEnvelope), fastOptions, rootInfo: null, out object? parsedObj));
            var parsed = Assert.IsType<Net11ExtendedNumericsEnvelope>(parsedObj);
            Assert.Equal(sample.AttrBFloat, parsed.AttrBFloat);
            Assert.Equal(sample.AttrDec32, parsed.AttrDec32);
            Assert.Equal(sample.AttrDec64, parsed.AttrDec64);
            Assert.Equal(sample.AttrDec128, parsed.AttrDec128);
            Assert.Equal(sample.ElemBFloat, parsed.ElemBFloat);
            Assert.True(System.Numerics.BFloat16.IsPositiveInfinity(parsed.ElemBFloatInf));
            Assert.True(System.Numerics.BFloat16.IsNegativeInfinity(parsed.ElemBFloatNegInf));
            Assert.True(System.Numerics.BFloat16.IsNaN(parsed.ElemBFloatNaN));
            Assert.Equal(sample.ElemDec32, parsed.ElemDec32);
            Assert.Equal(sample.ElemDec64, parsed.ElemDec64);
            Assert.Equal(sample.ElemDec128, parsed.ElemDec128);
            Assert.Equal(sample.NullableBFloatPresent, parsed.NullableBFloatPresent);
            Assert.Null(parsed.NullableDec64Nil);
            Assert.Equal(sample.Dec32Array, parsed.Dec32Array);
            Assert.Equal(sample.Dec128List, parsed.Dec128List);
        }
    }
#endif
}
