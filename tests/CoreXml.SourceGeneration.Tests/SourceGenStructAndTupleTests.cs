using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

#region SourceGen Struct & Tuple Models

[StructLayout(LayoutKind.Auto)]
public struct SgMutablePoint : IEquatable<SgMutablePoint>
{
    public int X { get; set; }
    public long Y { get; set; }
    public bool Active { get; set; }

    public bool Equals(SgMutablePoint other) => X == other.X && Y == other.Y && Active == other.Active;
    public override bool Equals(object? obj) => obj is SgMutablePoint other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y, Active);
}

[StructLayout(LayoutKind.Auto)]
public readonly record struct SgScalarRecord(int A, long B, decimal C, bool Flag);

[StructLayout(LayoutKind.Auto)]
public readonly record struct SgStMoney(decimal Amount, string Currency);

[StructLayout(LayoutKind.Auto)]
public readonly record struct SgOrderSpan(SgStMoney Price, SgStMoney? Discount);

[StructLayout(LayoutKind.Auto)]
public readonly struct SgReadOnlyVec : IEquatable<SgReadOnlyVec>
{
    public int Dx { get; }
    public int Dy { get; }

    public SgReadOnlyVec(int dx, int dy)
    {
        Dx = dx;
        Dy = dy;
    }

    public bool Equals(SgReadOnlyVec other) => Dx == other.Dx && Dy == other.Dy;
    public override bool Equals(object? obj) => obj is SgReadOnlyVec other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Dx, Dy);
}

[StructLayout(LayoutKind.Auto)]
public struct SgNestedStruct : IEquatable<SgNestedStruct>
{
    public SgMutablePoint Start { get; set; }
    public SgMutablePoint? End { get; set; }
    public int Weight { get; set; }

    public bool Equals(SgNestedStruct other) =>
        Start.Equals(other.Start) && Nullable.Equals(End, other.End) && Weight == other.Weight;
    public override bool Equals(object? obj) => obj is SgNestedStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Start, End, Weight);
}

[StructLayout(LayoutKind.Auto)]
public struct SgExplicitDefaultStruct : IEquatable<SgExplicitDefaultStruct>
{
    public int X { get; set; } = 42;
    public string Tag { get; set; } = "seeded";

    public SgExplicitDefaultStruct()
    {
    }

    public bool Equals(SgExplicitDefaultStruct other) => X == other.X && string.Equals(Tag, other.Tag, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is SgExplicitDefaultStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Tag);
}

[StructLayout(LayoutKind.Auto)]
public struct SgExplicitScalarDefaultStruct : IEquatable<SgExplicitScalarDefaultStruct>
{
    public int X { get; set; } = 42;
    public long Y { get; set; } = 99L;

    public SgExplicitScalarDefaultStruct()
    {
    }

    public bool Equals(SgExplicitScalarDefaultStruct other) => X == other.X && Y == other.Y;
    public override bool Equals(object? obj) => obj is SgExplicitScalarDefaultStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y);
}

[StructLayout(LayoutKind.Auto)]
public struct SgInitOnlyScalarStruct : IEquatable<SgInitOnlyScalarStruct>
{
    public int A { get; init; }
    public long B { get; init; }

    public bool Equals(SgInitOnlyScalarStruct other) => A == other.A && B == other.B;
    public override bool Equals(object? obj) => obj is SgInitOnlyScalarStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(A, B);
}

[StructLayout(LayoutKind.Auto)]
public struct SgSeededInitStruct : IEquatable<SgSeededInitStruct>
{
    public int A { get; init; }
    public string Seeded { get; init; } = "init-default";

    public SgSeededInitStruct()
    {
    }

    public bool Equals(SgSeededInitStruct other) => A == other.A && string.Equals(Seeded, other.Seeded, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is SgSeededInitStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(A, Seeded);
}

[StructLayout(LayoutKind.Auto)]
public struct SgRequiredMemberStruct : IEquatable<SgRequiredMemberStruct>
{
    [XmlRequired]
    public string Code { get; set; }
    public int Count { get; set; }

    public bool Equals(SgRequiredMemberStruct other) => string.Equals(Code, other.Code, StringComparison.Ordinal) && Count == other.Count;
    public override bool Equals(object? obj) => obj is SgRequiredMemberStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Code, Count);
}

[StructLayout(LayoutKind.Auto)]
public struct SgSetsRequiredStruct : IEquatable<SgSetsRequiredStruct>
{
    public required int Id { get; init; }
    public required string Name { get; init; }

    [SetsRequiredMembers]
    public SgSetsRequiredStruct(int id, string name)
    {
        Id = id;
        Name = name;
    }

    public bool Equals(SgSetsRequiredStruct other) => Id == other.Id && string.Equals(Name, other.Name, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is SgSetsRequiredStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Id, Name);
}

[StructLayout(LayoutKind.Auto)]
public struct SgMultiCtorMarkedStruct : IEquatable<SgMultiCtorMarkedStruct>
{
    public int A { get; }
    public string B { get; }

    public SgMultiCtorMarkedStruct(int a)
    {
        A = a;
        B = "wrong";
    }

    [XmlConstructor]
    public SgMultiCtorMarkedStruct(int a, string b = "defaultB")
    {
        A = a;
        B = b;
    }

    public bool Equals(SgMultiCtorMarkedStruct other) => A == other.A && string.Equals(B, other.B, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is SgMultiCtorMarkedStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(A, B);
}

[StructLayout(LayoutKind.Auto)]
public struct SgDefaultValueAttrStruct : IEquatable<SgDefaultValueAttrStruct>
{
    [DefaultValue(8080)]
    public int Port { get; set; }

    [DefaultValue("localhost")]
    public string? Host { get; set; }

    public bool Equals(SgDefaultValueAttrStruct other) => Port == other.Port && string.Equals(Host, other.Host, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is SgDefaultValueAttrStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Port, Host);
}

[StructLayout(LayoutKind.Auto)]
public struct SgFieldAndAttrStruct : IEquatable<SgFieldAndAttrStruct>
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlPropertyOrder(2)]
    public string? Name { get; set; }

    [XmlPropertyOrder(1)]
    public int Priority { get; set; }

    [XmlIncludeMember]
    public int RawCode;

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public string? WriteOnlyNote { get; set; }

    public bool Equals(SgFieldAndAttrStruct other) =>
        Id == other.Id &&
        string.Equals(Name, other.Name, StringComparison.Ordinal) &&
        Priority == other.Priority &&
        RawCode == other.RawCode &&
        string.Equals(WriteOnlyNote, other.WriteOnlyNote, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is SgFieldAndAttrStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Id, Name, Priority, RawCode, WriteOnlyNote);
}

[XmlRoot("SgTaggedStruct")]
[StructLayout(LayoutKind.Auto)]
public struct SgAttrTextStruct : IEquatable<SgAttrTextStruct>
{
    [XmlAttribute("code")]
    public string? Code { get; set; }

    [XmlText]
    public string? Body { get; set; }

    public bool Equals(SgAttrTextStruct other) =>
        string.Equals(Code, other.Code, StringComparison.Ordinal) &&
        string.Equals(Body, other.Body, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is SgAttrTextStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Code, Body);
}

[StructLayout(LayoutKind.Auto)]
public readonly record struct SgCompactMoney(
    [property: XmlAttribute("ccy")] string Currency,
    [property: XmlText] decimal Value);

[StructLayout(LayoutKind.Auto)]
public struct SgEmptyStruct : IEquatable<SgEmptyStruct>
{
    public bool Equals(SgEmptyStruct other) => true;
    public override bool Equals(object? obj) => obj is SgEmptyStruct;
    public override int GetHashCode() => 0;
}

[StructLayout(LayoutKind.Auto)]
public struct SgStBox<T> : IEquatable<SgStBox<T>>
{
    public T Value { get; set; }

    public bool Equals(SgStBox<T> other) => EqualityComparer<T>.Default.Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is SgStBox<T> other && Equals(other);
    public override int GetHashCode() => Value is null ? 0 : EqualityComparer<T>.Default.GetHashCode(Value);
}

[StructLayout(LayoutKind.Auto)]
public readonly record struct SgRange<T>(T Min, T Max);

public sealed class SgStructCollectionsHost
{
    public SgMutablePoint Direct { get; set; }
    public SgMutablePoint? Optional { get; set; }
    public SgMutablePoint[]? PointsArray { get; set; }
    public List<SgMutablePoint>? PointsList { get; set; }
    public List<SgMutablePoint?>? NullablePointsList { get; set; }
    public SgMutablePoint?[]? NullablePointsArray { get; set; }
    public ImmutableArray<SgMutablePoint> ImmutablePoints { get; set; }
    public ReadOnlyCollection<SgMutablePoint>? ReadOnlyPoints { get; set; }
    public HashSet<SgMutablePoint>? HashPoints { get; set; }
    public FrozenSet<SgMutablePoint>? FrozenPoints { get; set; }
    public Dictionary<string, SgMutablePoint>? PointDict { get; set; }
    public Dictionary<string, SgMutablePoint?>? NullablePointDict { get; set; }
    public FrozenDictionary<string, SgMutablePoint>? FrozenPointDict { get; set; }
    public ImmutableDictionary<string, SgMutablePoint>? ImmutablePointDict { get; set; }

    [XmlElement("Pt", IsUnwrapped = true)]
    public List<SgMutablePoint>? UnwrappedPoints { get; set; }

    [XmlElement("OptPt", IsUnwrapped = true)]
    public SgMutablePoint?[]? UnwrappedNullablePoints { get; set; }
}

public sealed class SgZeroAllocCollectionsHost
{
    public SgMutablePoint Direct { get; set; }
    public SgMutablePoint? Optional { get; set; }
    public SgMutablePoint[]? PointsArray { get; set; }
    public List<SgMutablePoint>? PointsList { get; set; }
    public List<SgMutablePoint?>? NullablePointsList { get; set; }
    public ImmutableArray<SgMutablePoint> ImmutablePoints { get; set; }
    public FrozenSet<SgMutablePoint>? FrozenPoints { get; set; }
    public Dictionary<string, SgMutablePoint>? PointDict { get; set; }
    public Dictionary<string, SgMutablePoint?>? NullablePointDict { get; set; }
}

public sealed class SgTuplesHost
{
    public KeyValuePair<string, int> Pair { get; set; }
    public KeyValuePair<string, int>? OptionalPair { get; set; }
    public List<KeyValuePair<string, int>>? Pairs { get; set; }
    public ValueTuple EmptyVt { get; set; }
    public ValueTuple<int> Vt1 { get; set; }
    public (int, string, bool) Vt3 { get; set; }
    public (int, string)? OptionalVt { get; set; }
    public (int, int, int, int, int, int, int, int) Vt8 { get; set; }
    public (int, int, int, int, int, int, int, int, string) Vt9 { get; set; }
    public Tuple<int>? Ref1 { get; set; }
    public Tuple<int, string>? Ref2 { get; set; }
    public Tuple<int, int, int, int, int, int, int, Tuple<int>>? Ref8 { get; set; }
    public Dictionary<string, (int, string)>? VtDict { get; set; }
    public Dictionary<string, Tuple<int, string>>? RefTupleDict { get; set; }
}

public sealed record SgRecordWithStructParam(
    SgStMoney Price,
    SgStMoney? Discount,
    [property: XmlElement("Tag", IsUnwrapped = true)] List<SgMutablePoint> Points,
    Dictionary<string, SgScalarRecord> Scores);

[StructLayout(LayoutKind.Auto)]
public struct SgImpureDefaultCtorStruct
{
    public static int CtorCount;
    public int Value { get; set; }

    public SgImpureDefaultCtorStruct()
    {
        Interlocked.Increment(ref CtorCount);
        Value = 7;
    }
}

[StructLayout(LayoutKind.Auto)]
public struct SgImpureParamCtorStruct
{
    public static int CtorCount;
    public int Value { get; }

    public SgImpureParamCtorStruct(int value)
    {
        Interlocked.Increment(ref CtorCount);
        Value = value;
    }
}

[StructLayout(LayoutKind.Auto)]
public struct SgMutatingGetterStruct
{
    private int _reads;

    public int Value
    {
        get
        {
            _reads++;
            return _reads;
        }
        set => _reads = value;
    }

    public int ReadCount => _reads;
}

public sealed class SgPrefixIntConverter : XmlConverter<int>
{
    public override int Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string raw = reader.ReadElementContentAsString();
        return raw.StartsWith("sg:", StringComparison.Ordinal)
            ? int.Parse(raw[3..], CultureInfo.InvariantCulture)
            : int.Parse(raw, CultureInfo.InvariantCulture);
    }

    public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options) =>
        writer.WriteString("sg:" + value.ToString(CultureInfo.InvariantCulture));
}

