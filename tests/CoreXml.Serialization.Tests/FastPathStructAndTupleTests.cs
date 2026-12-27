using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Pipelines;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

#region Test Models

[StructLayout(LayoutKind.Auto)]
public struct FpMutablePoint : IEquatable<FpMutablePoint>
{
    public int X { get; set; }
    public long Y { get; set; }
    public bool Active { get; set; }

    public bool Equals(FpMutablePoint other) => X == other.X && Y == other.Y && Active == other.Active;
    public override bool Equals(object? obj) => obj is FpMutablePoint other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y, Active);
}

[StructLayout(LayoutKind.Auto)]
public readonly record struct FpScalarRecord(int A, long B, decimal C, bool Flag);

[StructLayout(LayoutKind.Auto)]
public readonly record struct FpMoney(decimal Amount, string Currency);

[StructLayout(LayoutKind.Auto)]
public readonly record struct FpOrderSpan(FpMoney Price, FpMoney? Discount);

[StructLayout(LayoutKind.Auto)]
public readonly struct FpReadOnlyVec : IEquatable<FpReadOnlyVec>
{
    public int Dx { get; }
    public int Dy { get; }

    public FpReadOnlyVec(int dx, int dy)
    {
        Dx = dx;
        Dy = dy;
    }

    public bool Equals(FpReadOnlyVec other) => Dx == other.Dx && Dy == other.Dy;
    public override bool Equals(object? obj) => obj is FpReadOnlyVec other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Dx, Dy);
}

[StructLayout(LayoutKind.Auto)]
public struct FpNestedStruct : IEquatable<FpNestedStruct>
{
    public FpMutablePoint Start { get; set; }
    public FpMutablePoint? End { get; set; }
    public int Weight { get; set; }

    public bool Equals(FpNestedStruct other) =>
        Start.Equals(other.Start) && Nullable.Equals(End, other.End) && Weight == other.Weight;
    public override bool Equals(object? obj) => obj is FpNestedStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Start, End, Weight);
}

[StructLayout(LayoutKind.Auto)]
public struct FpExplicitDefaultStruct : IEquatable<FpExplicitDefaultStruct>
{
    public int X { get; set; } = 42;
    public string Tag { get; set; } = "seeded";

    public FpExplicitDefaultStruct()
    {
    }

    public bool Equals(FpExplicitDefaultStruct other) => X == other.X && string.Equals(Tag, other.Tag, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is FpExplicitDefaultStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Tag);
}

[StructLayout(LayoutKind.Auto)]
public struct FpExplicitScalarDefaultStruct : IEquatable<FpExplicitScalarDefaultStruct>
{
    public int X { get; set; } = 42;
    public long Y { get; set; } = 99L;

    public FpExplicitScalarDefaultStruct()
    {
    }

    public bool Equals(FpExplicitScalarDefaultStruct other) => X == other.X && Y == other.Y;
    public override bool Equals(object? obj) => obj is FpExplicitScalarDefaultStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y);
}

[StructLayout(LayoutKind.Auto)]
public struct FpInitOnlyScalarStruct : IEquatable<FpInitOnlyScalarStruct>
{
    public int A { get; init; }
    public long B { get; init; }

    public bool Equals(FpInitOnlyScalarStruct other) => A == other.A && B == other.B;
    public override bool Equals(object? obj) => obj is FpInitOnlyScalarStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(A, B);
}

[StructLayout(LayoutKind.Auto)]
public struct FpInitOnlyStruct : IEquatable<FpInitOnlyStruct>
{
    public int A { get; init; }
    public string? B { get; init; }

    public bool Equals(FpInitOnlyStruct other) => A == other.A && string.Equals(B, other.B, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is FpInitOnlyStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(A, B);
}

[StructLayout(LayoutKind.Auto)]
public struct FpRequiredMemberStruct : IEquatable<FpRequiredMemberStruct>
{
    [XmlRequired]
    public string Code { get; set; }
    public int Count { get; set; }

    public bool Equals(FpRequiredMemberStruct other) => string.Equals(Code, other.Code, StringComparison.Ordinal) && Count == other.Count;
    public override bool Equals(object? obj) => obj is FpRequiredMemberStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Code, Count);
}

[StructLayout(LayoutKind.Auto)]
public struct FpSetsRequiredStruct : IEquatable<FpSetsRequiredStruct>
{
    public required int Id { get; init; }
    public required string Name { get; init; }

    [SetsRequiredMembers]
    public FpSetsRequiredStruct(int id, string name)
    {
        Id = id;
        Name = name;
    }

    public bool Equals(FpSetsRequiredStruct other) => Id == other.Id && string.Equals(Name, other.Name, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is FpSetsRequiredStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Id, Name);
}

[StructLayout(LayoutKind.Auto)]
public struct FpMultiCtorMarkedStruct : IEquatable<FpMultiCtorMarkedStruct>
{
    public int A { get; }
    public string B { get; }

    public FpMultiCtorMarkedStruct(int a)
    {
        A = a;
        B = "wrong";
    }

    [XmlConstructor]
    public FpMultiCtorMarkedStruct(int a, string b = "defaultB")
    {
        A = a;
        B = b;
    }

    public bool Equals(FpMultiCtorMarkedStruct other) => A == other.A && string.Equals(B, other.B, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is FpMultiCtorMarkedStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(A, B);
}

[StructLayout(LayoutKind.Auto)]
public struct FpDefaultValueAttrStruct : IEquatable<FpDefaultValueAttrStruct>
{
    [DefaultValue(8080)]
    public int Port { get; set; }

    [DefaultValue("localhost")]
    public string? Host { get; set; }

    public bool Equals(FpDefaultValueAttrStruct other) => Port == other.Port && string.Equals(Host, other.Host, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is FpDefaultValueAttrStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Port, Host);
}

[StructLayout(LayoutKind.Auto)]
public struct FpFieldAndAttrStruct : IEquatable<FpFieldAndAttrStruct>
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

    public bool Equals(FpFieldAndAttrStruct other) =>
        Id == other.Id &&
        string.Equals(Name, other.Name, StringComparison.Ordinal) &&
        Priority == other.Priority &&
        RawCode == other.RawCode &&
        string.Equals(WriteOnlyNote, other.WriteOnlyNote, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is FpFieldAndAttrStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Id, Name, Priority, RawCode, WriteOnlyNote);
}

[XmlRoot("TaggedStruct")]
[StructLayout(LayoutKind.Auto)]
public struct FpAttrTextStruct : IEquatable<FpAttrTextStruct>
{
    [XmlAttribute("code")]
    public string? Code { get; set; }

    [XmlText]
    public string? Body { get; set; }

    public bool Equals(FpAttrTextStruct other) =>
        string.Equals(Code, other.Code, StringComparison.Ordinal) &&
        string.Equals(Body, other.Body, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is FpAttrTextStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Code, Body);
}

[StructLayout(LayoutKind.Auto)]
public readonly record struct FpCompactMoney(
    [property: XmlAttribute("ccy")] string Currency,
    [property: XmlText] decimal Value);

[StructLayout(LayoutKind.Auto)]
public struct FpEmptyStruct : IEquatable<FpEmptyStruct>
{
    public bool Equals(FpEmptyStruct other) => true;
    public override bool Equals(object? obj) => obj is FpEmptyStruct;
    public override int GetHashCode() => 0;
}

[StructLayout(LayoutKind.Auto)]
public struct FpBox<T> : IEquatable<FpBox<T>>
{
    public T Value { get; set; }

    public bool Equals(FpBox<T> other) => EqualityComparer<T>.Default.Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is FpBox<T> other && Equals(other);
    public override int GetHashCode() => Value is null ? 0 : EqualityComparer<T>.Default.GetHashCode(Value);
}

[StructLayout(LayoutKind.Auto)]
public readonly record struct FpRange<T>(T Min, T Max);

public sealed class FpStructCollectionsHost
{
    public FpMutablePoint Direct { get; set; }
    public FpMutablePoint? Optional { get; set; }
    public FpMutablePoint[]? PointsArray { get; set; }
    public List<FpMutablePoint>? PointsList { get; set; }
    public List<FpMutablePoint?>? NullablePointsList { get; set; }
    public FpMutablePoint?[]? NullablePointsArray { get; set; }
    public ImmutableArray<FpMutablePoint> ImmutablePoints { get; set; }
    public ReadOnlyCollection<FpMutablePoint>? ReadOnlyPoints { get; set; }
    public HashSet<FpMutablePoint>? HashPoints { get; set; }
    public FrozenSet<FpMutablePoint>? FrozenPoints { get; set; }
    public Dictionary<string, FpMutablePoint>? PointDict { get; set; }
    public Dictionary<string, FpMutablePoint?>? NullablePointDict { get; set; }
    public FrozenDictionary<string, FpMutablePoint>? FrozenPointDict { get; set; }
    public ImmutableDictionary<string, FpMutablePoint>? ImmutablePointDict { get; set; }

    [XmlElement("Pt", IsUnwrapped = true)]
    public List<FpMutablePoint>? UnwrappedPoints { get; set; }

    [XmlElement("OptPt", IsUnwrapped = true)]
    public FpMutablePoint?[]? UnwrappedNullablePoints { get; set; }
}

