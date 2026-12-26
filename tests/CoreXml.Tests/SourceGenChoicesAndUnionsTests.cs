using System.Buffers;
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
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

// =============================================================================
// Pillar 1: Source-Generated Choice Models ([XmlElement(typeof(...))], [XmlChoiceIdentifier])
// =============================================================================

public enum SgChoiceKind
{
    Phone,
    Email,
    [XmlEnum("fax-num")]
    Fax,
}

public enum SgValueChoiceKind
{
    Alpha,
    Beta,
}

public sealed class SgChoiceCredit
{
    [XmlAttribute("last4")]
    public string Last4 { get; set; } = string.Empty;
    public decimal Limit { get; set; }
}

public sealed class SgChoiceDebit
{
    public string Routing { get; set; } = string.Empty;
    public int PinRetries { get; set; }
}

[StructLayout(LayoutKind.Auto)]
public struct SgChoicePoint : IEquatable<SgChoicePoint>
{
    public int X { get; set; }
    public int Y { get; set; }

    public bool Equals(SgChoicePoint other) => X == other.X && Y == other.Y;
    public override bool Equals(object? obj) => obj is SgChoicePoint o && Equals(o);
    public override int GetHashCode() => HashCode.Combine(X, Y);
}

public sealed class SgChoiceSingleNoId
{
    public string Id { get; set; } = string.Empty;

    [XmlElement("Credit", typeof(SgChoiceCredit))]
    [XmlElement("Debit", typeof(SgChoiceDebit))]
    [XmlElement("Amount", typeof(int))]
    [XmlElement("Note", typeof(string))]
    [XmlElement("Point", typeof(SgChoicePoint))]
    public object? Payload { get; set; }
}

[XmlRoot("SgNsChoice", Namespace = "urn:sg:choice")]
public sealed class SgNsChoiceSingle
{
    [XmlElement("Code", Namespace = "urn:sg:choice")]
    public string Code { get; set; } = string.Empty;

    [XmlElement("ValStr", typeof(string), Namespace = "urn:sg:choice")]
    [XmlElement("ValInt", typeof(int), Namespace = "urn:sg:choice")]
    [XmlElement("ValCredit", typeof(SgChoiceCredit), Namespace = "urn:sg:choice")]
    public object? Value { get; set; }
}

public sealed class SgChoiceWithPropId
{
    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlElement("fax-num", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public string? Endpoint { get; set; }

    public SgChoiceKind Kind { get; set; }
}

public sealed class SgChoiceWithFieldId
{
    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlElement("fax-num", typeof(string))]
    [XmlChoiceIdentifier(nameof(KindField))]
    public string? Endpoint { get; set; }

    public SgChoiceKind KindField;
}

[StructLayout(LayoutKind.Auto)]
public struct SgStructOwnerChoice : IEquatable<SgStructOwnerChoice>
{
    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public string? Endpoint { get; set; }

    public SgChoiceKind Kind { get; set; }

    public bool Equals(SgStructOwnerChoice other) =>
        string.Equals(Endpoint, other.Endpoint, StringComparison.Ordinal) && Kind == other.Kind;
    public override bool Equals(object? obj) => obj is SgStructOwnerChoice o && Equals(o);
    public override int GetHashCode() => HashCode.Combine(Endpoint, Kind);
}

[StructLayout(LayoutKind.Auto)]
public struct SgMutatingStructChoice
{
    private SgValueChoiceKind _kind;
    public int GetterMutations;

    [XmlElement("Alpha", typeof(int))]
    [XmlElement("Beta", typeof(int))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public int Value { get; set; }

    public SgValueChoiceKind Kind
    {
        get
        {
            GetterMutations++;
            return _kind;
        }
        set => _kind = value;
    }
}

public sealed class SgValueTypeSingleChoice
{
    [XmlElement("Alpha", typeof(int))]
    [XmlElement("Beta", typeof(int))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public int Number { get; set; }

    public SgValueChoiceKind Kind { get; set; }
}

public sealed class SgChoiceWhenReadingModel
{
    public string Tag { get; set; } = string.Empty;

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    [XmlElement("Credit", typeof(SgChoiceCredit))]
    [XmlElement("Amount", typeof(int))]
    public object? WriteOnlyChoice { get; set; }
}

public sealed class SgChoiceCollectionModel
{
    public string Title { get; set; } = string.Empty;

    [XmlElement("Credit", typeof(SgChoiceCredit))]
    [XmlElement("Debit", typeof(SgChoiceDebit))]
    [XmlElement("Num", typeof(int))]
    [XmlElement("Note", typeof(string))]
    public object?[]? Items { get; set; }

    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlElement("fax-num", typeof(string))]
    [XmlChoiceIdentifier(nameof(ContactKinds))]
    public List<string?>? Contacts { get; set; }

    public List<SgChoiceKind>? ContactKinds { get; set; }

    [XmlElement("Alpha", typeof(string))]
    [XmlElement("Beta", typeof(string))]
    [XmlChoiceIdentifier(nameof(TagKinds))]
    public string[]? Tags { get; set; }

    public SgValueChoiceKind[]? TagKinds { get; set; }
}

public sealed class SgChoiceReadOnlyListModel
{
    [XmlElement("Credit", typeof(SgChoiceCredit))]
    [XmlElement("Num", typeof(int))]
    public IReadOnlyList<object>? Entries { get; set; }
}

public sealed class SgChoiceRecursiveNode
{
    [XmlElement("Leaf", typeof(int))]
    [XmlElement("Branch", typeof(SgChoiceRecursiveNode))]
    public object? Next { get; set; }
}

public sealed class SgChoiceStructPendingBranch
{
    public List<SgChoicePoint>? Points { get; set; }
    public int Tail { get; set; }
}

public sealed class SgChoiceWithPendingBufferBranch
{
    [XmlElement("Pts", typeof(SgChoiceStructPendingBranch))]
    [XmlElement("Num", typeof(int))]
    public object? Data { get; set; }

    public int Check { get; set; }
}

public sealed class SgImpureChoiceModel
{
    public static int CtorCalls;
    public static void Reset() => CtorCalls = 0;

    public SgImpureChoiceModel() => CtorCalls++;

    [XmlElement("Num", typeof(int))]
    [XmlElement("Note", typeof(string))]
    public object? Payload { get; set; }

    public int Count { get; set; }
}

public sealed class SgInitOnlyChoiceModel
{
    [XmlElement("Credit", typeof(SgChoiceCredit))]
    [XmlElement("Num", typeof(int))]
    public object? Payload { get; init; }

    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public string? Endpoint { get; init; }

    public SgChoiceKind Kind { get; init; }
}

public sealed class SgUnlistedChoicePayload
{
    public int X { get; set; }
}

// Review regressions (Items 2, 3, 4, 5, 6, 7, 8, 10, 11)
public enum SgPointChoiceKind { Origin, Target }

public sealed class SgNonNullableStructSingleChoice
{
    [XmlElement("Origin", typeof(SgChoicePoint))]
    [XmlElement("Target", typeof(SgChoicePoint))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public SgChoicePoint Point { get; set; }

    public SgPointChoiceKind Kind { get; set; }
}

public sealed class SgExplicitDefaultStructChoice
{
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    [XmlElement("Origin", typeof(SgChoicePoint))]
    [XmlElement("Target", typeof(SgChoicePoint))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public SgChoicePoint Point { get; set; }

    public SgPointChoiceKind Kind { get; set; }
}

public sealed class SgExpandedNameSingleChoice
{
    [XmlElement("Alpha", typeof(XmlExpandedName))]
    [XmlElement("Beta", typeof(XmlExpandedName))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public XmlExpandedName? Target { get; set; }

    public SgValueChoiceKind Kind { get; set; }
}

public class SgChoiceBaseItem { public int V { get; set; } }
public sealed class SgChoiceDerivedA : SgChoiceBaseItem { public string A { get; set; } = string.Empty; }
public sealed class SgChoiceDerivedB : SgChoiceBaseItem { public int B { get; set; } }

public sealed class SgInitOnlyInterleavedChoiceHost
{
    public string Tag { get; init; } = string.Empty;

    [XmlElement("Extra", IsUnwrapped = true)]
    public List<SgChoiceCredit>? Extras { get; init; }

    [XmlElement("Num", typeof(int))]
    [XmlElement("Note", typeof(string))]
    public List<object>? Mixed { get; init; }

    [XmlElement("DA", typeof(SgChoiceDerivedA))]
    [XmlElement("DB", typeof(SgChoiceDerivedB))]
    public List<SgChoiceBaseItem>? Typed { get; init; }
}

public sealed class SgChoiceModelColBranchHost
{
    [XmlElement("Group", typeof(List<SgChoiceCredit>))]
    [XmlElement("Pts", typeof(List<SgChoicePoint>))]
    [XmlElement("Num", typeof(int))]
    public List<object>? Entries { get; set; }
}

[StructLayout(LayoutKind.Auto)]
public readonly struct SgReadOnlyStructPrivatePropChoice : IEquatable<SgReadOnlyStructPrivatePropChoice>
{
    public SgReadOnlyStructPrivatePropChoice(string? endpoint, SgChoiceKind kind)
    {
        Endpoint = endpoint;
        Kind = kind;
    }

    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public string? Endpoint { get; init; }

    private SgChoiceKind Kind { get; init; }

    public SgChoiceKind PeekKind() => Kind;
    public bool Equals(SgReadOnlyStructPrivatePropChoice other) =>
        string.Equals(Endpoint, other.Endpoint, StringComparison.Ordinal) && Kind == other.Kind;
    public override bool Equals(object? obj) => obj is SgReadOnlyStructPrivatePropChoice o && Equals(o);
    public override int GetHashCode() => HashCode.Combine(Endpoint, Kind);
}

[StructLayout(LayoutKind.Auto)]
public struct SgStructPrivatePropChoice : IEquatable<SgStructPrivatePropChoice>
{
    public SgStructPrivatePropChoice(string? endpoint, SgChoiceKind kind)
    {
        Endpoint = endpoint;
        Kind = kind;
    }

    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public string? Endpoint { get; set; }

    private SgChoiceKind Kind { get; set; }

    public readonly SgChoiceKind PeekKind() => Kind;
    public readonly bool Equals(SgStructPrivatePropChoice other) =>
        string.Equals(Endpoint, other.Endpoint, StringComparison.Ordinal) && Kind == other.Kind;
    public override readonly bool Equals(object? obj) => obj is SgStructPrivatePropChoice o && Equals(o);
    public override readonly int GetHashCode() => HashCode.Combine(Endpoint, Kind);
}

[StructLayout(LayoutKind.Auto)]
public struct SgStructPrivateFieldChoice : IEquatable<SgStructPrivateFieldChoice>
{
    private SgChoiceKind _kind;

    public SgStructPrivateFieldChoice(string? endpoint, SgChoiceKind kind)
    {
        Endpoint = endpoint;
        _kind = kind;
    }

    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlChoiceIdentifier(nameof(_kind))]
    public string? Endpoint { get; set; }

    public readonly SgChoiceKind PeekKind() => _kind;
    public readonly bool Equals(SgStructPrivateFieldChoice other) =>
        string.Equals(Endpoint, other.Endpoint, StringComparison.Ordinal) && _kind == other._kind;
    public override readonly bool Equals(object? obj) => obj is SgStructPrivateFieldChoice o && Equals(o);
    public override readonly int GetHashCode() => HashCode.Combine(Endpoint, _kind);
}

[StructLayout(LayoutKind.Auto)]
public struct SgStructPrivatePropColChoice
{
    public SgStructPrivatePropColChoice(List<string>? contacts, List<SgChoiceKind>? kinds)
    {
        Contacts = contacts;
        Kinds = kinds;
    }

    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kinds))]
    public List<string>? Contacts { get; set; }

    private List<SgChoiceKind>? Kinds { get; set; }
    public readonly List<SgChoiceKind>? PeekKinds() => Kinds;
}

[XmlDerivedType(typeof(SgPipePolyCycleLeaf), "l")]
public class SgPipePolyCycleNode
{
    public SgPipePolyCycleNode? Next { get; set; }
}

public sealed class SgPipePolyCycleLeaf : SgPipePolyCycleNode
{
    public int LeafVal { get; set; }
}

public sealed class SgSingleChoiceWithListPipeHost
{
    public List<string>? Tags { get; set; }

    [XmlElement("Credit", typeof(SgChoiceCredit))]
    [XmlElement("Note", typeof(string))]
    [XmlElement("Num", typeof(int))]
    public object? Payload { get; set; }
}

public sealed class SgSingleChoicePolyCyclePipeHost
{
    public List<string>? Tags { get; set; }

    [XmlElement("Node", typeof(SgPipePolyCycleNode))]
    [XmlElement("Num", typeof(int))]
    public object? Payload { get; set; }
}

public sealed class SgIncludedChoiceAndArrayFieldsHost
{
    [XmlIncludeMember]
    [XmlElement("Credit", typeof(SgChoiceCredit))]
    [XmlElement("Amount", typeof(int))]
    public object? ChoiceField;

    [XmlIncludeMember]
    [XmlArray("Items", IsNullable = false)]
    [XmlArrayItem("Alpha", typeof(SgArrAlpha))]
    [XmlArrayItem("Num", typeof(int))]
    public object?[]? ArrayField;
}

[XmlRoot("NsStruct", Namespace = "urn:sg:nsstruct")]
[StructLayout(LayoutKind.Auto)]
public struct SgNsStruct : IEquatable<SgNsStruct>
{
    public int V { get; set; }
    public readonly bool Equals(SgNsStruct other) => V == other.V;
    public override readonly bool Equals(object? obj) => obj is SgNsStruct o && Equals(o);
    public override readonly int GetHashCode() => V.GetHashCode();
}

[XmlRoot("SgUntypedNsHost", Namespace = "urn:outer")]
public sealed class SgUntypedNsFallbackArrayHost
{
    [XmlArray("Items", Namespace = "urn:outer")]
    [XmlArrayItem(Namespace = "urn:items")]
    [XmlArrayItem("A", typeof(SgArrAlpha))]
    public object?[]? Items { get; set; }
}

// =============================================================================
// Pillar 2: Source-Generated Heterogeneous [XmlArrayItem(typeof(...))] Models
// =============================================================================

public enum SgArrBadge { Low, High }

public sealed class SgArrAlpha
{
    [XmlAttribute("k")]
    public string Key { get; set; } = string.Empty;
    public int Score { get; set; }
}

public sealed class SgArrBeta
{
    public string Label { get; set; } = string.Empty;
    public bool Active { get; set; }
}

public sealed class SgArrPendingBufItem
{
    public List<SgChoicePoint>? Points { get; set; }
    public int Check { get; set; }
}

public sealed class SgHeteroArrayEnvelope
{
    [XmlArray("Entries")]
    [XmlArrayItem("Alpha", typeof(SgArrAlpha))]
    [XmlArrayItem("Beta", typeof(SgArrBeta))]
    [XmlArrayItem("Num", typeof(int))]
    [XmlArrayItem("Text", typeof(string), IsNullable = true)]
    [XmlArrayItem("Badge", typeof(SgArrBadge))]
    [XmlArrayItem("Pt", typeof(SgChoicePoint))]
    public object?[]? Entries { get; set; }

    [XmlArray("ListItems")]
    [XmlArrayItem("Alpha", typeof(SgArrAlpha))]
    [XmlArrayItem("Beta", typeof(SgArrBeta))]
    [XmlArrayItem("Text", typeof(string), IsNullable = true)]
    public List<object?>? ListItems { get; set; }

    [XmlArray("ImmItems")]
    [XmlArrayItem("Beta", typeof(SgArrBeta))]
    [XmlArrayItem("Num", typeof(int))]
    public ImmutableArray<object> ImmItems { get; set; } = ImmutableArray<object>.Empty;

    [XmlArray("SkipNulls")]
    [XmlArrayItem("Text", typeof(string), IsNullable = false)]
    [XmlArrayItem("Num", typeof(int), IsNullable = false)]
    public object?[]? SkipNulls { get; set; }

    [XmlArray("NoNilArr", IsNullable = false)]
    [XmlArrayItem("Val", typeof(int))]
    public int[]? NoNilArr { get; set; }
}

[XmlRoot("SgNsHetero", Namespace = "urn:sg:arr")]
public sealed class SgNsHeteroEnvelope
{
    [XmlArray("Bag", Namespace = "urn:sg:arr")]
    [XmlArrayItem("A", typeof(SgArrAlpha), Namespace = "urn:sg:arr:a")]
    [XmlArrayItem("T", typeof(string), Namespace = "urn:sg:arr:t", IsNullable = true)]
    public List<object?>? Bag { get; set; }

    [XmlArray("FallbackItems", Namespace = "urn:sg:arr")]
    [XmlArrayItem(IsNullable = false)]
    public List<string?>? FallbackItems { get; set; }
}

public sealed class SgJaggedArrayEnvelope
{
    [XmlArray("Matrix")]
    [XmlArrayItem("Row", NestingLevel = 0)]
    [XmlArrayItem("N", typeof(int), NestingLevel = 1, IsNullable = false)]
    [XmlArrayItem("S", typeof(string), NestingLevel = 1, IsNullable = true)]
    public object?[][]? Matrix { get; set; }

