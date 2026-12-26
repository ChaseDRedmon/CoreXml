using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;

namespace CoreXml.Tests;

// -----------------------------------------------------------------------------
// Pillar 1: Choice Property Models ([XmlElement(typeof(...))], [XmlChoiceIdentifier])
// -----------------------------------------------------------------------------

public sealed class FpCreditPlan
{
    public string CardLast4 { get; set; } = string.Empty;
    public decimal Limit { get; set; }
}

public sealed class FpDebitPlan
{
    public string Routing { get; set; } = string.Empty;
    public int PinRetries { get; set; }
}

[StructLayout(LayoutKind.Auto)]
public struct FpPointChoice
{
    public int X { get; set; }
    public int Y { get; set; }
}

public sealed class FpChoiceSingleNoId
{
    public string Id { get; set; } = string.Empty;

    [XmlElement("Credit", typeof(FpCreditPlan))]
    [XmlElement("Debit", typeof(FpDebitPlan))]
    [XmlElement("Amount", typeof(int))]
    [XmlElement("Note", typeof(string))]
    [XmlElement("Point", typeof(FpPointChoice))]
    public object? Payload { get; set; }
}

[XmlRoot("NsObs", Namespace = "urn:fp:choice")]
public sealed class FpNsChoiceSingle
{
    [XmlElement("Code", Namespace = "urn:fp:choice")]
    public string Code { get; set; } = string.Empty;

    [XmlElement("ValString", typeof(string), Namespace = "urn:fp:choice")]
    [XmlElement("ValInt", typeof(int), Namespace = "urn:fp:choice")]
    [XmlElement("ValCredit", typeof(FpCreditPlan), Namespace = "urn:fp:choice")]
    public object? Value { get; set; }
}

public enum FpContactKind
{
    Phone,
    Email,
    [XmlEnum("fax-num")]
    Fax,
}

public sealed class FpChoiceWithPropId
{
    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlElement("fax-num", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public string? Endpoint { get; set; }

    public FpContactKind Kind { get; set; }
}

public sealed class FpChoiceWithFieldId
{
    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlElement("fax-num", typeof(string))]
    [XmlChoiceIdentifier(nameof(KindField))]
    public string? Endpoint { get; set; }

    public FpContactKind KindField;
}

[StructLayout(LayoutKind.Auto)]
public struct FpStructOwnerChoice
{
    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public string? Endpoint { get; set; }

    public FpContactKind Kind { get; set; }
}

public sealed class FpRequiredChoiceDto
{
    [XmlRequired]
    [XmlElement("A", typeof(string))]
    [XmlElement("B", typeof(int))]
    public object? Item { get; set; }
}

public sealed class FpChoiceCollectionNoId
{
    public string Title { get; set; } = string.Empty;

    [XmlElement("Credit", typeof(FpCreditPlan))]
    [XmlElement("Note", typeof(string))]
    [XmlElement("Count", typeof(int))]
    public object?[]? Items { get; set; }
}

public enum FpSegmentKind
{
    Lead,
    Body,
    [XmlEnum("foot-note")]
    Footer,
}

public sealed class FpChoiceCollectionWithArrayId
{
    [XmlElement("Lead", typeof(string))]
    [XmlElement("Body", typeof(string))]
    [XmlElement("foot-note", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kinds))]
    public string?[]? Parts { get; set; }

    public FpSegmentKind[]? Kinds { get; set; }
}

public sealed class FpChoiceCollectionWithListId
{
    [XmlElement("Lead", typeof(string))]
    [XmlElement("Body", typeof(string))]
    [XmlElement("foot-note", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kinds))]
    public List<string?>? Parts { get; set; }

    public List<FpSegmentKind>? Kinds { get; set; }
}

public sealed class FpImpureChoiceIdDto
{
    public static int IdSetterCalls;

    private FpContactKind _kind;

    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public string? Endpoint { get; set; }

    public FpContactKind Kind
    {
        get => _kind;
        set
        {
            IdSetterCalls++;
            _kind = value;
        }
    }

    public int Count { get; set; }
}

// -----------------------------------------------------------------------------
// Pillar 2: Heterogeneous [XmlArrayItem(typeof(...))] Models
// -----------------------------------------------------------------------------

public enum FpItemBadge { Low, High }

public sealed class FpAlphaItem
{
    [XmlAttribute("k")]
    public string Key { get; set; } = string.Empty;
    public int Score { get; set; }
}

public sealed class FpBetaItem
{
    public string Label { get; set; } = string.Empty;
    public bool Active { get; set; }
}

public sealed class FpHeteroArrayContainer
{
    [XmlArray("Entries")]
    [XmlArrayItem("Alpha", typeof(FpAlphaItem))]
    [XmlArrayItem("Beta", typeof(FpBetaItem))]
    [XmlArrayItem("Num", typeof(int))]
    [XmlArrayItem("Text", typeof(string), IsNullable = true)]
    [XmlArrayItem("Badge", typeof(FpItemBadge))]
    [XmlArrayItem("Pt", typeof(FpPointChoice))]
    public object?[]? Entries { get; set; }

    [XmlArray("ListItems")]
    [XmlArrayItem("Alpha", typeof(FpAlphaItem))]
    [XmlArrayItem("Beta", typeof(FpBetaItem))]
    [XmlArrayItem("Text", typeof(string), IsNullable = true)]
    public List<object?>? ListItems { get; set; }

    [XmlArray("NonNullableNullSkip")]
    [XmlArrayItem("Text", typeof(string), IsNullable = false)]
    [XmlArrayItem("Num", typeof(int), IsNullable = false)]
    public object?[]? SkipNullItems { get; set; }

    [XmlArray("NoNilArray", IsNullable = false)]
    [XmlArrayItem("Val", typeof(int))]
    public int[]? NoNilArray { get; set; }
}

public sealed class FpHeteroCollectionKindsContainer
{
    [XmlArray("RoList")]
    [XmlArrayItem("Alpha", typeof(FpAlphaItem))]
    [XmlArrayItem("Num", typeof(int))]
    public IReadOnlyList<object>? RoList { get; set; }

    [XmlArray("Roc")]
    [XmlArrayItem("Alpha", typeof(FpAlphaItem))]
    [XmlArrayItem("Text", typeof(string))]
    public ReadOnlyCollection<object>? Roc { get; set; }

    [XmlArray("Imm")]
    [XmlArrayItem("Beta", typeof(FpBetaItem))]
    [XmlArrayItem("Num", typeof(int))]
    public ImmutableArray<object> Imm { get; set; }

    [XmlArray("Col")]
    [XmlArrayItem("Alpha", typeof(FpAlphaItem))]
    [XmlArrayItem("Beta", typeof(FpBetaItem))]
    public Collection<object>? Col { get; set; }
}

[XmlRoot("NsHetero", Namespace = "urn:fp:arr")]
public sealed class FpNsHeteroArrayContainer
{
    [XmlArray("Bag", Namespace = "urn:fp:arr")]
    [XmlArrayItem("A", typeof(FpAlphaItem), Namespace = "urn:fp:arr:a")]
    [XmlArrayItem("T", typeof(string), Namespace = "urn:fp:arr:t", IsNullable = true)]
    public List<object?>? Bag { get; set; }
}

public sealed class FpJaggedArrayItemContainer
{
    [XmlArray("Matrix")]
    [XmlArrayItem("Row", NestingLevel = 0)]
    [XmlArrayItem("N", typeof(int), NestingLevel = 1, IsNullable = false)]
    [XmlArrayItem("S", typeof(string), NestingLevel = 1, IsNullable = true)]
    public object?[][]? Matrix { get; set; }
}

// -----------------------------------------------------------------------------
// Pillar 3: Cross-TFM Union Models (XmlSerializerContext + XmlTypeInfo.CreateUnion)
// -----------------------------------------------------------------------------

public sealed class FpUnionCat
{
    [XmlAttribute("tag")]
    public string? Tag { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Lives { get; set; }
}

public sealed class FpUnionDog
{
    public string Breed { get; set; } = string.Empty;
    public bool GoodBoy { get; set; }
}

[StructLayout(LayoutKind.Auto)]
public readonly struct FpManualStructUnion : IEquatable<FpManualStructUnion>
{
    private readonly Type? _caseType;
    private readonly object? _value;

    public FpManualStructUnion(FpUnionCat cat) { _caseType = typeof(FpUnionCat); _value = cat; }
    public FpManualStructUnion(FpUnionDog dog) { _caseType = typeof(FpUnionDog); _value = dog; }
    public FpManualStructUnion(int number) { _caseType = typeof(int); _value = number; }
    public FpManualStructUnion(string? note) { _caseType = typeof(string); _value = note; }

    public Type? CaseType => _caseType;
    public object? Value => _value;

    public bool Equals(FpManualStructUnion other) => _caseType == other._caseType && Equals(_value, other._value);
    public override bool Equals(object? obj) => obj is FpManualStructUnion o && Equals(o);
    public override int GetHashCode() => HashCode.Combine(_caseType, _value);
}

[StructLayout(LayoutKind.Auto)]
public readonly struct FpStrictNoNullableStructUnion
{
    public FpStrictNoNullableStructUnion(int num) { CaseType = typeof(int); Value = num; }
    public FpStrictNoNullableStructUnion(FpUnionCat cat) { CaseType = typeof(FpUnionCat); Value = cat; }
    public Type? CaseType { get; }
    public object? Value { get; }
}

public sealed class FpManualClassUnion
{
    public FpManualClassUnion(FpUnionCat cat) { CaseType = typeof(FpUnionCat); Value = cat; }
    public FpManualClassUnion(FpUnionDog dog) { CaseType = typeof(FpUnionDog); Value = dog; }
    public Type? CaseType { get; }
    public object? Value { get; }
}

public sealed class FpManualExprLit
{
    public int Val { get; set; }
}

public sealed class FpManualExprAdd
{
    public FpManualExprUnion Left { get; set; }
    public FpManualExprUnion Right { get; set; }
}

[StructLayout(LayoutKind.Auto)]
public readonly struct FpManualExprUnion
{
    public FpManualExprUnion(FpManualExprLit lit) { CaseType = typeof(FpManualExprLit); Value = lit; }
    public FpManualExprUnion(FpManualExprAdd add) { CaseType = typeof(FpManualExprAdd); Value = add; }
    public Type? CaseType { get; }
    public object? Value { get; }
}

public sealed class FpUnionHost
{
    public FpManualStructUnion Main { get; set; }
    public FpManualStructUnion? Optional { get; set; }
    public FpManualClassUnion? ClassUnion { get; set; }
    public List<FpManualStructUnion>? StructList { get; set; }
    public FpManualStructUnion[]? StructArray { get; set; }
    public ImmutableArray<FpManualStructUnion> ImmStructs { get; set; }
    public ReadOnlyCollection<FpManualStructUnion>? RocStructs { get; set; }
    public Dictionary<string, FpManualStructUnion>? StructMap { get; set; }
    public FrozenDictionary<string, FpManualStructUnion>? FrozenStructMap { get; set; }
    public Dictionary<string, FpManualClassUnion?>? ClassMap { get; set; }
}

[StructLayout(LayoutKind.Auto)]
public readonly struct FpImpureUnion
{
    public static int CtorCalls;
    public FpImpureUnion(int value) { CtorCalls++; CaseType = typeof(int); Value = value; }
    public FpImpureUnion(string value) { CtorCalls++; CaseType = typeof(string); Value = value; }
    public Type? CaseType { get; }
    public object? Value { get; }
}

public sealed class FpImpureUnionHost
{
    public FpImpureUnion Value { get; set; }
    public int RequiredAfter { get; set; }
}

internal sealed class FpManualUnionContext : XmlSerializerContext
{
    private readonly Dictionary<Type, XmlTypeInfo> _types = new();