public sealed class FpZeroAllocCollectionsHost
{
    public FpMutablePoint Direct { get; set; }
    public FpMutablePoint? Optional { get; set; }
    public FpMutablePoint[]? PointsArray { get; set; }
    public List<FpMutablePoint>? PointsList { get; set; }
    public List<FpMutablePoint?>? NullablePointsList { get; set; }
    public ImmutableArray<FpMutablePoint> ImmutablePoints { get; set; }
    public FrozenSet<FpMutablePoint>? FrozenPoints { get; set; }
    public Dictionary<string, FpMutablePoint>? PointDict { get; set; }
    public Dictionary<string, FpMutablePoint?>? NullablePointDict { get; set; }
}

public sealed class FpTuplesHost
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

public sealed record FpRecordWithStructParam(
    FpMoney Price,
    FpMoney? Discount,
    [property: XmlElement("Tag", IsUnwrapped = true)] List<FpMutablePoint> Points,
    Dictionary<string, FpScalarRecord> Scores);

[StructLayout(LayoutKind.Auto)]
public struct FpImpureDefaultCtorStruct
{
    public static int CtorCount;
    public int Value { get; set; }

    public FpImpureDefaultCtorStruct()
    {
        Interlocked.Increment(ref CtorCount);
        Value = 7;
    }
}

[StructLayout(LayoutKind.Auto)]
public struct FpImpureParamCtorStruct
{
    public static int CtorCount;
    public int Value { get; }

    public FpImpureParamCtorStruct(int value)
    {
        Interlocked.Increment(ref CtorCount);
        Value = value;
    }
}

[StructLayout(LayoutKind.Auto)]
public struct FpImpureSetterStruct
{
    public static int SetterCount;
    private int _value;

    public int Value
    {
        get => _value;
        set
        {
            Interlocked.Increment(ref SetterCount);
            _value = value;
        }
    }
}

[StructLayout(LayoutKind.Auto)]
public struct FpMutatingGetterStruct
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

public sealed class FpPrefixIntConverter : XmlConverter<int>
{
    public override int Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string raw = reader.ReadElementContentAsString();
        return raw.StartsWith("v:", StringComparison.Ordinal)
            ? int.Parse(raw[2..], CultureInfo.InvariantCulture)
            : int.Parse(raw, CultureInfo.InvariantCulture);
    }

    public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options) =>
        writer.WriteString("v:" + value.ToString(CultureInfo.InvariantCulture));
}

[StructLayout(LayoutKind.Auto)]
public struct FpStructWithLeafConverter : IEquatable<FpStructWithLeafConverter>
{
    public string? Label { get; set; }

    [XmlConverter(typeof(FpPrefixIntConverter))]
    public int Coded { get; set; }

    public bool Equals(FpStructWithLeafConverter other) => string.Equals(Label, other.Label, StringComparison.Ordinal) && Coded == other.Coded;
    public override bool Equals(object? obj) => obj is FpStructWithLeafConverter other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Label, Coded);
}

public sealed class FpNullableStructIgnoreHost
{
    public FpMutablePoint? Optional { get; set; }
    public FpMutablePoint? PresentDefault { get; set; }
}

public sealed class FpNonNullableStructIgnoreHost
{
    public FpMutablePoint Required { get; set; }
}

public sealed class FpNonNullAnnotatedStructHost
{
    public FpMutablePoint? NonNullOptional { get; set; } = new FpMutablePoint { X = 1, Y = 2, Active = true };
    public FpMoney Money { get; set; }
}

[DataContract(Name = "FpDataContractExplicitDefaultStruct", Namespace = "urn:fp-dc")]
[StructLayout(LayoutKind.Auto)]
public struct FpDataContractExplicitDefaultStruct : IEquatable<FpDataContractExplicitDefaultStruct>
{
    [DataMember]
    public int X { get; set; } = 42;

    [DataMember]
    public string? Label { get; set; }

    public FpDataContractExplicitDefaultStruct()
    {
    }

    public bool Equals(FpDataContractExplicitDefaultStruct other) =>
        X == other.X && string.Equals(Label, other.Label, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is FpDataContractExplicitDefaultStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Label);
}

[StructLayout(LayoutKind.Auto)]
public struct FpOutOnlyCtorStruct : IEquatable<FpOutOnlyCtorStruct>
{
    public static int CtorCount;
    public int Seed { get; set; }
    public int Value { get; set; }

    public FpOutOnlyCtorStruct(out int ignored)
    {
        Interlocked.Increment(ref CtorCount);
        ignored = 99;
        Seed = 42;
        Value = 0;
    }

    public bool Equals(FpOutOnlyCtorStruct other) => Seed == other.Seed && Value == other.Value;
    public override bool Equals(object? obj) => obj is FpOutOnlyCtorStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Seed, Value);
}

public sealed class FpCustomDefaultHost
{
    public FpMutablePoint Point { get; set; }
    public string? Name { get; set; }
}

public sealed class FpCustomDefaultContext(XmlSerializerOptions options) : XmlSerializerContext(options)
{
    private readonly XmlTypeInfo _hostInfo = new XmlTypeInfo<FpCustomDefaultHost>(
        "FpCustomDefaultHost",
        static () => new FpCustomDefaultHost(),
        [
            XmlPropertyInfo.Create<FpMutablePoint>(
                "Point",
                static o => ((FpCustomDefaultHost)o).Point,
                static (o, v) => ((FpCustomDefaultHost)o).Point = v),
            new XmlPropertyInfo(
                "Name",
                typeof(string),
                static o => ((FpCustomDefaultHost)o).Name,
                static (o, v) => ((FpCustomDefaultHost)o).Name = (string?)v)
        ]);

    private readonly XmlTypeInfo _pointInfo = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FpMutablePoint))!;

    public override XmlTypeInfo? GetTypeInfo(Type type) =>
        type == typeof(FpCustomDefaultHost) ? _hostInfo :
        type == typeof(FpMutablePoint) ? _pointInfo : null;
}

[StructLayout(LayoutKind.Auto)]
public struct FpQNameAttrAndElemStruct : IEquatable<FpQNameAttrAndElemStruct>
{
    [XmlAttribute("attrQ")]
    public XmlQualifiedName? AttrQ { get; set; }

    public XmlQualifiedName? ElemQ { get; set; }

    public bool Equals(FpQNameAttrAndElemStruct other) =>
        Equals(AttrQ, other.AttrQ) && Equals(ElemQ, other.ElemQ);
    public override bool Equals(object? obj) => obj is FpQNameAttrAndElemStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(AttrQ, ElemQ);
}

#endregion