    [XmlArray("Cube")]
    [XmlArrayItem("Plane", NestingLevel = 0)]
    [XmlArrayItem("Row", NestingLevel = 1)]
    [XmlArrayItem("Cell", typeof(int), NestingLevel = 2)]
    public int[][][]? Cube { get; set; }
}

public sealed class SgArrayPendingBufHost
{
    [XmlArray("Items")]
    [XmlArrayItem("Buf", typeof(SgArrPendingBufItem))]
    [XmlArrayItem("Num", typeof(int))]
    public List<object>? Items { get; set; }
}

public sealed class SgSelfCycleArrayHost
{
    [XmlArray("Nodes")]
    [XmlArrayItem("Sub", typeof(List<object>), NestingLevel = 0)]
    [XmlArrayItem("Num", typeof(int), NestingLevel = 1)]
    public List<object>? Nodes { get; set; }
}

public sealed class SgNestedPipeVarHost
{
    public Dictionary<string, Dictionary<string, SgChoiceSingleNoId>>? NestedChoiceMap { get; set; }
    public Dictionary<string, List<SgHeteroArrayEnvelope>>? DictOfArrayHosts { get; set; }
}

// =============================================================================
// Pillar 3: C# 15 [Union] / [XmlUnion] Models (net11.0+)
// =============================================================================

#if NET11_0_OR_GREATER
public sealed class SgUnionCat
{
    [XmlAttribute("tag")]
    public string? Tag { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Lives { get; set; }
}

public sealed class SgUnionDog
{
    public string Breed { get; set; } = string.Empty;
    public bool GoodBoy { get; set; }
}

public sealed class SgUnionStructBufPayload
{
    public List<SgChoicePoint>? Points { get; set; }
    public int Marker { get; set; }
}

public union SgPetUnion(SgUnionCat, SgUnionDog, int, string?);

public union SgNoNullCaseUnion(int, SgUnionCat);

[XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute)]
public union SgDefaultDiscPetUnion(SgUnionCat, SgUnionDog, int);

[XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute, DiscriminatorAttributeName = "kind", DiscriminatorNamespace = "urn:sg:udisc")]
public union SgCustomNsDiscPetUnion(SgUnionCat, SgUnionDog, string);

[XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute, DiscriminatorAttributeName = "case", DiscriminatorNamespace = "")]
public union SgCustomLocalDiscPetUnion(SgUnionCat, SgUnionDog, int);

[XmlUnion(Representation = XmlUnionRepresentation.Unwrapped, TypeClassifier = typeof(XmlUnionStructuralClassifier))]
public union SgUnwrappedPetUnion(SgUnionCat, SgUnionDog);

public sealed class SgExprLit { public int N { get; set; } }
public sealed class SgExprAdd { public SgTaggedExprUnion Left { get; set; } public SgTaggedExprUnion Right { get; set; } }
public union SgTaggedExprUnion(SgExprLit, SgExprAdd);

public sealed class SgDiscExprLit { public int N { get; set; } }
public sealed class SgDiscExprAdd { public SgDiscExprUnion Left { get; set; } public SgDiscExprUnion Right { get; set; } }

[XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute, DiscriminatorAttributeName = "op", DiscriminatorNamespace = "")]
public union SgDiscExprUnion(SgDiscExprLit, SgDiscExprAdd);

// Class-based [Union] (reference type union with cycle tracking)
[Union]
public sealed class SgClassUnion : IUnion
{
    public SgClassUnion(SgUnionCat cat) => Value = cat;
    public SgClassUnion(SgUnionDog dog) => Value = dog;
    public object? Value { get; }
}

// Boxing-free readonly [Union] struct with scalar cases for 0-byte allocation proof
[Union]
[StructLayout(LayoutKind.Auto)]
public readonly struct SgZeroAllocTaggedUnion : IEquatable<SgZeroAllocTaggedUnion>
{
    private readonly byte _tag;
    private readonly int _i;
    private readonly long _l;

    public SgZeroAllocTaggedUnion(int value) { _tag = 1; _i = value; _l = 0; }
    public SgZeroAllocTaggedUnion(long value) { _tag = 2; _i = 0; _l = value; }

    public bool HasValue => _tag != 0;
    public object? Value => _tag switch { 1 => _i, 2 => _l, _ => null };
    public bool TryGetValue(out int value) { if (_tag == 1) { value = _i; return true; } value = default; return false; }
    public bool TryGetValue(out long value) { if (_tag == 2) { value = _l; return true; } value = default; return false; }

    public bool Equals(SgZeroAllocTaggedUnion other) => _tag == other._tag && _i == other._i && _l == other._l;
    public override bool Equals(object? obj) => obj is SgZeroAllocTaggedUnion o && Equals(o);
    public override int GetHashCode() => HashCode.Combine(_tag, _i, _l);
}

[Union]
[XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute, DiscriminatorAttributeName = "t", DiscriminatorNamespace = "")]
[StructLayout(LayoutKind.Auto)]
public readonly struct SgZeroAllocDiscUnion : IEquatable<SgZeroAllocDiscUnion>
{
    private readonly byte _tag;
    private readonly int _i;
    private readonly long _l;

    public SgZeroAllocDiscUnion(int value) { _tag = 1; _i = value; _l = 0; }
    public SgZeroAllocDiscUnion(long value) { _tag = 2; _i = 0; _l = value; }

    public bool HasValue => _tag != 0;
    public object? Value => _tag switch { 1 => _i, 2 => _l, _ => null };
    public bool TryGetValue(out int value) { if (_tag == 1) { value = _i; return true; } value = default; return false; }
    public bool TryGetValue(out long value) { if (_tag == 2) { value = _l; return true; } value = default; return false; }

    public bool Equals(SgZeroAllocDiscUnion other) => _tag == other._tag && _i == other._i && _l == other._l;
    public override bool Equals(object? obj) => obj is SgZeroAllocDiscUnion o && Equals(o);
    public override int GetHashCode() => HashCode.Combine(_tag, _i, _l);
}

// Non-readonly mutating [Union] struct to verify defensive copy (caller's storage is NEVER mutated!)
[Union]
[StructLayout(LayoutKind.Auto)]
public struct SgMutatingUnionStruct
{
    private byte _tag;
    private int _val;
    public int MutationCount;

    public SgMutatingUnionStruct(int value) { _tag = 1; _val = value; MutationCount = 0; }
    public bool HasValue { get { MutationCount++; return _tag != 0; } }
    public object? Value => _tag == 1 ? _val : null;
    public bool TryGetValue(out int value) { MutationCount++; if (_tag == 1) { value = _val; return true; } value = default; return false; }
}

// Impure union ctor for single-execution deferred fallback purity test
[Union]
[StructLayout(LayoutKind.Auto)]
public readonly struct SgImpureUnionStruct
{
    public static int CtorCalls;
    public static void Reset() => CtorCalls = 0;

    private readonly byte _tag;
    private readonly int _val;

    public SgImpureUnionStruct(int value) { CtorCalls++; _tag = 1; _val = value; }
    public bool HasValue => _tag != 0;
    public object? Value => _tag == 1 ? _val : null;
    public bool TryGetValue(out int value) { if (_tag == 1) { value = _val; return true; } value = default; return false; }
}

// CI collision union (cases whose XML names collide under case-insensitive comparison)
[XmlRoot("alpha")] public sealed class SgUnionCiLower { public int V { get; set; } }
[XmlRoot("ALPHA")] public sealed class SgUnionCiUpper { public int V { get; set; } }
public union SgUnionCiCollision(SgUnionCiLower, SgUnionCiUpper);

public sealed class SgUnionCiWrapper
{
    public SgUnionCiCollision Item { get; set; }
}

// Polymorphic base case in DiscriminatorAttribute union (must decline cleanly!)
[XmlDerivedType(typeof(SgUnionPolyDerived), "d")]
public class SgUnionPolyBase { public string Name { get; set; } = string.Empty; }
public sealed class SgUnionPolyDerived : SgUnionPolyBase { public int Extra { get; set; } }

[XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute)]
public union SgUnionWithPolyCase(SgUnionPolyBase, int);

// Union with PendingBuffer-backed struct-pending case (for leak-free Dispose test)
public union SgUnionWithPendingBufCase(SgUnionStructBufPayload, int);

public sealed class SgUnionEnvelopeHost
{
    public SgPetUnion Primary { get; set; }
    public SgPetUnion? Optional { get; set; }
    public SgClassUnion? ClassVal { get; set; }
    public SgPetUnion[]? PetArray { get; set; }
    public List<SgPetUnion>? PetList { get; set; }
    public IReadOnlyList<SgPetUnion>? RoPets { get; set; }
    public ReadOnlyCollection<SgPetUnion>? RocPets { get; set; }
    public ImmutableArray<SgPetUnion> ImmPets { get; set; } = ImmutableArray<SgPetUnion>.Empty;

    [XmlElement("FlatPet", IsUnwrapped = true)]
    public List<SgPetUnion>? UnwrappedPets { get; set; }

    public Dictionary<string, SgPetUnion>? PetDict { get; set; }
    public FrozenDictionary<string, SgPetUnion>? FrozenPetDict { get; set; }

    [XmlArray("HeteroWithUnion")]
    [XmlArrayItem("Pet", typeof(SgPetUnion))]
    [XmlArrayItem("Num", typeof(int))]
    public List<object>? HeteroWithUnion { get; set; }
}

public sealed class SgDummyUnionClassifierFactory : XmlUnionTypeClassifierFactory
{
    public override bool CanClassify(XmlUnionClassifierContext context) => false;
    public override XmlUnionTypeClassifier CreateClassifier(XmlUnionClassifierContext context) =>
        throw new NotSupportedException();
}

[XmlRoot("NsPet", Namespace = "urn:sg:nspet")]
public union SgNsPetUnion(SgUnionCat, int);

[XmlRoot("NsCaseBody", Namespace = "urn:sg:case")]
public sealed class SgNsUnionCaseWithCollections
{
    [XmlArray("Matrix", Namespace = "urn:sg:case")]
    [XmlArrayItem("Row", Namespace = "urn:sg:case", NestingLevel = 0)]
    [XmlArrayItem("N", typeof(int), Namespace = "urn:sg:case", NestingLevel = 1)]
    public int[][]? Matrix { get; set; }

    [XmlElement("Nums", typeof(List<int>), Namespace = "urn:sg:case")]
    [XmlElement("Tag", typeof(string), Namespace = "urn:sg:case")]
    public object? ChoiceCol { get; set; }
}

[XmlRoot("NsDiscWrap", Namespace = "urn:sg:wrap")]
[XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute, DiscriminatorAttributeName = "k", DiscriminatorNamespace = "urn:sg:case")]
public union SgCrossNsDiscColUnion(SgNsUnionCaseWithCollections, int);
#endif

// =============================================================================
// Source-Generated Contexts (Default + Metadata parity)
// =============================================================================

[XmlSerializable(typeof(SgChoiceSingleNoId))]
[XmlSerializable(typeof(SgNsChoiceSingle))]
[XmlSerializable(typeof(SgChoiceWithPropId))]
[XmlSerializable(typeof(SgChoiceWithFieldId))]
[XmlSerializable(typeof(SgStructOwnerChoice))]
[XmlSerializable(typeof(SgStructOwnerChoice?))]
[XmlSerializable(typeof(SgMutatingStructChoice))]
[XmlSerializable(typeof(SgValueTypeSingleChoice))]
[XmlSerializable(typeof(SgChoiceWhenReadingModel))]
[XmlSerializable(typeof(SgChoiceCollectionModel))]
[XmlSerializable(typeof(SgChoiceReadOnlyListModel))]
[XmlSerializable(typeof(SgChoiceRecursiveNode))]
[XmlSerializable(typeof(SgChoiceWithPendingBufferBranch))]
[XmlSerializable(typeof(SgImpureChoiceModel))]
[XmlSerializable(typeof(SgHeteroArrayEnvelope))]
[XmlSerializable(typeof(SgNsHeteroEnvelope))]
[XmlSerializable(typeof(SgJaggedArrayEnvelope))]
[XmlSerializable(typeof(SgArrayPendingBufHost))]
[XmlSerializable(typeof(SgSelfCycleArrayHost))]
[XmlSerializable(typeof(SgNestedPipeVarHost))]
[XmlSerializable(typeof(SgNonNullableStructSingleChoice))]
[XmlSerializable(typeof(SgExplicitDefaultStructChoice))]
[XmlSerializable(typeof(SgExpandedNameSingleChoice))]
[XmlSerializable(typeof(SgChoiceModelColBranchHost))]
[XmlSerializable(typeof(SgStructPrivatePropChoice))]
[XmlSerializable(typeof(SgStructPrivateFieldChoice))]
[XmlSerializable(typeof(SgStructPrivatePropColChoice))]
[XmlSerializable(typeof(SgSingleChoiceWithListPipeHost))]
[XmlSerializable(typeof(SgSingleChoicePolyCyclePipeHost))]
[XmlSerializable(typeof(SgIncludedChoiceAndArrayFieldsHost))]
[XmlSerializable(typeof(SgNsStruct))]
[XmlSerializable(typeof(SgNsStruct?))]
[XmlSerializable(typeof(SgUntypedNsFallbackArrayHost))]
#if NET11_0_OR_GREATER
[XmlSerializable(typeof(SgNsPetUnion))]
[XmlSerializable(typeof(SgNsPetUnion?))]
[XmlSerializable(typeof(SgCrossNsDiscColUnion))]
[XmlSerializable(typeof(SgPetUnion))]
[XmlSerializable(typeof(SgPetUnion?))]
[XmlSerializable(typeof(SgNoNullCaseUnion))]
[XmlSerializable(typeof(SgDefaultDiscPetUnion))]
[XmlSerializable(typeof(SgCustomNsDiscPetUnion))]
[XmlSerializable(typeof(SgCustomLocalDiscPetUnion))]
[XmlSerializable(typeof(SgUnwrappedPetUnion))]
[XmlSerializable(typeof(SgTaggedExprUnion))]
[XmlSerializable(typeof(SgDiscExprUnion))]
[XmlSerializable(typeof(SgClassUnion))]
[XmlSerializable(typeof(SgZeroAllocTaggedUnion))]
[XmlSerializable(typeof(SgZeroAllocTaggedUnion?))]
[XmlSerializable(typeof(SgZeroAllocDiscUnion))]
[XmlSerializable(typeof(SgMutatingUnionStruct))]
[XmlSerializable(typeof(SgImpureUnionStruct))]
[XmlSerializable(typeof(SgUnionCiCollision))]
[XmlSerializable(typeof(SgUnionCiWrapper))]
[XmlSerializable(typeof(List<SgUnionCiCollision>))]
[XmlSerializable(typeof(SgUnionWithPolyCase))]
[XmlSerializable(typeof(SgUnionWithPendingBufCase))]
[XmlSerializable(typeof(SgUnionEnvelopeHost))]
[XmlSerializable(typeof(List<SgPetUnion>))]
[XmlSerializable(typeof(Dictionary<string, SgPetUnion>))]
#endif
public partial class SgChoicesAndUnionsDefaultContext : XmlSerializerContext;

#pragma warning disable CXML2051 // Explicitly verifies Metadata-mode parity alongside Default fast path.
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(SgChoiceSingleNoId))]
[XmlSerializable(typeof(SgNsChoiceSingle))]
[XmlSerializable(typeof(SgChoiceWithPropId))]
[XmlSerializable(typeof(SgChoiceWithFieldId))]
[XmlSerializable(typeof(SgStructOwnerChoice))]
[XmlSerializable(typeof(SgValueTypeSingleChoice))]
[XmlSerializable(typeof(SgChoiceWhenReadingModel))]
[XmlSerializable(typeof(SgChoiceCollectionModel))]
[XmlSerializable(typeof(SgChoiceReadOnlyListModel))]
[XmlSerializable(typeof(SgChoiceRecursiveNode))]
[XmlSerializable(typeof(SgHeteroArrayEnvelope))]
[XmlSerializable(typeof(SgNsHeteroEnvelope))]
[XmlSerializable(typeof(SgJaggedArrayEnvelope))]
[XmlSerializable(typeof(SgNonNullableStructSingleChoice))]
[XmlSerializable(typeof(SgExplicitDefaultStructChoice))]
[XmlSerializable(typeof(SgExpandedNameSingleChoice))]
[XmlSerializable(typeof(SgChoiceModelColBranchHost))]
[XmlSerializable(typeof(SgStructPrivatePropChoice))]
[XmlSerializable(typeof(SgStructPrivateFieldChoice))]
[XmlSerializable(typeof(SgStructPrivatePropColChoice))]
[XmlSerializable(typeof(SgSingleChoiceWithListPipeHost))]
[XmlSerializable(typeof(SgSingleChoicePolyCyclePipeHost))]
[XmlSerializable(typeof(SgIncludedChoiceAndArrayFieldsHost))]
[XmlSerializable(typeof(SgNsStruct))]
[XmlSerializable(typeof(SgUntypedNsFallbackArrayHost))]
#if NET11_0_OR_GREATER
[XmlSerializable(typeof(SgNsPetUnion))]
[XmlSerializable(typeof(SgCrossNsDiscColUnion))]
[XmlSerializable(typeof(SgPetUnion))]
[XmlSerializable(typeof(SgNoNullCaseUnion))]
[XmlSerializable(typeof(SgDefaultDiscPetUnion))]
[XmlSerializable(typeof(SgCustomNsDiscPetUnion))]
[XmlSerializable(typeof(SgCustomLocalDiscPetUnion))]
[XmlSerializable(typeof(SgUnwrappedPetUnion))]
[XmlSerializable(typeof(SgTaggedExprUnion))]
[XmlSerializable(typeof(SgDiscExprUnion))]
[XmlSerializable(typeof(SgClassUnion))]
[XmlSerializable(typeof(SgZeroAllocTaggedUnion))]
[XmlSerializable(typeof(SgZeroAllocDiscUnion))]
[XmlSerializable(typeof(SgUnionEnvelopeHost))]
[XmlSerializable(typeof(List<SgPetUnion>))]
[XmlSerializable(typeof(Dictionary<string, SgPetUnion>))]
#endif
public partial class SgChoicesAndUnionsMetadataContext : XmlSerializerContext;
#pragma warning restore CXML2051

[XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]
[XmlSerializable(typeof(SgInitOnlyChoiceModel))]
[XmlSerializable(typeof(SgInitOnlyInterleavedChoiceHost))]
[XmlSerializable(typeof(SgReadOnlyStructPrivatePropChoice))]
public partial class SgInitOnlyChoiceContext : XmlSerializerContext;

#pragma warning disable CXML2051
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata, PreserveInitOnlyPropertyDefaults = true)]
[XmlSerializable(typeof(SgInitOnlyInterleavedChoiceHost))]
[XmlSerializable(typeof(SgReadOnlyStructPrivatePropChoice))]
public partial class SgInitOnlyChoiceMetadataContext : XmlSerializerContext;
#pragma warning restore CXML2051

// =============================================================================
// Tests
// =============================================================================

public sealed class SourceGenChoicesAndUnionsTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    private static byte[] SerializeWithCoreWriter<T>(XmlSerializerContext ctx, T value, bool expectFastPath = true)
    {
        using var ms = new MemoryStream();
        using (CoreXmlWriter w = ctx.Options.CreateCandidateWriter(ms))
        {
            bool hit = ctx.TrySerialize(typeof(T), value, w);
            Assert.Equal(expectFastPath, hit);
            if (!hit)
                S.Serialize(w, value, ctx);
        }
        return ms.ToArray();
    }

    private static T? DeserializeWithCoreReader<T>(XmlSerializerContext ctx, byte[] utf8, bool expectFastPath = true)
    {
        using var sr = new StringReader(Encoding.UTF8.GetString(utf8));
        using CoreXmlReader r = ctx.Options.CreateReader(sr);
        r.MoveToContent();
        bool hit = ctx.TryDeserialize(typeof(T), r, out object? obj);
        Assert.Equal(expectFastPath, hit);
        return hit ? (T?)obj : S.Deserialize<T>(utf8.AsSpan(), ctx);
    }

    private static async Task<byte[]> SerializeWithPipeAsync<T>(XmlSerializerContext ctx, T value, bool expectFastPath = true)
    {
        var pipe = new Pipe();
        bool hit = ctx.TrySerializeAsync(typeof(T), value, pipe.Writer, CancellationToken.None, out Task? task);
        Assert.Equal(expectFastPath, hit);
        if (hit)
        {
            Assert.NotNull(task);
            await task!;
        }
        else
        {
            await S.SerializeAsync(pipe.Writer, value, ctx);
        }
        await pipe.Writer.CompleteAsync();
        using var ms = new MemoryStream();
        await pipe.Reader.CopyToAsync(ms);
        await pipe.Reader.CompleteAsync();
        return ms.ToArray();
    }

    private static async Task<byte[]> VerifyFullFastPathWriteParityAsync<T>(
        T value,
        XmlSerializerContext fastCtx,
        XmlSerializerContext? metaCtx,
        bool expectPipeFastPath = true,
        bool expectCoreWriterFastPath = true)
    {
        byte[] reflBytes = S.SerializeToUtf8Bytes(value, fastCtx.Options);
        string reflXml = Encoding.UTF8.GetString(reflBytes);

        // 1. byte[]
        Assert.True(fastCtx.TrySerialize(typeof(T), value, out byte[]? fastBytes), $"TrySerialize(byte[]) declined for {typeof(T)}");
        Assert.Equal(reflXml, Encoding.UTF8.GetString(fastBytes!));

        // 2. IBufferWriter<byte>
        var bw = new ArrayBufferWriter<byte>(256);
        Assert.True(fastCtx.TrySerialize(typeof(T), value, bw), $"TrySerialize(IBufferWriter) declined for {typeof(T)}");
        Assert.Equal(reflXml, Encoding.UTF8.GetString(bw.WrittenSpan));

        // 3. Stream
        using (var ms = new MemoryStream())
        {
            Assert.True(fastCtx.TrySerialize(typeof(T), value, ms), $"TrySerialize(Stream) declined for {typeof(T)}");
            Assert.Equal(reflXml, Encoding.UTF8.GetString(ms.ToArray()));
        }

        // 4. string
        Assert.True(fastCtx.TrySerializeToString(typeof(T), value, out string? fastStr), $"TrySerializeToString declined for {typeof(T)}");
        Assert.Equal(reflXml, fastStr);

        // 5. CoreXmlWriter
        if (!fastCtx.Options.WriteIndented)
        {
            byte[] cwBytes = SerializeWithCoreWriter(fastCtx, value, expectCoreWriterFastPath);
            Assert.Equal(reflXml, Encoding.UTF8.GetString(cwBytes));
        }

        // 6. PipeWriter (small-pipe path declines WriteIndented by design)
        byte[] pipeBytes = await SerializeWithPipeAsync(fastCtx, value, expectPipeFastPath && !fastCtx.Options.WriteIndented);
        Assert.Equal(reflXml, Encoding.UTF8.GetString(pipeBytes));

        // 7. GenerationMode.Metadata parity
        if (metaCtx is not null)
        {
            Assert.Equal(reflXml, S.Serialize(value, metaCtx));
        }

        return reflBytes;
    }

    // =========================================================================
    // Pillar 1: Choice Properties Tests
    // =========================================================================

    [Fact]
    public async Task Pillar1_Choices_DirectFastPath_Single_Collection_StructOwner_And_Parity()
    {
        var defCtx = SgChoicesAndUnionsDefaultContext.Default;
        var metaCtx = SgChoicesAndUnionsMetadataContext.Default;

        // 1. Single-value choice without identifier across nested object, scalar, string, struct, and null
        var singleCases = new[]
        {
            new SgChoiceSingleNoId { Id = "c1", Payload = new SgChoiceCredit { Last4 = "4242", Limit = 5000.50m } },
            new SgChoiceSingleNoId { Id = "c2", Payload = new SgChoiceDebit { Routing = "021000021", PinRetries = 3 } },
            new SgChoiceSingleNoId { Id = "c3", Payload = 99 },
            new SgChoiceSingleNoId { Id = "c4", Payload = "hello <xml>" },
            new SgChoiceSingleNoId { Id = "c5", Payload = new SgChoicePoint { X = 7, Y = -9 } },
            new SgChoiceSingleNoId { Id = "c6", Payload = null },
        };
        foreach (var sample in singleCases)
        {
            byte[] utf8 = await VerifyFullFastPathWriteParityAsync(sample, defCtx, metaCtx);
            Assert.True(defCtx.TryDeserialize(typeof(SgChoiceSingleNoId), utf8, out object? fastObj));
            var back = Assert.IsType<SgChoiceSingleNoId>(fastObj);
            var coreBack = DeserializeWithCoreReader<SgChoiceSingleNoId>(defCtx, utf8);
            Assert.NotNull(coreBack);
            Assert.Equal(sample.Id, back.Id);
            Assert.Equal(sample.Id, coreBack!.Id);
            Assert.Equal(Encoding.UTF8.GetString(utf8), S.Serialize(back, defCtx));
            Assert.Equal(Encoding.UTF8.GetString(utf8), S.Serialize(coreBack, defCtx));
        }

        // 2. Namespaced choice
        var nsSample = new SgNsChoiceSingle { Code = "N1", Value = new SgChoiceCredit { Last4 = "1111", Limit = 100m } };
        byte[] nsBytes = await VerifyFullFastPathWriteParityAsync(nsSample, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgNsChoiceSingle), nsBytes, out object? nsObj));
        var nsBack = Assert.IsType<SgNsChoiceSingle>(nsObj);
        Assert.Equal("1111", Assert.IsType<SgChoiceCredit>(nsBack.Value).Last4);
        Assert.Equal("1111", Assert.IsType<SgChoiceCredit>(DeserializeWithCoreReader<SgNsChoiceSingle>(defCtx, nsBytes)!.Value).Last4);

        // 3. [XmlChoiceIdentifier] on property & field targets + class & struct owners
        var propId = new SgChoiceWithPropId { Endpoint = "555-0100", Kind = SgChoiceKind.Fax };
        byte[] propBytes = await VerifyFullFastPathWriteParityAsync(propId, defCtx, metaCtx);
        Assert.DoesNotContain("Kind", Encoding.UTF8.GetString(propBytes), StringComparison.Ordinal);
        Assert.True(defCtx.TryDeserialize(typeof(SgChoiceWithPropId), propBytes, out object? propBackObj));
        var propBack = Assert.IsType<SgChoiceWithPropId>(propBackObj);
        Assert.Equal("555-0100", propBack.Endpoint);
        Assert.Equal(SgChoiceKind.Fax, propBack.Kind);
        var propCore = DeserializeWithCoreReader<SgChoiceWithPropId>(defCtx, propBytes)!;
        Assert.Equal(SgChoiceKind.Fax, propCore.Kind);

        var fieldId = new SgChoiceWithFieldId { Endpoint = "user@example.test", KindField = SgChoiceKind.Email };
        byte[] fieldBytes = await VerifyFullFastPathWriteParityAsync(fieldId, defCtx, metaCtx);
        Assert.DoesNotContain("KindField", Encoding.UTF8.GetString(fieldBytes), StringComparison.Ordinal);
        Assert.True(defCtx.TryDeserialize(typeof(SgChoiceWithFieldId), fieldBytes, out object? fieldBackObj));
        var fieldBack = Assert.IsType<SgChoiceWithFieldId>(fieldBackObj);
        Assert.Equal("user@example.test", fieldBack.Endpoint);
        Assert.Equal(SgChoiceKind.Email, fieldBack.KindField);
        Assert.Equal(SgChoiceKind.Email, DeserializeWithCoreReader<SgChoiceWithFieldId>(defCtx, fieldBytes)!.KindField);

        // Struct owner with [XmlChoiceIdentifier] (zero copy-mutation + IXmlTypedFastPath<TStruct>)
        Assert.IsAssignableFrom<IXmlTypedFastPath<SgStructOwnerChoice>>(defCtx);
        Assert.IsAssignableFrom<IXmlTypedFastPath<SgStructOwnerChoice?>>(defCtx);
        var structChoice = new SgStructOwnerChoice { Endpoint = "a@b.c", Kind = SgChoiceKind.Email };
        byte[] stBytes = await VerifyFullFastPathWriteParityAsync(structChoice, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgStructOwnerChoice), stBytes, out object? stBackObj));
        Assert.Equal(structChoice, Assert.IsType<SgStructOwnerChoice>(stBackObj));
        Assert.Equal(structChoice, DeserializeWithCoreReader<SgStructOwnerChoice>(defCtx, stBytes));
        Assert.Equal(structChoice, S.Deserialize<SgStructOwnerChoice>(stBytes.AsSpan(), defCtx));

        // Non-readonly struct owner with mutating [XmlChoiceIdentifier] getter MUST NOT mutate caller's struct!
        var mutChoice = new SgMutatingStructChoice { Value = 42, Kind = SgValueChoiceKind.Beta };
        byte[] mutBytes = S.SerializeToUtf8Bytes(mutChoice, defCtx);
        Assert.Equal(0, mutChoice.GetterMutations);
        Assert.Equal(S.Serialize(mutChoice), Encoding.UTF8.GetString(mutBytes));
        Assert.Equal(0, mutChoice.GetterMutations);

        // 4. Collection choices (object[] without id, List<string?> + List<enum>, string[] + enum[], IReadOnlyList<object>)
        var colChoice = new SgChoiceCollectionModel
        {
            Title = "batch",
            Items = [new SgChoiceCredit { Last4 = "9999", Limit = 10m }, 7, "msg", new SgChoiceDebit { Routing = "123", PinRetries = 2 }],
            Contacts = ["555", null, "a@b"],
            ContactKinds = [SgChoiceKind.Phone, SgChoiceKind.Fax, SgChoiceKind.Email],
            Tags = ["x", "y"],
            TagKinds = [SgValueChoiceKind.Beta, SgValueChoiceKind.Alpha],
        };
        byte[] colBytes = await VerifyFullFastPathWriteParityAsync(colChoice, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgChoiceCollectionModel), colBytes, out object? colObj));
        var colBack = Assert.IsType<SgChoiceCollectionModel>(colObj);
        var colCore = DeserializeWithCoreReader<SgChoiceCollectionModel>(defCtx, colBytes)!;
        foreach (var actual in new[] { colBack, colCore })
        {
            Assert.Equal("batch", actual.Title);
            Assert.NotNull(actual.Items);
            Assert.Equal(4, actual.Items!.Length);
            Assert.Equal("9999", Assert.IsType<SgChoiceCredit>(actual.Items[0]).Last4);
            Assert.Equal(7, Assert.IsType<int>(actual.Items[1]));
            Assert.Equal("msg", Assert.IsType<string>(actual.Items[2]));
            Assert.Equal("123", Assert.IsType<SgChoiceDebit>(actual.Items[3]).Routing);
            Assert.Equal(["555", null, "a@b"], actual.Contacts);
            Assert.Equal([SgChoiceKind.Phone, SgChoiceKind.Fax, SgChoiceKind.Email], actual.ContactKinds);
            Assert.Equal(["x", "y"], actual.Tags!);
            Assert.Equal([SgValueChoiceKind.Beta, SgValueChoiceKind.Alpha], actual.TagKinds!);
        }

        var roChoice = new SgChoiceReadOnlyListModel { Entries = [new SgChoiceCredit { Last4 = "0001", Limit = 5m }, 12] };
        byte[] roBytes = await VerifyFullFastPathWriteParityAsync(roChoice, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgChoiceReadOnlyListModel), roBytes, out object? roObj));
        Assert.Equal(2, Assert.IsType<SgChoiceReadOnlyListModel>(roObj).Entries!.Count);
        Assert.Equal(2, DeserializeWithCoreReader<SgChoiceReadOnlyListModel>(defCtx, roBytes)!.Entries!.Count);

        // 5. PreserveInitOnlyPropertyDefaults = true with init-only choice + init-only [XmlChoiceIdentifier] engages fast path!
        var initChoiceCtx = SgInitOnlyChoiceContext.Default;
        var initChoice = new SgInitOnlyChoiceModel
        {
            Payload = new SgChoiceCredit { Last4 = "7777", Limit = 25m },
            Endpoint = "tel:1",
            Kind = SgChoiceKind.Phone,
        };
        byte[] initChoiceBytes = await VerifyFullFastPathWriteParityAsync(initChoice, initChoiceCtx, null);
        Assert.True(initChoiceCtx.TryDeserialize(typeof(SgInitOnlyChoiceModel), initChoiceBytes, out object? initChoiceObj));
        var initChoiceBack = Assert.IsType<SgInitOnlyChoiceModel>(initChoiceObj);
        Assert.Equal("7777", Assert.IsType<SgChoiceCredit>(initChoiceBack.Payload).Last4);
        Assert.Equal("tel:1", initChoiceBack.Endpoint);
        Assert.Equal(SgChoiceKind.Phone, initChoiceBack.Kind);
        var initChoiceCore = DeserializeWithCoreReader<SgInitOnlyChoiceModel>(initChoiceCtx, initChoiceBytes)!;
        Assert.Equal("7777", Assert.IsType<SgChoiceCredit>(initChoiceCore.Payload).Last4);
        Assert.Equal(SgChoiceKind.Phone, initChoiceCore.Kind);
    }

    [Fact]
    public async Task Pillar1_Choices_Options_Errors_MaxDepth_Purity_And_PendingDispose()
    {
        var defCtx = SgChoicesAndUnionsDefaultContext.Default;
        var metaCtx = SgChoicesAndUnionsMetadataContext.Default;

        // 1. WhenWritingDefault omits default value-type single choice, writes non-default
        var ignoreDefCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        var ignoreDefMeta = new SgChoicesAndUnionsMetadataContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        var defZero = new SgValueTypeSingleChoice { Number = 0, Kind = SgValueChoiceKind.Beta };
        byte[] defZeroBytes = await VerifyFullFastPathWriteParityAsync(defZero, ignoreDefCtx, ignoreDefMeta);
        Assert.Equal("<SgValueTypeSingleChoice />", Encoding.UTF8.GetString(defZeroBytes));

        var defNonZero = new SgValueTypeSingleChoice { Number = 5, Kind = SgValueChoiceKind.Beta };
        byte[] defNonZeroBytes = await VerifyFullFastPathWriteParityAsync(defNonZero, ignoreDefCtx, ignoreDefMeta);
        Assert.Equal("<SgValueTypeSingleChoice><Beta>5</Beta></SgValueTypeSingleChoice>", Encoding.UTF8.GetString(defNonZeroBytes));

        // 2. WhenWritingNull + WriteIndented parity
        var indentCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull });
        var indentMeta = new SgChoicesAndUnionsMetadataContext(new XmlSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull });
        await VerifyFullFastPathWriteParityAsync(new SgChoiceSingleNoId { Id = "ind", Payload = new SgChoiceCredit { Last4 = "1234", Limit = 1m } }, indentCtx, indentMeta);
        await VerifyFullFastPathWriteParityAsync(new SgChoiceSingleNoId { Id = "ind-null", Payload = null }, indentCtx, indentMeta);

        // 3. WhenReading emits on write and skips on read
        var wrSample = new SgChoiceWhenReadingModel { Tag = "t", WriteOnlyChoice = 77 };
        byte[] wrBytes = await VerifyFullFastPathWriteParityAsync(wrSample, defCtx, metaCtx);
        Assert.Contains("<Amount>77</Amount>", Encoding.UTF8.GetString(wrBytes), StringComparison.Ordinal);
        Assert.True(defCtx.TryDeserialize(typeof(SgChoiceWhenReadingModel), wrBytes, out object? wrObj));
        Assert.Null(Assert.IsType<SgChoiceWhenReadingModel>(wrObj).WriteOnlyChoice);
        Assert.Null(DeserializeWithCoreReader<SgChoiceWhenReadingModel>(defCtx, wrBytes)!.WriteOnlyChoice);

        // 4. PropertyNameCaseInsensitive on choice branch tags
        var ciCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        byte[] ciXml = "<SgChoiceWithPropId><FAX-NUM>555-CI</FAX-NUM></SgChoiceWithPropId>"u8.ToArray();
        Assert.True(ciCtx.TryDeserialize(typeof(SgChoiceWithPropId), ciXml, out object? ciObj));
        var ciBack = Assert.IsType<SgChoiceWithPropId>(ciObj);
        Assert.Equal("555-CI", ciBack.Endpoint);
        Assert.Equal(SgChoiceKind.Fax, ciBack.Kind);
        var ciCore = DeserializeWithCoreReader<SgChoiceWithPropId>(ciCtx, ciXml)!;
        Assert.Equal(SgChoiceKind.Fax, ciCore.Kind);

        // 5. Duplicate single-choice rejection & UnmappedMemberHandling.Disallow
        byte[] dupXml = "<SgChoiceSingleNoId><Id>1</Id><Amount>1</Amount><Note>two</Note></SgChoiceSingleNoId>"u8.ToArray();
        Assert.False(defCtx.TryDeserialize(typeof(SgChoiceSingleNoId), dupXml, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgChoiceSingleNoId>(dupXml.AsSpan(), defCtx));

        var disallowCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        byte[] extraXml = "<SgChoiceSingleNoId><Id>1</Id><Evil>x</Evil></SgChoiceSingleNoId>"u8.ToArray();
        Assert.False(disallowCtx.TryDeserialize(typeof(SgChoiceSingleNoId), extraXml, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgChoiceSingleNoId>(extraXml.AsSpan(), disallowCtx));
        Assert.Throws<XmlProcessingException>(() => DeserializeWithCoreReader<SgChoiceSingleNoId>(disallowCtx, extraXml));

        // 6. Enum mismatch / invalid enum / parallel collection shorter & longer / unlisted runtime type
        Assert.Throws<InvalidOperationException>(() => S.Serialize(new SgChoiceWithPropId { Endpoint = "x", Kind = (SgChoiceKind)999 }, defCtx));
        Assert.Throws<NotSupportedException>(() => S.Serialize(new SgChoiceSingleNoId { Id = "bad", Payload = new SgUnlistedChoicePayload { X = 1 } }, defCtx));
        Assert.Throws<InvalidOperationException>(() => S.Serialize(new SgChoiceCollectionModel { Contacts = ["a", "b"], ContactKinds = [SgChoiceKind.Phone] }, defCtx));
        Assert.Throws<InvalidOperationException>(() => S.Serialize(new SgChoiceCollectionModel { Contacts = ["a"], ContactKinds = [SgChoiceKind.Phone, SgChoiceKind.Email] }, defCtx));

        // 7. xsi:nil on nullable vs non-nullable choice branch
        byte[] nilNote = Encoding.UTF8.GetBytes($"<SgChoiceSingleNoId xmlns:xsi='{Xsi}'><Id>n</Id><Note xsi:nil='true' /></SgChoiceSingleNoId>");
        Assert.True(defCtx.TryDeserialize(typeof(SgChoiceSingleNoId), nilNote, out object? nilObj));
        Assert.Null(Assert.IsType<SgChoiceSingleNoId>(nilObj).Payload);

        byte[] nilInt = Encoding.UTF8.GetBytes($"<SgChoiceSingleNoId xmlns:xsi='{Xsi}'><Id>n</Id><Amount xsi:nil='true' /></SgChoiceSingleNoId>");
        Assert.False(defCtx.TryDeserialize(typeof(SgChoiceSingleNoId), nilInt, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgChoiceSingleNoId>(nilInt.AsSpan(), defCtx));

        // 8. MaxDepth enforcement on deep recursive choice (write + read)
        SgChoiceRecursiveNode deep = new() { Next = 1 };
        for (int i = 0; i < 70; i++)
            deep = new SgChoiceRecursiveNode { Next = deep };
        Assert.Throws<XmlProcessingException>(() => S.Serialize(deep, defCtx));

        var deepXmlSb = new StringBuilder();
        deepXmlSb.Append("<SgChoiceRecursiveNode>");
        for (int i = 0; i < 70; i++) deepXmlSb.Append("<Branch>");
        deepXmlSb.Append("<Leaf>1</Leaf>");
        for (int i = 0; i < 70; i++) deepXmlSb.Append("</Branch>");
        deepXmlSb.Append("</SgChoiceRecursiveNode>");
        byte[] deepXml = Encoding.UTF8.GetBytes(deepXmlSb.ToString());
        Assert.False(defCtx.TryDeserialize(typeof(SgChoiceRecursiveNode), deepXml, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgChoiceRecursiveNode>(deepXml.AsSpan(), defCtx));

        // 9. Impure constructor single-execution purity when fast path declines on malformed input!
        SgImpureChoiceModel.Reset();
        byte[] goodImpure = "<SgImpureChoiceModel><Num>5</Num><Count>1</Count></SgImpureChoiceModel>"u8.ToArray();
        Assert.True(defCtx.TryDeserialize(typeof(SgImpureChoiceModel), goodImpure, out object? impOk));
        Assert.Equal(5, Assert.IsType<SgImpureChoiceModel>(impOk).Payload);
        Assert.Equal(1, SgImpureChoiceModel.CtorCalls);

        SgImpureChoiceModel.Reset();
        byte[] badImpure = "<SgImpureChoiceModel><Num>5</Num><Count>not-int</Count></SgImpureChoiceModel>"u8.ToArray();
        Assert.False(defCtx.TryDeserialize(typeof(SgImpureChoiceModel), badImpure, out _));
        Assert.Equal(0, SgImpureChoiceModel.CtorCalls);
        Assert.Throws<FormatException>(() => S.Deserialize<SgImpureChoiceModel>(badImpure.AsSpan(), defCtx));
        Assert.Equal(1, SgImpureChoiceModel.CtorCalls);

        // 10. Leak-free PendingBuffer disposal when a struct-pending choice branch fails mid-parse
        byte[] badPendingChoice =
            "<SgChoiceWithPendingBufferBranch><Pts><Points><Item><X>1</X><Y>2</Y></Item><Item><X>3</X><Y>4</Y></Item></Points><Tail>9</Tail></Pts><Check>bad-int</Check></SgChoiceWithPendingBufferBranch>"u8.ToArray();
        Assert.False(defCtx.TryDeserialize(typeof(SgChoiceWithPendingBufferBranch), badPendingChoice, out _));
        Assert.Throws<FormatException>(() => S.Deserialize<SgChoiceWithPendingBufferBranch>(badPendingChoice.AsSpan(), defCtx));
    }

    // =========================================================================
    // Pillar 2: Heterogeneous [XmlArrayItem(typeof(...))] & Complex Array Rules
    // =========================================================================

    [Fact]
    public async Task Pillar2_HeterogeneousArrayItems_Jagged_Nullability_And_Security_Parity()
    {
        var defCtx = SgChoicesAndUnionsDefaultContext.Default;
        var metaCtx = SgChoicesAndUnionsMetadataContext.Default;

        // 1. Wrapped heterogeneous collections: scalars, enums, structs, objects, nullable/nil, [XmlArrayItem(IsNullable=false)], [XmlArray(IsNullable=false)]
        var env = new SgHeteroArrayEnvelope
        {
            Entries =
            [
                new SgArrAlpha { Key = "a1", Score = 10 },
                new SgArrBeta { Label = "b1", Active = true },
                42,
                "hello",
                null,
                SgArrBadge.High,
                new SgChoicePoint { X = 3, Y = 4 },
            ],
            ListItems = [new SgArrAlpha { Key = "l1", Score = 5 }, null, "str"],
            ImmItems = [new SgArrBeta { Label = "imm", Active = false }, 99],
            SkipNulls = ["keep", null, 7, null],
            NoNilArr = null,
        };

        byte[] utf8 = await VerifyFullFastPathWriteParityAsync(env, defCtx, metaCtx);
        string xml = Encoding.UTF8.GetString(utf8);
        Assert.DoesNotContain("NoNilArr", xml, StringComparison.Ordinal);

        Assert.True(defCtx.TryDeserialize(typeof(SgHeteroArrayEnvelope), utf8, out object? fastObj));
        var back = Assert.IsType<SgHeteroArrayEnvelope>(fastObj);
        var coreBack = DeserializeWithCoreReader<SgHeteroArrayEnvelope>(defCtx, utf8)!;
        foreach (var actual in new[] { back, coreBack })
        {
            Assert.NotNull(actual.Entries);
            Assert.Equal(7, actual.Entries!.Length);
            Assert.Equal("a1", Assert.IsType<SgArrAlpha>(actual.Entries[0]).Key);
            Assert.True(Assert.IsType<SgArrBeta>(actual.Entries[1]).Active);
            Assert.Equal(42, Assert.IsType<int>(actual.Entries[2]));
            Assert.Equal("hello", Assert.IsType<string>(actual.Entries[3]));
            Assert.Null(actual.Entries[4]);
            Assert.Equal(SgArrBadge.High, Assert.IsType<SgArrBadge>(actual.Entries[5]));
            Assert.Equal(new SgChoicePoint { X = 3, Y = 4 }, Assert.IsType<SgChoicePoint>(actual.Entries[6]));
            Assert.Equal(3, actual.ListItems!.Count);
            Assert.Null(actual.ListItems[1]);
            Assert.Equal(2, actual.ImmItems.Length);
            Assert.Equal(["keep", 7], actual.SkipNulls);
            Assert.Null(actual.NoNilArr);
        }

        // All-null SkipNulls rewinds cleanly to self-closing <SkipNulls /> (parity with Reflection!)
        var allNullSkip = new SgHeteroArrayEnvelope { SkipNulls = [null, null], NoNilArr = [1, 2] };
        byte[] rewindBytes = await VerifyFullFastPathWriteParityAsync(allNullSkip, defCtx, metaCtx);
        Assert.Contains("<SkipNulls />", Encoding.UTF8.GetString(rewindBytes), StringComparison.Ordinal);

        // [XmlArray(IsNullable = false)] rejects xsi:nil="true" on read
        byte[] nilNoNilArr = Encoding.UTF8.GetBytes($"<SgHeteroArrayEnvelope xmlns:xsi='{Xsi}'><NoNilArr xsi:nil='true' /></SgHeteroArrayEnvelope>");
        Assert.False(defCtx.TryDeserialize(typeof(SgHeteroArrayEnvelope), nilNoNilArr, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgHeteroArrayEnvelope>(nilNoNilArr.AsSpan(), defCtx));

        // 2. Namespaced heterogeneous array + UseCollectionPropertyNameAsItemName fallback namespace parity
        var nsEnv = new SgNsHeteroEnvelope
        {
            Bag = [new SgArrAlpha { Key = "n1", Score = 2 }, null, "t1"],
            FallbackItems = ["f1", null, "f2"],
        };
        byte[] nsBytes = await VerifyFullFastPathWriteParityAsync(nsEnv, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgNsHeteroEnvelope), nsBytes, out object? nsObj));
        var nsBack = Assert.IsType<SgNsHeteroEnvelope>(nsObj);
        Assert.Equal(3, nsBack.Bag!.Count);
        Assert.Null(nsBack.Bag[1]);
        Assert.Equal(["f1", "f2"], nsBack.FallbackItems);

        var usePropCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true });
        var usePropMeta = new SgChoicesAndUnionsMetadataContext(new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true });
        byte[] upBytes = await VerifyFullFastPathWriteParityAsync(nsEnv, usePropCtx, usePropMeta);
        Assert.Contains("<FallbackItems>f1</FallbackItems>", Encoding.UTF8.GetString(upBytes), StringComparison.Ordinal);
        Assert.True(usePropCtx.TryDeserialize(typeof(SgNsHeteroEnvelope), upBytes, out object? upObj));
        Assert.Equal(["f1", "f2"], Assert.IsType<SgNsHeteroEnvelope>(upObj).FallbackItems);
        Assert.Equal(["f1", "f2"], DeserializeWithCoreReader<SgNsHeteroEnvelope>(usePropCtx, upBytes)!.FallbackItems);

        // 3. Multi-level jagged NestingLevel (0, 1, and 2) + WriteIndented parity
        var jagged = new SgJaggedArrayEnvelope
        {
            Matrix = [[1, "two", null], [], [3, "four"]],
            Cube = [[[1, 2], [3]], [[4, 5, 6]]],
        };
        byte[] jagBytes = await VerifyFullFastPathWriteParityAsync(jagged, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgJaggedArrayEnvelope), jagBytes, out object? jagObj));
        var jagBack = Assert.IsType<SgJaggedArrayEnvelope>(jagObj);
        var jagCore = DeserializeWithCoreReader<SgJaggedArrayEnvelope>(defCtx, jagBytes)!;
        foreach (var actual in new[] { jagBack, jagCore })
        {
            Assert.Equal(3, actual.Matrix!.Length);
            Assert.Equal([1, "two", null], actual.Matrix[0]);
            Assert.Empty(actual.Matrix[1]!);
            Assert.Equal([3, "four"], actual.Matrix[2]);
            Assert.Equal([1, 2], actual.Cube![0][0]);
            Assert.Equal([4, 5, 6], actual.Cube[1][0]);
        }

        var indentCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { WriteIndented = true });
        var indentMeta = new SgChoicesAndUnionsMetadataContext(new XmlSerializerOptions { WriteIndented = true });
        await VerifyFullFastPathWriteParityAsync(jagged, indentCtx, indentMeta);

        // 4. Unregistered item runtime type fails closed (NotSupportedException) with zero partial bytes
        var badItem = new SgHeteroArrayEnvelope { Entries = [new SgUnlistedChoicePayload { X = 1 }] };
        Assert.Throws<NotSupportedException>(() => S.Serialize(badItem, defCtx));
        var badBw = new ArrayBufferWriter<byte>(128);
        Assert.Throws<NotSupportedException>(() => defCtx.TrySerialize(typeof(SgHeteroArrayEnvelope), badItem, badBw));
        Assert.Equal(0, badBw.WrittenCount);

        // 5. Self-referential collection cycle detection (throws XmlProcessingException on FastWrite & CoreWriter) & IgnoreReferenceCycles clean decline
        var selfList = new List<object>();
        selfList.Add(selfList);
        var cyclic = new SgSelfCycleArrayHost { Nodes = selfList };
        Assert.Throws<XmlProcessingException>(() => defCtx.TrySerialize(typeof(SgSelfCycleArrayHost), cyclic, out byte[]? _));
        Assert.Throws<XmlProcessingException>(() => S.Serialize(cyclic, defCtx));
        Assert.Throws<XmlProcessingException>(() => SerializeWithCoreWriter(defCtx, cyclic));

        var ignoreCycleCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { IgnoreReferenceCycles = true });
        Assert.False(ignoreCycleCtx.TrySerialize(typeof(SgSelfCycleArrayHost), cyclic, out byte[]? _));
        string ignoredXml = S.Serialize(cyclic, ignoreCycleCtx);
        Assert.Equal(S.Serialize(cyclic, ignoreCycleCtx.Options), ignoredXml);

        // 6. Leak-free PendingBuffer disposal when malformed XML aborts mid-heterogeneous array
        byte[] badArrBufXml =
            "<SgArrayPendingBufHost><Items><Buf><Points><Item><X>1</X><Y>2</Y></Item></Points><Check>5</Check></Buf><Num>not-int</Num></Items></SgArrayPendingBufHost>"u8.ToArray();
        Assert.False(defCtx.TryDeserialize(typeof(SgArrayPendingBufHost), badArrBufXml, out _));
        Assert.Throws<FormatException>(() => S.Deserialize<SgArrayPendingBufHost>(badArrBufXml.AsSpan(), defCtx));
    }

    // =========================================================================
    // Pillar 3: C# 15 [Union] / [XmlUnion] Discriminated Unions (net11.0+)
    // =========================================================================