    public FpManualUnionContext(
        XmlUnionRepresentation representation = XmlUnionRepresentation.Tagged,
        string? discName = null,
        string? discNs = null,
        XmlSerializerOptions? options = null,
        Func<XmlUnionCandidateInfo, XmlUnionClassifierContext, Type?>? classifier = null)
        : base(options)
    {
        XmlTypeInfo catInfo = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FpUnionCat))!;
        XmlTypeInfo dogInfo = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FpUnionDog))!;
        XmlTypeInfo litInfo = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FpManualExprLit))!;
        XmlTypeInfo addInfo = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FpManualExprAdd))!;
        XmlTypeInfo hostInfo = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FpUnionHost))!;
        XmlTypeInfo impureHostInfo = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FpImpureUnionHost))!;

        var structUnion = XmlTypeInfo.CreateUnion(
            "PetUnion",
            [
                new XmlUnionCaseInfo(typeof(FpUnionCat), "Cat"),
                new XmlUnionCaseInfo(typeof(FpUnionDog), "Dog"),
                new XmlUnionCaseInfo(typeof(int), "Num"),
                new XmlUnionCaseInfo(typeof(string), "Note", isNullable: true),
            ],
            static (t, v) =>
                t == typeof(FpUnionCat) ? new FpManualStructUnion((FpUnionCat)v!) :
                t == typeof(FpUnionDog) ? new FpManualStructUnion((FpUnionDog)v!) :
                t == typeof(int) ? new FpManualStructUnion((int)v!) :
                t == typeof(string) ? new FpManualStructUnion((string?)v) :
                throw new NotSupportedException(),
            static u => (u.CaseType, u.Value),
            representation: representation,
            classifier: classifier,
            discriminatorAttributeName: discName,
            discriminatorNamespace: discNs);

        var strictUnion = XmlTypeInfo.CreateUnion(
            "StrictUnion",
            [
                new XmlUnionCaseInfo(typeof(int), "Num"),
                new XmlUnionCaseInfo(typeof(FpUnionCat), "Cat"),
            ],
            static (t, v) =>
                t == typeof(int) ? new FpStrictNoNullableStructUnion((int)v!) :
                new FpStrictNoNullableStructUnion((FpUnionCat)v!),
            static u => (u.CaseType, u.Value),
            representation: representation,
            discriminatorAttributeName: discName,
            discriminatorNamespace: discNs);

        var classUnion = XmlTypeInfo.CreateUnion(
            "ClassPetUnion",
            [
                new XmlUnionCaseInfo(typeof(FpUnionCat), "Cat"),
                new XmlUnionCaseInfo(typeof(FpUnionDog), "Dog"),
            ],
            static (t, v) =>
                t == typeof(FpUnionCat) ? new FpManualClassUnion((FpUnionCat)v!) :
                new FpManualClassUnion((FpUnionDog)v!),
            static u => (u.CaseType, u.Value),
            representation: representation,
            discriminatorAttributeName: discName,
            discriminatorNamespace: discNs);

        var exprUnion = XmlTypeInfo.CreateUnion(
            "Expr",
            [
                new XmlUnionCaseInfo(typeof(FpManualExprLit), "Lit"),
                new XmlUnionCaseInfo(typeof(FpManualExprAdd), "Add"),
            ],
            static (t, v) =>
                t == typeof(FpManualExprLit) ? new FpManualExprUnion((FpManualExprLit)v!) :
                new FpManualExprUnion((FpManualExprAdd)v!),
            static u => (u.CaseType, u.Value));

        var impureUnion = XmlTypeInfo.CreateUnion(
            "ImpureUnion",
            [
                new XmlUnionCaseInfo(typeof(int), "Num"),
                new XmlUnionCaseInfo(typeof(string), "Text"),
            ],
            static (t, v) =>
                t == typeof(int) ? new FpImpureUnion((int)v!) :
                new FpImpureUnion((string)v!),
            static u => (u.CaseType, u.Value));

        _types[typeof(FpUnionCat)] = catInfo;
        _types[typeof(FpUnionDog)] = dogInfo;
        _types[typeof(FpManualExprLit)] = litInfo;
        _types[typeof(FpManualExprAdd)] = addInfo;
        _types[typeof(FpUnionHost)] = hostInfo;
        _types[typeof(FpImpureUnionHost)] = impureHostInfo;
        _types[typeof(FpManualStructUnion)] = structUnion;
        _types[typeof(FpStrictNoNullableStructUnion)] = strictUnion;
        _types[typeof(FpManualClassUnion)] = classUnion;
        _types[typeof(FpManualExprUnion)] = exprUnion;
        _types[typeof(FpImpureUnion)] = impureUnion;
    }

    protected override XmlSerializerOptions? CreateGeneratedOptions() => null;

    public override XmlTypeInfo? GetTypeInfo(Type type) =>
        _types.TryGetValue(type, out XmlTypeInfo? info) ? info : null;
}

#if NET11_0_OR_GREATER
public sealed class FpNet11Cat
{
    public string Name { get; set; } = string.Empty;
    public int Lives { get; set; }
}

public sealed class FpNet11Dog
{
    public string Breed { get; set; } = string.Empty;
}

public sealed class FpNet11Lit { public int N { get; set; } }
public sealed class FpNet11Add { public FpNet11Expr Left { get; set; } public FpNet11Expr Right { get; set; } }

public union FpNet11Pet(FpNet11Cat, FpNet11Dog, int, string?);
public union FpNet11Expr(FpNet11Lit, FpNet11Add);

[XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute, DiscriminatorAttributeName = "case", DiscriminatorNamespace = "")]
public union FpNet11DiscPet(FpNet11Cat, FpNet11Dog);

[XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute)]
public union FpNet11XsiPet(FpNet11Cat, FpNet11Dog, int);

public sealed class FpNet11Host
{
    public FpNet11Pet Primary { get; set; }
    public FpNet11Pet? Optional { get; set; }
    public List<FpNet11Pet>? Pets { get; set; }
    public Dictionary<string, FpNet11Pet>? ByName { get; set; }
}

[Union]
[StructLayout(LayoutKind.Auto)]
public readonly struct FpBoxingFreeUnion
{
    private readonly byte _tag;
    private readonly int _intVal;
    private readonly string? _strVal;
    private readonly FpNet11Cat? _catVal;

    public FpBoxingFreeUnion(int value) { _tag = 1; _intVal = value; _strVal = null; _catVal = null; }
    public FpBoxingFreeUnion(string value) { _tag = 2; _intVal = 0; _strVal = value; _catVal = null; }
    public FpBoxingFreeUnion(FpNet11Cat value) { _tag = 3; _intVal = 0; _strVal = null; _catVal = value; }

    public bool HasValue => _tag != 0;
    public object? Value => _tag switch { 1 => _intVal, 2 => _strVal, 3 => _catVal, _ => null };

    public bool TryGetValue(out int value) { if (_tag == 1) { value = _intVal; return true; } value = default; return false; }
    public bool TryGetValue(out string value) { if (_tag == 2) { value = _strVal!; return true; } value = default!; return false; }
    public bool TryGetValue(out FpNet11Cat value) { if (_tag == 3) { value = _catVal!; return true; } value = default!; return false; }
}

[Union]
[StructLayout(LayoutKind.Auto)]
public readonly struct FpImpureNet11Union
{
    public static int CtorCalls;
    private readonly byte _tag;
    private readonly int _intVal;

    public FpImpureNet11Union(int value)
    {
        CtorCalls++;
        _tag = 1;
        _intVal = value;
    }

    public bool HasValue => _tag != 0;
    public object? Value => _tag == 1 ? _intVal : null;
    public bool TryGetValue(out int value) { if (_tag == 1) { value = _intVal; return true; } value = default; return false; }
}

[Union]
[StructLayout(LayoutKind.Auto)]
public struct FpMutatingStructUnion
{
    private byte _tag;
    private int _intVal;
    public int MutationCount;

    public FpMutatingStructUnion(int value)
    {
        _tag = 1;
        _intVal = value;
        MutationCount = 0;
    }

    public bool HasValue
    {
        get
        {
            MutationCount++;
            return _tag != 0;
        }
    }

    public object? Value => _tag == 1 ? _intVal : null;

    public bool TryGetValue(out int value)
    {
        MutationCount++;
        if (_tag == 1)
        {
            value = _intVal;
            return true;
        }
        value = default;
        return false;
    }
}
#endif

// -----------------------------------------------------------------------------
// Review Regression Models (Tests #1-#9)
// -----------------------------------------------------------------------------

public sealed record FpParamRecordWithArrayItemAndChoices(
    string Tag,
    [property: XmlArray("Entries")]
    [property: XmlArrayItem("A", typeof(FpAlphaItem))]
    [property: XmlArrayItem("N", typeof(int))]
    [property: XmlArrayItem("S", typeof(string), IsNullable = true)]
    object?[]? Entries,
    FpChoiceSingleNoId SingleChoice,
    FpChoiceCollectionWithArrayId CollectionChoice);

[StructLayout(LayoutKind.Auto)]
public readonly record struct FpParamStructWithArrayItemAndChoice(
    [property: XmlArray("Entries")]
    [property: XmlArrayItem("N", typeof(int))]
    [property: XmlArrayItem("S", typeof(string))]
    object?[]? Entries,
    FpStructOwnerChoice StructChoice);

public sealed class FpParamCtorUnboundArrayItem
{
    public FpParamCtorUnboundArrayItem(string tag)
    {
        Tag = tag;
    }

    public string Tag { get; }

    [XmlArray("Entries")]
    [XmlArrayItem("A", typeof(FpAlphaItem))]
    [XmlArrayItem("N", typeof(int))]
    public object?[]? Entries { get; set; }
}

public sealed class FpInitOnlyChoiceDto
{
    public string Tag { get; init; } = "default-tag";

    [XmlElement("Num", typeof(int))]
    [XmlElement("Text", typeof(string))]
    public object? Payload { get; init; }

    [XmlElement("Lead", typeof(string))]
    [XmlElement("Body", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kinds))]
    public string?[]? Parts { get; init; }

    public FpSegmentKind[]? Kinds { get; init; }
}

public sealed record FpDirectParamRecordWithChoice(
    string Tag,
    [property: XmlElement("Num", typeof(int))]
    [property: XmlElement("Text", typeof(string))]
    object? Payload);

public sealed class FpDirectParamCtorClassWithChoice
{
    public FpDirectParamCtorClassWithChoice(string tag)
    {
        Tag = tag;
    }

    public string Tag { get; }

    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public string? Endpoint { get; set; }

    public FpContactKind Kind { get; set; }
}

public sealed class FpRegularNonNullableArrayDto
{
    public string Label { get; set; } = string.Empty;

    [XmlArray("Items", IsNullable = false)]
    public int[]? Items { get; set; }
}

public sealed class FpClassUnionWithNullableCase
{
    public FpClassUnionWithNullableCase(int number) { CaseType = typeof(int); Value = number; }
    public FpClassUnionWithNullableCase(string? note) { CaseType = typeof(string); Value = note; }
    public Type? CaseType { get; }
    public object? Value { get; }
}

[StructLayout(LayoutKind.Auto)]
public readonly struct FpAmbiguousCiUnion
{
    public FpAmbiguousCiUnion(int number) { CaseType = typeof(int); Value = number; }
    public FpAmbiguousCiUnion(string text) { CaseType = typeof(string); Value = text; }
    public Type? CaseType { get; }
    public object? Value { get; }
}

public sealed class FpAmbiguousCiWrapper
{
    public FpAmbiguousCiUnion Value { get; set; }
}

public sealed class FpManualDiscExprLit { public int Val { get; set; } }

public sealed class FpManualDiscExprAdd
{
    public FpManualDiscExprUnion Left { get; set; }
    public FpManualDiscExprUnion Right { get; set; }
}

[StructLayout(LayoutKind.Auto)]
public readonly struct FpManualDiscExprUnion
{
    public FpManualDiscExprUnion(FpManualDiscExprLit lit) { CaseType = typeof(FpManualDiscExprLit); Value = lit; }
    public FpManualDiscExprUnion(FpManualDiscExprAdd add) { CaseType = typeof(FpManualDiscExprAdd); Value = add; }
    public Type? CaseType { get; }
    public object? Value { get; }
}

[XmlDerivedType(typeof(FpPolyCaseDerived), "Sub")]
public class FpPolyCaseBase
{
    public string BaseName { get; set; } = string.Empty;
}

public sealed class FpPolyCaseDerived : FpPolyCaseBase
{
    public int Extra { get; set; }
}

[StructLayout(LayoutKind.Auto)]
public readonly struct FpDiscUnionWithPolyCase
{
    public FpDiscUnionWithPolyCase(FpPolyCaseBase value) { CaseType = typeof(FpPolyCaseBase); Value = value; }
    public FpDiscUnionWithPolyCase(int value) { CaseType = typeof(int); Value = value; }
    public Type? CaseType { get; }
    public object? Value { get; }
}

internal sealed class FpReviewRegressionUnionContext : XmlSerializerContext
{
    private readonly Dictionary<Type, XmlTypeInfo> _types = new();