// ZeroBoxing_WriteAndRead_AllocateZeroBytes asserts == 0 bytes across S.Serialize/S.Deserialize (ArrayPool<byte>.Shared).
[NonParallelizable]
public sealed class FastPathStructAndTupleTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    #region Direct Fast-Path Engagement & Compiled JIT Verification

    [Test]
    public void DirectFastPath_Engages_And_Compiles_For_All_Pure_Struct_And_Tuple_Shapes()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        VerifyDirectAndCompiled(new FpMutablePoint { X = 10, Y = -20, Active = true }, opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled<FpMutablePoint?>(new FpMutablePoint { X = 10, Y = -20, Active = true }, opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled<FpMutablePoint?>(null, opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpScalarRecord(1, 2L, 3.5m, true), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpMoney(19.95m, "USD"), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpOrderSpan(new FpMoney(10m, "USD"), new FpMoney(1m, "USD")), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpOrderSpan(new FpMoney(10m, "USD"), null), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpReadOnlyVec(3, -4), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpNestedStruct { Start = new FpMutablePoint { X = 1, Y = 2, Active = true }, End = new FpMutablePoint { X = 3, Y = 4, Active = false }, Weight = 9 }, opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpExplicitDefaultStruct { X = 5, Tag = "custom" }, opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpInitOnlyStruct { A = 77, B = "init" }, opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpSetsRequiredStruct(9, "req"), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpMultiCtorMarkedStruct(8, "chosen"), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpAttrTextStruct { Code = "A1", Body = "hello <world>" }, opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpCompactMoney("EUR", 12.5m), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpEmptyStruct(), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpBox<int> { Value = 55 }, opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpBox<FpMoney> { Value = new FpMoney(4.25m, "GBP") }, opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new FpRange<DateOnly>(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new KeyValuePair<int, long>(7, 999L), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(new KeyValuePair<string, int>("k", 42), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled<KeyValuePair<string, int>?>(new KeyValuePair<string, int>("k", 42), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(default(ValueTuple), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(ValueTuple.Create(42), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled((1, 2L, true), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled((1, "two", 3m), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled((1, 2, 3, 4, 5, 6, 7, 8), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled((1, 2, 3, 4, 5, 6, 7, 8, "nine"), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(Tuple.Create(42), opts, expectCompiledWrite: true, expectCompiledRead: true);
        VerifyDirectAndCompiled(Tuple.Create(7, "seven"), opts, expectCompiledWrite: true, expectCompiledRead: true);
        // 8-arity Tuple<..., TRest> checks `rest is ITupleInternal` in ctor so Read uses deferred materialization; Write compiles!
        VerifyDirectAndCompiled(Tuple.Create(1, 2, 3, 4, 5, 6, 7, 8), opts, expectCompiledWrite: true, expectCompiledRead: false);

        // Field-bearing struct with [XmlIncludeMember] + [XmlAttribute] + [XmlPropertyOrder] + WhenReading
        var fieldVal = new FpFieldAndAttrStruct { Id = 5, Name = "alpha", Priority = 9, RawCode = 321, WriteOnlyNote = "omitOnRead" };
        ReflectionFastWrite.TrySerializeToBytes(in fieldVal, opts, rootInfo: null, out byte[]? fieldBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(fieldBytes!).ShouldBe("<FpFieldAndAttrStruct id=\"5\"><WriteOnlyNote>omitOnRead</WriteOnlyNote><RawCode>321</RawCode><Priority>9</Priority><Name>alpha</Name></FpFieldAndAttrStruct>");
        ReflectionFastRead.TryDeserializeSpan<FpFieldAndAttrStruct>(fieldBytes!, opts, rootInfo: null, out FpFieldAndAttrStruct fieldRead).ShouldBeTrue();
        fieldRead.Id.ShouldBe(5);
        fieldRead.Name.ShouldBe("alpha");
        fieldRead.Priority.ShouldBe(9);
        fieldRead.RawCode.ShouldBe(321);
        fieldRead.WriteOnlyNote.ShouldBeNull();
    }

    private static void VerifyDirectAndCompiled<T>(T value, XmlSerializerOptions opts, bool expectCompiledWrite, bool expectCompiledRead)
    {
        byte[]? bytes = null;
        string? xml = null;
        T? parsed = default;

        // Warmup >= 3 calls to trigger JIT compilation (HitCount >= 2)
        for (int i = 0; i < 4; i++)
        {
            ReflectionFastWrite.TrySerializeToBytes(in value, opts, rootInfo: null, out bytes).ShouldBeTrue($"FastWrite bytes declined for {typeof(T)}");
            ReflectionFastWrite.TrySerializeToString(in value, opts, rootInfo: null, out xml).ShouldBeTrue($"FastWrite string declined for {typeof(T)}");
            Encoding.UTF8.GetString(bytes!).ShouldBe(xml);

            using (var ms = new MemoryStream())
            {
                ReflectionFastWrite.TrySerializeToStream(ms, in value, opts, rootInfo: null).ShouldBeTrue($"FastWrite stream declined for {typeof(T)}");
                Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(xml);
            }

            var bw = new ArrayBufferWriter<byte>(256);
            ReflectionFastWrite.TrySerializeToBufferWriterBounded(in value, opts, rootInfo: null, bw, int.MaxValue).ShouldBeTrue($"FastWrite IBufferWriter declined for {typeof(T)}");
            Encoding.UTF8.GetString(bw.WrittenSpan).ShouldBe(xml);

            ReflectionFastRead.TryDeserializeSpan<T>(bytes!, opts, rootInfo: null, out parsed).ShouldBeTrue($"FastRead span declined for {typeof(T)}");
            parsed.ShouldBe(value);

            ReflectionFastRead.TryDeserializeChars<T>(xml!.AsSpan(), opts, rootInfo: null, out T? fromChars).ShouldBeTrue($"FastRead chars declined for {typeof(T)}");
            fromChars.ShouldBe(value);

            using (var inMs = new MemoryStream(bytes!))
            {
                ReflectionFastRead.TryDeserializeStream<T>(inMs, opts, rootInfo: null, out T? fromStream).ShouldBeTrue($"FastRead stream declined for {typeof(T)}");
                fromStream.ShouldBe(value);
            }
        }

        // Verify parity with public XmlSerializer APIs
        S.Serialize(value, opts).ShouldBe(xml);
        S.Deserialize<T>(xml!, opts).ShouldBe(value);
        S.Deserialize<T>(bytes!.AsSpan(), opts).ShouldBe(value);

        if (!RuntimeFeature.IsDynamicCodeSupported)
            return;

        Type actualType = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        XmlTypeInfo info = opts.GetTypeInfoCore(actualType);

        if (expectCompiledWrite)
        {
            var writePlan = Volatile.Read(ref info.FastWritePlan).ShouldBeOfType<ReflectionFastWrite.FastWritePlan>();
            if (actualType.IsValueType)
            {
                if (Nullable.GetUnderlyingType(typeof(T)) is not null)
                    writePlan.CompiledNullableStructRoot.ShouldNotBeNull();
                else
                    writePlan.CompiledStructRoot.ShouldNotBeNull();
            }
            else
            {
                writePlan.CompiledBody.ShouldNotBeNull();
            }
        }

        if (expectCompiledRead)
        {
            var readPlan = Volatile.Read(ref info.FastReadPlan).ShouldBeOfType<ReflectionFastRead.FastReadPlan>();
            if (actualType.IsValueType)
            {
                if (Nullable.GetUnderlyingType(typeof(T)) is not null)
                {
                    if (value is not null)
                        readPlan.CompiledTypedNullableStructReader.ShouldNotBeNull();
                }
                else
                {
                    readPlan.CompiledTypedStructReader.ShouldNotBeNull();
                }
            }
            else
            {
                readPlan.CompiledReader.ShouldNotBeNull();
            }
        }
    }

    #endregion

    #region Zero-Boxing / 0-Byte Allocation Verification

    [Test]
    public void ZeroBoxing_WriteAndRead_AllocateZeroBytes_OnPureStructs_Nullables_Pairs_Tuples_And_Collections()
    {
        if (!RuntimeFeature.IsDynamicCodeSupported)
            return;

        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        // 1. Mutable scalar struct
        AssertZeroAllocWriteAndRead(new FpMutablePoint { X = 123, Y = -456789L, Active = true }, opts);

        // 2. Readonly record struct
        AssertZeroAllocWriteAndRead(new FpScalarRecord(17, 9876543210L, 123.45m, true), opts);

        // 3. Explicit C# 10 public parameterless ctor struct (scalar fields)
        AssertZeroAllocWriteAndRead(new FpExplicitScalarDefaultStruct { X = 77, Y = 88L }, opts);

        // 4. Init-only struct (implicit default ctor)
        AssertZeroAllocWriteAndRead(new FpInitOnlyScalarStruct { A = 5, B = 600L }, opts);

        // 5. Nested struct inside struct (both non-null and omitted-null Nullable<TStruct> child)
        AssertZeroAllocWriteAndRead(new FpNestedStruct
        {
            Start = new FpMutablePoint { X = 1, Y = 2, Active = true },
            End = new FpMutablePoint { X = 3, Y = 4, Active = false },
            Weight = 42
        }, opts);
        var omitNullOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
        omitNullOpts.MakeReadOnly();
        AssertZeroAllocWriteAndRead(new FpNestedStruct
        {
            Start = new FpMutablePoint { X = 5, Y = 6, Active = false },
            End = null,
            Weight = 11
        }, omitNullOpts);

        // 6. KeyValuePair<int, long>
        AssertZeroAllocWriteAndRead(new KeyValuePair<int, long>(9, 999999L), opts);

        // 7. ValueTuple (0-arity, 3-arity, 8-arity nested Rest)
        AssertZeroAllocWriteAndRead(default(ValueTuple), opts);
        AssertZeroAllocWriteAndRead((42, -99L, true), opts);
        AssertZeroAllocWriteAndRead((1, 2, 3, 4, 5, 6, 7, 8), opts);

        // 8. Nullable<TStruct> (non-null -> 0 bytes Write & Read; null with xsi:nil -> 0 bytes Write & zero struct boxing on Read)
        AssertZeroAllocWriteAndRead<FpMutablePoint?>(new FpMutablePoint { X = 7, Y = 8, Active = true }, opts);
        AssertZeroAllocWriteAndRead<FpScalarRecord?>(new FpScalarRecord(1, 2L, 3m, false), opts);
        AssertZeroAllocWriteNullableNull<FpMutablePoint?>(opts);
        AssertZeroAllocWriteNullableNull<FpScalarRecord?>(opts);

        // 9. Zero-boxing Write of collections & dictionaries of structs + Nullable<TStruct>
        var host = new FpZeroAllocCollectionsHost
        {
            Direct = new FpMutablePoint { X = 1, Y = 2, Active = true },
            Optional = new FpMutablePoint { X = 3, Y = 4, Active = false },
            PointsArray = [new FpMutablePoint { X = 5, Y = 6, Active = true }, new FpMutablePoint { X = 7, Y = 8, Active = false }],
            PointsList = [new FpMutablePoint { X = 9, Y = 10, Active = true }],
            NullablePointsList = [null, new FpMutablePoint { X = 11, Y = 12, Active = false }],
            ImmutablePoints = [new FpMutablePoint { X = 13, Y = 14, Active = true }],
            FrozenPoints = FrozenSet.ToFrozenSet([new FpMutablePoint { X = 15, Y = 16, Active = true }]),
            PointDict = new Dictionary<string, FpMutablePoint>(StringComparer.Ordinal)
            {
                ["a"] = new FpMutablePoint { X = 17, Y = 18, Active = true },
                ["b"] = new FpMutablePoint { X = 19, Y = 20, Active = false }
            },
            NullablePointDict = new Dictionary<string, FpMutablePoint?>(StringComparer.Ordinal)
            {
                ["x"] = null,
                ["y"] = new FpMutablePoint { X = 21, Y = 22, Active = true }
            }
        };

        var writer = new ArrayBufferWriter<byte>(8192);
        for (int i = 0; i < 6; i++)
        {
            writer.Clear();
            S.Serialize(writer, host, opts);
        }

        long beforeColWrite = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++)
        {
            writer.ResetWrittenCount();
            S.Serialize(writer, host, opts);
        }
        long colWriteAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeColWrite;
        colWriteAlloc.ShouldBe(0L);
    }

    private static void AssertZeroAllocWriteAndRead<T>(T value, XmlSerializerOptions opts)
    {
        var writer = new ArrayBufferWriter<byte>(4096);
        // Warmup both Write and Read past JIT compilation threshold
        for (int i = 0; i < 6; i++)
        {
            writer.ResetWrittenCount();
            S.Serialize(writer, value, opts);
        }
        byte[] payload = writer.WrittenSpan.ToArray();
        for (int i = 0; i < 6; i++)
        {
            T? warmed = S.Deserialize<T>(payload.AsSpan(), opts);
            warmed.ShouldBe(value);
        }

        // Measure Write over 50 iterations -> MUST be 0 bytes allocated!
        long beforeWrite = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++)
        {
            writer.ResetWrittenCount();
            S.Serialize(writer, value, opts);
        }
        long writeAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeWrite;
        (writeAlloc == 0L).ShouldBeTrue($"Expected 0 bytes allocated writing {typeof(T)}, got {writeAlloc} bytes.");

        // Measure Read over 50 iterations -> MUST be 0 bytes allocated!
        ReadOnlySpan<byte> span = payload;
        long beforeRead = GC.GetAllocatedBytesForCurrentThread();
        T? last = default;
        for (int i = 0; i < 50; i++)
        {
            last = S.Deserialize<T>(span, opts);
        }
        long readAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeRead;
        last.ShouldBe(value);
        (readAlloc == 0L).ShouldBeTrue($"Expected 0 bytes allocated reading {typeof(T)}, got {readAlloc} bytes.");
    }

    private static void AssertZeroAllocWriteNullableNull<T>(XmlSerializerOptions opts)
    {
        T value = default!;
        var writer = new ArrayBufferWriter<byte>(4096);
        for (int i = 0; i < 6; i++)
        {
            writer.ResetWrittenCount();
            S.Serialize(writer, value, opts);
        }
        byte[] payload = writer.WrittenSpan.ToArray();

        long beforeWrite = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++)
        {
            writer.ResetWrittenCount();
            S.Serialize(writer, value, opts);
        }
        long writeAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeWrite;
        (writeAlloc == 0L).ShouldBeTrue($"Expected 0 bytes allocated writing null {typeof(T)}, got {writeAlloc} bytes.");

        ReflectionFastRead.TryDeserializeSpan<T>(payload, opts, rootInfo: null, out T? parsed).ShouldBeTrue();
        parsed.ShouldBe(value);
    }

    #endregion

    #region Collections, Dictionaries, Unwrapped, Root Collections & Tuples

    [Test]
    public void FastPath_StructCollections_Dictionaries_Unwrapped_And_RootCollections_RoundTrip()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        var host = new FpStructCollectionsHost
        {
            Direct = new FpMutablePoint { X = 1, Y = 2, Active = true },
            Optional = new FpMutablePoint { X = 3, Y = 4, Active = false },
            PointsArray = [new FpMutablePoint { X = 5, Y = 6, Active = true }, new FpMutablePoint { X = 7, Y = 8, Active = false }],
            PointsList = [new FpMutablePoint { X = 9, Y = 10, Active = true }],
            NullablePointsList = [null, new FpMutablePoint { X = 11, Y = 12, Active = false }],
            NullablePointsArray = [new FpMutablePoint { X = 13, Y = 14, Active = true }, null],
            ImmutablePoints = [new FpMutablePoint { X = 15, Y = 16, Active = true }],
            ReadOnlyPoints = new ReadOnlyCollection<FpMutablePoint>([new FpMutablePoint { X = 17, Y = 18, Active = false }]),
            HashPoints = [new FpMutablePoint { X = 19, Y = 20, Active = true }],
            FrozenPoints = FrozenSet.ToFrozenSet([new FpMutablePoint { X = 21, Y = 22, Active = false }]),
            PointDict = new Dictionary<string, FpMutablePoint>(StringComparer.Ordinal)
            {
                ["p1"] = new FpMutablePoint { X = 23, Y = 24, Active = true },
                ["p2"] = new FpMutablePoint { X = 25, Y = 26, Active = false }
            },
            NullablePointDict = new Dictionary<string, FpMutablePoint?>(StringComparer.Ordinal)
            {
                ["nil"] = null,
                ["val"] = new FpMutablePoint { X = 27, Y = 28, Active = true }
            },
            FrozenPointDict = FrozenDictionary.ToFrozenDictionary([new KeyValuePair<string, FpMutablePoint>("fk", new FpMutablePoint { X = 29, Y = 30, Active = true })]),
            ImmutablePointDict = ImmutableDictionary.CreateRange([new KeyValuePair<string, FpMutablePoint>("ik", new FpMutablePoint { X = 31, Y = 32, Active = false })]),
            UnwrappedPoints = [new FpMutablePoint { X = 33, Y = 34, Active = true }, new FpMutablePoint { X = 35, Y = 36, Active = false }],
            UnwrappedNullablePoints = [null, new FpMutablePoint { X = 37, Y = 38, Active = true }]
        };

        byte[]? utf8 = null;
        FpStructCollectionsHost? copy = null;
        for (int i = 0; i < 4; i++)
        {
            ReflectionFastWrite.TrySerializeToBytes(host, typeof(FpStructCollectionsHost), opts, rootInfo: null, out utf8).ShouldBeTrue();
            ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(FpStructCollectionsHost), opts, rootInfo: null, out object? obj).ShouldBeTrue();
            copy = obj.ShouldBeOfType<FpStructCollectionsHost>();
        }

        copy!.Direct.ShouldBe(host.Direct);
        copy.Optional.ShouldBe(host.Optional);
        copy.PointsArray.ShouldBe(host.PointsArray);
        copy.PointsList.ShouldBe(host.PointsList);
        copy.NullablePointsList.ShouldBe(host.NullablePointsList);
        copy.NullablePointsArray.ShouldBe(host.NullablePointsArray);
        copy.ImmutablePoints.ShouldBe<FpMutablePoint>(host.ImmutablePoints);
        copy.ReadOnlyPoints.ShouldBe(host.ReadOnlyPoints);
        copy.HashPoints!.SetEquals(host.HashPoints).ShouldBeTrue();
        copy.FrozenPoints!.SetEquals(host.FrozenPoints).ShouldBeTrue();
        copy.PointDict.ShouldBe(host.PointDict);
        copy.NullablePointDict.ShouldBe(host.NullablePointDict);
        copy.FrozenPointDict!["fk"].ShouldBe(host.FrozenPointDict["fk"]);
        copy.ImmutablePointDict!["ik"].ShouldBe(host.ImmutablePointDict["ik"]);
        copy.UnwrappedPoints.ShouldBe(host.UnwrappedPoints);
        copy.UnwrappedNullablePoints.ShouldBe(host.UnwrappedNullablePoints);

        // Parameterized record containing struct, Nullable<TStruct>, unwrapped struct list, and struct dictionary
        var rec = new FpRecordWithStructParam(
            new FpMoney(50m, "USD"),
            null,
            [new FpMutablePoint { X = 1, Y = 2, Active = true }],
            new Dictionary<string, FpScalarRecord>(StringComparer.Ordinal) { ["s1"] = new FpScalarRecord(1, 2L, 3m, true) });
        for (int i = 0; i < 4; i++)
        {
            ReflectionFastWrite.TrySerializeToBytes(rec, typeof(FpRecordWithStructParam), opts, rootInfo: null, out byte[]? recBytes).ShouldBeTrue();
            ReflectionFastRead.TryDeserializeSpan(recBytes!, typeof(FpRecordWithStructParam), opts, rootInfo: null, out object? recObj).ShouldBeTrue();
            var recCopy = recObj.ShouldBeOfType<FpRecordWithStructParam>();
            recCopy.Price.ShouldBe(rec.Price);
            recCopy.Discount.ShouldBeNull();
            recCopy.Points.ShouldBe(rec.Points);
            recCopy.Scores.ShouldBe(rec.Scores);
        }

        // Root collections & root dictionaries of structs & Nullable<TStruct>
        FpMutablePoint[] rootArr = [new FpMutablePoint { X = 1, Y = 2, Active = true }, new FpMutablePoint { X = 3, Y = 4, Active = false }];
        AssertRootCollectionFastPath(rootArr, opts);

        List<FpMutablePoint> rootList = [new FpMutablePoint { X = 5, Y = 6, Active = true }];
        AssertRootCollectionFastPath(rootList, opts);

        List<FpMutablePoint?> rootNullableList = [null, new FpMutablePoint { X = 7, Y = 8, Active = false }];
        AssertRootCollectionFastPath(rootNullableList, opts);

        FpMutablePoint?[] rootNullableArr = [new FpMutablePoint { X = 9, Y = 10, Active = true }, null];
        AssertRootCollectionFastPath(rootNullableArr, opts);

        ImmutableArray<FpMutablePoint> rootImm = [new FpMutablePoint { X = 11, Y = 12, Active = true }];
        AssertRootCollectionFastPath(rootImm, opts);

        ReadOnlyCollection<FpMutablePoint> rootRoc = new([new FpMutablePoint { X = 13, Y = 14, Active = false }]);
        AssertRootCollectionFastPath(rootRoc, opts);

        HashSet<FpMutablePoint> rootHash = [new FpMutablePoint { X = 15, Y = 16, Active = true }];
        AssertRootCollectionFastPath(rootHash, opts);

        FrozenSet<FpMutablePoint> rootFrozen = FrozenSet.ToFrozenSet([new FpMutablePoint { X = 17, Y = 18, Active = false }]);
        AssertRootCollectionFastPath(rootFrozen, opts);

        var rootDict = new Dictionary<string, FpMutablePoint>(StringComparer.Ordinal)
        {
            ["a"] = new FpMutablePoint { X = 1, Y = 2, Active = true },
            ["b"] = new FpMutablePoint { X = 3, Y = 4, Active = false }
        };
        AssertRootCollectionFastPath(rootDict, opts);

        var rootNullableDict = new Dictionary<string, FpMutablePoint?>(StringComparer.Ordinal)
        {
            ["nil"] = null,
            ["ok"] = new FpMutablePoint { X = 5, Y = 6, Active = true }
        };
        AssertRootCollectionFastPath(rootNullableDict, opts);

        FrozenDictionary<string, FpMutablePoint> rootFrozenDict = FrozenDictionary.ToFrozenDictionary(rootDict);
        AssertRootCollectionFastPath(rootFrozenDict, opts);

        ImmutableDictionary<string, FpMutablePoint> rootImmDict = ImmutableDictionary.CreateRange(rootDict);
        AssertRootCollectionFastPath(rootImmDict, opts);
    }

    private static void AssertRootCollectionFastPath<T>(T value, XmlSerializerOptions opts)
    {
        for (int i = 0; i < 3; i++)
        {
            ReflectionFastWrite.TrySerializeToBytes(value, typeof(T), opts, rootInfo: null, out byte[]? utf8).ShouldBeTrue($"Root FastWrite declined for {typeof(T)}");
            ReflectionFastRead.TryDeserializeSpan(utf8!, typeof(T), opts, rootInfo: null, out object? roundTripped).ShouldBeTrue($"Root FastRead declined for {typeof(T)}");
            S.Serialize((T)roundTripped!, opts).ShouldBe(Encoding.UTF8.GetString(utf8!));
        }
    }

    [Test]
    public void FastPath_TuplesAndPairsHost_RoundTrips_AllArities_And_Dictionaries()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        var host = new FpTuplesHost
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

        byte[]? bytes = null;
        FpTuplesHost? copy = null;
        for (int i = 0; i < 4; i++)
        {
            ReflectionFastWrite.TrySerializeToBytes(host, typeof(FpTuplesHost), opts, rootInfo: null, out bytes).ShouldBeTrue();
            ReflectionFastRead.TryDeserializeSpan(bytes!, typeof(FpTuplesHost), opts, rootInfo: null, out object? obj).ShouldBeTrue();
            copy = obj.ShouldBeOfType<FpTuplesHost>();
        }

        copy!.Pair.ShouldBe(host.Pair);
        copy.OptionalPair.ShouldBe(host.OptionalPair);
        copy.Pairs.ShouldBe(host.Pairs);
        copy.EmptyVt.ShouldBe(host.EmptyVt);
        copy.Vt1.ShouldBe(host.Vt1);
        copy.Vt3.ShouldBe(host.Vt3);
        copy.OptionalVt.ShouldBeNull();
        copy.Vt8.ShouldBe(host.Vt8);
        copy.Vt9.ShouldBe(host.Vt9);
        copy.Ref1.ShouldBe(host.Ref1);
        copy.Ref2.ShouldBe(host.Ref2);
        copy.Ref8.ShouldBe(host.Ref8);
        copy.VtDict.ShouldBe(host.VtDict);
        copy.RefTupleDict.ShouldBe(host.RefTupleDict);
    }

    #endregion

    #region Semantics, Defaults, Purity, Nil Rejections, Options & Transports

    [Test]
    public void FastPath_ExplicitDefaultCtor_DefaultValueAttr_Required_And_LeafConverter_PreserveExactSemantics()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        // Explicit C# 10 public parameterless ctor preserves field initializers for omitted elements (compiled AND deferred!)
        byte[] omittedXml = "<FpExplicitDefaultStruct><X>5</X></FpExplicitDefaultStruct>"u8.ToArray();
        for (int i = 0; i < 4; i++)
        {
            ReflectionFastRead.TryDeserializeSpan<FpExplicitDefaultStruct>(omittedXml, opts, rootInfo: null, out FpExplicitDefaultStruct parsed).ShouldBeTrue();
            parsed.X.ShouldBe(5);
            parsed.Tag.ShouldBe("seeded");
        }
        ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(omittedXml, typeof(FpExplicitDefaultStruct), opts, rootInfo: null, out object? defObj).ShouldBeTrue();
        var defParsed = defObj.ShouldBeOfType<FpExplicitDefaultStruct>();
        defParsed.X.ShouldBe(5);
        defParsed.Tag.ShouldBe("seeded");

        // [DefaultValue] + ApplyDefaultValuesOnRead on struct (compiled JIT AND deferred)
        var applyDefOpts = new XmlSerializerOptions { ApplyDefaultValuesOnRead = true };
        applyDefOpts.MakeReadOnly();
        byte[] emptyDefXml = "<FpDefaultValueAttrStruct />"u8.ToArray();
        for (int i = 0; i < 4; i++)
        {
            ReflectionFastRead.TryDeserializeSpan<FpDefaultValueAttrStruct>(emptyDefXml, applyDefOpts, rootInfo: null, out FpDefaultValueAttrStruct d).ShouldBeTrue();
            d.Port.ShouldBe(8080);
            d.Host.ShouldBe("localhost");
        }
        ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(emptyDefXml, typeof(FpDefaultValueAttrStruct), applyDefOpts, rootInfo: null, out object? defAttrObj).ShouldBeTrue();
        var defAttr = defAttrObj.ShouldBeOfType<FpDefaultValueAttrStruct>();
        defAttr.Port.ShouldBe(8080);
        defAttr.Host.ShouldBe("localhost");

        // Default parameter values + RespectRequiredConstructorParameters
        var reqCtorOpts = new XmlSerializerOptions { RespectRequiredConstructorParameters = true };
        reqCtorOpts.MakeReadOnly();
        ReflectionFastRead.TryDeserializeSpan<FpMultiCtorMarkedStruct>("<FpMultiCtorMarkedStruct><A>3</A></FpMultiCtorMarkedStruct>"u8, reqCtorOpts, rootInfo: null, out FpMultiCtorMarkedStruct defParam).ShouldBeTrue();
        defParam.ShouldBe(new FpMultiCtorMarkedStruct(3, "defaultB"));
        ReflectionFastRead.TryDeserializeSpan<FpMoney>("<FpMoney><Amount>1</Amount></FpMoney>"u8, reqCtorOpts, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpMoney>("<FpMoney><Amount>1</Amount></FpMoney>"u8, reqCtorOpts));

        // [XmlRequired] missing member rejected
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpRequiredMemberStruct>("<FpRequiredMemberStruct><Count>2</Count></FpRequiredMemberStruct>"u8, opts));

        // Leaf [XmlConverter] on struct works via deferred materialization on Read and fast path on Write
        var convVal = new FpStructWithLeafConverter { Label = "item", Coded = 42 };
        ReflectionFastWrite.TrySerializeToString(in convVal, opts, rootInfo: null, out string? convXml).ShouldBeTrue();
        convXml.ShouldBe("<FpStructWithLeafConverter><Label>item</Label><Coded>v:42</Coded></FpStructWithLeafConverter>");
        ReflectionFastRead.TryDeserializeSpan<FpStructWithLeafConverter>(Encoding.UTF8.GetBytes(convXml!), opts, rootInfo: null, out FpStructWithLeafConverter convRead).ShouldBeTrue();
        convRead.ShouldBe(convVal);
    }

    [Test]
    public void FastPath_WhenWritingNull_And_WhenWritingDefault_MatchGeneralEngineParity()
    {
        var nullOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
        nullOpts.MakeReadOnly();
        var defaultOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        defaultOpts.MakeReadOnly();

        var host = new FpNullableStructIgnoreHost
        {
            Optional = null,
            PresentDefault = default(FpMutablePoint)
        };

        // Nullable<TStruct>: null omitted under BOTH WhenWritingNull & WhenWritingDefault; non-null default(TStruct) IS written
        // (and under WhenWritingDefault, default scalar properties inside PresentDefault are omitted -> <PresentDefault />).
        const string expectedNull = "<FpNullableStructIgnoreHost><PresentDefault><X>0</X><Y>0</Y><Active>false</Active></PresentDefault></FpNullableStructIgnoreHost>";
        const string expectedDefault = "<FpNullableStructIgnoreHost><PresentDefault /></FpNullableStructIgnoreHost>";
        ReflectionFastWrite.TrySerializeToString(host, typeof(FpNullableStructIgnoreHost), nullOpts, rootInfo: null, out string? fastNullXml).ShouldBeTrue();
        fastNullXml.ShouldBe(expectedNull);
        ReflectionFastWrite.TrySerializeToString(host, typeof(FpNullableStructIgnoreHost), defaultOpts, rootInfo: null, out string? fastDefXml).ShouldBeTrue();
        fastDefXml.ShouldBe(expectedDefault);

        // Non-nullable struct property: allowed under WhenWritingNull, declines fast path & throws NotSupportedException under WhenWritingDefault
        var nonNullHost = new FpNonNullableStructIgnoreHost { Required = new FpMutablePoint { X = 1, Y = 2, Active = true } };
        ReflectionFastWrite.TrySerializeToString(nonNullHost, typeof(FpNonNullableStructIgnoreHost), nullOpts, rootInfo: null, out string? nonNullXml).ShouldBeTrue();
        nonNullXml.ShouldBe("<FpNonNullableStructIgnoreHost><Required><X>1</X><Y>2</Y><Active>true</Active></Required></FpNonNullableStructIgnoreHost>");
        ReflectionFastWrite.TrySerializeToString(nonNullHost, typeof(FpNonNullableStructIgnoreHost), defaultOpts, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(nonNullHost, defaultOpts));
    }

    [Test]
    public void FastPath_XsiNil_RejectedOnNonNullableStructs_AcrossAllPositions_And_Transports()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        // Warm up compiled readers first so compiled paths are also exercised!
        var warmupHost = new FpStructCollectionsHost
        {
            Direct = new FpMutablePoint { X = 1, Y = 2, Active = true },
            PointsArray = [new FpMutablePoint { X = 1, Y = 2, Active = true }],
            PointsList = [new FpMutablePoint { X = 1, Y = 2, Active = true }],
            ImmutablePoints = [new FpMutablePoint { X = 1, Y = 2, Active = true }],
            PointDict = new Dictionary<string, FpMutablePoint>(StringComparer.Ordinal) { ["a"] = new FpMutablePoint { X = 1, Y = 2, Active = true } },
            UnwrappedPoints = [new FpMutablePoint { X = 1, Y = 2, Active = true }]
        };
        byte[] warmBytes = S.SerializeToUtf8Bytes(warmupHost, opts);
        for (int i = 0; i < 4; i++)
        {
            _ = S.Deserialize<FpStructCollectionsHost>(warmBytes.AsSpan(), opts);
            _ = S.Deserialize<FpMutablePoint>("<FpMutablePoint><X>1</X><Y>2</Y><Active>true</Active></FpMutablePoint>"u8, opts);
            _ = S.Deserialize<FpMoney>("<FpMoney><Amount>1</Amount><Currency>USD</Currency></FpMoney>"u8, opts);
            _ = S.Deserialize<FpMutablePoint[]>("<Array><Item><X>1</X><Y>2</Y><Active>true</Active></Item></Array>"u8, opts);
            _ = S.Deserialize<Dictionary<string, FpMutablePoint>>("<Dictionary><Entry key=\"a\"><Value><X>1</X><Y>2</Y><Active>true</Active></Value></Entry></Dictionary>"u8, opts);
        }

        // 1. Root non-nullable structs reject xsi:nil
        string[] rootNilXmls =
        [
            $"<FpMutablePoint xmlns:i='{Xsi}' i:nil='true' />",
            $"<FpMoney xmlns:i='{Xsi}' i:nil='true' />",
            $"<KeyValuePair xmlns:i='{Xsi}' i:nil='true' />",
            $"<ValueTuple xmlns:i='{Xsi}' i:nil='true' />"
        ];
        Type[] rootTypes = [typeof(FpMutablePoint), typeof(FpMoney), typeof(KeyValuePair<string, int>), typeof((int, string))];
        for (int i = 0; i < rootTypes.Length; i++)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(rootNilXmls[i]);
            ReflectionFastRead.TryDeserializeSpan(utf8, rootTypes[i], opts, rootInfo: null, out _).ShouldBeFalse();
            ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(utf8, rootTypes[i], opts, rootInfo: null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(utf8.AsSpan(), rootTypes[i], opts));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            {
                using CoreXmlReader reader = opts.CreateReader(new StringReader(rootNilXmls[i]));
                S.Deserialize(reader, rootTypes[i], opts);
            });
        }

        // Generic typed span also rejects nil on non-nullable struct
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpMutablePoint>(Encoding.UTF8.GetBytes(rootNilXmls[0]).AsSpan(), opts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpMoney>(Encoding.UTF8.GetBytes(rootNilXmls[1]).AsSpan(), opts));

        // 2. Nested non-nullable struct property, array item, list item, unwrapped item, dictionary value ALL reject xsi:nil
        string[] nestedNilXmls =
        [
            $"<FpStructCollectionsHost xmlns:i='{Xsi}'><Direct i:nil='true' /></FpStructCollectionsHost>",
            $"<FpStructCollectionsHost xmlns:i='{Xsi}'><PointsArray><Item i:nil='true' /></PointsArray></FpStructCollectionsHost>",
            $"<FpStructCollectionsHost xmlns:i='{Xsi}'><PointsList><Item i:nil='true' /></PointsList></FpStructCollectionsHost>",
            $"<FpStructCollectionsHost xmlns:i='{Xsi}'><Pt i:nil='true' /></FpStructCollectionsHost>",
            $"<FpStructCollectionsHost xmlns:i='{Xsi}'><PointDict><Entry key='a'><Value i:nil='true' /></Entry></PointDict></FpStructCollectionsHost>"
        ];
        foreach (string xml in nestedNilXmls)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            ReflectionFastRead.TryDeserializeSpan(utf8, typeof(FpStructCollectionsHost), opts, rootInfo: null, out _).ShouldBeFalse();
            ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(utf8, typeof(FpStructCollectionsHost), opts, rootInfo: null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpStructCollectionsHost>(utf8.AsSpan(), opts));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            {
                using CoreXmlReader reader = opts.CreateReader(new StringReader(xml));
                S.Deserialize<FpStructCollectionsHost>(reader, opts);
            });
        }

        // 3. Root array & root dictionary of non-nullable structs reject nil items/values
        string rootArrNil = $"<Array xmlns:i='{Xsi}'><Item i:nil='true' /></Array>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpMutablePoint[]>(Encoding.UTF8.GetBytes(rootArrNil).AsSpan(), opts));
        string rootDictNil = $"<Dictionary xmlns:i='{Xsi}'><Entry key='a'><Value i:nil='true' /></Entry></Dictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Dictionary<string, FpMutablePoint>>(Encoding.UTF8.GetBytes(rootDictNil).AsSpan(), opts));
    }

    [Test]
    public void FastPath_ImpureStructCtorsSettersGetters_PreserveSingleExecutionAndImmutability()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        // 1. Impure explicit default struct ctor -> deferred materialization -> 0 ctor calls on malformed trailing garbage!
        FpImpureDefaultCtorStruct.CtorCount = 0;
        ReflectionFastRead.TryDeserializeSpan<FpImpureDefaultCtorStruct>(
            "<FpImpureDefaultCtorStruct><Value>99</Value></FpImpureDefaultCtorStruct><trailing/>"u8, opts, rootInfo: null, out _).ShouldBeFalse();
        FpImpureDefaultCtorStruct.CtorCount.ShouldBe(0);

        ReflectionFastRead.TryDeserializeSpan<FpImpureDefaultCtorStruct>(
            "<FpImpureDefaultCtorStruct><Value>99</Value></FpImpureDefaultCtorStruct>"u8, opts, rootInfo: null, out FpImpureDefaultCtorStruct okDef).ShouldBeTrue();
        FpImpureDefaultCtorStruct.CtorCount.ShouldBe(1);
        okDef.Value.ShouldBe(99);

        // 2. Impure parameterized struct ctor -> 0 ctor calls on trailing garbage, 1 on valid XML!
        FpImpureParamCtorStruct.CtorCount = 0;
        ReflectionFastRead.TryDeserializeSpan<FpImpureParamCtorStruct>(
            "<FpImpureParamCtorStruct><Value>55</Value></FpImpureParamCtorStruct><trailing/>"u8, opts, rootInfo: null, out _).ShouldBeFalse();
        FpImpureParamCtorStruct.CtorCount.ShouldBe(0);

        ReflectionFastRead.TryDeserializeSpan<FpImpureParamCtorStruct>(
            "<FpImpureParamCtorStruct><Value>55</Value></FpImpureParamCtorStruct>"u8, opts, rootInfo: null, out FpImpureParamCtorStruct okParam).ShouldBeTrue();
        FpImpureParamCtorStruct.CtorCount.ShouldBe(1);
        okParam.Value.ShouldBe(55);

        // 3. Impure struct setter -> 0 setter calls on trailing garbage, 1 on valid XML!
        FpImpureSetterStruct.SetterCount = 0;
        ReflectionFastRead.TryDeserializeSpan<FpImpureSetterStruct>(
            "<FpImpureSetterStruct><Value>77</Value></FpImpureSetterStruct><trailing/>"u8, opts, rootInfo: null, out _).ShouldBeFalse();
        FpImpureSetterStruct.SetterCount.ShouldBe(0);

        ReflectionFastRead.TryDeserializeSpan<FpImpureSetterStruct>(
            "<FpImpureSetterStruct><Value>77</Value></FpImpureSetterStruct>"u8, opts, rootInfo: null, out FpImpureSetterStruct okSetter).ShouldBeTrue();
        FpImpureSetterStruct.SetterCount.ShouldBe(1);
        okSetter.Value.ShouldBe(77);

        // 4. Mutating struct getter -> serializing does NOT mutate caller's local struct!
        var mut = new FpMutatingGetterStruct { Value = 10 };
        string mutXml = S.Serialize(mut, opts);
        mutXml.ShouldBe("<FpMutatingGetterStruct><Value>11</Value><ReadCount>11</ReadCount></FpMutatingGetterStruct>");
        mut.ReadCount.ShouldBe(10);

        // 5. Non-public [XmlConstructor] parameterless struct constructor is invoked (NOT bypassed via initobj)
        Type markedPrivateStruct = DefineMarkedPrivateParameterlessStruct();
        byte[] markedXml = "<FpMarkedPrivateStruct><Value>88</Value></FpMarkedPrivateStruct>"u8.ToArray();
        ReflectionFastRead.TryDeserializeSpan(markedXml, markedPrivateStruct, opts, rootInfo: null, out object? markedObj).ShouldBeTrue();
        ((bool)markedPrivateStruct.GetProperty("Initialized")!.GetValue(markedObj)!).ShouldBeTrue();
        ((int)markedPrivateStruct.GetProperty("Value")!.GetValue(markedObj)!).ShouldBe(88);
    }

    [Test]
    public async Task FastPath_Options_CoreReaderWriter_Indented_StreamingPipe_And_DeferredAot_Work()
    {
        // PropertyNameCaseInsensitive
        var ciOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        ciOpts.MakeReadOnly();
        byte[] ciXml = "<FpMutablePoint><x>4</x><y>5</y><ACTIVE>true</ACTIVE></FpMutablePoint>"u8.ToArray();
        for (int i = 0; i < 4; i++)
        {
            ReflectionFastRead.TryDeserializeSpan<FpMutablePoint>(ciXml, ciOpts, rootInfo: null, out FpMutablePoint ciPt).ShouldBeTrue();
            ciPt.ShouldBe(new FpMutablePoint { X = 4, Y = 5, Active = true });
        }

        // UnmappedMemberHandling.Disallow
        var disallowOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        disallowOpts.MakeReadOnly();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpMutablePoint>("<FpMutablePoint><X>1</X><Unknown>2</Unknown></FpMutablePoint>"u8, disallowOpts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpMoney>("<FpMoney><Amount>1</Amount><Currency>USD</Currency><Extra>x</Extra></FpMoney>"u8, disallowOpts));

        // MaxDepth
        var shallowOpts = new XmlSerializerOptions { MaxDepth = 2 };
        shallowOpts.MakeReadOnly();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpNestedStruct>("<FpNestedStruct><Start><X>1</X><Y>2</Y><Active>true</Active></Start></FpNestedStruct>"u8, shallowOpts));

        // RespectNullableAnnotations on reference member inside struct
        var strictNullOpts = new XmlSerializerOptions { RespectNullableAnnotations = true };
        strictNullOpts.MakeReadOnly();
        string nilMoneyCurrency = $"<FpMoney xmlns:i='{Xsi}'><Amount>1</Amount><Currency i:nil='true' /></FpMoney>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FpMoney>(Encoding.UTF8.GetBytes(nilMoneyCurrency).AsSpan(), strictNullOpts));

        // CoreXmlWriter & CoreXmlReader direct fast paths (including Nullable<TStruct> null & non-null)
        var stdOpts = new XmlSerializerOptions();
        stdOpts.MakeReadOnly();
        var nested = new FpNestedStruct
        {
            Start = new FpMutablePoint { X = 1, Y = 2, Active = true },
            End = new FpMutablePoint { X = 3, Y = 4, Active = false },
            Weight = 7
        };
        using (var ms = new MemoryStream())
        {
            using (CoreXmlWriter cw = stdOpts.CreateCandidateWriter(ms))
            {
                ReflectionFastWrite.TrySerializeToCoreWriter(cw, nested, typeof(FpNestedStruct), stdOpts, rootInfo: null).ShouldBeTrue();
                cw.Flush();
            }
            string written = Encoding.UTF8.GetString(ms.ToArray());
            written.ShouldBe("<FpNestedStruct><Start><X>1</X><Y>2</Y><Active>true</Active></Start><End><X>3</X><Y>4</Y><Active>false</Active></End><Weight>7</Weight></FpNestedStruct>");

            using CoreXmlReader cr = stdOpts.CreateReader(new StringReader(written));
            ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(FpNestedStruct), stdOpts, rootInfo: null, out object? readObj).ShouldBeTrue();
            readObj.ShouldBeOfType<FpNestedStruct>().ShouldBe(nested);
        }

        // CoreXmlWriter & CoreXmlReader with null Nullable<TStruct>
        using (var ms = new MemoryStream())
        {
            using (CoreXmlWriter cw = stdOpts.CreateCandidateWriter(ms))
            {
                ReflectionFastWrite.TrySerializeToCoreWriter(cw, null, typeof(FpMutablePoint?), stdOpts, rootInfo: null).ShouldBeTrue();
                cw.Flush();
            }
            string nilWritten = Encoding.UTF8.GetString(ms.ToArray());
            nilWritten.ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);

            using CoreXmlReader cr = stdOpts.CreateReader(new StringReader(nilWritten));
            ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(FpMutablePoint?), stdOpts, rootInfo: null, out object? nilObj).ShouldBeTrue();
            nilObj.ShouldBeNull();
        }

        // Indented write fast path
        var indentOpts = new XmlSerializerOptions { WriteIndented = true };
        indentOpts.MakeReadOnly();
        ReflectionFastWrite.TrySerializeToString(in nested, indentOpts, rootInfo: null, out string? indentedXml).ShouldBeTrue();
        (indentedXml!).ShouldContain("\n  <Start>",Shouldly.Case.Sensitive);
        S.Deserialize<FpNestedStruct>(indentedXml!, indentOpts).ShouldBe(nested);

        // Async PipeWriter streaming fast path (root struct AND root List<FpMutablePoint?>)
        var pipe = new Pipe();
        await S.SerializeAsync(pipe.Writer, nested, stdOpts);
        await pipe.Writer.CompleteAsync();
        byte[] pipeBytes = await ReadAllPipeBytesAsync(pipe.Reader);
        S.Deserialize<FpNestedStruct>(pipeBytes.AsSpan(), stdOpts).ShouldBe(nested);

        var listPipe = new Pipe();
        List<FpMutablePoint?> nullablePoints = [new FpMutablePoint { X = 1, Y = 2, Active = true }, null];
        await S.SerializeAsync(listPipe.Writer, nullablePoints, stdOpts);
        await listPipe.Writer.CompleteAsync();
        byte[] listPipeBytes = await ReadAllPipeBytesAsync(listPipe.Reader);
        S.Deserialize<List<FpMutablePoint?>>(listPipeBytes.AsSpan(), stdOpts).ShouldBe(nullablePoints);

        // Explicit NativeAOT deferred interpreted read path across structs, nullable structs, tuples, KVP, collections, and dictionaries
        AssertDeferredRead(nested, stdOpts);
        AssertDeferredRead<FpMutablePoint?>(new FpMutablePoint { X = 9, Y = 10, Active = true }, stdOpts);
        AssertDeferredRead<FpMutablePoint?>(null, stdOpts);
        AssertDeferredRead(new FpMoney(12.34m, "JPY"), stdOpts);
        AssertDeferredRead(new KeyValuePair<string, int>("k", 42), stdOpts);
        AssertDeferredRead((1, 2, 3, 4, 5, 6, 7, 8, "nine"), stdOpts);
        AssertDeferredRead(Tuple.Create(1, 2, 3, 4, 5, 6, 7, 8), stdOpts);
        AssertDeferredRead<List<FpMutablePoint?>>([null, new FpMutablePoint { X = 2, Y = 3, Active = false }], stdOpts);
        AssertDeferredRead(new Dictionary<string, FpMutablePoint?>(StringComparer.Ordinal)
        {
            ["a"] = null,
            ["b"] = new FpMutablePoint { X = 4, Y = 5, Active = true }
        }, stdOpts);
    }

    [Test]
    public async Task FastPath_ReviewRegressions_DataContractCtor_OutOnlyCtor_StreamingDefaults_And_QNameScope()
    {
        // 1. DataContract C# 10+ struct with field initializer + explicit .ctor() must use uninitialized default (X == 0)
        //    on both cold interpreted and warmed compiled JIT calls, matching DataContractXmlTypeInfoResolver semantics.
        XmlSerializerOptions dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        dcOpts.MakeReadOnly();
        byte[] dcXml = "<FpDataContractExplicitDefaultStruct xmlns=\"urn:fp-dc\"><Label>ok</Label></FpDataContractExplicitDefaultStruct>"u8.ToArray();

        // Compare against general engine (CoreXmlReader without fast path via explicit option or Verify parity)
        for (int i = 0; i < 5; i++)
        {
            ReflectionFastRead.TryDeserializeSpan<FpDataContractExplicitDefaultStruct>(dcXml, dcOpts, rootInfo: null, out FpDataContractExplicitDefaultStruct dcParsed).ShouldBeTrue();
            dcParsed.X.ShouldBe(0);
            dcParsed.Label.ShouldBe("ok");
        }
        if (RuntimeFeature.IsDynamicCodeSupported)
        {
            XmlTypeInfo dcInfo = dcOpts.GetTypeInfoCore(typeof(FpDataContractExplicitDefaultStruct));
            var dcReadPlan = Volatile.Read(ref dcInfo.FastReadPlan).ShouldBeOfType<ReflectionFastRead.FastReadPlan>();
            dcReadPlan.CompiledTypedStructReader.ShouldNotBeNull();
        }
        // Also verify when DataContract XmlTypeInfo is passed as explicit rootInfo on default XmlSerializerOptions
        var plainOpts = new XmlSerializerOptions();
        plainOpts.MakeReadOnly();
        XmlTypeInfo explicitDcInfo = new DataContractXmlTypeInfoResolver().GetTypeInfo(typeof(FpDataContractExplicitDefaultStruct))!;
        for (int i = 0; i < 4; i++)
        {
            ReflectionFastRead.TryDeserializeSpan<FpDataContractExplicitDefaultStruct>(dcXml, plainOpts, explicitDcInfo, out FpDataContractExplicitDefaultStruct dcExplicit).ShouldBeTrue();
            dcExplicit.X.ShouldBe(0);
            dcExplicit.Label.ShouldBe("ok");
        }

        // 2. Single public `out`-only struct constructor must NOT be bypassed with initobj, and must stay deferred (0 side effects on malformed XML)
        FpOutOnlyCtorStruct.CtorCount = 0;
        ReflectionFastRead.TryDeserializeSpan<FpOutOnlyCtorStruct>(
            "<FpOutOnlyCtorStruct><Value>7</Value></FpOutOnlyCtorStruct><trailing/>"u8, plainOpts, rootInfo: null, out _).ShouldBeFalse();
        FpOutOnlyCtorStruct.CtorCount.ShouldBe(0);

        byte[] outOnlyXml = "<FpOutOnlyCtorStruct><Value>7</Value></FpOutOnlyCtorStruct>"u8.ToArray();
        for (int i = 1; i <= 5; i++)
        {
            ReflectionFastRead.TryDeserializeSpan<FpOutOnlyCtorStruct>(outOnlyXml, plainOpts, rootInfo: null, out FpOutOnlyCtorStruct outParsed).ShouldBeTrue();
            outParsed.Seed.ShouldBe(42);
            outParsed.Value.ShouldBe(7);
            FpOutOnlyCtorStruct.CtorCount.ShouldBe(i);
        }

        // 3a. Streaming WhenWritingDefault on root Dictionary<string, FpNonNullableStructIgnoreHost> must throw NotSupportedException (not bypass via streaming fast path)
        var defaultIgnoreOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        defaultIgnoreOpts.MakeReadOnly();
        var badDict = new Dictionary<string, FpNonNullableStructIgnoreHost>(StringComparer.Ordinal)
        {
            ["k"] = new FpNonNullableStructIgnoreHost { Required = new FpMutablePoint { X = 1, Y = 2, Active = true } }
        };
        var errPipe = new Pipe();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => S.SerializeAsync(errPipe.Writer, badDict, defaultIgnoreOpts));
        await errPipe.Writer.CompleteAsync();
        await errPipe.Reader.CompleteAsync();
        using (var errMs = new MemoryStream())
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => S.SerializeAsync(errMs, badDict, defaultIgnoreOpts));

        // 3b. Streaming WhenWritingDefault with explicit XmlPropertyInfo.Create<FpMutablePoint> DefaultValueTest omits default struct on PipeWriter & Stream
        var customCtx = new FpCustomDefaultContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        var defaultHost = new FpCustomDefaultHost { Point = default, Name = "ok" };
        ReflectionFastWrite.TryGetStreamingPlan(defaultHost, typeof(FpCustomDefaultHost), customCtx.Options, rootInfo: null, out _).ShouldBeTrue();

        var defPipe = new Pipe();
        await S.SerializeAsync(defPipe.Writer, defaultHost, customCtx.Options);
        await defPipe.Writer.CompleteAsync();
        string pipeXml = Encoding.UTF8.GetString(await ReadAllPipeBytesAsync(defPipe.Reader));
        pipeXml.ShouldBe("<FpCustomDefaultHost><Name>ok</Name></FpCustomDefaultHost>");

        using (var defMs = new MemoryStream())
        {
            await S.SerializeAsync(defMs, defaultHost, customCtx.Options);
            Encoding.UTF8.GetString(defMs.ToArray()).ShouldBe("<FpCustomDefaultHost><Name>ok</Name></FpCustomDefaultHost>");
        }

        // 4. Compiled struct root writer with synthetic QNameWriteScope prefix from [XmlAttribute] QName reused by child [XmlElement] QName
        var qnameVal = new FpQNameAttrAndElemStruct
        {
            AttrQ = new XmlQualifiedName("a", "urn:shared"),
            ElemQ = new XmlQualifiedName("b", "urn:shared")
        };
        // IgnoreReferenceCycles declines fast path without changing XML output, giving exact general-engine ground truth
        var generalOpts = new XmlSerializerOptions { IgnoreReferenceCycles = true };
        generalOpts.MakeReadOnly();
        string generalQNameXml = S.Serialize(qnameVal, generalOpts);

        // Warm >= 5 iterations through compiled struct root writer and verify exact prefix reuse & parity
        for (int i = 0; i < 5; i++)
        {
            ReflectionFastWrite.TrySerializeToBytes(in qnameVal, plainOpts, rootInfo: null, out byte[]? fastQBytes).ShouldBeTrue();
            string fastQXml = Encoding.UTF8.GetString(fastQBytes!);
            fastQXml.ShouldBe(generalQNameXml);
            S.Deserialize<FpQNameAttrAndElemStruct>(fastQBytes!.AsSpan(), plainOpts).ShouldBe(qnameVal);
        }
        // Verify synthetic prefix was bound on root and reused by ElemQ (only ONE xmlns:q1 declaration!)
        generalQNameXml.ShouldContain("xmlns:q1=\"urn:shared\"",Shouldly.Case.Sensitive);
        (generalQNameXml.Split("xmlns:q1=").Length - 1).ShouldBe(1);
        generalQNameXml.ShouldContain("<ElemQ>q1:b</ElemQ>",Shouldly.Case.Sensitive);
    }

    private static void AssertDeferredRead<T>(T value, XmlSerializerOptions opts)
    {
        byte[] utf8 = S.SerializeToUtf8Bytes(value, opts);
        ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(utf8, typeof(T), opts, rootInfo: null, out object? parsed).ShouldBeTrue(            $"Deferred read declined for {typeof(T)}");
        S.Serialize((T?)parsed, opts).ShouldBe(Encoding.UTF8.GetString(utf8));
    }

    private static async Task<byte[]> ReadAllPipeBytesAsync(PipeReader reader)
    {
        var ms = new MemoryStream();
        while (true)
        {
            ReadResult result = await reader.ReadAsync();
            foreach (ReadOnlyMemory<byte> seg in result.Buffer)
                ms.Write(seg.Span);
            reader.AdvanceTo(result.Buffer.End);
            if (result.IsCompleted) break;
        }
        await reader.CompleteAsync();
        return ms.ToArray();
    }

    private static Type DefineMarkedPrivateParameterlessStruct()
    {
        var asm = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("FpDynamicMarkedStruct_" + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.Run);
        ModuleBuilder mod = asm.DefineDynamicModule("Main");
        TypeBuilder tb = mod.DefineType("FpMarkedPrivateStruct", TypeAttributes.Public | TypeAttributes.SequentialLayout | TypeAttributes.Sealed, typeof(ValueType));

        FieldBuilder valField = tb.DefineField("_value", typeof(int), FieldAttributes.Private);
        FieldBuilder initField = tb.DefineField("_initialized", typeof(bool), FieldAttributes.Private);

        ConstructorBuilder ctor = tb.DefineConstructor(MethodAttributes.Private, CallingConventions.Standard, Type.EmptyTypes);
        ctor.SetCustomAttribute(new CustomAttributeBuilder(typeof(XmlConstructorAttribute).GetConstructor(Type.EmptyTypes)!, []));
        ILGenerator ctorIl = ctor.GetILGenerator();
        ctorIl.Emit(OpCodes.Ldarg_0);
        ctorIl.Emit(OpCodes.Ldc_I4_1);
        ctorIl.Emit(OpCodes.Stfld, initField);
        ctorIl.Emit(OpCodes.Ret);

        DefineAutoProp(tb, "Value", typeof(int), valField, writable: true, xmlIgnore: false);
        DefineAutoProp(tb, "Initialized", typeof(bool), initField, writable: false, xmlIgnore: true);
        return tb.CreateType()!;

        static void DefineAutoProp(TypeBuilder tb, string name, Type propType, FieldBuilder field, bool writable, bool xmlIgnore)
        {
            PropertyBuilder pb = tb.DefineProperty(name, PropertyAttributes.None, propType, null);
            if (xmlIgnore)
                pb.SetCustomAttribute(new CustomAttributeBuilder(typeof(XmlIgnoreAttribute).GetConstructor(Type.EmptyTypes)!, []));
            MethodBuilder getter = tb.DefineMethod("get_" + name, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig, propType, Type.EmptyTypes);
            ILGenerator gil = getter.GetILGenerator();
            gil.Emit(OpCodes.Ldarg_0);
            gil.Emit(OpCodes.Ldfld, field);
            gil.Emit(OpCodes.Ret);
            pb.SetGetMethod(getter);

            if (writable)
            {
                MethodBuilder setter = tb.DefineMethod("set_" + name, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig, null, [propType]);
                ILGenerator sil = setter.GetILGenerator();
                sil.Emit(OpCodes.Ldarg_0);
                sil.Emit(OpCodes.Ldarg_1);
                sil.Emit(OpCodes.Stfld, field);
                sil.Emit(OpCodes.Ret);
                pb.SetSetMethod(setter);
            }
        }
    }

    #endregion
}