[StructLayout(LayoutKind.Auto)]
public struct SgStructWithLeafConverter : IEquatable<SgStructWithLeafConverter>
{
    public string? Label { get; set; }

    [XmlConverter(typeof(SgPrefixIntConverter))]
    public int Coded { get; set; }

    public bool Equals(SgStructWithLeafConverter other) => string.Equals(Label, other.Label, StringComparison.Ordinal) && Coded == other.Coded;
    public override bool Equals(object? obj) => obj is SgStructWithLeafConverter other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Label, Coded);
}

public sealed class SgNullableStructIgnoreHost
{
    public SgMutablePoint? Optional { get; set; }
    public SgMutablePoint? PresentDefault { get; set; }
}

public sealed class SgNonNullableStructIgnoreHost
{
    public SgMutablePoint Required { get; set; }
}

[StructLayout(LayoutKind.Auto)]
public struct SgQNameAttrAndElemStruct : IEquatable<SgQNameAttrAndElemStruct>
{
    [XmlAttribute("attrQ")]
    public XmlQualifiedName? AttrQ { get; set; }

    public XmlQualifiedName? ElemQ { get; set; }

    public bool Equals(SgQNameAttrAndElemStruct other) =>
        Equals(AttrQ, other.AttrQ) && Equals(ElemQ, other.ElemQ);
    public override bool Equals(object? obj) => obj is SgQNameAttrAndElemStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(AttrQ, ElemQ);
}

// =========================================================================
// DataContract Struct Models
// =========================================================================

[DataContract(Name = "SgDcZeroAllocStruct", Namespace = "")]
[StructLayout(LayoutKind.Auto)]
public struct SgDcZeroAllocStruct : IEquatable<SgDcZeroAllocStruct>
{
    [DataMember(Order = 0)]
    public int X { get; set; }

    [DataMember(Order = 1)]
    public long Y { get; set; }

    [DataMember(Order = 2)]
    public bool Flag { get; set; }

    public bool Equals(SgDcZeroAllocStruct other) => X == other.X && Y == other.Y && Flag == other.Flag;
    public override bool Equals(object? obj) => obj is SgDcZeroAllocStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y, Flag);
}

[DataContract(Name = "SgDcZeroAllocRecordStruct", Namespace = "")]
[StructLayout(LayoutKind.Auto)]
public readonly record struct SgDcZeroAllocRecordStruct(
    [property: DataMember(Order = 0)] int Id,
    [property: DataMember(Order = 1)] long Code);

[DataContract(Name = "SgDcScalarStruct", Namespace = "urn:sg-dc-struct")]
[StructLayout(LayoutKind.Auto)]
public struct SgDcScalarStruct : IEquatable<SgDcScalarStruct>
{
    [DataMember(Order = 0)]
    public int X { get; set; }

    [DataMember(Order = 1)]
    public long Y { get; set; }

    [DataMember(Order = 2)]
    public bool Flag { get; set; }

    public bool Equals(SgDcScalarStruct other) => X == other.X && Y == other.Y && Flag == other.Flag;
    public override bool Equals(object? obj) => obj is SgDcScalarStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y, Flag);
}

[DataContract(Name = "SgDcRecordStruct", Namespace = "urn:sg-dc-struct")]
[StructLayout(LayoutKind.Auto)]
public readonly record struct SgDcRecordStruct(
    [property: DataMember(Order = 0)] int Id,
    [property: DataMember(Order = 1)] long Code);

[DataContract(Name = "SgDcExplicitCtorStruct", Namespace = "urn:sg-dc-struct")]
[StructLayout(LayoutKind.Auto)]
public struct SgDcExplicitCtorStruct : IEquatable<SgDcExplicitCtorStruct>
{
    public static int ExplicitCtorCalls;

    [DataMember(Order = 0)]
    public int X { get; set; } = 42;

    [DataMember(Order = 1)]
    public string? Label { get; set; } = "should-not-seed";

    public SgDcExplicitCtorStruct()
    {
        Interlocked.Increment(ref ExplicitCtorCalls);
    }

    public bool Equals(SgDcExplicitCtorStruct other) => X == other.X && string.Equals(Label, other.Label, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is SgDcExplicitCtorStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Label);
}

[DataContract(Name = "SgDcStructHost", Namespace = "urn:sg-dc-struct")]
public sealed class SgDcStructHost
{
    [DataMember(Order = 0)]
    public SgDcScalarStruct Direct { get; set; }

    [DataMember(Order = 1, EmitDefaultValue = false)]
    public SgDcScalarStruct OmitIfDefault { get; set; }

    [DataMember(Order = 2)]
    public SgDcScalarStruct? Optional { get; set; }

    [DataMember(Order = 3)]
    public SgDcRecordStruct Rec { get; set; }

    [DataMember(Order = 4)]
    public List<SgDcScalarStruct>? Items { get; set; }

    [DataMember(Order = 5)]
    public List<SgDcScalarStruct?>? NullableItems { get; set; }

    [DataMember(Order = 6)]
    public Dictionary<string, SgDcScalarStruct>? Map { get; set; }

    [DataMember(Order = 7)]
    public Dictionary<string, SgDcScalarStruct?>? NullableMap { get; set; }
}

[DataContract(Name = "SgDcRequiredOmitDefaultHost", Namespace = "urn:sg-dc-struct")]
public sealed class SgDcRequiredOmitDefaultHost
{
    [DataMember(Order = 0, IsRequired = true, EmitDefaultValue = false)]
    public SgDcScalarStruct RequiredStruct { get; set; }
}

[StructLayout(LayoutKind.Auto)]
public struct SgStructWithExtensionData
{
    public int Id { get; set; }

    [XmlExtensionData]
    public Dictionary<string, string>? Extra { get; set; }
}

[StructLayout(LayoutKind.Auto)]
public struct SgStructWithIgnoredRefProp
{
    private static int s_backing = 7;

    public int Id { get; set; }

    [XmlIgnore]
    public ref int IgnoredRef => ref s_backing;
}

#endregion

#region Source-Generated Contexts

[XmlSerializable(typeof(SgMutablePoint))]
[XmlSerializable(typeof(SgMutablePoint?))]
[XmlSerializable(typeof(SgScalarRecord))]
[XmlSerializable(typeof(SgScalarRecord?))]
[XmlSerializable(typeof(SgStMoney))]
[XmlSerializable(typeof(SgOrderSpan))]
[XmlSerializable(typeof(SgReadOnlyVec))]
[XmlSerializable(typeof(SgNestedStruct))]
[XmlSerializable(typeof(SgExplicitDefaultStruct))]
[XmlSerializable(typeof(SgExplicitScalarDefaultStruct))]
[XmlSerializable(typeof(SgInitOnlyScalarStruct))]
[XmlSerializable(typeof(SgSeededInitStruct))]
[XmlSerializable(typeof(SgRequiredMemberStruct))]
[XmlSerializable(typeof(SgSetsRequiredStruct))]
[XmlSerializable(typeof(SgMultiCtorMarkedStruct))]
[XmlSerializable(typeof(SgDefaultValueAttrStruct))]
[XmlSerializable(typeof(SgFieldAndAttrStruct))]
[XmlSerializable(typeof(SgAttrTextStruct))]
[XmlSerializable(typeof(SgCompactMoney))]
[XmlSerializable(typeof(SgEmptyStruct))]
[XmlSerializable(typeof(SgStBox<int>))]
[XmlSerializable(typeof(SgStBox<SgStMoney>))]
[XmlSerializable(typeof(SgRange<DateOnly>))]
[XmlSerializable(typeof(KeyValuePair<int, long>))]
[XmlSerializable(typeof(KeyValuePair<string, int>))]
[XmlSerializable(typeof(KeyValuePair<string, int>?))]
[XmlSerializable(typeof(ValueTuple))]
[XmlSerializable(typeof(ValueTuple<int>))]
[XmlSerializable(typeof((int, long, bool)))]
[XmlSerializable(typeof((int, string, decimal)))]
[XmlSerializable(typeof((int, int, int, int, int, int, int, int)))]
[XmlSerializable(typeof((int, int, int, int, int, int, int, int, string)))]
[XmlSerializable(typeof(Tuple<int>))]
[XmlSerializable(typeof(Tuple<int, string>))]
[XmlSerializable(typeof(Tuple<int, int, int, int, int, int, int, Tuple<int>>))]
[XmlSerializable(typeof(SgStructCollectionsHost))]
[XmlSerializable(typeof(SgZeroAllocCollectionsHost))]
[XmlSerializable(typeof(SgTuplesHost))]
[XmlSerializable(typeof(SgRecordWithStructParam))]
[XmlSerializable(typeof(SgImpureDefaultCtorStruct))]
[XmlSerializable(typeof(SgImpureParamCtorStruct))]
[XmlSerializable(typeof(SgMutatingGetterStruct))]
[XmlSerializable(typeof(SgStructWithLeafConverter))]
[XmlSerializable(typeof(SgNullableStructIgnoreHost))]
[XmlSerializable(typeof(SgNonNullableStructIgnoreHost))]
[XmlSerializable(typeof(SgQNameAttrAndElemStruct))]
[XmlSerializable(typeof(SgStructWithExtensionData))]
[XmlSerializable(typeof(SgStructWithIgnoredRefProp))]
[XmlSerializable(typeof(SgMutablePoint[]))]
[XmlSerializable(typeof(List<SgMutablePoint>))]
[XmlSerializable(typeof(List<SgMutablePoint?>))]
[XmlSerializable(typeof(SgMutablePoint?[]))]
[XmlSerializable(typeof(ImmutableArray<SgMutablePoint>))]
[XmlSerializable(typeof(ReadOnlyCollection<SgMutablePoint>))]
[XmlSerializable(typeof(HashSet<SgMutablePoint>))]
[XmlSerializable(typeof(FrozenSet<SgMutablePoint>))]
[XmlSerializable(typeof(Dictionary<string, SgMutablePoint>))]
[XmlSerializable(typeof(Dictionary<string, SgMutablePoint?>))]
[XmlSerializable(typeof(FrozenDictionary<string, SgMutablePoint>))]
[XmlSerializable(typeof(ImmutableDictionary<string, SgMutablePoint>))]
public partial class SgStructDefaultContext : XmlSerializerContext;

[XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]
[XmlSerializable(typeof(SgSeededInitStruct))]
[XmlSerializable(typeof(SgExplicitDefaultStruct))]
public partial class SgStructPreserveInitContext : XmlSerializerContext;

#pragma warning disable CXML2051 // Explicitly verifies Metadata-mode parity alongside Default mode.
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(SgMutablePoint))]
[XmlSerializable(typeof(SgScalarRecord))]
[XmlSerializable(typeof(SgStMoney))]
[XmlSerializable(typeof(SgOrderSpan))]
[XmlSerializable(typeof(SgReadOnlyVec))]
[XmlSerializable(typeof(SgNestedStruct))]
[XmlSerializable(typeof(SgExplicitDefaultStruct))]
[XmlSerializable(typeof(SgInitOnlyScalarStruct))]
[XmlSerializable(typeof(SgSeededInitStruct))]
[XmlSerializable(typeof(SgSetsRequiredStruct))]
[XmlSerializable(typeof(SgMultiCtorMarkedStruct))]
[XmlSerializable(typeof(SgDefaultValueAttrStruct))]
[XmlSerializable(typeof(SgFieldAndAttrStruct))]
[XmlSerializable(typeof(SgAttrTextStruct))]
[XmlSerializable(typeof(SgCompactMoney))]
[XmlSerializable(typeof(SgEmptyStruct))]
[XmlSerializable(typeof(SgStBox<int>))]
[XmlSerializable(typeof(SgStBox<SgStMoney>))]
[XmlSerializable(typeof(SgRange<DateOnly>))]
[XmlSerializable(typeof(KeyValuePair<int, long>))]
[XmlSerializable(typeof(KeyValuePair<string, int>))]
[XmlSerializable(typeof(ValueTuple))]
[XmlSerializable(typeof(ValueTuple<int>))]
[XmlSerializable(typeof((int, long, bool)))]
[XmlSerializable(typeof((int, int, int, int, int, int, int, int)))]
[XmlSerializable(typeof((int, int, int, int, int, int, int, int, string)))]
[XmlSerializable(typeof(Tuple<int>))]
[XmlSerializable(typeof(Tuple<int, string>))]
[XmlSerializable(typeof(Tuple<int, int, int, int, int, int, int, Tuple<int>>))]
[XmlSerializable(typeof(SgStructCollectionsHost))]
[XmlSerializable(typeof(SgTuplesHost))]
[XmlSerializable(typeof(SgRecordWithStructParam))]
[XmlSerializable(typeof(SgStructWithLeafConverter))]
[XmlSerializable(typeof(SgQNameAttrAndElemStruct))]
[XmlSerializable(typeof(SgMutatingGetterStruct))]
[XmlSerializable(typeof(SgStructWithExtensionData))]
[XmlSerializable(typeof(SgStructWithIgnoredRefProp))]
[XmlSerializable(typeof(List<SgMutablePoint>))]
[XmlSerializable(typeof(List<SgMutablePoint?>))]
[XmlSerializable(typeof(Dictionary<string, SgMutablePoint>))]
[XmlSerializable(typeof(Dictionary<string, SgMutablePoint?>))]
public partial class SgStructMetadataContext : XmlSerializerContext;
#pragma warning restore CXML2051

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(SgDcZeroAllocStruct))]
[XmlSerializable(typeof(SgDcZeroAllocRecordStruct))]
[XmlSerializable(typeof(SgDcScalarStruct))]
[XmlSerializable(typeof(SgDcRecordStruct))]
[XmlSerializable(typeof(SgDcExplicitCtorStruct))]
[XmlSerializable(typeof(SgDcStructHost))]
[XmlSerializable(typeof(SgDcRequiredOmitDefaultHost))]
public partial class SgDcStructDefaultContext : XmlSerializerContext;