    public FpReviewRegressionUnionContext(
        XmlUnionRepresentation exprRep = XmlUnionRepresentation.DiscriminatorAttribute,
        Func<XmlUnionCandidateInfo, XmlUnionClassifierContext, Type?>? exprClassifier = null)
        : base(null)
    {
        _types[typeof(FpManualDiscExprLit)] = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FpManualDiscExprLit))!;
        _types[typeof(FpManualDiscExprAdd)] = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FpManualDiscExprAdd))!;
        _types[typeof(FpAmbiguousCiWrapper)] = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FpAmbiguousCiWrapper))!;
        _types[typeof(FpPolyCaseBase)] = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FpPolyCaseBase))!;
        _types[typeof(FpPolyCaseDerived)] = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FpPolyCaseDerived))!;

        _types[typeof(FpClassUnionWithNullableCase)] = XmlTypeInfo.CreateUnion(
            "ClassNullableUnion",
            [
                new XmlUnionCaseInfo(typeof(int), "Num"),
                new XmlUnionCaseInfo(typeof(string), "Note", isNullable: true),
            ],
            static (t, v) =>
                t == typeof(int) ? new FpClassUnionWithNullableCase((int)v!) :
                new FpClassUnionWithNullableCase((string?)v),
            static u => (u.CaseType, u.Value));

        _types[typeof(FpAmbiguousCiUnion)] = XmlTypeInfo.CreateUnion(
            "AmbUnion",
            [
                new XmlUnionCaseInfo(typeof(int), "Item"),
                new XmlUnionCaseInfo(typeof(string), "item"),
            ],
            static (t, v) =>
                t == typeof(int) ? new FpAmbiguousCiUnion((int)v!) :
                new FpAmbiguousCiUnion((string)v!),
            static u => (u.CaseType, u.Value));

        _types[typeof(FpManualDiscExprUnion)] = XmlTypeInfo.CreateUnion(
            "DiscExpr",
            [
                new XmlUnionCaseInfo(typeof(FpManualDiscExprLit), "Lit"),
                new XmlUnionCaseInfo(typeof(FpManualDiscExprAdd), "Add"),
            ],
            static (t, v) =>
                t == typeof(FpManualDiscExprLit) ? new FpManualDiscExprUnion((FpManualDiscExprLit)v!) :
                new FpManualDiscExprUnion((FpManualDiscExprAdd)v!),
            static u => (u.CaseType, u.Value),
            representation: exprRep,
            classifier: exprClassifier,
            discriminatorAttributeName: exprRep == XmlUnionRepresentation.DiscriminatorAttribute ? "kind" : null,
            discriminatorNamespace: exprRep == XmlUnionRepresentation.DiscriminatorAttribute ? "" : null);

        _types[typeof(FpDiscUnionWithPolyCase)] = XmlTypeInfo.CreateUnion(
            "PolyCaseUnion",
            [
                new XmlUnionCaseInfo(typeof(FpPolyCaseBase), "Poly"),
                new XmlUnionCaseInfo(typeof(int), "Num"),
            ],
            static (t, v) =>
                t == typeof(FpPolyCaseBase) ? new FpDiscUnionWithPolyCase((FpPolyCaseBase)v!) :
                new FpDiscUnionWithPolyCase((int)v!),
            static u => (u.CaseType, u.Value),
            representation: XmlUnionRepresentation.DiscriminatorAttribute,
            discriminatorAttributeName: "kind",
            discriminatorNamespace: "");
    }

    protected override XmlSerializerOptions? CreateGeneratedOptions() => null;

    public override XmlTypeInfo? GetTypeInfo(Type type) =>
        _types.TryGetValue(type, out XmlTypeInfo? info) ? info : null;
}

[XmlRoot("NsUsePropItem", Namespace = "urn:fp:arrns")]
public sealed class FpNsUsePropArrayItemDto
{
    [XmlArray("Animals", Namespace = "urn:fp:arrns")]
    [XmlArrayItem(typeof(FpUnionDog))]
    public object?[]? Animals { get; set; }
}

public sealed class FpDefaultNameArrayItemDto
{
    [XmlArray("Shapes")]
    [XmlArrayItem(typeof(int[]))]
    [XmlArrayItem(typeof(List<int>))]
    public object?[]? Shapes { get; set; }
}

[XmlRoot("PolyArrBase", Namespace = "urn:fp:poly")]
[XmlDerivedType(typeof(FpPolyArrDerived), "Derived")]
public class FpPolyArrBase
{
    [XmlElement("Title", Namespace = "urn:fp:poly")]
    public string Title { get; set; } = string.Empty;
}

public sealed class FpPolyArrDerived : FpPolyArrBase
{
    [XmlArray("Entries", Namespace = "urn:fp:poly")]
    [XmlArrayItem("A", typeof(FpAlphaItem), Namespace = "urn:fp:arr:sub")]
    public object?[]? Entries { get; set; }
}

public sealed class FpSelfRefArrayItemHolder
{
    [XmlArray("Nodes")]
    [XmlArrayItem("Sub", typeof(List<object>), NestingLevel = 0)]
    [XmlArrayItem("Num", typeof(int), NestingLevel = 1)]
    public List<object>? Nodes { get; set; }
}

public sealed class FpValueTypeSingleChoiceDto
{
    public string Tag { get; set; } = string.Empty;

    [XmlElement("Count", typeof(int))]
    public int Count { get; set; }
}

// -----------------------------------------------------------------------------
// Test Suite: Direct Fast-Path Engagement & Byte-for-Byte Oracle Parity (#1353)
// -----------------------------------------------------------------------------

public sealed class FastPathChoicesAndUnionsTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    private sealed class OracleWriteStream : MemoryStream { }

    private static byte[] SerializeWithGeneralOracle<T>(T value, XmlSerializerOptions options)
    {
        using var ms = new OracleWriteStream();
        XmlSerializer.Serialize(ms, value, typeof(T), options);
        return ms.ToArray();
    }

    private static byte[] SerializeWithCoreWriterFastPath(object value, Type type, XmlSerializerOptions options)
    {
        using var ms = new MemoryStream();
        using (CoreXmlWriter writer = options.CreateCandidateWriter(ms))
        {
            Assert.True(
                ReflectionFastWrite.TrySerializeToCoreWriter(writer, value, type, options, rootInfo: null),
                $"Expected ReflectionFastWrite.TrySerializeToCoreWriter to engage for {type.Name}.");
            writer.Flush();
        }
        return ms.ToArray();
    }

    private static async Task<byte[]> SerializeWithStreamingFastPathAsync<T>(T value, XmlSerializerOptions options)
    {
        if (value is not null && !typeof(T).IsSZArray && !(typeof(T).IsGenericType && (
            typeof(T).GetGenericTypeDefinition() == typeof(List<>) ||
            typeof(T).GetGenericTypeDefinition() == typeof(Dictionary<,>))))
        {
            Assert.True(
                ReflectionFastWrite.TryGetStreamingPlan(value, typeof(T), options, rootInfo: null, out _),
                $"Expected ReflectionFastWrite.TryGetStreamingPlan to engage for {typeof(T).Name}.");
        }
        var pipe = new Pipe();
        Task writeTask = XmlSerializer.SerializeAsync(pipe.Writer, value, options).ContinueWith(t =>
        {
            pipe.Writer.Complete(t.Exception?.GetBaseException());
            t.GetAwaiter().GetResult();
        }, TaskScheduler.Default);
        var ms = new MemoryStream();
        while (true)
        {
            ReadResult rr = await pipe.Reader.ReadAsync();
            foreach (ReadOnlyMemory<byte> seg in rr.Buffer)
                ms.Write(seg.Span);
            pipe.Reader.AdvanceTo(rr.Buffer.End);
            if (rr.IsCompleted) break;
        }
        await writeTask;
        return ms.ToArray();
    }

    private static async Task<T> AssertFullParityAsync<T>(
        T value,
        XmlSerializerOptions options,
        Action<T> assertModel,
        bool checkCoreWriter = true,
        bool checkCoreReader = true,
        bool checkStreaming = true,
        bool checkDeferredRead = true,
        bool checkRead = true)
    {
        if (!options.IsReadOnly) options.MakeReadOnly();
        byte[] oracleBytes = SerializeWithGeneralOracle(value, options);
        string oracleXml = Encoding.UTF8.GetString(oracleBytes);

        T? lastRead = default;
        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(
                ReflectionFastWrite.TrySerializeToBytes(value, typeof(T), options, rootInfo: null, out byte[]? fastBytes),
                $"Expected ReflectionFastWrite.TrySerializeToBytes to engage for {typeof(T).Name} on iter {iter}.");
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(fastBytes!));

            Assert.True(
                ReflectionFastWrite.TrySerializeToString(value, typeof(T), options, rootInfo: null, out string? fastStr),
                $"Expected ReflectionFastWrite.TrySerializeToString to engage for {typeof(T).Name} on iter {iter}.");
            Assert.Equal(oracleXml, fastStr);

            if (checkRead)
            {
                Assert.True(
                    ReflectionFastRead.TryDeserializeSpan(oracleBytes.AsSpan(), typeof(T), options, rootInfo: null, out object? fastObj),
                    $"Expected ReflectionFastRead.TryDeserializeSpan to engage for {typeof(T).Name} on iter {iter}.");
                lastRead = (T)fastObj!;
                assertModel(lastRead);
            }
        }

        if (checkRead && checkDeferredRead)
        {
            Assert.True(
                ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(oracleBytes.AsSpan(), typeof(T), options, rootInfo: null, out object? defObj),
                $"Expected ReflectionFastRead.TryDeserializeSpanInterpretedDeferred to engage for {typeof(T).Name}.");
            assertModel((T)defObj!);
        }

        if (checkCoreWriter && value is not null && !options.WriteIndented && !options.HasNamespacePrefixes &&
            !typeof(T).IsSZArray && !(typeof(T).IsGenericType && (
                typeof(T).GetGenericTypeDefinition() == typeof(List<>) ||
                typeof(T).GetGenericTypeDefinition() == typeof(Dictionary<,>) ||
                typeof(T).GetGenericTypeDefinition() == typeof(FrozenDictionary<,>))))
        {
            byte[] cwBytes = SerializeWithCoreWriterFastPath(value, typeof(T), options);
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(cwBytes));
        }

        if (checkRead && checkCoreReader && options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Skip &&
            !typeof(T).IsSZArray && !(typeof(T).IsGenericType && (
                typeof(T).GetGenericTypeDefinition() == typeof(List<>) ||
                typeof(T).GetGenericTypeDefinition() == typeof(Dictionary<,>) ||
                typeof(T).GetGenericTypeDefinition() == typeof(FrozenDictionary<,>))))
        {
            using var ms = new MemoryStream(oracleBytes);
            using CoreXmlReader reader = options.CreateSerializerReader(ms);
            Assert.True(
                ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(T), options, rootInfo: null, out object? crObj),
                $"Expected ReflectionFastRead.TryDeserializeFromCoreReader to engage for {typeof(T).Name}.");
            assertModel((T)crObj!);
        }

        if (checkStreaming && value is not null)
        {
            byte[] streamBytes = await SerializeWithStreamingFastPathAsync(value, options);
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(streamBytes));
        }

        return lastRead!;
    }

    // =========================================================================
    // PILLAR 1: Choice Properties
    // =========================================================================

    [Fact]
    public async Task Choice_SingleWithoutIdentifier_AllBranchTypes_CompactAndIndented_FastPathParity()
    {
        foreach (bool indented in new[] { false, true })
        {
            var opts = new XmlSerializerOptions { WriteIndented = indented };

            await AssertFullParityAsync(
                new FpChoiceSingleNoId { Id = "c1", Payload = new FpCreditPlan { CardLast4 = "4242", Limit = 5000.25m } },
                opts,
                m =>
                {
                    Assert.Equal("c1", m.Id);
                    var credit = Assert.IsType<FpCreditPlan>(m.Payload);
                    Assert.Equal("4242", credit.CardLast4);
                    Assert.Equal(5000.25m, credit.Limit);
                });

            await AssertFullParityAsync(
                new FpChoiceSingleNoId { Id = "d1", Payload = new FpDebitPlan { Routing = "021000021", PinRetries = 3 } },
                opts,
                m =>
                {
                    var debit = Assert.IsType<FpDebitPlan>(m.Payload);
                    Assert.Equal("021000021", debit.Routing);
                    Assert.Equal(3, debit.PinRetries);
                });

            await AssertFullParityAsync(
                new FpChoiceSingleNoId { Id = "n1", Payload = 42 },
                opts,
                m => Assert.Equal(42, Assert.IsType<int>(m.Payload)));

            await AssertFullParityAsync(
                new FpChoiceSingleNoId { Id = "s1", Payload = "hello & <world>" },
                opts,
                m => Assert.Equal("hello & <world>", Assert.IsType<string>(m.Payload)));

            await AssertFullParityAsync(
                new FpChoiceSingleNoId { Id = "p1", Payload = new FpPointChoice { X = 7, Y = -3 } },
                opts,
                m =>
                {
                    var pt = Assert.IsType<FpPointChoice>(m.Payload);
                    Assert.Equal(7, pt.X);
                    Assert.Equal(-3, pt.Y);
                });

            // Null outer choice property -> omitted (never xsi:nil)
            await AssertFullParityAsync(
                new FpChoiceSingleNoId { Id = "nil1", Payload = null },
                opts,
                m =>
                {
                    Assert.Equal("nil1", m.Id);
                    Assert.Null(m.Payload);
                });
        }

        // Namespaced choice property
        var nsOpts = new XmlSerializerOptions();
        await AssertFullParityAsync(
            new FpNsChoiceSingle { Code = "obs-1", Value = new FpCreditPlan { CardLast4 = "9999", Limit = 100m } },
            nsOpts,
            m =>
            {
                Assert.Equal("obs-1", m.Code);
                Assert.Equal("9999", Assert.IsType<FpCreditPlan>(m.Value).CardLast4);
            });
    }

    [Fact]
    public async Task Choice_SingleWithChoiceIdentifier_PropertyFieldAndStructOwner_FastPathParity()
    {
        var opts = new XmlSerializerOptions();
        foreach (FpContactKind kind in new[] { FpContactKind.Phone, FpContactKind.Email, FpContactKind.Fax })
        {
            await AssertFullParityAsync(
                new FpChoiceWithPropId { Endpoint = $"ep-{kind}", Kind = kind },
                opts,
                m =>
                {
                    Assert.Equal($"ep-{kind}", m.Endpoint);
                    Assert.Equal(kind, m.Kind);
                });

            await AssertFullParityAsync(
                new FpChoiceWithFieldId { Endpoint = $"fld-{kind}", KindField = kind },
                opts,
                m =>
                {
                    Assert.Equal($"fld-{kind}", m.Endpoint);
                    Assert.Equal(kind, m.KindField);
                });
        }

        // Struct owner with [XmlChoiceIdentifier]
        await AssertFullParityAsync(
            new FpStructOwnerChoice { Endpoint = "struct@example.com", Kind = FpContactKind.Email },
            opts,
            m =>
            {
                Assert.Equal("struct@example.com", m.Endpoint);
                Assert.Equal(FpContactKind.Email, m.Kind);
            });

        // xsi:nil="true" on nullable choice branch STILL populates [XmlChoiceIdentifier]!
        byte[] nilChoiceXml = Encoding.UTF8.GetBytes($"<FpChoiceWithPropId><Email xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /></FpChoiceWithPropId>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(nilChoiceXml, typeof(FpChoiceWithPropId), opts, null, out object? nilObj));
        var nilDto = Assert.IsType<FpChoiceWithPropId>(nilObj);
        Assert.Null(nilDto.Endpoint);
        Assert.Equal(FpContactKind.Email, nilDto.Kind);

        using (var ms = new MemoryStream(nilChoiceXml))
        using (CoreXmlReader reader = opts.CreateSerializerReader(ms))
        {
            Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(FpChoiceWithPropId), opts, null, out object? crNilObj));
            var crNilDto = Assert.IsType<FpChoiceWithPropId>(crNilObj);
            Assert.Null(crNilDto.Endpoint);
            Assert.Equal(FpContactKind.Email, crNilDto.Kind);
        }
    }

    [Fact]
    public async Task Choice_Collection_WithoutAndWithIdentifierArrayAndList_FastPathParity()
    {
        var opts = new XmlSerializerOptions();

        // Collection without identifier
        await AssertFullParityAsync(
            new FpChoiceCollectionNoId
            {
                Title = "Mix",
                Items =
                [
                    new FpCreditPlan { CardLast4 = "1111", Limit = 50m },
                    "mid-note",
                    99,
                    new FpCreditPlan { CardLast4 = "2222", Limit = 75m },
                ],
            },
            opts,
            m =>
            {
                Assert.Equal("Mix", m.Title);
                Assert.NotNull(m.Items);
                Assert.Equal(4, m.Items!.Length);
                Assert.Equal("1111", Assert.IsType<FpCreditPlan>(m.Items[0]).CardLast4);
                Assert.Equal("mid-note", Assert.IsType<string>(m.Items[1]));
                Assert.Equal(99, Assert.IsType<int>(m.Items[2]));
                Assert.Equal("2222", Assert.IsType<FpCreditPlan>(m.Items[3]).CardLast4);
            });

        // Collection with enum[] identifier, including null item (xsi:nil="true")
        await AssertFullParityAsync(
            new FpChoiceCollectionWithArrayId
            {
                Parts = ["Intro", null, "Footnote"],
                Kinds = [FpSegmentKind.Lead, FpSegmentKind.Body, FpSegmentKind.Footer],
            },
            opts,
            m =>
            {
                Assert.Equal(new string?[] { "Intro", null, "Footnote" }, m.Parts!, StringComparer.Ordinal);
                Assert.Equal(new[] { FpSegmentKind.Lead, FpSegmentKind.Body, FpSegmentKind.Footer }, m.Kinds);
            });

        // Collection with List<enum> identifier + WriteIndented
        var indentedOpts = new XmlSerializerOptions { WriteIndented = true };
        await AssertFullParityAsync(
            new FpChoiceCollectionWithListId
            {
                Parts = ["A", "B", "C"],
                Kinds = [FpSegmentKind.Footer, FpSegmentKind.Lead, FpSegmentKind.Body],
            },
            indentedOpts,
            m =>
            {
                Assert.Equal(new string?[] { "A", "B", "C" }, m.Parts!, StringComparer.Ordinal);
                Assert.Equal(new[] { FpSegmentKind.Footer, FpSegmentKind.Lead, FpSegmentKind.Body }, m.Kinds);
            });

        // Absent collection items -> neither property nor identifier populated
        await AssertFullParityAsync(
            new FpChoiceCollectionWithArrayId { Parts = null, Kinds = null },
            opts,
            m =>
            {
                Assert.Null(m.Parts);
                Assert.Null(m.Kinds);
            });
    }

    [Fact]
    public void Choice_Errors_Validation_Disallow_CaseInsensitive_And_ImpurePurity()
    {
        var opts = new XmlSerializerOptions();

        // Duplicate single choice across DIFFERENT branches -> rejected
        string dupXml = "<FpChoiceSingleNoId><Id>x</Id><Amount>1</Amount><Note>two</Note></FpChoiceSingleNoId>";
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpChoiceSingleNoId>(dupXml, opts));

        // xsi:nil="true" on non-nullable value-type branch -> rejected
        string nilIntXml = $"<FpChoiceSingleNoId><Id>x</Id><Amount xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /></FpChoiceSingleNoId>";
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpChoiceSingleNoId>(nilIntXml, opts));

        // Invalid enum identifier value on write -> throws InvalidOperationException
        Assert.Throws<InvalidOperationException>(() =>
            XmlSerializer.Serialize(new FpChoiceWithPropId { Endpoint = "x", Kind = (FpContactKind)999 }, opts));

        // Choice identifier array length mismatch on write -> throws InvalidOperationException
        Assert.Throws<InvalidOperationException>(() =>
            XmlSerializer.Serialize(new FpChoiceCollectionWithArrayId { Parts = ["a", "b"], Kinds = [FpSegmentKind.Lead] }, opts));

        // Required choice member null on write -> throws XmlProcessingException
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Serialize(new FpRequiredChoiceDto { Item = null }, opts));

        // UnmappedMemberHandling.Disallow accepts valid choice, rejects unknown element
        var disallowOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        disallowOpts.MakeReadOnly();
        byte[] validBytes = Encoding.UTF8.GetBytes("<FpChoiceSingleNoId><Id>ok</Id><Amount>7</Amount></FpChoiceSingleNoId>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(validBytes, typeof(FpChoiceSingleNoId), disallowOpts, null, out object? disObj));
        Assert.Equal(7, Assert.IsType<FpChoiceSingleNoId>(disObj).Payload);

        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<FpChoiceSingleNoId>("<FpChoiceSingleNoId><Id>ok</Id><Bogus>1</Bogus></FpChoiceSingleNoId>", disallowOpts));

        // PropertyNameCaseInsensitive matches choice branch
        var ciOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        ciOpts.MakeReadOnly();
        byte[] ciBytes = Encoding.UTF8.GetBytes("<FpChoiceWithPropId><email>a@b.c</email></FpChoiceWithPropId>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(ciBytes, typeof(FpChoiceWithPropId), ciOpts, null, out object? ciObj));
        var ciDto = Assert.IsType<FpChoiceWithPropId>(ciObj);
        Assert.Equal("a@b.c", ciDto.Endpoint);
        Assert.Equal(FpContactKind.Email, ciDto.Kind);

        // Impure [XmlChoiceIdentifier] setter MUST NOT run if a later element fails parsing (single-execution purity)
        FpImpureChoiceIdDto.IdSetterCalls = 0;
        byte[] badLaterBytes = Encoding.UTF8.GetBytes("<FpImpureChoiceIdDto><Email>ok</Email><Count>NOT_AN_INT</Count></FpImpureChoiceIdDto>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(badLaterBytes, typeof(FpImpureChoiceIdDto), opts, null, out _));
        Assert.Equal(0, FpImpureChoiceIdDto.IdSetterCalls);

        // Valid impure choice still engages fast path and invokes setter exactly once
        byte[] goodImpureBytes = Encoding.UTF8.GetBytes("<FpImpureChoiceIdDto><Email>ok</Email><Count>5</Count></FpImpureChoiceIdDto>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(goodImpureBytes, typeof(FpImpureChoiceIdDto), opts, null, out object? impObj));
        Assert.Equal(1, FpImpureChoiceIdDto.IdSetterCalls);
        Assert.Equal(FpContactKind.Email, Assert.IsType<FpImpureChoiceIdDto>(impObj).Kind);
    }

    // =========================================================================
    // PILLAR 2: Heterogeneous [XmlArrayItem(typeof(...))] Collections
    // =========================================================================

    [Fact]
    public async Task ArrayItemRules_HeterogeneousCollections_AllTypesAndNullSemantics_FastPathParity()
    {
        foreach (bool indented in new[] { false, true })
        {
            var opts = new XmlSerializerOptions { WriteIndented = indented };
            var model = new FpHeteroArrayContainer
            {
                Entries =
                [
                    new FpAlphaItem { Key = "k1", Score = 10 },
                    new FpBetaItem { Label = "b1", Active = true },
                    42,
                    "hello",
                    null,
                    FpItemBadge.High,
                    new FpPointChoice { X = 3, Y = 4 },
                ],
                ListItems =
                [
                    new FpBetaItem { Label = "b2", Active = false },
                    null,
                    new FpAlphaItem { Key = "k2", Score = 20 },
                ],
                // Null items skipped when IsNullable = false -> only non-null items emitted!
                SkipNullItems = [null, "kept", null, 7],
                NoNilArray = [1, 2, 3],
            };

            await AssertFullParityAsync(
                model,
                opts,
                m =>
                {
                    Assert.Equal(7, m.Entries!.Length);
                    Assert.Equal("k1", Assert.IsType<FpAlphaItem>(m.Entries[0]).Key);
                    Assert.Equal(10, Assert.IsType<FpAlphaItem>(m.Entries[0]).Score);
                    Assert.True(Assert.IsType<FpBetaItem>(m.Entries[1]).Active);
                    Assert.Equal(42, Assert.IsType<int>(m.Entries[2]));
                    Assert.Equal("hello", Assert.IsType<string>(m.Entries[3]));
                    Assert.Null(m.Entries[4]);
                    Assert.Equal(FpItemBadge.High, Assert.IsType<FpItemBadge>(m.Entries[5]));
                    Assert.Equal(3, Assert.IsType<FpPointChoice>(m.Entries[6]).X);

                    Assert.Equal(3, m.ListItems!.Count);
                    Assert.Null(m.ListItems[1]);
                    Assert.Equal("k2", Assert.IsType<FpAlphaItem>(m.ListItems[2]).Key);

                    // Only non-null items round-tripped from SkipNullItems
                    Assert.Equal(2, m.SkipNullItems!.Length);
                    Assert.Equal("kept", m.SkipNullItems[0]);
                    Assert.Equal(7, m.SkipNullItems[1]);

                    Assert.Equal([1, 2, 3], m.NoNilArray!);
                });

            // All-null skipped items -> self-closing <NonNullableNullSkip /> + null NoNilArray omitted!
            await AssertFullParityAsync(
                new FpHeteroArrayContainer
                {
                    Entries = [],
                    ListItems = [],
                    SkipNullItems = [null, null],
                    NoNilArray = null,
                },
                opts,
                m =>
                {
                    Assert.Empty(m.Entries!);
                    Assert.Empty(m.ListItems!);
                    Assert.Empty(m.SkipNullItems!);
                    Assert.Null(m.NoNilArray);
                });
        }
    }

    [Fact]
    public async Task ArrayItemRules_CollectionKinds_Namespaces_And_JaggedNesting_FastPathParity()
    {
        var opts = new XmlSerializerOptions();

        await AssertFullParityAsync(
            new FpHeteroCollectionKindsContainer
            {
                RoList = [new FpAlphaItem { Key = "r", Score = 1 }, 9],
                Roc = new ReadOnlyCollection<object>([new FpAlphaItem { Key = "c", Score = 2 }, "ok"]),
                Imm = [new FpBetaItem { Label = "i", Active = true }, 5],
                Col = new Collection<object>([new FpAlphaItem { Key = "x", Score = 3 }, new FpBetaItem { Label = "y", Active = false }]),
            },
            opts,
            m =>
            {
                Assert.Equal(2, m.RoList!.Count);
                Assert.Equal(9, m.RoList[1]);
                Assert.Equal(2, m.Roc!.Count);
                Assert.Equal("ok", m.Roc[1]);
                Assert.Equal(2, m.Imm.Length);
                Assert.Equal(5, m.Imm[1]);
                Assert.Equal(2, m.Col!.Count);
                Assert.Equal("y", Assert.IsType<FpBetaItem>(m.Col[1]).Label);
            });

        // Namespaced [XmlArrayItem]
        await AssertFullParityAsync(
            new FpNsHeteroArrayContainer
            {
                Bag = [new FpAlphaItem { Key = "ns", Score = 8 }, "str", null],
            },
            opts,
            m =>
            {
                Assert.Equal(3, m.Bag!.Count);
                Assert.Equal("ns", Assert.IsType<FpAlphaItem>(m.Bag[0]).Key);
                Assert.Equal("str", m.Bag[1]);
                Assert.Null(m.Bag[2]);
            });

        // Multi-level jagged NestingLevel = 0 / NestingLevel = 1
        await AssertFullParityAsync(
            new FpJaggedArrayItemContainer
            {
                Matrix =
                [
                    [1, "a", null],
                    [],
                    ["b", 2],
                ],
            },
            opts,
            m =>
            {
                Assert.Equal(3, m.Matrix!.Length);
                Assert.Equal(new object?[] { 1, "a", null }, m.Matrix[0]);
                Assert.Empty(m.Matrix[1]!);
                Assert.Equal(new object?[] { "b", 2 }, m.Matrix[2]);
            });
    }

    [Fact]
    public void ArrayItemRules_FailClosed_NilViolation_UnknownTag_And_NoNilArray()
    {
        var opts = new XmlSerializerOptions();

        // Unregistered runtime type in heterogeneous [XmlArrayItem] fails closed on write
        Assert.Throws<NotSupportedException>(() =>
            XmlSerializer.Serialize(new FpHeteroArrayContainer { Entries = [3.14d] }, opts));

        // xsi:nil="true" on [XmlArrayItem(IsNullable = false)] rejects
        string nilDisallowed = $"<FpHeteroArrayContainer><NonNullableNullSkip><Text xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /></NonNullableNullSkip></FpHeteroArrayContainer>";
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpHeteroArrayContainer>(nilDisallowed, opts));

        // xsi:nil="true" on [XmlArray(IsNullable = false)] rejects
        string nilArrayDisallowed = $"<FpHeteroArrayContainer><NoNilArray xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /></FpHeteroArrayContainer>";
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpHeteroArrayContainer>(nilArrayDisallowed, opts));

        // Unknown item tag skipped under Skip, rejected under Disallow
        string unknownItemXml = "<FpHeteroArrayContainer><Entries><Num>5</Num><Unknown>x</Unknown><Text>hi</Text></Entries></FpHeteroArrayContainer>";
        var skipped = XmlSerializer.Deserialize<FpHeteroArrayContainer>(unknownItemXml, opts);
        Assert.Equal(new object?[] { 5, "hi" }, skipped!.Entries);

        var disallowOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpHeteroArrayContainer>(unknownItemXml, disallowOpts));
    }

    // =========================================================================
    // PILLAR 3: C# Unions (Cross-TFM XmlSerializerContext + .NET 11 C# 15 union)
    // =========================================================================

    [Fact]
    public async Task Union_CrossTfm_Tagged_RootNestedCollectionsDictionaries_And_NilSemantics_FastPathParity()
    {
        var ctx = new FpManualUnionContext();
        var opts = new XmlSerializerOptions { TypeInfoResolver = ctx };

        // Root struct union: object case, scalar case, nullable string case, default(no-case) nil
        await AssertFullParityAsync(
            new FpManualStructUnion(new FpUnionCat { Tag = "t1", Name = "Mittens", Lives = 9 }),
            opts,
            u =>
            {
                Assert.Equal(typeof(FpUnionCat), u.CaseType);
                var cat = Assert.IsType<FpUnionCat>(u.Value);
                Assert.Equal("t1", cat.Tag);
                Assert.Equal("Mittens", cat.Name);
                Assert.Equal(9, cat.Lives);
            });

        await AssertFullParityAsync(
            new FpManualStructUnion(123),
            opts,
            u =>
            {
                Assert.Equal(typeof(int), u.CaseType);
                Assert.Equal(123, Assert.IsType<int>(u.Value));
            });

        // Root nil struct union with nullable string case -> constructs nullable case(null)
        await AssertFullParityAsync(
            new FpManualStructUnion((string?)null),
            opts,
            u =>
            {
                Assert.Equal(typeof(string), u.CaseType);
                Assert.Null(u.Value);
            });

        // Nullable<TUnionStruct> with null -> null
        byte[] nilUnionBytes = Encoding.UTF8.GetBytes($"<PetUnion xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" />");
        Assert.True(ReflectionFastRead.TryDeserializeSpan<FpManualStructUnion?>(nilUnionBytes, opts, null, out FpManualStructUnion? nullableNil));
        Assert.False(nullableNil.HasValue);

        // Strict struct union with NO nullable case: xsi:nil -> default(FpStrictNoNullableStructUnion)
        byte[] strictNilBytes = Encoding.UTF8.GetBytes($"<StrictUnion xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" />");
        Assert.True(ReflectionFastRead.TryDeserializeSpan<FpStrictNoNullableStructUnion>(strictNilBytes, opts, null, out FpStrictNoNullableStructUnion strictNil));
        Assert.Null(strictNil.CaseType);
        Assert.Null(strictNil.Value);

        // Root class union
        await AssertFullParityAsync(
            new FpManualClassUnion(new FpUnionDog { Breed = "Corgi", GoodBoy = true }),
            opts,
            u =>
            {
                Assert.Equal(typeof(FpUnionDog), u.CaseType);
                Assert.Equal("Corgi", Assert.IsType<FpUnionDog>(u.Value).Breed);
            });

        // Full container: nested property, Nullable<T>, List, Array, ImmutableArray, ReadOnlyCollection, Dictionary, FrozenDictionary
        var host = new FpUnionHost
        {
            Main = new FpManualStructUnion(new FpUnionCat { Name = "Luna", Lives = 7 }),
            Optional = new FpManualStructUnion(55),
            ClassUnion = new FpManualClassUnion(new FpUnionDog { Breed = "Beagle", GoodBoy = true }),
            StructList = [new FpManualStructUnion(1), new FpManualStructUnion("two"), new FpManualStructUnion((string?)null)],
            StructArray = [new FpManualStructUnion(new FpUnionDog { Breed = "Pug", GoodBoy = false }), new FpManualStructUnion(9)],
            ImmStructs = [new FpManualStructUnion(10), new FpManualStructUnion("ten")],
            RocStructs = new ReadOnlyCollection<FpManualStructUnion>([new FpManualStructUnion(3)]),
            StructMap = new Dictionary<string, FpManualStructUnion>(StringComparer.Ordinal)
            {
                ["a"] = new FpManualStructUnion(new FpUnionCat { Name = "A", Lives = 1 }),
                ["b"] = new FpManualStructUnion("bee"),
            },
            FrozenStructMap = new Dictionary<string, FpManualStructUnion>(StringComparer.Ordinal)
            {
                ["f1"] = new FpManualStructUnion(42),
            }.ToFrozenDictionary(StringComparer.Ordinal),
            ClassMap = new Dictionary<string, FpManualClassUnion?>(StringComparer.Ordinal)
            {
                ["c1"] = new FpManualClassUnion(new FpUnionCat { Name = "C", Lives = 3 }),
                ["c2"] = null,
            },
        };

        await AssertFullParityAsync(
            host,
            opts,
            h =>
            {
                Assert.Equal("Luna", Assert.IsType<FpUnionCat>(h.Main.Value).Name);
                Assert.Equal(55, h.Optional!.Value.Value);
                Assert.Equal("Beagle", Assert.IsType<FpUnionDog>(h.ClassUnion!.Value).Breed);
                Assert.Equal(3, h.StructList!.Count);
                Assert.Equal(typeof(string), h.StructList[2].CaseType);
                Assert.Null(h.StructList[2].Value);
                Assert.Equal(2, h.StructArray!.Length);
                Assert.Equal(2, h.ImmStructs.Length);
                Assert.Single(h.RocStructs!);
                Assert.Equal("A", Assert.IsType<FpUnionCat>(h.StructMap!["a"].Value).Name);
                Assert.Equal(42, h.FrozenStructMap!["f1"].Value);
                Assert.Equal("C", Assert.IsType<FpUnionCat>(h.ClassMap!["c1"]!.Value).Name);
                Assert.Null(h.ClassMap["c2"]);
            });

        // Root collections and root dictionary of unions
        await AssertFullParityAsync(
            new List<FpManualStructUnion> { new(1), new("hello"), new(new FpUnionCat { Name = "R", Lives = 5 }) },
            opts,
            list =>
            {
                Assert.Equal(3, list.Count);
                Assert.Equal(1, list[0].Value);
                Assert.Equal("hello", list[1].Value);
                Assert.Equal("R", Assert.IsType<FpUnionCat>(list[2].Value).Name);
            });

        await AssertFullParityAsync(
            new Dictionary<string, FpManualStructUnion>(StringComparer.Ordinal) { ["k"] = new(77), ["n"] = new((string?)null) },
            opts,
            dict =>
            {
                Assert.Equal(77, dict["k"].Value);
                Assert.Equal(typeof(string), dict["n"].CaseType);
                Assert.Null(dict["n"].Value);
            });
    }

    [Fact]
    public async Task Union_CrossTfm_DiscriminatorAttribute_XsiType_Custom_And_Disallow_FastPathParity()
    {
        // 1. Custom unqualified discriminator under Disallow
        var customCtx = new FpManualUnionContext(XmlUnionRepresentation.DiscriminatorAttribute, discName: "kind", discNs: "");
        var customOpts = new XmlSerializerOptions
        {
            TypeInfoResolver = customCtx,
            UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
        };
        await AssertFullParityAsync(
            new FpManualStructUnion(new FpUnionCat { Tag = "c", Name = "StrictCat", Lives = 8 }),
            customOpts,
            u =>
            {
                var cat = Assert.IsType<FpUnionCat>(u.Value);
                Assert.Equal("c", cat.Tag);
                Assert.Equal("StrictCat", cat.Name);
            });
        await AssertFullParityAsync(
            new FpManualStructUnion(404),
            customOpts,
            u => Assert.Equal(404, u.Value));

        // 2. xsi:type discriminator (UseXsiTypeDiscriminator = true)
        var xsiCtx = new FpManualUnionContext(XmlUnionRepresentation.DiscriminatorAttribute);
        var xsiOpts = new XmlSerializerOptions
        {
            TypeInfoResolver = xsiCtx,
            UseXsiTypeDiscriminator = true,
            UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
        };
        await AssertFullParityAsync(
            new FpManualStructUnion(new FpUnionDog { Breed = "Husky", GoodBoy = true }),
            xsiOpts,
            u => Assert.Equal("Husky", Assert.IsType<FpUnionDog>(u.Value).Breed));

        // 3. Default stx:type discriminator
        var stxCtx = new FpManualUnionContext(XmlUnionRepresentation.DiscriminatorAttribute);
        var stxOpts = new XmlSerializerOptions { TypeInfoResolver = stxCtx };
        await AssertFullParityAsync(
            new FpManualStructUnion(new FpUnionCat { Name = "Stx", Lives = 4 }),
            stxOpts,
            u => Assert.Equal("Stx", Assert.IsType<FpUnionCat>(u.Value).Name));

        // 4. Unwrapped union: write engages fast path with byte-for-byte parity; read cleanly declines to general engine
        var unwrappedCtx = new FpManualUnionContext(
            XmlUnionRepresentation.Unwrapped,
            classifier: static (candidate, _) => candidate.ChildElements.Any(c => string.Equals(c.LocalName, "Lives", StringComparison.Ordinal)) ? typeof(FpUnionCat) : typeof(FpUnionDog));
        var unwrappedOpts = new XmlSerializerOptions { TypeInfoResolver = unwrappedCtx };
        unwrappedOpts.MakeReadOnly();
        var unwrappedVal = new FpManualStructUnion(new FpUnionCat { Name = "Bare", Lives = 6 });
        await AssertFullParityAsync(unwrappedVal, unwrappedOpts, _ => { }, checkRead: false);
        byte[] unwrappedBytes = SerializeWithGeneralOracle(unwrappedVal, unwrappedOpts);
        Assert.False(ReflectionFastRead.TryDeserializeSpan(unwrappedBytes, typeof(FpManualStructUnion), unwrappedOpts, null, out _));
        var unwrappedBack = XmlSerializer.Deserialize<FpManualStructUnion>(unwrappedBytes, unwrappedOpts);
        Assert.Equal("Bare", Assert.IsType<FpUnionCat>(unwrappedBack.Value).Name);
    }

    [Fact]
    public async Task Union_CrossTfm_CyclicAst_MaxDepth_Errors_And_ImpureCtorPurity()
    {
        var ctx = new FpManualUnionContext();
        var opts = new XmlSerializerOptions { TypeInfoResolver = ctx };

        var expr = new FpManualExprUnion(new FpManualExprAdd
        {
            Left = new FpManualExprUnion(new FpManualExprLit { Val = 10 }),
            Right = new FpManualExprUnion(new FpManualExprAdd
            {
                Left = new FpManualExprUnion(new FpManualExprLit { Val = 20 }),
                Right = new FpManualExprUnion(new FpManualExprLit { Val = 30 }),
            }),
        });

        await AssertFullParityAsync(
            expr,
            opts,
            e =>
            {
                var outerAdd = Assert.IsType<FpManualExprAdd>(e.Value);
                Assert.Equal(10, Assert.IsType<FpManualExprLit>(outerAdd.Left.Value).Val);
                var innerAdd = Assert.IsType<FpManualExprAdd>(outerAdd.Right.Value);
                Assert.Equal(20, Assert.IsType<FpManualExprLit>(innerAdd.Left.Value).Val);
                Assert.Equal(30, Assert.IsType<FpManualExprLit>(innerAdd.Right.Value).Val);
            });

        // MaxDepth enforced on cyclic union read and write
        var shallowOpts = new XmlSerializerOptions { TypeInfoResolver = ctx, MaxDepth = 4 };
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(expr, shallowOpts));
        string deepXml = XmlSerializer.Serialize(expr, opts);
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpManualExprUnion>(deepXml, shallowOpts));

        // Unknown / duplicate / missing union case elements reject cleanly
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpManualStructUnion>("<PetUnion><Unknown>1</Unknown></PetUnion>", opts));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpManualStructUnion>("<PetUnion><Num>1</Num><Num>2</Num></PetUnion>", opts));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpManualStructUnion>("<PetUnion />", opts));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpManualStructUnion>($"<PetUnion><Num xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" /></PetUnion>", opts));

        // Impure union constructor MUST NOT run if later sibling fails parsing (deferred materialization purity)
        FpImpureUnion.CtorCalls = 0;
        byte[] badHostBytes = Encoding.UTF8.GetBytes("<FpImpureUnionHost><Value><Num>7</Num></Value><RequiredAfter>BAD_INT</RequiredAfter></FpImpureUnionHost>");
        opts.MakeReadOnly();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(badHostBytes, typeof(FpImpureUnionHost), opts, null, out _));
        Assert.Equal(0, FpImpureUnion.CtorCalls);

        // Valid impure union engages fast path and runs constructor exactly once
        byte[] goodHostBytes = Encoding.UTF8.GetBytes("<FpImpureUnionHost><Value><Num>7</Num></Value><RequiredAfter>99</RequiredAfter></FpImpureUnionHost>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(goodHostBytes, typeof(FpImpureUnionHost), opts, null, out object? okHostObj));
        Assert.Equal(1, FpImpureUnion.CtorCalls);
        Assert.Equal(7, Assert.IsType<FpImpureUnionHost>(okHostObj).Value.Value);
    }

