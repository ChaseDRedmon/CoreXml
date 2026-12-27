using System.Buffers;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Numerics;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// =============================================================================
// Top-level models and contexts for SourceGen Modern BCL Scalars & QName tests
// =============================================================================

public sealed class SgModernEnvelope
{
    [XmlAttribute("bi")] public BigInteger AttrBigInt { get; set; }
    [XmlAttribute("rn")] public Rune AttrRune { get; set; }
    [XmlAttribute("ip")] public IPAddress? AttrIp { get; set; }
    [XmlAttribute("net")] public IPNetwork AttrNet { get; set; }
    [XmlAttribute("ep")] public IPEndPoint? AttrEp { get; set; }
    [XmlAttribute("tz")] public TimeZoneInfo? AttrTz { get; set; }
    [XmlAttribute("ci")] public CultureInfo? AttrCi { get; set; }
    [XmlAttribute("ciInv")] public CultureInfo? AttrCiInv { get; set; }
    [XmlAttribute("cx")] public Complex AttrComplex { get; set; }
    [XmlAttribute("seg")] public ArraySegment<byte> AttrSeg { get; set; }
    [XmlAttribute("nbi")] public BigInteger? NullableAttrBigInt { get; set; }
    [XmlAttribute("nrn")] public Rune? NullableAttrRune { get; set; }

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
    public HashSet<IPAddress>? IpSet { get; set; }
    public ImmutableArray<IPEndPoint>? EpImmutable { get; set; }
    public List<IPNetwork>? NetList { get; set; }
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

public sealed record SgModernRecord(
    BigInteger Amount,
    Rune Symbol,
    IPAddress Address,
    IPNetwork Network,
    IPEndPoint Endpoint,
    TimeZoneInfo Zone,
    CultureInfo Culture,
    Complex Factor,
    ArraySegment<byte> Slice);

public sealed class SgModernRespectNullableDoc
{
    public IPAddress Ip { get; set; } = IPAddress.Loopback;
    public CultureInfo Culture { get; set; } = CultureInfo.InvariantCulture;
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
    public XmlQualifiedName QName { get; set; } = new("Local", "urn:rn");
    [DefaultValue("fallback")]
    public string Label { get; set; } = "init";
}

public sealed class SgTextBigInt { [XmlText] public BigInteger Value { get; set; } }
public sealed class SgTextRune { [XmlText] public Rune Value { get; set; } }
public sealed class SgTextIp { [XmlText] public IPAddress? Value { get; set; } }
public sealed class SgTextNet { [XmlText] public IPNetwork Value { get; set; } }
public sealed class SgTextEp { [XmlText] public IPEndPoint? Value { get; set; } }
public sealed class SgTextTz { [XmlText] public TimeZoneInfo? Value { get; set; } }
public sealed class SgTextCulture { [XmlText] public CultureInfo? Value { get; set; } }
public sealed class SgTextComplex { [XmlText] public Complex Value { get; set; } }
public sealed class SgTextSegment { [XmlText] public ArraySegment<byte> Value { get; set; } }
public sealed class SgTextNullableSegment { [XmlText] public ArraySegment<byte>? Value { get; set; } }
public sealed class SgTextNullableBigInt { [XmlText] public BigInteger? Value { get; set; } }

public sealed class SgSecurityBoundsDoc
{
    public BigInteger Big { get; set; }
    public Rune Symbol { get; set; }
    public IPAddress? Ip { get; set; }
    public IPNetwork Net { get; set; }
    public IPEndPoint? Ep { get; set; }
    public TimeZoneInfo? Tz { get; set; }
    public CultureInfo? Ci { get; set; }
    public Complex Cx { get; set; }
    public ArraySegment<byte> Seg { get; set; }
}

[XmlRoot("QNameEnvelope", Namespace = "urn:env")]
public sealed class SgQNameEnvelope
{
    [XmlAttribute("boundAttr")] public XmlQualifiedName? BoundAttr { get; set; }
    [XmlAttribute("expAttr")] public XmlExpandedName? ExpandedAttr { get; set; }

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

    public SgQNameNestedChild? Child { get; set; }
}

public sealed class SgQNameNestedChild
{
    [XmlAttribute("cAttr")] public XmlQualifiedName? ChildAttr { get; set; }
    public XmlQualifiedName? ChildElem { get; set; }
    public XmlExpandedName? ChildExp { get; set; }
}

[XmlRoot("QNameText", Namespace = "urn:qt")]
public sealed class SgQNameTextDoc
{
    [XmlAttribute("attrQ")] public XmlQualifiedName? AttrQ { get; set; }
    [XmlText] public XmlQualifiedName? TextQ { get; set; }
}

[XmlRoot("ExpandedText", Namespace = "urn:et")]
public sealed class SgExpandedNameTextDoc
{
    [XmlAttribute("attrE")] public XmlExpandedName? AttrE { get; set; }
    [XmlText] public XmlExpandedName? TextE { get; set; }
}

[XmlRoot("QAttrNullableText", Namespace = "urn:qnt")]
public sealed class SgQNameAttrAndNullableValueTextDoc
{
    [XmlAttribute("tag")] public XmlQualifiedName? Tag { get; set; }
    [XmlText] public int? Count { get; set; }
}

public sealed class SgUnboundAttrCollisionDoc
{
    [XmlAttribute("type")] public XmlQualifiedName? TypeAttr { get; set; }

    [XmlElement("Child", Namespace = "urn:collision")]
    public string? Child { get; set; }
}

public sealed class SgOuterFourthEditionQNameDoc
{
    public SgInnerFourthEditionQNameChild? Child { get; set; }
}

public sealed class SgInnerFourthEditionQNameChild
{
    public XmlQualifiedName? Code { get; set; }
}

public sealed class SgStreamingModernDoc
{
    public string? Title { get; set; }
    public BigInteger HugeNumber { get; set; }
    public ArraySegment<byte> LargeSlice { get; set; }
    public BigInteger? OptionalHuge { get; set; }
    public ArraySegment<byte>? OptionalSlice { get; set; }
    public List<SgQNameNestedChild>? QNameItems { get; set; }
}

[DataContract(Namespace = "urn:sg-dc-modern")]
public sealed class SgDcModernAndQNameDoc
{
    [DataMember(Order = 1)] public BigInteger Big { get; set; }
    [DataMember(Order = 2, EmitDefaultValue = false)] public BigInteger BigOmitDefault { get; set; }
    [DataMember(Order = 3)] public Rune Symbol { get; set; }
    [DataMember(Order = 4, EmitDefaultValue = false)] public Rune RuneOmitDefault { get; set; }
    [DataMember(Order = 5)] public IPAddress? Ip { get; set; }
    [DataMember(Order = 6)] public IPNetwork Net { get; set; }
    [DataMember(Order = 7)] public IPEndPoint? Ep { get; set; }
    [DataMember(Order = 8)] public TimeZoneInfo? Tz { get; set; }
    [DataMember(Order = 9)] public CultureInfo? Ci { get; set; }
    [DataMember(Order = 10)] public CultureInfo? CiInv { get; set; }
    [DataMember(Order = 11)] public Complex Cx { get; set; }
    [DataMember(Order = 12)] public ArraySegment<byte> Seg { get; set; }
    [DataMember(Order = 13, EmitDefaultValue = false)] public ArraySegment<byte> SegOmitDefault { get; set; }
    [DataMember(Order = 14, EmitDefaultValue = false)] public ArraySegment<byte> SegEmptyKeep { get; set; }
    [DataMember(Order = 15)] public XmlQualifiedName? QName { get; set; }
    [DataMember(Order = 16)] public XmlExpandedName? EName { get; set; }
    [DataMember(Order = 17)] public List<BigInteger>? BigList { get; set; }
    [DataMember(Order = 18)] public IPAddress?[]? IpArray { get; set; }
    [DataMember(Order = 19)] public List<XmlQualifiedName?>? QList { get; set; }
    [DataMember(Order = 20)] public ArraySegment<byte>? NullableSeg { get; set; }
}

[XmlSerializable(typeof(SgModernEnvelope))]
[XmlSerializable(typeof(SgModernRecord))]
[XmlSerializable(typeof(SgModernRespectNullableDoc))]
[XmlSerializable(typeof(SgTextBigInt))]
[XmlSerializable(typeof(SgTextRune))]
[XmlSerializable(typeof(SgTextIp))]
[XmlSerializable(typeof(SgTextNet))]
[XmlSerializable(typeof(SgTextEp))]
[XmlSerializable(typeof(SgTextTz))]
[XmlSerializable(typeof(SgTextCulture))]
[XmlSerializable(typeof(SgTextComplex))]
[XmlSerializable(typeof(SgTextSegment))]
[XmlSerializable(typeof(SgTextNullableSegment))]
[XmlSerializable(typeof(SgTextNullableBigInt))]
[XmlSerializable(typeof(SgSecurityBoundsDoc))]
[XmlSerializable(typeof(SgQNameEnvelope))]
[XmlSerializable(typeof(SgQNameNestedChild))]
[XmlSerializable(typeof(SgQNameTextDoc))]
[XmlSerializable(typeof(SgExpandedNameTextDoc))]
[XmlSerializable(typeof(SgQNameAttrAndNullableValueTextDoc))]
[XmlSerializable(typeof(SgUnboundAttrCollisionDoc))]
[XmlSerializable(typeof(List<SgUnboundAttrCollisionDoc>))]
[XmlSerializable(typeof(SgOuterFourthEditionQNameDoc))]
[XmlSerializable(typeof(SgStreamingModernDoc))]
[XmlSerializable(typeof(BigInteger))]
[XmlSerializable(typeof(BigInteger?))]
[XmlSerializable(typeof(Rune))]
[XmlSerializable(typeof(Rune?))]
[XmlSerializable(typeof(IPAddress))]
[XmlSerializable(typeof(IPNetwork))]
[XmlSerializable(typeof(IPNetwork?))]
[XmlSerializable(typeof(IPEndPoint))]
[XmlSerializable(typeof(TimeZoneInfo))]
[XmlSerializable(typeof(CultureInfo))]
[XmlSerializable(typeof(Complex))]
[XmlSerializable(typeof(Complex?))]
[XmlSerializable(typeof(ArraySegment<byte>))]
[XmlSerializable(typeof(ArraySegment<byte>?))]
[XmlSerializable(typeof(XmlQualifiedName))]
[XmlSerializable(typeof(XmlExpandedName))]
[XmlSerializable(typeof(List<BigInteger>))]
[XmlSerializable(typeof(IPAddress?[]))]
[XmlSerializable(typeof(HashSet<Rune>))]
[XmlSerializable(typeof(ImmutableArray<IPEndPoint>))]
[XmlSerializable(typeof(List<XmlQualifiedName?>))]
[XmlSerializable(typeof(XmlExpandedName?[]))]
public partial class SgModernScalarsDefaultContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(SgModernEnvelope))]
[XmlSerializable(typeof(SgModernRecord))]
[XmlSerializable(typeof(SgQNameEnvelope))]
[XmlSerializable(typeof(SgQNameTextDoc))]
[XmlSerializable(typeof(SgExpandedNameTextDoc))]
[XmlSerializable(typeof(SgUnboundAttrCollisionDoc))]
[XmlSerializable(typeof(BigInteger))]
[XmlSerializable(typeof(Rune))]
[XmlSerializable(typeof(IPAddress))]
[XmlSerializable(typeof(IPNetwork))]
[XmlSerializable(typeof(IPEndPoint))]
[XmlSerializable(typeof(TimeZoneInfo))]
[XmlSerializable(typeof(CultureInfo))]
[XmlSerializable(typeof(Complex))]
[XmlSerializable(typeof(ArraySegment<byte>))]
[XmlSerializable(typeof(XmlQualifiedName))]
[XmlSerializable(typeof(XmlExpandedName))]
[XmlSerializable(typeof(List<BigInteger>))]
[XmlSerializable(typeof(IPAddress?[]))]
[XmlSerializable(typeof(HashSet<Rune>))]
[XmlSerializable(typeof(ImmutableArray<IPEndPoint>))]
[XmlSerializable(typeof(List<XmlQualifiedName?>))]
[XmlSerializable(typeof(XmlExpandedName?[]))]
public partial class SgModernScalarsMetadataContext : XmlSerializerContext;

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(SgDcModernAndQNameDoc))]
public partial class SgModernScalarsDataContractContext : XmlSerializerContext;

