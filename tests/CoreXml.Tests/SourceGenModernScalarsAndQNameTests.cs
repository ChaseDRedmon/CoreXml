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
using Xunit;
using S = CoreXml.XmlSerializer;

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
    private static readonly MetadataReference[] s_references = BuildReferences();

    private static MetadataReference[] BuildReferences()
    {
        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        return ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, corePath, StringComparison.Ordinal))
            .Select(p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(corePath))
            .ToArray();
    }

    private static (Compilation Output, string Generated) RunGeneratorStrictZeroWarnings(
        string source,
        LanguageVersion language = LanguageVersion.Latest,
        MetadataReference[]? references = null)
    {
        var parseOptions = new CSharpParseOptions(language);
        var compilation = CSharpCompilation.Create(
            "ModernScalarProbe_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parseOptions, path: "input.cs", encoding: Encoding.UTF8)],
            references ?? s_references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out var genDiags);
        Assert.Empty(genDiags.Where(d => d.Severity >= DiagnosticSeverity.Warning));

        var result = Assert.Single(driver.GetRunResult().Results);
        Assert.Null(result.Exception);
        string generated = string.Concat(result.GeneratedSources.Select(s => s.SourceText.ToString()));

        var warningsOrErrors = output.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning).ToArray();
        Assert.True(warningsOrErrors.Length == 0, string.Join("\n", warningsOrErrors.Select(d => d.ToString())));

        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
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
        Assert.Equal(0, actual.ElemSegEmpty.Count);
        if (ignoreCondition == XmlIgnoreCondition.WhenWritingDefault)
            Assert.Null(actual.ElemSegDefault.Array);
        else
            Assert.Equal(0, actual.ElemSegDefault.Count);

        Assert.Equal(expected.NullableBigIntPresent, actual.NullableBigIntPresent);
        Assert.Null(actual.NullableBigIntNil);
        Assert.Equal(expected.NullableRunePresent, actual.NullableRunePresent);
        Assert.Null(actual.NullableRuneNil);
        Assert.Equal(expected.NullableNetPresent, actual.NullableNetPresent);
        Assert.Null(actual.NullableNetNil);
        Assert.True(actual.NullableComplexPresent.HasValue);
        Assert.True(double.IsNegativeInfinity(actual.NullableComplexPresent!.Value.Real));
        Assert.True(double.IsNegative(actual.NullableComplexPresent.Value.Imaginary));
        Assert.Null(actual.NullableComplexNil);
        Assert.True(actual.NullableSegPresent.HasValue);
        Assert.Equal(expected.NullableSegPresent!.Value.AsSpan().ToArray(), actual.NullableSegPresent!.Value.AsSpan().ToArray());
        Assert.Null(actual.NullableSegNil);

        Assert.Equal(expected.BigIntArray, actual.BigIntArray);
        Assert.Equal(expected.RuneList, actual.RuneList);
        Assert.NotNull(actual.IpSet);
        Assert.True(expected.IpSet!.SetEquals(actual.IpSet!));
        Assert.Equal<IPEndPoint>(expected.EpImmutable!.Value, actual.EpImmutable!.Value);
        Assert.Equal(expected.NetList, actual.NetList);
        Assert.Equal(2, actual.TzList!.Count);
        Assert.Equal(TimeZoneInfo.Utc.Id, actual.TzList[0]!.Id);
        Assert.Null(actual.TzList[1]);
        Assert.Equal(3, actual.CiArray!.Length);
        Assert.Equal(CultureInfo.InvariantCulture, actual.CiArray[0]);
        Assert.Null(actual.CiArray[1]);
        Assert.Equal("ja-JP", actual.CiArray[2]!.Name);
        Assert.Equal(2, actual.ComplexList!.Count);
        Assert.Equal(new Complex(0, 1), actual.ComplexList[0]);
        Assert.True(double.IsNaN(actual.ComplexList[1].Real) && double.IsPositiveInfinity(actual.ComplexList[1].Imaginary));
        Assert.Equal(2, actual.SegArray!.Length);
        Assert.Equal(new byte[] { 9, 8 }, actual.SegArray[0].AsSpan().ToArray());
        Assert.Equal(0, actual.SegArray[1].Count);
        Assert.Equal(expected.NullableBigIntList, actual.NullableBigIntList);
        Assert.Equal(expected.UnwrappedIps, actual.UnwrappedIps);
        Assert.Equal(expected.UnwrappedBigInts, actual.UnwrappedBigInts);
    }

    private static async Task<string> SerializeSmallPipeAsync<T>(T value, XmlSerializerContext ctx, bool expectFastPipe)
    {
        var pipe = new Pipe(new PipeOptions(minimumSegmentSize: 256, pauseWriterThreshold: 1024, resumeWriterThreshold: 512));
        bool fastEngaged = ctx.TrySerializeAsync(typeof(T), value, pipe.Writer, CancellationToken.None, out Task? pipeTask);
        Assert.Equal(expectFastPipe, fastEngaged);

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

    // -------------------------------------------------------------------------
    // 1. All 9 Modern BCL Scalars: Full SourceGen Fast-Path & Parity Matrix
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(XmlIgnoreCondition.Never, false)]
    [InlineData(XmlIgnoreCondition.Never, true)]
    [InlineData(XmlIgnoreCondition.WhenWritingNull, false)]
    [InlineData(XmlIgnoreCondition.WhenWritingDefault, false)]
    [InlineData(XmlIgnoreCondition.WhenWritingDefault, true)]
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
        Assert.False(metaCtx.TrySerialize(typeof(SgModernEnvelope), sample, out _));
        Assert.Equal(expectedXml, S.Serialize(sample, metaCtx));
        SgModernEnvelope? metaRt = S.Deserialize<SgModernEnvelope>(expectedXml, metaCtx);
        Assert.NotNull(metaRt);
        AssertModernEnvelopeEqual(sample, metaRt!, ignoreCondition);

        // Default mode: direct TrySerialize (byte[], IBufferWriter, Stream, string) ALWAYS engages!
        Assert.True(defaultCtx.TrySerialize(typeof(SgModernEnvelope), sample, out byte[]? utf8));
        Assert.NotNull(utf8);
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(utf8!));

        var abw = new ArrayBufferWriter<byte>();
        Assert.True(defaultCtx.TrySerialize(typeof(SgModernEnvelope), sample, abw));
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(abw.WrittenSpan));

        using var syncMs = new MemoryStream();
        Assert.True(defaultCtx.TrySerialize(typeof(SgModernEnvelope), sample, syncMs));
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(syncMs.ToArray()));

        Assert.True(defaultCtx.TrySerializeToString(typeof(SgModernEnvelope), sample, out string? xmlStr));
        Assert.Equal(expectedXml, xmlStr);

        // Direct TryDeserialize (UTF-8 span) ALWAYS engages!
        Assert.True(defaultCtx.TryDeserialize(typeof(SgModernEnvelope), utf8!, out object? backObj));
        AssertModernEnvelopeEqual(sample, Assert.IsType<SgModernEnvelope>(backObj), ignoreCondition);

        // CoreXmlWriter (when !WriteIndented) & CoreXmlReader ALWAYS engage!
        if (!writeIndented)
        {
            using var cwMs = new MemoryStream();
            using (CoreXmlWriter cw = defaultCtx.Options.CreateCandidateWriter(cwMs))
            {
                Assert.True(defaultCtx.TrySerialize(typeof(SgModernEnvelope), sample, cw));
                cw.Flush();
            }
            Assert.Equal(expectedXml, Encoding.UTF8.GetString(cwMs.ToArray()));
        }

        using (CoreXmlReader cr = defaultCtx.Options.CreateReader(new StringReader(expectedXml)))
        {
            cr.MoveToContent();
            Assert.True(defaultCtx.TryDeserialize(typeof(SgModernEnvelope), cr, out object? crObj));
            AssertModernEnvelopeEqual(sample, Assert.IsType<SgModernEnvelope>(crObj), ignoreCondition);
        }

        // Async Stream + small-buffer PipeWriter
        using (var asyncMs = new MemoryStream())
        {
            await S.SerializeAsync(asyncMs, sample, defaultCtx);
            Assert.Equal(expectedXml, Encoding.UTF8.GetString(asyncMs.ToArray()));
            asyncMs.Position = 0;
            SgModernEnvelope? asyncBack = await S.DeserializeAsync<SgModernEnvelope>(asyncMs, defaultCtx);
            Assert.NotNull(asyncBack);
            AssertModernEnvelopeEqual(sample, asyncBack!, ignoreCondition);
        }

        string pipeXml = await SerializeSmallPipeAsync(sample, defaultCtx, expectFastPipe: true);
        Assert.Equal(expectedXml, pipeXml);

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

    [Fact]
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
        Assert.Equal("<SgSecurityBoundsDoc><Ci /></SgSecurityBoundsDoc>", expected);

        Assert.True(ctx.TrySerialize(typeof(SgSecurityBoundsDoc), doc, out byte[]? utf8));
        Assert.Equal(expected, Encoding.UTF8.GetString(utf8!));

        using var cwMs = new MemoryStream();
        using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwMs))
        {
            Assert.True(ctx.TrySerialize(typeof(SgSecurityBoundsDoc), doc, cw));
            cw.Flush();
        }
        Assert.Equal(expected, Encoding.UTF8.GetString(cwMs.ToArray()));

        Assert.True(ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), utf8!, out object? backObj));
        var back = Assert.IsType<SgSecurityBoundsDoc>(backObj);
        Assert.Equal(CultureInfo.InvariantCulture, back.Ci);
        Assert.Null(back.Seg.Array);

        // Non-null empty ArraySegment<byte>([]) MUST be emitted as <Seg /> even under WhenWritingDefault!
        doc.Seg = new ArraySegment<byte>([]);
        string expectedEmptySeg = S.Serialize(doc, reflectionOpts);
        Assert.Equal("<SgSecurityBoundsDoc><Ci /><Seg /></SgSecurityBoundsDoc>", expectedEmptySeg);
        Assert.True(ctx.TrySerialize(typeof(SgSecurityBoundsDoc), doc, out byte[]? utf8EmptySeg));
        Assert.Equal(expectedEmptySeg, Encoding.UTF8.GetString(utf8EmptySeg!));

        // Under DefaultIgnoreCondition.Never, default(Rune) MUST throw XmlProcessingException on both FastWrite and CoreWriter!
        var strictCtx = SgModernScalarsDefaultContext.Default;
        Assert.Throws<XmlProcessingException>(() => strictCtx.TrySerialize(typeof(SgSecurityBoundsDoc), doc, out _));
        using var errMs = new MemoryStream();
        using CoreXmlWriter errW = strictCtx.Options.CreateCandidateWriter(errMs);
        Assert.Throws<XmlProcessingException>(() => strictCtx.TrySerialize(typeof(SgSecurityBoundsDoc), doc, errW));
    }

    [Fact]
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

        Assert.True(ctx.TrySerialize(typeof(SgModernRecord), sample, out byte[]? utf8));
        Assert.Equal(S.Serialize(sample), Encoding.UTF8.GetString(utf8!));
        Assert.Equal(S.Serialize(sample, metaCtx), Encoding.UTF8.GetString(utf8!));

        // Deserialize with mixed casing via fast path
        string mixedCase = Encoding.UTF8.GetString(utf8!)
            .Replace("<Amount>", "<aMoUnT>", StringComparison.Ordinal)
            .Replace("</Amount>", "</aMoUnT>", StringComparison.Ordinal)
            .Replace("<Culture>", "<CULTURE>", StringComparison.Ordinal)
            .Replace("</Culture>", "</CULTURE>", StringComparison.Ordinal);
        byte[] mixedUtf8 = Encoding.UTF8.GetBytes(mixedCase);

        Assert.True(ctx.TryDeserialize(typeof(SgModernRecord), mixedUtf8, out object? backObj));
        var back = Assert.IsType<SgModernRecord>(backObj);
        Assert.Equal(sample.Amount, back.Amount);
        Assert.Equal(sample.Symbol, back.Symbol);
        Assert.Equal(sample.Address, back.Address);
        Assert.Equal(sample.Network, back.Network);
        Assert.Equal(sample.Endpoint, back.Endpoint);
        Assert.Equal(sample.Zone.Id, back.Zone.Id);
        Assert.Equal(sample.Culture.Name, back.Culture.Name);
        Assert.Equal(sample.Factor, back.Factor);
        Assert.Equal(sample.Slice.AsSpan().ToArray(), back.Slice.AsSpan().ToArray());

        // RespectNullableAnnotations & ApplyDefaultValuesOnRead
        var rnCtx = new SgModernScalarsDefaultContext(new XmlSerializerOptions
        {
            RespectNullableAnnotations = true,
            ApplyDefaultValuesOnRead = true,
        });
        var badDoc = new SgModernRespectNullableDoc { Ip = null! };
        Assert.Throws<XmlProcessingException>(() => rnCtx.TrySerialize(typeof(SgModernRespectNullableDoc), badDoc, out _));

        byte[] nilIpXml = "<SgModernRespectNullableDoc><Ip xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></SgModernRespectNullableDoc>"u8.ToArray();
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgModernRespectNullableDoc>(nilIpXml, rnCtx));

        byte[] defaultLabelXml = "<SgModernRespectNullableDoc><Ip>127.0.0.1</Ip></SgModernRespectNullableDoc>"u8.ToArray();
        Assert.True(rnCtx.TryDeserialize(typeof(SgModernRespectNullableDoc), defaultLabelXml, out object? defObj));
        Assert.Equal("fallback", Assert.IsType<SgModernRespectNullableDoc>(defObj).Label);
    }

    [Fact]
    public void ModernBclScalars_TextModels_EngageFastPath_AndEnforceEmptyNullableTextParity()
    {
        var ctx = SgModernScalarsDefaultContext.Default;

        void CheckRoundTrip<T>(T model, Action<T> verify, bool expectFastSpanRead = true)
        {
            string expected = S.Serialize(model);
            Assert.True(ctx.TrySerialize(typeof(T), model, out byte[]? utf8));
            Assert.Equal(expected, Encoding.UTF8.GetString(utf8!));

            using var rtCwMs = new MemoryStream();
            using (CoreXmlWriter rtCw = ctx.Options.CreateCandidateWriter(rtCwMs))
            {
                Assert.True(ctx.TrySerialize(typeof(T), model, rtCw));
                rtCw.Flush();
            }
            Assert.Equal(expected, Encoding.UTF8.GetString(rtCwMs.ToArray()));

            if (expectFastSpanRead)
            {
                Assert.True(ctx.TryDeserialize(typeof(T), utf8!, out object? fastBack));
                verify(Assert.IsType<T>(fastBack));
            }
            else
            {
                T? generalBack = S.Deserialize<T>(utf8!, ctx);
                verify(Assert.IsType<T>(generalBack));
            }

            using CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(expected));
            cr.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(T), cr, out object? coreBack));
            verify(Assert.IsType<T>(coreBack));
        }

        CheckRoundTrip(new SgTextBigInt { Value = BigInteger.Parse("-420000000000000000000", CultureInfo.InvariantCulture) },
            x => Assert.Equal(BigInteger.Parse("-420000000000000000000", CultureInfo.InvariantCulture), x.Value));
        CheckRoundTrip(new SgTextRune { Value = new Rune(0x1F680) }, x => Assert.Equal(new Rune(0x1F680), x.Value));
        CheckRoundTrip(new SgTextIp { Value = IPAddress.Parse("2001:db8::5") }, x => Assert.Equal(IPAddress.Parse("2001:db8::5"), x.Value));
        CheckRoundTrip(new SgTextNet { Value = new IPNetwork(IPAddress.Parse("10.0.0.0"), 8) },
            x => Assert.Equal(new IPNetwork(IPAddress.Parse("10.0.0.0"), 8), x.Value));
        CheckRoundTrip(new SgTextEp { Value = new IPEndPoint(IPAddress.Loopback, 443) },
            x => Assert.Equal(new IPEndPoint(IPAddress.Loopback, 443), x.Value));
        CheckRoundTrip(new SgTextTz { Value = TimeZoneInfo.Utc }, x => Assert.Equal(TimeZoneInfo.Utc.Id, x.Value!.Id));
        CheckRoundTrip(new SgTextCulture { Value = CultureInfo.InvariantCulture }, x => Assert.Equal(CultureInfo.InvariantCulture, x.Value));
        CheckRoundTrip(new SgTextCulture { Value = CultureInfo.GetCultureInfo("en-US") }, x => Assert.Equal("en-US", x.Value!.Name));
        CheckRoundTrip(new SgTextComplex { Value = new Complex(-1.5, 2.5) }, x => Assert.Equal(new Complex(-1.5, 2.5), x.Value));
        CheckRoundTrip(new SgTextSegment { Value = new ArraySegment<byte>([0, 4, 5, 6, 9], 1, 3) },
            x => Assert.Equal(new byte[] { 4, 5, 6 }, x.Value.AsSpan().ToArray()));
        CheckRoundTrip(new SgTextSegment { Value = new ArraySegment<byte>([]) },
            x => { Assert.NotNull(x.Value.Array); Assert.Equal(0, x.Value.Count); });
        CheckRoundTrip(new SgTextNullableSegment { Value = new ArraySegment<byte>([7, 8]) },
            x => Assert.Equal(new byte[] { 7, 8 }, x.Value!.Value.AsSpan().ToArray()));
        CheckRoundTrip(new SgTextNullableSegment { Value = null }, x => Assert.Null(x.Value), expectFastSpanRead: false);
        CheckRoundTrip(new SgTextNullableBigInt { Value = new BigInteger(99) }, x => Assert.Equal(new BigInteger(99), x.Value));
        CheckRoundTrip(new SgTextNullableBigInt { Value = null }, x => Assert.Null(x.Value), expectFastSpanRead: false);

        // Empty nullable [XmlText] ArraySegment<byte>? MUST throw identically across Reflection, FastWrite, and CoreWriter!
        var emptyNullableSeg = new SgTextNullableSegment { Value = new ArraySegment<byte>([]) };
        Assert.Throws<XmlProcessingException>(() => S.Serialize(emptyNullableSeg));
        Assert.Throws<XmlProcessingException>(() => ctx.TrySerialize(typeof(SgTextNullableSegment), emptyNullableSeg, out _));
        using var cwMs = new MemoryStream();
        using CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwMs);
        Assert.Throws<XmlProcessingException>(() => ctx.TrySerialize(typeof(SgTextNullableSegment), emptyNullableSeg, cw));
    }

    [Fact]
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
        Assert.Equal(expected, pipeXml);

        // Also verify with WriteIndented = true
        var indentCtx = new SgModernScalarsDefaultContext(new XmlSerializerOptions { WriteIndented = true, DefaultBufferSize = 512 });
        string expectedIndent = S.Serialize(doc, new XmlSerializerOptions { WriteIndented = true });
        string pipeIndentXml = await SerializeSmallPipeAsync(doc, indentCtx, expectFastPipe: true);
        Assert.Equal(expectedIndent, pipeIndentXml);

        // DeserializeAsync via PipeReader round-trip
        var readPipe = new Pipe();
        await readPipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(pipeXml));
        await readPipe.Writer.CompleteAsync();
        SgStreamingModernDoc? rt = await S.DeserializeAsync<SgStreamingModernDoc>(readPipe.Reader, ctx);
        await readPipe.Reader.CompleteAsync();
        Assert.NotNull(rt);
        Assert.Equal(doc.Title, rt!.Title);
        Assert.Equal(doc.HugeNumber, rt.HugeNumber);
        Assert.Equal(doc.LargeSlice.AsSpan().ToArray(), rt.LargeSlice.AsSpan().ToArray());
        Assert.Equal(doc.OptionalHuge, rt.OptionalHuge);
        Assert.Equal(doc.OptionalSlice!.Value.AsSpan().ToArray(), rt.OptionalSlice!.Value.AsSpan().ToArray());
        Assert.Single(rt.QNameItems!);
        Assert.Equal(doc.QNameItems![0].ChildAttr, rt.QNameItems![0].ChildAttr);
        Assert.Equal(doc.QNameItems[0].ChildElem, rt.QNameItems[0].ChildElem);
        Assert.Equal(doc.QNameItems[0].ChildExp, rt.QNameItems[0].ChildExp);
    }

    [Fact]
    public void ModernBclScalars_And_QName_RootScalarsAndRootCollections_EngageFastPath()
    {
        var ctx = SgModernScalarsDefaultContext.Default;
        var metaCtx = SgModernScalarsMetadataContext.Default;

        void CheckRoot<T>(T value, Action<T> verify, bool checkMeta = true)
        {
            string expected = S.Serialize(value);
            if (checkMeta)
                Assert.Equal(expected, S.Serialize(value, metaCtx));

            Assert.True(ctx.TrySerialize(typeof(T), value, out byte[]? utf8));
            Assert.Equal(expected, Encoding.UTF8.GetString(utf8!));

            using var cwMs = new MemoryStream();
            using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwMs))
            {
                Assert.True(ctx.TrySerialize(typeof(T), value, cw));
                cw.Flush();
            }
            Assert.Equal(expected, Encoding.UTF8.GetString(cwMs.ToArray()));

            Assert.True(ctx.TryDeserialize(typeof(T), utf8!, out object? fastObj));
            verify(fastObj is null ? default! : (T)fastObj);

            using CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(expected));
            cr.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(T), cr, out object? coreObj));
            verify(coreObj is null ? default! : (T)coreObj);
        }

        CheckRoot(BigInteger.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture),
            v => Assert.Equal(BigInteger.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture), v));
        CheckRoot<BigInteger?>(new BigInteger(-77), v => Assert.Equal(new BigInteger(-77), v), checkMeta: false);
        CheckRoot<BigInteger?>(null, v => Assert.Null(v), checkMeta: false);
        CheckRoot(new Rune(0x1F600), v => Assert.Equal(new Rune(0x1F600), v));
        CheckRoot<Rune?>(new Rune('Z'), v => Assert.Equal(new Rune('Z'), v), checkMeta: false);
        // IPAddress.Loopback / Any / IPv6Loopback are nested IPAddress+ReadOnlyIPAddress instances!
        CheckRoot(IPAddress.Loopback, v => Assert.Equal(IPAddress.Loopback, v));
        CheckRoot(IPAddress.Any, v => Assert.Equal(IPAddress.Any, v));
        CheckRoot(IPAddress.IPv6Loopback, v => Assert.Equal(IPAddress.IPv6Loopback, v));
        CheckRoot(IPAddress.Parse("192.0.2.55"), v => Assert.Equal(IPAddress.Parse("192.0.2.55"), v));
        CheckRoot(new IPNetwork(IPAddress.Parse("10.0.0.0"), 8), v => Assert.Equal(new IPNetwork(IPAddress.Parse("10.0.0.0"), 8), v));
        CheckRoot<IPNetwork?>(null, v => Assert.Null(v), checkMeta: false);
        CheckRoot(new IPEndPoint(IPAddress.IPv6Loopback, 8080), v => Assert.Equal(new IPEndPoint(IPAddress.IPv6Loopback, 8080), v));
        CheckRoot(TimeZoneInfo.Utc, v => Assert.Equal(TimeZoneInfo.Utc.Id, v.Id));
        CheckRoot(CultureInfo.InvariantCulture, v => Assert.Equal(CultureInfo.InvariantCulture, v));
        CheckRoot(CultureInfo.GetCultureInfo("de-DE"), v => Assert.Equal("de-DE", v.Name));
        CheckRoot(new Complex(2.5, -3.5), v => Assert.Equal(new Complex(2.5, -3.5), v));
        CheckRoot<Complex?>(new Complex(double.NaN, double.PositiveInfinity),
            v => Assert.True(v.HasValue && double.IsNaN(v.Value.Real) && double.IsPositiveInfinity(v.Value.Imaginary)), checkMeta: false);
        CheckRoot(new ArraySegment<byte>([0, 7, 8, 9, 0], 1, 3), v => Assert.Equal(new byte[] { 7, 8, 9 }, v.AsSpan().ToArray()));
        CheckRoot(new ArraySegment<byte>([]), v => { Assert.NotNull(v.Array); Assert.Equal(0, v.Count); });
        CheckRoot<ArraySegment<byte>?>(null, v => Assert.Null(v), checkMeta: false);

        CheckRoot(new XmlQualifiedName("RootItem", "urn:root-q"), v => Assert.Equal(new XmlQualifiedName("RootItem", "urn:root-q"), v));
        CheckRoot(XmlQualifiedName.Empty, v => Assert.Equal(XmlQualifiedName.Empty, v));
        CheckRoot(new XmlExpandedName("RootExp", "urn:root-e"), v => Assert.Equal(new XmlExpandedName("RootExp", "urn:root-e"), v));
        CheckRoot(new XmlExpandedName(string.Empty, string.Empty), v => Assert.True(v.IsEmpty));

        // Root collections
        CheckRoot(new List<BigInteger> { BigInteger.Zero, BigInteger.Pow(2, 100) },
            v => Assert.Equal([BigInteger.Zero, BigInteger.Pow(2, 100)], v));
        CheckRoot(new IPAddress?[] { IPAddress.Loopback, null, IPAddress.Parse("2001:db8::1") },
            v => Assert.Equal(new IPAddress?[] { IPAddress.Loopback, null, IPAddress.Parse("2001:db8::1") }, v));
        CheckRoot(new HashSet<Rune> { new Rune('A'), new Rune(0x1F680) },
            v => Assert.True(v.SetEquals([new Rune('A'), new Rune(0x1F680)])));
        CheckRoot(ImmutableArray.Create(new IPEndPoint(IPAddress.Loopback, 80), new IPEndPoint(IPAddress.IPv6Loopback, 443)),
            v => Assert.Equal<IPEndPoint>([new IPEndPoint(IPAddress.Loopback, 80), new IPEndPoint(IPAddress.IPv6Loopback, 443)], v));
        CheckRoot(new List<XmlQualifiedName?> { new("One", "urn:one"), null, XmlQualifiedName.Empty },
            v => Assert.Equal(new List<XmlQualifiedName?> { new("One", "urn:one"), null, XmlQualifiedName.Empty }, v));
        CheckRoot(new XmlExpandedName?[] { new("Two", "urn:two"), null, new(string.Empty, string.Empty) },
            v => Assert.Equal(new XmlExpandedName?[] { new("Two", "urn:two"), null, new(string.Empty, string.Empty) }, v));
    }

    [Fact]
    public void ModernBclScalars_SecurityBounds_Rfc4648PadBits_And_CultureInvariance()
    {
        var ctx = SgModernScalarsDefaultContext.Default;

        // Oversized BigInteger (> 10,000 significant digits) MUST fail on both FastRead and CoreReader
        string hugeDigits = "1" + new string('0', 10005);
        byte[] hugeBigXml = Encoding.UTF8.GetBytes($"<SgSecurityBoundsDoc><Big>{hugeDigits}</Big></SgSecurityBoundsDoc>");
        Assert.False(ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), hugeBigXml, out _));
        Assert.Throws<FormatException>(() => S.Deserialize<SgSecurityBoundsDoc>(hugeBigXml, ctx));
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(Encoding.UTF8.GetString(hugeBigXml))))
        {
            cr.MoveToContent();
            Assert.Throws<FormatException>(() => ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), cr, out _));
        }

        // RFC 4648 §3.5 non-zero pad bits MUST fail on BOTH net10.0 & net11.0 across FastRead AND CoreReader!
        foreach (string badB64 in new[] { "Zh==", "Zm9=", "Zg==\u00A0" })
        {
            byte[] badXml = Encoding.UTF8.GetBytes($"<SgSecurityBoundsDoc><Seg>{badB64}</Seg></SgSecurityBoundsDoc>");
            Assert.False(ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), badXml, out _));
            Assert.Throws<FormatException>(() => S.Deserialize<SgSecurityBoundsDoc>(badXml, ctx));
            using CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(Encoding.UTF8.GetString(badXml)));
            cr.MoveToContent();
            Assert.Throws<FormatException>(() => ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), cr, out _));
        }

        // TimeZoneInfo path traversal privacy-safe error
        const string tzSecret = "../secret-zone-sentinel-xyz";
        byte[] badTzXml = Encoding.UTF8.GetBytes($"<SgSecurityBoundsDoc><Tz>{tzSecret}</Tz></SgSecurityBoundsDoc>");
        Assert.False(ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), badTzXml, out _));
        FormatException tzEx = Assert.Throws<FormatException>(() => S.Deserialize<SgSecurityBoundsDoc>(badTzXml, ctx));
        Assert.DoesNotContain(tzSecret, tzEx.Message, StringComparison.Ordinal);

        // CultureInfo empty vs whitespace-only
        byte[] emptyCiXml = "<SgSecurityBoundsDoc><Ci /></SgSecurityBoundsDoc>"u8.ToArray();
        Assert.True(ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), emptyCiXml, out object? emptyCiObj));
        Assert.Equal(CultureInfo.InvariantCulture, Assert.IsType<SgSecurityBoundsDoc>(emptyCiObj).Ci);

        byte[] wsCiXml = "<SgSecurityBoundsDoc><Ci>   </Ci></SgSecurityBoundsDoc>"u8.ToArray();
        Assert.False(ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), wsCiXml, out _));
        Assert.Throws<FormatException>(() => S.Deserialize<SgSecurityBoundsDoc>(wsCiXml, ctx));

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
            Assert.True(ctx.TrySerialize(typeof(SgSecurityBoundsDoc), doc, out byte[]? frUtf8));
            string frXml = Encoding.UTF8.GetString(frUtf8!);
            Assert.Contains("<Cx>1.5,-2.75</Cx>", frXml, StringComparison.Ordinal);
            Assert.True(ctx.TryDeserialize(typeof(SgSecurityBoundsDoc), frUtf8!, out object? frBack));
            Assert.Equal(doc.Cx, Assert.IsType<SgSecurityBoundsDoc>(frBack).Cx);
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
        }
    }

    // -------------------------------------------------------------------------
    // 2. Prefix-Aware XmlQualifiedName & XmlExpandedName Tests
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
        Assert.Equal(expectedXml, S.Serialize(sample, metaCtx));

        // Direct SourceGen FastWrite engages!
        Assert.True(defaultCtx.TrySerialize(typeof(SgQNameEnvelope), sample, out byte[]? utf8));
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(utf8!));

        // Direct SourceGen FastRead engages!
        Assert.True(defaultCtx.TryDeserialize(typeof(SgQNameEnvelope), utf8!, out object? backObj));
        AssertQNameEnvelopeEqual(sample, Assert.IsType<SgQNameEnvelope>(backObj));

        // CoreXmlWriter (when !WriteIndented) & CoreXmlReader engage!
        if (!writeIndented)
        {
            using var cwMs = new MemoryStream();
            using (CoreXmlWriter cw = defaultCtx.Options.CreateCandidateWriter(cwMs))
            {
                Assert.True(defaultCtx.TrySerialize(typeof(SgQNameEnvelope), sample, cw));
                cw.Flush();
            }
            Assert.Equal(expectedXml, Encoding.UTF8.GetString(cwMs.ToArray()));
        }

        using (CoreXmlReader cr = defaultCtx.Options.CreateReader(new StringReader(expectedXml)))
        {
            cr.MoveToContent();
            Assert.True(defaultCtx.TryDeserialize(typeof(SgQNameEnvelope), cr, out object? crObj));
            AssertQNameEnvelopeEqual(sample, Assert.IsType<SgQNameEnvelope>(crObj));
        }

        // Async Stream parity
        using var asyncMs = new MemoryStream();
        await S.SerializeAsync(asyncMs, sample, defaultCtx);
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(asyncMs.ToArray()));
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
        Assert.False(nsCtx.TrySerialize(typeof(SgQNameEnvelope), sample, out _));
        Assert.Equal(expectedNsXml, S.Serialize(sample, nsCtx));
        Assert.True(nsCtx.TryDeserialize(typeof(SgQNameEnvelope), Encoding.UTF8.GetBytes(expectedNsXml), out object? nsBackObj));
        AssertQNameEnvelopeEqual(sample, Assert.IsType<SgQNameEnvelope>(nsBackObj));
    }

    private static void AssertQNameEnvelopeEqual(SgQNameEnvelope expected, SgQNameEnvelope actual)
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

    [Fact]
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
            Assert.True(ctx.TrySerialize(typeof(SgQNameTextDoc), doc, out byte[]? utf8));
            Assert.Equal(expected, Encoding.UTF8.GetString(utf8!));

            using var cwMs = new MemoryStream();
            using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(cwMs))
            {
                Assert.True(ctx.TrySerialize(typeof(SgQNameTextDoc), doc, cw));
                cw.Flush();
            }
            Assert.Equal(expected, Encoding.UTF8.GetString(cwMs.ToArray()));

            Assert.True(ctx.TryDeserialize(typeof(SgQNameTextDoc), utf8!, out object? backObj));
            var back = Assert.IsType<SgQNameTextDoc>(backObj);
            Assert.Equal(doc.AttrQ, back.AttrQ);
            Assert.Equal(doc.TextQ, back.TextQ);

            using CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(expected));
            cr.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(SgQNameTextDoc), cr, out object? crObj));
            var crBack = Assert.IsType<SgQNameTextDoc>(crObj);
            Assert.Equal(doc.AttrQ, crBack.AttrQ);
            Assert.Equal(doc.TextQ, crBack.TextQ);
        }

        // Unqualified QName text inside xmlns="urn:qt" writes "Plain" identically to Reflection and resolves under active default ns "urn:qt".
        var plainInNs = new SgQNameTextDoc { AttrQ = null, TextQ = new XmlQualifiedName("Plain", "") };
        string expectedPlainInNs = S.Serialize(plainInNs);
        Assert.True(ctx.TrySerialize(typeof(SgQNameTextDoc), plainInNs, out byte[]? plainInNsUtf8));
        Assert.Equal(expectedPlainInNs, Encoding.UTF8.GetString(plainInNsUtf8!));
        Assert.True(ctx.TryDeserialize(typeof(SgQNameTextDoc), plainInNsUtf8!, out object? plainInNsObj));
        Assert.Equal(S.Deserialize<SgQNameTextDoc>(expectedPlainInNs)!.TextQ, Assert.IsType<SgQNameTextDoc>(plainInNsObj).TextQ);

        // 2. XmlExpandedName [XmlText] with comments, CDATA, and entity references
        string richTextXml = "<ExpandedText xmlns=\"urn:et\" xmlns:k=\"urn:k\" attrE=\"k:A\"><!-- c --><![CDATA[k:]]>&#x42;</ExpandedText>";
        byte[] richUtf8 = Encoding.UTF8.GetBytes(richTextXml);
        Assert.True(ctx.TryDeserialize(typeof(SgExpandedNameTextDoc), richUtf8, out object? richFastObj));
        var richFast = Assert.IsType<SgExpandedNameTextDoc>(richFastObj);
        Assert.Equal(new XmlExpandedName("A", "urn:k"), richFast.AttrE);
        Assert.Equal(new XmlExpandedName("B", "urn:k"), richFast.TextE);

        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(richTextXml)))
        {
            cr.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(SgExpandedNameTextDoc), cr, out object? richCoreObj));
            var richCore = Assert.IsType<SgExpandedNameTextDoc>(richCoreObj);
            Assert.Equal(richFast.AttrE, richCore.AttrE);
            Assert.Equal(richFast.TextE, richCore.TextE);
        }

        // 3. Element-local xmlns:loc resolves on the declaring child and does NOT leak to the next sibling!
        // Also verify shadowed default xmlns on a prefixed element (<p:DefaultNsQ xmlns="urn:inner">) resolves unprefixed QName text to "urn:inner" while keeping element namespace ""!
        byte[] localScopeXml = "<e:QNameEnvelope xmlns:e=\"urn:env\" xmlns=\"urn:outer\"><BoundPrefixQ xmlns:loc=\"urn:local\" xmlns=\"\">loc:LocalVal</BoundPrefixQ><DefaultNsQ xmlns=\"\" xmlns:in=\"urn:inner\">in:InnerVal</DefaultNsQ><EmptyNsQ xmlns=\"\">NoNs</EmptyNsQ></e:QNameEnvelope>"u8.ToArray();
        Assert.True(ctx.TryDeserialize(typeof(SgQNameEnvelope), localScopeXml, out object? scopedObj));
        var scoped = Assert.IsType<SgQNameEnvelope>(scopedObj);
        Assert.Equal(new XmlQualifiedName("LocalVal", "urn:local"), scoped.BoundPrefixQ);
        Assert.Equal(new XmlQualifiedName("InnerVal", "urn:inner"), scoped.DefaultNsQ);
        Assert.Equal(new XmlQualifiedName("NoNs", ""), scoped.EmptyNsQ);

        // And verify default xmlns shadowing on QName text (<QNameText xmlns="urn:qt">InDefault</QNameText>)
        byte[] defaultShadowXml = "<QNameText xmlns=\"urn:qt\">InDefault</QNameText>"u8.ToArray();
        Assert.True(ctx.TryDeserialize(typeof(SgQNameTextDoc), defaultShadowXml, out object? shadowObj));
        Assert.Equal(new XmlQualifiedName("InDefault", "urn:qt"), Assert.IsType<SgQNameTextDoc>(shadowObj).TextQ);

        byte[] leakedPrefixXml = "<QNameEnvelope xmlns=\"urn:env\"><BoundPrefixQ xmlns:loc=\"urn:local\" xmlns=\"\">loc:Ok</BoundPrefixQ><UnboundQ xmlns=\"\">loc:Leaked</UnboundQ></QNameEnvelope>"u8.ToArray();
        Assert.False(ctx.TryDeserialize(typeof(SgQNameEnvelope), leakedPrefixXml, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgQNameEnvelope>(leakedPrefixXml, ctx));

        // 4. QName attribute combined with nullable value-type [XmlText] (both present and null!)
        foreach (var qnt in new[]
        {
            new SgQNameAttrAndNullableValueTextDoc { Tag = new XmlQualifiedName("T1", "urn:unbound-t"), Count = 42 },
            new SgQNameAttrAndNullableValueTextDoc { Tag = new XmlQualifiedName("T2", "urn:unbound-t"), Count = null },
        })
        {
            string expected = S.Serialize(qnt);
            Assert.True(ctx.TrySerialize(typeof(SgQNameAttrAndNullableValueTextDoc), qnt, out byte[]? utf8));
            Assert.Equal(expected, Encoding.UTF8.GetString(utf8!));
            if (qnt.Count.HasValue)
            {
                Assert.True(ctx.TryDeserialize(typeof(SgQNameAttrAndNullableValueTextDoc), utf8!, out object? backObj));
                var back = Assert.IsType<SgQNameAttrAndNullableValueTextDoc>(backObj);
                Assert.Equal(qnt.Tag, back.Tag);
                Assert.Equal(qnt.Count, back.Count);
            }
            else
            {
                var back = S.Deserialize<SgQNameAttrAndNullableValueTextDoc>(utf8!, ctx);
                Assert.NotNull(back);
                Assert.Equal(qnt.Tag, back!.Tag);
                Assert.Null(back.Count);
            }
        }
    }

    [Fact]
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
        Assert.False(ctx.TrySerialize(typeof(SgUnboundAttrCollisionDoc), doc, out _));
        Assert.False(ctx.TrySerialize(typeof(List<SgUnboundAttrCollisionDoc>), list, out _));

        using (var ms = new MemoryStream())
        using (CoreXmlWriter cw = ctx.Options.CreateCandidateWriter(ms))
        {
            Assert.False(ctx.TrySerialize(typeof(SgUnboundAttrCollisionDoc), doc, cw));
            Assert.False(ctx.TrySerialize(typeof(List<SgUnboundAttrCollisionDoc>), list, cw));
        }

        // General serializer via SourceGen context still produces exact byte-for-byte parity with Reflection!
        string expected = S.Serialize(doc);
        string actual = S.Serialize(doc, ctx);
        Assert.Equal(expected, actual);

        string expectedList = S.Serialize(list);
        Assert.Equal(expectedList, S.Serialize(list, ctx));

        // FastRead STILL engages and round-trips cleanly!
        byte[] utf8 = Encoding.UTF8.GetBytes(actual);
        Assert.True(ctx.TryDeserialize(typeof(SgUnboundAttrCollisionDoc), utf8, out object? backObj));
        var back = Assert.IsType<SgUnboundAttrCollisionDoc>(backObj);
        Assert.Equal(doc.TypeAttr, back.TypeAttr);
        Assert.Equal(doc.Child, back.Child);
    }

    [Fact]
    public void QName_Xml10EditionFourth_And_CoreWriterNonStartState_MaintainExactParity()
    {
        var fourthOpts = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        var fourthCtx = new SgModernScalarsDefaultContext(new XmlSerializerOptions(fourthOpts));

        var valid4e = new SgOuterFourthEditionQNameDoc
        {
            Child = new SgInnerFourthEditionQNameChild { Code = new XmlQualifiedName("Valid4e", "urn:four") },
        };
        string expected4e = S.Serialize(valid4e, fourthOpts);
        Assert.True(fourthCtx.TrySerialize(typeof(SgOuterFourthEditionQNameDoc), valid4e, out byte[]? utf84e));
        Assert.Equal(expected4e, Encoding.UTF8.GetString(utf84e!));
        Assert.True(fourthCtx.TryDeserialize(typeof(SgOuterFourthEditionQNameDoc), utf84e!, out object? back4e));
        Assert.Equal(valid4e.Child.Code, Assert.IsType<SgOuterFourthEditionQNameDoc>(back4e).Child!.Code);

        using (var cwMs = new MemoryStream())
        {
            using (CoreXmlWriter cw = fourthCtx.Options.CreateCandidateWriter(cwMs))
            {
                Assert.True(fourthCtx.TrySerialize(typeof(SgOuterFourthEditionQNameDoc), valid4e, cw));
                cw.Flush();
            }
            Assert.Equal(expected4e, Encoding.UTF8.GetString(cwMs.ToArray()));
        }

        // 5e-only NCName (\u0370) MUST throw ArgumentException on Fourth Edition write across FastWrite and CoreWriter!
        var fifthOnly = new SgOuterFourthEditionQNameDoc
        {
            Child = new SgInnerFourthEditionQNameChild { Code = new XmlQualifiedName("\u0370Name", "urn:four") },
        };
        Assert.Throws<ArgumentException>(() => fourthCtx.TrySerialize(typeof(SgOuterFourthEditionQNameDoc), fifthOnly, out _));
        using (var errMs = new MemoryStream())
        using (CoreXmlWriter errW = fourthCtx.Options.CreateCandidateWriter(errMs))
        {
            Assert.Throws<ArgumentException>(() => fourthCtx.TrySerialize(typeof(SgOuterFourthEditionQNameDoc), fifthOnly, errW));
        }

        // 5e-only NCName succeeds under Fifth Edition and throws XmlProcessingException under Fourth Edition read!
        string fifthXml = S.Serialize(fifthOnly);
        byte[] fifthUtf8 = Encoding.UTF8.GetBytes(fifthXml);
        Assert.Equal(fifthOnly.Child.Code, S.Deserialize<SgOuterFourthEditionQNameDoc>(fifthUtf8, SgModernScalarsDefaultContext.Default)!.Child!.Code);
        Assert.False(fourthCtx.TryDeserialize(typeof(SgOuterFourthEditionQNameDoc), fifthUtf8, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgOuterFourthEditionQNameDoc>(fifthUtf8, fourthCtx));
        using (CoreXmlReader cr = fourthCtx.Options.CreateReader(new StringReader(fifthXml)))
        {
            cr.MoveToContent();
            Assert.Throws<XmlProcessingException>(() => fourthCtx.TryDeserialize(typeof(SgOuterFourthEditionQNameDoc), cr, out _));
        }

        // CoreXmlWriter non-Start WriteState MUST decline cleanly so pre-existing xmlns:q1 on outer wrapper isn't shadowed!
        var defaultCtx = SgModernScalarsDefaultContext.Default;
        using var wrapMs = new MemoryStream();
        using (CoreXmlWriter wrapW = defaultCtx.Options.CreateCandidateWriter(wrapMs))
        {
            wrapW.WriteStartElement("Outer");
            wrapW.WriteAttributeString("xmlns", "q1", "http://www.w3.org/2000/xmlns/", "urn:outer-prebound");
            Assert.False(defaultCtx.TrySerialize(typeof(SgOuterFourthEditionQNameDoc), valid4e, wrapW));
            S.Serialize(wrapW, valid4e, defaultCtx);
            wrapW.WriteEndElement();
            wrapW.Flush();
        }
        string wrappedXml = Encoding.UTF8.GetString(wrapMs.ToArray());
        Assert.Contains("xmlns:q2=\"urn:four\"", wrappedXml, StringComparison.Ordinal);
        Assert.Contains(">q2:Valid4e</Code>", wrappedXml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("0")]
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
        Assert.NotNull(reflEnv);
        Assert.Equal(expectedQ, reflEnv!.BoundPrefixQ);
        Assert.Equal(expectedE, reflEnv.BoundPrefixE);
        Assert.Equal([expectedQ], reflEnv.QArray);
        Assert.Equal([expectedE], reflEnv.EList);

        // UTF-8 span fast path cleanly declines on non-nil scalar attributes (xsi:nil="false"/"0") and S.Deserialize(ReadOnlySpan<byte>, ctx) succeeds via CoreReader!
        Assert.False(ctx.TryDeserialize(typeof(SgQNameEnvelope), envUtf8, out _));
        var spanEnv = S.Deserialize<SgQNameEnvelope>(envUtf8, ctx);
        Assert.NotNull(spanEnv);
        Assert.Equal(expectedQ, spanEnv!.BoundPrefixQ);
        Assert.Equal(expectedE, spanEnv.BoundPrefixE);
        Assert.Equal(XmlQualifiedName.Empty, spanEnv.EmptyQ);
        Assert.Equal(new XmlExpandedName(string.Empty, string.Empty), spanEnv.EmptyE);
        Assert.Equal([expectedQ], spanEnv.QArray);
        Assert.Equal([expectedE], spanEnv.EList);

        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(envelopeXml)))
        {
            cr.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(SgQNameEnvelope), cr, out object? crEnvObj));
            var crEnv = Assert.IsType<SgQNameEnvelope>(crEnvObj);
            Assert.Equal(expectedQ, crEnv.BoundPrefixQ);
            Assert.Equal(expectedE, crEnv.BoundPrefixE);
            Assert.Equal(XmlQualifiedName.Empty, crEnv.EmptyQ);
            Assert.Equal(new XmlExpandedName(string.Empty, string.Empty), crEnv.EmptyE);
            Assert.Equal([expectedQ], crEnv.QArray);
            Assert.Equal([expectedE], crEnv.EList);
        }

        // 2. Root XmlQualifiedName & XmlExpandedName with xsi:nil="false" / "0"
        string rootQXml = $"<XmlQualifiedName xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"{nilToken}\" xmlns:q=\"urn:nil-false-q\">q:LocalQ</XmlQualifiedName>";
        byte[] rootQUtf8 = Encoding.UTF8.GetBytes(rootQXml);
        Assert.Equal(expectedQ, S.Deserialize<XmlQualifiedName>(rootQXml));
        Assert.False(ctx.TryDeserialize(typeof(XmlQualifiedName), rootQUtf8, out _));
        Assert.Equal(expectedQ, S.Deserialize<XmlQualifiedName>(rootQUtf8, ctx));
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(rootQXml)))
        {
            cr.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(XmlQualifiedName), cr, out object? crRootQ));
            Assert.Equal(expectedQ, Assert.IsType<XmlQualifiedName>(crRootQ));
        }

        string rootEXml = $"<XmlExpandedName xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"{nilToken}\" xmlns:e=\"urn:nil-false-e\">e:LocalE</XmlExpandedName>";
        byte[] rootEUtf8 = Encoding.UTF8.GetBytes(rootEXml);
        Assert.Equal(expectedE, S.Deserialize<XmlExpandedName>(rootEXml));
        Assert.False(ctx.TryDeserialize(typeof(XmlExpandedName), rootEUtf8, out _));
        Assert.Equal(expectedE, S.Deserialize<XmlExpandedName>(rootEUtf8, ctx));
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(rootEXml)))
        {
            cr.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(XmlExpandedName), cr, out object? crRootE));
            Assert.Equal(expectedE, Assert.IsType<XmlExpandedName>(crRootE));
        }

        // 3. Root collections of XmlQualifiedName / XmlExpandedName with xsi:nil="false" / "0" on items
        string rootListQXml = $"<List xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Item xsi:nil=\"{nilToken}\" xmlns:q=\"urn:nil-false-q\">q:LocalQ</Item></List>";
        byte[] rootListQUtf8 = Encoding.UTF8.GetBytes(rootListQXml);
        Assert.Equal([expectedQ], S.Deserialize<List<XmlQualifiedName?>>(rootListQXml));
        Assert.False(ctx.TryDeserialize(typeof(List<XmlQualifiedName?>), rootListQUtf8, out _));
        Assert.Equal([expectedQ], S.Deserialize<List<XmlQualifiedName?>>(rootListQUtf8, ctx));
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(rootListQXml)))
        {
            cr.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(List<XmlQualifiedName?>), cr, out object? crRootListQ));
            Assert.Equal([expectedQ], Assert.IsType<List<XmlQualifiedName?>>(crRootListQ));
        }

        string rootArrEXml = $"<Array xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Item xsi:nil=\"{nilToken}\" xmlns:e=\"urn:nil-false-e\">e:LocalE</Item></Array>";
        byte[] rootArrEUtf8 = Encoding.UTF8.GetBytes(rootArrEXml);
        Assert.Equal(expectedE, Assert.Single(S.Deserialize<XmlExpandedName?[]>(rootArrEXml)!));
        Assert.False(ctx.TryDeserialize(typeof(XmlExpandedName?[]), rootArrEUtf8, out _));
        Assert.Equal(expectedE, Assert.Single(S.Deserialize<XmlExpandedName?[]>(rootArrEUtf8, ctx)!));
        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(rootArrEXml)))
        {
            cr.MoveToContent();
            Assert.True(ctx.TryDeserialize(typeof(XmlExpandedName?[]), cr, out object? crRootArrE));
            Assert.Equal(expectedE, Assert.Single(Assert.IsType<XmlExpandedName?[]>(crRootArrE)));
        }
    }

    // -------------------------------------------------------------------------
    // 3. DataContract SourceGen Fast-Path Parity for Modern Scalars & QName
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
        Assert.DoesNotContain("<BigOmitDefault", expected, StringComparison.Ordinal);
        Assert.DoesNotContain("<RuneOmitDefault", expected, StringComparison.Ordinal);
        Assert.DoesNotContain("<SegOmitDefault", expected, StringComparison.Ordinal);
        Assert.Contains("<SegEmptyKeep />", expected, StringComparison.Ordinal);
        Assert.Contains("<CiInv />", expected, StringComparison.Ordinal);

        Assert.True(dcCtx.TrySerialize(typeof(SgDcModernAndQNameDoc), doc, out byte[]? utf8));
        Assert.Equal(expected, Encoding.UTF8.GetString(utf8!));

        Assert.True(dcCtx.TryDeserialize(typeof(SgDcModernAndQNameDoc), utf8!, out object? backObj));
        var back = Assert.IsType<SgDcModernAndQNameDoc>(backObj);
        Assert.Equal(doc.Big, back.Big);
        Assert.Equal(doc.Symbol, back.Symbol);
        Assert.Equal(doc.Ip, back.Ip);
        Assert.Equal(doc.Net, back.Net);
        Assert.Equal(doc.Ep, back.Ep);
        Assert.Equal(doc.Tz!.Id, back.Tz!.Id);
        Assert.Equal(doc.Ci!.Name, back.Ci!.Name);
        Assert.Equal(CultureInfo.InvariantCulture, back.CiInv);
        Assert.Equal(doc.Cx, back.Cx);
        Assert.Equal(doc.Seg.AsSpan().ToArray(), back.Seg.AsSpan().ToArray());
        Assert.Null(back.SegOmitDefault.Array);
        Assert.NotNull(back.SegEmptyKeep.Array);
        Assert.Equal(0, back.SegEmptyKeep.Count);
        Assert.Equal(doc.QName, back.QName);
        Assert.Equal(doc.EName, back.EName);
        Assert.Equal(doc.BigList, back.BigList);
        Assert.Equal(doc.IpArray, back.IpArray);
        Assert.Equal(doc.QList, back.QList);
        Assert.Equal(doc.NullableSeg!.Value.AsSpan().ToArray(), back.NullableSeg!.Value.AsSpan().ToArray());

        if (!writeIndented)
        {
            string pipeXml = await SerializeSmallPipeAsync(doc, dcCtx, expectFastPipe: true);
            Assert.Equal(expected, pipeXml);
        }
    }

    // -------------------------------------------------------------------------
    // 4. Roslyn Generator Tests: Direct Emission, Zero Warnings, Lookalikes,
    //    and Down-Level CoreXml Graceful Capability Fallback
    // -------------------------------------------------------------------------

    [Fact]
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

        Assert.Contains("TryReadBigInteger", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadRune", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadIPAddress", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadIPNetwork", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadIPEndPoint", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadTimeZoneInfo", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadCultureInfo", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadComplex", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadArraySegmentByte", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadQualifiedName", generated, StringComparison.Ordinal);
        Assert.Contains("TryReadExpandedName", generated, StringComparison.Ordinal);
        Assert.Contains("TryParseQualifiedNameInScope", generated, StringComparison.Ordinal);
        Assert.Contains("TryParseExpandedNameInScope", generated, StringComparison.Ordinal);
        Assert.Contains("WriteQualifiedNameElement", generated, StringComparison.Ordinal);
        Assert.Contains("WriteExpandedNameElement", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.ParseBigInteger", generated, StringComparison.Ordinal);
        Assert.Contains("FastScalar.ParseArraySegmentByte", generated, StringComparison.Ordinal);
        Assert.Contains("__FormatCore_Rune", generated, StringComparison.Ordinal);
        Assert.Contains("__FormatCore_Complex", generated, StringComparison.Ordinal);

        Assert.DoesNotContain("CoreXmlFastHelper.WriteFormattedElement", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.WriteFormattedAttribute", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.WriteTextFormatted", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreXmlFastHelper.ParseScalar", generated, StringComparison.Ordinal);

        // Also verify C# 10 consumer compiles with zero warnings/errors!
        RunGeneratorStrictZeroWarnings(source, LanguageVersion.CSharp10);
    }

    [Fact]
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

        Assert.Contains("__ReadCoreQualifiedNameText", generated, StringComparison.Ordinal);
        Assert.Contains("__ReadCoreExpandedNameText", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("__ReadStrictTextElementStringCore", generated, StringComparison.Ordinal);
    }

    [Fact]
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
        Assert.Contains(genDiags, d => d.Severity == DiagnosticSeverity.Error);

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
        Assert.Contains(diagsExp, d => d.Severity == DiagnosticSeverity.Error);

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
        Assert.Contains(diags11, d => d.Severity == DiagnosticSeverity.Error);
#endif
    }

    [Fact]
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

        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        MetadataReference[] bclOnlyRefs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, corePath, StringComparison.Ordinal))
            .Select(p => MetadataReference.CreateFromFile(p))
            .ToArray();

        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var coreComp = CSharpCompilation.Create(
            "CoreXml",
            [CSharpSyntaxTree.ParseText(downlevelCoreSource, parseOptions)],
            bclOnlyRefs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var corePe = new MemoryStream();
        var coreEmit = coreComp.Emit(corePe);
        Assert.True(coreEmit.Success, string.Join("\n", coreEmit.Diagnostics));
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
        Assert.Contains("GetTypeInfo", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("TryReadBigInteger", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("WriteQualifiedNameElement", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("TrySerialize(", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("TryDeserialize(", generated, StringComparison.Ordinal);
    }
}