#if NET11_0_OR_GREATER
    [Fact]
    public async Task Union_Net11_CSharp15Union_BoxingFreeStruct_CyclicAst_And_ImpurePurity_FastPathParity()
    {
        var opts = new XmlSerializerOptions();

        // 1. Native C# 15 public union at root, nested, collections, dictionaries
        await AssertFullParityAsync<FpNet11Pet>(
            new FpNet11Cat { Name = "Whiskers", Lives = 9 },
            opts,
            p => Assert.Equal("Whiskers", Assert.IsType<FpNet11Cat>(p.Value).Name));

        await AssertFullParityAsync<FpNet11Pet>(
            42,
            opts,
            p => Assert.Equal(42, Assert.IsType<int>(p.Value)));

        await AssertFullParityAsync(
            new FpNet11Host
            {
                Primary = new FpNet11Dog { Breed = "Shepherd" },
                Optional = "note",
                Pets = [new FpNet11Cat { Name = "A", Lives = 1 }, 7, (string?)null],
                ByName = new Dictionary<string, FpNet11Pet>(StringComparer.Ordinal) { ["p"] = new FpNet11Dog { Breed = "Lab" } },
            },
            opts,
            h =>
            {
                Assert.Equal("Shepherd", Assert.IsType<FpNet11Dog>(h.Primary.Value).Breed);
                Assert.Equal("note", h.Optional!.Value.Value);
                Assert.Equal(3, h.Pets!.Count);
                Assert.Null(h.Pets[2].Value);
                Assert.Equal("Lab", Assert.IsType<FpNet11Dog>(h.ByName!["p"].Value).Breed);
            });

        // 2. DiscriminatorAttribute C# 15 union (custom unqualified + xsi:type)
        var disallowOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        await AssertFullParityAsync<FpNet11DiscPet>(
            new FpNet11Cat { Name = "Disc", Lives = 3 },
            disallowOpts,
            p => Assert.Equal("Disc", Assert.IsType<FpNet11Cat>(p.Value).Name));

        var xsiOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        await AssertFullParityAsync<FpNet11XsiPet>(
            99,
            xsiOpts,
            p => Assert.Equal(99, Assert.IsType<int>(p.Value)));

        // 3. Cyclic C# 15 union AST + MaxDepth
        FpNet11Expr ast = new FpNet11Add
        {
            Left = new FpNet11Lit { N = 1 },
            Right = new FpNet11Add { Left = new FpNet11Lit { N = 2 }, Right = new FpNet11Lit { N = 3 } },
        };
        await AssertFullParityAsync(
            ast,
            opts,
            e =>
            {
                var a = Assert.IsType<FpNet11Add>(e.Value);
                Assert.Equal(1, Assert.IsType<FpNet11Lit>(a.Left.Value).N);
            });
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(ast, new XmlSerializerOptions { MaxDepth = 4 }));

        // 4. Custom boxing-free [Union] struct exercising zero-boxing JIT compiled struct union writer!
        await AssertFullParityAsync(
            new FpBoxingFreeUnion(314),
            opts,
            u =>
            {
                Assert.True(u.TryGetValue(out int n));
                Assert.Equal(314, n);
            });
        await AssertFullParityAsync(
            new FpBoxingFreeUnion("zero-box"),
            opts,
            u =>
            {
                Assert.True(u.TryGetValue(out string s));
                Assert.Equal("zero-box", s);
            });
        await AssertFullParityAsync(
            new FpBoxingFreeUnion(new FpNet11Cat { Name = "BoxFreeCat", Lives = 5 }),
            opts,
            u =>
            {
                Assert.True(u.TryGetValue(out FpNet11Cat cat));
                Assert.Equal("BoxFreeCat", cat.Name);
            });
        await AssertFullParityAsync(
            default(FpBoxingFreeUnion),
            opts,
            u => Assert.False(u.HasValue));

        // 5. Impure custom [Union] struct preserves deferred single-execution purity on fallback
        FpImpureNet11Union.CtorCalls = 0;
        byte[] trailingJunk = Encoding.UTF8.GetBytes("<FpImpureNet11Union><Int32>5</Int32></FpImpureNet11Union><Trailing/>");
        opts.MakeReadOnly();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(trailingJunk, typeof(FpImpureNet11Union), opts, null, out _));
        Assert.Equal(0, FpImpureNet11Union.CtorCalls);

        byte[] cleanImpure = Encoding.UTF8.GetBytes("<FpImpureNet11Union><Int32>5</Int32></FpImpureNet11Union>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(cleanImpure, typeof(FpImpureNet11Union), opts, null, out object? okImpure));
        Assert.Equal(1, FpImpureNet11Union.CtorCalls);
        Assert.True(((FpImpureNet11Union)okImpure!).TryGetValue(out int v) && v == 5);
    }

    // Regression #3: Non-readonly custom [Union] struct with mutating HasValue/TryGetValue must NEVER mutate caller's in T storage
    [Fact]
    public void ReviewRegression_03_NonReadOnlyCustomStructUnion_DoesNotMutateCallerStorage()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        var local = new FpMutatingStructUnion(42);
        byte[] oracleRoot = SerializeWithGeneralOracle(local, opts);
        string oracleRootXml = Encoding.UTF8.GetString(oracleRoot);
        Assert.Equal(0, local.MutationCount);

        // Warm compiled struct union writer via generic in T overloads (TryWriteRootTyped<T> -> TryEnsureCompiledStructUnionWriter<T>)
        // AND public SerializeToUtf8Bytes + root array (passes genuine in arr[i] ref!)
        FpMutatingStructUnion[] arr = [new FpMutatingStructUnion(42), new FpMutatingStructUnion(99)];
        byte[] oracleArr = SerializeWithGeneralOracle(arr, opts);
        string oracleArrXml = Encoding.UTF8.GetString(oracleArr);
        Assert.Equal(0, arr[0].MutationCount);
        Assert.Equal(0, arr[1].MutationCount);

        for (int iter = 0; iter < 6; iter++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes<FpMutatingStructUnion>(in local, opts, null, out byte[]? fastRootBytes));
            Assert.Equal(oracleRootXml, Encoding.UTF8.GetString(fastRootBytes!));
            Assert.Equal(0, local.MutationCount);

            Assert.True(ReflectionFastWrite.TrySerializeToString<FpMutatingStructUnion>(in local, opts, null, out string? fastRootStr));
            Assert.Equal(oracleRootXml, fastRootStr);
            Assert.Equal(0, local.MutationCount);

            byte[] pubUtf8 = XmlSerializer.SerializeToUtf8Bytes(local, opts);
            Assert.Equal(oracleRootXml, Encoding.UTF8.GetString(pubUtf8));
            Assert.Equal(0, local.MutationCount);

            Assert.True(ReflectionFastWrite.TrySerializeToBytes(arr, typeof(FpMutatingStructUnion[]), opts, null, out byte[]? fastArr));
            Assert.Equal(oracleArrXml, Encoding.UTF8.GetString(fastArr!));
            Assert.Equal(0, arr[0].MutationCount);
            Assert.Equal(0, arr[1].MutationCount);
        }

        // Confirm MutationCount genuinely increments on direct non-readonly call (proving defensive copy protected in local!)
        Assert.True(local.HasValue);
        Assert.Equal(1, local.MutationCount);
    }
