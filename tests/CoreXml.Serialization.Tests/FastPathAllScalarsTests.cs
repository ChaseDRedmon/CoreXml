using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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
    [TestCase(XmlIgnoreCondition.Never)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault)]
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
            ReflectionFastWrite.TrySerializeToBytes(sample, typeof(AllExpandedScalarsEnvelope), fastOptions, rootInfo: null, out byte[]? utf8).ShouldBeTrue();
            utf8.ShouldNotBeNull();
            Encoding.UTF8.GetString(utf8).ShouldBe(expectedXml);

            ReflectionFastRead.TryDeserializeSpan(utf8, typeof(AllExpandedScalarsEnvelope), fastOptions, rootInfo: null, out object? parsedObj).ShouldBeTrue();
            var parsed = parsedObj.ShouldBeOfType<AllExpandedScalarsEnvelope>();
            AssertEnvelopeEqual(sample, parsed, ignoreCondition);

            // Also verify CoreXmlWriter and CoreXmlReader fast paths.
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastOptions.CreateCandidateWriter(cwStream))
            {
                ReflectionFastWrite.TrySerializeToCoreWriter(cw, sample, typeof(AllExpandedScalarsEnvelope), fastOptions, rootInfo: null).ShouldBeTrue();
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            cwXml.ShouldBe(expectedXml);

            using var cr = fastOptions.CreateReader(new StringReader(cwXml));
            ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(AllExpandedScalarsEnvelope), fastOptions, rootInfo: null, out object? coreParsedObj).ShouldBeTrue();
            var coreParsed = coreParsedObj.ShouldBeOfType<AllExpandedScalarsEnvelope>();
            AssertEnvelopeEqual(sample, coreParsed, ignoreCondition);
        }

        if (ignoreCondition == XmlIgnoreCondition.WhenWritingDefault)
        {
            // default(Memory<byte>) must be omitted under WhenWritingDefault, while new Memory<byte>(Array.Empty<byte>()) is NOT default(Memory<byte>) and is emitted!
            expectedXml.ShouldNotContain("<ElemMemDefault",Shouldly.Case.Sensitive);
            expectedXml.ShouldContain("<ElemMemEmptyArray />",Shouldly.Case.Sensitive);
        }
    }

    private static void AssertEnvelopeEqual(AllExpandedScalarsEnvelope expected, AllExpandedScalarsEnvelope actual, XmlIgnoreCondition ignoreCondition)
    {
        actual.AttrChar.ShouldBe(expected.AttrChar);
        actual.AttrHalf.ShouldBe(expected.AttrHalf);
        actual.AttrInt128.ShouldBe(expected.AttrInt128);
        actual.AttrUInt128.ShouldBe(expected.AttrUInt128);
        actual.AttrDate.ShouldBe(expected.AttrDate);
        actual.AttrTime.ShouldBe(expected.AttrTime);
        actual.AttrHex.ShouldBe(expected.AttrHex);
        actual.AttrMem.ToArray().ShouldBe(expected.AttrMem.ToArray());
        actual.AttrRom.ToArray().ShouldBe(expected.AttrRom.ToArray());
        actual.AttrUri.ShouldBe(expected.AttrUri);
        actual.AttrVersion.ShouldBe(expected.AttrVersion);
        actual.AttrFlags.ShouldBe(expected.AttrFlags);
        actual.NullableAttrChar.ShouldBe(expected.NullableAttrChar);
        actual.NullableAttrTime.ShouldBe(expected.NullableAttrTime);
        actual.NullableAttrFlags.ShouldBe(expected.NullableAttrFlags);

        actual.ElemChar.ShouldBe(expected.ElemChar);
        actual.ElemHalf.ShouldBe(expected.ElemHalf);
        Half.IsPositiveInfinity(actual.ElemHalfPosInf).ShouldBeTrue();
        Half.IsNegativeInfinity(actual.ElemHalfNegInf).ShouldBeTrue();
        Half.IsNaN(actual.ElemHalfNaN).ShouldBeTrue();
        actual.ElemHalfNegZero.ShouldBe(Half.Zero);
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Half.IsNegative(actual.ElemHalfNegZero).ShouldBeTrue();
        actual.ElemInt128.ShouldBe(expected.ElemInt128);
        actual.ElemUInt128.ShouldBe(expected.ElemUInt128);
        actual.ElemDate.ShouldBe(expected.ElemDate);
        actual.ElemTime.ShouldBe(expected.ElemTime);
        actual.ElemHex.ShouldBe(expected.ElemHex);
        actual.ElemHexEmpty.Bytes.ToArray().ShouldBeEmpty();
        actual.ElemMem.ToArray().ShouldBe(expected.ElemMem.ToArray());
        actual.ElemMemEmptyArray.ToArray().ShouldBeEmpty();
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            actual.ElemMemEmptyArray.Equals(default).ShouldBeFalse();
        actual.ElemRom.ToArray().ShouldBe(expected.ElemRom.ToArray());
        actual.ElemUri.ShouldBe(expected.ElemUri);
        actual.ElemUriEmpty.ShouldBe(expected.ElemUriEmpty);
        actual.ElemUriNil.ShouldBeNull();
        actual.ElemVersion.ShouldBe(expected.ElemVersion);
        actual.ElemVersionNil.ShouldBeNull();
        actual.ElemFlagsComposite.ShouldBe(expected.ElemFlagsComposite);
        actual.ElemFlagsExact.ShouldBe(expected.ElemFlagsExact);
        actual.ElemFlagsZeroNoMember.ShouldBe(default(FlagsWithoutZeroMember));

        actual.NullableCharPresent.ShouldBe(expected.NullableCharPresent);
        actual.NullableCharNil.ShouldBeNull();
        actual.NullableHalfPresent.ShouldBe(expected.NullableHalfPresent);
        actual.NullableInt128Nil.ShouldBeNull();
        actual.NullableUInt128Present.ShouldBe(expected.NullableUInt128Present);
        actual.NullableDatePresent.ShouldBe(expected.NullableDatePresent);
        actual.NullableTimeNil.ShouldBeNull();
        actual.NullableHexPresent.ShouldBe(expected.NullableHexPresent);
        actual.NullableMemPresent!.Value.ToArray().ShouldBe(expected.NullableMemPresent!.Value.ToArray());
        actual.NullableRomNil.ShouldBeNull();
        actual.NullableFlagsPresent.ShouldBe(expected.NullableFlagsPresent);
        actual.NullableFlagsNil.ShouldBeNull();

        actual.HalfArray.ShouldBe(expected.HalfArray);
        actual.DateList.ShouldBe(expected.DateList);
        actual.UriArray.ShouldBe(expected.UriArray);
        actual.VersionList.ShouldBe(expected.VersionList);
        actual.FlagsArray.ShouldBe(expected.FlagsArray);
        actual.HexList.ShouldBe(expected.HexList);
        actual.MemArray!.Length.ShouldBe(2);
        actual.MemArray[0].ToArray().ShouldBe(expected.MemArray![0].ToArray());
        actual.MemArray[1].ToArray().ShouldBeEmpty();
        actual.NullableTimeList.ShouldBe(expected.NullableTimeList);
        actual.UnwrappedUris.ShouldBe(expected.UnwrappedUris);
        actual.UnwrappedFlags.ShouldBe(expected.UnwrappedFlags);
    }

    public sealed class TimeOnlyEdgeDoc
    {
        [XmlAttribute("t")]
        public TimeOnly AttrTime { get; set; }
        public TimeOnly EndOfDay { get; set; }
        public TimeOnly EndOfDayFractional { get; set; }
        public TimeOnly ShortFraction { get; set; }
    }

    [Test]
    public void TimeOnly_EndOfDay240000_AndEntityEscapedInputs_ParseIdenticallyOnFastRead()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        byte[] xml = "<TimeOnlyEdgeDoc t=\"24:00:00\"><EndOfDay>24:00:00</EndOfDay><EndOfDayFractional>24:00:00.0000000</EndOfDayFractional><ShortFraction>08:09:10.5&#x30;</ShortFraction></TimeOnlyEdgeDoc>"u8.ToArray();

        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(xml, typeof(TimeOnlyEdgeDoc), options, rootInfo: null, out object? obj).ShouldBeTrue();
            var doc = obj.ShouldBeOfType<TimeOnlyEdgeDoc>();
            doc.AttrTime.ShouldBe(TimeOnly.MinValue);
            doc.EndOfDay.ShouldBe(TimeOnly.MinValue);
            doc.EndOfDayFractional.ShouldBe(TimeOnly.MinValue);
            doc.ShortFraction.ShouldBe(new TimeOnly(8, 9, 10, 500));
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

    [Test]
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
        expectedXml.ShouldContain("approved&amp;ready",Shouldly.Case.Sensitive);
        expectedXml.ShouldContain("compress secure-bundle",Shouldly.Case.Sensitive);

        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastWrite.TrySerializeToBytes(sample, typeof(DataContractEnumEnvelope), fastDcOptions, rootInfo: null, out byte[]? utf8).ShouldBeTrue();
            utf8.ShouldNotBeNull();
            Encoding.UTF8.GetString(utf8).ShouldBe(expectedXml);

            ReflectionFastRead.TryDeserializeSpan(utf8, typeof(DataContractEnumEnvelope), fastDcOptions, rootInfo: null, out object? parsedObj).ShouldBeTrue();
            var parsed = parsedObj.ShouldBeOfType<DataContractEnumEnvelope>();
            parsed.State.ShouldBe(sample.State);
            parsed.NullableState.ShouldBeNull();
            parsed.Features.ShouldBe(sample.Features);
            parsed.FeatureHistory.ShouldBe(sample.FeatureHistory);
            parsed.StateList.ShouldBe(sample.StateList);
            parsed.Plain.ShouldBe(sample.Plain);
        }

        // Unmapped [DataContract] enum member without [EnumMember] must throw XmlProcessingException on write.
        var invalid = new DataContractEnumEnvelope { State = DcOrderState.Excluded };
        for (int iter = 0; iter < 4; iter++)
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(invalid, fastDcOptions));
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

    [Test]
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
            ReflectionFastWrite.TrySerializeToBytes(node, typeof(TextHexNode), fastOptions, rootInfo: null, out byte[]? utf8).ShouldBeTrue();
            Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

            ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(TextHexNode), fastOptions, rootInfo: null, out object? obj).ShouldBeTrue();
            var parsed = obj.ShouldBeOfType<TextHexNode>();
            parsed.Ver.ShouldBe(node.Ver);
            parsed.Payload.ShouldBe(node.Payload);
        }

        // Empty formatted value on nullable [XmlText] must throw XmlProcessingException matching general path.
        var emptyMem = new NullableTextMemNode { Payload = new Memory<byte>(Array.Empty<byte>()) };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(emptyMem, oracleOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(emptyMem, fastOptions));

        var emptyFlags = new NullableTextFlagsNode { Payload = default(FlagsWithoutZeroMember) };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(emptyFlags, oracleOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(emptyFlags, fastOptions));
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

    [Test]
    public void NullableMemoryXmlText_WhitespaceVsSelfClosingAndEmpty_PreservesHasValueParityAcrossSpanAndCoreReader()
    {
        var fastOptions = new XmlSerializerOptions();
        fastOptions.MakeReadOnly();
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions();

        // Non-nullable empty [XmlText] Memory<byte> and ReadOnlyMemory<byte> must emit <Elem></Elem> on both UTF-8 and CoreWriter fast paths.
        var emptyNonNullMem = new NonNullableTextMemNode();
        string expectedNonNullMemXml = XmlSerializer.Serialize(emptyNonNullMem, oracleOptions);
        expectedNonNullMemXml.ShouldBe("<NonNullableTextMemNode></NonNullableTextMemNode>");
        using (var ms = new MemoryStream())
        {
            using (CoreXmlWriter cw = fastOptions.CreateCandidateWriter(ms))
            {
                ReflectionFastWrite.TrySerializeToCoreWriter(cw, emptyNonNullMem, typeof(NonNullableTextMemNode), fastOptions, rootInfo: null).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expectedNonNullMemXml);
        }

        var emptyNonNullRom = new NonNullableTextRomNode();
        string expectedNonNullRomXml = XmlSerializer.Serialize(emptyNonNullRom, oracleOptions);
        expectedNonNullRomXml.ShouldBe("<NonNullableTextRomNode></NonNullableTextRomNode>");
        using (var ms = new MemoryStream())
        {
            using (CoreXmlWriter cw = fastOptions.CreateCandidateWriter(ms))
            {
                ReflectionFastWrite.TrySerializeToCoreWriter(cw, emptyNonNullRom, typeof(NonNullableTextRomNode), fastOptions, rootInfo: null).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expectedNonNullRomXml);
        }

        for (int iter = 0; iter < 4; iter++)
        {
            // Self-closing and empty tags deserialize as null (HasValue == false).
            foreach (string emptyXml in new[] { "<NullableTextMemNode />", "<NullableTextMemNode></NullableTextMemNode>" })
            {
                ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(emptyXml), typeof(NullableTextMemNode), fastOptions, rootInfo: null, out object? obj).ShouldBeTrue();
                obj.ShouldBeOfType<NullableTextMemNode>().Payload.ShouldBeNull();

                using var cr = fastOptions.CreateReader(new StringReader(emptyXml));
                ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(NullableTextMemNode), fastOptions, rootInfo: null, out object? crObj).ShouldBeTrue();
                crObj.ShouldBeOfType<NullableTextMemNode>().Payload.ShouldBeNull();
            }

            // Whitespace-only body is non-empty text that Base64-decodes to a present 0-byte Memory<byte> (HasValue == true, IsEmpty == true).
            const string spaceXml = "<NullableTextMemNode> </NullableTextMemNode>";
            ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(spaceXml), typeof(NullableTextMemNode), fastOptions, rootInfo: null, out object? spaceObj).ShouldBeTrue();
            var spaceMem = spaceObj.ShouldBeOfType<NullableTextMemNode>();
            spaceMem.Payload.HasValue.ShouldBeTrue();
            spaceMem.Payload.Value.IsEmpty.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(spaceMem, fastOptions));

            using var spaceCr = fastOptions.CreateReader(new StringReader(spaceXml));
            ReflectionFastRead.TryDeserializeFromCoreReader(spaceCr, typeof(NullableTextMemNode), fastOptions, rootInfo: null, out object? spaceCrObj).ShouldBeTrue();
            var spaceCrMem = spaceCrObj.ShouldBeOfType<NullableTextMemNode>();
            spaceCrMem.Payload.HasValue.ShouldBeTrue();
            spaceCrMem.Payload.Value.IsEmpty.ShouldBeTrue();

            const string spaceRomXml = "<NullableTextRomNode> </NullableTextRomNode>";
            ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(spaceRomXml), typeof(NullableTextRomNode), fastOptions, rootInfo: null, out object? romObj).ShouldBeTrue();
            var spaceRom = romObj.ShouldBeOfType<NullableTextRomNode>();
            spaceRom.Payload.HasValue.ShouldBeTrue();
            spaceRom.Payload.Value.IsEmpty.ShouldBeTrue();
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

    [Test]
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
                ReflectionFastRead.TryDeserializeSpan(bad, typeof(StrictXml10ScalarDoc), options, rootInfo: null, out _).ShouldBeFalse();
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<StrictXml10ScalarDoc>(bad, options));
            }

            // Literal CR (\r) and CRLF (\r\n) in element text must normalize to LF (\n), matching NewLine (not CarriageReturn).
            byte[] crXml = "<StrictXml10ScalarDoc><H>1.5</H><I>1</I><U>1</U><E>a\r\nb</E></StrictXml10ScalarDoc>"u8.ToArray();
            ReflectionFastRead.TryDeserializeSpan(crXml, typeof(StrictXml10ScalarDoc), options, rootInfo: null, out object? parsedObj).ShouldBeTrue();
            parsedObj.ShouldBeOfType<StrictXml10ScalarDoc>().E.ShouldBe(SpecialLexicalEnum.NewLine);
        }
    }

    public sealed class MixedAttributeAndElementEnumDoc
    {
        [XmlAttribute("attrState")]
        public DcOrderState AttrState { get; set; }

        public DcOrderState ElemState { get; set; }
    }

    [Test]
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
        expected.ShouldContain("attrState=\"Pending\"",Shouldly.Case.Sensitive);
        expected.ShouldContain("<ElemState>pending-review</ElemState>",Shouldly.Case.Sensitive);

        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastWrite.TrySerializeToBytes(doc, typeof(MixedAttributeAndElementEnumDoc), fastOptions, rootInfo: null, out byte[]? utf8).ShouldBeTrue();
            Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

            ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(MixedAttributeAndElementEnumDoc), fastOptions, rootInfo: null, out object? parsedObj).ShouldBeTrue();
            var parsed = parsedObj.ShouldBeOfType<MixedAttributeAndElementEnumDoc>();
            parsed.AttrState.ShouldBe(DcOrderState.Pending);
            parsed.ElemState.ShouldBe(DcOrderState.Pending);
        }
    }

    public sealed class LargeStreamingScalarsEnvelope
    {
        public Memory<byte> BinaryA { get; set; }
        public ReadOnlyMemory<byte> BinaryB { get; set; }
        public XmlHexBinary Hex { get; set; }
        public Uri? LargeUri { get; set; }
    }

    [Test]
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

        fromPipe.ShouldNotBeNull();
        fromPipe.BinaryA.ToArray().ShouldBe(rawA);
        fromPipe.BinaryB.ToArray().ShouldBe(rawB);
        fromPipe.Hex.ShouldBe(new XmlHexBinary(rawHex));
        fromPipe.LargeUri.ShouldBe(sample.LargeUri);

        using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, sample, fastOptions);
        Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expected);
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
    [TestCase(XmlIgnoreCondition.Never)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault)]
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
            ReflectionFastWrite.TrySerializeToBytes(sample, typeof(Net11ExtendedNumericsEnvelope), fastOptions, rootInfo: null, out byte[]? utf8).ShouldBeTrue();
            Encoding.UTF8.GetString(utf8!).ShouldBe(expectedXml);

            ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(Net11ExtendedNumericsEnvelope), fastOptions, rootInfo: null, out object? parsedObj).ShouldBeTrue();
            var parsed = parsedObj.ShouldBeOfType<Net11ExtendedNumericsEnvelope>();
            parsed.AttrBFloat.ShouldBe(sample.AttrBFloat);
            parsed.AttrDec32.ShouldBe(sample.AttrDec32);
            parsed.AttrDec64.ShouldBe(sample.AttrDec64);
            parsed.AttrDec128.ShouldBe(sample.AttrDec128);
            parsed.ElemBFloat.ShouldBe(sample.ElemBFloat);
            System.Numerics.BFloat16.IsPositiveInfinity(parsed.ElemBFloatInf).ShouldBeTrue();
            System.Numerics.BFloat16.IsNegativeInfinity(parsed.ElemBFloatNegInf).ShouldBeTrue();
            System.Numerics.BFloat16.IsNaN(parsed.ElemBFloatNaN).ShouldBeTrue();
            parsed.ElemDec32.ShouldBe(sample.ElemDec32);
            parsed.ElemDec64.ShouldBe(sample.ElemDec64);
            parsed.ElemDec128.ShouldBe(sample.ElemDec128);
            parsed.NullableBFloatPresent.ShouldBe(sample.NullableBFloatPresent);
            parsed.NullableDec64Nil.ShouldBeNull();
            parsed.Dec32Array.ShouldBe(sample.Dec32Array);
            parsed.Dec128List.ShouldBe(sample.Dec128List);
        }
    }
#endif
}