public sealed class SourceGenModernScalarsAndQNameTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> s_references = CoreXml.TestSupport.RoslynTestReferences.Full;

    private static (Compilation Output, string Generated) RunGeneratorStrictZeroWarnings(
        string source,
        LanguageVersion language = LanguageVersion.Latest,
        IEnumerable<MetadataReference>? references = null)
    {
        var parseOptions = new CSharpParseOptions(language);
        var compilation = CSharpCompilation.Create(
            "ModernScalarProbe_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parseOptions, path: "input.cs", encoding: Encoding.UTF8)],
            references ?? s_references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out var genDiags);
        genDiags.Where(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeEmpty();

        var result = driver.GetRunResult().Results.ShouldHaveSingleItem();
        result.Exception.ShouldBeNull();
        string generated = string.Concat(result.GeneratedSources.Select(s => s.SourceText.ToString()));

        var warningsOrErrors = output.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning).ToArray();
        (warningsOrErrors.Length == 0).ShouldBeTrue(string.Join("\n", warningsOrErrors.Select(d => d.ToString())));

        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        emit.Success.ShouldBeTrue(string.Join("\n", emit.Diagnostics));
        return (output, generated);
    }

    private static SgModernEnvelope CreateSampleModernEnvelope(bool includeDefaultRune = false)
    {
        byte[] backing = [0xAA, 0x10, 0x20, 0x30, 0xBB];
        return new SgModernEnvelope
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
            IpSet = [IPAddress.Loopback, IPAddress.Parse("2001:db8::2")],
            EpImmutable = [new IPEndPoint(IPAddress.Loopback, 80), new IPEndPoint(IPAddress.IPv6Loopback, 443)],
            NetList = [new IPNetwork(IPAddress.Parse("10.0.0.0"), 8), new IPNetwork(IPAddress.Parse("fe80::"), 10)],
            TzList = [TimeZoneInfo.Utc, null],
            CiArray = [CultureInfo.InvariantCulture, null, CultureInfo.GetCultureInfo("ja-JP")],
            ComplexList = [new Complex(0, 1), new Complex(double.NaN, double.PositiveInfinity)],
            SegArray = [new ArraySegment<byte>([9, 8]), new ArraySegment<byte>([])],
            NullableBigIntList = [new BigInteger(1), null, BigInteger.Parse("-9999999999999999999", CultureInfo.InvariantCulture)],
            UnwrappedIps = [IPAddress.Parse("127.0.0.1"), IPAddress.Parse("::1")],
            UnwrappedBigInts = [new BigInteger(7), new BigInteger(-8)],
        };
    }

    private static void AssertModernEnvelopeEqual(SgModernEnvelope expected, SgModernEnvelope actual, XmlIgnoreCondition ignoreCondition)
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
        actual.ElemSegEmpty.Count.ShouldBe(0);
        if (ignoreCondition == XmlIgnoreCondition.WhenWritingDefault)
            actual.ElemSegDefault.Array.ShouldBeNull();
        else
            actual.ElemSegDefault.Count.ShouldBe(0);

        actual.NullableBigIntPresent.ShouldBe(expected.NullableBigIntPresent);
        actual.NullableBigIntNil.ShouldBeNull();
        actual.NullableRunePresent.ShouldBe(expected.NullableRunePresent);
        actual.NullableRuneNil.ShouldBeNull();
        actual.NullableNetPresent.ShouldBe(expected.NullableNetPresent);
        actual.NullableNetNil.ShouldBeNull();
        actual.NullableComplexPresent.HasValue.ShouldBeTrue();
        double.IsNegativeInfinity(actual.NullableComplexPresent!.Value.Real).ShouldBeTrue();
        double.IsNegative(actual.NullableComplexPresent.Value.Imaginary).ShouldBeTrue();
        actual.NullableComplexNil.ShouldBeNull();
        actual.NullableSegPresent.HasValue.ShouldBeTrue();
        actual.NullableSegPresent!.Value.AsSpan().ToArray().ShouldBe(expected.NullableSegPresent!.Value.AsSpan().ToArray());
        actual.NullableSegNil.ShouldBeNull();

        actual.BigIntArray.ShouldBe(expected.BigIntArray);
        actual.RuneList.ShouldBe(expected.RuneList);
        actual.IpSet.ShouldNotBeNull();
        expected.IpSet!.SetEquals(actual.IpSet!).ShouldBeTrue();
        actual.EpImmutable!.Value.ShouldBe<IPEndPoint>(expected.EpImmutable!.Value);
        actual.NetList.ShouldBe(expected.NetList);
        actual.TzList!.Count.ShouldBe(2);
        actual.TzList[0]!.Id.ShouldBe(TimeZoneInfo.Utc.Id);
        actual.TzList[1].ShouldBeNull();
        actual.CiArray!.Length.ShouldBe(3);
        actual.CiArray[0].ShouldBe(CultureInfo.InvariantCulture);
        actual.CiArray[1].ShouldBeNull();
        actual.CiArray[2]!.Name.ShouldBe("ja-JP");
        actual.ComplexList!.Count.ShouldBe(2);
        actual.ComplexList[0].ShouldBe(new Complex(0, 1));
        (double.IsNaN(actual.ComplexList[1].Real) && double.IsPositiveInfinity(actual.ComplexList[1].Imaginary)).ShouldBeTrue();
        actual.SegArray!.Length.ShouldBe(2);
        actual.SegArray[0].AsSpan().ToArray().ShouldBe(new byte[] { 9, 8 });
        actual.SegArray[1].Count.ShouldBe(0);
        actual.NullableBigIntList.ShouldBe(expected.NullableBigIntList);
        actual.UnwrappedIps.ShouldBe(expected.UnwrappedIps);
        actual.UnwrappedBigInts.ShouldBe(expected.UnwrappedBigInts);
    }

    private static async Task<string> SerializeSmallPipeAsync<T>(T value, XmlSerializerContext ctx, bool expectFastPipe)
    {
        var pipe = new Pipe(new PipeOptions(minimumSegmentSize: 256, pauseWriterThreshold: 1024, resumeWriterThreshold: 512));
        bool fastEngaged = ctx.TrySerializeAsync(typeof(T), value, pipe.Writer, CancellationToken.None, out Task? pipeTask);
        fastEngaged.ShouldBe(expectFastPipe);

        Task writeTask = Task.Run(async () =>
        {
            if (fastEngaged)
                await pipeTask!;
            else
                await S.SerializeAsync(pipe.Writer, value, ctx);
            await pipe.Writer.CompleteAsync();
        });

        using var ms = new MemoryStream();
        while (true)
        {
            ReadResult read = await pipe.Reader.ReadAsync();
            foreach (ReadOnlyMemory<byte> seg in read.Buffer)
                ms.Write(seg.Span);
            pipe.Reader.AdvanceTo(read.Buffer.End);
            if (read.IsCompleted) break;
        }
        await pipe.Reader.CompleteAsync();
        await writeTask;
        return Encoding.UTF8.GetString(ms.ToArray());
    }
    [TestCase(XmlIgnoreCondition.Never,false)]
    [TestCase(XmlIgnoreCondition.Never,true)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull,false)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault,false)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault,true)]
    public async Task ModernBclScalars_SourceGenFastPath_MatchesReflectionAndMetadata_AcrossAllIoPaths(
        XmlIgnoreCondition ignoreCondition,
        bool writeIndented)
    {
        var baseOpts = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = ignoreCondition,
            WriteIndented = writeIndented,
            DefaultBufferSize = 512,
        };
        var defaultCtx = new SgModernScalarsDefaultContext(new XmlSerializerOptions(baseOpts));
        var metaCtx = new SgModernScalarsMetadataContext(new XmlSerializerOptions(baseOpts));
        var reflectionOpts = new XmlSerializerOptions(baseOpts);
        reflectionOpts.MakeReadOnly();

        SgModernEnvelope sample = CreateSampleModernEnvelope(includeDefaultRune: ignoreCondition == XmlIgnoreCondition.WhenWritingDefault);
        string expectedXml = S.Serialize(sample, reflectionOpts);

        // Metadata mode parity
        metaCtx.TrySerialize(typeof(SgModernEnvelope), sample, out _).ShouldBeFalse();
        S.Serialize(sample, metaCtx).ShouldBe(expectedXml);
        SgModernEnvelope? metaRt = S.Deserialize<SgModernEnvelope>(expectedXml, metaCtx);
        metaRt.ShouldNotBeNull();
        AssertModernEnvelopeEqual(sample, metaRt!, ignoreCondition);

        // Default mode: direct TrySerialize (byte[], IBufferWriter, Stream, string) ALWAYS engages!
        defaultCtx.TrySerialize(typeof(SgModernEnvelope), sample, out byte[]? utf8).ShouldBeTrue();
        utf8.ShouldNotBeNull();
        Encoding.UTF8.GetString(utf8!).ShouldBe(expectedXml);

        var abw = new ArrayBufferWriter<byte>();
        defaultCtx.TrySerialize(typeof(SgModernEnvelope), sample, abw).ShouldBeTrue();
        Encoding.UTF8.GetString(abw.WrittenSpan).ShouldBe(expectedXml);

        using var syncMs = new MemoryStream();
        defaultCtx.TrySerialize(typeof(SgModernEnvelope), sample, syncMs).ShouldBeTrue();
        Encoding.UTF8.GetString(syncMs.ToArray()).ShouldBe(expectedXml);

        defaultCtx.TrySerializeToString(typeof(SgModernEnvelope), sample, out string? xmlStr).ShouldBeTrue();
        xmlStr.ShouldBe(expectedXml);

        // Direct TryDeserialize (UTF-8 span) ALWAYS engages!
        defaultCtx.TryDeserialize(typeof(SgModernEnvelope), utf8!, out object? backObj).ShouldBeTrue();
        AssertModernEnvelopeEqual(sample, backObj.ShouldBeOfType<SgModernEnvelope>(), ignoreCondition);

        // CoreXmlWriter (when !WriteIndented) & CoreXmlReader ALWAYS engage!
        if (!writeIndented)
        {
            using var cwMs = new MemoryStream();
            using (CoreXmlWriter cw = defaultCtx.Options.CreateCandidateWriter(cwMs))
            {
                defaultCtx.TrySerialize(typeof(SgModernEnvelope), sample, cw).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(cwMs.ToArray()).ShouldBe(expectedXml);
        }

        using (CoreXmlReader cr = defaultCtx.Options.CreateReader(new StringReader(expectedXml)))
        {
            cr.MoveToContent();
            defaultCtx.TryDeserialize(typeof(SgModernEnvelope), cr, out object? crObj).ShouldBeTrue();
            AssertModernEnvelopeEqual(sample, crObj.ShouldBeOfType<SgModernEnvelope>(), ignoreCondition);
        }

        // Async Stream + small-buffer PipeWriter
        using (var asyncMs = new MemoryStream())
        {
            await S.SerializeAsync(asyncMs, sample, defaultCtx);
            Encoding.UTF8.GetString(asyncMs.ToArray()).ShouldBe(expectedXml);
            asyncMs.Position = 0;
            SgModernEnvelope? asyncBack = await S.DeserializeAsync<SgModernEnvelope>(asyncMs, defaultCtx);
            asyncBack.ShouldNotBeNull();
            AssertModernEnvelopeEqual(sample, asyncBack!, ignoreCondition);
        }

        string pipeXml = await SerializeSmallPipeAsync(sample, defaultCtx, expectFastPipe: true);
        pipeXml.ShouldBe(expectedXml);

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

    [Test]
    public void ModernBclScalars_WhenWritingDefault_WithoutImmutableArray_EngagesFastWriteAndCoreWriter()
    {
        var opts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        var ctx = new SgModernScalarsDefaultContext(new XmlSerializerOptions(opts));
        var reflectionOpts = new XmlSerializerOptions(opts);
        reflectionOpts.MakeReadOnly();

        var doc = new SgSecurityBoundsDoc
        {
            Big = BigInteger.Zero,
            Symbol = default, // U+0000 MUST be omitted under WhenWritingDefault instead of throwing!
            Ip = null,
            Net = default,
            Ep = null,
            Tz = null,
            Ci = CultureInfo.InvariantCulture,
            Cx = default,
            Seg = default,
        };

        string expected = S.Serialize(doc, reflectionOpts);
        expected.ShouldBe("<SgSecurityBoundsDoc><Ci /></SgSecurityBoundsDoc>");

        ctx.TrySerialize(typeof(SgSecurityBoundsDoc), doc, out byte[]? utf8).ShouldBeTrue();
        Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

        using var cwMs = new MemoryStream();
        using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwMs))
        {
            ctx.TrySerialize(typeof(SgSecurityBoundsDoc), doc, cw).ShouldBeTrue();
            cw.Flush();
        }
        Encoding.UTF8.GetString(cwMs.ToArray()).ShouldBe(expected);

        ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), utf8!, out object? backObj).ShouldBeTrue();
        var back = backObj.ShouldBeOfType<SgSecurityBoundsDoc>();
        back.Ci.ShouldBe(CultureInfo.InvariantCulture);
        back.Seg.Array.ShouldBeNull();

        // Non-null empty ArraySegment<byte>([]) MUST be emitted as <Seg /> even under WhenWritingDefault!
        doc.Seg = new ArraySegment<byte>([]);
        string expectedEmptySeg = S.Serialize(doc, reflectionOpts);
        expectedEmptySeg.ShouldBe("<SgSecurityBoundsDoc><Ci /><Seg /></SgSecurityBoundsDoc>");
        ctx.TrySerialize(typeof(SgSecurityBoundsDoc), doc, out byte[]? utf8EmptySeg).ShouldBeTrue();
        Encoding.UTF8.GetString(utf8EmptySeg!).ShouldBe(expectedEmptySeg);

        // Under DefaultIgnoreCondition.Never, default(Rune) MUST throw XmlProcessingException on both FastWrite and CoreWriter!
        var strictCtx = SgModernScalarsDefaultContext.Default;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => strictCtx.TrySerialize(typeof(SgSecurityBoundsDoc), doc, out _));
        using var errMs = new MemoryStream();
        using CoreXmlWriter errW = strictCtx.Options.CreateCandidateWriter(errMs);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => strictCtx.TrySerialize(typeof(SgSecurityBoundsDoc), doc, errW));
    }

    [Test]
    public void ModernBclScalars_ParameterizedRecord_CaseInsensitive_ApplyDefaults_And_RespectNullable()
    {
        var opts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        var ctx = new SgModernScalarsDefaultContext(new XmlSerializerOptions(opts));
        var metaCtx = new SgModernScalarsMetadataContext(new XmlSerializerOptions(opts));
        var sample = new SgModernRecord(
            BigInteger.Parse("987654321098765432109876543210", CultureInfo.InvariantCulture),
            new Rune(0x1F600),
            IPAddress.Parse("192.0.2.10"),
            new IPNetwork(IPAddress.Parse("10.0.0.0"), 8),
            new IPEndPoint(IPAddress.IPv6Loopback, 9000),
            TimeZoneInfo.Utc,
            CultureInfo.GetCultureInfo("en-GB"),
            new Complex(3.5, -1.25),
            new ArraySegment<byte>([0, 11, 22, 33, 44], 1, 3));

        ctx.TrySerialize(typeof(SgModernRecord), sample, out byte[]? utf8).ShouldBeTrue();
        Encoding.UTF8.GetString(utf8!).ShouldBe(S.Serialize(sample));
        Encoding.UTF8.GetString(utf8!).ShouldBe(S.Serialize(sample, metaCtx));

        // Deserialize with mixed casing via fast path
        string mixedCase = Encoding.UTF8.GetString(utf8!)
            .Replace("<Amount>", "<aMoUnT>", StringComparison.Ordinal)
            .Replace("</Amount>", "</aMoUnT>", StringComparison.Ordinal)
            .Replace("<Culture>", "<CULTURE>", StringComparison.Ordinal)
            .Replace("</Culture>", "</CULTURE>", StringComparison.Ordinal);
        byte[] mixedUtf8 = Encoding.UTF8.GetBytes(mixedCase);

        ctx.TryDeserialize(typeof(SgModernRecord), mixedUtf8, out object? backObj).ShouldBeTrue();
        var back = backObj.ShouldBeOfType<SgModernRecord>();
        back.Amount.ShouldBe(sample.Amount);
        back.Symbol.ShouldBe(sample.Symbol);
        back.Address.ShouldBe(sample.Address);
        back.Network.ShouldBe(sample.Network);
        back.Endpoint.ShouldBe(sample.Endpoint);
        back.Zone.Id.ShouldBe(sample.Zone.Id);
        back.Culture.Name.ShouldBe(sample.Culture.Name);
        back.Factor.ShouldBe(sample.Factor);
        back.Slice.AsSpan().ToArray().ShouldBe(sample.Slice.AsSpan().ToArray());

        // RespectNullableAnnotations & ApplyDefaultValuesOnRead
        var rnCtx = new SgModernScalarsDefaultContext(new XmlSerializerOptions
        {
            RespectNullableAnnotations = true,
            ApplyDefaultValuesOnRead = true,
        });
        var badDoc = new SgModernRespectNullableDoc { Ip = null! };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => rnCtx.TrySerialize(typeof(SgModernRespectNullableDoc), badDoc, out _));

        byte[] nilIpXml = "<SgModernRespectNullableDoc><Ip xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></SgModernRespectNullableDoc>"u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgModernRespectNullableDoc>(nilIpXml, rnCtx));

        byte[] defaultLabelXml = "<SgModernRespectNullableDoc><Ip>127.0.0.1</Ip></SgModernRespectNullableDoc>"u8.ToArray();
        rnCtx.TryDeserialize(typeof(SgModernRespectNullableDoc), defaultLabelXml, out object? defObj).ShouldBeTrue();
        defObj.ShouldBeOfType<SgModernRespectNullableDoc>().Label.ShouldBe("fallback");
    }

    [Test]
    public void ModernBclScalars_TextModels_EngageFastPath_AndEnforceEmptyNullableTextParity()
    {
        var ctx = SgModernScalarsDefaultContext.Default;

        void CheckRoundTrip<T>(T model, Action<T> verify, bool expectFastSpanRead = true)
        {
            string expected = S.Serialize(model);
            ctx.TrySerialize(typeof(T), model, out byte[]? utf8).ShouldBeTrue();
            Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

            using var rtCwMs = new MemoryStream();
            using (CoreXmlWriter rtCw = ctx.Options.CreateCandidateWriter(rtCwMs))
            {
                ctx.TrySerialize(typeof(T), model, rtCw).ShouldBeTrue();
                rtCw.Flush();
            }
            Encoding.UTF8.GetString(rtCwMs.ToArray()).ShouldBe(expected);

            if (expectFastSpanRead)
            {
                ctx.TryDeserialize(typeof(T), utf8!, out object? fastBack).ShouldBeTrue();
                verify(fastBack.ShouldBeOfType<T>());
            }
            else
            {
                T? generalBack = S.Deserialize<T>(utf8!, ctx);
                verify(generalBack.ShouldBeOfType<T>());
            }

            using CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(expected));
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(T), cr, out object? coreBack).ShouldBeTrue();
            verify(coreBack.ShouldBeOfType<T>());
        }

        CheckRoundTrip(new SgTextBigInt { Value = BigInteger.Parse("-420000000000000000000", CultureInfo.InvariantCulture) },
            x => x.Value.ShouldBe(BigInteger.Parse("-420000000000000000000", CultureInfo.InvariantCulture)));
        CheckRoundTrip(new SgTextRune { Value = new Rune(0x1F680) }, x => x.Value.ShouldBe(new Rune(0x1F680)));
        CheckRoundTrip(new SgTextIp { Value = IPAddress.Parse("2001:db8::5") }, x => x.Value.ShouldBe(IPAddress.Parse("2001:db8::5")));
        CheckRoundTrip(new SgTextNet { Value = new IPNetwork(IPAddress.Parse("10.0.0.0"), 8) },
            x => x.Value.ShouldBe(new IPNetwork(IPAddress.Parse("10.0.0.0"), 8)));
        CheckRoundTrip(new SgTextEp { Value = new IPEndPoint(IPAddress.Loopback, 443) },
            x => x.Value.ShouldBe(new IPEndPoint(IPAddress.Loopback, 443)));
        CheckRoundTrip(new SgTextTz { Value = TimeZoneInfo.Utc }, x => x.Value!.Id.ShouldBe(TimeZoneInfo.Utc.Id));
        CheckRoundTrip(new SgTextCulture { Value = CultureInfo.InvariantCulture }, x => x.Value.ShouldBe(CultureInfo.InvariantCulture));
        CheckRoundTrip(new SgTextCulture { Value = CultureInfo.GetCultureInfo("en-US") }, x => x.Value!.Name.ShouldBe("en-US"));
        CheckRoundTrip(new SgTextComplex { Value = new Complex(-1.5, 2.5) }, x => x.Value.ShouldBe(new Complex(-1.5, 2.5)));
        CheckRoundTrip(new SgTextSegment { Value = new ArraySegment<byte>([0, 4, 5, 6, 9], 1, 3) },
            x => x.Value.AsSpan().ToArray().ShouldBe(new byte[] { 4, 5, 6 }));
        CheckRoundTrip(new SgTextSegment { Value = new ArraySegment<byte>([]) },
            x => { x.Value.Array.ShouldNotBeNull(); x.Value.Count.ShouldBe(0); });
        CheckRoundTrip(new SgTextNullableSegment { Value = new ArraySegment<byte>([7, 8]) },
            x => x.Value!.Value.AsSpan().ToArray().ShouldBe(new byte[] { 7, 8 }));
        CheckRoundTrip(new SgTextNullableSegment { Value = null }, x => x.Value.ShouldBeNull(), expectFastSpanRead: false);
        CheckRoundTrip(new SgTextNullableBigInt { Value = new BigInteger(99) }, x => x.Value.ShouldBe(new BigInteger(99)));
        CheckRoundTrip(new SgTextNullableBigInt { Value = null }, x => x.Value.ShouldBeNull(), expectFastSpanRead: false);

        // Empty nullable [XmlText] ArraySegment<byte>? MUST throw identically across Reflection, FastWrite, and CoreWriter!
        var emptyNullableSeg = new SgTextNullableSegment { Value = new ArraySegment<byte>([]) };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(emptyNullableSeg));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TrySerialize(typeof(SgTextNullableSegment), emptyNullableSeg, out _));
        using var cwMs = new MemoryStream();
        using CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwMs);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TrySerialize(typeof(SgTextNullableSegment), emptyNullableSeg, cw));
    }

    [Test]
    public async Task ModernBclScalars_StreamingLargeBigIntegerAndArraySegment_SmallPipeWriter_MatchesReflection()
    {
        var opts = new XmlSerializerOptions { DefaultBufferSize = 512 };
        var ctx = new SgModernScalarsDefaultContext(new XmlSerializerOptions(opts));
        byte[] raw = new byte[16000];
        for (int i = 0; i < raw.Length; i++) raw[i] = (byte)((i * 37 + 13) & 0xFF);

        var doc = new SgStreamingModernDoc
        {
            Title = "large-stream",
            HugeNumber = BigInteger.Parse("1" + new string('9', 5000), CultureInfo.InvariantCulture),
            LargeSlice = new ArraySegment<byte>(raw, 77, 15000),
            OptionalHuge = BigInteger.Parse("-" + new string('7', 4500), CultureInfo.InvariantCulture),
            OptionalSlice = new ArraySegment<byte>(raw, 100, 4096),
            QNameItems =
            [
                new SgQNameNestedChild
                {
                    ChildAttr = new XmlQualifiedName("AttrItem", "urn:stream-q1"),
                    ChildElem = new XmlQualifiedName("ElemReuse", "urn:stream-q1"),
                    ChildExp = new XmlExpandedName("ExpFresh", "urn:stream-q2"),
                },
            ],
        };

        string expected = S.Serialize(doc);
        string pipeXml = await SerializeSmallPipeAsync(doc, ctx, expectFastPipe: true);
        pipeXml.ShouldBe(expected);

        // Also verify with WriteIndented = true
        var indentCtx = new SgModernScalarsDefaultContext(new XmlSerializerOptions { WriteIndented = true, DefaultBufferSize = 512 });
        string expectedIndent = S.Serialize(doc, new XmlSerializerOptions { WriteIndented = true });
        string pipeIndentXml = await SerializeSmallPipeAsync(doc, indentCtx, expectFastPipe: true);
        pipeIndentXml.ShouldBe(expectedIndent);

        // DeserializeAsync via PipeReader round-trip
        var readPipe = new Pipe();
        await readPipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(pipeXml));
        await readPipe.Writer.CompleteAsync();
        SgStreamingModernDoc? rt = await S.DeserializeAsync<SgStreamingModernDoc>(readPipe.Reader, ctx);
        await readPipe.Reader.CompleteAsync();
        rt.ShouldNotBeNull();
        rt!.Title.ShouldBe(doc.Title);
        rt.HugeNumber.ShouldBe(doc.HugeNumber);
        rt.LargeSlice.AsSpan().ToArray().ShouldBe(doc.LargeSlice.AsSpan().ToArray());
        rt.OptionalHuge.ShouldBe(doc.OptionalHuge);
        rt.OptionalSlice!.Value.AsSpan().ToArray().ShouldBe(doc.OptionalSlice!.Value.AsSpan().ToArray());
        (rt.QNameItems!).ShouldHaveSingleItem();
        rt.QNameItems![0].ChildAttr.ShouldBe(doc.QNameItems![0].ChildAttr);
        rt.QNameItems[0].ChildElem.ShouldBe(doc.QNameItems[0].ChildElem);
        rt.QNameItems[0].ChildExp.ShouldBe(doc.QNameItems[0].ChildExp);
    }

    [Test]
    public void ModernBclScalars_And_QName_RootScalarsAndRootCollections_EngageFastPath()
    {
        var ctx = SgModernScalarsDefaultContext.Default;
        var metaCtx = SgModernScalarsMetadataContext.Default;

        void CheckRoot<T>(T value, Action<T> verify, bool checkMeta = true)
        {
            string expected = S.Serialize(value);
            if (checkMeta)
                S.Serialize(value, metaCtx).ShouldBe(expected);

            ctx.TrySerialize(typeof(T), value, out byte[]? utf8).ShouldBeTrue();
            Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

            using var cwMs = new MemoryStream();
            using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwMs))
            {
                ctx.TrySerialize(typeof(T), value, cw).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(cwMs.ToArray()).ShouldBe(expected);

            ctx.TryDeserialize(typeof(T), utf8!, out object? fastObj).ShouldBeTrue();
            verify(fastObj is null ? default! : (T)fastObj);

            using CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(expected));
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(T), cr, out object? coreObj).ShouldBeTrue();
            verify(coreObj is null ? default! : (T)coreObj);
        }

        CheckRoot(BigInteger.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture),
            v => v.ShouldBe(BigInteger.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture)));
        CheckRoot<BigInteger?>(new BigInteger(-77), v => v.ShouldBe(new BigInteger(-77)), checkMeta: false);
        CheckRoot<BigInteger?>(null, v => v.ShouldBeNull(), checkMeta: false);
        CheckRoot(new Rune(0x1F600), v => v.ShouldBe(new Rune(0x1F600)));
        CheckRoot<Rune?>(new Rune('Z'), v => v.ShouldBe(new Rune('Z')), checkMeta: false);
        // IPAddress.Loopback / Any / IPv6Loopback are nested IPAddress+ReadOnlyIPAddress instances!
        CheckRoot(IPAddress.Loopback, v => v.ShouldBe(IPAddress.Loopback));
        CheckRoot(IPAddress.Any, v => v.ShouldBe(IPAddress.Any));
        CheckRoot(IPAddress.IPv6Loopback, v => v.ShouldBe(IPAddress.IPv6Loopback));
        CheckRoot(IPAddress.Parse("192.0.2.55"), v => v.ShouldBe(IPAddress.Parse("192.0.2.55")));
        CheckRoot(new IPNetwork(IPAddress.Parse("10.0.0.0"), 8), v => v.ShouldBe(new IPNetwork(IPAddress.Parse("10.0.0.0"), 8)));
        CheckRoot<IPNetwork?>(null, v => v.ShouldBeNull(), checkMeta: false);
        CheckRoot(new IPEndPoint(IPAddress.IPv6Loopback, 8080), v => v.ShouldBe(new IPEndPoint(IPAddress.IPv6Loopback, 8080)));
        CheckRoot(TimeZoneInfo.Utc, v => v.Id.ShouldBe(TimeZoneInfo.Utc.Id));
        CheckRoot(CultureInfo.InvariantCulture, v => v.ShouldBe(CultureInfo.InvariantCulture));
        CheckRoot(CultureInfo.GetCultureInfo("de-DE"), v => v.Name.ShouldBe("de-DE"));
        CheckRoot(new Complex(2.5, -3.5), v => v.ShouldBe(new Complex(2.5, -3.5)));
        CheckRoot<Complex?>(new Complex(double.NaN, double.PositiveInfinity),
            v => (v.HasValue && double.IsNaN(v.Value.Real) && double.IsPositiveInfinity(v.Value.Imaginary)).ShouldBeTrue(), checkMeta: false);
        CheckRoot(new ArraySegment<byte>([0, 7, 8, 9, 0], 1, 3), v => v.AsSpan().ToArray().ShouldBe(new byte[] { 7, 8, 9 }));
        CheckRoot(new ArraySegment<byte>([]), v => { v.Array.ShouldNotBeNull(); v.Count.ShouldBe(0); });
        CheckRoot<ArraySegment<byte>?>(null, v => v.ShouldBeNull(), checkMeta: false);

        CheckRoot(new XmlQualifiedName("RootItem", "urn:root-q"), v => v.ShouldBe(new XmlQualifiedName("RootItem", "urn:root-q")));
        CheckRoot(XmlQualifiedName.Empty, v => v.ShouldBe(XmlQualifiedName.Empty));
        CheckRoot(new XmlExpandedName("RootExp", "urn:root-e"), v => v.ShouldBe(new XmlExpandedName("RootExp", "urn:root-e")));
        CheckRoot(new XmlExpandedName(string.Empty, string.Empty), v => v.IsEmpty.ShouldBeTrue());

        // Root collections
        CheckRoot(new List<BigInteger> { BigInteger.Zero, BigInteger.Pow(2, 100) },
            v => v.ShouldBe([BigInteger.Zero, BigInteger.Pow(2, 100)]));
        CheckRoot(new IPAddress?[] { IPAddress.Loopback, null, IPAddress.Parse("2001:db8::1") },
            v => v.ShouldBe(new IPAddress?[] { IPAddress.Loopback, null, IPAddress.Parse("2001:db8::1") }));
        CheckRoot(new HashSet<Rune> { new Rune('A'), new Rune(0x1F680) },
            v => v.SetEquals([new Rune('A'), new Rune(0x1F680)]).ShouldBeTrue());
        CheckRoot(ImmutableArray.Create(new IPEndPoint(IPAddress.Loopback, 80), new IPEndPoint(IPAddress.IPv6Loopback, 443)),
            v => v.ShouldBe<IPEndPoint>([new IPEndPoint(IPAddress.Loopback, 80), new IPEndPoint(IPAddress.IPv6Loopback, 443)]));
        CheckRoot(new List<XmlQualifiedName?> { new("One", "urn:one"), null, XmlQualifiedName.Empty },
            v => v.ShouldBe(new List<XmlQualifiedName?> { new("One", "urn:one"), null, XmlQualifiedName.Empty }));
        CheckRoot(new XmlExpandedName?[] { new("Two", "urn:two"), null, new(string.Empty, string.Empty) },
            v => v.ShouldBe(new XmlExpandedName?[] { new("Two", "urn:two"), null, new(string.Empty, string.Empty) }));
    }

    [Test]
    public void ModernBclScalars_SecurityBounds_Rfc4648PadBits_And_CultureInvariance()
    {
        var ctx = SgModernScalarsDefaultContext.Default;

        // Oversized BigInteger (> 10,000 significant digits) MUST fail on both FastRead and CoreReader
        string hugeDigits = "1" + new string('0', 10005);
        byte[] hugeBigXml = Encoding.UTF8.GetBytes($"<SgSecurityBoundsDoc><Big>{hugeDigits}</Big></SgSecurityBoundsDoc>");
        ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), hugeBigXml, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<SgSecurityBoundsDoc>(hugeBigXml, ctx));
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(Encoding.UTF8.GetString(hugeBigXml))))
        {
            cr.MoveToContent();
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), cr, out _));
        }

        // RFC 4648 §3.5 non-zero pad bits MUST fail on BOTH net10.0 & net11.0 across FastRead AND CoreReader!
        foreach (string badB64 in new[] { "Zh==", "Zm9=", "Zg==\u00A0" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<SgSecurityBoundsDoc><Seg>{badB64}</Seg></SgSecurityBoundsDoc>");
            ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), badXml, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<SgSecurityBoundsDoc>(badXml, ctx));
            using CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(Encoding.UTF8.GetString(badXml)));
            cr.MoveToContent();
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), cr, out _));
        }

        // TimeZoneInfo path traversal privacy-safe error
        const string tzSecret = "../secret-zone-sentinel-xyz";
        byte[] badTzXml = Encoding.UTF8.GetBytes($"<SgSecurityBoundsDoc><Tz>{tzSecret}</Tz></SgSecurityBoundsDoc>");
        ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), badTzXml, out _).ShouldBeFalse();
        FormatException tzEx = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<SgSecurityBoundsDoc>(badTzXml, ctx));
        tzEx.Message.ShouldNotContain(tzSecret,Shouldly.Case.Sensitive);

        // CultureInfo empty vs whitespace-only
        byte[] emptyCiXml = "<SgSecurityBoundsDoc><Ci /></SgSecurityBoundsDoc>"u8.ToArray();
        ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), emptyCiXml, out object? emptyCiObj).ShouldBeTrue();
        emptyCiObj.ShouldBeOfType<SgSecurityBoundsDoc>().Ci.ShouldBe(CultureInfo.InvariantCulture);

        byte[] wsCiXml = "<SgSecurityBoundsDoc><Ci>   </Ci></SgSecurityBoundsDoc>"u8.ToArray();
        ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), wsCiXml, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<SgSecurityBoundsDoc>(wsCiXml, ctx));

        // Culture invariance under fr-FR (comma decimal separator)
        CultureInfo prevCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var doc = new SgSecurityBoundsDoc
            {
                Big = new BigInteger(-123456),
                Symbol = new Rune('A'),
                Cx = new Complex(1.5, -2.75),
                Seg = new ArraySegment<byte>([1, 2, 3]),
            };
            ctx.TrySerialize(typeof(SgSecurityBoundsDoc), doc, out byte[]? frUtf8).ShouldBeTrue();
            string frXml = Encoding.UTF8.GetString(frUtf8!);
            frXml.ShouldContain("<Cx>1.5,-2.75</Cx>",Shouldly.Case.Sensitive);
            ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), frUtf8!, out object? frBack).ShouldBeTrue();
            frBack.ShouldBeOfType<SgSecurityBoundsDoc>().Cx.ShouldBe(doc.Cx);
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task QNameAndExpandedName_Envelope_EngagesFastPath_AndMatchesOracleByteForByte(bool writeIndented)
    {
        var baseOpts = new XmlSerializerOptions { WriteIndented = writeIndented };
        var defaultCtx = new SgModernScalarsDefaultContext(new XmlSerializerOptions(baseOpts));
        var metaCtx = new SgModernScalarsMetadataContext(new XmlSerializerOptions(baseOpts));
        var reflectionOpts = new XmlSerializerOptions(baseOpts);
        reflectionOpts.MakeReadOnly();

        var sample = new SgQNameEnvelope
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
            EmptyE = new XmlExpandedName(string.Empty, string.Empty),
            NilE = null,
            QArray = [new XmlQualifiedName("A1", "urn:prebound-p"), null, new XmlQualifiedName("A2", "urn:arr-dyn"), XmlQualifiedName.Empty],
            EList = [new XmlExpandedName("E1", "urn:alt"), new XmlExpandedName("E2", "urn:list-dyn")],
            UnwrappedQs = [new XmlQualifiedName("U1", "urn:prebound-p"), new XmlQualifiedName("U2", "urn:unwrapped-dyn")],
            Child = new SgQNameNestedChild
            {
                ChildAttr = new XmlQualifiedName("ChildAttrShared", "urn:child-shared"),
                ChildElem = new XmlQualifiedName("ChildElemReusesQ", "urn:child-shared"),
                ChildExp = new XmlExpandedName("ChildExpReusesRoot", "urn:prebound-p"),
            },
        };

        string expectedXml = S.Serialize(sample, reflectionOpts);
        S.Serialize(sample, metaCtx).ShouldBe(expectedXml);

        // Direct SourceGen FastWrite engages!
        defaultCtx.TrySerialize(typeof(SgQNameEnvelope), sample, out byte[]? utf8).ShouldBeTrue();
        Encoding.UTF8.GetString(utf8!).ShouldBe(expectedXml);

        // Direct SourceGen FastRead engages!
        defaultCtx.TryDeserialize(typeof(SgQNameEnvelope), utf8!, out object? backObj).ShouldBeTrue();
        AssertQNameEnvelopeEqual(sample, backObj.ShouldBeOfType<SgQNameEnvelope>());

        // CoreXmlWriter (when !WriteIndented) & CoreXmlReader engage!
        if (!writeIndented)
        {
            using var cwMs = new MemoryStream();
            using (CoreXmlWriter cw = defaultCtx.Options.CreateCandidateWriter(cwMs))
            {
                defaultCtx.TrySerialize(typeof(SgQNameEnvelope), sample, cw).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(cwMs.ToArray()).ShouldBe(expectedXml);
        }

        using (CoreXmlReader cr = defaultCtx.Options.CreateReader(new StringReader(expectedXml)))
        {
            cr.MoveToContent();
            defaultCtx.TryDeserialize(typeof(SgQNameEnvelope), cr, out object? crObj).ShouldBeTrue();
            AssertQNameEnvelopeEqual(sample, crObj.ShouldBeOfType<SgQNameEnvelope>());
        }

        // Async Stream parity
        using var asyncMs = new MemoryStream();
        await S.SerializeAsync(asyncMs, sample, defaultCtx);
        Encoding.UTF8.GetString(asyncMs.ToArray()).ShouldBe(expectedXml);
        asyncMs.Position = 0;
        SgQNameEnvelope? asyncBack = await S.DeserializeAsync<SgQNameEnvelope>(asyncMs, defaultCtx);
        AssertQNameEnvelopeEqual(sample, asyncBack!);

        // Prebound Options.Namespaces: FastWrite cleanly declines to general engine, FastRead STILL engages!
        var ns = new XmlSerializerNamespaces();
        ns.Add("env", "urn:env");
        ns.Add("p", "urn:prebound-p");
        ns.Add("alt", "urn:alt");
        var nsOpts = new XmlSerializerOptions { WriteIndented = writeIndented, Namespaces = ns };
        var nsCtx = new SgModernScalarsDefaultContext(new XmlSerializerOptions(nsOpts));
        string expectedNsXml = S.Serialize(sample, nsOpts);
        nsCtx.TrySerialize(typeof(SgQNameEnvelope), sample, out _).ShouldBeFalse();
        S.Serialize(sample, nsCtx).ShouldBe(expectedNsXml);
        nsCtx.TryDeserialize(typeof(SgQNameEnvelope), Encoding.UTF8.GetBytes(expectedNsXml), out object? nsBackObj).ShouldBeTrue();
        AssertQNameEnvelopeEqual(sample, nsBackObj.ShouldBeOfType<SgQNameEnvelope>());
    }

    private static void AssertQNameEnvelopeEqual(SgQNameEnvelope expected, SgQNameEnvelope actual)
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

    [Test]
    public void QNameAndExpandedName_TextDocs_ElementLocalScope_NoLeak_CommentsCdataEntities_AndNullableText()
    {
        var ctx = SgModernScalarsDefaultContext.Default;

        // 1. QName [XmlText] + QName [XmlAttribute] (shared ns -> reuses q1; distinct ns -> q1 + q2; empty -> <QNameText ...></QNameText>)
        foreach (var doc in new[]
        {
            new SgQNameTextDoc { AttrQ = new XmlQualifiedName("A", "urn:shared"), TextQ = new XmlQualifiedName("T", "urn:shared") },
            new SgQNameTextDoc { AttrQ = new XmlQualifiedName("A", "urn:one"), TextQ = new XmlQualifiedName("T", "urn:two") },
            new SgQNameTextDoc { AttrQ = new XmlQualifiedName("A", "urn:qt"), TextQ = XmlQualifiedName.Empty },
            new SgQNameTextDoc { AttrQ = null, TextQ = new XmlQualifiedName("InDefault", "urn:qt") },
        })
        {
            string expected = S.Serialize(doc);
            ctx.TrySerialize(typeof(SgQNameTextDoc), doc, out byte[]? utf8).ShouldBeTrue();
            Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

            using var cwMs = new MemoryStream();
            using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwMs))
            {
                ctx.TrySerialize(typeof(SgQNameTextDoc), doc, cw).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(cwMs.ToArray()).ShouldBe(expected);

            ctx.TryDeserialize(typeof(SgQNameTextDoc), utf8!, out object? backObj).ShouldBeTrue();
            var back = backObj.ShouldBeOfType<SgQNameTextDoc>();
            back.AttrQ.ShouldBe(doc.AttrQ);
            back.TextQ.ShouldBe(doc.TextQ);

            using CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(expected));
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(SgQNameTextDoc), cr, out object? crObj).ShouldBeTrue();
            var crBack = crObj.ShouldBeOfType<SgQNameTextDoc>();
            crBack.AttrQ.ShouldBe(doc.AttrQ);
            crBack.TextQ.ShouldBe(doc.TextQ);
        }

        // Unqualified QName text inside xmlns="urn:qt" writes "Plain" identically to Reflection and resolves under active default ns "urn:qt".
        var plainInNs = new SgQNameTextDoc { AttrQ = null, TextQ = new XmlQualifiedName("Plain", "") };
        string expectedPlainInNs = S.Serialize(plainInNs);
        ctx.TrySerialize(typeof(SgQNameTextDoc), plainInNs, out byte[]? plainInNsUtf8).ShouldBeTrue();
        Encoding.UTF8.GetString(plainInNsUtf8!).ShouldBe(expectedPlainInNs);
        ctx.TryDeserialize(typeof(SgQNameTextDoc), plainInNsUtf8!, out object? plainInNsObj).ShouldBeTrue();
        plainInNsObj.ShouldBeOfType<SgQNameTextDoc>().TextQ.ShouldBe(S.Deserialize<SgQNameTextDoc>(expectedPlainInNs)!.TextQ);

        // 2. XmlExpandedName [XmlText] with comments, CDATA, and entity references
        string richTextXml = "<ExpandedText xmlns=\"urn:et\" xmlns:k=\"urn:k\" attrE=\"k:A\"><!-- c --><![CDATA[k:]]>&#x42;</ExpandedText>";
        byte[] richUtf8 = Encoding.UTF8.GetBytes(richTextXml);
        ctx.TryDeserialize(typeof(SgExpandedNameTextDoc), richUtf8, out object? richFastObj).ShouldBeTrue();
        var richFast = richFastObj.ShouldBeOfType<SgExpandedNameTextDoc>();
        richFast.AttrE.ShouldBe(new XmlExpandedName("A", "urn:k"));
        richFast.TextE.ShouldBe(new XmlExpandedName("B", "urn:k"));

        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(richTextXml)))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(SgExpandedNameTextDoc), cr, out object? richCoreObj).ShouldBeTrue();
            var richCore = richCoreObj.ShouldBeOfType<SgExpandedNameTextDoc>();
            richCore.AttrE.ShouldBe(richFast.AttrE);
            richCore.TextE.ShouldBe(richFast.TextE);
        }

        // 3. Element-local xmlns:loc resolves on the declaring child and does NOT leak to the next sibling!
        // Also verify shadowed default xmlns on a prefixed element (<p:DefaultNsQ xmlns="urn:inner">) resolves unprefixed QName text to "urn:inner" while keeping element namespace ""!
        byte[] localScopeXml = "<e:QNameEnvelope xmlns:e=\"urn:env\" xmlns=\"urn:outer\"><BoundPrefixQ xmlns:loc=\"urn:local\" xmlns=\"\">loc:LocalVal</BoundPrefixQ><DefaultNsQ xmlns=\"\" xmlns:in=\"urn:inner\">in:InnerVal</DefaultNsQ><EmptyNsQ xmlns=\"\">NoNs</EmptyNsQ></e:QNameEnvelope>"u8.ToArray();
        ctx.TryDeserialize(typeof(SgQNameEnvelope), localScopeXml, out object? scopedObj).ShouldBeTrue();
        var scoped = scopedObj.ShouldBeOfType<SgQNameEnvelope>();
        scoped.BoundPrefixQ.ShouldBe(new XmlQualifiedName("LocalVal", "urn:local"));
        scoped.DefaultNsQ.ShouldBe(new XmlQualifiedName("InnerVal", "urn:inner"));
        scoped.EmptyNsQ.ShouldBe(new XmlQualifiedName("NoNs", ""));

        // And verify default xmlns shadowing on QName text (<QNameText xmlns="urn:qt">InDefault</QNameText>)
        byte[] defaultShadowXml = "<QNameText xmlns=\"urn:qt\">InDefault</QNameText>"u8.ToArray();
        ctx.TryDeserialize(typeof(SgQNameTextDoc), defaultShadowXml, out object? shadowObj).ShouldBeTrue();
        shadowObj.ShouldBeOfType<SgQNameTextDoc>().TextQ.ShouldBe(new XmlQualifiedName("InDefault", "urn:qt"));

        byte[] leakedPrefixXml = "<QNameEnvelope xmlns=\"urn:env\"><BoundPrefixQ xmlns:loc=\"urn:local\" xmlns=\"\">loc:Ok</BoundPrefixQ><UnboundQ xmlns=\"\">loc:Leaked</UnboundQ></QNameEnvelope>"u8.ToArray();
        ctx.TryDeserialize(typeof(SgQNameEnvelope), leakedPrefixXml, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgQNameEnvelope>(leakedPrefixXml, ctx));

        // 4. QName attribute combined with nullable value-type [XmlText] (both present and null!)
        foreach (var qnt in new[]
        {
            new SgQNameAttrAndNullableValueTextDoc { Tag = new XmlQualifiedName("T1", "urn:unbound-t"), Count = 42 },
            new SgQNameAttrAndNullableValueTextDoc { Tag = new XmlQualifiedName("T2", "urn:unbound-t"), Count = null },
        })
        {
            string expected = S.Serialize(qnt);
            ctx.TrySerialize(typeof(SgQNameAttrAndNullableValueTextDoc), qnt, out byte[]? utf8).ShouldBeTrue();
            Encoding.UTF8.GetString(utf8!).ShouldBe(expected);
            if (qnt.Count.HasValue)
            {
                ctx.TryDeserialize(typeof(SgQNameAttrAndNullableValueTextDoc), utf8!, out object? backObj).ShouldBeTrue();
                var back = backObj.ShouldBeOfType<SgQNameAttrAndNullableValueTextDoc>();
                back.Tag.ShouldBe(qnt.Tag);
                back.Count.ShouldBe(qnt.Count);
            }
            else
            {
                var back = S.Deserialize<SgQNameAttrAndNullableValueTextDoc>(utf8!, ctx);
                back.ShouldNotBeNull();
                back!.Tag.ShouldBe(qnt.Tag);
                back.Count.ShouldBeNull();
            }
        }
    }

    [Test]
    public void QName_UnboundAttrCollisionDoc_DeclinesFastWriteCleanly_AndMatchesReflection()
    {
        var ctx = SgModernScalarsDefaultContext.Default;
        var doc = new SgUnboundAttrCollisionDoc
        {
            TypeAttr = new XmlQualifiedName("Widget", "urn:collision"),
            Child = "hello",
        };
        var list = new List<SgUnboundAttrCollisionDoc> { doc };

        // Must cleanly decline FastWrite and CoreWriter (for both model and root collection) to prevent synthetic prefix collision!
        ctx.TrySerialize(typeof(SgUnboundAttrCollisionDoc), doc, out _).ShouldBeFalse();
        ctx.TrySerialize(typeof(List<SgUnboundAttrCollisionDoc>), list, out _).ShouldBeFalse();

        using (var ms = new MemoryStream())
        using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(ms))
        {
            ctx.TrySerialize(typeof(SgUnboundAttrCollisionDoc), doc, cw).ShouldBeFalse();
            ctx.TrySerialize(typeof(List<SgUnboundAttrCollisionDoc>), list, cw).ShouldBeFalse();
        }

        // General serializer via SourceGen context still produces exact byte-for-byte parity with Reflection!
        string expected = S.Serialize(doc);
        string actual = S.Serialize(doc, ctx);
        actual.ShouldBe(expected);

        string expectedList = S.Serialize(list);
        S.Serialize(list, ctx).ShouldBe(expectedList);

        // FastRead STILL engages and round-trips cleanly!
        byte[] utf8 = Encoding.UTF8.GetBytes(actual);
        ctx.TryDeserialize(typeof(SgUnboundAttrCollisionDoc), utf8, out object? backObj).ShouldBeTrue();
        var back = backObj.ShouldBeOfType<SgUnboundAttrCollisionDoc>();
        back.TypeAttr.ShouldBe(doc.TypeAttr);
        back.Child.ShouldBe(doc.Child);
    }

    [Test]
    public void QName_Xml10EditionFourth_And_CoreWriterNonStartState_MaintainExactParity()
    {
        var fourthOpts = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        var fourthCtx = new SgModernScalarsDefaultContext(new XmlSerializerOptions(fourthOpts));

        var valid4e = new SgOuterFourthEditionQNameDoc
        {
            Child = new SgInnerFourthEditionQNameChild { Code = new XmlQualifiedName("Valid4e", "urn:four") },
        };
        string expected4e = S.Serialize(valid4e, fourthOpts);
        fourthCtx.TrySerialize(typeof(SgOuterFourthEditionQNameDoc), valid4e, out byte[]? utf84e).ShouldBeTrue();
        Encoding.UTF8.GetString(utf84e!).ShouldBe(expected4e);
        fourthCtx.TryDeserialize(typeof(SgOuterFourthEditionQNameDoc), utf84e!, out object? back4e).ShouldBeTrue();
        back4e.ShouldBeOfType<SgOuterFourthEditionQNameDoc>().Child!.Code.ShouldBe(valid4e.Child.Code);

        using (var cwMs = new MemoryStream())
        {
            using (CoreXmlWriter cw = fourthCtx.Options.CreateCandidateWriter(cwMs))
            {
                fourthCtx.TrySerialize(typeof(SgOuterFourthEditionQNameDoc), valid4e, cw).ShouldBeTrue();
                cw.Flush();
            }
            Encoding.UTF8.GetString(cwMs.ToArray()).ShouldBe(expected4e);
        }

        // 5e-only NCName (\u0370) MUST throw ArgumentException on Fourth Edition write across FastWrite and CoreWriter!
        var fifthOnly = new SgOuterFourthEditionQNameDoc
        {
            Child = new SgInnerFourthEditionQNameChild { Code = new XmlQualifiedName("\u0370Name", "urn:four") },
        };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => fourthCtx.TrySerialize(typeof(SgOuterFourthEditionQNameDoc), fifthOnly, out _));
        using (var errMs = new MemoryStream())
        using (CoreXmlWriter errW = fourthCtx.Options.CreateCandidateWriter(errMs))
        {
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => fourthCtx.TrySerialize(typeof(SgOuterFourthEditionQNameDoc), fifthOnly, errW));
        }

        // 5e-only NCName succeeds under Fifth Edition and throws XmlProcessingException under Fourth Edition read!
        string fifthXml = S.Serialize(fifthOnly);
        byte[] fifthUtf8 = Encoding.UTF8.GetBytes(fifthXml);
        S.Deserialize<SgOuterFourthEditionQNameDoc>(fifthUtf8, SgModernScalarsDefaultContext.Default)!.Child!.Code.ShouldBe(fifthOnly.Child.Code);
        fourthCtx.TryDeserialize(typeof(SgOuterFourthEditionQNameDoc), fifthUtf8, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgOuterFourthEditionQNameDoc>(fifthUtf8, fourthCtx));
        using (CoreXmlReader cr = fourthCtx.Options.CreateReader(new StringReader(fifthXml)))
        {
            cr.MoveToContent();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => fourthCtx.TryDeserialize(typeof(SgOuterFourthEditionQNameDoc), cr, out _));
        }

        // CoreXmlWriter non-Start WriteState MUST decline cleanly so pre-existing xmlns:q1 on outer wrapper isn't shadowed!
        var defaultCtx = SgModernScalarsDefaultContext.Default;
        using var wrapMs = new MemoryStream();
        using (CoreXmlWriter wrapW = defaultCtx.Options.CreateCandidateWriter(wrapMs))
        {
            wrapW.WriteStartElement("Outer");
            wrapW.WriteAttributeString("xmlns", "q1", "http://www.w3.org/2000/xmlns/", "urn:outer-prebound");
            defaultCtx.TrySerialize(typeof(SgOuterFourthEditionQNameDoc), valid4e, wrapW).ShouldBeFalse();
            S.Serialize(wrapW, valid4e, defaultCtx);
            wrapW.WriteEndElement();
            wrapW.Flush();
        }
        string wrappedXml = Encoding.UTF8.GetString(wrapMs.ToArray());
        wrappedXml.ShouldContain("xmlns:q2=\"urn:four\"",Shouldly.Case.Sensitive);
        wrappedXml.ShouldContain(">q2:Valid4e</Code>",Shouldly.Case.Sensitive);
    }
    [TestCase("false")]
    [TestCase("0")]
    public void QName_XsiNilFalseAndZero_ElementCollectionAndRoot_AcceptedOnCoreReaderAndUtf8Span(string nilToken)
    {
        var ctx = SgModernScalarsDefaultContext.Default;
        var expectedQ = new XmlQualifiedName("LocalQ", "urn:nil-false-q");
        var expectedE = new XmlExpandedName("LocalE", "urn:nil-false-e");

        // 1. Element & collection item QName / ExpandedName with xsi:nil="false" / "0"
        string envelopeXml =
            $"<p:QNameEnvelope xmlns:p=\"urn:env\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            $"<BoundPrefixQ xsi:nil=\"{nilToken}\" xmlns:q=\"urn:nil-false-q\">q:LocalQ</BoundPrefixQ>" +
            $"<BoundPrefixE xsi:nil=\"{nilToken}\" xmlns:e=\"urn:nil-false-e\">e:LocalE</BoundPrefixE>" +
            $"<EmptyQ xsi:nil=\"{nilToken}\" />" +
            $"<EmptyE xsi:nil=\"{nilToken}\" />" +
            $"<QArray><Item xsi:nil=\"{nilToken}\" xmlns:q=\"urn:nil-false-q\">q:LocalQ</Item></QArray>" +
            $"<EList><Item xsi:nil=\"{nilToken}\" xmlns:e=\"urn:nil-false-e\">e:LocalE</Item></EList>" +
            $"</p:QNameEnvelope>";
        byte[] envUtf8 = Encoding.UTF8.GetBytes(envelopeXml);

        // Verify parity against general reflection path too
        var reflEnv = S.Deserialize<SgQNameEnvelope>(envelopeXml);
        reflEnv.ShouldNotBeNull();
        reflEnv!.BoundPrefixQ.ShouldBe(expectedQ);
        reflEnv.BoundPrefixE.ShouldBe(expectedE);
        reflEnv.QArray.ShouldBe([expectedQ]);
        reflEnv.EList.ShouldBe([expectedE]);

        // UTF-8 span fast path cleanly declines on non-nil scalar attributes (xsi:nil="false"/"0") and S.Deserialize(ReadOnlySpan<byte>, ctx) succeeds via CoreReader!
        ctx.TryDeserialize(typeof(SgQNameEnvelope), envUtf8, out _).ShouldBeFalse();
        var spanEnv = S.Deserialize<SgQNameEnvelope>(envUtf8, ctx);
        spanEnv.ShouldNotBeNull();
        spanEnv!.BoundPrefixQ.ShouldBe(expectedQ);
        spanEnv.BoundPrefixE.ShouldBe(expectedE);
        spanEnv.EmptyQ.ShouldBe(XmlQualifiedName.Empty);
        spanEnv.EmptyE.ShouldBe(new XmlExpandedName(string.Empty, string.Empty));
        spanEnv.QArray.ShouldBe([expectedQ]);
        spanEnv.EList.ShouldBe([expectedE]);

        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(envelopeXml)))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(SgQNameEnvelope), cr, out object? crEnvObj).ShouldBeTrue();
            var crEnv = crEnvObj.ShouldBeOfType<SgQNameEnvelope>();
            crEnv.BoundPrefixQ.ShouldBe(expectedQ);
            crEnv.BoundPrefixE.ShouldBe(expectedE);
            crEnv.EmptyQ.ShouldBe(XmlQualifiedName.Empty);
            crEnv.EmptyE.ShouldBe(new XmlExpandedName(string.Empty, string.Empty));
            crEnv.QArray.ShouldBe([expectedQ]);
            crEnv.EList.ShouldBe([expectedE]);
        }

        // 2. Root XmlQualifiedName & XmlExpandedName with xsi:nil="false" / "0"
        string rootQXml = $"<XmlQualifiedName xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"{nilToken}\" xmlns:q=\"urn:nil-false-q\">q:LocalQ</XmlQualifiedName>";
        byte[] rootQUtf8 = Encoding.UTF8.GetBytes(rootQXml);
        S.Deserialize<XmlQualifiedName>(rootQXml).ShouldBe(expectedQ);
        ctx.TryDeserialize(typeof(XmlQualifiedName), rootQUtf8, out _).ShouldBeFalse();
        S.Deserialize<XmlQualifiedName>(rootQUtf8, ctx).ShouldBe(expectedQ);
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(rootQXml)))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(XmlQualifiedName), cr, out object? crRootQ).ShouldBeTrue();
            crRootQ.ShouldBeOfType<XmlQualifiedName>().ShouldBe(expectedQ);
        }

        string rootEXml = $"<XmlExpandedName xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"{nilToken}\" xmlns:e=\"urn:nil-false-e\">e:LocalE</XmlExpandedName>";
        byte[] rootEUtf8 = Encoding.UTF8.GetBytes(rootEXml);
        S.Deserialize<XmlExpandedName>(rootEXml).ShouldBe(expectedE);
        ctx.TryDeserialize(typeof(XmlExpandedName), rootEUtf8, out _).ShouldBeFalse();
        S.Deserialize<XmlExpandedName>(rootEUtf8, ctx).ShouldBe(expectedE);
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(rootEXml)))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(XmlExpandedName), cr, out object? crRootE).ShouldBeTrue();
            crRootE.ShouldBeOfType<XmlExpandedName>().ShouldBe(expectedE);
        }

        // 3. Root collections of XmlQualifiedName / XmlExpandedName with xsi:nil="false" / "0" on items
        string rootListQXml = $"<List xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Item xsi:nil=\"{nilToken}\" xmlns:q=\"urn:nil-false-q\">q:LocalQ</Item></List>";
        byte[] rootListQUtf8 = Encoding.UTF8.GetBytes(rootListQXml);
        S.Deserialize<List<XmlQualifiedName?>>(rootListQXml).ShouldBe([expectedQ]);
        ctx.TryDeserialize(typeof(List<XmlQualifiedName?>), rootListQUtf8, out _).ShouldBeFalse();
        S.Deserialize<List<XmlQualifiedName?>>(rootListQUtf8, ctx).ShouldBe([expectedQ]);
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(rootListQXml)))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(List<XmlQualifiedName?>), cr, out object? crRootListQ).ShouldBeTrue();
            crRootListQ.ShouldBeOfType<List<XmlQualifiedName?>>().ShouldBe([expectedQ]);
        }

        string rootArrEXml = $"<Array xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Item xsi:nil=\"{nilToken}\" xmlns:e=\"urn:nil-false-e\">e:LocalE</Item></Array>";
        byte[] rootArrEUtf8 = Encoding.UTF8.GetBytes(rootArrEXml);
        (S.Deserialize<XmlExpandedName?[]>(rootArrEXml)!).ShouldHaveSingleItem().ShouldBe(expectedE);
        ctx.TryDeserialize(typeof(XmlExpandedName?[]), rootArrEUtf8, out _).ShouldBeFalse();
        (S.Deserialize<XmlExpandedName?[]>(rootArrEUtf8, ctx)!).ShouldHaveSingleItem().ShouldBe(expectedE);
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(rootArrEXml)))
        {
            cr.MoveToContent();
            ctx.TryDeserialize(typeof(XmlExpandedName?[]), cr, out object? crRootArrE).ShouldBeTrue();
            crRootArrE.ShouldBeOfType<XmlExpandedName?[]>().ShouldHaveSingleItem().ShouldBe(expectedE);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task DataContract_SourceGenFastPath_ModernScalarsAndQName_MatchReflectionByteForByte(bool writeIndented)
    {
        var baseOpts = new XmlSerializerOptions { WriteIndented = writeIndented };
        var dcCtx = new SgModernScalarsDataContractContext(new XmlSerializerOptions(baseOpts));
        var reflectionDcOpts = new XmlSerializerOptions(baseOpts) { TypeInfoResolver = new DataContractXmlTypeInfoResolver() };
        reflectionDcOpts.MakeReadOnly();

        var doc = new SgDcModernAndQNameDoc
        {
            Big = BigInteger.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture),
            BigOmitDefault = BigInteger.Zero,
            Symbol = new Rune(0x1F600),
            RuneOmitDefault = default,
            Ip = IPAddress.Parse("192.0.2.77"),
            Net = new IPNetwork(IPAddress.Parse("10.0.0.0"), 8),
            Ep = new IPEndPoint(IPAddress.IPv6Loopback, 443),
            Tz = TimeZoneInfo.Utc,
            Ci = CultureInfo.GetCultureInfo("en-US"),
            CiInv = CultureInfo.InvariantCulture,
            Cx = new Complex(1.5, -2.5),
            Seg = new ArraySegment<byte>([0, 1, 2, 3, 9], 1, 3),
            SegOmitDefault = default,
            SegEmptyKeep = new ArraySegment<byte>([]),
            QName = new XmlQualifiedName("DcQ", "urn:dc-q"),
            EName = new XmlExpandedName("DcE", "urn:sg-dc-modern"),
            BigList = [BigInteger.MinusOne, BigInteger.Pow(2, 96)],
            IpArray = [IPAddress.Loopback, null, IPAddress.Parse("2001:db8::9")],
            QList = [new XmlQualifiedName("ItemQ", "urn:dc-item"), null, XmlQualifiedName.Empty],
            NullableSeg = new ArraySegment<byte>([5, 6]),
        };

        string expected = S.Serialize(doc, reflectionDcOpts);
        expected.ShouldNotContain("<BigOmitDefault",Shouldly.Case.Sensitive);
        expected.ShouldNotContain("<RuneOmitDefault",Shouldly.Case.Sensitive);
        expected.ShouldNotContain("<SegOmitDefault",Shouldly.Case.Sensitive);
        expected.ShouldContain("<SegEmptyKeep />",Shouldly.Case.Sensitive);
        expected.ShouldContain("<CiInv />",Shouldly.Case.Sensitive);

        dcCtx.TrySerialize(typeof(SgDcModernAndQNameDoc), doc, out byte[]? utf8).ShouldBeTrue();
        Encoding.UTF8.GetString(utf8!).ShouldBe(expected);

        dcCtx.TryDeserialize(typeof(SgDcModernAndQNameDoc), utf8!, out object? backObj).ShouldBeTrue();
        var back = backObj.ShouldBeOfType<SgDcModernAndQNameDoc>();
        back.Big.ShouldBe(doc.Big);
        back.Symbol.ShouldBe(doc.Symbol);
        back.Ip.ShouldBe(doc.Ip);
        back.Net.ShouldBe(doc.Net);
        back.Ep.ShouldBe(doc.Ep);
        back.Tz!.Id.ShouldBe(doc.Tz!.Id);
        back.Ci!.Name.ShouldBe(doc.Ci!.Name);
        back.CiInv.ShouldBe(CultureInfo.InvariantCulture);
        back.Cx.ShouldBe(doc.Cx);
        back.Seg.AsSpan().ToArray().ShouldBe(doc.Seg.AsSpan().ToArray());
        back.SegOmitDefault.Array.ShouldBeNull();
        back.SegEmptyKeep.Array.ShouldNotBeNull();
        back.SegEmptyKeep.Count.ShouldBe(0);
        back.QName.ShouldBe(doc.QName);
        back.EName.ShouldBe(doc.EName);
        back.BigList.ShouldBe(doc.BigList);
        back.IpArray.ShouldBe(doc.IpArray);
        back.QList.ShouldBe(doc.QList);
        back.NullableSeg!.Value.AsSpan().ToArray().ShouldBe(doc.NullableSeg!.Value.AsSpan().ToArray());

        if (!writeIndented)
        {
            string pipeXml = await SerializeSmallPipeAsync(doc, dcCtx, expectFastPipe: true);
            pipeXml.ShouldBe(expected);
        }
    }

    // -------------------------------------------------------------------------
    // 4. Roslyn Generator Tests: Direct Emission, Zero Warnings, Lookalikes,
    //    and Down-Level CoreXml Graceful Capability Fallback
    // -------------------------------------------------------------------------

    [Test]
    public void RoslynGenerator_EmitsDirectFastPath_ZeroWarnings_CSharpLatestAndCs10()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Globalization;
            using System.Net;
            using System.Numerics;
            using System.Text;
            using System.Xml;
            using CoreXml;
            using CoreXml.Serialization;

            public sealed class FullModernModel
            {
                [XmlAttribute("bi")] public BigInteger ABig { get; set; }
                [XmlAttribute("rn")] public Rune ARune { get; set; }
                [XmlAttribute("ip")] public IPAddress? AIp { get; set; }
                [XmlAttribute("net")] public IPNetwork ANet { get; set; }
                [XmlAttribute("ep")] public IPEndPoint? AEp { get; set; }
                [XmlAttribute("tz")] public TimeZoneInfo? ATz { get; set; }
                [XmlAttribute("ci")] public CultureInfo? ACi { get; set; }
                [XmlAttribute("cx")] public Complex ACx { get; set; }
                [XmlAttribute("seg")] public ArraySegment<byte> ASeg { get; set; }
                [XmlAttribute("qn")] public XmlQualifiedName? AQName { get; set; }
                [XmlAttribute("en")] public XmlExpandedName? AEName { get; set; }

                public BigInteger EBig { get; set; }
                public Rune ERune { get; set; }
                public IPAddress? EIp { get; set; }
                public IPNetwork ENet { get; set; }
                public IPEndPoint? EEp { get; set; }
                public TimeZoneInfo? ETz { get; set; }
                public CultureInfo? ECi { get; set; }
                public Complex ECx { get; set; }
                public ArraySegment<byte> ESeg { get; set; }
                public XmlQualifiedName? EQName { get; set; }
                public XmlExpandedName? EEName { get; set; }
                public BigInteger? NBig { get; set; }
                public ArraySegment<byte>? NSeg { get; set; }
                public List<BigInteger>? Bigs { get; set; }
                public List<XmlQualifiedName?>? Qs { get; set; }
            }

            public sealed class QNameTextOnlyModel
            {
                [XmlText] public XmlQualifiedName? Val { get; set; }
            }

            [XmlSerializable(typeof(FullModernModel))]
            [XmlSerializable(typeof(QNameTextOnlyModel))]
            [XmlSerializable(typeof(BigInteger))]
            [XmlSerializable(typeof(IPAddress))]
            [XmlSerializable(typeof(ArraySegment<byte>))]
            [XmlSerializable(typeof(XmlQualifiedName))]
            [XmlSerializable(typeof(XmlExpandedName))]
            public partial class FullModernCtx : XmlSerializerContext { }
            """;

        (_, string generated) = RunGeneratorStrictZeroWarnings(source, LanguageVersion.Latest);

        generated.ShouldContain("TryReadBigInteger",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadRune",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadIPAddress",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadIPNetwork",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadIPEndPoint",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadTimeZoneInfo",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadCultureInfo",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadComplex",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadArraySegmentByte",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadQualifiedName",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryReadExpandedName",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryParseQualifiedNameInScope",Shouldly.Case.Sensitive);
        generated.ShouldContain("TryParseExpandedNameInScope",Shouldly.Case.Sensitive);
        generated.ShouldContain("WriteQualifiedNameElement",Shouldly.Case.Sensitive);
        generated.ShouldContain("WriteExpandedNameElement",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.ParseBigInteger",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.ParseArraySegmentByte",Shouldly.Case.Sensitive);
        generated.ShouldContain("__FormatCore_Rune",Shouldly.Case.Sensitive);
        generated.ShouldContain("__FormatCore_Complex",Shouldly.Case.Sensitive);

        generated.ShouldNotContain("CoreXmlFastHelper.WriteFormattedElement",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.WriteFormattedAttribute",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.WriteTextFormatted",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("CoreXmlFastHelper.ParseScalar",Shouldly.Case.Sensitive);

        // Also verify C# 10 consumer compiles with zero warnings/errors!
        RunGeneratorStrictZeroWarnings(source, LanguageVersion.CSharp10);
    }

    [Test]
    public void RoslynGenerator_QNameOnlyStrictTextContext_DoesNotEmitDeadStrictTextStringHelper()
    {
        const string source = """
            #nullable enable
            using System.Xml;
            using CoreXml;
            using CoreXml.Serialization;

            [XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
            public sealed class StrictQNameTextOnly
            {
                [XmlText] public XmlQualifiedName? Val { get; set; }
            }

            [XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
            public sealed class StrictExpandedNameTextOnly
            {
                [XmlText] public XmlExpandedName? Val { get; set; }
            }

            [XmlSerializable(typeof(StrictQNameTextOnly))]
            [XmlSerializable(typeof(StrictExpandedNameTextOnly))]
            public partial class StrictQNameTextOnlyCtx : XmlSerializerContext { }
            """;

        (_, string generated) = RunGeneratorStrictZeroWarnings(source, LanguageVersion.Latest);

        generated.ShouldContain("__ReadCoreQualifiedNameText",Shouldly.Case.Sensitive);
        generated.ShouldContain("__ReadCoreExpandedNameText",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("__ReadStrictTextElementStringCore",Shouldly.Case.Sensitive);
    }

    [Test]
    public void NonScalarLookalikes_ArraySegmentInt_And_GenericComplex_AreNotMisclassifiedAsScalars()
    {
        const string source = """
            #nullable enable
            using System;
            using CoreXml.Serialization;

            namespace System.Numerics
            {
                public readonly struct GenericComplexProbe<T>
                {
                    public T Real { get; init; }
                }
            }

            public sealed class BadAttrArraySegmentInt
            {
                [XmlAttribute("seg")] public ArraySegment<int> Seg { get; set; }
            }

            [XmlSerializable(typeof(BadAttrArraySegmentInt))]
            public partial class BadAttrCtx : XmlSerializerContext { }
            """;

        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(
            "LookalikeProbe_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parseOptions, path: "input.cs", encoding: Encoding.UTF8)],
            s_references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var genDiags);

        // ArraySegment<int> is NOT a scalar, so [XmlAttribute] on it MUST produce a generator diagnostic error!
        genDiags.Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeTrue();

        // User-defined CoreXml.XmlExpandedName lookalike (non-generic & generic) MUST NOT match CoreXml's real XmlExpandedName!
        const string expandedLookalikeSource = """
            #nullable enable
            using System.Collections.Generic;
            using CoreXml.Serialization;

            namespace CoreXml
            {
                public sealed class XmlExpandedName { public string? Name { get; set; } }
                public sealed class XmlExpandedName<T> { public T? Value { get; set; } }
            }

            public sealed class BadDictLookalikeExpanded
            {
                public Dictionary<global::CoreXml.XmlExpandedName, string>? BadNonGeneric { get; set; }
            }

            public sealed class BadDictGenericExpanded
            {
                public Dictionary<global::CoreXml.XmlExpandedName<int>, string>? BadGeneric { get; set; }
            }

            [XmlSerializable(typeof(BadDictLookalikeExpanded))]
            [XmlSerializable(typeof(BadDictGenericExpanded))]
            public partial class BadExpandedLookalikeCtx : XmlSerializerContext { }
            """;
        var compExp = CSharpCompilation.Create(
            "ExpandedLookalikeProbe_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(expandedLookalikeSource, parseOptions, path: "expanded_lookalike.cs", encoding: Encoding.UTF8)],
            s_references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver drvExp = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        drvExp.RunGeneratorsAndUpdateCompilation(compExp, out _, out var diagsExp);
        diagsExp.Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeTrue();

#if NET11_0_OR_GREATER
        const string genericComplexSource = """
            #nullable enable
            using System.Numerics;
            using CoreXml.Serialization;

            public sealed class BadAttrGenericComplex
            {
                [XmlAttribute("gc")] public Complex<double> Val { get; set; }
            }

            [XmlSerializable(typeof(BadAttrGenericComplex))]
            public partial class BadGenericComplexCtx : XmlSerializerContext { }
            """;
        var comp11 = CSharpCompilation.Create(
            "GenericComplexProbe_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(genericComplexSource, parseOptions, path: "input.cs", encoding: Encoding.UTF8)],
            s_references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver drv11 = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        drv11.RunGeneratorsAndUpdateCompilation(comp11, out _, out var diags11);
        diags11.ShouldContain(d => d.Severity == DiagnosticSeverity.Error);
#endif
    }

    [Test]
    public void DownlevelCoreXml_WithoutModernScalarOrQNameFastHelpers_DegradesGracefullyToMetadata()
    {
        // Minimal CoreXml stub assembly lacking #1380 FastUtf8Buffer/FastScalar/FastXmlReader modern & QName helpers.
        const string downlevelCoreSource = """
            #nullable enable
            using System;

            namespace CoreXml
            {
                public static class XmlSerializer
                {
                    private static void TouchRefs(
                        System.Numerics.BigInteger _,
                        System.Numerics.Complex __,
                        System.Net.IPAddress ___,
                        System.Net.IPNetwork ____,
                        System.Net.IPEndPoint _____,
                        System.Xml.XmlQualifiedName ______) { }
                }
                public enum Xml10Edition { Fifth = 0, Fourth = 1 }
                public sealed record XmlExpandedName(string? Name, string? Namespace = null)
                {
                    public string Name { get; } = Name ?? string.Empty;
                    public string Namespace { get; } = Namespace ?? string.Empty;
                    public bool IsEmpty => Name.Length == 0 && Namespace.Length == 0;
                }
                public sealed class XmlSerializerOptions
                {
                    public Xml10Edition XmlEdition { get; set; }
                    public bool WriteIndented { get; set; }
                    public bool IgnoreNullValues { get; set; }
                    public CoreXml.Serialization.XmlIgnoreCondition DefaultIgnoreCondition { get; set; }
                    public bool RespectRequiredConstructorParameters { get; set; }
                    public bool RespectNullableAnnotations { get; set; }
                    public bool PropertyNameCaseInsensitive { get; set; }
                    public bool ApplyDefaultValuesOnRead { get; set; }
                    public int MaxDepth { get; set; } = 64;
                    public int MaxCharactersInDocument { get; set; } = 10_000_000;
                    public object? DictionaryKeyPolicy { get; set; }
                    public int UnmappedMemberHandling { get; set; }
                    public System.Collections.Generic.List<object> Converters { get; } = new();
                }
                public sealed class XmlProcessingException : Exception
                {
                    public XmlProcessingException(string message) : base(message) { }
                }
            }
            namespace CoreXml.Serialization
            {
                public enum XmlSourceGenerationMode { Default = 0, Metadata = 1 }
                public enum XmlIgnoreCondition { Never = 0, Always = 1, WhenWritingDefault = 2, WhenWritingNull = 3 }
                [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
                public sealed class XmlSerializableAttribute : Attribute { public XmlSerializableAttribute(Type type) { } }
                [AttributeUsage(AttributeTargets.Class)]
                public sealed class XmlSourceGenerationOptionsAttribute : Attribute { }
                [AttributeUsage(AttributeTargets.Property)]
                public sealed class XmlAttributeAttribute : Attribute { public XmlAttributeAttribute(string? name = null) { } }
                [AttributeUsage(AttributeTargets.Property)]
                public sealed class XmlTextAttribute : Attribute { }
                public abstract class XmlSerializerContext
                {
                    protected XmlSerializerContext() { }
                    protected XmlSerializerContext(XmlSerializerOptions? options) { }
                    public XmlSerializerOptions Options { get; } = new();
                    protected virtual XmlSerializerOptions? CreateGeneratedOptions() => null;
                    public virtual bool TrySerialize(Type type, object? value, out byte[]? bytes) { bytes = null; return false; }
                    public virtual bool TryDeserialize(Type type, ReadOnlySpan<byte> xml, out object? value) { value = null; return false; }
                    public abstract Metadata.XmlTypeInfo? GetTypeInfo(Type type);
                }
            }
            namespace CoreXml.Serialization.Metadata
            {
                public enum XmlMemberKind { Element = 0, Attribute = 1, Text = 2 }
                public abstract class XmlTypeInfo { }
                public sealed class XmlTypeInfo<T> : XmlTypeInfo
                {
                    public XmlTypeInfo(string rootName, Func<object>? create, XmlPropertyInfo[] properties, string ns) { }
                }
                public sealed class XmlPropertyInfo
                {
                    public XmlPropertyInfo(string name, Type propertyType, Func<object, object?> get, Action<object, object?>? set, XmlMemberKind kind = XmlMemberKind.Element, string namespaceUri = "", bool isRequired = false, int order = 0, Func<object, object?, bool>? shouldSerialize = null, bool isGetNullable = true, bool isSetNullable = true) { }
                }
            }
            namespace CoreXml.Internal
            {
                public ref struct FastUtf8Buffer
                {
                    public FastUtf8Buffer(Span<byte> initial) { }
                    public int Length { get; set; }
                    public void Write(ReadOnlySpan<byte> utf8) { }
                    public void WriteByte(byte b) { }
                    public void WriteFormat(int v) { }
                    public byte[] ToArray() => Array.Empty<byte>();
                    public void Dispose() { }
                }
                public struct StackBuffer512<T> { public Span<T> AsSpan() => default; }
                public static class FastXmlEscape
                {
                    public static void WriteText(ref FastUtf8Buffer sb, string s) { }
                    public static void WriteAttribute(ref FastUtf8Buffer sb, string s) { }
                }
                public static class FastWriteValidation { public static void Validate(string s) { } }
                public ref struct FastXmlReader
                {
                    public FastXmlReader(ReadOnlySpan<byte> utf8) { }
                    public bool StructuralError => false;
                    public bool HasAttributes => false;
                    public bool HasNamespacePrefix => false;
                    public bool IsSelfClosing => false;
                    public string? NamespaceUri => null;
                    public ReadOnlySpan<byte> SkipRootOpenTag() => default;
                    public bool IsNilElement() => false;
                    public bool AtDocumentEnd() => true;
                    public bool NextTag(out ReadOnlySpan<byte> tag) { tag = default; return false; }
                    public string ReadText() => string.Empty;
                }
                public static class FastScalar { public static int ParseInt32(string s) => 0; }
                public static class XmlThrowHelper { public static void ThrowPolymorphismNotSupported() { } }
            }
            """;

        var bclOnlyRefs = CoreXml.TestSupport.RoslynTestReferences.WithoutCore;

        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var coreComp = CSharpCompilation.Create(
            "CoreXml",
            [CSharpSyntaxTree.ParseText(downlevelCoreSource, parseOptions)],
            bclOnlyRefs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var corePe = new MemoryStream();
        var coreEmit = coreComp.Emit(corePe);
        coreEmit.Success.ShouldBeTrue(string.Join("\n", coreEmit.Diagnostics));
        MetadataReference downlevelCoreRef = MetadataReference.CreateFromImage(corePe.ToArray());

        const string consumerSource = """
            #nullable enable
            using System;
            using System.Globalization;
            using System.Net;
            using System.Numerics;
            using System.Text;
            using System.Xml;
            using CoreXml;
            using CoreXml.Serialization;

            public sealed class DownlevelModernDoc
            {
                public BigInteger Big { get; set; }
                public Rune R { get; set; }
                public IPAddress? Ip { get; set; }
                public IPNetwork Net { get; set; }
                public IPEndPoint? Ep { get; set; }
                public TimeZoneInfo? Tz { get; set; }
                public CultureInfo? Ci { get; set; }
                public Complex Cx { get; set; }
                public ArraySegment<byte> Seg { get; set; }
                public XmlQualifiedName? Qn { get; set; }
                public XmlExpandedName? En { get; set; }
            }

            [XmlSerializable(typeof(DownlevelModernDoc))]
            [XmlSerializable(typeof(BigInteger))]
            [XmlSerializable(typeof(XmlQualifiedName))]
            public partial class DownlevelModernCtx : XmlSerializerContext { }
            """;

        (_, string generated) = RunGeneratorStrictZeroWarnings(
            consumerSource,
            LanguageVersion.Latest,
            references: bclOnlyRefs.Append(downlevelCoreRef).ToArray());

        // Metadata MUST be emitted cleanly, while fast-path helpers MUST NOT be emitted on down-level CoreXml!
        generated.ShouldContain("GetTypeInfo",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("TryReadBigInteger",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("WriteQualifiedNameElement",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("TrySerialize(",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("TryDeserialize(",Shouldly.Case.Sensitive);
    }
}