#endif

    // =========================================================================
    // Targeted Adversarial Review Regression Tests (#1-#9)
    // =========================================================================

    // Regression #1: Parameterized record / ctor class & struct with ArrayItemRules & nested/init-only Choices across UTF-8 span, deferred, and CoreXmlReader
    [Fact]
    public async Task ReviewRegression_01_ParameterizedTypes_WithChoices_SpanDeferredCoreReader()
    {
        var opts = new XmlSerializerOptions();

        // Parameterized record class with ctor-bound [XmlArrayItem] + nested ChoiceElement + nested ChoiceCollection (+ [XmlChoiceIdentifier])
        await AssertFullParityAsync(
            new FpParamRecordWithArrayItemAndChoices(
                "rec-1",
                [new FpAlphaItem { Key = "k", Score = 5 }, 42, null, "ok"],
                new FpChoiceSingleNoId { Id = "c1", Payload = 99 },
                new FpChoiceCollectionWithArrayId
                {
                    Parts = ["intro", "main"],
                    Kinds = [FpSegmentKind.Lead, FpSegmentKind.Body],
                }),
            opts,
            r =>
            {
                Assert.Equal("rec-1", r.Tag);
                Assert.Equal(4, r.Entries!.Length);
                Assert.Equal("k", Assert.IsType<FpAlphaItem>(r.Entries[0]).Key);
                Assert.Equal(42, Assert.IsType<int>(r.Entries[1]));
                Assert.Null(r.Entries[2]);
                Assert.Equal("ok", Assert.IsType<string>(r.Entries[3]));
                Assert.Equal(99, Assert.IsType<int>(r.SingleChoice.Payload));
                Assert.Equal(new string?[] { "intro", "main" }, r.CollectionChoice.Parts!, StringComparer.Ordinal);
                Assert.Equal(new[] { FpSegmentKind.Lead, FpSegmentKind.Body }, r.CollectionChoice.Kinds);
            });

        // Parameterized readonly record struct with ctor-bound [XmlArrayItem] + struct-owned [XmlChoiceIdentifier]
        await AssertFullParityAsync(
            new FpParamStructWithArrayItemAndChoice(
                [7, "seven"],
                new FpStructOwnerChoice { Endpoint = "struct@rec.io", Kind = FpContactKind.Email }),
            opts,
            s =>
            {
                Assert.Equal(new object?[] { 7, "seven" }, s.Entries);
                Assert.Equal("struct@rec.io", s.StructChoice.Endpoint);
                Assert.Equal(FpContactKind.Email, s.StructChoice.Kind);
            });

        // Parameterized ctor class with unbound setter [XmlArrayItem]
        await AssertFullParityAsync(
            new FpParamCtorUnboundArrayItem("ctor-u")
            {
                Entries = [new FpAlphaItem { Key = "u", Score = 3 }, 12],
            },
            opts,
            c =>
            {
                Assert.Equal("ctor-u", c.Tag);
                Assert.Equal(2, c.Entries!.Length);
                Assert.Equal("u", Assert.IsType<FpAlphaItem>(c.Entries[0]).Key);
                Assert.Equal(12, Assert.IsType<int>(c.Entries[1]));
            });

        // Init-only ChoiceElement + ChoiceCollection + [XmlChoiceIdentifier] under PreserveInitOnlyPropertyDefaults = true
        var initOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };
        await AssertFullParityAsync(
            new FpInitOnlyChoiceDto
            {
                Tag = "init-1",
                Payload = "hello-init",
                Parts = ["first", "second"],
                Kinds = [FpSegmentKind.Lead, FpSegmentKind.Body],
            },
            initOpts,
            d =>
            {
                Assert.Equal("init-1", d.Tag);
                Assert.Equal("hello-init", Assert.IsType<string>(d.Payload));
                Assert.Equal(new string?[] { "first", "second" }, d.Parts!, StringComparer.Ordinal);
                Assert.Equal(new[] { FpSegmentKind.Lead, FpSegmentKind.Body }, d.Kinds);
            });

        // CoreXml metadata contract boundaries: direct choice properties on parameterized contracts are rejected
        // by XmlTypeInfo (XmlTypeInfo.cs:1056) and ReflectionXmlTypeInfoResolver (198, 1202) — verify clean decline/NotSupportedException (never NRE):
        var choiceProp = new XmlPropertyInfo("Payload", typeof(object), static o => ((FpChoiceSingleNoId)o).Payload, set: null)
            .WithChoice([new XmlChoiceBranch("Num", typeof(int)), new XmlChoiceBranch("Text", typeof(string))]);
        Assert.Throws<NotSupportedException>(() =>
            new XmlTypeInfo<FpChoiceSingleNoId>(
                "FpChoiceSingleNoId",
                createObject: null,
                [choiceProp],
                "",
                null, null, null, null, null,
                static args => new FpChoiceSingleNoId { Payload = args[0] },
                [choiceProp],
                [null]));

        // Positional record with direct choice property -> ReflectionXmlTypeInfoResolver rejects parameterized binding
        Assert.Throws<NotSupportedException>(() =>
            XmlSerializer.Deserialize<FpDirectParamRecordWithChoice>(
                "<FpDirectParamRecordWithChoice><Tag>t</Tag><Num>1</Num></FpDirectParamRecordWithChoice>", opts));

        // Parameterized ctor class with direct [XmlChoiceIdentifier] -> fast paths decline cleanly & Deserialize throws NotSupportedException (no NRE)
        byte[] directCtorChoiceBytes = Encoding.UTF8.GetBytes("<FpDirectParamCtorClassWithChoice><Tag>t</Tag><Email>a@b.c</Email></FpDirectParamCtorClassWithChoice>");
        opts.MakeReadOnly();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(directCtorChoiceBytes, typeof(FpDirectParamCtorClassWithChoice), opts, null, out _));
        Assert.False(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(directCtorChoiceBytes, typeof(FpDirectParamCtorClassWithChoice), opts, null, out _));
        using (var ms = new MemoryStream(directCtorChoiceBytes))
        using (CoreXmlReader reader = opts.CreateSerializerReader(ms))
        {
            Assert.False(ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(FpDirectParamCtorClassWithChoice), opts, null, out _));
        }
        Assert.Throws<NotSupportedException>(() =>
            XmlSerializer.Deserialize<FpDirectParamCtorClassWithChoice>(directCtorChoiceBytes, opts));
    }

    // Regression #2: Cyclic recursive C# DiscriminatorAttribute and Unwrapped union AST across Buffer, CoreWriter, Streaming
    [Fact]
    public async Task ReviewRegression_02_CyclicCSharp_DiscriminatorAndUnwrappedUnionAst_BufferCoreWriterStreaming()
    {
        // 1. DiscriminatorAttribute cyclic union: acyclic recursive tree succeeds on Buffer, CoreWriter, Streaming, and Read!
        var discCtx = new FpReviewRegressionUnionContext(XmlUnionRepresentation.DiscriminatorAttribute);
        var discOpts = new XmlSerializerOptions { TypeInfoResolver = discCtx };
        var tree = new FpManualDiscExprUnion(new FpManualDiscExprAdd
        {
            Left = new FpManualDiscExprUnion(new FpManualDiscExprLit { Val = 1 }),
            Right = new FpManualDiscExprUnion(new FpManualDiscExprAdd
            {
                Left = new FpManualDiscExprUnion(new FpManualDiscExprLit { Val = 2 }),
                Right = new FpManualDiscExprUnion(new FpManualDiscExprLit { Val = 3 }),
            }),
        });
        await AssertFullParityAsync(
            tree,
            discOpts,
            e =>
            {
                var outer = Assert.IsType<FpManualDiscExprAdd>(e.Value);
                Assert.Equal(1, Assert.IsType<FpManualDiscExprLit>(outer.Left.Value).Val);
                var inner = Assert.IsType<FpManualDiscExprAdd>(outer.Right.Value);
                Assert.Equal(2, Assert.IsType<FpManualDiscExprLit>(inner.Left.Value).Val);
                Assert.Equal(3, Assert.IsType<FpManualDiscExprLit>(inner.Right.Value).Val);
            });

        // Real reference cycle MUST still throw XmlProcessingException on Buffer, CoreWriter, and PipeWriter streaming!
        var cyclicAdd = new FpManualDiscExprAdd
        {
            Right = new FpManualDiscExprUnion(new FpManualDiscExprLit { Val = 9 }),
        };
        cyclicAdd.Left = new FpManualDiscExprUnion(cyclicAdd);
        var cyclicRoot = new FpManualDiscExprUnion(cyclicAdd);

        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(cyclicRoot, discOpts));
        Assert.Throws<XmlProcessingException>(() =>
        {
            using var ms = new MemoryStream();
            using CoreXmlWriter writer = discOpts.CreateCandidateWriter(ms);
            ReflectionFastWrite.TrySerializeToCoreWriter(writer, cyclicRoot, typeof(FpManualDiscExprUnion), discOpts, null);
        });
        await Assert.ThrowsAsync<XmlProcessingException>(async () =>
        {
            var pipe = new Pipe();
            await XmlSerializer.SerializeAsync(pipe.Writer, cyclicRoot, discOpts);
        });

        // 2. Unwrapped cyclic union: acyclic tree succeeds on Buffer, CoreWriter, Streaming; real cycle throws!
        var unwrappedCtx = new FpReviewRegressionUnionContext(
            XmlUnionRepresentation.Unwrapped,
            exprClassifier: static (candidate, _) =>
                candidate.ChildElements.Any(c => string.Equals(c.LocalName, "Val", StringComparison.Ordinal))
                    ? typeof(FpManualDiscExprLit)
                    : typeof(FpManualDiscExprAdd));
        var unwrappedOpts = new XmlSerializerOptions { TypeInfoResolver = unwrappedCtx };
        await AssertFullParityAsync(tree, unwrappedOpts, _ => { }, checkRead: false);
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(cyclicRoot, unwrappedOpts));
    }

    // Regression #4: Regular [XmlArray(IsNullable = false)] int[]? serialized 6+ times (warmed compiled writer & CoreWriter) with Items = null
    [Fact]
    public async Task ReviewRegression_04_RegularNonNullableArray_WarmedCompiledAndCoreWriter_OmitsNull()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        var withNull = new FpRegularNonNullableArrayDto { Label = "empty", Items = null };
        var withItems = new FpRegularNonNullableArrayDto { Label = "full", Items = [1, 2, 3] };

        byte[] oracleNull = SerializeWithGeneralOracle(withNull, opts);
        string expectedNullXml = Encoding.UTF8.GetString(oracleNull);
        Assert.Equal("<FpRegularNonNullableArrayDto><Label>empty</Label></FpRegularNonNullableArrayDto>", expectedNullXml);

        // Warm 6+ times across Bytes, String, CoreWriter, and Streaming
        for (int iter = 0; iter < 6; iter++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(withNull, typeof(FpRegularNonNullableArrayDto), opts, null, out byte[]? fastBytes));
            Assert.Equal(expectedNullXml, Encoding.UTF8.GetString(fastBytes!));

            byte[] cwBytes = SerializeWithCoreWriterFastPath(withNull, typeof(FpRegularNonNullableArrayDto), opts);
            Assert.Equal(expectedNullXml, Encoding.UTF8.GetString(cwBytes));
        }

        await AssertFullParityAsync(withNull, opts, m => { Assert.Equal("empty", m.Label); Assert.Null(m.Items); });
        await AssertFullParityAsync(withItems, opts, m => { Assert.Equal("full", m.Label); Assert.Equal([1, 2, 3], m.Items!); });
    }

    // Regression #5: Generic & non-generic Deserialize xsi:nil="true" on class & struct C# unions with nullable case matches general oracle
    [Fact]
    public void ReviewRegression_05_GenericAndNonGeneric_NilUnion_ClassAndStruct_MatchesGeneralOracle()
    {
        var ctx = new FpReviewRegressionUnionContext();
        var opts = new XmlSerializerOptions { TypeInfoResolver = ctx };
        opts.MakeReadOnly();

        // Class C# union with nullable case: general oracle (XmlSerializer.Read.cs:376) returns null on xsi:nil="true"
        string classNilXml = $"<ClassNullableUnion xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" />";
        byte[] classNilBytes = Encoding.UTF8.GetBytes(classNilXml);

        object? oracleClassNil;
        using (var oracleMs = new MemoryStream(classNilBytes))
            oracleClassNil = XmlSerializer.Deserialize(oracleMs, typeof(FpClassUnionWithNullableCase), opts);
        Assert.Null(oracleClassNil);

        Assert.Null(XmlSerializer.Deserialize<FpClassUnionWithNullableCase>(classNilXml, opts));
        Assert.Null(XmlSerializer.Deserialize(classNilXml, typeof(FpClassUnionWithNullableCase), opts));

        Assert.True(ReflectionFastRead.TryDeserializeSpan<FpClassUnionWithNullableCase>(classNilBytes, opts, null, out FpClassUnionWithNullableCase? fastGenClass));
        Assert.Null(fastGenClass);

        Assert.True(ReflectionFastRead.TryDeserializeSpan(classNilBytes, typeof(FpClassUnionWithNullableCase), opts, null, out object? fastNonGenClass));
        Assert.Null(fastNonGenClass);

        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(classNilBytes, typeof(FpClassUnionWithNullableCase), opts, null, out object? fastDefClass));
        Assert.Null(fastDefClass);

        using (var ms = new MemoryStream(classNilBytes))
        using (CoreXmlReader reader = opts.CreateSerializerReader(ms))
        {
            Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(FpClassUnionWithNullableCase), opts, null, out object? fastCrClass));
            Assert.Null(fastCrClass);
        }

        // Struct C# union with nullable case: BOTH generic and non-generic return FirstNullableCase(null) matching general oracle!
        var structCtx = new FpManualUnionContext();
        var structOpts = new XmlSerializerOptions { TypeInfoResolver = structCtx };
        structOpts.MakeReadOnly();
        string structNilXml = $"<PetUnion xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\" />";
        byte[] structNilBytes = Encoding.UTF8.GetBytes(structNilXml);

        var genStruct = XmlSerializer.Deserialize<FpManualStructUnion>(structNilXml, structOpts);
        Assert.Equal(typeof(string), genStruct.CaseType);
        Assert.Null(genStruct.Value);

        Assert.True(ReflectionFastRead.TryDeserializeSpan<FpManualStructUnion>(structNilBytes, structOpts, null, out FpManualStructUnion fastGenStruct));
        Assert.Equal(typeof(string), fastGenStruct.CaseType);
        Assert.Null(fastGenStruct.Value);

        Assert.True(ReflectionFastRead.TryDeserializeSpan(structNilBytes, typeof(FpManualStructUnion), structOpts, null, out object? fastNonGenStruct));
        Assert.Equal(typeof(string), Assert.IsType<FpManualStructUnion>(fastNonGenStruct).CaseType);
    }

    // Regression #6: PropertyNameCaseInsensitive for C# unions (FastXmlReader + CoreXmlReader) + cross-options cache isolation
    [Fact]
    public void ReviewRegression_06_UnionCaseInsensitive_And_CrossOptionsCacheIsolation()
    {
        // 1. Tagged C# union with case-variant tag on FastXmlReader, deferred, and CoreXmlReader
        var taggedCtx = new FpManualUnionContext();
        var taggedCiOpts = new XmlSerializerOptions { TypeInfoResolver = taggedCtx, PropertyNameCaseInsensitive = true };
        taggedCiOpts.MakeReadOnly();

        byte[] taggedCiBytes = Encoding.UTF8.GetBytes("<PetUnion><cAt><nAmE>CaseCat</nAmE><lIvEs>4</lIvEs></cAt></PetUnion>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(taggedCiBytes, typeof(FpManualStructUnion), taggedCiOpts, null, out object? fastTagObj));
        Assert.Equal("CaseCat", Assert.IsType<FpUnionCat>(Assert.IsType<FpManualStructUnion>(fastTagObj).Value).Name);

        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(taggedCiBytes, typeof(FpManualStructUnion), taggedCiOpts, null, out object? defTagObj));
        Assert.Equal("CaseCat", Assert.IsType<FpUnionCat>(Assert.IsType<FpManualStructUnion>(defTagObj).Value).Name);

        using (var ms = new MemoryStream(taggedCiBytes))
        using (CoreXmlReader reader = taggedCiOpts.CreateSerializerReader(ms))
        {
            Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(FpManualStructUnion), taggedCiOpts, null, out object? crTagObj));
            Assert.Equal("CaseCat", Assert.IsType<FpUnionCat>(Assert.IsType<FpManualStructUnion>(crTagObj).Value).Name);
        }

        // 2. DiscriminatorAttribute C# union with case-variant token on FastXmlReader, deferred, and CoreXmlReader
        var discCtx = new FpManualUnionContext(XmlUnionRepresentation.DiscriminatorAttribute, discName: "kind", discNs: "");
        var discCiOpts = new XmlSerializerOptions { TypeInfoResolver = discCtx, PropertyNameCaseInsensitive = true };
        discCiOpts.MakeReadOnly();

        byte[] discCiBytes = Encoding.UTF8.GetBytes("<PetUnion kind=\"cAt\"><nAmE>DiscCaseCat</nAmE><lIvEs>5</lIvEs></PetUnion>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(discCiBytes, typeof(FpManualStructUnion), discCiOpts, null, out object? fastDiscObj));
        Assert.Equal("DiscCaseCat", Assert.IsType<FpUnionCat>(Assert.IsType<FpManualStructUnion>(fastDiscObj).Value).Name);

        using (var ms = new MemoryStream(discCiBytes))
        using (CoreXmlReader reader = discCiOpts.CreateSerializerReader(ms))
        {
            Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(FpManualStructUnion), discCiOpts, null, out object? crDiscObj));
            Assert.Equal("DiscCaseCat", Assert.IsType<FpUnionCat>(Assert.IsType<FpManualStructUnion>(crDiscObj).Value).Name);
        }

        // 3. Cross-options cache isolation: PropertyNameCaseInsensitive = false followed by true on ambiguous-CI wrapper & List<Union>
        var ambCtx = new FpReviewRegressionUnionContext();
        var csOpts = new XmlSerializerOptions { TypeInfoResolver = ambCtx, PropertyNameCaseInsensitive = false };
        var ciOpts = new XmlSerializerOptions { TypeInfoResolver = ambCtx, PropertyNameCaseInsensitive = true };
        csOpts.MakeReadOnly();
        ciOpts.MakeReadOnly();

        byte[] wrapperXml = Encoding.UTF8.GetBytes("<FpAmbiguousCiWrapper><Value><Item>7</Item></Value></FpAmbiguousCiWrapper>");
        byte[] listXml = Encoding.UTF8.GetBytes("<List><Item><Item>7</Item></Item><Item><item>hi</item></Item></List>");

        // Case-sensitive succeeds on fast path
        Assert.True(ReflectionFastRead.TryDeserializeSpan(wrapperXml, typeof(FpAmbiguousCiWrapper), csOpts, null, out object? csWrap));
        Assert.Equal(7, Assert.IsType<FpAmbiguousCiWrapper>(csWrap).Value.Value);
        Assert.True(ReflectionFastRead.TryDeserializeSpan(listXml, typeof(List<FpAmbiguousCiUnion>), csOpts, null, out object? csList));
        Assert.Equal(2, Assert.IsType<List<FpAmbiguousCiUnion>>(csList).Count);

        // Case-insensitive MUST NOT reuse cached csOpts plan; fast path declines & Deserialize throws InvalidOperationException
        Assert.False(ReflectionFastRead.TryDeserializeSpan(wrapperXml, typeof(FpAmbiguousCiWrapper), ciOpts, null, out _));
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<FpAmbiguousCiWrapper>(wrapperXml, ciOpts));

        Assert.False(ReflectionFastRead.TryDeserializeSpan(listXml, typeof(List<FpAmbiguousCiUnion>), ciOpts, null, out _));
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<List<FpAmbiguousCiUnion>>(listXml, ciOpts));
    }

    // Regression #7: [XmlArrayItem(typeof(Dog))] with UseCollectionPropertyNameAsItemName=true in namespace,
    // and [XmlArrayItem(typeof(int[]))] / [XmlArrayItem(typeof(List<int>))] without explicit ElementName
    [Fact]
    public async Task ReviewRegression_07_ArrayItem_FallbackNamespace_And_DefaultElementNames()
    {
        var propNameOpts = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true };
        await AssertFullParityAsync(
            new FpNsUsePropArrayItemDto
            {
                Animals = [new FpUnionDog { Breed = "Collie", GoodBoy = true }],
            },
            propNameOpts,
            m =>
            {
                Assert.Single(m.Animals!);
                var dog = Assert.IsType<FpUnionDog>(m.Animals![0]);
                Assert.Equal("Collie", dog.Breed);
                Assert.True(dog.GoodBoy);
            });

        var defaultOpts = new XmlSerializerOptions();
        await AssertFullParityAsync(
            new FpDefaultNameArrayItemDto
            {
                Shapes = [new[] { 1, 2 }, new List<int> { 3, 4, 5 }],
            },
            defaultOpts,
            m =>
            {
                Assert.Equal(2, m.Shapes!.Length);
                Assert.Equal([1, 2], Assert.IsType<int[]>(m.Shapes[0]));
                Assert.Equal([3, 4, 5], Assert.IsType<List<int>>(m.Shapes[1]));
            });
    }

    // Regression #8: [XmlArrayItem] collection with explicit namespace inside polymorphic synthetic prefix scope on PipeWriter streaming
    [Fact]
    public async Task ReviewRegression_08_ArrayItem_ExplicitNamespace_InsidePolymorphicScope_StreamingParity()
    {
        var ns = new XmlSerializerNamespaces();
        ns.Add("p", "urn:fp:poly");
        var opts = new XmlSerializerOptions { Namespaces = ns };
        opts.MakeReadOnly();

        FpPolyArrBase value = new FpPolyArrDerived
        {
            Title = "Scoped",
            Entries = [new FpAlphaItem { Key = "k", Score = 11 }],
        };

        byte[] oracleBytes = SerializeWithGeneralOracle(value, opts);
        string oracleXml = Encoding.UTF8.GetString(oracleBytes);

        // Buffer & string public serialization match general oracle byte-for-byte
        Assert.Equal(oracleXml, XmlSerializer.Serialize(value, opts));

        // PipeWriter streaming matches general oracle byte-for-byte (declining cleanly when synthetic prefix collision exists)
        var pipe = new Pipe();
        Task writeTask = XmlSerializer.SerializeAsync(pipe.Writer, value, opts).ContinueWith(t =>
        {
            pipe.Writer.Complete(t.Exception?.GetBaseException());
            t.GetAwaiter().GetResult();
        }, TaskScheduler.Default);
        var ms = new MemoryStream();
        while (true)
        {
            ReadResult rr = await pipe.Reader.ReadAsync();
            foreach (ReadOnlyMemory<byte> seg in rr.Buffer)
                ms.Write(seg.Span);
            pipe.Reader.AdvanceTo(rr.Buffer.End);
            if (rr.IsCompleted) break;
        }
        await writeTask;
        Assert.Equal(oracleXml, Encoding.UTF8.GetString(ms.ToArray()));
    }

    // Regression #9: C# DiscriminatorAttribute union with polymorphic base case, self-referential [XmlArrayItem] List<object> cycle,
    // and WhenWritingDefault value-type single choice property
    [Fact]
    public async Task ReviewRegression_09_PolyCaseDiscUnion_SelfRefArrayItemCycle_And_WhenWritingDefaultChoice()
    {
        // 1. C# DiscriminatorAttribute union with polymorphic base case (nested discriminator active):
        //    read declines cleanly & matches general oracle
        var regCtx = new FpReviewRegressionUnionContext();
        var regOpts = new XmlSerializerOptions { TypeInfoResolver = regCtx, UseXsiTypeDiscriminator = true };
        regOpts.MakeReadOnly();
        byte[] polyUnionXml = Encoding.UTF8.GetBytes("<PolyCaseUnion kind=\"Poly\"><BaseName>base</BaseName></PolyCaseUnion>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(polyUnionXml, typeof(FpDiscUnionWithPolyCase), regOpts, null, out _));
        var polyBack = XmlSerializer.Deserialize<FpDiscUnionWithPolyCase>(polyUnionXml, regOpts);
        Assert.Equal("base", Assert.IsType<FpPolyCaseBase>(polyBack.Value).BaseName);

        // 2. Self-referential [XmlArrayItem] List<object> cycle engages fast path and throws XmlProcessingException on Buffer, CoreWriter, and Streaming!
        var defaultOpts = new XmlSerializerOptions();
        defaultOpts.MakeReadOnly();
        var selfList = new List<object>();
        selfList.Add(selfList);
        var cycleHolder = new FpSelfRefArrayItemHolder { Nodes = selfList };

        Assert.Throws<XmlProcessingException>(() =>
            ReflectionFastWrite.TrySerializeToBytes(cycleHolder, typeof(FpSelfRefArrayItemHolder), defaultOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() =>
        {
            using var ms = new MemoryStream();
            using CoreXmlWriter writer = defaultOpts.CreateCandidateWriter(ms);
            ReflectionFastWrite.TrySerializeToCoreWriter(writer, cycleHolder, typeof(FpSelfRefArrayItemHolder), defaultOpts, null);
        });
        Assert.True(ReflectionFastWrite.TryGetStreamingPlan(cycleHolder, typeof(FpSelfRefArrayItemHolder), defaultOpts, null, out _));
        await Assert.ThrowsAsync<XmlProcessingException>(async () =>
        {
            var pipe = new Pipe();
            await XmlSerializer.SerializeAsync(pipe.Writer, cycleHolder, defaultOpts);
        });

        // 3. WhenWritingDefault value-type single choice property: 0 is omitted, 7 is written (Buffer, CoreWriter, Streaming)
        var ignoreDefaultOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        await AssertFullParityAsync(
            new FpValueTypeSingleChoiceDto { Tag = "zero", Count = 0 },
            ignoreDefaultOpts,
            m => { Assert.Equal("zero", m.Tag); Assert.Equal(0, m.Count); });
        Assert.DoesNotContain("<Count>", XmlSerializer.Serialize(new FpValueTypeSingleChoiceDto { Tag = "zero", Count = 0 }, ignoreDefaultOpts), StringComparison.Ordinal);

        await AssertFullParityAsync(
            new FpValueTypeSingleChoiceDto { Tag = "seven", Count = 7 },
            ignoreDefaultOpts,
            m => { Assert.Equal("seven", m.Tag); Assert.Equal(7, m.Count); });
    }
}
