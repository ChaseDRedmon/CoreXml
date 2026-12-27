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
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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
    [TestCase(XmlIgnoreCondition.Never)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault)]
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
            ReflectionFastWrite.TrySerializeToBytes(sample, typeof(ModernScalarsEnvelope), fastOptions, rootInfo: null, out byte[]? utf8).ShouldBeTrue();
            utf8.ShouldNotBeNull();
            Encoding.UTF8.GetString(utf8).ShouldBe(expectedXml);

            ReflectionFastRead.TryDeserializeSpan(utf8, typeof(ModernScalarsEnvelope), fastOptions, rootInfo: null, out object? parsedObj).ShouldBeTrue();
            var parsed = parsedObj.ShouldBeOfType<ModernScalarsEnvelope>();
            AssertModernEnvelopeEqual(sample, parsed, ignoreCondition);

            // AOT interpreted-deferred fast read path
            ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(utf8, typeof(ModernScalarsEnvelope), fastOptions, rootInfo: null, out object? deferredObj).ShouldBeTrue();
            var deferred = deferredObj.ShouldBeOfType<ModernScalarsEnvelope>();
            AssertModernEnvelopeEqual(sample, deferred, ignoreCondition);

            // CoreXmlWriter & CoreXmlReader fast paths
            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = fastOptions.CreateCandidateWriter(cwStream))
            {
                ReflectionFastWrite.TrySerializeToCoreWriter(cw, sample, typeof(ModernScalarsEnvelope), fastOptions, rootInfo: null).ShouldBeTrue();
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            cwXml.ShouldBe(expectedXml);

            using var cr = fastOptions.CreateReader(new StringReader(cwXml));
            ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(ModernScalarsEnvelope), fastOptions, rootInfo: null, out object? coreObj).ShouldBeTrue();
            var coreParsed = coreObj.ShouldBeOfType<ModernScalarsEnvelope>();
            AssertModernEnvelopeEqual(sample, coreParsed, ignoreCondition);
        }

        if (ignoreCondition == XmlIgnoreCondition.WhenWritingDefault)
        {
            expectedXml.ShouldNotContain("<ElemBigIntDefault",Shouldly.Case.Sensitive);
            expectedXml.ShouldNotContain("<ElemRuneDefault",Shouldly.Case.Sensitive);
            expectedXml.ShouldNotContain("<ElemNetDefault",Shouldly.Case.Sensitive);
            expectedXml.ShouldNotContain("<ElemComplexDefault",Shouldly.Case.Sensitive);
            expectedXml.ShouldNotContain("<ElemSegDefault",Shouldly.Case.Sensitive);
            expectedXml.ShouldContain("<ElemSegEmpty />",Shouldly.Case.Sensitive);
            expectedXml.ShouldContain("<ElemCiInv />",Shouldly.Case.Sensitive);
        }
    }

    private static void AssertModernEnvelopeEqual(ModernScalarsEnvelope expected, ModernScalarsEnvelope actual, XmlIgnoreCondition ignoreCondition)
    {
        actual.AttrBigInt.ShouldBe(expected.AttrBigInt);
        actual.AttrRune.ShouldBe(expected.AttrRune);
        actual.AttrIp.ShouldBe(expected.AttrIp);
        actual.AttrNet.ShouldBe(expected.AttrNet);
        actual.AttrEp.ShouldBe(expected.AttrEp);
        actual.AttrTz!.Id.ShouldBe(expected.AttrTz!.Id);
        actual.AttrCi!.Name.ShouldBe(expected.AttrCi!.Name);
        actual.AttrCiInv.ShouldBe(CultureInfo.InvariantCulture);
        actual.AttrComplex.ShouldBe(expected.AttrComplex);
        actual.AttrSeg.AsSpan().ToArray().ShouldBe(expected.AttrSeg.AsSpan().ToArray());
        actual.NullableAttrBigInt.ShouldBe(expected.NullableAttrBigInt);
        actual.NullableAttrRune.ShouldBe(expected.NullableAttrRune);

        actual.ElemBigInt.ShouldBe(expected.ElemBigInt);
        actual.ElemBigIntDefault.ShouldBe(expected.ElemBigIntDefault);
        actual.ElemRune.ShouldBe(expected.ElemRune);
        actual.ElemRuneSpace.ShouldBe(expected.ElemRuneSpace);
        actual.ElemRuneAmp.ShouldBe(expected.ElemRuneAmp);
        actual.ElemRuneDefault.ShouldBe(expected.ElemRuneDefault);
        actual.ElemIp4.ShouldBe(expected.ElemIp4);
        actual.ElemIp6.ShouldBe(expected.ElemIp6);
        actual.ElemIpNil.ShouldBeNull();
        actual.ElemNet4.ShouldBe(expected.ElemNet4);
        actual.ElemNet6.ShouldBe(expected.ElemNet6);
        actual.ElemNetDefault.ShouldBe(expected.ElemNetDefault);
        actual.ElemEp4.ShouldBe(expected.ElemEp4);
        actual.ElemEp6.ShouldBe(expected.ElemEp6);
        actual.ElemEpNil.ShouldBeNull();
        actual.ElemTz!.Id.ShouldBe(expected.ElemTz!.Id);
        actual.ElemTzNil.ShouldBeNull();
        actual.ElemCi!.Name.ShouldBe(expected.ElemCi!.Name);
        actual.ElemCiInv.ShouldBe(CultureInfo.InvariantCulture);
        actual.ElemCiNil.ShouldBeNull();
        actual.ElemComplex.ShouldBe(expected.ElemComplex);
        double.IsPositiveInfinity(actual.ElemComplexSpecial.Real).ShouldBeTrue();
        double.IsNaN(actual.ElemComplexSpecial.Imaginary).ShouldBeTrue();
        actual.ElemComplexDefault.ShouldBe(expected.ElemComplexDefault);
        actual.ElemSeg.AsSpan().ToArray().ShouldBe(expected.ElemSeg.AsSpan().ToArray());
        actual.ElemSegEmpty.Array.ShouldNotBeNull();
        actual.ElemSegEmpty.AsSpan().ToArray().ShouldBeEmpty();
        if (ignoreCondition != XmlIgnoreCondition.WhenWritingDefault)
            actual.ElemSegDefault.Array.ShouldNotBeNull();
        else
            actual.ElemSegDefault.Array.ShouldBeNull();

        actual.NullableBigIntPresent.ShouldBe(expected.NullableBigIntPresent);
        actual.NullableBigIntNil.ShouldBeNull();
        actual.NullableRunePresent.ShouldBe(expected.NullableRunePresent);
        actual.NullableRuneNil.ShouldBeNull();
        actual.NullableNetPresent.ShouldBe(expected.NullableNetPresent);
        actual.NullableNetNil.ShouldBeNull();
        double.IsNegativeInfinity(actual.NullableComplexPresent!.Value.Real).ShouldBeTrue();
        double.IsNegative(actual.NullableComplexPresent!.Value.Imaginary).ShouldBeTrue();
        actual.NullableComplexNil.ShouldBeNull();
        actual.NullableSegPresent!.Value.AsSpan().ToArray().ShouldBe(expected.NullableSegPresent!.Value.AsSpan().ToArray());
        actual.NullableSegNil.ShouldBeNull();

        actual.BigIntArray.ShouldBe(expected.BigIntArray);
        actual.RuneList.ShouldBe(expected.RuneList);
        actual.IpArray.ShouldBe(expected.IpArray);
        actual.NetList.ShouldBe(expected.NetList);
        actual.EpArray.ShouldBe(expected.EpArray);
        actual.TzList!.Count.ShouldBe(expected.TzList!.Count);
        actual.TzList[0]!.Id.ShouldBe(expected.TzList[0]!.Id);
        actual.TzList[1].ShouldBeNull();
        actual.CiArray!.Length.ShouldBe(expected.CiArray!.Length);
        actual.CiArray[0].ShouldBe(CultureInfo.InvariantCulture);
        actual.CiArray[1].ShouldBeNull();
        actual.CiArray[2]!.Name.ShouldBe("ja-JP");
        actual.ComplexList![0].ShouldBe(expected.ComplexList![0]);
        (double.IsNaN(actual.ComplexList[1].Real) && double.IsPositiveInfinity(actual.ComplexList[1].Imaginary)).ShouldBeTrue();
        actual.SegArray!.Length.ShouldBe(2);
        actual.SegArray[0].AsSpan().ToArray().ShouldBe(expected.SegArray![0].AsSpan().ToArray());
        actual.SegArray[1].Array.ShouldNotBeNull();
        actual.SegArray[1].AsSpan().ToArray().ShouldBeEmpty();
        actual.NullableBigIntList.ShouldBe(expected.NullableBigIntList);
        actual.UnwrappedIps.ShouldBe(expected.UnwrappedIps);
        actual.UnwrappedBigInts.ShouldBe(expected.UnwrappedBigInts);
    }

    // -------------------------------------------------------------------------
    // 2. Root Scalars (including ReadOnlyIPAddress singletons & prefixed QNames)
    //    and Root Collections
    // -------------------------------------------------------------------------

    [Test]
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

            ReflectionFastWrite.TrySerializeToBytes(sample, declaredType, fastOptions, rootInfo: null, out byte[]? utf8).ShouldBeTrue();
            utf8.ShouldNotBeNull();
            Encoding.UTF8.GetString(utf8).ShouldBe(expectedXml);

            ReflectionFastRead.TryDeserializeSpan(utf8, declaredType, fastOptions, rootInfo: null, out object? roundTripped).ShouldBeTrue();
            roundTripped.ShouldNotBeNull();
            if (sample is ArraySegment<byte> seg)
            {
                var rtSeg = roundTripped.ShouldBeOfType<ArraySegment<byte>>();
                rtSeg.Array.ShouldNotBeNull();
                rtSeg.AsSpan().ToArray().ShouldBe(seg.AsSpan().ToArray());
            }
            else
            {
                roundTripped.ShouldBe(sample);
            }
        }

        // Prefixed root XmlQualifiedName & XmlExpandedName via options.Namespaces
        var ns = new XmlSerializerNamespaces();
        ns.Add("p", "urn:prebound");
        XmlSerializerOptions prefixedFast = CreateFastOptions(namespaces: ns);
        XmlSerializerOptions prefixedOracle = CreateGeneralOracleOptions(namespaces: ns);

        var boundQ = new XmlQualifiedName("Bound", "urn:prebound");
        string expectedBoundQ = XmlSerializer.Serialize(boundQ, prefixedOracle);
        ReflectionFastWrite.TrySerializeToBytes(boundQ, typeof(XmlQualifiedName), prefixedFast, rootInfo: null, out byte[]? boundQBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(boundQBytes!).ShouldBe(expectedBoundQ);
        expectedBoundQ.ShouldContain(">p:Bound<",Shouldly.Case.Sensitive);
        ReflectionFastRead.TryDeserializeSpan(boundQBytes!, typeof(XmlQualifiedName), prefixedFast, rootInfo: null, out object? rtBoundQ).ShouldBeTrue();
        rtBoundQ.ShouldBe(boundQ);

        var unboundE = new XmlExpandedName("Unbound", "urn:other");
        string expectedUnboundE = XmlSerializer.Serialize(unboundE, prefixedOracle);
        ReflectionFastWrite.TrySerializeToBytes(unboundE, typeof(XmlExpandedName), prefixedFast, rootInfo: null, out byte[]? unboundEBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(unboundEBytes!).ShouldBe(expectedUnboundE);
        expectedUnboundE.ShouldContain("xmlns:q1=\"urn:other\"",Shouldly.Case.Sensitive);
        ReflectionFastRead.TryDeserializeSpan(unboundEBytes!, typeof(XmlExpandedName), prefixedFast, rootInfo: null, out object? rtUnboundE).ShouldBeTrue();
        rtUnboundE.ShouldBe(unboundE);

        // Null root XmlQualifiedName with prefixed namespaces
        string expectedNilQ = XmlSerializer.Serialize((XmlQualifiedName?)null, typeof(XmlQualifiedName), prefixedOracle);
        ReflectionFastWrite.TrySerializeToBytes(null, typeof(XmlQualifiedName), prefixedFast, rootInfo: null, out byte[]? nilQBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(nilQBytes!).ShouldBe(expectedNilQ);
        ReflectionFastRead.TryDeserializeSpan(nilQBytes!, typeof(XmlQualifiedName), prefixedFast, rootInfo: null, out object? rtNilQ).ShouldBeTrue();
        rtNilQ.ShouldBeNull();
    }

    [Test]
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
        ReflectionFastWrite.TrySerializeToBytes(value, typeof(T), fastOptions, rootInfo: null, out byte[]? utf8).ShouldBeTrue();
        Encoding.UTF8.GetString(utf8!).ShouldBe(expectedXml);
        ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(T), fastOptions, rootInfo: null, out object? parsed).ShouldBeTrue();
        parsed.ShouldNotBeNull();
        // Re-serialize parsed via oracle to verify value equality cleanly across all element types.
        XmlSerializer.Serialize(parsed, typeof(T), oracleOptions).ShouldBe(expectedXml);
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

    [Test]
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
                ReflectionFastWrite.TrySerializeToBytes(doc, typeof(RuneTextDoc), fastOptions, rootInfo: null, out byte[]? utf8).ShouldBeTrue();
                Encoding.UTF8.GetString(utf8!).ShouldBe(expected);
                ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(RuneTextDoc), fastOptions, rootInfo: null, out object? rtObj).ShouldBeTrue();
                rtObj.ShouldBeOfType<RuneTextDoc>().Value.ShouldBe(r);
            }
        }

        // CultureInfo.InvariantCulture [XmlText] round-trips empty text
        var ciDoc = new CultureTextDoc { Value = CultureInfo.InvariantCulture };
        string expectedCi = XmlSerializer.Serialize(ciDoc, oracleOptions);
        ReflectionFastWrite.TrySerializeToBytes(ciDoc, typeof(CultureTextDoc), fastOptions, rootInfo: null, out byte[]? ciUtf8).ShouldBeTrue();
        Encoding.UTF8.GetString(ciUtf8!).ShouldBe(expectedCi);
        ReflectionFastRead.TryDeserializeSpan(ciUtf8!, typeof(CultureTextDoc), fastOptions, rootInfo: null, out object? rtCi).ShouldBeTrue();
        rtCi.ShouldBeOfType<CultureTextDoc>().Value.ShouldBe(CultureInfo.InvariantCulture);

        // Nullable ArraySegment<byte> empty [XmlText] MUST throw XmlProcessingException just like oracle!
        var emptyNullableSeg = new NullableSegmentTextDoc { Data = new ArraySegment<byte>([]) };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(emptyNullableSeg, oracleOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReflectionFastWrite.TrySerializeToBytes(emptyNullableSeg, typeof(NullableSegmentTextDoc), fastOptions, rootInfo: null, out _));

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
            ReflectionFastWrite.TrySerializeToBytes(qDoc, typeof(QNameTextDoc), fastOptions, rootInfo: null, out byte[]? qUtf8).ShouldBeTrue();
            Encoding.UTF8.GetString(qUtf8!).ShouldBe(expectedQDoc);
            ReflectionFastRead.TryDeserializeSpan(qUtf8!, typeof(QNameTextDoc), fastOptions, rootInfo: null, out object? rtQObj).ShouldBeTrue();
            var rtQ = rtQObj.ShouldBeOfType<QNameTextDoc>();
            rtQ.Tag.ShouldBe(qDoc.Tag);
            rtQ.Label.ShouldBe(qDoc.Label);
            rtQ.Target.ShouldBe(qDoc.Target);
        }

        // Distinct unbound namespace on [XmlText] -> gets q2!
        var qDoc2 = new QNameTextDoc
        {
            Tag = new XmlQualifiedName("AttrName", "urn:attr-only"),
            Label = "v2",
            Target = new XmlExpandedName("BodyName", "urn:text-only"),
        };
        string expectedQDoc2 = XmlSerializer.Serialize(qDoc2, oracleOptions);
        ReflectionFastWrite.TrySerializeToBytes(qDoc2, typeof(QNameTextDoc), fastOptions, rootInfo: null, out byte[]? q2Utf8).ShouldBeTrue();
        Encoding.UTF8.GetString(q2Utf8!).ShouldBe(expectedQDoc2);
        expectedQDoc2.ShouldContain("xmlns:q1=\"urn:attr-only\"",Shouldly.Case.Sensitive);
        expectedQDoc2.ShouldContain("xmlns:q2=\"urn:text-only\"",Shouldly.Case.Sensitive);
        ReflectionFastRead.TryDeserializeSpan(q2Utf8!, typeof(QNameTextDoc), fastOptions, rootInfo: null, out object? rtQ2Obj).ShouldBeTrue();
        var rtQ2 = rtQ2Obj.ShouldBeOfType<QNameTextDoc>();
        rtQ2.Tag.ShouldBe(qDoc2.Tag);
        rtQ2.Target.ShouldBe(qDoc2.Target);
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

    [Test]
    public void Rune_WhitespaceEntitiesAndIllegalXmlChars_MatchSpec()
    {
        XmlSerializerOptions fastOptions = CreateFastOptions();
        byte[] xml = "<RuneEdgeDoc a=\"&#x20;\"><Space> </Space><CrEntity>&#xD;</CrEntity><CrlfNorm>\r\n</CrlfNorm><AmpEntity>&amp;</AmpEntity></RuneEdgeDoc>"u8.ToArray();

        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(xml, typeof(RuneEdgeDoc), fastOptions, rootInfo: null, out object? obj).ShouldBeTrue();
            var doc = obj.ShouldBeOfType<RuneEdgeDoc>();
            doc.Attr.ShouldBe(new Rune(' '));
            doc.Space.ShouldBe(new Rune(' '));
            doc.CrEntity.ShouldBe(new Rune('\r'));
            doc.CrlfNorm.ShouldBe(new Rune('\n'));
            doc.AmpEntity.ShouldBe(new Rune('&'));
        }

        // Self-closing <Space /> must fail on fast read (and throw FormatException via XmlSerializer)
        byte[] emptyRuneXml = "<RuneEdgeDoc a=\"x\"><Space /><CrEntity>a</CrEntity><CrlfNorm>a</CrlfNorm><AmpEntity>a</AmpEntity></RuneEdgeDoc>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(emptyRuneXml, typeof(RuneEdgeDoc), fastOptions, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<RuneEdgeDoc>(emptyRuneXml, fastOptions));

        // Illegal XML 1.0 runes throw XmlProcessingException on write when not omitted
        foreach (Rune bad in new[] { default(Rune), new Rune(0x0B), new Rune(0xFFFE) })
        {
            var badDoc = new RuneTextDoc { Value = bad };
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReflectionFastWrite.TrySerializeToBytes(badDoc, typeof(RuneTextDoc), fastOptions, rootInfo: null, out _));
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

    [Test]
    public void ModernScalars_SecurityBounds_StrictValidation_AndCultureInvariance()
    {
        XmlSerializerOptions fastOptions = CreateFastOptions();

        // BigInteger DoS bounds: 16,384 zeros OK, 10,000 sig digits OK, 16,385 raw length rejected, 10,001 sig digits rejected
        string zeros16384 = new('0', 16_384);
        byte[] zerosXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Big>{zeros16384}</Big></SecurityBoundsDoc>");
        ReflectionFastRead.TryDeserializeSpan(zerosXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out object? zeroObj).ShouldBeTrue();
        zeroObj.ShouldBeOfType<SecurityBoundsDoc>().Big.ShouldBe(BigInteger.Zero);

        string spacesAndOne16384 = new string(' ', 16_383) + "1";
        byte[] spacesOkXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Big>{spacesAndOne16384}</Big></SecurityBoundsDoc>");
        ReflectionFastRead.TryDeserializeSpan(spacesOkXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out object? oneObj).ShouldBeTrue();
        oneObj.ShouldBeOfType<SecurityBoundsDoc>().Big.ShouldBe(BigInteger.One);

        string tooLongRaw = new string(' ', 16_384) + "1";
        byte[] tooLongXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Big>{tooLongRaw}</Big></SecurityBoundsDoc>");
        ReflectionFastRead.TryDeserializeSpan(tooLongXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(tooLongXml, fastOptions));

        string tooManyDigits = "1" + new string('0', 10_000);
        byte[] tooManyDigitsXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Big>{tooManyDigits}</Big></SecurityBoundsDoc>");
        ReflectionFastRead.TryDeserializeSpan(tooManyDigitsXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(tooManyDigitsXml, fastOptions));

        // Non-ASCII digits rejected
        byte[] arabicDigitsXml = Encoding.UTF8.GetBytes("<SecurityBoundsDoc><Big>\u0661\u0662\u0663</Big></SecurityBoundsDoc>");
        ReflectionFastRead.TryDeserializeSpan(arabicDigitsXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(arabicDigitsXml, fastOptions));

        // Anti-shorthand IPAddress / IPNetwork / IPEndPoint
        foreach (string badIp in new[] { "127.1", "0177.0.0.1", "01.2.3.4", "256.0.0.1" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Ip>{badIp}</Ip></SecurityBoundsDoc>");
            ReflectionFastRead.TryDeserializeSpan(badXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(badXml, fastOptions));
        }

        // IPv6 scope ID allowed
        byte[] scopeIpXml = "<SecurityBoundsDoc><Ip>fe80::1%12</Ip></SecurityBoundsDoc>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(scopeIpXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out object? scopeIpObj).ShouldBeTrue();
        scopeIpObj.ShouldBeOfType<SecurityBoundsDoc>().Ip.ShouldBe(IPAddress.Parse("fe80::1%12"));

        // Bad IPNetwork & IPEndPoint
        foreach (string badNet in new[] { "10.0.0.0/08", "10.0.0.0/33", "2001:db8::/129", "127.1/8" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Net>{badNet}</Net></SecurityBoundsDoc>");
            ReflectionFastRead.TryDeserializeSpan(badXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(badXml, fastOptions));
        }
        foreach (string badEp in new[] { "127.0.0.1:080", "127.1:80", "::1:80" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Ep>{badEp}</Ep></SecurityBoundsDoc>");
            ReflectionFastRead.TryDeserializeSpan(badXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(badXml, fastOptions));
        }

        // TimeZoneInfo path traversal rejected & privacy-safe error
        const string tzSecret = "../secret-zone-sentinel-xyz";
        byte[] badTzXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Tz>{tzSecret}</Tz></SecurityBoundsDoc>");
        ReflectionFastRead.TryDeserializeSpan(badTzXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _).ShouldBeFalse();
        FormatException tzEx = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(badTzXml, fastOptions));
        tzEx.Message.ShouldNotContain(tzSecret,Shouldly.Case.Sensitive);

        // CultureInfo empty vs whitespace & ICU private-use rejection
        byte[] emptyCiXml = "<SecurityBoundsDoc><Ci /></SecurityBoundsDoc>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(emptyCiXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out object? emptyCiObj).ShouldBeTrue();
        emptyCiObj.ShouldBeOfType<SecurityBoundsDoc>().Ci.ShouldBe(CultureInfo.InvariantCulture);

        foreach (string badCi in new[] { "   ", "x-custom-secret", "en-x-private", "en-u-ca-gregory" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Ci>{badCi}</Ci></SecurityBoundsDoc>");
            ReflectionFastRead.TryDeserializeSpan(badXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _).ShouldBeFalse();
            FormatException ciEx = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(badXml, fastOptions));
            if (badCi.Trim().Length > 0)
                ciEx.Message.ShouldNotContain(badCi.Trim(),Shouldly.Case.Sensitive);
        }

        // ArraySegment<byte>: RFC 4648 §3.5 non-zero pad bits MUST fail on both net10.0 & net11.0; spaced valid base64 MUST pass!
        foreach (string badB64 in new[] { "Zh==", "Zm9=", "Zg==\u00A0" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<SecurityBoundsDoc><Seg>{badB64}</Seg></SecurityBoundsDoc>");
            ReflectionFastRead.TryDeserializeSpan(badXml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<SecurityBoundsDoc>(badXml, fastOptions));
        }

        byte[] spacedB64Xml = "<SecurityBoundsDoc><Seg> A Q I \n D </Seg></SecurityBoundsDoc>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(spacedB64Xml, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out object? spacedObj).ShouldBeTrue();
        spacedObj.ShouldBeOfType<SecurityBoundsDoc>().Seg.AsSpan().ToArray().ShouldBe(new byte[] { 1, 2, 3 });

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
            ReflectionFastWrite.TrySerializeToBytes(doc, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out byte[]? frUtf8).ShouldBeTrue();
            string frXml = Encoding.UTF8.GetString(frUtf8!);
            frXml.ShouldContain("<Cx>1.5,-2.75</Cx>",Shouldly.Case.Sensitive);
            ReflectionFastRead.TryDeserializeSpan(frUtf8!, typeof(SecurityBoundsDoc), fastOptions, rootInfo: null, out object? rtFr).ShouldBeTrue();
            rtFr.ShouldBeOfType<SecurityBoundsDoc>().Cx.ShouldBe(doc.Cx);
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

    [Test]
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
        expectedXml.ShouldContain("boundAttr=\"p:FromP\"",Shouldly.Case.Sensitive);
        expectedXml.ShouldContain("expAttr=\"alt:FromAlt\"",Shouldly.Case.Sensitive);
        expectedXml.ShouldContain("xmlns:q1=\"urn:unbound-elem\"",Shouldly.Case.Sensitive);
        expectedXml.ShouldContain("xmlns:q1=\"urn:child-shared\" cAttr=\"q1:ChildAttrShared\"",Shouldly.Case.Sensitive);
        expectedXml.ShouldContain("<ChildElem>q1:ChildElemReusesQ1</ChildElem>",Shouldly.Case.Sensitive);
        expectedXml.ShouldContain("<XmlLangQ>xml:lang</XmlLangQ>",Shouldly.Case.Sensitive);
        expectedXml.ShouldContain("<EmptyNsQ>NoNs</EmptyNsQ>",Shouldly.Case.Sensitive);

        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastWrite.TrySerializeToBytes(sample, typeof(QNameEnvelope), fastOptions, rootInfo: null, out byte[]? utf8).ShouldBeTrue();
            Encoding.UTF8.GetString(utf8!).ShouldBe(expectedXml);

            ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(QNameEnvelope), fastOptions, rootInfo: null, out object? rtObj).ShouldBeTrue();
            AssertQNameEnvelopeEqual(sample, rtObj.ShouldBeOfType<QNameEnvelope>());

            ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(utf8!, typeof(QNameEnvelope), fastOptions, rootInfo: null, out object? defObj).ShouldBeTrue();
            AssertQNameEnvelopeEqual(sample, defObj.ShouldBeOfType<QNameEnvelope>());

            using var cr = fastOptions.CreateReader(new StringReader(expectedXml));
            ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(QNameEnvelope), fastOptions, rootInfo: null, out object? crObj).ShouldBeTrue();
            AssertQNameEnvelopeEqual(sample, crObj.ShouldBeOfType<QNameEnvelope>());
        }

        // Also test CoreXmlWriter & CoreXmlReader fast paths without options.Namespaces (default ns + synthetic q1/q2!)
        XmlSerializerOptions plainFast = CreateFastOptions();
        XmlSerializerOptions plainOracle = CreateGeneralOracleOptions();
        string expectedPlain = XmlSerializer.Serialize(sample, plainOracle);
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastWrite.TrySerializeToBytes(sample, typeof(QNameEnvelope), plainFast, rootInfo: null, out byte[]? plainUtf8).ShouldBeTrue();
            Encoding.UTF8.GetString(plainUtf8!).ShouldBe(expectedPlain);

            using var cwStream = new MemoryStream();
            using (CoreXmlWriter cw = plainFast.CreateCandidateWriter(cwStream))
            {
                ReflectionFastWrite.TrySerializeToCoreWriter(cw, sample, typeof(QNameEnvelope), plainFast, rootInfo: null).ShouldBeTrue();
                cw.Flush();
            }
            string cwXml = Encoding.UTF8.GetString(cwStream.ToArray());
            cwXml.ShouldBe(expectedPlain);

            using var crPlain = plainFast.CreateReader(new StringReader(cwXml));
            ReflectionFastRead.TryDeserializeFromCoreReader(crPlain, typeof(QNameEnvelope), plainFast, rootInfo: null, out object? crPlainObj).ShouldBeTrue();
            AssertQNameEnvelopeEqual(sample, crPlainObj.ShouldBeOfType<QNameEnvelope>());
        }

        // Indented write parity + MemoryStream + IBufferWriter<byte> fast write parity for QNameEnvelope
        XmlSerializerOptions indentedFast = CreateFastOptions(namespaces: ns, writeIndented: true);
        XmlSerializerOptions indentedOracle = CreateGeneralOracleOptions(namespaces: ns, writeIndented: true);
        string expectedIndented = XmlSerializer.Serialize(sample, indentedOracle);
        ReflectionFastWrite.TrySerializeToBytes(sample, typeof(QNameEnvelope), indentedFast, rootInfo: null, out byte[]? indentedUtf8).ShouldBeTrue();
        Encoding.UTF8.GetString(indentedUtf8!).ShouldBe(expectedIndented);
        ReflectionFastRead.TryDeserializeSpan(indentedUtf8!, typeof(QNameEnvelope), indentedFast, rootInfo: null, out object? indentedRt).ShouldBeTrue();
        AssertQNameEnvelopeEqual(sample, indentedRt.ShouldBeOfType<QNameEnvelope>());

        var abw = new ArrayBufferWriter<byte>();
        ReflectionFastWrite.TrySerializeToBufferWriterBounded(sample, typeof(QNameEnvelope), fastOptions, rootInfo: null, abw, int.MaxValue).ShouldBeTrue();
        Encoding.UTF8.GetString(abw.WrittenSpan).ShouldBe(expectedXml);

        using var ms = new MemoryStream();
        ReflectionFastWrite.TrySerializeToStream(ms, sample, typeof(QNameEnvelope), fastOptions, rootInfo: null).ShouldBeTrue();
        Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expectedXml);
    }

    private static void AssertQNameEnvelopeEqual(QNameEnvelope expected, QNameEnvelope actual)
    {
        actual.BoundAttr.ShouldBe(expected.BoundAttr);
        actual.ExpandedAttr.ShouldBe(expected.ExpandedAttr);
        actual.DefaultNsQ.ShouldBe(expected.DefaultNsQ);
        actual.BoundPrefixQ.ShouldBe(expected.BoundPrefixQ);
        actual.UnboundQ.ShouldBe(expected.UnboundQ);
        actual.EmptyNsQ.ShouldBe(expected.EmptyNsQ);
        actual.EmptyQ.ShouldBe(expected.EmptyQ);
        actual.NilQ.ShouldBeNull();
        actual.XmlLangQ.ShouldBe(expected.XmlLangQ);
        actual.BoundPrefixE.ShouldBe(expected.BoundPrefixE);
        actual.UnboundE.ShouldBe(expected.UnboundE);
        actual.EmptyE.ShouldBe(expected.EmptyE);
        actual.NilE.ShouldBeNull();
        actual.QArray.ShouldBe(expected.QArray);
        actual.EList.ShouldBe(expected.EList);
        actual.UnwrappedQs.ShouldBe(expected.UnwrappedQs);
        actual.Child.ShouldNotBeNull();
        actual.Child!.ChildAttr.ShouldBe(expected.Child!.ChildAttr);
        actual.Child.ChildElem.ShouldBe(expected.Child.ChildElem);
        actual.Child.ChildExp.ShouldBe(expected.Child.ChildExp);
    }

    public sealed class UnboundAttrCollisionDoc
    {
        [XmlAttribute("type")]
        public XmlQualifiedName? TypeAttr { get; set; }

        [XmlElement("Child", Namespace = "urn:collision")]
        public string? Child { get; set; }
    }

    [Test]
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
        actual.ShouldBe(expected);
        actual.ShouldContain("<q1:Child>hello</q1:Child>",Shouldly.Case.Sensitive);

        // Fast read MUST round-trip the colliding document cleanly!
        byte[] xmlBytes = Encoding.UTF8.GetBytes(actual);
        ReflectionFastRead.TryDeserializeSpan(xmlBytes, typeof(UnboundAttrCollisionDoc), fastOptions, rootInfo: null, out object? rtObj).ShouldBeTrue();
        var rt = rtObj.ShouldBeOfType<UnboundAttrCollisionDoc>();
        rt.TypeAttr.ShouldBe(colliding.TypeAttr);
        rt.Child.ShouldBe("hello");
    }
    [TestCase(false)]
    [TestCase(true)]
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
        expectedArr.ShouldContain("<q1:Child>hello</q1:Child>",Shouldly.Case.Sensitive);
        ReflectionFastWrite.TrySerializeToBytes(arr, typeof(UnboundAttrCollisionDoc[]), fastOptions, rootInfo: null, out _).ShouldBeFalse();
        XmlSerializer.Serialize(arr, fastOptions).ShouldBe(expectedArr);
        Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(arr, fastOptions)).ShouldBe(expectedArr);

        using (var ms = new MemoryStream())
        {
            XmlSerializer.Serialize(ms, arr, fastOptions);
            Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expectedArr);
        }
        var abw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(abw, arr, fastOptions);
        Encoding.UTF8.GetString(abw.WrittenSpan).ShouldBe(expectedArr);

        string expectedList = XmlSerializer.Serialize(list, oracleOptions);
        expectedList.ShouldContain("<q1:Child>hello</q1:Child>",Shouldly.Case.Sensitive);
        ReflectionFastWrite.TrySerializeToBytes(list, typeof(List<UnboundAttrCollisionDoc>), fastOptions, rootInfo: null, out _).ShouldBeFalse();
        XmlSerializer.Serialize(list, fastOptions).ShouldBe(expectedList);
        Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(list, fastOptions)).ShouldBe(expectedList);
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

    [Test]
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
                ReflectionFastWrite.TrySerializeToCoreWriter(cw, valid, typeof(OuterFourthEditionQNameDoc), fourthFast, rootInfo: null).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expectedValid);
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
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
                ReflectionFastWrite.TrySerializeToCoreWriter(cw, fifthOnly, typeof(OuterFourthEditionQNameDoc), fourthFast, rootInfo: null));
        }
    }

    public sealed class DataContractDtoQNameCollisionDoc
    {
        [XmlAttribute("q")]
        public XmlQualifiedName? QAttr { get; set; }

        public DateTimeOffset Stamp { get; set; }
    }

    [Test]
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
        expected.ShouldContain("<q1:DateTime>",Shouldly.Case.Sensitive);
        expected.ShouldContain("<q1:OffsetMinutes>",Shouldly.Case.Sensitive);

        ReflectionFastWrite.TrySerializeToBytes(doc, typeof(DataContractDtoQNameCollisionDoc), fastOptions, rootInfo: null, out _).ShouldBeFalse();
        XmlSerializer.Serialize(doc, fastOptions).ShouldBe(expected);
        Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(doc, fastOptions)).ShouldBe(expected);

        using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, doc, fastOptions);
        Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expected);
    }

    public sealed class LocalScopeQNameDoc
    {
        public XmlQualifiedName? First { get; set; }
        public XmlQualifiedName? Second { get; set; }
        public XmlExpandedName? Third { get; set; }
    }

    [Test]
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
            ReflectionFastRead.TryDeserializeSpan(validXml, typeof(LocalScopeQNameDoc), fastOptions, rootInfo: null, out object? obj).ShouldBeTrue();
            var doc = obj.ShouldBeOfType<LocalScopeQNameDoc>();
            doc.First.ShouldBe(new XmlQualifiedName("Alpha", "urn:local-first"));
            doc.Second.ShouldBe(new XmlQualifiedName("Beta", "urn:local-second"));
            doc.Third.ShouldBe(new XmlExpandedName("Gamma", "urn:cdata"));
        }

        // Prefix 'p' declared on <First> MUST NOT leak into <Second>!
        byte[] leakXml = "<LocalScopeQNameDoc><First xmlns:p=\"urn:local-first\">p:Alpha</First><Second>p:Leak</Second></LocalScopeQNameDoc>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(leakXml, typeof(LocalScopeQNameDoc), fastOptions, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<LocalScopeQNameDoc>(leakXml, fastOptions));

        // Reserved xmlns prefix, undeclared prefix, and invalid NCNames must fail!
        foreach (string badBody in new[] { "xmlns:foo", "undeclared:Name", "1bad", "a:b:c", ":local", "pfx:" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<LocalScopeQNameDoc><First>{badBody}</First></LocalScopeQNameDoc>");
            ReflectionFastRead.TryDeserializeSpan(badXml, typeof(LocalScopeQNameDoc), fastOptions, rootInfo: null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<LocalScopeQNameDoc>(badXml, fastOptions));
        }

        // Xml10Edition.Fourth rejects 5e-only NCName (\u0370) on BOTH write and read!
        XmlSerializerOptions fourthOptions = CreateFastOptions(edition: Xml10Edition.Fourth);
        var fifthOnlyDoc = new LocalScopeQNameDoc { First = new XmlQualifiedName("\u0370Name", "urn:test") };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ReflectionFastWrite.TrySerializeToBytes(fifthOnlyDoc, typeof(LocalScopeQNameDoc), fourthOptions, rootInfo: null, out _));

        // 5e-only NCName succeeds under Fifth edition (falling back cleanly if FastXmlReader declines non-4e), and fails under Fourth edition!
        byte[] fifthXml = Encoding.UTF8.GetBytes("<LocalScopeQNameDoc><First xmlns:p=\"urn:test\">p:\u0370Name</First></LocalScopeQNameDoc>");
        var fifthParsed = XmlSerializer.Deserialize<LocalScopeQNameDoc>(fifthXml, fastOptions);
        fifthParsed!.First.ShouldBe(new XmlQualifiedName("\u0370Name", "urn:test"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<LocalScopeQNameDoc>(fifthXml, fourthOptions));

        // Invalid QName on write throws ArgumentException
        var badWrite = new LocalScopeQNameDoc { First = new XmlQualifiedName("1invalid", "urn:test") };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ReflectionFastWrite.TrySerializeToBytes(badWrite, typeof(LocalScopeQNameDoc), fastOptions, rootInfo: null, out _));
    }

    public sealed record ParameterizedQNameDoc(
        [property: XmlAttribute("attrQ")] XmlQualifiedName AttrQ,
        XmlExpandedName ElemE,
        BigInteger Count,
        Rune Marker);

    [Test]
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
        ReflectionFastWrite.TrySerializeToBytes(sample, typeof(ParameterizedQNameDoc), fastOptions, rootInfo: null, out byte[]? utf8).ShouldBeTrue();
        Encoding.UTF8.GetString(utf8!).ShouldBe(expectedXml);

        ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(ParameterizedQNameDoc), fastOptions, rootInfo: null, out object? rtObj).ShouldBeTrue();
        rtObj.ShouldBeOfType<ParameterizedQNameDoc>().ShouldBe(sample);

        ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(utf8!, typeof(ParameterizedQNameDoc), fastOptions, rootInfo: null, out object? defObj).ShouldBeTrue();
        defObj.ShouldBeOfType<ParameterizedQNameDoc>().ShouldBe(sample);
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

    [Test]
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

        ReflectionFastWrite.TryGetStreamingPlan(doc, typeof(StreamingModernDoc), fastOptions, rootInfo: null, out ReflectionFastWrite.FastWritePlan? plan).ShouldBeTrue();
        plan.ShouldNotBeNull();

        // PipeWriter streaming path
        var pipe = new Pipe();
        Task writeTask = XmlSerializer.SerializeAsync(pipe.Writer, doc, fastOptions).ContinueWith(t => pipe.Writer.Complete(t.Exception));
        var readMs = new MemoryStream();
        await pipe.Reader.CopyToAsync(readMs);
        await writeTask;
        string pipeXml = Encoding.UTF8.GetString(readMs.ToArray());
        pipeXml.ShouldBe(expectedXml);

        // Async Stream streaming path
        using var asyncStream = new MemoryStream();
        await XmlSerializer.SerializeAsync(asyncStream, doc, fastOptions);
        string streamXml = Encoding.UTF8.GetString(asyncStream.ToArray());
        streamXml.ShouldBe(expectedXml);

        // Round-trip back via fast read
        ReflectionFastRead.TryDeserializeSpan(asyncStream.ToArray(), typeof(StreamingModernDoc), fastOptions, rootInfo: null, out object? rtObj).ShouldBeTrue();
        var rt = rtObj.ShouldBeOfType<StreamingModernDoc>();
        rt.LargeSeg.AsSpan().ToArray().ShouldBe(doc.LargeSeg.AsSpan().ToArray());
        rt.LargeBigInt.ShouldBe(doc.LargeBigInt);
        rt.Code.ShouldBe(doc.Code);
        rt.Items!.Count.ShouldBe(2);
        rt.Items[0].ChildAttr.ShouldBe(doc.Items[0].ChildAttr);
        rt.Items[0].ChildElem.ShouldBe(doc.Items[0].ChildElem);
        rt.Items[0].ChildExp.ShouldBe(doc.Items[0].ChildExp);

        // Streaming collection plan for root XmlQualifiedName[] & ArraySegment<byte>[]
        var qArr = new[] { new XmlQualifiedName("One", "urn:1"), new XmlQualifiedName("Two", "urn:2"), XmlQualifiedName.Empty };
        ReflectionFastWrite.TryGetStreamingCollectionPlan(qArr, typeof(XmlQualifiedName[]), "ArrayOfXmlQualifiedName", "", fastOptions, rootInfo: null, out _).ShouldBeTrue();
        using var colStream = new MemoryStream();
        await XmlSerializer.SerializeAsync(colStream, qArr, fastOptions);
        Encoding.UTF8.GetString(colStream.ToArray()).ShouldBe(XmlSerializer.Serialize(qArr, oracleOptions));
    }

    // -------------------------------------------------------------------------
    // 8. Direct Unit Tests of Public [EditorBrowsable(Never)] Fast Helpers
    //    (Ready for CoreXml.SourceGeneration Wave)
    // -------------------------------------------------------------------------

    [Test]
    public void PublicFastHelpers_FastUtf8Buffer_FastScalar_FastXmlReader_WorkDirectly()
    {
        // FastScalar parse / try-parse helpers
        FastScalar.ParseBigInteger(" 123456789012345678901234567890 ").ShouldBe(BigInteger.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture));
        (FastScalar.TryParseBigInteger("-42", out BigInteger bi) && bi == -42).ShouldBeTrue();
        FastScalar.ParseRune(" ").ShouldBe(new Rune(' '));
        (FastScalar.TryParseRune("\U0001F600", out Rune rn) && rn == new Rune(0x1F600)).ShouldBeTrue();
        FastScalar.TryParseRune("", out _).ShouldBeFalse();
        FastScalar.ParseIPAddress("127.0.0.1").ShouldBe(IPAddress.Loopback);
        FastScalar.TryParseIPAddress("127.1", out _).ShouldBeFalse();
        FastScalar.ParseIPNetwork("10.0.0.0/8").ShouldBe(new IPNetwork(IPAddress.Parse("10.0.0.0"), 8));
        FastScalar.ParseIPEndPoint("[::1]:443").ShouldBe(new IPEndPoint(IPAddress.IPv6Loopback, 443));
        FastScalar.ParseTimeZoneInfo("UTC").ShouldBe(TimeZoneInfo.Utc);
        FastScalar.ParseCultureInfo("").ShouldBe(CultureInfo.InvariantCulture);
        FastScalar.TryParseCultureInfo("   ", out _).ShouldBeFalse();
        FastScalar.ParseComplex("1.25,-2.5").ShouldBe(new Complex(1.25, -2.5));
        FastScalar.ParseArraySegmentByte("AQID").AsSpan().ToArray().ShouldBe(new byte[] { 1, 2, 3 });
        FastScalar.TryParseArraySegmentByte("Zh==", out _).ShouldBeFalse();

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
            reader.SkipRootOpenTag().SequenceEqual("Root"u8).ShouldBeTrue();
            reader.TryLookupNamespacePrefix("p"u8, out string? pNs).ShouldBeTrue();
            pNs.ShouldBe("urn:p");
            reader.TryLookupNamespacePrefix("xml", out string? xmlNs).ShouldBeTrue();
            xmlNs.ShouldBe("http://www.w3.org/XML/1998/namespace");
            reader.TryParseQualifiedNameInScope("p:AttrVal"u8, out XmlQualifiedName? parsedAttrQ).ShouldBeTrue();
            parsedAttrQ.ShouldBe(new XmlQualifiedName("AttrVal", "urn:p"));
            reader.TryParseExpandedNameInScope("p:AttrExp", out XmlExpandedName? parsedAttrE).ShouldBeTrue();
            parsedAttrE.ShouldBe(new XmlExpandedName("AttrExp", "urn:p"));

            reader.NextTag(out _).ShouldBeTrue(); reader.TryReadBigInteger(out BigInteger rBi).ShouldBeTrue();
            rBi.ShouldBe(BigInteger.Pow(10, 30));
            reader.NextTag(out _).ShouldBeTrue(); reader.TryReadRune(out Rune rRn).ShouldBeTrue();
            rRn.ShouldBe(new Rune('&'));
            reader.NextTag(out _).ShouldBeTrue(); reader.TryReadIPAddress(out IPAddress? rIp).ShouldBeTrue();
            rIp.ShouldBe(IPAddress.Loopback);
            reader.NextTag(out _).ShouldBeTrue(); reader.TryReadIPNetwork(out IPNetwork rNet).ShouldBeTrue();
            rNet.ShouldBe(new IPNetwork(IPAddress.Parse("10.0.0.0"), 8));
            reader.NextTag(out _).ShouldBeTrue(); reader.TryReadIPEndPoint(out IPEndPoint? rEp).ShouldBeTrue();
            rEp.ShouldBe(new IPEndPoint(IPAddress.IPv6Loopback, 8080));
            reader.NextTag(out _).ShouldBeTrue(); reader.TryReadTimeZoneInfo(out TimeZoneInfo? rTz).ShouldBeTrue();
            rTz!.Id.ShouldBe(TimeZoneInfo.Utc.Id);
            reader.NextTag(out _).ShouldBeTrue(); reader.TryReadCultureInfo(out CultureInfo? rCi).ShouldBeTrue();
            rCi!.Name.ShouldBe("en-US");
            reader.NextTag(out _).ShouldBeTrue(); reader.TryReadComplex(out Complex rCx).ShouldBeTrue();
            rCx.ShouldBe(new Complex(2.5, -3.5));
            reader.NextTag(out _).ShouldBeTrue(); reader.TryReadArraySegmentByte(out ArraySegment<byte> rSeg).ShouldBeTrue();
            rSeg.AsSpan().ToArray().ShouldBe(new byte[] { 7, 8, 9 });
            reader.NextTag(out _).ShouldBeTrue(); reader.TryReadQualifiedName(out XmlQualifiedName? rQ1).ShouldBeTrue();
            rQ1.ShouldBe(new XmlQualifiedName("Bound", "urn:p"));
            reader.NextTag(out _).ShouldBeTrue(); reader.TryReadQualifiedName(out XmlQualifiedName? rQ2).ShouldBeTrue();
            rQ2.ShouldBe(new XmlQualifiedName("Unbound", "urn:u"));
            reader.NextTag(out _).ShouldBeTrue(); reader.TryReadExpandedName(out XmlExpandedName? rE1).ShouldBeTrue();
            rE1.ShouldBe(new XmlExpandedName("ExpBound", "urn:p"));
            reader.NextTag(out _).ShouldBeTrue(); reader.TryReadExpandedName(out XmlExpandedName? rE2).ShouldBeTrue();
            rE2.ShouldBe(Scalar.EmptyExpandedName);
        }
        finally
        {
            writer.Dispose();
        }
    }
}