#if NET11_0_OR_GREATER
    [Fact]
    public async Task Pillar3_Unions_Tagged_Discriminator_Unwrapped_Positions_And_Nil_Parity()
    {
        var defCtx = SgChoicesAndUnionsDefaultContext.Default;
        var metaCtx = SgChoicesAndUnionsMetadataContext.Default;

        // 1. IXmlTypedFastPath<TUnion> and IXmlTypedFastPath<TUnion?> directly implemented on context!
        Assert.IsAssignableFrom<IXmlTypedFastPath<SgPetUnion>>(defCtx);
        Assert.IsAssignableFrom<IXmlTypedFastPath<SgPetUnion?>>(defCtx);
        Assert.IsAssignableFrom<IXmlTypedFastPath<SgZeroAllocTaggedUnion>>(defCtx);
        Assert.IsAssignableFrom<IXmlTypedFastPath<SgZeroAllocTaggedUnion?>>(defCtx);
        Assert.IsAssignableFrom<IXmlTypedFastPath<SgZeroAllocDiscUnion>>(defCtx);

        // 2. Root Tagged union across object, scalar, nullable string, Nullable<TUnionStruct> null & non-null
        SgPetUnion[] rootTagged =
        [
            new SgPetUnion(new SgUnionCat { Tag = "c1", Name = "Milo", Lives = 9 }),
            new SgPetUnion(new SgUnionDog { Breed = "Corgi", GoodBoy = true }),
            new SgPetUnion(42),
            new SgPetUnion("meow"),
        ];
        foreach (SgPetUnion u in rootTagged)
        {
            byte[] utf8 = await VerifyFullFastPathWriteParityAsync(u, defCtx, metaCtx);
            Assert.True(defCtx.TryDeserialize(typeof(SgPetUnion), utf8, out object? fastObj));
            var back = Assert.IsType<SgPetUnion>(fastObj);
            var coreBack = DeserializeWithCoreReader<SgPetUnion>(defCtx, utf8);
            Assert.Equal(Encoding.UTF8.GetString(utf8), S.Serialize(back, defCtx));
            Assert.Equal(Encoding.UTF8.GetString(utf8), S.Serialize(coreBack, defCtx));
        }

        // Nullable<TUnionStruct> null & non-null (PipeWriter declines null root struct values by design)
        SgPetUnion? nullPet = null;
        byte[] nullPetBytes = await VerifyFullFastPathWriteParityAsync(nullPet, defCtx, metaCtx, expectPipeFastPath: false);
        Assert.True(defCtx.TryDeserialize(typeof(SgPetUnion?), nullPetBytes, out object? nullPetBack));
        Assert.Null(nullPetBack);
        Assert.Null(S.Deserialize<SgPetUnion?>(nullPetBytes.AsSpan(), defCtx));
        Assert.Null(DeserializeWithCoreReader<SgPetUnion?>(defCtx, nullPetBytes));

        // Non-nullable struct union xsi:nil="true" parity:
        //   SgPetUnion has nullable string? case -> FirstNullableCase(null)
        //   SgNoNullCaseUnion has no nullable case -> default(SgNoNullCaseUnion)
        byte[] petNilXml = Encoding.UTF8.GetBytes($"<SgPetUnion xmlns:xsi='{Xsi}' xsi:nil='true' />");
        Assert.True(defCtx.TryDeserialize(typeof(SgPetUnion), petNilXml, out object? nonNullNilObj));
        var nonNullNil = Assert.IsType<SgPetUnion>(nonNullNilObj);
        Assert.Null(nonNullNil.Value);
        Assert.Null(S.Deserialize<SgPetUnion>(petNilXml.AsSpan(), defCtx).Value);
        Assert.Null(DeserializeWithCoreReader<SgPetUnion>(defCtx, petNilXml).Value);

        byte[] strictNilXml = Encoding.UTF8.GetBytes($"<SgNoNullCaseUnion xmlns:xsi='{Xsi}' xsi:nil='true' />");
        Assert.True(defCtx.TryDeserialize(typeof(SgNoNullCaseUnion), strictNilXml, out object? strictNilObj));
        Assert.Equal(default(SgNoNullCaseUnion), Assert.IsType<SgNoNullCaseUnion>(strictNilObj));
        Assert.Equal(default(SgNoNullCaseUnion), DeserializeWithCoreReader<SgNoNullCaseUnion>(defCtx, strictNilXml));

        // 3. DiscriminatorAttribute: default stx:type, xsi:type, custom namespaced, custom local
        var xsiCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true });
        var xsiMeta = new SgChoicesAndUnionsMetadataContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true });

        SgDefaultDiscPetUnion[] discSamples =
        [
            new SgDefaultDiscPetUnion(new SgUnionCat { Tag = "d1", Name = "Luna", Lives = 7 }),
            new SgDefaultDiscPetUnion(new SgUnionDog { Breed = "Shiba", GoodBoy = true }),
            new SgDefaultDiscPetUnion(123),
        ];
        foreach (var d in discSamples)
        {
            byte[] stxBytes = await VerifyFullFastPathWriteParityAsync(d, defCtx, metaCtx);
            Assert.True(defCtx.TryDeserialize(typeof(SgDefaultDiscPetUnion), stxBytes, out object? stxObj));
            Assert.Equal(Encoding.UTF8.GetString(stxBytes), S.Serialize(Assert.IsType<SgDefaultDiscPetUnion>(stxObj), defCtx));
            Assert.Equal(Encoding.UTF8.GetString(stxBytes), S.Serialize(DeserializeWithCoreReader<SgDefaultDiscPetUnion>(defCtx, stxBytes), defCtx));

            byte[] xsiBytes = await VerifyFullFastPathWriteParityAsync(d, xsiCtx, xsiMeta);
            Assert.Contains("xsi:type=", Encoding.UTF8.GetString(xsiBytes), StringComparison.Ordinal);
            Assert.True(xsiCtx.TryDeserialize(typeof(SgDefaultDiscPetUnion), xsiBytes, out object? xsiObj));
            Assert.Equal(Encoding.UTF8.GetString(xsiBytes), S.Serialize(Assert.IsType<SgDefaultDiscPetUnion>(xsiObj), xsiCtx));
            Assert.Equal(Encoding.UTF8.GetString(xsiBytes), S.Serialize(DeserializeWithCoreReader<SgDefaultDiscPetUnion>(xsiCtx, xsiBytes), xsiCtx));
        }

        var customNsDisc = new SgCustomNsDiscPetUnion(new SgUnionCat { Tag = "cn", Name = "Nori", Lives = 8 });
        byte[] customNsBytes = await VerifyFullFastPathWriteParityAsync(customNsDisc, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgCustomNsDiscPetUnion), customNsBytes, out object? customNsObj));
        Assert.Equal("Nori", Assert.IsType<SgUnionCat>(Assert.IsType<SgCustomNsDiscPetUnion>(customNsObj).Value).Name);
        Assert.Equal("Nori", Assert.IsType<SgUnionCat>(DeserializeWithCoreReader<SgCustomNsDiscPetUnion>(defCtx, customNsBytes).Value).Name);

        var customLocalDisc = new SgCustomLocalDiscPetUnion(55);
        byte[] customLocalBytes = await VerifyFullFastPathWriteParityAsync(customLocalDisc, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgCustomLocalDiscPetUnion), customLocalBytes, out object? clObj));
        Assert.Equal(55, Assert.IsType<int>(Assert.IsType<SgCustomLocalDiscPetUnion>(clObj).Value));
        Assert.Equal(55, Assert.IsType<int>(DeserializeWithCoreReader<SgCustomLocalDiscPetUnion>(defCtx, customLocalBytes).Value));

        // 4. Unwrapped union with XmlUnionStructuralClassifier: Write engages fast path, Read declines cleanly with exact parity!
        var unwrapped = new SgUnwrappedPetUnion(new SgUnionCat { Tag = "u", Name = "Pixel", Lives = 9 });
        byte[] unwrappedBytes = await VerifyFullFastPathWriteParityAsync(unwrapped, defCtx, metaCtx);
        Assert.False(defCtx.TryDeserialize(typeof(SgUnwrappedPetUnion), unwrappedBytes, out _));
        var unwrappedBack = S.Deserialize<SgUnwrappedPetUnion>(unwrappedBytes.AsSpan(), defCtx);
        Assert.Equal("Pixel", Assert.IsType<SgUnionCat>(unwrappedBack.Value).Name);

        // 5. Class union (reference type) + all container positions (nested, arrays, lists, IReadOnlyList, ReadOnlyCollection, ImmutableArray, unwrapped, Dictionary, FrozenDictionary, root List/Dict)
        var cat = new SgUnionCat { Tag = "h", Name = "Mochi", Lives = 9 };
        var dog = new SgUnionDog { Breed = "Husky", GoodBoy = true };
        var host = new SgUnionEnvelopeHost
        {
            Primary = new SgPetUnion(cat),
            Optional = new SgPetUnion(dog),
            ClassVal = new SgClassUnion(cat),
            PetArray = [new SgPetUnion(cat), new SgPetUnion(7)],
            PetList = [new SgPetUnion(dog), new SgPetUnion("hi")],
            RoPets = [new SgPetUnion(11)],
            RocPets = new ReadOnlyCollection<SgPetUnion>([new SgPetUnion(cat)]),
            ImmPets = [new SgPetUnion(dog), new SgPetUnion(99)],
            UnwrappedPets = [new SgPetUnion(cat), new SgPetUnion(3)],
            PetDict = new Dictionary<string, SgPetUnion>(StringComparer.Ordinal) { ["a"] = new SgPetUnion(cat), ["b"] = new SgPetUnion(5) },
            FrozenPetDict = new Dictionary<string, SgPetUnion>(StringComparer.Ordinal) { ["f"] = new SgPetUnion(dog) }.ToFrozenDictionary(StringComparer.Ordinal),
            HeteroWithUnion = [new SgPetUnion(cat), 88],
        };
        byte[] hostBytes = await VerifyFullFastPathWriteParityAsync(host, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgUnionEnvelopeHost), hostBytes, out object? hostObj));
        var hostBack = Assert.IsType<SgUnionEnvelopeHost>(hostObj);
        var hostCore = DeserializeWithCoreReader<SgUnionEnvelopeHost>(defCtx, hostBytes)!;
        foreach (var h in new[] { hostBack, hostCore })
        {
            Assert.Equal("Mochi", Assert.IsType<SgUnionCat>(h.Primary.Value).Name);
            Assert.Equal("Husky", Assert.IsType<SgUnionDog>(h.Optional!.Value.Value).Breed);
            Assert.Equal("Mochi", Assert.IsType<SgUnionCat>(h.ClassVal!.Value).Name);
            Assert.Equal(2, h.PetArray!.Length);
            Assert.Equal(2, h.PetList!.Count);
            Assert.Single(h.RoPets!);
            Assert.Single(h.RocPets!);
            Assert.Equal(2, h.ImmPets.Length);
            Assert.Equal(2, h.UnwrappedPets!.Count);
            Assert.Equal(5, Assert.IsType<int>(h.PetDict!["b"].Value));
            Assert.Equal("Husky", Assert.IsType<SgUnionDog>(h.FrozenPetDict!["f"].Value).Breed);
            Assert.Equal(88, Assert.IsType<int>(h.HeteroWithUnion![1]));
        }

        // Root List<SgPetUnion> & Dictionary<string, SgPetUnion> (PipeWriter fast path accelerates root models, not root collections/dicts)
        var rootList = new List<SgPetUnion> { new(cat), new(dog), new(7) };
        byte[] rlBytes = await VerifyFullFastPathWriteParityAsync(rootList, defCtx, metaCtx, expectPipeFastPath: false);
        Assert.True(defCtx.TryDeserialize(typeof(List<SgPetUnion>), rlBytes, out object? rlObj));
        Assert.Equal(3, Assert.IsType<List<SgPetUnion>>(rlObj).Count);
        Assert.Equal(3, DeserializeWithCoreReader<List<SgPetUnion>>(defCtx, rlBytes)!.Count);

        var rootDict = new Dictionary<string, SgPetUnion>(StringComparer.Ordinal) { ["k1"] = new(cat), ["k2"] = new(42) };
        byte[] rdBytes = await VerifyFullFastPathWriteParityAsync(rootDict, defCtx, metaCtx, expectPipeFastPath: false);
        Assert.True(defCtx.TryDeserialize(typeof(Dictionary<string, SgPetUnion>), rdBytes, out object? rdObj));
        Assert.Equal(2, Assert.IsType<Dictionary<string, SgPetUnion>>(rdObj).Count);
        Assert.Equal(2, DeserializeWithCoreReader<Dictionary<string, SgPetUnion>>(defCtx, rdBytes)!.Count);
    }

    [Fact]
    public async Task Pillar3_Unions_CyclicAst_DefensiveCopy_ZeroAlloc_Security_And_Purity()
    {
        var defCtx = SgChoicesAndUnionsDefaultContext.Default;
        var metaCtx = SgChoicesAndUnionsMetadataContext.Default;

        // 1. Cyclic union AST in BOTH Tagged AND DiscriminatorAttribute modes (NO false-positive cycle double-push!)
        SgTaggedExprUnion taggedAst = new(new SgExprAdd
        {
            Left = new(new SgExprLit { N = 10 }),
            Right = new(new SgExprAdd { Left = new(new SgExprLit { N = 20 }), Right = new(new SgExprLit { N = 12 }) }),
        });
        byte[] taggedAstBytes = await VerifyFullFastPathWriteParityAsync(taggedAst, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgTaggedExprUnion), taggedAstBytes, out object? tAstObj));
        Assert.Equal(Encoding.UTF8.GetString(taggedAstBytes), S.Serialize(Assert.IsType<SgTaggedExprUnion>(tAstObj), defCtx));
        Assert.Equal(Encoding.UTF8.GetString(taggedAstBytes), S.Serialize(DeserializeWithCoreReader<SgTaggedExprUnion>(defCtx, taggedAstBytes), defCtx));

        SgDiscExprUnion discAst = new(new SgDiscExprAdd
        {
            Left = new(new SgDiscExprLit { N = 1 }),
            Right = new(new SgDiscExprAdd { Left = new(new SgDiscExprLit { N = 2 }), Right = new(new SgDiscExprLit { N = 3 }) }),
        });
        byte[] discAstBytes = await VerifyFullFastPathWriteParityAsync(discAst, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgDiscExprUnion), discAstBytes, out object? dAstObj));
        Assert.Equal(Encoding.UTF8.GetString(discAstBytes), S.Serialize(Assert.IsType<SgDiscExprUnion>(dAstObj), defCtx));
        Assert.Equal(Encoding.UTF8.GetString(discAstBytes), S.Serialize(DeserializeWithCoreReader<SgDiscExprUnion>(defCtx, discAstBytes), defCtx));

        // Real object cycle inside DiscriminatorAttribute union MUST throw XmlProcessingException!
        var cycleNode = new SgDiscExprAdd();
        cycleNode.Left = new SgDiscExprUnion(cycleNode);
        cycleNode.Right = new SgDiscExprUnion(new SgDiscExprLit { N = 0 });
        Assert.Throws<XmlProcessingException>(() => S.Serialize(new SgDiscExprUnion(cycleNode), defCtx));
        Assert.Throws<XmlProcessingException>(() => SerializeWithCoreWriter(defCtx, new SgDiscExprUnion(cycleNode)));

        // MaxDepth (64) enforcement on deep union AST
        SgTaggedExprUnion deepAst = new(new SgExprLit { N = 1 });
        for (int i = 0; i < 40; i++)
            deepAst = new(new SgExprAdd { Left = deepAst, Right = new(new SgExprLit { N = 0 }) });
        Assert.Throws<XmlProcessingException>(() => S.Serialize(deepAst, defCtx));

        // 2. Non-readonly mutating [Union] struct defensive copy: caller's struct is NEVER mutated!
        //    (PipeWriter intentionally declines non-readonly struct getters to guarantee single-evaluation safety.)
        var mut = new SgMutatingUnionStruct(77);
        var mutBw = new ArrayBufferWriter<byte>(128);
        Assert.True(((IXmlTypedFastPath<SgMutatingUnionStruct>)defCtx).TrySerialize(in mut, mutBw));
        Assert.Equal(0, mut.MutationCount);
        mutBw.ResetWrittenCount();
        S.Serialize(mutBw, mut, defCtx);
        Assert.Equal(0, mut.MutationCount);
        _ = SerializeWithCoreWriter(defCtx, mut);
        Assert.Equal(0, mut.MutationCount);
        _ = await SerializeWithPipeAsync(defCtx, mut, expectFastPath: false);
        Assert.Equal(0, mut.MutationCount);
        Assert.Equal("<SgMutatingUnionStruct><Int32>77</Int32></SgMutatingUnionStruct>", Encoding.UTF8.GetString(mutBw.WrittenSpan));
        Assert.Equal(S.Serialize(mut), Encoding.UTF8.GetString(mutBw.WrittenSpan));

        // 3. ZERO-ALLOCATION PROOF via GC.GetAllocatedBytesForCurrentThread() on IBufferWriter<byte> + ReadOnlySpan<byte>!
        var zaTagged = new SgZeroAllocTaggedUnion(123456);
        var zaBw = new ArrayBufferWriter<byte>(256);
        for (int i = 0; i < 8; i++)
        {
            zaBw.ResetWrittenCount();
            S.Serialize(zaBw, zaTagged, defCtx);
        }
        byte[] zaPayload = zaBw.WrittenSpan.ToArray();
        for (int i = 0; i < 8; i++)
            Assert.Equal(zaTagged, S.Deserialize<SgZeroAllocTaggedUnion>(zaPayload.AsSpan(), defCtx));

        long beforeZaWrite = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            zaBw.ResetWrittenCount();
            S.Serialize(zaBw, zaTagged, defCtx);
        }
        long zaWriteBytes = GC.GetAllocatedBytesForCurrentThread() - beforeZaWrite;
        Assert.Equal(0L, zaWriteBytes);

        ReadOnlySpan<byte> zaSpan = zaPayload;
        SgZeroAllocTaggedUnion zaLast = default;
        long beforeZaRead = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            zaLast = S.Deserialize<SgZeroAllocTaggedUnion>(zaSpan, defCtx);
        long zaReadBytes = GC.GetAllocatedBytesForCurrentThread() - beforeZaRead;
        Assert.Equal(zaTagged, zaLast);
        Assert.Equal(0L, zaReadBytes);

        // DiscriminatorAttribute boxing-free struct union: 0 bytes allocated on Write!
        var zaDisc = new SgZeroAllocDiscUnion(987654321L);
        for (int i = 0; i < 8; i++)
        {
            zaBw.ResetWrittenCount();
            S.Serialize(zaBw, zaDisc, defCtx);
        }
        long beforeZaDiscWrite = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            zaBw.ResetWrittenCount();
            S.Serialize(zaBw, zaDisc, defCtx);
        }
        long zaDiscWriteBytes = GC.GetAllocatedBytesForCurrentThread() - beforeZaDiscWrite;
        Assert.Equal(0L, zaDiscWriteBytes);

        // 4. PropertyNameCaseInsensitive on case tags & discriminator tokens + CI collision decline on BOTH Read & Write!
        var ciCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        byte[] ciTaggedXml = "<SgPetUnion><SGUNIONCAT TAG=\"k\"><NAME>CiCat</NAME><LIVES>3</LIVES></SGUNIONCAT></SgPetUnion>"u8.ToArray();
        Assert.True(ciCtx.TryDeserialize(typeof(SgPetUnion), ciTaggedXml, out object? ciTaggedObj));
        Assert.Equal("CiCat", Assert.IsType<SgUnionCat>(Assert.IsType<SgPetUnion>(ciTaggedObj).Value).Name);

        byte[] ciDiscXml = "<SgCustomLocalDiscPetUnion case=\"SGUNIONDOG\"><BREED>Pug</BREED><GOODBOY>true</GOODBOY></SgCustomLocalDiscPetUnion>"u8.ToArray();
        Assert.True(ciCtx.TryDeserialize(typeof(SgCustomLocalDiscPetUnion), ciDiscXml, out object? ciDiscObj));
        Assert.Equal("Pug", Assert.IsType<SgUnionDog>(Assert.IsType<SgCustomLocalDiscPetUnion>(ciDiscObj).Value).Breed);

        // CI collision declines on BOTH Write & Read and propagates to wrapper and root List!
        var ciColVal = new SgUnionCiCollision(new SgUnionCiLower { V = 1 });
        Assert.False(ciCtx.TrySerialize(typeof(SgUnionCiCollision), ciColVal, out _));
        Assert.False(ciCtx.TrySerialize(typeof(SgUnionCiWrapper), new SgUnionCiWrapper { Item = ciColVal }, out _));
        Assert.False(ciCtx.TrySerialize(typeof(List<SgUnionCiCollision>), new List<SgUnionCiCollision> { ciColVal }, out _));
        Assert.False(ciCtx.TryDeserialize(typeof(SgUnionCiCollision), "<SgUnionCiCollision><alpha><V>1</V></alpha></SgUnionCiCollision>"u8, out _));
        Assert.Throws<InvalidOperationException>(() => S.Serialize(ciColVal, ciCtx));

        // 5. Security: fail-closed unknown/duplicate/spoofed/nil-combined discriminators & UnmappedMemberHandling.Disallow
        var disallowCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        byte[][] badUnionXmls =
        [
            "<SgCustomLocalDiscPetUnion case=\"Evil\" />"u8.ToArray(),
            "<SgCustomLocalDiscPetUnion case=\"Int32\" case=\"SgUnionDog\">1</SgCustomLocalDiscPetUnion>"u8.ToArray(),
            Encoding.UTF8.GetBytes($"<SgCustomLocalDiscPetUnion xmlns:xsi='{Xsi}' xsi:nil='true' case='Int32' />"),
            "<SgCustomLocalDiscPetUnion case=\"Int32\" extra=\"bad\">1</SgCustomLocalDiscPetUnion>"u8.ToArray(),
        ];
        foreach (byte[] bad in badUnionXmls)
        {
            Assert.False(disallowCtx.TryDeserialize(typeof(SgCustomLocalDiscPetUnion), bad, out _));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgCustomLocalDiscPetUnion>(bad.AsSpan(), disallowCtx));
        }

        // Spoofed/unknown xsi:type on DiscriminatorAttribute union, Tagged union, and custom-discriminator union must fail closed
        var xsiCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true });
        byte[] unknownXsiDisc = Encoding.UTF8.GetBytes($"<SgDefaultDiscPetUnion xmlns:xsi='{Xsi}' xsi:type='Evil'>1</SgDefaultDiscPetUnion>");
        Assert.False(xsiCtx.TryDeserialize(typeof(SgDefaultDiscPetUnion), unknownXsiDisc, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgDefaultDiscPetUnion>(unknownXsiDisc.AsSpan(), xsiCtx));

        var xsiDisallowCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        byte[] spoofedTaggedXsi = Encoding.UTF8.GetBytes($"<SgPetUnion xmlns:xsi='{Xsi}' xsi:type='Evil'><Int32>1</Int32></SgPetUnion>");
        Assert.False(xsiCtx.TryDeserialize(typeof(SgPetUnion), spoofedTaggedXsi, out _));
        Assert.False(xsiDisallowCtx.TryDeserialize(typeof(SgPetUnion), spoofedTaggedXsi, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgPetUnion>(spoofedTaggedXsi.AsSpan(), xsiDisallowCtx));

        byte[] spoofedDiscScalarXsi = Encoding.UTF8.GetBytes($"<SgCustomLocalDiscPetUnion xmlns:xsi='{Xsi}' case='Int32' xsi:type='Evil'>1</SgCustomLocalDiscPetUnion>");
        Assert.False(xsiCtx.TryDeserialize(typeof(SgCustomLocalDiscPetUnion), spoofedDiscScalarXsi, out _));
        Assert.False(xsiDisallowCtx.TryDeserialize(typeof(SgCustomLocalDiscPetUnion), spoofedDiscScalarXsi, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgCustomLocalDiscPetUnion>(spoofedDiscScalarXsi.AsSpan(), xsiDisallowCtx));

        // 6. Options.UnionClassifiers declines fast path on BOTH Write and Read cleanly
        var customClassifierCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { UnionClassifiers = { new SgDummyUnionClassifierFactory() } });
        Assert.False(customClassifierCtx.TrySerialize(typeof(SgZeroAllocTaggedUnion), zaTagged, out _));
        Assert.False(customClassifierCtx.TryDeserialize(typeof(SgZeroAllocTaggedUnion), zaPayload, out _));
        Assert.Equal(zaTagged, S.Deserialize<SgZeroAllocTaggedUnion>(S.Serialize(zaTagged, customClassifierCtx), customClassifierCtx));

        // 7. Polymorphic base case in DiscriminatorAttribute union declines fast path cleanly with exact parity
        var polyUnionVal = new SgUnionWithPolyCase(new SgUnionPolyDerived { Name = "p", Extra = 5 });
        Assert.False(defCtx.TrySerialize(typeof(SgUnionWithPolyCase), polyUnionVal, out _));
        byte[] polyUnionXml = S.SerializeToUtf8Bytes(polyUnionVal, defCtx);
        Assert.False(defCtx.TryDeserialize(typeof(SgUnionWithPolyCase), polyUnionXml, out _));

        // 8. Impure union ctor fallback purity (single execution on fallback!)
        SgImpureUnionStruct.Reset();
        byte[] okImpureUnion = "<SgImpureUnionStruct><Int32>9</Int32></SgImpureUnionStruct>"u8.ToArray();
        Assert.True(defCtx.TryDeserialize(typeof(SgImpureUnionStruct), okImpureUnion, out _));
        Assert.Equal(1, SgImpureUnionStruct.CtorCalls);

        SgImpureUnionStruct.Reset();
        byte[] badImpureUnion = "<SgImpureUnionStruct><Int32>not-int</Int32></SgImpureUnionStruct>"u8.ToArray();
        Assert.False(defCtx.TryDeserialize(typeof(SgImpureUnionStruct), badImpureUnion, out _));
        Assert.Equal(0, SgImpureUnionStruct.CtorCalls);
        Assert.Throws<FormatException>(() => S.Deserialize<SgImpureUnionStruct>(badImpureUnion.AsSpan(), defCtx));
        Assert.Equal(0, SgImpureUnionStruct.CtorCalls);

        // 9. Leak-free PendingBuffer disposal when a struct-pending union case fails mid-parse
        byte[] badUnionPendingBuf =
            "<SgUnionWithPendingBufCase><SgUnionStructBufPayload><Points><Item><X>1</X><Y>2</Y></Item></Points><Marker>not-int</Marker></SgUnionStructBufPayload></SgUnionWithPendingBufCase>"u8.ToArray();
        Assert.False(defCtx.TryDeserialize(typeof(SgUnionWithPendingBufCase), badUnionPendingBuf, out _));
        Assert.Throws<FormatException>(() => S.Deserialize<SgUnionWithPendingBufCase>(badUnionPendingBuf.AsSpan(), defCtx));
    }
#endif

    // =========================================================================
    // Roslyn Compilation Matrix & Down-Level CoreXml Graceful Degradation
    // =========================================================================

    [Theory]
    [InlineData(LanguageVersion.CSharp10, NullableContextOptions.Enable)]
    [InlineData(LanguageVersion.CSharp10, NullableContextOptions.Disable)]
    [InlineData(LanguageVersion.Latest, NullableContextOptions.Enable)]
    [InlineData(LanguageVersion.Latest, NullableContextOptions.Disable)]
    public void RoslynCompilationMatrix_ChoicesArraysUnions_ZeroWarnings_NoImplicitUsings(
        LanguageVersion langVersion,
        NullableContextOptions nullableMode)
    {
        string q = nullableMode == NullableContextOptions.Enable ? "?" : "";
#if NET11_0_OR_GREATER
        string unionDecls = langVersion == LanguageVersion.Latest
            ? $$"""
                public sealed class UCat { public string{{q}} Name { get; set; } }
                public sealed class UDog { public int Age { get; set; } }
                public union UPet(UCat, UDog, int);
                [global::CoreXml.Serialization.XmlUnion(Representation = global::CoreXml.Serialization.XmlUnionRepresentation.DiscriminatorAttribute)]
                public union UDisc(UCat, UDog);
                public sealed class UHost
                {
                    public UPet Main { get; set; }
                    public UPet? Opt { get; set; }
                    public global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.List<UPet>>{{q}} Nested { get; set; }
                }
                """
            : "";
        string unionAttrs = langVersion == LanguageVersion.Latest
            ? """
                [global::CoreXml.Serialization.XmlSerializable(typeof(UPet))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(UDisc))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(UHost))]
                """
            : "";
#else
        const string unionDecls = "";
        const string unionAttrs = "";
#endif

        string source = $$"""
            namespace MatrixChoicesUnions
            {
                public enum Kind { A, B }
                public sealed class Leaf { public int V { get; set; } }

                public sealed class ChoiceHost
                {
                    [global::CoreXml.Serialization.XmlElement("A", typeof(string))]
                    [global::CoreXml.Serialization.XmlElement("B", typeof(string))]
                    [global::CoreXml.Serialization.XmlChoiceIdentifier(nameof(K))]
                    public string{{q}} Val { get; set; }
                    public Kind K { get; set; }

                    [global::CoreXml.Serialization.XmlElement("Leaf", typeof(Leaf))]
                    [global::CoreXml.Serialization.XmlElement("Num", typeof(int))]
                    public global::System.Collections.Generic.List<object>{{q}} Col { get; set; }
                }

                public sealed class ArrayHost
                {
                    [global::CoreXml.Serialization.XmlArray("Items")]
                    [global::CoreXml.Serialization.XmlArrayItem("L", typeof(Leaf))]
                    [global::CoreXml.Serialization.XmlArrayItem("S", typeof(string), IsNullable = true)]
                    public object{{q}}[]{{q}} Items { get; set; }

                    [global::CoreXml.Serialization.XmlArray("Grid")]
                    [global::CoreXml.Serialization.XmlArrayItem("Row", NestingLevel = 0)]
                    [global::CoreXml.Serialization.XmlArrayItem("N", typeof(int), NestingLevel = 1)]
                    public int[][]{{q}} Grid { get; set; }

                    public global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.Dictionary<string, ChoiceHost>>{{q}} NestedMap { get; set; }
                }

                {{unionDecls}}

                [global::CoreXml.Serialization.XmlSerializable(typeof(ChoiceHost))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(ArrayHost))]
                {{unionAttrs}}
                public partial class MatrixCtx : global::CoreXml.Serialization.XmlSerializerContext { }
            }
            """;

        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        MetadataReference[] refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Distinct(StringComparer.Ordinal)
            .Select(static p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(corePath))
            .ToArray();

        var parseOptions = new CSharpParseOptions(langVersion);
        var compilation = CSharpCompilation.Create(
            "MatrixChoicesUnionsConsumer",
            [CSharpSyntaxTree.ParseText(source, parseOptions)],
            refs,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: nullableMode,
                generalDiagnosticOption: ReportDiagnostic.Error));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out var genDiags);
        Assert.Empty(genDiags);

        using var pe = new MemoryStream();
        var emit = updated.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        Assert.Empty(emit.Diagnostics.Where(static d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));

        string generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(static t => t.ToString()));
        Assert.Contains("__WriteArrLevel_", generated, StringComparison.Ordinal);