#pragma warning disable CXML2051 // Explicitly verifies DataContract Metadata-mode parity alongside Default mode.
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata, UseDataContractAttributes = true)]
[XmlSerializable(typeof(SgDcScalarStruct))]
[XmlSerializable(typeof(SgDcRecordStruct))]
[XmlSerializable(typeof(SgDcExplicitCtorStruct))]
[XmlSerializable(typeof(SgDcStructHost))]
[XmlSerializable(typeof(SgDcRequiredOmitDefaultHost))]
public partial class SgDcStructMetadataContext : XmlSerializerContext;
#pragma warning restore CXML2051

#endregion

public sealed class SourceGenStructAndTupleTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> s_references = CoreXml.TestSupport.RoslynTestReferences.Full;

    #region Direct Fast-Path Engagement, IXmlTypedFastPath<T> & Parity

    [Test]
    public void SourceGen_DirectFastPath_And_TypedInterface_Engage_Across_All_Struct_And_Tuple_Shapes()
    {
        var defCtx = SgStructDefaultContext.Default;
        var metaCtx = SgStructMetadataContext.Default;

        // Verify IXmlTypedFastPath<T> and IXmlTypedFastPath<T?> are directly implemented on generated contexts
        defCtx.ShouldBeAssignableTo<IXmlTypedFastPath<SgMutablePoint>>();
        defCtx.ShouldBeAssignableTo<IXmlTypedFastPath<SgMutablePoint?>>();
        defCtx.ShouldBeAssignableTo<IXmlTypedFastPath<SgScalarRecord>>();
        defCtx.ShouldBeAssignableTo<IXmlTypedFastPath<SgScalarRecord?>>();
        defCtx.ShouldBeAssignableTo<IXmlTypedFastPath<KeyValuePair<int, long>>>();
        defCtx.ShouldBeAssignableTo<IXmlTypedFastPath<KeyValuePair<int, long>?>>();
        defCtx.ShouldBeAssignableTo<IXmlTypedFastPath<ValueTuple>>();
        defCtx.ShouldBeAssignableTo<IXmlTypedFastPath<(int, long, bool)>>();
        defCtx.ShouldBeAssignableTo<IXmlTypedFastPath<(int, int, int, int, int, int, int, int, string)>>();

        VerifyShapeParity(new SgMutablePoint { X = 10, Y = -20, Active = true }, defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity<SgMutablePoint?>(new SgMutablePoint { X = 10, Y = -20, Active = true }, defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity<SgMutablePoint?>(null, defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgScalarRecord(1, 2L, 3.5m, true), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity<SgScalarRecord?>(null, defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgStMoney(19.95m, "USD"), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgOrderSpan(new SgStMoney(10m, "USD"), new SgStMoney(1m, "USD")), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgOrderSpan(new SgStMoney(10m, "USD"), null), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgReadOnlyVec(3, -4), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgNestedStruct
        {
            Start = new SgMutablePoint { X = 1, Y = 2, Active = true },
            End = new SgMutablePoint { X = 3, Y = 4, Active = false },
            Weight = 9
        }, defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgExplicitDefaultStruct { X = 5, Tag = "custom" }, defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgInitOnlyScalarStruct { A = 77, B = 88L }, defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgSetsRequiredStruct(9, "req"), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgMultiCtorMarkedStruct(8, "chosen"), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgAttrTextStruct { Code = "A1", Body = "hello <world>" }, defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgCompactMoney("EUR", 12.5m), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgEmptyStruct(), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgStBox<int> { Value = 55 }, defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgStBox<SgStMoney> { Value = new SgStMoney(4.25m, "GBP") }, defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new SgRange<DateOnly>(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new KeyValuePair<int, long>(7, 999L), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(new KeyValuePair<string, int>("k", 42), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity<KeyValuePair<string, int>?>(new KeyValuePair<string, int>("k", 42), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity<KeyValuePair<string, int>?>(null, defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(default(ValueTuple), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(ValueTuple.Create(42), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity((1, 2L, true), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity((1, "two", 3m), defCtx, null, expectTypedInterface: true);
        VerifyShapeParity((1, 2, 3, 4, 5, 6, 7, 8), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity((1, 2, 3, 4, 5, 6, 7, 8, "nine"), defCtx, metaCtx, expectTypedInterface: true);
        VerifyShapeParity(Tuple.Create(42), defCtx, metaCtx, expectTypedInterface: false);
        VerifyShapeParity(Tuple.Create(7, "seven"), defCtx, metaCtx, expectTypedInterface: false);
        VerifyShapeParity(Tuple.Create(1, 2, 3, 4, 5, 6, 7, 8), defCtx, metaCtx, expectTypedInterface: false);

        // Field-bearing struct with [XmlIncludeMember] + [XmlAttribute] + [XmlPropertyOrder] + WhenReading
        var fieldVal = new SgFieldAndAttrStruct { Id = 5, Name = "alpha", Priority = 9, RawCode = 321, WriteOnlyNote = "omitOnRead" };
        defCtx.TrySerialize(typeof(SgFieldAndAttrStruct), fieldVal, out byte[]? fieldBytes).ShouldBeTrue();
        string expectedFieldXml = S.Serialize(fieldVal);
        Encoding.UTF8.GetString(fieldBytes!).ShouldBe(expectedFieldXml);
        S.Serialize(fieldVal, metaCtx).ShouldBe(expectedFieldXml);
        defCtx.TryDeserialize(typeof(SgFieldAndAttrStruct), fieldBytes!, out object? fieldRaw).ShouldBeTrue();
        var fieldRead = fieldRaw.ShouldBeOfType<SgFieldAndAttrStruct>();
        fieldRead.Id.ShouldBe(5);
        fieldRead.Name.ShouldBe("alpha");
        fieldRead.Priority.ShouldBe(9);
        fieldRead.RawCode.ShouldBe(321);
        fieldRead.WriteOnlyNote.ShouldBeNull();
        var fieldCore = ReadViaCoreReader<SgFieldAndAttrStruct>(fieldBytes!, defCtx, expectFastPath: true);
        fieldCore.ShouldBe(fieldRead);
    }

    private static void VerifyShapeParity<T>(T value, XmlSerializerContext defCtx, XmlSerializerContext? metaCtx, bool expectTypedInterface)
    {
        if (expectTypedInterface)
            defCtx.ShouldBeAssignableTo<IXmlTypedFastPath<T>>();

        // 1. Direct TrySerialize (bytes, IBufferWriter, Stream, string, CoreXmlWriter)
        defCtx.TrySerialize(typeof(T), value, out byte[]? bytes).ShouldBeTrue($"TrySerialize(byte[]) declined for {typeof(T)}");
        string fastXml = Encoding.UTF8.GetString(bytes!);

        var bw = new ArrayBufferWriter<byte>(256);
        defCtx.TrySerialize(typeof(T), value, bw).ShouldBeTrue($"TrySerialize(IBufferWriter) declined for {typeof(T)}");
        Encoding.UTF8.GetString(bw.WrittenSpan).ShouldBe(fastXml);

        defCtx.TrySerializeToString(typeof(T), value, out string? fastStr).ShouldBeTrue($"TrySerializeToString declined for {typeof(T)}");
        fastStr.ShouldBe(fastXml);

        string coreWriterXml = WriteViaCoreWriter(value, defCtx, expectFastPath: true);
        coreWriterXml.ShouldBe(fastXml);

        // 2. Byte-for-byte parity vs Reflection AND Metadata mode
        string reflectionXml = S.Serialize(value);
        fastXml.ShouldBe(reflectionXml);
        if (metaCtx is not null)
            S.Serialize(value, metaCtx).ShouldBe(reflectionXml);

        // 3. Public generic context APIs (zero-boxing IXmlTypedFastPath<T> path for value types)
        S.Serialize(value, defCtx).ShouldBe(reflectionXml);
        S.SerializeToUtf8Bytes(value, defCtx).ShouldBe(bytes!);
        using (var ms = new MemoryStream())
        {
            S.Serialize(ms, value, defCtx);
            Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(fastXml);
            ms.Position = 0;
            S.Deserialize<T>(ms, defCtx).ShouldBe(value);
        }

        // 4. Direct TryDeserialize (UTF-8 span + CoreXmlReader) + public Deserialize<T> parity
        defCtx.TryDeserialize(typeof(T), bytes!, out object? fastObj).ShouldBeTrue($"TryDeserialize(span) declined for {typeof(T)}");
        ((T?)fastObj).ShouldBe(value);

        T? coreRead = ReadViaCoreReader<T>(bytes!, defCtx, expectFastPath: true);
        coreRead.ShouldBe(value);

        S.Deserialize<T>(bytes!.AsSpan(), defCtx).ShouldBe(value);
        S.Deserialize<T>(fastXml, defCtx).ShouldBe(value);
        S.Deserialize<T>(fastXml.AsSpan(), defCtx).ShouldBe(value);
        if (metaCtx is not null)
            S.Deserialize<T>(bytes!.AsSpan(), metaCtx).ShouldBe(value);
    }

    #endregion

    #region Zero-Boxing / 0-Byte Allocation Proof (XmlSerializer + DataContract)

    [Test]
    public void ZeroBoxing_SourceGen_WriteAndRead_AllocateZeroBytes_XmlSerializer_And_DataContract()
    {
        var defCtx = SgStructDefaultContext.Default;
        var omitNullCtx = new SgStructDefaultContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull });
        var dcCtx = SgDcStructDefaultContext.Default;

        // 1. XmlSerializer user mutable struct
        AssertZeroAllocWriteAndRead(new SgMutablePoint { X = 123, Y = -456789L, Active = true }, defCtx);

        // 2. XmlSerializer readonly record struct
        AssertZeroAllocWriteAndRead(new SgScalarRecord(17, 9876543210L, 123.45m, true), defCtx);

        // 3. XmlSerializer C# 10 explicit public parameterless ctor struct
        AssertZeroAllocWriteAndRead(new SgExplicitScalarDefaultStruct { X = 77, Y = 88L }, defCtx);

        // 4. XmlSerializer init-only struct
        AssertZeroAllocWriteAndRead(new SgInitOnlyScalarStruct { A = 5, B = 600L }, defCtx);

        // 5. Nested struct inside struct (both non-null and omitted-null Nullable<TStruct>)
        AssertZeroAllocWriteAndRead(new SgNestedStruct
        {
            Start = new SgMutablePoint { X = 1, Y = 2, Active = true },
            End = new SgMutablePoint { X = 3, Y = 4, Active = false },
            Weight = 42
        }, defCtx);
        AssertZeroAllocWriteAndRead(new SgNestedStruct
        {
            Start = new SgMutablePoint { X = 5, Y = 6, Active = false },
            End = null,
            Weight = 11
        }, omitNullCtx);

        // 6. Nullable<TStruct> (BOTH non-null AND null -> 0 bytes Write & 0 bytes Read!)
        AssertZeroAllocWriteAndRead<SgMutablePoint?>(new SgMutablePoint { X = 7, Y = 8, Active = true }, defCtx);
        AssertZeroAllocWriteAndRead<SgMutablePoint?>(null, defCtx);
        AssertZeroAllocWriteAndRead<SgScalarRecord?>(new SgScalarRecord(1, 2L, 3m, false), defCtx);
        AssertZeroAllocWriteAndRead<SgScalarRecord?>(null, defCtx);

        // 7. KeyValuePair<int, long> & ValueTuple (0-arity, 3-arity, 8-arity nested TRest)
        AssertZeroAllocWriteAndRead(new KeyValuePair<int, long>(9, 999999L), defCtx);
        AssertZeroAllocWriteAndRead(default(ValueTuple), defCtx);
        AssertZeroAllocWriteAndRead((42, -99L, true), defCtx);
        AssertZeroAllocWriteAndRead((1, 2, 3, 4, 5, 6, 7, 8), defCtx);

        // 8. DataContract [DataContract] struct, readonly record struct, AND Nullable<DcStruct> (non-null & null)
        //    Namespace = "" exercises zero-alloc on BOTH Write & Read; namespaced DC struct proves 0-alloc Write & canonical nil 0-alloc Write+Read!
        AssertZeroAllocWriteAndRead(new SgDcZeroAllocStruct { X = 10, Y = 200L, Flag = true }, dcCtx);
        AssertZeroAllocWriteAndRead<SgDcZeroAllocStruct?>(new SgDcZeroAllocStruct { X = 11, Y = 201L, Flag = false }, dcCtx);
        AssertZeroAllocWriteAndRead<SgDcZeroAllocStruct?>(null, dcCtx);
        AssertZeroAllocWriteAndRead(new SgDcZeroAllocRecordStruct(42, 9999L), dcCtx);
        AssertZeroAllocWriteAndRead<SgDcZeroAllocRecordStruct?>(null, dcCtx);
        AssertZeroAllocWrite(new SgDcScalarStruct { X = 10, Y = 200L, Flag = true }, dcCtx);
        AssertZeroAllocWriteAndRead<SgDcScalarStruct?>(null, dcCtx);
        AssertZeroAllocWrite(new SgDcRecordStruct(42, 9999L), dcCtx);
        AssertZeroAllocWriteAndRead<SgDcRecordStruct?>(null, dcCtx);

        // 9. Zero-boxing Write of collections & dictionaries of structs + Nullable<TStruct>
        var host = new SgZeroAllocCollectionsHost
        {
            Direct = new SgMutablePoint { X = 1, Y = 2, Active = true },
            Optional = new SgMutablePoint { X = 3, Y = 4, Active = false },
            PointsArray = [new SgMutablePoint { X = 5, Y = 6, Active = true }, new SgMutablePoint { X = 7, Y = 8, Active = false }],
            PointsList = [new SgMutablePoint { X = 9, Y = 10, Active = true }],
            NullablePointsList = [null, new SgMutablePoint { X = 11, Y = 12, Active = false }],
            ImmutablePoints = [new SgMutablePoint { X = 13, Y = 14, Active = true }],
            FrozenPoints = FrozenSet.ToFrozenSet([new SgMutablePoint { X = 15, Y = 16, Active = true }]),
            PointDict = new Dictionary<string, SgMutablePoint>(StringComparer.Ordinal)
            {
                ["a"] = new SgMutablePoint { X = 17, Y = 18, Active = true },
                ["b"] = new SgMutablePoint { X = 19, Y = 20, Active = false }
            },
            NullablePointDict = new Dictionary<string, SgMutablePoint?>(StringComparer.Ordinal)
            {
                ["x"] = null,
                ["y"] = new SgMutablePoint { X = 21, Y = 22, Active = true }
            }
        };

        var writer = new ArrayBufferWriter<byte>(8192);
        for (int i = 0; i < 6; i++)
        {
            writer.ResetWrittenCount();
            S.Serialize(writer, host, defCtx);
        }

        long beforeColWrite = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++)
        {
            writer.ResetWrittenCount();
            S.Serialize(writer, host, defCtx);
        }
        long colWriteAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeColWrite;
        colWriteAlloc.ShouldBe(0L);
    }

    private static void AssertZeroAllocWriteAndRead<T>(T value, XmlSerializerContext ctx)
    {
        ctx.ShouldBeAssignableTo<IXmlTypedFastPath<T>>();

        var writer = new ArrayBufferWriter<byte>(4096);
        for (int i = 0; i < 6; i++)
        {
            writer.ResetWrittenCount();
            S.Serialize(writer, value, ctx);
        }
        byte[] payload = writer.WrittenSpan.ToArray();
        for (int i = 0; i < 6; i++)
        {
            T? warmed = S.Deserialize<T>(payload.AsSpan(), ctx);
            warmed.ShouldBe(value);
        }

        // Measure Write over 50 iterations -> MUST be 0 bytes allocated!
        long beforeWrite = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++)
        {
            writer.ResetWrittenCount();
            S.Serialize(writer, value, ctx);
        }
        long writeAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeWrite;
        (writeAlloc == 0L).ShouldBeTrue($"Expected 0 bytes allocated writing {typeof(T)} via SourceGen, got {writeAlloc} bytes.");

        // Measure Read over 50 iterations -> MUST be 0 bytes allocated!
        ReadOnlySpan<byte> span = payload;
        long beforeRead = GC.GetAllocatedBytesForCurrentThread();
        T? last = default;
        for (int i = 0; i < 50; i++)
        {
            last = S.Deserialize<T>(span, ctx);
        }
        long readAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeRead;
        last.ShouldBe(value);
        (readAlloc == 0L).ShouldBeTrue($"Expected 0 bytes allocated reading {typeof(T)} via SourceGen, got {readAlloc} bytes.");
    }

    private static void AssertZeroAllocWrite<T>(T value, XmlSerializerContext ctx)
    {
        ctx.ShouldBeAssignableTo<IXmlTypedFastPath<T>>();

        var writer = new ArrayBufferWriter<byte>(4096);
        for (int i = 0; i < 6; i++)
        {
            writer.ResetWrittenCount();
            S.Serialize(writer, value, ctx);
        }

        long beforeWrite = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++)
        {
            writer.ResetWrittenCount();
            S.Serialize(writer, value, ctx);
        }
        long writeAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeWrite;
        (writeAlloc == 0L).ShouldBeTrue($"Expected 0 bytes allocated writing {typeof(T)} via SourceGen, got {writeAlloc} bytes.");
    }

    #endregion

    #region Collections, Dictionaries, Unwrapped, Root Collections & Tuples

    [Test]
    public async Task SourceGen_Collections_Dictionaries_Unwrapped_RootCollections_And_Tuples_Parity()
    {
        var defCtx = SgStructDefaultContext.Default;
        var metaCtx = SgStructMetadataContext.Default;

        var host = new SgStructCollectionsHost
        {
            Direct = new SgMutablePoint { X = 1, Y = 2, Active = true },
            Optional = new SgMutablePoint { X = 3, Y = 4, Active = false },
            PointsArray = [new SgMutablePoint { X = 5, Y = 6, Active = true }, new SgMutablePoint { X = 7, Y = 8, Active = false }],
            PointsList = [new SgMutablePoint { X = 9, Y = 10, Active = true }],
            NullablePointsList = [null, new SgMutablePoint { X = 11, Y = 12, Active = false }],
            NullablePointsArray = [new SgMutablePoint { X = 13, Y = 14, Active = true }, null],
            ImmutablePoints = [new SgMutablePoint { X = 15, Y = 16, Active = true }],
            ReadOnlyPoints = new ReadOnlyCollection<SgMutablePoint>([new SgMutablePoint { X = 17, Y = 18, Active = false }]),
            HashPoints = [new SgMutablePoint { X = 19, Y = 20, Active = true }],
            FrozenPoints = FrozenSet.ToFrozenSet([new SgMutablePoint { X = 21, Y = 22, Active = false }]),
            PointDict = new Dictionary<string, SgMutablePoint>(StringComparer.Ordinal)
            {
                ["p1"] = new SgMutablePoint { X = 23, Y = 24, Active = true },
                ["p2"] = new SgMutablePoint { X = 25, Y = 26, Active = false }
            },
            NullablePointDict = new Dictionary<string, SgMutablePoint?>(StringComparer.Ordinal)
            {
                ["nil"] = null,
                ["val"] = new SgMutablePoint { X = 27, Y = 28, Active = true }
            },
            FrozenPointDict = FrozenDictionary.ToFrozenDictionary([new KeyValuePair<string, SgMutablePoint>("fk", new SgMutablePoint { X = 29, Y = 30, Active = true })]),
            ImmutablePointDict = ImmutableDictionary.CreateRange([new KeyValuePair<string, SgMutablePoint>("ik", new SgMutablePoint { X = 31, Y = 32, Active = false })]),
            UnwrappedPoints = [new SgMutablePoint { X = 33, Y = 34, Active = true }, new SgMutablePoint { X = 35, Y = 36, Active = false }],
            UnwrappedNullablePoints = [null, new SgMutablePoint { X = 37, Y = 38, Active = true }]
        };

        defCtx.TrySerialize(typeof(SgStructCollectionsHost), host, out byte[]? utf8).ShouldBeTrue();
        string fastXml = Encoding.UTF8.GetString(utf8!);
        fastXml.ShouldBe(S.Serialize(host));
        S.Serialize(host, metaCtx).ShouldBe(fastXml);
        WriteViaCoreWriter(host, defCtx, expectFastPath: true).ShouldBe(fastXml);
        (await WriteViaPipeAsync(host, defCtx, expectFastPath: true)).ShouldBe(fastXml);

        defCtx.TryDeserialize(typeof(SgStructCollectionsHost), utf8!, out object? obj).ShouldBeTrue();
        var copy = obj.ShouldBeOfType<SgStructCollectionsHost>();
        var coreCopy = ReadViaCoreReader<SgStructCollectionsHost>(utf8!, defCtx, expectFastPath: true)!;
        var metaCopy = S.Deserialize<SgStructCollectionsHost>(utf8!, metaCtx)!;
        foreach (var c in new[] { copy, coreCopy, metaCopy })
        {
            c.Direct.ShouldBe(host.Direct);
            c.Optional.ShouldBe(host.Optional);
            c.PointsArray.ShouldBe(host.PointsArray);
            c.PointsList.ShouldBe(host.PointsList);
            c.NullablePointsList.ShouldBe(host.NullablePointsList);
            c.NullablePointsArray.ShouldBe(host.NullablePointsArray);
            c.ImmutablePoints.ShouldBe<SgMutablePoint>(host.ImmutablePoints);
            c.ReadOnlyPoints.ShouldBe(host.ReadOnlyPoints);
            c.HashPoints!.SetEquals(host.HashPoints).ShouldBeTrue();
            c.FrozenPoints!.SetEquals(host.FrozenPoints).ShouldBeTrue();
            c.PointDict.ShouldBe(host.PointDict);
            c.NullablePointDict.ShouldBe(host.NullablePointDict);
            c.FrozenPointDict!["fk"].ShouldBe(host.FrozenPointDict["fk"]);
            c.ImmutablePointDict!["ik"].ShouldBe(host.ImmutablePointDict["ik"]);
            c.UnwrappedPoints.ShouldBe(host.UnwrappedPoints);
            c.UnwrappedNullablePoints.ShouldBe(host.UnwrappedNullablePoints);
        }

        // Parameterized record containing struct, Nullable<TStruct>, unwrapped struct list, and struct dictionary
        var rec = new SgRecordWithStructParam(
            new SgStMoney(50m, "USD"),
            null,
            [new SgMutablePoint { X = 1, Y = 2, Active = true }],
            new Dictionary<string, SgScalarRecord>(StringComparer.Ordinal) { ["s1"] = new SgScalarRecord(1, 2L, 3m, true) });
        defCtx.TrySerialize(typeof(SgRecordWithStructParam), rec, out byte[]? recBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(recBytes!).ShouldBe(S.Serialize(rec));
        defCtx.TryDeserialize(typeof(SgRecordWithStructParam), recBytes!, out object? recObj).ShouldBeTrue();
        var recCopy = recObj.ShouldBeOfType<SgRecordWithStructParam>();
        recCopy.Price.ShouldBe(rec.Price);
        recCopy.Discount.ShouldBeNull();
        recCopy.Points.ShouldBe(rec.Points);
        recCopy.Scores.ShouldBe(rec.Scores);
        ReadViaCoreReader<SgRecordWithStructParam>(recBytes!, defCtx, expectFastPath: true)!.Price.ShouldBe(rec.Price);

        // Root collections & dictionaries of structs + Nullable<TStruct>
        AssertRootCollectionSourceGen<SgMutablePoint[]>([new SgMutablePoint { X = 1, Y = 2, Active = true }, new SgMutablePoint { X = 3, Y = 4, Active = false }], defCtx);
        AssertRootCollectionSourceGen<List<SgMutablePoint>>([new SgMutablePoint { X = 5, Y = 6, Active = true }], defCtx, metaCtx);
        AssertRootCollectionSourceGen<List<SgMutablePoint?>>([null, new SgMutablePoint { X = 7, Y = 8, Active = false }], defCtx, metaCtx);
        AssertRootCollectionSourceGen<SgMutablePoint?[]>([new SgMutablePoint { X = 9, Y = 10, Active = true }, null], defCtx);
        AssertRootCollectionSourceGen<ImmutableArray<SgMutablePoint>>([new SgMutablePoint { X = 11, Y = 12, Active = true }], defCtx);
        AssertRootCollectionSourceGen<ReadOnlyCollection<SgMutablePoint>>(new([new SgMutablePoint { X = 13, Y = 14, Active = false }]), defCtx);
        AssertRootCollectionSourceGen<HashSet<SgMutablePoint>>([new SgMutablePoint { X = 15, Y = 16, Active = true }], defCtx);
        AssertRootCollectionSourceGen<FrozenSet<SgMutablePoint>>(FrozenSet.ToFrozenSet([new SgMutablePoint { X = 17, Y = 18, Active = false }]), defCtx);
        var rootDict = new Dictionary<string, SgMutablePoint>(StringComparer.Ordinal) { ["a"] = new SgMutablePoint { X = 1, Y = 2, Active = true } };
        AssertRootCollectionSourceGen(rootDict, defCtx, metaCtx);
        AssertRootCollectionSourceGen(new Dictionary<string, SgMutablePoint?>(StringComparer.Ordinal) { ["nil"] = null, ["ok"] = new SgMutablePoint { X = 5, Y = 6, Active = true } }, defCtx, metaCtx);
        AssertRootCollectionSourceGen(FrozenDictionary.ToFrozenDictionary(rootDict), defCtx);
        AssertRootCollectionSourceGen(ImmutableDictionary.CreateRange(rootDict), defCtx);

        // Tuples & KeyValuePair host across all arities
        var tHost = new SgTuplesHost
        {
            Pair = new KeyValuePair<string, int>("k", 123),
            OptionalPair = new KeyValuePair<string, int>("opt", 456),
            Pairs = [new KeyValuePair<string, int>("a", 1), new KeyValuePair<string, int>("b", 2)],
            EmptyVt = default,
            Vt1 = ValueTuple.Create(7),
            Vt3 = (10, "ten", true),
            OptionalVt = null,
            Vt8 = (1, 2, 3, 4, 5, 6, 7, 8),
            Vt9 = (1, 2, 3, 4, 5, 6, 7, 8, "nine"),
            Ref1 = Tuple.Create(11),
            Ref2 = Tuple.Create(22, "twenty-two"),
            Ref8 = Tuple.Create(1, 2, 3, 4, 5, 6, 7, 8),
            VtDict = new Dictionary<string, (int, string)>(StringComparer.Ordinal) { ["x"] = (1, "a"), ["y"] = (2, "b") },
            RefTupleDict = new Dictionary<string, Tuple<int, string>>(StringComparer.Ordinal) { ["r"] = Tuple.Create(9, "nine") }
        };
        defCtx.TrySerialize(typeof(SgTuplesHost), tHost, out byte[]? tBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(tBytes!).ShouldBe(S.Serialize(tHost));
        S.Serialize(tHost, metaCtx).ShouldBe(S.Serialize(tHost));
        defCtx.TryDeserialize(typeof(SgTuplesHost), tBytes!, out object? tObj).ShouldBeTrue();
        var tCopy = tObj.ShouldBeOfType<SgTuplesHost>();
        var tCore = ReadViaCoreReader<SgTuplesHost>(tBytes!, defCtx, expectFastPath: true)!;
        var tMeta = S.Deserialize<SgTuplesHost>(tBytes!, metaCtx)!;
        foreach (var tc in new[] { tCopy, tCore, tMeta })
        {
            tc.Pair.ShouldBe(tHost.Pair);
            tc.OptionalPair.ShouldBe(tHost.OptionalPair);
            tc.Pairs.ShouldBe(tHost.Pairs);
            tc.EmptyVt.ShouldBe(tHost.EmptyVt);
            tc.Vt1.ShouldBe(tHost.Vt1);
            tc.Vt3.ShouldBe(tHost.Vt3);
            tc.OptionalVt.ShouldBeNull();
            tc.Vt8.ShouldBe(tHost.Vt8);
            tc.Vt9.ShouldBe(tHost.Vt9);
            tc.Ref1.ShouldBe(tHost.Ref1);
            tc.Ref2.ShouldBe(tHost.Ref2);
            tc.Ref8.ShouldBe(tHost.Ref8);
            tc.VtDict.ShouldBe(tHost.VtDict);
            tc.RefTupleDict.ShouldBe(tHost.RefTupleDict);
        }
    }

    private static void AssertRootCollectionSourceGen<T>(T value, XmlSerializerContext defCtx, XmlSerializerContext? metaCtx = null)
    {
        defCtx.TrySerialize(typeof(T), value, out byte[]? utf8).ShouldBeTrue($"Root TrySerialize declined for {typeof(T)}");
        string xml = Encoding.UTF8.GetString(utf8!);
        xml.ShouldBe(S.Serialize(value));
        WriteViaCoreWriter(value, defCtx, expectFastPath: true).ShouldBe(xml);
        defCtx.TryDeserialize(typeof(T), utf8!, out object? parsed).ShouldBeTrue($"Root TryDeserialize declined for {typeof(T)}");
        S.Serialize((T)parsed!, defCtx).ShouldBe(xml);
        T coreParsed = ReadViaCoreReader<T>(utf8!, defCtx, expectFastPath: true)!;
        S.Serialize(coreParsed, defCtx).ShouldBe(xml);
        if (metaCtx is not null)
        {
            S.Serialize(value, metaCtx).ShouldBe(xml);
            S.Serialize(S.Deserialize<T>(utf8!, metaCtx)!, metaCtx).ShouldBe(xml);
        }
    }

    #endregion

    #region Options Parity, Semantics, Purity, Mutating Getters & DataContract

    [Test]
    public async Task SourceGen_Options_Defaults_Purity_Converters_QName_And_MutatingGetter_Parity()
    {
        var defCtx = SgStructDefaultContext.Default;
        var preserveCtx = SgStructPreserveInitContext.Default;

        // 1. Explicit C# 10 public parameterless ctor preserves field initializers for omitted elements
        byte[] omittedExplicit = "<SgExplicitDefaultStruct><X>5</X></SgExplicitDefaultStruct>"u8.ToArray();
        defCtx.TryDeserialize(typeof(SgExplicitDefaultStruct), omittedExplicit, out object? exRaw).ShouldBeTrue();
        var ex = exRaw.ShouldBeOfType<SgExplicitDefaultStruct>();
        ex.X.ShouldBe(5);
        ex.Tag.ShouldBe("seeded");
        ReadViaCoreReader<SgExplicitDefaultStruct>(omittedExplicit, defCtx, expectFastPath: true).ShouldBe(ex);

        // 2. PreserveInitOnlyPropertyDefaults = true vs false on seeded init struct
        byte[] omittedInit = "<SgSeededInitStruct><A>7</A></SgSeededInitStruct>"u8.ToArray();
        var preserved = S.Deserialize<SgSeededInitStruct>(omittedInit, preserveCtx);
        preserved.A.ShouldBe(7);
        preserved.Seeded.ShouldBe("init-default");
        ReadViaCoreReader<SgSeededInitStruct>(omittedInit, preserveCtx, expectFastPath: true).ShouldBe(preserved);

        var legacyInit = S.Deserialize<SgSeededInitStruct>(omittedInit, defCtx);
        legacyInit.A.ShouldBe(7);
        legacyInit.Seeded.ShouldBeNull();

        // 3. ApplyDefaultValuesOnRead + [DefaultValue]
        var applyDefCtx = new SgStructDefaultContext(new XmlSerializerOptions { ApplyDefaultValuesOnRead = true });
        byte[] emptyDef = "<SgDefaultValueAttrStruct />"u8.ToArray();
        applyDefCtx.TryDeserialize(typeof(SgDefaultValueAttrStruct), emptyDef, out object? dvRaw).ShouldBeTrue();
        var dv = dvRaw.ShouldBeOfType<SgDefaultValueAttrStruct>();
        dv.Port.ShouldBe(8080);
        dv.Host.ShouldBe("localhost");
        ReadViaCoreReader<SgDefaultValueAttrStruct>(emptyDef, applyDefCtx, expectFastPath: true).ShouldBe(dv);

        // 4. RespectRequiredConstructorParameters
        var reqCtorCtx = new SgStructDefaultContext(new XmlSerializerOptions { RespectRequiredConstructorParameters = true });
        reqCtorCtx.TryDeserialize(typeof(SgMultiCtorMarkedStruct), "<SgMultiCtorMarkedStruct><A>3</A></SgMultiCtorMarkedStruct>"u8, out object? dpRaw).ShouldBeTrue();
        dpRaw.ShouldBeOfType<SgMultiCtorMarkedStruct>().ShouldBe(new SgMultiCtorMarkedStruct(3, "defaultB"));
        reqCtorCtx.TryDeserialize(typeof(SgStMoney), "<SgStMoney><Amount>1</Amount></SgStMoney>"u8, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgStMoney>("<SgStMoney><Amount>1</Amount></SgStMoney>"u8, reqCtorCtx));

        // 5. RespectNullableAnnotations on non-nullable reference property inside struct
        var strictNullCtx = new SgStructDefaultContext(new XmlSerializerOptions { RespectNullableAnnotations = true });
        byte[] nilCurrency = Encoding.UTF8.GetBytes($"<SgStMoney xmlns:i='{Xsi}'><Amount>1</Amount><Currency i:nil='true' /></SgStMoney>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgStMoney>(nilCurrency, strictNullCtx));

        // 6. PropertyNameCaseInsensitive & UnmappedMemberHandling.Disallow
        var ciCtx = new SgStructDefaultContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        byte[] ciXml = "<SgMutablePoint><x>4</x><y>5</y><ACTIVE>true</ACTIVE></SgMutablePoint>"u8.ToArray();
        S.Deserialize<SgMutablePoint>(ciXml, ciCtx).ShouldBe(new SgMutablePoint { X = 4, Y = 5, Active = true });
        ReadViaCoreReader<SgMutablePoint>(ciXml, ciCtx, expectFastPath: true).ShouldBe(new SgMutablePoint { X = 4, Y = 5, Active = true });

        var strictCtx = new SgStructDefaultContext(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgMutablePoint>("<SgMutablePoint><X>1</X><Unknown>2</Unknown></SgMutablePoint>"u8, strictCtx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgStMoney>("<SgStMoney><Amount>1</Amount><Currency>USD</Currency><Extra>x</Extra></SgStMoney>"u8, strictCtx));

        // 7. WhenWritingNull & WhenWritingDefault parity
        var nullCtx = new SgStructDefaultContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull });
        var defaultCtx = new SgStructDefaultContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        var nullHost = new SgNullableStructIgnoreHost { Optional = null, PresentDefault = default(SgMutablePoint) };
        const string expectedNull = "<SgNullableStructIgnoreHost><PresentDefault><X>0</X><Y>0</Y><Active>false</Active></PresentDefault></SgNullableStructIgnoreHost>";
        const string expectedDefault = "<SgNullableStructIgnoreHost><PresentDefault /></SgNullableStructIgnoreHost>";
        S.Serialize(nullHost, nullCtx).ShouldBe(expectedNull);
        S.Serialize(nullHost, defaultCtx).ShouldBe(expectedDefault);

        var nonNullHost = new SgNonNullableStructIgnoreHost { Required = new SgMutablePoint { X = 1, Y = 2, Active = true } };
        S.Serialize(nonNullHost, nullCtx).ShouldBe("<SgNonNullableStructIgnoreHost><Required><X>1</X><Y>2</Y><Active>true</Active></Required></SgNonNullableStructIgnoreHost>");
        defaultCtx.TrySerialize(typeof(SgNonNullableStructIgnoreHost), nonNullHost, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(nonNullHost, defaultCtx));

        // 8. Leaf [XmlConverter] on struct member
        var convVal = new SgStructWithLeafConverter { Label = "item", Coded = 42 };
        defCtx.TrySerializeToString(typeof(SgStructWithLeafConverter), convVal, out string? convXml).ShouldBeTrue();
        convXml.ShouldBe("<SgStructWithLeafConverter><Label>item</Label><Coded>sg:42</Coded></SgStructWithLeafConverter>");
        S.Deserialize<SgStructWithLeafConverter>(convXml!, defCtx).ShouldBe(convVal);
        ReadViaCoreReader<SgStructWithLeafConverter>(Encoding.UTF8.GetBytes(convXml!), defCtx, expectFastPath: true).ShouldBe(convVal);

        // 9. QName scopes on struct ([XmlAttribute] + [XmlElement] reusing synthetic prefix)
        var qnameVal = new SgQNameAttrAndElemStruct
        {
            AttrQ = new XmlQualifiedName("a", "urn:shared"),
            ElemQ = new XmlQualifiedName("b", "urn:shared")
        };
        string reflQName = S.Serialize(qnameVal);
        defCtx.TrySerializeToString(typeof(SgQNameAttrAndElemStruct), qnameVal, out string? sgQName).ShouldBeTrue();
        sgQName.ShouldBe(reflQName);
        S.Deserialize<SgQNameAttrAndElemStruct>(sgQName!, defCtx).ShouldBe(qnameVal);

        // 10. Indented formatting & PipeWriter streaming on struct
        var indentCtx = new SgStructDefaultContext(new XmlSerializerOptions { WriteIndented = true });
        var nested = new SgNestedStruct
        {
            Start = new SgMutablePoint { X = 1, Y = 2, Active = true },
            End = new SgMutablePoint { X = 3, Y = 4, Active = false },
            Weight = 7
        };
        string indented = S.Serialize(nested, indentCtx);
        indented.ShouldBe(S.Serialize(nested, new XmlSerializerOptions { WriteIndented = true }));
        S.Deserialize<SgNestedStruct>(indented, indentCtx).ShouldBe(nested);
        string piped = await WriteViaPipeAsync(nested, defCtx, expectFastPath: true);
        piped.ShouldBe(S.Serialize(nested));

        // 11. Impure struct ctor fallback purity: 0 calls on malformed trailing XML!
        SgImpureDefaultCtorStruct.CtorCount = 0;
        defCtx.TryDeserialize(typeof(SgImpureDefaultCtorStruct), "<SgImpureDefaultCtorStruct><Value>99</Value></SgImpureDefaultCtorStruct><trailing/>"u8, out _).ShouldBeFalse();
        SgImpureDefaultCtorStruct.CtorCount.ShouldBe(0);
        defCtx.TryDeserialize(typeof(SgImpureDefaultCtorStruct), "<SgImpureDefaultCtorStruct><Value>99</Value></SgImpureDefaultCtorStruct>"u8, out object? okDef).ShouldBeTrue();
        SgImpureDefaultCtorStruct.CtorCount.ShouldBe(1);
        okDef.ShouldBeOfType<SgImpureDefaultCtorStruct>().Value.ShouldBe(99);

        SgImpureParamCtorStruct.CtorCount = 0;
        defCtx.TryDeserialize(typeof(SgImpureParamCtorStruct), "<SgImpureParamCtorStruct><Value>55</Value></SgImpureParamCtorStruct><trailing/>"u8, out _).ShouldBeFalse();
        SgImpureParamCtorStruct.CtorCount.ShouldBe(0);
        defCtx.TryDeserialize(typeof(SgImpureParamCtorStruct), "<SgImpureParamCtorStruct><Value>55</Value></SgImpureParamCtorStruct>"u8, out object? okParam).ShouldBeTrue();
        SgImpureParamCtorStruct.CtorCount.ShouldBe(1);
        okParam.ShouldBeOfType<SgImpureParamCtorStruct>().Value.ShouldBe(55);

        // 12. Mutating struct getter parity: matches Reflection single-copy semantics across FastWrite, CoreWriter, AND Metadata, & never mutates caller's local!
        var mut = new SgMutatingGetterStruct { Value = 10 };
        string mutRefl = S.Serialize(mut);
        string mutXml = S.Serialize(mut, defCtx);
        string mutMeta = S.Serialize(mut, SgStructMetadataContext.Default);
        mutRefl.ShouldBe("<SgMutatingGetterStruct><Value>11</Value><ReadCount>11</ReadCount></SgMutatingGetterStruct>");
        mutXml.ShouldBe(mutRefl);
        mutMeta.ShouldBe(mutRefl);
        mut.ReadCount.ShouldBe(10);
        WriteViaCoreWriter(mut, defCtx, expectFastPath: true).ShouldBe(mutXml);
        mut.ReadCount.ShouldBe(10);

        // 13. Struct with [XmlExtensionData] & struct with [XmlIgnore] ref-returning property
        string extXml = "<SgStructWithExtensionData><Id>7</Id><ExtraKey>extra-val</ExtraKey></SgStructWithExtensionData>";
        var extFromDef = S.Deserialize<SgStructWithExtensionData>(extXml, defCtx);
        var extFromMeta = S.Deserialize<SgStructWithExtensionData>(extXml, SgStructMetadataContext.Default);
        var extFromRefl = S.Deserialize<SgStructWithExtensionData>(extXml);
        foreach (var ev in new[] { extFromDef, extFromMeta, extFromRefl })
        {
            ev.Id.ShouldBe(7);
            ev.Extra.ShouldNotBeNull();
            ev.Extra!["ExtraKey"].ShouldBe("extra-val");
        }
        S.Serialize(extFromDef, defCtx).ShouldBe(S.Serialize(extFromRefl));
        S.Serialize(extFromMeta, SgStructMetadataContext.Default).ShouldBe(S.Serialize(extFromRefl));

        var ignoredRefVal = new SgStructWithIgnoredRefProp { Id = 19 };
        string irXml = S.Serialize(ignoredRefVal, defCtx);
        irXml.ShouldBe("<SgStructWithIgnoredRefProp><Id>19</Id></SgStructWithIgnoredRefProp>");
        S.Deserialize<SgStructWithIgnoredRefProp>(irXml, defCtx).Id.ShouldBe(19);
        S.Deserialize<SgStructWithIgnoredRefProp>(irXml, SgStructMetadataContext.Default).Id.ShouldBe(19);
    }

    [Test]
    public void SourceGen_DataContract_Structs_FastPath_Metadata_And_ExplicitCtor_Parity()
    {
        var dcDef = SgDcStructDefaultContext.Default;
        var dcMeta = SgDcStructMetadataContext.Default;
        var dcReflOpts = DataContractXmlTypeInfoResolver.CreateOptions();

        // 1. Direct IXmlTypedFastPath<T> on DataContract struct & Nullable<DcStruct>
        dcDef.ShouldBeAssignableTo<IXmlTypedFastPath<SgDcScalarStruct>>();
        dcDef.ShouldBeAssignableTo<IXmlTypedFastPath<SgDcScalarStruct?>>();
        dcDef.ShouldBeAssignableTo<IXmlTypedFastPath<SgDcRecordStruct>>();
        dcDef.ShouldBeAssignableTo<IXmlTypedFastPath<SgDcRecordStruct?>>();

        var scalar = new SgDcScalarStruct { X = 12, Y = -345L, Flag = true };
        dcDef.TrySerialize(typeof(SgDcScalarStruct), scalar, out byte[]? scalarBytes).ShouldBeTrue();
        string scalarXml = Encoding.UTF8.GetString(scalarBytes!);
        scalarXml.ShouldBe(S.Serialize(scalar, dcReflOpts));
        S.Serialize(scalar, dcMeta).ShouldBe(scalarXml);
        S.Deserialize<SgDcScalarStruct>(scalarBytes!.AsSpan(), dcDef).ShouldBe(scalar);
        S.Deserialize<SgDcScalarStruct>(scalarBytes!.AsSpan(), dcMeta).ShouldBe(scalar);

        // 2. DataContract C# 10+ explicit .ctor() MUST NOT be called (uses default(T) matching GetUninitializedObject)
        SgDcExplicitCtorStruct.ExplicitCtorCalls = 0;
        byte[] dcOmitted = "<SgDcExplicitCtorStruct xmlns=\"urn:sg-dc-struct\"><Label>ok</Label></SgDcExplicitCtorStruct>"u8.ToArray();
        SgDcExplicitCtorStruct dcFast = S.Deserialize<SgDcExplicitCtorStruct>(dcOmitted, dcDef);
        SgDcExplicitCtorStruct.ExplicitCtorCalls.ShouldBe(0);
        dcFast.X.ShouldBe(0);
        dcFast.Label.ShouldBe("ok");

        SgDcExplicitCtorStruct dcRefl = S.Deserialize<SgDcExplicitCtorStruct>(dcOmitted, dcReflOpts);
        dcFast.ShouldBe(dcRefl);
        SgDcExplicitCtorStruct dcMetaVal = S.Deserialize<SgDcExplicitCtorStruct>(dcOmitted, dcMeta);
        dcMetaVal.ShouldBe(dcRefl);
        SgDcExplicitCtorStruct.ExplicitCtorCalls.ShouldBe(0);

        // 3. DataContract host with nested struct, EmitDefaultValue = false, Nullable<TStruct>, collections & dictionaries
        var host = new SgDcStructHost
        {
            Direct = new SgDcScalarStruct { X = 1, Y = 2L, Flag = true },
            OmitIfDefault = default,
            Optional = new SgDcScalarStruct { X = 3, Y = 4L, Flag = false },
            Rec = new SgDcRecordStruct(9, 900L),
            Items = [new SgDcScalarStruct { X = 5, Y = 6L, Flag = true }],
            NullableItems = [null, new SgDcScalarStruct { X = 7, Y = 8L, Flag = false }],
            Map = new Dictionary<string, SgDcScalarStruct>(StringComparer.Ordinal) { ["a"] = new SgDcScalarStruct { X = 10, Y = 20L, Flag = true } },
            NullableMap = new Dictionary<string, SgDcScalarStruct?>(StringComparer.Ordinal) { ["n"] = null, ["v"] = new SgDcScalarStruct { X = 30, Y = 40L, Flag = false } }
        };

        dcDef.TrySerialize(typeof(SgDcStructHost), host, out byte[]? hostBytes).ShouldBeTrue();
        string hostXml = Encoding.UTF8.GetString(hostBytes!);
        hostXml.ShouldNotContain("<OmitIfDefault",Shouldly.Case.Sensitive);
        hostXml.ShouldBe(S.Serialize(host, dcReflOpts));
        S.Serialize(host, dcMeta).ShouldBe(hostXml);

        dcDef.TryDeserialize(typeof(SgDcStructHost), hostBytes!, out object? hostRaw).ShouldBeTrue();
        var hostCopy = hostRaw.ShouldBeOfType<SgDcStructHost>();
        var hostMeta = S.Deserialize<SgDcStructHost>(hostBytes!, dcMeta)!;
        foreach (var h in new[] { hostCopy, hostMeta })
        {
            h.Direct.ShouldBe(host.Direct);
            h.OmitIfDefault.ShouldBe(default);
            h.Optional.ShouldBe(host.Optional);
            h.Rec.ShouldBe(host.Rec);
            h.Items.ShouldBe(host.Items);
            h.NullableItems.ShouldBe(host.NullableItems);
            h.Map.ShouldBe(host.Map);
            h.NullableMap.ShouldBe(host.NullableMap);
        }

        // 4. [DataMember(IsRequired = true, EmitDefaultValue = false)] on non-nullable struct:
        //    non-default succeeds on fast path/Metadata/Reflection; default throws XmlProcessingException on all 3!
        var reqNonDef = new SgDcRequiredOmitDefaultHost { RequiredStruct = new SgDcScalarStruct { X = 1, Y = 2L, Flag = false } };
        dcDef.TrySerialize(typeof(SgDcRequiredOmitDefaultHost), reqNonDef, out byte[]? reqBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(reqBytes!).ShouldBe(S.Serialize(reqNonDef, dcReflOpts));
        Encoding.UTF8.GetString(reqBytes!).ShouldBe(S.Serialize(reqNonDef, dcMeta));

        var reqDef = new SgDcRequiredOmitDefaultHost { RequiredStruct = default };
        dcDef.TrySerialize(typeof(SgDcRequiredOmitDefaultHost), reqDef, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(reqDef, dcDef));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(reqDef, dcMeta));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(reqDef, dcReflOpts));
    }

    [Test]
    public void SourceGen_CoreXmlReader_FreshAndPrePositioned_And_TrailingContent_Enforced()
    {
        var defCtx = SgStructDefaultContext.Default;
        var pt = new SgMutablePoint { X = 12, Y = -34L, Active = true };
        string ptXml = S.Serialize(pt, defCtx);
        string nilXml = S.Serialize<SgMutablePoint?>(null, defCtx);

        // 1. Fresh reader (NodeType == None) for struct & Nullable<TStruct> (non-null and null)
        using (CoreXmlReader r = defCtx.Options.CreateReader(new StringReader(ptXml)))
        {
            r.NodeType.ShouldBe(CoreXmlNodeType.None);
            S.Deserialize<SgMutablePoint>(r, defCtx).ShouldBe(pt);
        }
        using (CoreXmlReader r = defCtx.Options.CreateReader(new StringReader(ptXml)))
        {
            r.NodeType.ShouldBe(CoreXmlNodeType.None);
            S.Deserialize<SgMutablePoint?>(r, defCtx).ShouldBe(pt);
        }
        using (CoreXmlReader r = defCtx.Options.CreateReader(new StringReader(nilXml)))
        {
            r.NodeType.ShouldBe(CoreXmlNodeType.None);
            S.Deserialize<SgMutablePoint?>(r, defCtx).ShouldBeNull();
        }

        // 2. Pre-positioned reader (MoveToContent() at depth 0) for struct & Nullable<TStruct>
        using (CoreXmlReader r = defCtx.Options.CreateReader(new StringReader(ptXml)))
        {
            r.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            S.Deserialize<SgMutablePoint>(r, defCtx).ShouldBe(pt);
        }
        using (CoreXmlReader r = defCtx.Options.CreateReader(new StringReader(nilXml)))
        {
            r.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            S.Deserialize<SgMutablePoint?>(r, defCtx).ShouldBeNull();
        }

        // 3. Trailing content after root element MUST throw XmlProcessingException on BOTH fresh and pre-positioned readers!
        const string trailingStructXml = "<SgMutablePoint><X>1</X></SgMutablePoint><Extra/>";
        string trailingNilXml = $"<SgMutablePoint xmlns:i='{Xsi}' i:nil='true' /><Extra/>";
        foreach (bool prePosition in new[] { false, true })
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            {
                using CoreXmlReader r = defCtx.Options.CreateReader(new StringReader(trailingStructXml));
                if (prePosition) r.MoveToContent();
                _ = S.Deserialize<SgMutablePoint>(r, defCtx);
            });
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            {
                using CoreXmlReader r = defCtx.Options.CreateReader(new StringReader(trailingStructXml));
                if (prePosition) r.MoveToContent();
                _ = S.Deserialize<SgMutablePoint?>(r, defCtx);
            });
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            {
                using CoreXmlReader r = defCtx.Options.CreateReader(new StringReader(trailingNilXml));
                if (prePosition) r.MoveToContent();
                _ = S.Deserialize<SgMutablePoint?>(r, defCtx);
            });
        }
    }

    [Test]
    public void SourceGen_NullableStruct_RootNil_WithForbiddenXsiTypeOrRefAttrs_Throws()
    {
        const string ZSer = "http://schemas.microsoft.com/2003/10/Serialization/";
        var xsiCtx = new SgStructDefaultContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true });
        var dcCtx = SgDcStructDefaultContext.Default;

        // 1. Flat struct Nullable<SgMutablePoint> with UseXsiTypeDiscriminator = true rejects i:nil + i:type="Bogus"
        byte[] flatNilBogusType = Encoding.UTF8.GetBytes($"<SgMutablePoint xmlns:i='{Xsi}' i:nil='true' i:type='Bogus' />");
        xsiCtx.TryDeserialize(typeof(SgMutablePoint?), flatNilBogusType, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgMutablePoint?>(flatNilBogusType.AsSpan(), xsiCtx));

        // 2. DataContract Nullable<SgDcScalarStruct> rejects i:nil combined with i:type="Bogus", z:Id="i1", or z:Ref="i1"
        string[] badDcNilXmls =
        [
            $"<SgDcScalarStruct xmlns='urn:sg-dc-struct' xmlns:i='{Xsi}' i:nil='true' i:type='Bogus' />",
            $"<SgDcScalarStruct xmlns='urn:sg-dc-struct' xmlns:i='{Xsi}' xmlns:z='{ZSer}' i:nil='true' z:Id='i1' />",
            $"<SgDcScalarStruct xmlns='urn:sg-dc-struct' xmlns:i='{Xsi}' xmlns:z='{ZSer}' i:nil='true' z:Ref='i1' />"
        ];
        foreach (string xml in badDcNilXmls)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            dcCtx.TryDeserialize(typeof(SgDcScalarStruct?), utf8, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgDcScalarStruct?>(utf8.AsSpan(), dcCtx));
        }

        // Valid canonical DC nil still returns null cleanly
        byte[] goodDcNil = S.SerializeToUtf8Bytes<SgDcScalarStruct?>(null, dcCtx);
        S.Deserialize<SgDcScalarStruct?>(goodDcNil.AsSpan(), dcCtx).ShouldBeNull();
    }

    #endregion

    #region Security, Negative Tests, Roslyn Matrix & Down-Level Fallback

    [Test]
    public void SourceGen_XsiNil_Rejected_On_NonNullable_Structs_Across_All_Positions_And_DataContract()
    {
        var defCtx = SgStructDefaultContext.Default;
        var dcCtx = SgDcStructDefaultContext.Default;

        // 1. Root non-nullable structs reject xsi:nil (span, generic <T>, and CoreXmlReader)
        string[] rootNilXmls =
        [
            $"<SgMutablePoint xmlns:i='{Xsi}' i:nil='true' />",
            $"<SgStMoney xmlns:i='{Xsi}' i:nil='true' />",
            $"<KeyValuePair xmlns:i='{Xsi}' i:nil='true' />",
            $"<ValueTuple xmlns:i='{Xsi}' i:nil='true' />"
        ];
        Type[] rootTypes = [typeof(SgMutablePoint), typeof(SgStMoney), typeof(KeyValuePair<string, int>), typeof((int, long, bool))];
        for (int i = 0; i < rootTypes.Length; i++)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(rootNilXmls[i]);
            defCtx.TryDeserialize(rootTypes[i], utf8, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(utf8.AsSpan(), rootTypes[i], defCtx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            {
                using CoreXmlReader reader = defCtx.Options.CreateReader(new StringReader(rootNilXmls[i]));
                S.Deserialize(reader, rootTypes[i], defCtx);
            });
        }
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgMutablePoint>(Encoding.UTF8.GetBytes(rootNilXmls[0]).AsSpan(), defCtx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgStMoney>(Encoding.UTF8.GetBytes(rootNilXmls[1]).AsSpan(), defCtx));

        // 2. Nested non-nullable struct, array/list/unwrapped item, dictionary value all reject xsi:nil
        string[] nestedNilXmls =
        [
            $"<SgStructCollectionsHost xmlns:i='{Xsi}'><Direct i:nil='true' /></SgStructCollectionsHost>",
            $"<SgStructCollectionsHost xmlns:i='{Xsi}'><PointsArray><Item i:nil='true' /></PointsArray></SgStructCollectionsHost>",
            $"<SgStructCollectionsHost xmlns:i='{Xsi}'><PointsList><Item i:nil='true' /></PointsList></SgStructCollectionsHost>",
            $"<SgStructCollectionsHost xmlns:i='{Xsi}'><Pt i:nil='true' /></SgStructCollectionsHost>",
            $"<SgStructCollectionsHost xmlns:i='{Xsi}'><PointDict><Entry key='a'><Value i:nil='true' /></Entry></PointDict></SgStructCollectionsHost>"
        ];
        foreach (string xml in nestedNilXmls)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            defCtx.TryDeserialize(typeof(SgStructCollectionsHost), utf8, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgStructCollectionsHost>(utf8.AsSpan(), defCtx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            {
                using CoreXmlReader reader = defCtx.Options.CreateReader(new StringReader(xml));
                S.Deserialize<SgStructCollectionsHost>(reader, defCtx);
            });
        }

        // 3. DataContract non-nullable struct root & nested reject xsi:nil
        byte[] dcRootNil = Encoding.UTF8.GetBytes($"<SgDcScalarStruct xmlns='urn:sg-dc-struct' xmlns:i='{Xsi}' i:nil='true' />");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgDcScalarStruct>(dcRootNil, dcCtx));
        byte[] dcNestedNil = Encoding.UTF8.GetBytes($"<SgDcStructHost xmlns='urn:sg-dc-struct' xmlns:i='{Xsi}'><Direct i:nil='true' /></SgDcStructHost>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgDcStructHost>(dcNestedNil, dcCtx));
    }
    [TestCase("public struct OpaqueFieldOnly { public int N; }","OpaqueFieldOnly")]
    [TestCase("public ref struct RefStructModel { public int X { get; set; } }","RefStructModel")]
    [TestCase("public struct PrivateParamlessStruct { public int X { get; set; } private PrivateParamlessStruct() { X = 1; } }","PrivateParamlessStruct")]
    [TestCase("public struct LifecycleStruct : global::CoreXml.Serialization.IXmlOnDeserialized { public int X { get; set; } public void OnDeserialized() { } }","LifecycleStruct")]
    [TestCase("public struct WildcardAttrStruct { [global::CoreXml.Serialization.XmlAnyAttribute] public global::System.Collections.Generic.List<global::CoreXml.Serialization.XmlAttributeItem>? Extra { get; set; } }","WildcardAttrStruct")]
    [TestCase("public struct WildcardElemStruct { [global::CoreXml.Serialization.XmlAnyElement] public global::System.Collections.Generic.List<global::CoreXml.Dom.XmlNode>? Extra { get; set; } }","WildcardElemStruct")]
    [TestCase("","global::System.Runtime.InteropServices.GCHandle")]
    [TestCase("","global::System.Threading.CancellationToken")]
    [TestCase("","global::System.Threading.Tasks.ValueTask")]
    [TestCase("","global::System.Threading.Tasks.ValueTask<int>")]
    [TestCase("","global::System.RuntimeTypeHandle")]
    [TestCase("","global::System.ValueTuple<int, int, int, int, int, int, int, int>")]
    public void SourceGen_Unsupported_And_Excluded_Structs_Emit_CXMLG002(string decl, string targetType)
    {
        string source = $$"""
            #nullable enable
            namespace RejectProbe
            {
                {{decl}}
                [global::CoreXml.Serialization.XmlSerializable(typeof({{targetType}}))]
                public partial class BadCtx : global::CoreXml.Serialization.XmlSerializerContext { }
            }
            """;

        var compilation = CSharpCompilation.Create(
            "RejectStructProbe",
            [CSharpSyntaxTree.ParseText(source)],
            s_references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out _);
        var run = driver.GetRunResult();

        run.Diagnostics.ShouldNotBeEmpty();
        run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002"));
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }
    [TestCase(LanguageVersion.CSharp10,NullableContextOptions.Enable)]
    [TestCase(LanguageVersion.CSharp10,NullableContextOptions.Disable)]
    [TestCase(LanguageVersion.Latest,NullableContextOptions.Enable)]
    [TestCase(LanguageVersion.Latest,NullableContextOptions.Disable)]
    public void GeneratedCode_StructsTuplesAndDataContract_CompilesZeroWarnings_AcrossLanguageVersionsAndNullability(
        LanguageVersion langVersion,
        NullableContextOptions nullableOptions)
    {
        string n = nullableOptions == NullableContextOptions.Enable ? "?" : "";
        string source = $$"""
            namespace ProbeStructNs
            {
                public struct Point { public int X { get; set; } public long Y { get; set; } }
                public readonly record struct Money(decimal Amount, string Currency);
                public struct Box<T> { public T Value { get; set; } }
                public sealed class Host
                {
                    public Point P { get; set; }
                    public Point? OptP { get; set; }
                    public Money M { get; set; }
                    public Box<int> B { get; set; }
                    public global::System.Collections.Generic.KeyValuePair<string, int> Pair { get; set; }
                    public (int A, string B) Tuple2 { get; set; }
                    public (int, int, int, int, int, int, int, int, string) Tuple9 { get; set; }
                    public global::System.Tuple<int, string>{{n}} RefTuple { get; set; }
                    public global::System.Collections.Generic.List<Point?>{{n}} NullableList { get; set; }
                    public global::System.Collections.Generic.Dictionary<string, Point?>{{n}} NullableDict { get; set; }
                    public (int, string{{n}}) NullableArgTuple { get; set; }
                    public global::System.Collections.Generic.KeyValuePair<string{{n}}, int> NullableArgPair { get; set; }
                    public NullableRange<string{{n}}> NullableArgRange { get; set; }
                    public Box<string{{n}}> NullableArgBox { get; set; }
                    public Holder<string>{{n}} NullableListHolder { get; set; }
                    public CtorHolder<string>{{n}} NullableListCtorHolder { get; set; }
                    public Outer<string{{n}}>.InnerClass{{n}} NestedInnerClass { get; set; }
                    public Outer<string{{n}}>.InnerStruct NestedInnerStruct { get; set; }
                }

                public readonly record struct NullableRange<T>(T Min, T Max);

                public static class Outer<T>
                {
                    public sealed class InnerClass { public T{{n}} Item { get; set; } }
                    public struct InnerStruct { public T{{n}} Item { get; set; } }
                }

                public sealed class Holder<T> where T : class
                {
                    public global::System.Collections.Generic.List<T{{n}}>{{n}} Items { get; set; }
                    public Outer<T>.InnerClass{{n}} Inner { get; set; }
                    public Outer<T>.InnerStruct InnerVal { get; set; }
                    public global::System.Collections.Generic.List<T{{n}}>{{n}} PrivateItems { get; private set; }
                }

                public sealed class CtorHolder<T> where T : class
                {
                    public CtorHolder(
                        global::System.Collections.Generic.List<T{{n}}>{{n}} items,
                        Outer<T>.InnerClass{{n}} inner,
                        Outer<T>.InnerStruct innerVal)
                    {
                        Items = items;
                        Inner = inner;
                        InnerVal = innerVal;
                    }
                    public global::System.Collections.Generic.List<T{{n}}>{{n}} Items { get; }
                    public Outer<T>.InnerClass{{n}} Inner { get; }
                    public Outer<T>.InnerStruct InnerVal { get; }
                }

                [global::System.Runtime.Serialization.DataContract(Namespace = "urn:probe-dc")]
                public struct DcPoint
                {
                    [global::System.Runtime.Serialization.DataMember(Order = 0)]
                    public int X { get; set; }
                }

                [global::System.Runtime.Serialization.DataContract(Namespace = "urn:probe-dc")]
                public readonly record struct DcRec(
                    [property: global::System.Runtime.Serialization.DataMember(Order = 0)] int Id);

                [global::CoreXml.Serialization.XmlSerializable(typeof(Host))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(Point))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(Point?))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(Money))]
                [global::CoreXml.Serialization.XmlSerializable(typeof((int, string)))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(global::System.Collections.Generic.List<Point?>))]
                public partial class XmlCtx : global::CoreXml.Serialization.XmlSerializerContext { }

                [global::CoreXml.Serialization.XmlSourceGenerationOptions(UseDataContractAttributes = true)]
                [global::CoreXml.Serialization.XmlSerializable(typeof(DcPoint))]
                [global::CoreXml.Serialization.XmlSerializable(typeof(DcRec))]
                public partial class DcCtx : global::CoreXml.Serialization.XmlSerializerContext { }
            }
            """;

        var parse = new CSharpParseOptions(langVersion);
        var compilation = CSharpCompilation.Create(
            "ZeroWarnStructProbe",
            [CSharpSyntaxTree.ParseText(source, parse)],
            s_references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: nullableOptions));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out _);
        var run = driver.GetRunResult();

        run.Diagnostics.ShouldBeEmpty();
        run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        emit.Success.ShouldBeTrue(string.Join("\n", emit.Diagnostics));
        emit.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();
    }

    [Test]
    public void Downlevel_CoreXml_Without_IXmlTypedFastPath_Emits_Cleanly_Without_Referencing_Interface()
    {
        // Minimal mock CoreXml assembly with FastUtf8Buffer/FastXmlReader (enabling Default fast-path emission)
        // while omitting Internal.IXmlTypedFastPath<T> so CanEmitTypedFastPathInterface == false is genuinely exercised!
        const string mockCore = """
            #nullable enable
            namespace CoreXml
            {
                public static class XmlSerializer { }
                public enum XmlUnmappedMemberHandling { Skip = 0, Disallow = 1 }
                public sealed class XmlSerializerOptions
                {
                    public int MaxDepth { get; set; } = 64;
                    public int MaxCharactersInDocument { get; set; } = 16 * 1024 * 1024;
                    public bool WriteIndented { get; set; }
                    public bool IgnoreNullValues { get; set; }
                    public global::CoreXml.Serialization.XmlIgnoreCondition DefaultIgnoreCondition { get; set; }
                    public global::System.Collections.Generic.IList<object> Converters { get; } = new global::System.Collections.Generic.List<object>();
                    public object? DictionaryKeyPolicy { get; set; }
                    public bool PropertyNameCaseInsensitive { get; set; }
                    public bool RespectNullableAnnotations { get; set; }
                    public bool RespectRequiredConstructorParameters { get; set; }
                    public bool ApplyDefaultValuesOnRead { get; set; }
                    public XmlUnmappedMemberHandling UnmappedMemberHandling { get; set; }
                }
                public sealed class XmlProcessingException : global::System.Exception
                {
                    public XmlProcessingException(string msg) : base(msg) { }
                }
            }
            namespace CoreXml.Internal
            {
                public struct StackBuffer512<T>
                {
                    public global::System.Span<T> AsSpan() => default;
                }
                public static class FastScalar
                {
                    public static int ParseInt32(string text) => int.Parse(text, global::System.Globalization.CultureInfo.InvariantCulture);
                }
                public static class FastWriteValidation
                {
                    public static void Validate(string value) { }
                }
                public static class FastXmlEscape
                {
                    public static void WriteText(ref FastUtf8Buffer buffer, string value) { }
                }
                public ref struct FastUtf8Buffer
                {
                    public FastUtf8Buffer(global::System.Span<byte> init) { }
                    public int Length { get; set; }
                    public void Write(global::System.ReadOnlySpan<byte> utf8) { }
                    public void WriteByte(byte b) { }
                    public void WriteFormat(int v) { }
                    public byte[] ToArray() => global::System.Array.Empty<byte>();
                    public void Dispose() { }
                }
                public ref struct FastXmlReader
                {
                    public FastXmlReader(global::System.ReadOnlySpan<byte> xml) { }
                    public bool StructuralError { get; }
                    public bool HasNamespacePrefix { get; }
                    public string? NamespaceUri { get; }
                    public bool HasAttributes { get; }
                    public bool IsSelfClosing { get; }
                    public global::System.ReadOnlySpan<byte> SkipRootOpenTag() => default;
                    public bool IsNilElement() => false;
                    public bool AtDocumentEnd() => true;
                    public bool NextTag(out global::System.ReadOnlySpan<byte> name) { name = default; return false; }
                    public string ReadText() => "";
                    public void SkipElement() { }
                    public static bool IsName(global::System.ReadOnlySpan<byte> name, string expected) => false;
                }
            }
            namespace CoreXml.Serialization
            {
                public enum XmlIgnoreCondition { Never = 0, Always = 1, WhenWritingDefault = 2, WhenWritingNull = 3, WhenReading = 4 }
                public enum XmlSourceGenerationMode { Default = 0, Metadata = 1 }
                [global::System.AttributeUsage(global::System.AttributeTargets.Class, AllowMultiple = true)]
                public sealed class XmlSerializableAttribute : global::System.Attribute
                {
                    public XmlSerializableAttribute(global::System.Type type) { }
                }
                [global::System.AttributeUsage(global::System.AttributeTargets.Class)]
                public sealed class XmlSourceGenerationOptionsAttribute : global::System.Attribute
                {
                    public XmlSourceGenerationMode GenerationMode { get; set; }
                }
                public abstract class XmlSerializerContext
                {
                    protected XmlSerializerContext() { }
                    protected XmlSerializerContext(global::CoreXml.XmlSerializerOptions? options) { }
                    public global::CoreXml.XmlSerializerOptions Options { get; } = new();
                    protected virtual global::CoreXml.XmlSerializerOptions? CreateGeneratedOptions() => null;
                    public abstract global::CoreXml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(global::System.Type type);
                    public virtual bool TrySerialize(global::System.Type type, object? value, out byte[]? bytes) { bytes = null; return false; }
                    public virtual bool TryDeserialize(global::System.Type type, global::System.ReadOnlySpan<byte> xml, out object? value) { value = null; return false; }
                }
            }
            namespace CoreXml.Serialization.Metadata
            {
                public enum XmlMemberKind { Element = 0, Attribute = 1, Text = 2 }
                public sealed class XmlPropertyInfo
                {
                    public XmlPropertyInfo(string name, global::System.Type type, global::System.Func<object, object?>? get, global::System.Action<object, object?>? set, XmlMemberKind kind, string ns, bool required, int order, string? arrayItem, bool getNull, bool setNull) { }
                }
                public abstract class XmlTypeInfo { }
                public sealed class XmlTypeInfo<T> : XmlTypeInfo
                {
                    public XmlTypeInfo(string rootName, global::System.Func<T>? creator, XmlPropertyInfo[] members, string ns) { }
                }
            }
            """;

        var tpaWithoutCore = CoreXml.TestSupport.RoslynTestReferences.WithoutCore;

        var mockComp = CSharpCompilation.Create(
            "CoreXml",
            [CSharpSyntaxTree.ParseText(mockCore)],
            tpaWithoutCore,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var mockPe = new MemoryStream();
        var mockEmit = mockComp.Emit(mockPe);
        mockEmit.Success.ShouldBeTrue(string.Join("\n", mockEmit.Diagnostics));
        var mockRef = MetadataReference.CreateFromImage(mockPe.ToArray());

        const string userSource = """
            #nullable enable
            namespace DownlevelProbe
            {
                public struct MiniPoint { public int X { get; set; } }

                [global::CoreXml.Serialization.XmlSerializable(typeof(MiniPoint))]
                public partial class DownlevelDefaultCtx : global::CoreXml.Serialization.XmlSerializerContext { }

                [global::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode = global::CoreXml.Serialization.XmlSourceGenerationMode.Metadata)]
                [global::CoreXml.Serialization.XmlSerializable(typeof(MiniPoint))]
                public partial class DownlevelMetaCtx : global::CoreXml.Serialization.XmlSerializerContext { }
            }
            """;

        var userComp = CSharpCompilation.Create(
            "DownlevelUser",
            [CSharpSyntaxTree.ParseText(userSource)],
            tpaWithoutCore.Append(mockRef),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(userComp, out Compilation output, out _);
        var run = driver.GetRunResult();

        run.Diagnostics.ShouldBeEmpty();
        var generated = run.Results.ShouldHaveSingleItem().GeneratedSources;
        generated.Length.ShouldBe(2);
        bool sawFastPathEmit = false;
        foreach (var src in generated)
        {
            string text = src.SourceText.ToString();
            text.ShouldNotContain("IXmlTypedFastPath",Shouldly.Case.Sensitive);
            if (text.Contains("override bool TrySerialize(", StringComparison.Ordinal))
                sawFastPathEmit = true;
        }
        sawFastPathEmit.ShouldBeTrue("Expected Default-mode down-level context to emit fast-path overrides without IXmlTypedFastPath.");

        using var outPe = new MemoryStream();
        var outEmit = output.Emit(outPe);
        outEmit.Success.ShouldBeTrue(string.Join("\n", outEmit.Diagnostics));
        outEmit.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();
    }

    #endregion

    #region Helpers

    private static T? ReadViaCoreReader<T>(byte[] utf8, XmlSerializerContext ctx, bool expectFastPath = true)
    {
        using var ms = new MemoryStream(utf8);
        using var reader = ctx.Options.CreateCandidateReader(ms);
        reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
        bool hit = ctx.TryDeserialize(typeof(T), reader, out object? obj);
        hit.ShouldBe(expectFastPath);
        if (hit)
            return (T?)obj;
        return S.Deserialize<T>(utf8, ctx);
    }

    private static string WriteViaCoreWriter<T>(T value, XmlSerializerContext ctx, bool expectFastPath = true)
    {
        using var sw = new StringWriter(CultureInfo.InvariantCulture);
        using (var writer = ctx.Options.CreateCandidateWriter(sw))
        {
            bool hit = ctx.TrySerialize(typeof(T), value, writer);
            hit.ShouldBe(expectFastPath);
            if (!hit)
                return S.Serialize(value, ctx);
        }
        return sw.ToString();
    }

    private static async Task<string> WriteViaPipeAsync<T>(T value, XmlSerializerContext ctx, bool expectFastPath = true)
    {
        var pipe = new Pipe();
        bool hit = ctx.TrySerializeAsync(typeof(T), value, pipe.Writer, CancellationToken.None, out Task? task);
        hit.ShouldBe(expectFastPath);
        if (hit && task is not null)
            await task;
        else
            await S.SerializeAsync(pipe.Writer, value, ctx);
        await pipe.Writer.CompleteAsync();
        var read = await pipe.Reader.ReadAsync();
        string xml = Encoding.UTF8.GetString(read.Buffer);
        await pipe.Reader.CompleteAsync();
        return xml;
    }

    #endregion
}
