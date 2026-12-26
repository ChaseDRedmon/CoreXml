using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Numerics;
using System.Text;
using System.Xml;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;

namespace CoreXml.Tests;

public sealed class FastPathModernScalarsAndQNameTests
{
    private sealed class UnusedSentinel;

    private sealed class UnusedSentinelConverter : XmlConverter<UnusedSentinel>
    {
        public override UnusedSentinel? Read(CoreXmlReader reader, XmlSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(CoreXmlWriter writer, UnusedSentinel value, XmlSerializerOptions options) =>
            throw new NotSupportedException();
    }

    private static XmlSerializerOptions CreateGeneralOracleOptions(
        XmlIgnoreCondition ignoreCondition = XmlIgnoreCondition.Never,
        XmlSerializerNamespaces? namespaces = null,
        Xml10Edition edition = Xml10Edition.Fifth,
        bool writeIndented = false,
        int defaultBufferSize = 16384)
    {
        var options = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = ignoreCondition,
            Namespaces = namespaces,
            XmlEdition = edition,
            WriteIndented = writeIndented,
            DefaultBufferSize = defaultBufferSize,
        };
        options.Converters.Add(new UnusedSentinelConverter());
        options.MakeReadOnly();
        return options;
    }

    private static XmlSerializerOptions CreateFastOptions(
        XmlIgnoreCondition ignoreCondition = XmlIgnoreCondition.Never,
        XmlSerializerNamespaces? namespaces = null,
        Xml10Edition edition = Xml10Edition.Fifth,
        bool writeIndented = false,
        int defaultBufferSize = 16384)
    {
        var options = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = ignoreCondition,
            Namespaces = namespaces,
            XmlEdition = edition,
            WriteIndented = writeIndented,
            DefaultBufferSize = defaultBufferSize,
        };
        options.MakeReadOnly();
        return options;
    }

    // -------------------------------------------------------------------------
    // 1. All 9 Modern BCL Scalars: Full Envelope Parity (Interpreted, Compiled,
    //    Deferred AOT, CoreReader, CoreWriter, Streaming)
    // -------------------------------------------------------------------------

    public sealed class ModernScalarsEnvelope
    {
        [XmlAttribute("bi")]
        public BigInteger AttrBigInt { get; set; }

        [XmlAttribute("rn")]
        public Rune AttrRune { get; set; }

        [XmlAttribute("ip")]
        public IPAddress? AttrIp { get; set; }

        [XmlAttribute("net")]
        public IPNetwork AttrNet { get; set; }

        [XmlAttribute("ep")]
        public IPEndPoint? AttrEp { get; set; }

        [XmlAttribute("tz")]
        public TimeZoneInfo? AttrTz { get; set; }

        [XmlAttribute("ci")]
        public CultureInfo? AttrCi { get; set; }

        [XmlAttribute("ciInv")]
        public CultureInfo? AttrCiInv { get; set; }

        [XmlAttribute("cx")]
        public Complex AttrComplex { get; set; }

        [XmlAttribute("seg")]
        public ArraySegment<byte> AttrSeg { get; set; }

        [XmlAttribute("nbi")]
        public BigInteger? NullableAttrBigInt { get; set; }

        [XmlAttribute("nrn")]
        public Rune? NullableAttrRune { get; set; }

        public BigInteger ElemBigInt { get; set; }
        public BigInteger ElemBigIntDefault { get; set; }
        public Rune ElemRune { get; set; }
        public Rune ElemRuneSpace { get; set; }
        public Rune ElemRuneAmp { get; set; }
        public Rune ElemRuneDefault { get; set; }
        public IPAddress? ElemIp4 { get; set; }
        public IPAddress? ElemIp6 { get; set; }
        public IPAddress? ElemIpNil { get; set; }
        public IPNetwork ElemNet4 { get; set; }
        public IPNetwork ElemNet6 { get; set; }
        public IPNetwork ElemNetDefault { get; set; }
        public IPEndPoint? ElemEp4 { get; set; }
        public IPEndPoint? ElemEp6 { get; set; }
        public IPEndPoint? ElemEpNil { get; set; }
        public TimeZoneInfo? ElemTz { get; set; }
        public TimeZoneInfo? ElemTzNil { get; set; }
        public CultureInfo? ElemCi { get; set; }
        public CultureInfo? ElemCiInv { get; set; }
        public CultureInfo? ElemCiNil { get; set; }
        public Complex ElemComplex { get; set; }
        public Complex ElemComplexSpecial { get; set; }
        public Complex ElemComplexDefault { get; set; }
        public ArraySegment<byte> ElemSeg { get; set; }
        public ArraySegment<byte> ElemSegEmpty { get; set; }
        public ArraySegment<byte> ElemSegDefault { get; set; }

        public BigInteger? NullableBigIntPresent { get; set; }
        public BigInteger? NullableBigIntNil { get; set; }
        public Rune? NullableRunePresent { get; set; }
        public Rune? NullableRuneNil { get; set; }
        public IPNetwork? NullableNetPresent { get; set; }
        public IPNetwork? NullableNetNil { get; set; }
        public Complex? NullableComplexPresent { get; set; }
        public Complex? NullableComplexNil { get; set; }
        public ArraySegment<byte>? NullableSegPresent { get; set; }
        public ArraySegment<byte>? NullableSegNil { get; set; }

        public BigInteger[]? BigIntArray { get; set; }
        public List<Rune>? RuneList { get; set; }
        public IPAddress?[]? IpArray { get; set; }
        public List<IPNetwork>? NetList { get; set; }
        public IPEndPoint?[]? EpArray { get; set; }
        public List<TimeZoneInfo?>? TzList { get; set; }
        public CultureInfo?[]? CiArray { get; set; }
        public List<Complex>? ComplexList { get; set; }
        public ArraySegment<byte>[]? SegArray { get; set; }
        public List<BigInteger?>? NullableBigIntList { get; set; }

        [XmlElement("UnwrappedIp", IsUnwrapped = true)]
        public List<IPAddress?>? UnwrappedIps { get; set; }

        [XmlElement("UnwrappedBi", IsUnwrapped = true)]
        public BigInteger[]? UnwrappedBigInts { get; set; }
    }

    private static ModernScalarsEnvelope CreateSampleModernEnvelope(bool includeDefaultRune = false)
    {
        byte[] backing = [0xAA, 0x10, 0x20, 0x30, 0xBB];
        return new ModernScalarsEnvelope
        {
            AttrBigInt = BigInteger.Parse("-1234567890123456789012345678901234567890", CultureInfo.InvariantCulture),
            AttrRune = new Rune('"'),
            AttrIp = IPAddress.Loopback,
            AttrNet = new IPNetwork(IPAddress.Parse("10.0.0.0"), 8),
            AttrEp = new IPEndPoint(IPAddress.IPv6Loopback, 8443),
            AttrTz = TimeZoneInfo.Utc,
            AttrCi = CultureInfo.GetCultureInfo("en-US"),
            AttrCiInv = CultureInfo.InvariantCulture,
            AttrComplex = new Complex(1.5, -2.25),
            AttrSeg = new ArraySegment<byte>(backing, 1, 3),
            NullableAttrBigInt = BigInteger.Parse("999999999999999999999999", CultureInfo.InvariantCulture),
            NullableAttrRune = new Rune(0x1F600),

            ElemBigInt = BigInteger.Pow(10, 80) + 7,
            ElemBigIntDefault = BigInteger.Zero,
            ElemRune = new Rune(0x1F680),
            ElemRuneSpace = new Rune(' '),
            ElemRuneAmp = new Rune('&'),
            ElemRuneDefault = includeDefaultRune ? default : new Rune('X'),
            ElemIp4 = IPAddress.Parse("192.0.2.42"),
            ElemIp6 = IPAddress.Parse("2001:db8::1"),
            ElemIpNil = null,
            ElemNet4 = new IPNetwork(IPAddress.Parse("192.168.0.0"), 16),
            ElemNet6 = new IPNetwork(IPAddress.Parse("2001:db8::"), 32),
            ElemNetDefault = default,
            ElemEp4 = new IPEndPoint(IPAddress.Parse("198.51.100.7"), 443),
            ElemEp6 = new IPEndPoint(IPAddress.Parse("2001:db8::9"), 8080),
            ElemEpNil = null,
            ElemTz = TimeZoneInfo.Utc,
            ElemTzNil = null,
            ElemCi = CultureInfo.GetCultureInfo("fr-FR"),
            ElemCiInv = CultureInfo.InvariantCulture,
            ElemCiNil = null,
            ElemComplex = new Complex(-3.25, 4.5),
            ElemComplexSpecial = new Complex(double.PositiveInfinity, double.NaN),
            ElemComplexDefault = default,
            ElemSeg = new ArraySegment<byte>(backing, 1, 3),
            ElemSegEmpty = new ArraySegment<byte>([]),
            ElemSegDefault = default,

            NullableBigIntPresent = new BigInteger(-42),
            NullableBigIntNil = null,
            NullableRunePresent = new Rune('\t'),
            NullableRuneNil = null,
            NullableNetPresent = new IPNetwork(IPAddress.Parse("10.1.0.0"), 24),
            NullableNetNil = null,
            NullableComplexPresent = new Complex(double.NegativeInfinity, -0.0),
            NullableComplexNil = null,
            NullableSegPresent = new ArraySegment<byte>([1, 2, 3, 4]),
            NullableSegNil = null,

            BigIntArray = [BigInteger.Zero, BigInteger.MinusOne, BigInteger.Pow(2, 128)],
            RuneList = [new Rune('A'), new Rune('<'), new Rune(0x1F600)],
            IpArray = [IPAddress.Loopback, null, IPAddress.Parse("2001:db8::2")],
            NetList = [new IPNetwork(IPAddress.Parse("10.0.0.0"), 8), new IPNetwork(IPAddress.Parse("fe80::"), 10)],
            EpArray = [new IPEndPoint(IPAddress.Loopback, 80), null, new IPEndPoint(IPAddress.IPv6Loopback, 443)],
            TzList = [TimeZoneInfo.Utc, null],
            CiArray = [CultureInfo.InvariantCulture, null, CultureInfo.GetCultureInfo("ja-JP")],
            ComplexList = [new Complex(0, 1), new Complex(double.NaN, double.PositiveInfinity)],
            SegArray = [new ArraySegment<byte>([9, 8]), new ArraySegment<byte>([])],
            NullableBigIntList = [new BigInteger(1), null, BigInteger.Parse("-9999999999999999999", CultureInfo.InvariantCulture)],
            UnwrappedIps = [IPAddress.Parse("127.0.0.1"), IPAddress.Parse("::1")],
            UnwrappedBigInts = [new BigInteger(7), new BigInteger(-8)],
        };
    }

    [Theory]
    [InlineData(XmlIgnoreCondition.Never)]
    [InlineData(XmlIgnoreCondition.WhenWritingNull)]
    [InlineData(XmlIgnoreCondition.WhenWritingDefault)]
    public void ModernBclScalars_FastWriteAndFastRead_MatchGeneralOracle_AcrossAllEngines(XmlIgnoreCondition ignoreCondition)
    {
        XmlSerializerOptions fastOptions = CreateFastOptions(ignoreCondition);
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions(ignoreCondition);

        // Under WhenWritingDefault, default(Rune) (U+0000) MUST be omitted instead of throwing!
        ModernScalarsEnvelope sample = CreateSampleModernEnvelope(includeDefaultRune: ignoreCondition == XmlIgnoreCondition.WhenWritingDefault);
        string expectedXml = XmlSerializer.Serialize(sample, oracleOptions);

        // 4 iterations: hits 1-2 test Interpreted, hits 3-4 test Compiled DynamicMethod!
        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(sample, typeof(ModernScalarsEnvelope), fastOptions, rootInfo: null, out byte[]? utf8));
            Assert.NotNull(utf8);
            Assert.Equal(expectedXml, Encoding.UTF8.GetString(utf8));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8, typeof(ModernScalarsEnvelope), fastOptions, rootInfo: null, out object? parsedObj));
            var parsed = Assert.IsType<ModernScalarsEnvelope>(parsedObj);
            AssertModernEnvelopeEqual(sample, parsed, ignoreCondition);

            // AOT interpreted-deferred fast read path
            Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(utf8, typeof(ModernScalarsEnvelope), fastOptions, rootInfo: null, out object? deferredObj));
            var deferred = Assert.IsType<ModernScalarsEnvelope>(deferredObj);
            AssertModernEnvelopeEqual(sample, deferred, ignoreCondition);

            // CoreXmlWriter & CoreXmlReader fast paths
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastOptions.CreateCandidateWriter(cwStream))
            {
                Assert.True(ReflectionFastWrite.TrySerializeToCoreWriter(cw, sample, typeof(ModernScalarsEnvelope), fastOptions, rootInfo: null));
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            Assert.Equal(expectedXml, cwXml);

            using var cr = fastOptions.CreateReader(new StringReader(cwXml));
            Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(ModernScalarsEnvelope), fastOptions, rootInfo: null, out object? coreObj));
            var coreParsed = Assert.IsType<ModernScalarsEnvelope>(coreObj);
            AssertModernEnvelopeEqual(sample, coreParsed, ignoreCondition);
        }

        if (ignoreCondition == XmlIgnoreCondition.WhenWritingDefault)
        {
            Assert.DoesNotContain("<ElemBigIntDefault", expectedXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<ElemRuneDefault", expectedXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<ElemNetDefault", expectedXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<ElemComplexDefault", expectedXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<ElemSegDefault", expectedXml, StringComparison.Ordinal);
            Assert.Contains("<ElemSegEmpty />", expectedXml, StringComparison.Ordinal);
            Assert.Contains("<ElemCiInv />", expectedXml, StringComparison.Ordinal);
        }
    }

    private static void AssertModernEnvelopeEqual(ModernScalarsEnvelope expected, ModernScalarsEnvelope actual, XmlIgnoreCondition ignoreCondition)
    {
        Assert.Equal(expected.AttrBigInt, actual.AttrBigInt);
        Assert.Equal(expected.AttrRune, actual.AttrRune);
        Assert.Equal(expected.AttrIp, actual.AttrIp);
        Assert.Equal(expected.AttrNet, actual.AttrNet);
        Assert.Equal(expected.AttrEp, actual.AttrEp);
        Assert.Equal(expected.AttrTz!.Id, actual.AttrTz!.Id);
        Assert.Equal(expected.AttrCi!.Name, actual.AttrCi!.Name);
        Assert.Equal(CultureInfo.InvariantCulture, actual.AttrCiInv);
        Assert.Equal(expected.AttrComplex, actual.AttrComplex);
        Assert.Equal(expected.AttrSeg.AsSpan().ToArray(), actual.AttrSeg.AsSpan().ToArray());
        Assert.Equal(expected.NullableAttrBigInt, actual.NullableAttrBigInt);
        Assert.Equal(expected.NullableAttrRune, actual.NullableAttrRune);

        Assert.Equal(expected.ElemBigInt, actual.ElemBigInt);
        Assert.Equal(expected.ElemBigIntDefault, actual.ElemBigIntDefault);
        Assert.Equal(expected.ElemRune, actual.ElemRune);
        Assert.Equal(expected.ElemRuneSpace, actual.ElemRuneSpace);
        Assert.Equal(expected.ElemRuneAmp, actual.ElemRuneAmp);
        Assert.Equal(expected.ElemRuneDefault, actual.ElemRuneDefault);
        Assert.Equal(expected.ElemIp4, actual.ElemIp4);
        Assert.Equal(expected.ElemIp6, actual.ElemIp6);
        Assert.Null(actual.ElemIpNil);
        Assert.Equal(expected.ElemNet4, actual.ElemNet4);
        Assert.Equal(expected.ElemNet6, actual.ElemNet6);
        Assert.Equal(expected.ElemNetDefault, actual.ElemNetDefault);
        Assert.Equal(expected.ElemEp4, actual.ElemEp4);
        Assert.Equal(expected.ElemEp6, actual.ElemEp6);
        Assert.Null(actual.ElemEpNil);
        Assert.Equal(expected.ElemTz!.Id, actual.ElemTz!.Id);
        Assert.Null(actual.ElemTzNil);
        Assert.Equal(expected.ElemCi!.Name, actual.ElemCi!.Name);
        Assert.Equal(CultureInfo.InvariantCulture, actual.ElemCiInv);
        Assert.Null(actual.ElemCiNil);
        Assert.Equal(expected.ElemComplex, actual.ElemComplex);
        Assert.True(double.IsPositiveInfinity(actual.ElemComplexSpecial.Real));
        Assert.True(double.IsNaN(actual.ElemComplexSpecial.Imaginary));
        Assert.Equal(expected.ElemComplexDefault, actual.ElemComplexDefault);
        Assert.Equal(expected.ElemSeg.AsSpan().ToArray(), actual.ElemSeg.AsSpan().ToArray());
        Assert.NotNull(actual.ElemSegEmpty.Array);
        Assert.Empty(actual.ElemSegEmpty.AsSpan().ToArray());
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            Assert.NotNull(actual.ElemSegDefault.Array);
        else
            Assert.Null(actual.ElemSegDefault.Array);

        Assert.Equal(expected.NullableBigIntPresent, actual.NullableBigIntPresent);
        Assert.Null(actual.NullableBigIntNil);
        Assert.Equal(expected.NullableRunePresent, actual.NullableRunePresent);
        Assert.Null(actual.NullableRuneNil);
        Assert.Equal(expected.NullableNetPresent, actual.NullableNetPresent);
        Assert.Null(actual.NullableNetNil);
        Assert.True(double.IsNegativeInfinity(actual.NullableComplexPresent!.Value.Real));
        Assert.True(double.IsNegative(actual.NullableComplexPresent!.Value.Imaginary));
        Assert.Null(actual.NullableComplexNil);
        Assert.Equal(expected.NullableSegPresent!.Value.AsSpan().ToArray(), actual.NullableSegPresent!.Value.AsSpan().ToArray());
        Assert.Null(actual.NullableSegNil);

        Assert.Equal(expected.BigIntArray, actual.BigIntArray);
        Assert.Equal(expected.RuneList, actual.RuneList);
        Assert.Equal(expected.IpArray, actual.IpArray);
        Assert.Equal(expected.NetList, actual.NetList);
        Assert.Equal(expected.EpArray, actual.EpArray);
        Assert.Equal(expected.TzList!.Count, actual.TzList!.Count);
        Assert.Equal(expected.TzList[0]!.Id, actual.TzList[0]!.Id);
        Assert.Null(actual.TzList[1]);
        Assert.Equal(expected.CiArray!.Length, actual.CiArray!.Length);
        Assert.Equal(CultureInfo.InvariantCulture, actual.CiArray[0]);
        Assert.Null(actual.CiArray[1]);
        Assert.Equal("ja-JP", actual.CiArray[2]!.Name);
        Assert.Equal(expected.ComplexList![0], actual.ComplexList![0]);
        Assert.True(double.IsNaN(actual.ComplexList[1].Real) && double.IsPositiveInfinity(actual.ComplexList[1].Imaginary));
        Assert.Equal(2, actual.SegArray!.Length);
        Assert.Equal(expected.SegArray![0].AsSpan().ToArray(), actual.SegArray[0].AsSpan().ToArray());
        Assert.NotNull(actual.SegArray[1].Array);
        Assert.Empty(actual.SegArray[1].AsSpan().ToArray());
        Assert.Equal(expected.NullableBigIntList, actual.NullableBigIntList);
        Assert.Equal(expected.UnwrappedIps, actual.UnwrappedIps);
        Assert.Equal(expected.UnwrappedBigInts, actual.UnwrappedBigInts);
    }

    // -------------------------------------------------------------------------
    // 2. Root Scalars (including ReadOnlyIPAddress singletons & prefixed QNames)
    //    and Root Collections
    // -------------------------------------------------------------------------

    [Fact]
    public void RootModernScalars_AndReadOnlyIPAddressSingletons_EngageFastPathWithParity()
    {
        XmlSerializerOptions fastOptions = CreateFastOptions();
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions();

        object?[] cases =
        [
            BigInteger.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture),
            new Rune(' '),
            IPAddress.Loopback,
            IPAddress.IPv6Loopback,
            IPAddress.Any,
            IPAddress.Parse("192.0.2.1"),
            new IPNetwork(IPAddress.Parse("10.0.0.0"), 8),
            new IPEndPoint(IPAddress.IPv6Loopback, 443),
            TimeZoneInfo.Utc,
            CultureInfo.InvariantCulture,
            CultureInfo.GetCultureInfo("de-DE"),
            new Complex(3.5, -1.25),
            new ArraySegment<byte>([1, 2, 3, 4], 1, 2),
            new ArraySegment<byte>([]),
            new XmlQualifiedName("Widget", "urn:root:q"),
            XmlQualifiedName.Empty,
            new XmlExpandedName("Gadget", "urn:root:e"),
            Scalar.EmptyExpandedName,
        ];

        foreach (object? sample in cases)
        {
            Type declaredType = sample is IPAddress ? typeof(IPAddress) : sample!.GetType();
            string expectedXml = XmlSerializer.Serialize(sample, declaredType, oracleOptions);

            Assert.True(ReflectionFastWrite.TrySerializeToBytes(sample, declaredType, fastOptions, rootInfo: null, out byte[]? utf8));
            Assert.NotNull(utf8);
            Assert.Equal(expectedXml, Encoding.UTF8.GetString(utf8));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8, declaredType, fastOptions, rootInfo: null, out object? roundTripped));
            Assert.NotNull(roundTripped);
            if (sample is ArraySegment<byte> seg)
            {
                var rtSeg = Assert.IsType<ArraySegment<byte>>(roundTripped);
                Assert.NotNull(rtSeg.Array);
                Assert.Equal(seg.AsSpan().ToArray(), rtSeg.AsSpan().ToArray());
            }
            else
            {
                Assert.Equal(sample, roundTripped);
            }
        }

        // Prefixed root XmlQualifiedName & XmlExpandedName via options.Namespaces
        var ns = new XmlSerializerNamespaces();
        ns.Add("p", "urn:prebound");
        XmlSerializerOptions prefixedFast = CreateFastOptions(namespaces: ns);
        XmlSerializerOptions prefixedOracle = CreateGeneralOracleOptions(namespaces: ns);

        var boundQ = new XmlQualifiedName("Bound", "urn:prebound");
        string expectedBoundQ = XmlSerializer.Serialize(boundQ, prefixedOracle);
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(boundQ, typeof(XmlQualifiedName), prefixedFast, rootInfo: null, out byte[]? boundQBytes));
        Assert.Equal(expectedBoundQ, Encoding.UTF8.GetString(boundQBytes!));
        Assert.Contains(">p:Bound<", expectedBoundQ, StringComparison.Ordinal);
        Assert.True(ReflectionFastRead.TryDeserializeSpan(boundQBytes!, typeof(XmlQualifiedName), prefixedFast, rootInfo: null, out object? rtBoundQ));
        Assert.Equal(boundQ, rtBoundQ);

        var unboundE = new XmlExpandedName("Unbound", "urn:other");
        string expectedUnboundE = XmlSerializer.Serialize(unboundE, prefixedOracle);
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(unboundE, typeof(XmlExpandedName), prefixedFast, rootInfo: null, out byte[]? unboundEBytes));
        Assert.Equal(expectedUnboundE, Encoding.UTF8.GetString(unboundEBytes!));
        Assert.Contains("xmlns:q1=\"urn:other\"", expectedUnboundE, StringComparison.Ordinal);
        Assert.True(ReflectionFastRead.TryDeserializeSpan(unboundEBytes!, typeof(XmlExpandedName), prefixedFast, rootInfo: null, out object? rtUnboundE));
        Assert.Equal(unboundE, rtUnboundE);

        // Null root XmlQualifiedName with prefixed namespaces
        string expectedNilQ = XmlSerializer.Serialize((XmlQualifiedName?)null, typeof(XmlQualifiedName), prefixedOracle);
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(null, typeof(XmlQualifiedName), prefixedFast, rootInfo: null, out byte[]? nilQBytes));
        Assert.Equal(expectedNilQ, Encoding.UTF8.GetString(nilQBytes!));
        Assert.True(ReflectionFastRead.TryDeserializeSpan(nilQBytes!, typeof(XmlQualifiedName), prefixedFast, rootInfo: null, out object? rtNilQ));
        Assert.Null(rtNilQ);
    }

    [Fact]
    public void RootModernScalarCollections_EngageFastPathWithParity()
    {
        XmlSerializerOptions fastOptions = CreateFastOptions();
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions();

        VerifyRootCollection(new IPAddress?[] { IPAddress.Loopback, null, IPAddress.Parse("2001:db8::1") }, fastOptions, oracleOptions);
        VerifyRootCollection(new List<TimeZoneInfo?> { TimeZoneInfo.Utc, null }, fastOptions, oracleOptions);
        VerifyRootCollection(new XmlQualifiedName?[] { new("A", "urn:a"), null, XmlQualifiedName.Empty, new("B", "") }, fastOptions, oracleOptions);
        VerifyRootCollection(new List<XmlExpandedName?> { new("X", "urn:x"), null, Scalar.EmptyExpandedName }, fastOptions, oracleOptions);
        VerifyRootCollection(new BigInteger[] { BigInteger.Zero, BigInteger.Pow(10, 40) }, fastOptions, oracleOptions);
        VerifyRootCollection(new Rune[] { new(' '), new('&'), new(0x1F600) }, fastOptions, oracleOptions);
        VerifyRootCollection(new ArraySegment<byte>[] { new([1, 2, 3]), new([]) }, fastOptions, oracleOptions);
        VerifyRootCollection(ImmutableArray.Create<CultureInfo?>(CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo("en-US")), fastOptions, oracleOptions);
    }

    private static void VerifyRootCollection<T>(T value, XmlSerializerOptions fastOptions, XmlSerializerOptions oracleOptions)
    {
        string expectedXml = XmlSerializer.Serialize(value, oracleOptions);
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(value, typeof(T), fastOptions, rootInfo: null, out byte[]? utf8));
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(utf8!));
        Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(T), fastOptions, rootInfo: null, out object? parsed));
        Assert.NotNull(parsed);
        // Re-serialize parsed via oracle to verify value equality cleanly across all element types.
        Assert.Equal(expectedXml, XmlSerializer.Serialize(parsed, typeof(T), oracleOptions));
    }

    // -------------------------------------------------------------------------
    // 3. [XmlText] Support & Nullable Empty-Throw Parity
    // -------------------------------------------------------------------------

    public sealed class RuneTextDoc
    {
        [XmlAttribute("k")]
        public string? Key { get; set; }

        [XmlText]
        public Rune Value { get; set; }
    }

    public sealed class CultureTextDoc
    {
        [XmlText]
        public CultureInfo Value { get; set; } = CultureInfo.InvariantCulture;
    }

    public sealed class NullableSegmentTextDoc
    {
        [XmlText]
        public ArraySegment<byte>? Data { get; set; }
    }

    [XmlRoot("Code", Namespace = "urn:doc")]
    public sealed class QNameTextDoc
    {
        [XmlAttribute("tag")]
        public XmlQualifiedName? Tag { get; set; }

        [XmlAttribute("label")]
        public string? Label { get; set; }

        [XmlText]
        public XmlExpandedName? Target { get; set; }
    }

    [Fact]
    public void XmlText_ModernScalarsAndQNames_EngageFastPathWithParity()
    {
        XmlSerializerOptions fastOptions = CreateFastOptions();
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions();

        // Rune [XmlText] with whitespace and XML special char
        foreach (Rune r in new[] { new Rune(' '), new Rune('\t'), new Rune('&'), new Rune('<'), new Rune(0x1F600) })
        {
            var doc = new RuneTextDoc { Key = "k1", Value = r };
            string expected = XmlSerializer.Serialize(doc, oracleOptions);
            for (int iter = 0; iter < 4; iter++)
            {
                Assert.True(ReflectionFastWrite.TrySerializeToBytes(doc, typeof(RuneTextDoc), fastOptions, rootInfo: null, out byte[]? utf8));
                Assert.Equal(expected, Encoding.UTF8.GetString(utf8!));
                Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(RuneTextDoc), fastOptions, rootInfo: null, out object? rtObj));
                Assert.Equal(r, Assert.IsType<RuneTextDoc>(rtObj).Value);
            }
        }

        // CultureInfo.InvariantCulture [XmlText] round-trips empty text
        var ciDoc = new CultureTextDoc { Value = CultureInfo.InvariantCulture };
        string expectedCi = XmlSerializer.Serialize(ciDoc, oracleOptions);
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(ciDoc, typeof(CultureTextDoc), fastOptions, rootInfo: null, out byte[]? ciUtf8));
        Assert.Equal(expectedCi, Encoding.UTF8.GetString(ciUtf8!));
        Assert.True(ReflectionFastRead.TryDeserializeSpan(ciUtf8!, typeof(CultureTextDoc), fastOptions, rootInfo: null, out object? rtCi));
        Assert.Equal(CultureInfo.InvariantCulture, Assert.IsType<CultureTextDoc>(rtCi).Value);

        // Nullable ArraySegment<byte> empty [XmlText] MUST throw XmlProcessingException just like oracle!
        var emptyNullableSeg = new NullableSegmentTextDoc { Data = new ArraySegment<byte>([]) };
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(emptyNullableSeg, oracleOptions));
        Assert.Throws<XmlProcessingException>(() => ReflectionFastWrite.TrySerializeToBytes(emptyNullableSeg, typeof(NullableSegmentTextDoc), fastOptions, rootInfo: null, out _));

        // QName attribute + QName [XmlText] sharing unbound namespace + different unbound namespace + default namespace!
        var qDoc = new QNameTextDoc
        {
            Tag = new XmlQualifiedName("AttrName", "urn:shared"),
            Label = "v1",
            Target = new XmlExpandedName("BodyName", "urn:shared"),
        };
        string expectedQDoc = XmlSerializer.Serialize(qDoc, oracleOptions);
        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(qDoc, typeof(QNameTextDoc), fastOptions, rootInfo: null, out byte[]? qUtf8));
            Assert.Equal(expectedQDoc, Encoding.UTF8.GetString(qUtf8!));
            Assert.True(ReflectionFastRead.TryDeserializeSpan(qUtf8!, typeof(QNameTextDoc), fastOptions, rootInfo: null, out object? rtQObj));
            var rtQ = Assert.IsType<QNameTextDoc>(rtQObj);
            Assert.Equal(qDoc.Tag, rtQ.Tag);
            Assert.Equal(qDoc.Label, rtQ.Label);
            Assert.Equal(qDoc.Target, rtQ.Target);
        }

        // Distinct unbound namespace on [XmlText] -> gets q2!
        var qDoc2 = new QNameTextDoc
        {
            Tag = new XmlQualifiedName("AttrName", "urn:attr-only"),
            Label = "v2",
            Target = new XmlExpandedName("BodyName", "urn:text-only"),
        };
        string expectedQDoc2 = XmlSerializer.Serialize(qDoc2, oracleOptions);
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(qDoc2, typeof(QNameTextDoc), fastOptions, rootInfo: null, out byte[]? q2Utf8));
        Assert.Equal(expectedQDoc2, Encoding.UTF8.GetString(q2Utf8!));
        Assert.Contains("xmlns:q1=\"urn:attr-only\"", expectedQDoc2, StringComparison.Ordinal);
        Assert.Contains("xmlns:q2=\"urn:text-only\"", expectedQDoc2, StringComparison.Ordinal);
        Assert.True(ReflectionFastRead.TryDeserializeSpan(q2Utf8!, typeof(QNameTextDoc), fastOptions, rootInfo: null, out object? rtQ2Obj));
        var rtQ2 = Assert.IsType<QNameTextDoc>(rtQ2Obj);
        Assert.Equal(qDoc2.Tag, rtQ2.Tag);
        Assert.Equal(qDoc2.Target, rtQ2.Target);
    }

    // -------------------------------------------------------------------------
    // 4. Rune Whitespace, Entity Normalization & Illegal XML 1.0 Rejection
    // -------------------------------------------------------------------------

    public sealed class RuneEdgeDoc
    {
        [XmlAttribute("a")]
        public Rune Attr { get; set; }

        public Rune Space { get; set; }
        public Rune CrEntity { get; set; }
        public Rune CrlfNorm { get; set; }
        public Rune AmpEntity { get; set; }
    }

    [Fact]
    public void Rune_WhitespaceEntitiesAndIllegalXmlChars_MatchSpec()
    {
        XmlSerializerOptions fastOptions = CreateFastOptions();
        byte[] xml = "<RuneEdgeDoc a=\"&#x20;\"><Space> </Space><CrEntity>&#xD;</CrEntity><CrlfNorm>\r\n</CrlfNorm><AmpEntity>&amp;</AmpEntity></RuneEdgeDoc>"u8.ToArray();

        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastRead.TryDeserializeSpan(xml, typeof(RuneEdgeDoc), fastOptions, rootInfo: null, out object? obj));
            var doc = Assert.IsType<RuneEdgeDoc>(obj);
            Assert.Equal(new Rune(' '), doc.Attr);
            Assert.Equal(new Rune(' '), doc.Space);
            Assert.Equal(new Rune('\r'), doc.CrEntity);
            Assert.Equal(new Rune('\n'), doc.CrlfNorm);
            Assert.Equal(new Rune('&'), doc.AmpEntity);
        }

        // Self-closing <Space /> must fail on fast read (and throw FormatException via XmlSerializer)
        byte[] emptyRuneXml = "<RuneEdgeDoc a=\"x\"><Space /><CrEntity>a</CrEntity><CrlfNorm>a</CrlfNorm><AmpEntity>a</AmpEntity></RuneEdgeDoc>"u8.ToArray();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(emptyRuneXml, typeof(RuneEdgeDoc), fastOptions, rootInfo: null, out _));
        Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<RuneEdgeDoc>(emptyRuneXml, fastOptions));

        // Illegal XML 1.0 runes throw XmlProcessingException on write when not omitted
        foreach (Rune bad in new[] { default(Rune), new Rune(0x0B), new Rune(0xFFFE) })
        {
            var badDoc = new RuneTextDoc { Value = bad };
            Assert.Throws<XmlProcessingException>(() => ReflectionFastWrite.TrySerializeToBytes(badDoc, typeof(RuneTextDoc), fastOptions, rootInfo: null, out _));
        }
    }

    // -------------------------------------------------------------------------
    // 5. Security Bounds, Anti-Shorthand, RFC 4648 Pad Bits, Culture Invariance
    // -------------------------------------------------------------------------

    public sealed class SecurityBoundsDoc
    {
        public BigInteger Big { get; set; }
        public IPAddress? Ip { get; set; }
        public IPNetwork Net { get; set; }
        public IPEndPoint? Ep { get; set; }
        public TimeZoneInfo? Tz { get; set; }
        public CultureInfo? Ci { get; set; }
        public Complex Cx { get; set; }
        public ArraySegment<byte> Seg { get; set; }
    }

    [Fact]
    public void ModernScalars_SecurityBounds_StrictValidation_AndCultureInvariance()
    {
        XmlSerializerOptions fastOptions = CreateFastOptions();

        // BigInteger DoS bounds: 16,384 zeros OK, 10,000 sig digits OK, 16,385 raw length rejected, 10,001 sig digits rejected
        string zeros16384 = new('0', 16_384);
        byte[] zerosXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Big>{zeros16384}</Big></SecurityBoundsDoc>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(zerosXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out object? zeroObj));
        Assert.Equal(BigInteger.Zero, Assert.IsType<SecurityBoundsDoc>(zeroObj).Big);

        string spacesAndOne16384 = new string(' ', 16_383) + "1";
        byte[] spacesOkXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Big>{spacesAndOne16384}</Big></SecurityBoundsDoc>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(spacesOkXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out object? oneObj));
        Assert.Equal(BigInteger.One, Assert.IsType<SecurityBoundsDoc>(oneObj).Big);

        string tooLongRaw = new string(' ', 16_384) + "1";
        byte[] tooLongXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Big>{tooLongRaw}</Big></SecurityBoundsDoc>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(tooLongXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _));
        Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(tooLongXml, fastOptions));

        string tooManyDigits = "1" + new string('0', 10_000);
        byte[] tooManyDigitsXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Big>{tooManyDigits}</Big></SecurityBoundsDoc>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(tooManyDigitsXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _));
        Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(tooManyDigitsXml, fastOptions));

        // Non-ASCII digits rejected
        byte[] arabicDigitsXml = Encoding.UTF8.GetBytes("<SecurityBoundsDoc><Big>\u0661\u0662\u0663</Big></SecurityBoundsDoc>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(arabicDigitsXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _));
        Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(arabicDigitsXml, fastOptions));

        // Anti-shorthand IPAddress / IPNetwork / IPEndPoint
        foreach (string badIp in new[] { "127.1", "0177.0.0.1", "01.2.3.4", "256.0.0.1" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Ip>{badIp}</Ip></SecurityBoundsDoc>");
            Assert.False(ReflectionFastRead.TryDeserializeSpan(badXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _));
            Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(badXml, fastOptions));
        }

        // IPv6 scope ID allowed
        byte[] scopeIpXml = "<SecurityBoundsDoc><Ip>fe80::1%12</Ip></SecurityBoundsDoc>"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpan(scopeIpXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out object? scopeIpObj));
        Assert.Equal(IPAddress.Parse("fe80::1%12"), Assert.IsType<SecurityBoundsDoc>(scopeIpObj).Ip);

        // Bad IPNetwork & IPEndPoint
        foreach (string badNet in new[] { "10.0.0.0/08", "10.0.0.0/33", "2001:db8::/129", "127.1/8" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Net>{badNet}</Net></SecurityBoundsDoc>");
            Assert.False(ReflectionFastRead.TryDeserializeSpan(badXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _));
            Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(badXml, fastOptions));
        }
        foreach (string badEp in new[] { "127.0.0.1:080", "127.1:80", "::1:80" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Ep>{badEp}</Ep></SecurityBoundsDoc>");
            Assert.False(ReflectionFastRead.TryDeserializeSpan(badXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _));
            Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(badXml, fastOptions));
        }

        // TimeZoneInfo path traversal rejected & privacy-safe error
        const string tzSecret = "../secret-zone-sentinel-xyz";
        byte[] badTzXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Tz>{tzSecret}</Tz></SecurityBoundsDoc>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(badTzXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _));
        FormatException tzEx = Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(badTzXml, fastOptions));
        Assert.DoesNotContain(tzSecret, tzEx.Message, StringComparison.Ordinal);

        // CultureInfo empty vs whitespace & ICU private-use rejection
        byte[] emptyCiXml = "<SecurityBoundsDoc><Ci /></SecurityBoundsDoc>"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpan(emptyCiXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out object? emptyCiObj));
        Assert.Equal(CultureInfo.InvariantCulture, Assert.IsType<SecurityBoundsDoc>(emptyCiObj).Ci);

        foreach (string badCi in new[] { "   ", "x-custom-secret", "en-x-private", "en-u-ca-gregory" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Ci>{badCi}</Ci></SecurityBoundsDoc>");
            Assert.False(ReflectionFastRead.TryDeserializeSpan(badXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _));
            FormatException ciEx = Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(badXml, fastOptions));
            if (badCi.Trim().Length > 0)
                Assert.DoesNotContain(badCi.Trim(), ciEx.Message, StringComparison.Ordinal);
        }

        // ArraySegment<byte>: RFC 4648 §3.5 non-zero pad bits MUST fail on both net10.0 & net11.0; spaced valid base64 MUST pass!
        foreach (string badB64 in new[] { "Zh==", "Zm9=", "Zg==\u00A0" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Seg>{badB64}</Seg></SecurityBoundsDoc>");
            Assert.False(ReflectionFastRead.TryDeserializeSpan(badXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _));
            Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(badXml, fastOptions));
        }

        byte[] spacedB64Xml = "<SecurityBoundsDoc><Seg> A Q I \n D </Seg></SecurityBoundsDoc>"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpan(spacedB64Xml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out object? spacedObj));
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.IsType<SecurityBoundsDoc>(spacedObj).Seg.AsSpan().ToArray());

        // Culture invariance (fr-FR uses comma decimal separator!)
        CultureInfo prevCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var doc = new SecurityBoundsDoc
            {
                Big = new BigInteger(-123456),
                Cx = new Complex(1.5, -2.75),
                Seg = new ArraySegment<byte>([1, 2, 3]),
            };
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(doc, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out byte[]? frUtf8));
            string frXml = Encoding.UTF8.GetString(frUtf8!);
            Assert.Contains("<Cx>1.5,-2.75</Cx>", frXml, StringComparison.Ordinal);
            Assert.True(ReflectionFastRead.TryDeserializeSpan(frUtf8!, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out object? rtFr));
            Assert.Equal(doc.Cx, Assert.IsType<SecurityBoundsDoc>(rtFr).Cx);
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
        }
    }

    // -------------------------------------------------------------------------
    // 6. Prefix-Aware XmlQualifiedName & XmlExpandedName Deep Tests
    // -------------------------------------------------------------------------

    [XmlRoot("QNameEnvelope", Namespace = "urn:env")]
    public sealed class QNameEnvelope
    {
        [XmlAttribute("boundAttr")]
        public XmlQualifiedName? BoundAttr { get; set; }

        [XmlAttribute("expAttr")]
        public XmlExpandedName? ExpandedAttr { get; set; }

        public XmlQualifiedName? DefaultNsQ { get; set; }
        public XmlQualifiedName? BoundPrefixQ { get; set; }
        public XmlQualifiedName? UnboundQ { get; set; }
        public XmlQualifiedName? EmptyNsQ { get; set; }
        public XmlQualifiedName? EmptyQ { get; set; }
        public XmlQualifiedName? NilQ { get; set; }
        public XmlQualifiedName? XmlLangQ { get; set; }

        public XmlExpandedName? BoundPrefixE { get; set; }
        public XmlExpandedName? UnboundE { get; set; }
        public XmlExpandedName? EmptyE { get; set; }
        public XmlExpandedName? NilE { get; set; }

        public XmlQualifiedName?[]? QArray { get; set; }
        public List<XmlExpandedName?>? EList { get; set; }

        [XmlElement("UnwrappedQ", IsUnwrapped = true)]
        public List<XmlQualifiedName?>? UnwrappedQs { get; set; }

        public QNameNestedChild? Child { get; set; }
    }

    public sealed class QNameNestedChild
    {
        [XmlAttribute("cAttr")]
        public XmlQualifiedName? ChildAttr { get; set; }

        public XmlQualifiedName? ChildElem { get; set; }
        public XmlExpandedName? ChildExp { get; set; }
    }

    [Fact]
    public void QNameAndExpandedName_PreboundUnboundNestedAndCollections_MatchOracleAcrossAllEngines()
    {
        var ns = new XmlSerializerNamespaces();
        ns.Add("env", "urn:env");
        ns.Add("p", "urn:prebound-p");
        ns.Add("alt", "urn:alt");

        XmlSerializerOptions fastOptions = CreateFastOptions(namespaces: ns);
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions(namespaces: ns);

        var sample = new QNameEnvelope
        {
            BoundAttr = new XmlQualifiedName("FromP", "urn:prebound-p"),
            ExpandedAttr = new XmlExpandedName("FromAlt", "urn:alt"),
            DefaultNsQ = new XmlQualifiedName("InEnv", "urn:env"),
            BoundPrefixQ = new XmlQualifiedName("CodeP", "urn:prebound-p"),
            UnboundQ = new XmlQualifiedName("Dynamic", "urn:unbound-elem"),
            EmptyNsQ = new XmlQualifiedName("NoNs", ""),
            EmptyQ = XmlQualifiedName.Empty,
            NilQ = null,
            XmlLangQ = new XmlQualifiedName("lang", "http://www.w3.org/XML/1998/namespace"),
            BoundPrefixE = new XmlExpandedName("ExpP", "urn:prebound-p"),
            UnboundE = new XmlExpandedName("ExpDyn", "urn:unbound-exp"),
            EmptyE = Scalar.EmptyExpandedName,
            NilE = null,
            QArray = [new XmlQualifiedName("A1", "urn:prebound-p"), null, new XmlQualifiedName("A2", "urn:arr-dyn"), XmlQualifiedName.Empty],
            EList = [new XmlExpandedName("E1", "urn:alt"), new XmlExpandedName("E2", "urn:list-dyn")],
            UnwrappedQs = [new XmlQualifiedName("U1", "urn:prebound-p"), new XmlQualifiedName("U2", "urn:unwrapped-dyn")],
            Child = new QNameNestedChild
            {
                ChildAttr = new XmlQualifiedName("ChildAttrShared", "urn:child-shared"),
                ChildElem = new XmlQualifiedName("ChildElemReusesQ1", "urn:child-shared"),
                ChildExp = new XmlExpandedName("ChildExpBound", "urn:prebound-p"),
            },
        };

        string expectedXml = XmlSerializer.Serialize(sample, oracleOptions);
        Assert.Contains("boundAttr=\"p:FromP\"", expectedXml, StringComparison.Ordinal);
        Assert.Contains("expAttr=\"alt:FromAlt\"", expectedXml, StringComparison.Ordinal);
        Assert.Contains("xmlns:q1=\"urn:unbound-elem\"", expectedXml, StringComparison.Ordinal);
        Assert.Contains("xmlns:q1=\"urn:child-shared\" cAttr=\"q1:ChildAttrShared\"", expectedXml, StringComparison.Ordinal);
        Assert.Contains("<ChildElem>q1:ChildElemReusesQ1</ChildElem>", expectedXml, StringComparison.Ordinal);
        Assert.Contains("<XmlLangQ>xml:lang</XmlLangQ>", expectedXml, StringComparison.Ordinal);
        Assert.Contains("<EmptyNsQ>NoNs</EmptyNsQ>", expectedXml, StringComparison.Ordinal);

        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(sample, typeof(QNameEnvelope), fastOptions, rootInfo: null, out byte[]? utf8));
            Assert.Equal(expectedXml, Encoding.UTF8.GetString(utf8!));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(QNameEnvelope), fastOptions, rootInfo: null, out object? rtObj));
            AssertQNameEnvelopeEqual(sample, Assert.IsType<QNameEnvelope>(rtObj));

            Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(utf8!, typeof(QNameEnvelope), fastOptions, rootInfo: null, out object? defObj));
            AssertQNameEnvelopeEqual(sample, Assert.IsType<QNameEnvelope>(defObj));

            using var cr = fastOptions.CreateReader(new StringReader(expectedXml));
            Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(QNameEnvelope), fastOptions, rootInfo: null, out object? crObj));
            AssertQNameEnvelopeEqual(sample, Assert.IsType<QNameEnvelope>(crObj));
        }

        // Also test CoreXmlWriter & CoreXmlReader fast paths without options.Namespaces (default ns + synthetic q1/q2!)
        XmlSerializerOptions plainFast = CreateFastOptions();
        XmlSerializerOptions plainOracle = CreateGeneralOracleOptions();
        string expectedPlain = XmlSerializer.Serialize(sample, plainOracle);
        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(sample, typeof(QNameEnvelope), plainFast, rootInfo: null, out byte[]? plainUtf8));
            Assert.Equal(expectedPlain, Encoding.UTF8.GetString(plainUtf8!));

            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = plainFast.CreateCandidateWriter(cwStream))
            {
                Assert.True(ReflectionFastWrite.TrySerializeToCoreWriter(cw, sample, typeof(QNameEnvelope), plainFast, rootInfo: null));
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            Assert.Equal(expectedPlain, cwXml);

            using var crPlain = plainFast.CreateReader(new StringReader(cwXml));
            Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(crPlain, typeof(QNameEnvelope), plainFast, rootInfo: null, out object? crPlainObj));
            AssertQNameEnvelopeEqual(sample, Assert.IsType<QNameEnvelope>(crPlainObj));
        }

        // Indented write parity + MemoryStream + IBufferWriter<byte> fast write parity for QNameEnvelope
        XmlSerializerOptions indentedFast = CreateFastOptions(namespaces: ns, writeIndented: true);
        XmlSerializerOptions indentedOracle = CreateGeneralOracleOptions(namespaces: ns, writeIndented: true);
        string expectedIndented = XmlSerializer.Serialize(sample, indentedOracle);
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(sample, typeof(QNameEnvelope), indentedFast, rootInfo: null, out byte[]? indentedUtf8));
        Assert.Equal(expectedIndented, Encoding.UTF8.GetString(indentedUtf8!));
        Assert.True(ReflectionFastRead.TryDeserializeSpan(indentedUtf8!, typeof(QNameEnvelope), indentedFast, rootInfo: null, out object? indentedRt));
        AssertQNameEnvelopeEqual(sample, Assert.IsType<QNameEnvelope>(indentedRt));

        var abw = new ArrayBufferWriter<byte>();
        Assert.True(ReflectionFastWrite.TrySerializeToBufferWriterBounded(sample, typeof(QNameEnvelope), fastOptions, rootInfo: null, abw, int.MaxValue));
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(abw.WrittenSpan));

        using var ms = new MemoryStream();
        Assert.True(ReflectionFastWrite.TrySerializeToStream(ms, sample, typeof(QNameEnvelope), fastOptions, rootInfo: null));
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(ms.ToArray()));
    }

    private static void AssertQNameEnvelopeEqual(QNameEnvelope expected, QNameEnvelope actual)
    {
        Assert.Equal(expected.BoundAttr, actual.BoundAttr);
        Assert.Equal(expected.ExpandedAttr, actual.ExpandedAttr);
        Assert.Equal(expected.DefaultNsQ, actual.DefaultNsQ);
        Assert.Equal(expected.BoundPrefixQ, actual.BoundPrefixQ);
        Assert.Equal(expected.UnboundQ, actual.UnboundQ);
        Assert.Equal(expected.EmptyNsQ, actual.EmptyNsQ);
        Assert.Equal(expected.EmptyQ, actual.EmptyQ);
        Assert.Null(actual.NilQ);
        Assert.Equal(expected.XmlLangQ, actual.XmlLangQ);
        Assert.Equal(expected.BoundPrefixE, actual.BoundPrefixE);
        Assert.Equal(expected.UnboundE, actual.UnboundE);
        Assert.Equal(expected.EmptyE, actual.EmptyE);
        Assert.Null(actual.NilE);
        Assert.Equal(expected.QArray, actual.QArray);
        Assert.Equal(expected.EList, actual.EList);
        Assert.Equal(expected.UnwrappedQs, actual.UnwrappedQs);
        Assert.NotNull(actual.Child);
        Assert.Equal(expected.Child!.ChildAttr, actual.Child!.ChildAttr);
        Assert.Equal(expected.Child.ChildElem, actual.Child.ChildElem);
        Assert.Equal(expected.Child.ChildExp, actual.Child.ChildExp);
    }

    public sealed class UnboundAttrCollisionDoc
    {
        [XmlAttribute("type")]
        public XmlQualifiedName? TypeAttr { get; set; }

        [XmlElement("Child", Namespace = "urn:collision")]
        public string? Child { get; set; }
    }

    [Fact]
    public void QName_UnboundAttrCollidingWithChildElementNamespace_DeclinesCleanlyWithParity()
    {
        XmlSerializerOptions fastOptions = CreateFastOptions();
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions();

        // When unbound attr declares xmlns:q1="urn:collision", general writer reuses prefix q1 for <q1:Child>!
        // Fast write MUST decline so the general writer produces exact byte-for-byte parity.
        var colliding = new UnboundAttrCollisionDoc
        {
            TypeAttr = new XmlQualifiedName("Foo", "urn:collision"),
            Child = "hello",
        };
        string expected = XmlSerializer.Serialize(colliding, oracleOptions);
        string actual = XmlSerializer.Serialize(colliding, fastOptions);
        Assert.Equal(expected, actual);
        Assert.Contains("<q1:Child>hello</q1:Child>", actual, StringComparison.Ordinal);

        // Fast read MUST round-trip the colliding document cleanly!
        byte[] xmlBytes = Encoding.UTF8.GetBytes(actual);
        Assert.True(ReflectionFastRead.TryDeserializeSpan(xmlBytes, typeof(UnboundAttrCollisionDoc), fastOptions, rootInfo: null, out object? rtObj));
        var rt = Assert.IsType<UnboundAttrCollisionDoc>(rtObj);
        Assert.Equal(colliding.TypeAttr, rt.TypeAttr);
        Assert.Equal("hello", rt.Child);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QName_RootCollectionOfUnboundAttrCollisionDocs_DeclinesCleanlyWithParity(bool writeIndented)
    {
        XmlSerializerOptions fastOptions = CreateFastOptions(writeIndented: writeIndented);
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions(writeIndented: writeIndented);

        UnboundAttrCollisionDoc[] arr =
        [
            new UnboundAttrCollisionDoc { TypeAttr = new XmlQualifiedName("Foo", "urn:collision"), Child = "hello" },
            new UnboundAttrCollisionDoc { TypeAttr = new XmlQualifiedName("Bar", "urn:other"), Child = "world" },
        ];
        List<UnboundAttrCollisionDoc> list = [.. arr];

        string expectedArr = XmlSerializer.Serialize(arr, oracleOptions);
        Assert.Contains("<q1:Child>hello</q1:Child>", expectedArr, StringComparison.Ordinal);
        Assert.False(ReflectionFastWrite.TrySerializeToBytes(arr, typeof(UnboundAttrCollisionDoc[]), fastOptions, rootInfo: null, out _));
        Assert.Equal(expectedArr, XmlSerializer.Serialize(arr, fastOptions));
        Assert.Equal(expectedArr, Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(arr, fastOptions)));

        using (var ms = new MemoryStream())
        {
            XmlSerializer.Serialize(ms, arr, fastOptions);
            Assert.Equal(expectedArr, Encoding.UTF8.GetString(ms.ToArray()));
        }
        var abw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(abw, arr, fastOptions);
        Assert.Equal(expectedArr, Encoding.UTF8.GetString(abw.WrittenSpan));

        string expectedList = XmlSerializer.Serialize(list, oracleOptions);
        Assert.Contains("<q1:Child>hello</q1:Child>", expectedList, StringComparison.Ordinal);
        Assert.False(ReflectionFastWrite.TrySerializeToBytes(list, typeof(List<UnboundAttrCollisionDoc>), fastOptions, rootInfo: null, out _));
        Assert.Equal(expectedList, XmlSerializer.Serialize(list, fastOptions));
        Assert.Equal(expectedList, Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(list, fastOptions)));
    }

    public sealed class OuterFourthEditionQNameDoc
    {
        public string? Label { get; set; }
        public InnerFourthEditionQNameChild? Child { get; set; }
    }

    public sealed class InnerFourthEditionQNameChild
    {
        public XmlQualifiedName? Code { get; set; }
    }

    [Fact]
    public void CoreXmlWriter_FourthEdition_PreservesNestedQNameValidationAcrossCompiledIterations()
    {
        XmlSerializerOptions fourthFast = CreateFastOptions(edition: Xml10Edition.Fourth);
        XmlSerializerOptions fourthOracle = CreateGeneralOracleOptions(edition: Xml10Edition.Fourth);

        var valid = new OuterFourthEditionQNameDoc
        {
            Label = "ok",
            Child = new InnerFourthEditionQNameChild { Code = new XmlQualifiedName("Valid4e", "urn:four") },
        };
        string expectedValid = XmlSerializer.Serialize(valid, fourthOracle);

        // Run 4 iterations so CoreWriterHitCount crosses >= 2; valid 4e QNames succeed with exact parity.
        for (int iter = 0; iter < 4; iter++)
        {
            using var ms = new MemoryStream();
            using (CoreXmlWriter cw = fourthFast.CreateCandidateWriter(ms))
            {
                Assert.True(ReflectionFastWrite.TrySerializeToCoreWriter(cw, valid, typeof(OuterFourthEditionQNameDoc), fourthFast, rootInfo: null));
                cw.Flush();
            }
            Assert.Equal(expectedValid, Encoding.UTF8.GetString(ms.ToArray()));
        }

        // Now serialize a 5e-only NCName (\u0370Name) inside the nested child for 4 more iterations:
        // Fourth-edition validation MUST still throw ArgumentException on every iteration!
        var fifthOnly = new OuterFourthEditionQNameDoc
        {
            Label = "bad",
            Child = new InnerFourthEditionQNameChild { Code = new XmlQualifiedName("\u0370Name", "urn:four") },
        };
        for (int iter = 0; iter < 4; iter++)
        {
            using var ms = new MemoryStream();
            using CoreXmlWriter cw = fourthFast.CreateCandidateWriter(ms);
            Assert.Throws<ArgumentException>(() =>
                ReflectionFastWrite.TrySerializeToCoreWriter(cw, fifthOnly, typeof(OuterFourthEditionQNameDoc), fourthFast, rootInfo: null));
        }
    }

    public sealed class DataContractDtoQNameCollisionDoc
    {
        [XmlAttribute("q")]
        public XmlQualifiedName? QAttr { get; set; }

        public DateTimeOffset Stamp { get; set; }
    }

    [Fact]
    public async Task QName_UnboundAttrCollidingWithDataContractDateTimeOffsetNamespace_MatchesOracle()
    {
        var fastOptions = new XmlSerializerOptions();
        fastOptions.Converters.Add(DataContractDateTimeOffsetConverter.Instance);
        fastOptions.MakeReadOnly();

        var oracleOptions = new XmlSerializerOptions();
        oracleOptions.Converters.Add(DataContractDateTimeOffsetConverter.Instance);
        oracleOptions.Converters.Add(new UnusedSentinelConverter());
        oracleOptions.MakeReadOnly();

        var doc = new DataContractDtoQNameCollisionDoc
        {
            QAttr = new XmlQualifiedName("StampType", DataContractFastHelper.SystemDataContractNamespace),
            Stamp = new DateTimeOffset(2026, 12, 25, 10, 30, 0, TimeSpan.FromHours(-5)),
        };

        string expected = XmlSerializer.Serialize(doc, oracleOptions);
        Assert.Contains("<q1:DateTime>", expected, StringComparison.Ordinal);
        Assert.Contains("<q1:OffsetMinutes>", expected, StringComparison.Ordinal);

        Assert.False(ReflectionFastWrite.TrySerializeToBytes(doc, typeof(DataContractDtoQNameCollisionDoc), fastOptions, rootInfo: null, out _));
        Assert.Equal(expected, XmlSerializer.Serialize(doc, fastOptions));
        Assert.Equal(expected, Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(doc, fastOptions)));

        using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, doc, fastOptions);
        Assert.Equal(expected, Encoding.UTF8.GetString(ms.ToArray()));
    }

    public sealed class LocalScopeQNameDoc
    {
        public XmlQualifiedName? First { get; set; }
        public XmlQualifiedName? Second { get; set; }
        public XmlExpandedName? Third { get; set; }
    }

    [Fact]
    public void QName_ElementLocalXmlns_ResolvesBeforePop_AndDoesNotLeakToSibling()
    {
        XmlSerializerOptions fastOptions = CreateFastOptions();

        // Element-local xmlns:p on <First> resolves before PopNamespace, and comments/CDATA/entities work too!
        // Also verify unprefixed QName resolves active default namespace when declared on <Third>.
        byte[] validXml = Encoding.UTF8.GetBytes(
            "<LocalScopeQNameDoc>" +
            "<First xmlns:p=\"urn:local-first\">p:Alpha</First>" +
            "<Second xmlns:p=\"urn:local-second\"><!-- note -->p:Be&#x74;a</Second>" +
            "<Third xmlns:x=\"urn:cdata\"><![CDATA[x:Gamma]]></Third>" +
            "</LocalScopeQNameDoc>");

        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastRead.TryDeserializeSpan(validXml, typeof(LocalScopeQNameDoc), fastOptions, rootInfo: null, out object? obj));
            var doc = Assert.IsType<LocalScopeQNameDoc>(obj);
            Assert.Equal(new XmlQualifiedName("Alpha", "urn:local-first"), doc.First);
            Assert.Equal(new XmlQualifiedName("Beta", "urn:local-second"), doc.Second);
            Assert.Equal(new XmlExpandedName("Gamma", "urn:cdata"), doc.Third);
        }

        // Prefix 'p' declared on <First> MUST NOT leak into <Second>!
        byte[] leakXml = "<LocalScopeQNameDoc><First xmlns:p=\"urn:local-first\">p:Alpha</First><Second>p:Leak</Second></LocalScopeQNameDoc>"u8.ToArray();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(leakXml, typeof(LocalScopeQNameDoc), fastOptions, rootInfo: null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<LocalScopeQNameDoc>(leakXml, fastOptions));

        // Reserved xmlns prefix, undeclared prefix, and invalid NCNames must fail!
        foreach (string badBody in new[] { "xmlns:foo", "undeclared:Name", "1bad", "a:b:c", ":local", "pfx:" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<LocalScopeQNameDoc><First>{badBody}</First></LocalScopeQNameDoc>");
            Assert.False(ReflectionFastRead.TryDeserializeSpan(badXml, typeof(LocalScopeQNameDoc), fastOptions, rootInfo: null, out _));
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<LocalScopeQNameDoc>(badXml, fastOptions));
        }

        // Xml10Edition.Fourth rejects 5e-only NCName (\u0370) on BOTH write and read!
        XmlSerializerOptions fourthOptions = CreateFastOptions(edition: Xml10Edition.Fourth);
        var fifthOnlyDoc = new LocalScopeQNameDoc { First = new XmlQualifiedName("\u0370Name", "urn:test") };
        Assert.Throws<ArgumentException>(() => ReflectionFastWrite.TrySerializeToBytes(fifthOnlyDoc, typeof(LocalScopeQNameDoc), fourthOptions, rootInfo: null, out _));

        // 5e-only NCName succeeds under Fifth edition (falling back cleanly if FastXmlReader declines non-4e), and fails under Fourth edition!
        byte[] fifthXml = Encoding.UTF8.GetBytes("<LocalScopeQNameDoc><First xmlns:p=\"urn:test\">p:\u0370Name</First></LocalScopeQNameDoc>");
        var fifthParsed = XmlSerializer.Deserialize<LocalScopeQNameDoc>(fifthXml, fastOptions);
        Assert.Equal(new XmlQualifiedName("\u0370Name", "urn:test"), fifthParsed!.First);
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<LocalScopeQNameDoc>(fifthXml, fourthOptions));

        // Invalid QName on write throws ArgumentException
        var badWrite = new LocalScopeQNameDoc { First = new XmlQualifiedName("1invalid", "urn:test") };
        Assert.Throws<ArgumentException>(() => ReflectionFastWrite.TrySerializeToBytes(badWrite, typeof(LocalScopeQNameDoc), fastOptions, rootInfo: null, out _));
    }

    public sealed record ParameterizedQNameDoc(
        [property: XmlAttribute("attrQ")] XmlQualifiedName AttrQ,
        XmlExpandedName ElemE,
        BigInteger Count,
        Rune Marker);

    [Fact]
    public void ParameterizedCtor_QNameAndModernScalars_WorkOnDeferredInterpretedFastRead()
    {
        XmlSerializerOptions fastOptions = CreateFastOptions();
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions();

        var sample = new ParameterizedQNameDoc(
            new XmlQualifiedName("AttrLocal", "urn:ctor-attr"),
            new XmlExpandedName("ElemLocal", "urn:ctor-elem"),
            BigInteger.Pow(3, 50),
            new Rune(' '));

        string expectedXml = XmlSerializer.Serialize(sample, oracleOptions);
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(sample, typeof(ParameterizedQNameDoc), fastOptions, rootInfo: null, out byte[]? utf8));
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(utf8!));

        Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(ParameterizedQNameDoc), fastOptions, rootInfo: null, out object? rtObj));
        Assert.Equal(sample, Assert.IsType<ParameterizedQNameDoc>(rtObj));

        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(utf8!, typeof(ParameterizedQNameDoc), fastOptions, rootInfo: null, out object? defObj));
        Assert.Equal(sample, Assert.IsType<ParameterizedQNameDoc>(defObj));
    }

    // -------------------------------------------------------------------------
    // 7. Streaming (Stream + PipeWriter) with Small Buffers (256 bytes)
    // -------------------------------------------------------------------------

    public sealed class StreamingModernDoc
    {
        public ArraySegment<byte> LargeSeg { get; set; }
        public BigInteger LargeBigInt { get; set; }
        public XmlQualifiedName? Code { get; set; }
        public List<QNameNestedChild>? Items { get; set; }
    }

    [Fact]
    public async Task StreamingWrite_LargeArraySegmentBigIntegerAndQNames_MatchOracle()
    {
        XmlSerializerOptions fastOptions = CreateFastOptions(defaultBufferSize: 256);
        XmlSerializerOptions oracleOptions = CreateGeneralOracleOptions(defaultBufferSize: 256);

        byte[] payload = new byte[7000];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 31);

        var doc = new StreamingModernDoc
        {
            LargeSeg = new ArraySegment<byte>(payload, 100, 6500),
            LargeBigInt = BigInteger.Pow(10, 4200) + 123456789,
            Code = new XmlQualifiedName("StreamCode", "urn:stream:code"),
            Items =
            [
                new QNameNestedChild
                {
                    ChildAttr = new XmlQualifiedName("ItemA", "urn:item:a"),
                    ChildElem = new XmlQualifiedName("ElemA", "urn:item:a"),
                    ChildExp = new XmlExpandedName("ExpA", "urn:item:b"),
                },
                new QNameNestedChild
                {
                    ChildAttr = new XmlQualifiedName("ItemB", "urn:item:c"),
                    ChildElem = new XmlQualifiedName("ElemB", "urn:item:d"),
                    ChildExp = Scalar.EmptyExpandedName,
                },
            ],
        };

        string expectedXml = XmlSerializer.Serialize(doc, oracleOptions);

        Assert.True(ReflectionFastWrite.TryGetStreamingPlan(doc, typeof(StreamingModernDoc), fastOptions, rootInfo: null, out ReflectionFastWrite.FastWritePlan? plan));
        Assert.NotNull(plan);

        // PipeWriter streaming path
        var pipe = new Pipe();
        Task writeTask = XmlSerializer.SerializeAsync(pipe.Writer, doc, fastOptions).ContinueWith(t => pipe.Writer.Complete(t.Exception));
        var readMs = new MemoryStream();
        await pipe.Reader.CopyToAsync(readMs);
        await writeTask;
        string pipeXml = Encoding.UTF8.GetString(readMs.ToArray());
        Assert.Equal(expectedXml, pipeXml);

        // Async Stream streaming path
        using var asyncStream = new MemoryStream();
        await XmlSerializer.SerializeAsync(asyncStream, doc, fastOptions);
        string streamXml = Encoding.UTF8.GetString(asyncStream.ToArray());
        Assert.Equal(expectedXml, streamXml);

        // Round-trip back via fast read
        Assert.True(ReflectionFastRead.TryDeserializeSpan(asyncStream.ToArray(), typeof(StreamingModernDoc), fastOptions, rootInfo: null, out object? rtObj));
        var rt = Assert.IsType<StreamingModernDoc>(rtObj);
        Assert.Equal(doc.LargeSeg.AsSpan().ToArray(), rt.LargeSeg.AsSpan().ToArray());
        Assert.Equal(doc.LargeBigInt, rt.LargeBigInt);
        Assert.Equal(doc.Code, rt.Code);
        Assert.Equal(2, rt.Items!.Count);
        Assert.Equal(doc.Items[0].ChildAttr, rt.Items[0].ChildAttr);
        Assert.Equal(doc.Items[0].ChildElem, rt.Items[0].ChildElem);
        Assert.Equal(doc.Items[0].ChildExp, rt.Items[0].ChildExp);

        // Streaming collection plan for root XmlQualifiedName[] & ArraySegment<byte>[]
        var qArr = new[] { new XmlQualifiedName("One", "urn:1"), new XmlQualifiedName("Two", "urn:2"), XmlQualifiedName.Empty };
        Assert.True(ReflectionFastWrite.TryGetStreamingCollectionPlan(qArr, typeof(XmlQualifiedName[]), "ArrayOfXmlQualifiedName", "", fastOptions, rootInfo: null, out _));
        using var colStream = new MemoryStream();
        await XmlSerializer.SerializeAsync(colStream, qArr, fastOptions);
        Assert.Equal(XmlSerializer.Serialize(qArr, oracleOptions), Encoding.UTF8.GetString(colStream.ToArray()));
    }

    // -------------------------------------------------------------------------
    // 8. Direct Unit Tests of Public [EditorBrowsable(Never)] Fast Helpers
    //    (Ready for CoreXml.SourceGeneration Wave)
    // -------------------------------------------------------------------------

    [Fact]
    public void PublicFastHelpers_FastUtf8Buffer_FastScalar_FastXmlReader_WorkDirectly()
    {
        // FastScalar parse / try-parse helpers
        Assert.Equal(BigInteger.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture), FastScalar.ParseBigInteger(" 123456789012345678901234567890 "));
        Assert.True(FastScalar.TryParseBigInteger("-42", out BigInteger bi) && bi == -42);
        Assert.Equal(new Rune(' '), FastScalar.ParseRune(" "));
        Assert.True(FastScalar.TryParseRune("\U0001F600", out Rune rn) && rn == new Rune(0x1F600));
        Assert.False(FastScalar.TryParseRune("", out _));
        Assert.Equal(IPAddress.Loopback, FastScalar.ParseIPAddress("127.0.0.1"));
        Assert.False(FastScalar.TryParseIPAddress("127.1", out _));
        Assert.Equal(new IPNetwork(IPAddress.Parse("10.0.0.0"), 8), FastScalar.ParseIPNetwork("10.0.0.0/8"));
        Assert.Equal(new IPEndPoint(IPAddress.IPv6Loopback, 443), FastScalar.ParseIPEndPoint("[::1]:443"));
        Assert.Equal(TimeZoneInfo.Utc, FastScalar.ParseTimeZoneInfo("UTC"));
        Assert.Equal(CultureInfo.InvariantCulture, FastScalar.ParseCultureInfo(""));
        Assert.False(FastScalar.TryParseCultureInfo("   ", out _));
        Assert.Equal(new Complex(1.25, -2.5), FastScalar.ParseComplex("1.25,-2.5"));
        Assert.Equal(new byte[] { 1, 2, 3 }, FastScalar.ParseArraySegmentByte("AQID").AsSpan().ToArray());
        Assert.False(FastScalar.TryParseArraySegmentByte("Zh==", out _));

        // FastUtf8Buffer write helpers
        byte[] buf = new byte[512];
        var writer = new FastUtf8Buffer(buf);
        try
        {
            writer.Write("<Root xmlns:p=\"urn:p\">"u8);
            writer.Write("<B>"u8); writer.WriteFormat(BigInteger.Pow(10, 30)); writer.Write("</B>"u8);
            writer.Write("<R>"u8); writer.WriteFormat(new Rune('&')); writer.Write("</R>"u8);
            writer.Write("<IP>"u8); writer.WriteFormat(IPAddress.Loopback); writer.Write("</IP>"u8);
            writer.Write("<Net>"u8); writer.WriteFormat(new IPNetwork(IPAddress.Parse("10.0.0.0"), 8)); writer.Write("</Net>"u8);
            writer.Write("<EP>"u8); writer.WriteFormat(new IPEndPoint(IPAddress.IPv6Loopback, 8080)); writer.Write("</EP>"u8);
            writer.Write("<TZ>"u8); writer.WriteFormat(TimeZoneInfo.Utc); writer.Write("</TZ>"u8);
            writer.Write("<CI>"u8); writer.WriteFormat(CultureInfo.GetCultureInfo("en-US")); writer.Write("</CI>"u8);
            writer.Write("<CX>"u8); writer.WriteFormat(new Complex(2.5, -3.5)); writer.Write("</CX>"u8);
            writer.Write("<Seg>"u8); writer.WriteBase64(new ArraySegment<byte>([0, 7, 8, 9], 1, 3)); writer.Write("</Seg>"u8);

            var activeNs = new XmlSerializerNamespaces();
            activeNs.Add("p", "urn:p");
            writer.WriteQualifiedNameElement("<Q1"u8, ""u8, "</Q1>"u8, "<Q1 />"u8, new XmlQualifiedName("Bound", "urn:p"), "", activeNs);
            writer.WriteQualifiedNameElement("<Q2"u8, ""u8, "</Q2>"u8, "<Q2 />"u8, new XmlQualifiedName("Unbound", "urn:u"), "", activeNs);
            writer.WriteExpandedNameElement("<E1"u8, ""u8, "</E1>"u8, "<E1 />"u8, new XmlExpandedName("ExpBound", "urn:p"), "", activeNs);
            writer.WriteExpandedNameElement("<E2"u8, ""u8, "</E2>"u8, "<E2 />"u8, Scalar.EmptyExpandedName, "", activeNs);
            writer.Write("</Root>"u8);

            byte[] written = writer.ToArray();
            var reader = new FastXmlReader(written);
            Assert.True(reader.SkipRootOpenTag().SequenceEqual("Root"u8));
            Assert.True(reader.TryLookupNamespacePrefix("p"u8, out string? pNs));
            Assert.Equal("urn:p", pNs);
            Assert.True(reader.TryLookupNamespacePrefix("xml", out string? xmlNs));
            Assert.Equal("http://www.w3.org/XML/1998/namespace", xmlNs);
            Assert.True(reader.TryParseQualifiedNameInScope("p:AttrVal"u8, out XmlQualifiedName? parsedAttrQ));
            Assert.Equal(new XmlQualifiedName("AttrVal", "urn:p"), parsedAttrQ);
            Assert.True(reader.TryParseExpandedNameInScope("p:AttrExp", out XmlExpandedName? parsedAttrE));
            Assert.Equal(new XmlExpandedName("AttrExp", "urn:p"), parsedAttrE);

            Assert.True(reader.NextTag(out _)); Assert.True(reader.TryReadBigInteger(out BigInteger rBi));
            Assert.Equal(BigInteger.Pow(10, 30), rBi);
            Assert.True(reader.NextTag(out _)); Assert.True(reader.TryReadRune(out Rune rRn));
            Assert.Equal(new Rune('&'), rRn);
            Assert.True(reader.NextTag(out _)); Assert.True(reader.TryReadIPAddress(out IPAddress? rIp));
            Assert.Equal(IPAddress.Loopback, rIp);
            Assert.True(reader.NextTag(out _)); Assert.True(reader.TryReadIPNetwork(out IPNetwork rNet));
            Assert.Equal(new IPNetwork(IPAddress.Parse("10.0.0.0"), 8), rNet);
            Assert.True(reader.NextTag(out _)); Assert.True(reader.TryReadIPEndPoint(out IPEndPoint? rEp));
            Assert.Equal(new IPEndPoint(IPAddress.IPv6Loopback, 8080), rEp);
            Assert.True(reader.NextTag(out _)); Assert.True(reader.TryReadTimeZoneInfo(out TimeZoneInfo? rTz));
            Assert.Equal(TimeZoneInfo.Utc.Id, rTz!.Id);
            Assert.True(reader.NextTag(out _)); Assert.True(reader.TryReadCultureInfo(out CultureInfo? rCi));
            Assert.Equal("en-US", rCi!.Name);
            Assert.True(reader.NextTag(out _)); Assert.True(reader.TryReadComplex(out Complex rCx));
            Assert.Equal(new Complex(2.5, -3.5), rCx);
            Assert.True(reader.NextTag(out _)); Assert.True(reader.TryReadArraySegmentByte(out ArraySegment<byte> rSeg));
            Assert.Equal(new byte[] { 7, 8, 9 }, rSeg.AsSpan().ToArray());
            Assert.True(reader.NextTag(out _)); Assert.True(reader.TryReadQualifiedName(out XmlQualifiedName? rQ1));
            Assert.Equal(new XmlQualifiedName("Bound", "urn:p"), rQ1);
            Assert.True(reader.NextTag(out _)); Assert.True(reader.TryReadQualifiedName(out XmlQualifiedName? rQ2));
            Assert.Equal(new XmlQualifiedName("Unbound", "urn:u"), rQ2);
            Assert.True(reader.NextTag(out _)); Assert.True(reader.TryReadExpandedName(out XmlExpandedName? rE1));
            Assert.Equal(new XmlExpandedName("ExpBound", "urn:p"), rE1);
            Assert.True(reader.NextTag(out _)); Assert.True(reader.TryReadExpandedName(out XmlExpandedName? rE2));
            Assert.Equal(Scalar.EmptyExpandedName, rE2);
        }
        finally
        {
            writer.Dispose();
        }
    }
}