#if NET11_0_OR_GREATER
        if (langVersion == LanguageVersion.Latest)
        {
            Assert.Contains("TryReadUnionDiscriminatorAttribute", generated, StringComparison.Ordinal);
            Assert.Contains("IXmlTypedFastPath<", generated, StringComparison.Ordinal);
        }
#endif
    }

    [Fact]
    public void DownlevelCoreXml_WithoutPromotedUnionOrChoiceHelpers_DegradesCleanlyInDefaultAndMetadataModes()
    {
        // Stub CoreXml assembly omitting TryReadUnionDiscriminatorAttribute, IsConsumedXsiTypeAtCurrentDepth,
        // WithChoice, WithCollectionNullability, and UnionClassifiers. Both Default and Metadata contexts must
        // compile with 0 errors and 0 warnings and gracefully avoid referencing missing helpers.
        const string downlevelCoreSource = """
            #nullable enable
            using System;

            namespace CoreXml
            {
                public static class XmlSerializer { }
                public enum Xml10Edition { Fifth = 0, Fourth = 1 }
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
                public enum XmlUnionRepresentation { Tagged = 0, DiscriminatorAttribute = 1, Unwrapped = 2 }
                public sealed class XmlUnionCaseInfo
                {
                    public XmlUnionCaseInfo(Type caseType, string xmlName, string xmlNs = "", bool isNullable = false) { }
                }
                [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
                public sealed class XmlSerializableAttribute : Attribute { public XmlSerializableAttribute(Type type) { } }
                [AttributeUsage(AttributeTargets.Class)]
                public sealed class XmlSourceGenerationOptionsAttribute : Attribute
                {
                    public XmlSourceGenerationMode GenerationMode { get; set; }
                }
                [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = true)]
                public sealed class XmlElementAttribute : Attribute
                {
                    public XmlElementAttribute(string name, Type type) { }
                    public string? Namespace { get; set; }
                }
                [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
                public sealed class XmlArrayAttribute : Attribute
                {
                    public XmlArrayAttribute(string name) { }
                    public bool IsNullable { get; set; } = true;
                }
                [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = true)]
                public sealed class XmlArrayItemAttribute : Attribute
                {
                    public XmlArrayItemAttribute(string name, Type type) { }
                    public bool IsNullable { get; set; } = true;
                    public int NestingLevel { get; set; }
                }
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
                public abstract class XmlTypeInfo
                {
                    public static XmlTypeInfo<T> CreateUnion<T>(string rootName, System.Collections.Generic.IEnumerable<XmlUnionCaseInfo> cases, Func<Type, object?, T> create, Func<T, (Type?, object?)> deconstruct, string ns = "", XmlUnionRepresentation rep = XmlUnionRepresentation.Tagged, object? classifier = null, object? classifierFactory = null, string? discriminatorAttributeName = null, string? discriminatorNamespace = null) => new(rootName, null, Array.Empty<XmlPropertyInfo>(), ns);
                }
                public sealed class XmlTypeInfo<T> : XmlTypeInfo
                {
                    public XmlTypeInfo(string rootName, Func<object>? create, XmlPropertyInfo[] properties, string ns) { }
                }
                public sealed class XmlChoiceBranch
                {
                    public XmlChoiceBranch(string name, Type type, string ns = "", object? identifier = null) { }
                }
                public sealed class XmlPropertyInfo
                {
                    public XmlPropertyInfo(string name, Type propertyType, Func<object, object?> get, Action<object, object?>? set, XmlMemberKind kind = XmlMemberKind.Element, string namespaceUri = "", bool isRequired = false, int order = 0, Func<object, object?, bool>? shouldSerialize = null, bool isGetNullable = true, bool isSetNullable = true) { }
                    public XmlPropertyInfo WithChoice(System.Collections.Generic.IEnumerable<XmlChoiceBranch> branches, object? choiceId = null) => this;
                    public XmlPropertyInfo WithCollectionNullability(bool isNullable) => this;
                    public XmlPropertyInfo WithCollectionItem(string? name, string? ns = null) => this;
                    public XmlPropertyInfo WithCollectionItem(string? name, string? ns, Type? itemType, bool isNullable = true, int nestingLevel = 0) => this;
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
                public static class XmlThrowHelper
                {
                    public static void ThrowRequiredMemberNull(string name) { }
                    public static void ThrowRequiredMemberMissing(string name) { }
                    public static void ThrowPolymorphismNotSupported() { }
                }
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
                    // Wrong-signature decoy to ensure exact signature/RefKind capability probing rejects it
                    public bool TryReadUnionDiscriminatorAttribute(int wrong1, int wrong2) => false;
                }
                public static class FastScalar { public static int ParseInt32(string s) => 0; }
            }
            """;

        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        MetadataReference[] bclOnlyRefs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, corePath, StringComparison.Ordinal))
            .Select(static p => MetadataReference.CreateFromFile(p))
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
            using CoreXml.Serialization;

            public sealed class DlChoice
            {
                [XmlElement("A", typeof(int))]
                [XmlElement("B", typeof(string))]
                public object? Val { get; set; }
            }

            public sealed class DlArray
            {
                [XmlArray("Items", IsNullable = false)]
                [XmlArrayItem("N", typeof(int))]
                [XmlArrayItem("S", typeof(string))]
                public object?[]? Items { get; set; }
            }
            """
#if NET11_0_OR_GREATER
            + """

            public union DlUnion(int, string);

            [XmlSerializable(typeof(DlChoice))]
            [XmlSerializable(typeof(DlArray))]
            [XmlSerializable(typeof(DlUnion))]
            public partial class DlDefaultCtx : XmlSerializerContext { }

            [XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
            [XmlSerializable(typeof(DlChoice))]
            [XmlSerializable(typeof(DlArray))]
            [XmlSerializable(typeof(DlUnion))]
            public partial class DlMetadataCtx : XmlSerializerContext { }
            """
#else
            + """

            [XmlSerializable(typeof(DlChoice))]
            [XmlSerializable(typeof(DlArray))]
            public partial class DlDefaultCtx : XmlSerializerContext { }

            [XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
            [XmlSerializable(typeof(DlChoice))]
            [XmlSerializable(typeof(DlArray))]
            public partial class DlMetadataCtx : XmlSerializerContext { }
            """
#endif
            ;

        var compilation = CSharpCompilation.Create(
            "DownlevelChoicesConsumer",
            [CSharpSyntaxTree.ParseText(consumerSource, parseOptions)],
            bclOnlyRefs.Append(downlevelCoreRef),
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                generalDiagnosticOption: ReportDiagnostic.Error));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out var genDiags);
        Assert.Empty(genDiags);

        using var pe = new MemoryStream();
        var emit = updated.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        Assert.Empty(emit.Diagnostics.Where(static d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));

        string generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(static t => t.ToString()));
        Assert.Contains("GetTypeInfo", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("TryReadUnionDiscriminatorAttribute", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("__WriteArrLevel_", generated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdversarialReviewRegressions_ChoicesArraysUnions_AllFixed()
    {
        var defCtx = SgChoicesAndUnionsDefaultContext.Default;
        var metaCtx = SgChoicesAndUnionsMetadataContext.Default;
        var defIgnoreCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        var defIgnoreMetaCtx = new SgChoicesAndUnionsMetadataContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });

        // Regression 1 (CRITICAL): Truncated XML in complex array, collection branch, and Tagged union MUST fail closed!
        byte[][] truncatedInputs =
        [
            "<SgHeteroArrayEnvelope><Entries><Num>1</Num>"u8.ToArray(),
            "<SgJaggedArrayEnvelope><Matrix><Row><N>1</N>"u8.ToArray(),
            "<SgChoiceModelColBranchHost><Group><Item><Limit>1</Limit></Item>"u8.ToArray(),
        ];
        Assert.False(defCtx.TryDeserialize(typeof(SgHeteroArrayEnvelope), truncatedInputs[0], out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgHeteroArrayEnvelope>(truncatedInputs[0].AsSpan(), defCtx));
        Assert.False(defCtx.TryDeserialize(typeof(SgJaggedArrayEnvelope), truncatedInputs[1], out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgJaggedArrayEnvelope>(truncatedInputs[1].AsSpan(), defCtx));
        Assert.False(defCtx.TryDeserialize(typeof(SgChoiceModelColBranchHost), truncatedInputs[2], out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgChoiceModelColBranchHost>(truncatedInputs[2].AsSpan(), defCtx));

        // Regression 2 (CRITICAL): Non-nullable struct & XmlExpandedName single-choice properties under Never and WhenWritingDefault
        var ptChoice = new SgNonNullableStructSingleChoice { Point = new SgChoicePoint { X = 3, Y = 4 }, Kind = SgPointChoiceKind.Target };
        byte[] ptBytes = await VerifyFullFastPathWriteParityAsync(ptChoice, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgNonNullableStructSingleChoice), ptBytes, out object? ptObj));
        Assert.Equal(SgPointChoiceKind.Target, Assert.IsType<SgNonNullableStructSingleChoice>(ptObj).Kind);
        Assert.Equal(new SgChoicePoint { X = 3, Y = 4 }, Assert.IsType<SgNonNullableStructSingleChoice>(ptObj).Point);
        Assert.Equal(SgPointChoiceKind.Target, DeserializeWithCoreReader<SgNonNullableStructSingleChoice>(defCtx, ptBytes)!.Kind);

        // Under WhenWritingDefault: declines fast write cleanly and matches Reflection & Metadata NotSupportedException parity!
        var defPtChoice = new SgNonNullableStructSingleChoice { Point = default, Kind = SgPointChoiceKind.Origin };
        Assert.False(defIgnoreCtx.TrySerialize(typeof(SgNonNullableStructSingleChoice), defPtChoice, out _));
        Assert.Throws<NotSupportedException>(() => S.Serialize(defPtChoice, defIgnoreCtx.Options));
        Assert.Throws<NotSupportedException>(() => S.Serialize(defPtChoice, defIgnoreCtx));
        Assert.Throws<NotSupportedException>(() => S.Serialize(defPtChoice, defIgnoreMetaCtx));
        Assert.Throws<NotSupportedException>(() => S.Serialize(ptChoice, defIgnoreCtx.Options));
        Assert.Throws<NotSupportedException>(() => S.Serialize(ptChoice, defIgnoreCtx));

        var explicitDefStructChoice = new SgExplicitDefaultStructChoice { Point = default, Kind = SgPointChoiceKind.Origin };
        Assert.False(defCtx.TrySerialize(typeof(SgExplicitDefaultStructChoice), explicitDefStructChoice, out _));
        Assert.Throws<NotSupportedException>(() => S.Serialize(explicitDefStructChoice));
        Assert.Throws<NotSupportedException>(() => S.Serialize(explicitDefStructChoice, defCtx));
        Assert.Throws<NotSupportedException>(() => S.Serialize(explicitDefStructChoice, metaCtx));

        var expNameChoice = new SgExpandedNameSingleChoice { Target = XmlExpandedName.Get("local", "urn:exp"), Kind = SgValueChoiceKind.Beta };
        byte[] expNameBytes = await VerifyFullFastPathWriteParityAsync(expNameChoice, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgExpandedNameSingleChoice), expNameBytes, out object? expNameObj));
        Assert.Equal(expNameChoice.Target, Assert.IsType<SgExpandedNameSingleChoice>(expNameObj).Target);
        Assert.Equal(SgValueChoiceKind.Beta, Assert.IsType<SgExpandedNameSingleChoice>(expNameObj).Kind);
        var expNameNull = new SgExpandedNameSingleChoice { Target = null, Kind = SgValueChoiceKind.Alpha };
        _ = await VerifyFullFastPathWriteParityAsync(expNameNull, defIgnoreCtx, defIgnoreMetaCtx);

        // Regression 3 (CRITICAL): Init-only host combining unwrapped model collection + choice collections (List<object> & List<BaseItem>)
        var initChoiceCtx = SgInitOnlyChoiceContext.Default;
        var initChoiceMetaCtx = SgInitOnlyChoiceMetadataContext.Default;
        var interChoiceHost = new SgInitOnlyInterleavedChoiceHost
        {
            Tag = "hdr",
            Extras = [new SgChoiceCredit { Last4 = "1111", Limit = 100m }, new SgChoiceCredit { Last4 = "2222", Limit = 200m }],
            Mixed = [42, "hello"],
            Typed = [new SgChoiceDerivedA { V = 1, A = "aa" }, new SgChoiceDerivedB { V = 2, B = 99 }],
        };
        byte[] interChoiceBytes = await VerifyFullFastPathWriteParityAsync(interChoiceHost, initChoiceCtx, initChoiceMetaCtx);
        Assert.True(initChoiceCtx.TryDeserialize(typeof(SgInitOnlyInterleavedChoiceHost), interChoiceBytes, out object? interChoiceObj));
        var interChoiceRt = Assert.IsType<SgInitOnlyInterleavedChoiceHost>(interChoiceObj);
        Assert.Equal("hdr", interChoiceRt.Tag);
        Assert.Equal(2, interChoiceRt.Extras!.Count);
        Assert.Equal(2, interChoiceRt.Mixed!.Count);
        Assert.Equal(2, interChoiceRt.Typed!.Count);
        Assert.Equal("aa", Assert.IsType<SgChoiceDerivedA>(interChoiceRt.Typed[0]).A);
        Assert.Equal(99, Assert.IsType<SgChoiceDerivedB>(interChoiceRt.Typed[1]).B);

        // Interleaved XML order across unwrapped model collection & choice collections
        byte[] interleavedXml =
            "<SgInitOnlyInterleavedChoiceHost><Tag>mix</Tag><Extra last4=\"1111\"><Limit>1</Limit></Extra><Num>7</Num><DA><V>1</V><A>x</A></DA><Extra last4=\"2222\"><Limit>2</Limit></Extra><Note>hi</Note><DB><V>2</V><B>8</B></DB></SgInitOnlyInterleavedChoiceHost>"u8.ToArray();
        Assert.True(initChoiceCtx.TryDeserialize(typeof(SgInitOnlyInterleavedChoiceHost), interleavedXml, out object? interObj));
        var interRt = Assert.IsType<SgInitOnlyInterleavedChoiceHost>(interObj);
        Assert.Equal(2, interRt.Extras!.Count);
        Assert.Equal(new object[] { 7, "hi" }, interRt.Mixed!);
        Assert.Equal(2, interRt.Typed!.Count);
        var interCore = DeserializeWithCoreReader<SgInitOnlyInterleavedChoiceHost>(initChoiceCtx, interleavedXml)!;
        Assert.Equal(2, interCore.Extras!.Count);
        Assert.Equal(2, interCore.Typed!.Count);

        // Regression 4 (CRITICAL): Choice collection with model-collection branches (no CS0136 '__j' shadowing)
        var colBranchHost = new SgChoiceModelColBranchHost
        {
            Entries =
            [
                new List<SgChoiceCredit> { new() { Last4 = "9999", Limit = 500m } },
                new List<SgChoicePoint> { new() { X = 1, Y = 2 }, new() { X = 3, Y = 4 } },
                123,
            ],
        };
        byte[] colBranchBytes = await VerifyFullFastPathWriteParityAsync(colBranchHost, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgChoiceModelColBranchHost), colBranchBytes, out object? colBranchObj));
        var colBranchRt = Assert.IsType<SgChoiceModelColBranchHost>(colBranchObj);
        Assert.Equal(3, colBranchRt.Entries!.Count);
        Assert.Single(Assert.IsType<List<SgChoiceCredit>>(colBranchRt.Entries[0]));
        Assert.Equal(2, Assert.IsType<List<SgChoicePoint>>(colBranchRt.Entries[1]).Count);
        Assert.Equal(123, Assert.IsType<int>(colBranchRt.Entries[2]));
        Assert.Equal(3, DeserializeWithCoreReader<SgChoiceModelColBranchHost>(defCtx, colBranchBytes)!.Entries!.Count);

        // Regression 5 (CRITICAL): readonly struct & plain struct owners with private [XmlChoiceIdentifier] prop/field (no CS8331!)
        var roStruct = new SgReadOnlyStructPrivatePropChoice("ro@example.com", SgChoiceKind.Email);
        byte[] roBytes = await VerifyFullFastPathWriteParityAsync(roStruct, initChoiceCtx, initChoiceMetaCtx);
        Assert.True(initChoiceCtx.TryDeserialize(typeof(SgReadOnlyStructPrivatePropChoice), roBytes, out object? roObj));
        Assert.Equal(roStruct, Assert.IsType<SgReadOnlyStructPrivatePropChoice>(roObj));
        Assert.Equal(roStruct, DeserializeWithCoreReader<SgReadOnlyStructPrivatePropChoice>(initChoiceCtx, roBytes));

        var privPropStruct = new SgStructPrivatePropChoice("pp@example.com", SgChoiceKind.Email);
        byte[] ppBytes = await VerifyFullFastPathWriteParityAsync(privPropStruct, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgStructPrivatePropChoice), ppBytes, out object? ppObj));
        Assert.Equal(privPropStruct, Assert.IsType<SgStructPrivatePropChoice>(ppObj));
        Assert.Equal(privPropStruct, DeserializeWithCoreReader<SgStructPrivatePropChoice>(defCtx, ppBytes));

        var privFieldStruct = new SgStructPrivateFieldChoice("555-1234", SgChoiceKind.Phone);
        byte[] pfBytes = await VerifyFullFastPathWriteParityAsync(privFieldStruct, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgStructPrivateFieldChoice), pfBytes, out object? pfObj));
        Assert.Equal(privFieldStruct, Assert.IsType<SgStructPrivateFieldChoice>(pfObj));
        Assert.Equal(privFieldStruct, DeserializeWithCoreReader<SgStructPrivateFieldChoice>(defCtx, pfBytes));

        var privColStruct = new SgStructPrivatePropColChoice(["555", "a@b"], [SgChoiceKind.Phone, SgChoiceKind.Email]);
        byte[] pcBytes = await VerifyFullFastPathWriteParityAsync(privColStruct, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgStructPrivatePropColChoice), pcBytes, out object? pcObj));
        var pcRt = Assert.IsType<SgStructPrivatePropColChoice>(pcObj);
        Assert.Equal(new[] { SgChoiceKind.Phone, SgChoiceKind.Email }, pcRt.PeekKinds());

        // Regression 6 (CRITICAL): Single-choice property alongside List<string> in PipeWriter respects budget & cycles!
        var smallPipeChoice = new SgSingleChoiceWithListPipeHost { Tags = ["a", "b"], Payload = "short" };
        _ = await VerifyFullFastPathWriteParityAsync(smallPipeChoice, defCtx, metaCtx, expectPipeFastPath: true);

        var largePipeChoice = new SgSingleChoiceWithListPipeHost { Tags = ["a"], Payload = new string('z', 6000) };
        byte[] largePipeOut = await SerializeWithPipeAsync(defCtx, largePipeChoice, expectFastPath: false);
        Assert.Equal(S.Serialize(largePipeChoice), Encoding.UTF8.GetString(largePipeOut));

        var polySmallPipeChoice = new SgSingleChoicePolyCyclePipeHost { Tags = ["a"], Payload = new SgPipePolyCycleNode { Next = new SgPipePolyCycleNode() } };
        _ = await VerifyFullFastPathWriteParityAsync(polySmallPipeChoice, defCtx, metaCtx, expectPipeFastPath: true);

        var cycNode = new SgPipePolyCycleNode();
        cycNode.Next = cycNode;
        var cyclicPipeChoice = new SgSingleChoicePolyCyclePipeHost { Tags = ["a"], Payload = cycNode };
        Assert.Throws<XmlProcessingException>(() => S.Serialize(cyclicPipeChoice, defCtx));
        await Assert.ThrowsAsync<XmlProcessingException>(async () => _ = await SerializeWithPipeAsync(defCtx, cyclicPipeChoice, expectFastPath: false));

        // Regression 7 (HIGH): [XmlIncludeMember] choice field and complex-array field engage FastRead & CoreReader!
        var incFields = new SgIncludedChoiceAndArrayFieldsHost
        {
            ChoiceField = new SgChoiceCredit { Last4 = "4242", Limit = 999m },
            ArrayField = [new SgArrAlpha { Key = "f", Score = 5 }, 77],
        };
        byte[] incFieldBytes = await VerifyFullFastPathWriteParityAsync(incFields, defCtx, metaCtx);
        Assert.True(defCtx.TryDeserialize(typeof(SgIncludedChoiceAndArrayFieldsHost), incFieldBytes, out object? incFieldObj));
        var incRt = Assert.IsType<SgIncludedChoiceAndArrayFieldsHost>(incFieldObj);
        Assert.Equal("4242", Assert.IsType<SgChoiceCredit>(incRt.ChoiceField).Last4);
        Assert.Equal(77, Assert.IsType<int>(incRt.ArrayField![1]));
        var incCore = DeserializeWithCoreReader<SgIncludedChoiceAndArrayFieldsHost>(defCtx, incFieldBytes)!;
        Assert.Equal("4242", Assert.IsType<SgChoiceCredit>(incCore.ChoiceField).Last4);
        Assert.Equal(77, Assert.IsType<int>(incCore.ArrayField![1]));

        // Regression 8 (HIGH): Namespaced Nullable<TStruct> root null attribute order matches CoreUtf8XmlWriter!
        SgNsStruct? nullNsStruct = null;
        byte[] nullNsStructBytes = await VerifyFullFastPathWriteParityAsync(nullNsStruct, defCtx, metaCtx, expectPipeFastPath: false);
        Assert.Equal($"<NsStruct xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" xmlns=\"urn:sg:nsstruct\" />", Encoding.UTF8.GetString(nullNsStructBytes));
        Assert.True(((IXmlTypedFastPath<SgNsStruct?>)defCtx).TrySerialize(in nullNsStruct, out byte[]? typedNullNsStruct));
        Assert.Equal(Encoding.UTF8.GetString(nullNsStructBytes), Encoding.UTF8.GetString(typedNullNsStruct!));
        Assert.True(defCtx.TryDeserialize(typeof(SgNsStruct?), nullNsStructBytes, out object? nullNsStructOut));
        Assert.Null(nullNsStructOut);

        // Regression 10 (HIGH): Level-0 untyped [XmlArrayItem(Namespace = "urn:items")] fallback + typed [XmlArrayItem("A", typeof(A))]
        var untypedNsHost = new SgUntypedNsFallbackArrayHost { Items = [new SgArrAlpha { Key = "k1", Score = 9 }] };
        foreach (bool usePropName in new[] { false, true })
        {
            var uDef = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = usePropName });
            var uMeta = new SgChoicesAndUnionsMetadataContext(new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = usePropName });
            byte[] uBytes = await VerifyFullFastPathWriteParityAsync(untypedNsHost, uDef, uMeta);
            Assert.Contains("xmlns=\"urn:items\"", Encoding.UTF8.GetString(uBytes), StringComparison.Ordinal);
            Assert.True(uDef.TryDeserialize(typeof(SgUntypedNsFallbackArrayHost), uBytes, out object? uObj));
            Assert.Equal("k1", Assert.IsType<SgArrAlpha>(Assert.IsType<SgUntypedNsFallbackArrayHost>(uObj).Items![0]).Key);
            Assert.Equal("k1", Assert.IsType<SgArrAlpha>(DeserializeWithCoreReader<SgUntypedNsFallbackArrayHost>(uDef, uBytes)!.Items![0]).Key);
        }

        // Regression 12 (HIGH): Nested jagged complex array exceeding small-payload budget in PipeWriter declines cleanly!
        var bigCube = new int[10][][];
        for (int a = 0; a < 10; a++)
        {
            bigCube[a] = new int[10][];
            for (int b = 0; b < 10; b++)
                bigCube[a][b] = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        }
        var bigJagged = new SgJaggedArrayEnvelope { Cube = bigCube };
        byte[] bigJaggedPipe = await SerializeWithPipeAsync(defCtx, bigJagged, expectFastPath: false);
        Assert.Equal(S.Serialize(bigJagged), Encoding.UTF8.GetString(bigJaggedPipe));

#if NET11_0_OR_GREATER
        // Regression 1 (CRITICAL — Unions): Truncated Tagged union MUST fail closed!
        byte[] truncUnion = "<SgPetUnion><Int32>42</Int32>"u8.ToArray();
        Assert.False(defCtx.TryDeserialize(typeof(SgPetUnion), truncUnion, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgPetUnion>(truncUnion.AsSpan(), defCtx));

        // Regression 8 (HIGH — Unions): Namespaced Nullable<TUnionStruct> root null attribute order matches Reflection & Metadata!
        SgNsPetUnion? nullNsPet = null;
        byte[] nullNsPetBytes = await VerifyFullFastPathWriteParityAsync(nullNsPet, defCtx, metaCtx, expectPipeFastPath: false);
        Assert.Equal($"<NsPet xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" xmlns=\"urn:sg:nspet\" />", Encoding.UTF8.GetString(nullNsPetBytes));
        Assert.True(((IXmlTypedFastPath<SgNsPetUnion?>)defCtx).TrySerialize(in nullNsPet, out byte[]? typedNullNsPet));
        Assert.Equal(Encoding.UTF8.GetString(nullNsPetBytes), Encoding.UTF8.GetString(typedNullNsPet!));
        Assert.True(defCtx.TryDeserialize(typeof(SgNsPetUnion?), nullNsPetBytes, out object? nullNsPetOut));
        Assert.Null(nullNsPetOut);

        // Regression 9 (HIGH): CoreXmlReader Tagged union (root + nested) with xsi:type under UseXsiTypeDiscriminator + Skip vs Disallow
        var xsiSkipCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip });
        var xsiDisallowCtx = new SgChoicesAndUnionsDefaultContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        byte[] taggedWithXsiRoot = Encoding.UTF8.GetBytes($"<SgPetUnion xmlns:xsi='{Xsi}' xsi:type='Evil'><Int32>5</Int32></SgPetUnion>");
        SgPetUnion reflSkipRoot = S.Deserialize<SgPetUnion>(taggedWithXsiRoot.AsSpan(), xsiSkipCtx.Options);
        SgPetUnion coreSkipRoot = DeserializeWithCoreReader<SgPetUnion>(xsiSkipCtx, taggedWithXsiRoot);
        Assert.Equal(reflSkipRoot.Value, coreSkipRoot.Value);
        Assert.Throws<XmlProcessingException>(() => DeserializeWithCoreReader<SgPetUnion>(xsiDisallowCtx, taggedWithXsiRoot));

        byte[] taggedWithXsiNested = Encoding.UTF8.GetBytes($"<SgUnionEnvelopeHost><Primary xmlns:xsi='{Xsi}' xsi:type='Evil'><Int32>9</Int32></Primary></SgUnionEnvelopeHost>");
        SgUnionEnvelopeHost reflSkipNested = S.Deserialize<SgUnionEnvelopeHost>(taggedWithXsiNested.AsSpan(), xsiSkipCtx.Options)!;
        SgUnionEnvelopeHost coreSkipNested = DeserializeWithCoreReader<SgUnionEnvelopeHost>(xsiSkipCtx, taggedWithXsiNested)!;
        Assert.Equal(reflSkipNested.Primary.Value, coreSkipNested.Primary.Value);
        Assert.Throws<XmlProcessingException>(() => DeserializeWithCoreReader<SgUnionEnvelopeHost>(xsiDisallowCtx, taggedWithXsiNested));

        // Regression 11 (HIGH): Cross-namespace DiscriminatorAttribute union with nested jagged array & ordinary collection when dynPfx != null!
        var crossNsUnion = new SgCrossNsDiscColUnion(new SgNsUnionCaseWithCollections
        {
            Matrix = [[1, 2], [3]],
            ChoiceCol = new List<int> { 10, 20 },
        });
        byte[] crossNsBytes = await VerifyFullFastPathWriteParityAsync(crossNsUnion, defCtx, metaCtx);
        string crossNsXml = Encoding.UTF8.GetString(crossNsBytes);
        Assert.True(defCtx.TryDeserialize(typeof(SgCrossNsDiscColUnion), crossNsBytes, out object? crossNsObj));
        Assert.Equal(crossNsXml, S.Serialize(Assert.IsType<SgCrossNsDiscColUnion>(crossNsObj), defCtx));
        Assert.Equal(crossNsXml, S.Serialize(DeserializeWithCoreReader<SgCrossNsDiscColUnion>(defCtx, crossNsBytes), defCtx));
#endif
    }

    [Fact]
    public void DownlevelCoreXml_WithPolyHelpersAndWrongSignatureUnionDecoy_DegradesCleanly()
    {
        // Stub CoreXml assembly that DOES satisfy CanEmitPolymorphicFastRead, CanEmitTrySkipElement,
        // and Options.UnionClassifiers (with int Count), while providing ONLY a wrong-signature
        // TryReadUnionDiscriminatorAttribute(int, int) decoy. Verifies CanEmitUnionFastRead's exact
        // signature/RefKind probe rejects the decoy and degrades cleanly to metadata mode!
        const string polyStubCoreSource = """
            #nullable enable
            using System;
            using System.Collections.Generic;

            namespace CoreXml
            {
                public static class XmlSerializer { }
                public enum Xml10Edition { Fifth = 0, Fourth = 1 }
                public sealed record XmlExpandedName(string Name, string Namespace);
                public static class XmlName
                {
                    public static bool IsValidNCName(ReadOnlySpan<char> name, Xml10Edition edition) => true;
                    public static bool IsValidNCName(string name, Xml10Edition edition) => true;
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
                    public bool UseXsiTypeDiscriminator { get; set; }
                    public XmlExpandedName? TypeDiscriminatorAttribute { get; set; }
                    public bool IgnoreReferenceCycles { get; set; }
                    public int MaxDepth { get; set; } = 64;
                    public int MaxCharactersInDocument { get; set; } = 10_000_000;
                    public object? DictionaryKeyPolicy { get; set; }
                    public int UnmappedMemberHandling { get; set; }
                    public List<object> Converters { get; } = new();
                    public List<object> UnionClassifiers { get; } = new();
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
                public enum XmlUnionRepresentation { Tagged = 0, DiscriminatorAttribute = 1, Unwrapped = 2 }
                public sealed class XmlUnionCaseInfo
                {
                    public XmlUnionCaseInfo(Type caseType, string xmlName, string xmlNs = "", bool isNullable = false) { }
                }
                [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
                public sealed class XmlSerializableAttribute : Attribute { public XmlSerializableAttribute(Type type) { } }
                [AttributeUsage(AttributeTargets.Class)]
                public sealed class XmlSourceGenerationOptionsAttribute : Attribute
                {
                    public XmlSourceGenerationMode GenerationMode { get; set; }
                }
                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
                public sealed class XmlUnionAttribute : Attribute
                {
                    public XmlUnionRepresentation Representation { get; set; }
                }
                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = true)]
                public sealed class XmlDerivedTypeAttribute : Attribute
                {
                    public XmlDerivedTypeAttribute(Type derivedType, string? typeDiscriminator = null) { }
                }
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
                public abstract class XmlTypeInfo
                {
                    public static XmlTypeInfo<T> CreateUnion<T>(string rootName, IEnumerable<XmlUnionCaseInfo> cases, Func<Type, object?, T> create, Func<T, (Type?, object?)> deconstruct, string ns = "", XmlUnionRepresentation rep = XmlUnionRepresentation.Tagged, object? classifier = null, object? classifierFactory = null, string? discriminatorAttributeName = null, string? discriminatorNamespace = null) => new(rootName, null, Array.Empty<XmlPropertyInfo>(), ns);
                }
                public sealed class XmlTypeInfo<T> : XmlTypeInfo
                {
                    public XmlTypeInfo(string rootName, Func<object>? create, XmlPropertyInfo[] properties, string ns) { }
                    public XmlTypeInfo<T> WithDerivedTypes(IEnumerable<KeyValuePair<string, XmlTypeInfo>> derivedTypes) => this;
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
                public static class XmlThrowHelper
                {
                    public static void ThrowRequiredMemberNull(string name) { }
                    public static void ThrowRequiredMemberMissing(string name) { }
                    public static void ThrowPolymorphismNotSupported() { }
                }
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
                    public bool TrySkipElement(ReadOnlySpan<byte> tag) => true;
                    public string? CurrentElementNamespaceUri() => null;
                    public bool HasXsiTypeAttribute() => false;
                    public bool HasForbiddenNilDiscriminator(bool useXsiType, ReadOnlySpan<byte> customLocalNameUtf8, string? customNamespaceUri, bool isPolymorphicRoot) => false;
                    public bool HasOtherAttributes(bool allowXsiNil, bool allowXsiType, ReadOnlySpan<byte> allowedCustomLocalUtf8, string? allowedCustomNamespaceUri) => false;
                    public bool HasUnmappedAttributes(ReadOnlySpan<string> allowedUnqualifiedNames, bool ignoreCase, bool allowXmlLang, bool allowXsiType, ReadOnlySpan<byte> allowedCustomLocalUtf8, string? allowedCustomNamespaceUri) => false;
                    public bool TryReadXsiTypeDiscriminator(out bool found, out string? localName, out string? namespaceUri) { found = false; localName = null; namespaceUri = null; return false; }
                    public bool TryReadCustomDiscriminator(ReadOnlySpan<byte> localNameUtf8, string namespaceUri, bool rejectAlternativeDiscriminators, out bool found, out string? token) { found = false; token = null; return false; }
                    // Wrong-signature decoy while ALL poly helpers are present!
                    public bool TryReadUnionDiscriminatorAttribute(int wrong1, int wrong2) => false;
                }
                public static class FastScalar { public static int ParseInt32(string s) => 0; }
            }
            """;

        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        MetadataReference[] bclOnlyRefs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, corePath, StringComparison.Ordinal))
            .Select(static p => MetadataReference.CreateFromFile(p))
            .ToArray();

        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var coreComp = CSharpCompilation.Create(
            "CoreXml",
            [CSharpSyntaxTree.ParseText(polyStubCoreSource, parseOptions)],
            bclOnlyRefs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var corePe = new MemoryStream();
        var coreEmit = coreComp.Emit(corePe);
        Assert.True(coreEmit.Success, string.Join("\n", coreEmit.Diagnostics));
        MetadataReference polyStubCoreRef = MetadataReference.CreateFromImage(corePe.ToArray());

        const string consumerSource = """
            #nullable enable
            using CoreXml.Serialization;

            [XmlDerivedType(typeof(DlPolyDerived), "d")]
            public class DlPolyBase { public int A { get; set; } }
            public sealed class DlPolyDerived : DlPolyBase { public int B { get; set; } }
            """
#if NET11_0_OR_GREATER
            + """

            [XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute)]
            public union DlDiscUnion(int, string);

            [XmlSerializable(typeof(DlPolyBase))]
            [XmlSerializable(typeof(DlDiscUnion))]
            public partial class DlPolyStubCtx : XmlSerializerContext { }
            """
#else
            + """

            [XmlSerializable(typeof(DlPolyBase))]
            public partial class DlPolyStubCtx : XmlSerializerContext { }
            """
#endif
            ;

        var compilation = CSharpCompilation.Create(
            "DownlevelUnionDecoyConsumer",
            [CSharpSyntaxTree.ParseText(consumerSource, parseOptions)],
            bclOnlyRefs.Append(polyStubCoreRef),
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                generalDiagnosticOption: ReportDiagnostic.Error));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out var genDiags);
        Assert.Empty(genDiags);

        using var pe = new MemoryStream();
        var emit = updated.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        Assert.Empty(emit.Diagnostics.Where(static d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));

        string generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(static t => t.ToString()));
        Assert.Contains("TryReadXsiTypeDiscriminator", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("TryReadUnionDiscriminatorAttribute", generated, StringComparison.Ordinal);
    }
}
