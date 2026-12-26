using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Text;
using System.Xml.Linq;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;

namespace CoreXml.Tests;

// -----------------------------------------------------------------------------
// Test Models for #1352 Runtime Fast-Path Polymorphism
// -----------------------------------------------------------------------------

[XmlPolymorphic]
[XmlDerivedType(typeof(FpCircle), "circle")]
[XmlDerivedType(typeof(FpRect), "rect")]
public abstract class FpShape
{
    [XmlAttribute("label")]
    public string? Label { get; set; }
}

public sealed class FpCircle : FpShape
{
    public double Radius { get; set; }
    public string? Note { get; set; }
}

public sealed class FpRect : FpShape
{
    public int Width { get; set; }
    public int Height { get; set; }
}

public sealed class FpUnregisteredTriangle : FpShape
{
    public int Side { get; set; }
}

public sealed class FpUnregisteredThrowingGetter : FpShape
{
    public static int GetterHits;
    public int Boom
    {
        get
        {
            GetterHits++;
            throw new InvalidOperationException("Getter must never run on unregistered subtype.");
        }
        set { }
    }
}

[XmlPolymorphic]
[XmlDerivedType(typeof(FpConcreteDerivedA), "a")]
[XmlDerivedType(typeof(FpConcreteDerivedB), "b")]
public class FpConcreteBase
{
    public string Name { get; set; } = string.Empty;
}

public sealed class FpConcreteDerivedA : FpConcreteBase
{
    public int Rank { get; set; }
}

public sealed class FpConcreteDerivedB : FpConcreteBase
{
    public bool Flag { get; set; }
}

[XmlPolymorphic]
[XmlDerivedType(typeof(FpIfaceImpl1), "impl1")]
[XmlDerivedType(typeof(FpIfaceImpl2), "impl2")]
public interface IFpWidget
{
    string Title { get; set; }
}

public sealed class FpIfaceImpl1 : IFpWidget
{
    public string Title { get; set; } = string.Empty;
    public int Weight { get; set; }
}

public sealed class FpIfaceImpl2 : IFpWidget
{
    public string Title { get; set; } = string.Empty;
    public string Tag { get; set; } = string.Empty;
}

[XmlInclude(typeof(FpIncludeDog))]
[XmlInclude(typeof(FpIncludeCat))]
public abstract class FpIncludePet
{
    public string Name { get; set; } = string.Empty;
}

public sealed class FpIncludeDog : FpIncludePet
{
    public bool GoodBoy { get; set; }
}

public sealed class FpIncludeCat : FpIncludePet
{
    public int Lives { get; set; }
}

// Multi-level hierarchy (Animal -> Mammal -> Dog / Whale)
[XmlPolymorphic]
[XmlDerivedType(typeof(FpMammal), "mammal")]
[XmlDerivedType(typeof(FpDog), "dog")]
[XmlDerivedType(typeof(FpBird), "bird")]
public abstract class FpAnimal
{
    public string Species { get; set; } = string.Empty;
}

public class FpMammal : FpAnimal
{
    public bool WarmBlooded { get; set; } = true;
}

public sealed class FpDog : FpMammal
{
    public string Breed { get; set; } = string.Empty;
}

public sealed class FpBird : FpAnimal
{
    public double Wingspan { get; set; }
}

// Cross-namespace derived hierarchy (triggers d2p1 prefixing and child element prefix inheritance)
[XmlRoot("Vehicle", Namespace = "urn:fp:base")]
[XmlPolymorphic]
[XmlDerivedType(typeof(FpCrossNsCar), "car")]
[XmlDerivedType(typeof(FpCrossNsBoat), "boat")]
public abstract class FpCrossNsVehicle
{
    [XmlElement(Namespace = "urn:fp:base")]
    public string Vin { get; set; } = string.Empty;
}

[XmlRoot("Car", Namespace = "urn:fp:derived")]
public sealed class FpCrossNsCar : FpCrossNsVehicle
{
    [XmlElement(Namespace = "urn:fp:derived")]
    public int Doors { get; set; }

    [XmlElement(Namespace = "urn:fp:derived")]
    public string? Model { get; set; }

    [XmlElement(Namespace = "urn:fp:derived")]
    public FpCrossNsEngine? Engine { get; set; }
}

public sealed class FpCrossNsEngine
{
    [XmlElement(Namespace = "urn:fp:derived")]
    public int Horsepower { get; set; }
}

[XmlRoot("Boat", Namespace = "urn:fp:other")]
public sealed class FpCrossNsBoat : FpCrossNsVehicle
{
    [XmlElement(Namespace = "urn:fp:other")]
    public int LengthFeet { get; set; }

    [XmlElement(Namespace = "urn:fp:base")]
    public FpCrossNsVehicle? Tender { get; set; }
}

// Self-referential polymorphic AST
[XmlPolymorphic]
[XmlDerivedType(typeof(FpLitExpr), "lit")]
[XmlDerivedType(typeof(FpAddExpr), "add")]
public abstract class FpExpr
{
}

public sealed class FpLitExpr : FpExpr
{
    public int Value { get; set; }
}

public sealed class FpAddExpr : FpExpr
{
    public FpExpr? Left { get; set; }
    public FpExpr? Right { get; set; }
}

// Container exercising nested property, collections, unwrapped collection, dictionaries
public sealed class FpDrawing
{
    public FpShape? Primary { get; set; }
    public FpConcreteBase? Concrete { get; set; }
    public IFpWidget? Widget { get; set; }
    public List<FpShape?>? ShapesList { get; set; }
    public FpShape?[]? ShapesArray { get; set; }
    public IReadOnlyList<FpShape?>? ReadOnlyShapes { get; set; }
    public ReadOnlyCollection<FpShape?>? RocShapes { get; set; }
    public ImmutableArray<FpShape?> ImmShapes { get; set; }
    [XmlElement("UnwrappedShape", IsUnwrapped = true)]
    public List<FpShape?>? UnwrappedShapes { get; set; }
    public Dictionary<string, FpShape?>? ShapeMap { get; set; }
    public FrozenDictionary<string, FpShape?>? FrozenMap { get; set; }
    public ImmutableDictionary<string, FpShape?>? ImmMap { get; set; }
}

// Positional record containing polymorphic members, and derived type containing positional record
public sealed record FpPointRecord(int X, int Y);

[XmlPolymorphic]
[XmlDerivedType(typeof(FpLocatedMarker), "marker")]
public abstract class FpMarkerBase
{
    public string Name { get; set; } = string.Empty;
}

public sealed class FpLocatedMarker : FpMarkerBase
{
    public FpPointRecord? Location { get; set; }
}

public sealed record FpPolyCanvasRecord(
    string Title,
    FpShape? Primary,
    List<FpShape?> Shapes,
    Dictionary<string, FpShape?> ByName);

// DataContract [KnownType] hierarchy
[DataContract(Namespace = "urn:fp:dc")]
[KnownType(typeof(FpDcDerivedA))]
[KnownType(typeof(FpDcDerivedB))]
public class FpDcBase
{
    [DataMember(Order = 1)]
    public int Id { get; set; }
}

[DataContract(Namespace = "urn:fp:dc")]
public sealed class FpDcDerivedA : FpDcBase
{
    [DataMember(Order = 2)]
    public string? Tag { get; set; }
}

[DataContract(Namespace = "urn:fp:dc-sub")]
public sealed class FpDcDerivedB : FpDcBase
{
    [DataMember(Order = 2)]
    public int Score { get; set; }
}

[DataContract(Namespace = "urn:fp:dc")]
public sealed class FpDcEnvelope
{
    [DataMember(Order = 1)]
    public FpDcBase? Main { get; set; }

    [DataMember(Order = 2)]
    public List<FpDcBase?>? Items { get; set; }
}

// Impure constructors for single-execution purity tests
[XmlPolymorphic]
[XmlDerivedType(typeof(FpImpureDerivedCtor), "impure")]
public abstract class FpImpurePolyBase
{
    public string Label { get; set; } = string.Empty;
}

public sealed class FpImpureDerivedCtor : FpImpurePolyBase
{
    public static int CtorCount;
    public FpImpureDerivedCtor() { CtorCount++; }
    public int Code { get; set; }
}

public sealed class FpImpureParamChild
{
    public static int CtorCount;
    public FpImpureParamChild(string name)
    {
        CtorCount++;
        Name = name;
    }
    public string Name { get; }
}

[XmlPolymorphic]
[XmlDerivedType(typeof(FpDerivedWithImpureParam), "withParam")]
public abstract class FpImpureNestedPolyBase
{
    public int Id { get; set; }
}

public sealed class FpDerivedWithImpureParam : FpImpureNestedPolyBase
{
    public FpImpureParamChild? Child { get; set; }
}

public sealed class FpAttrDupBox
{
    public int Value { get; set; }
}

public sealed class FpConcreteHolder
{
    public FpConcreteBase? Concrete { get; set; }
}

#if NET11_0_OR_GREATER
[XmlPolymorphic(InferClosedTypePolymorphism = true)]
public closed class FpClosedEvent
{
    public string Source { get; set; } = string.Empty;
}

public sealed class FpClosedClick : FpClosedEvent
{
    public int X { get; set; }
    public int Y { get; set; }
}

public closed class FpClosedKeyBase : FpClosedEvent
{
    public bool Shift { get; set; }
}

public sealed class FpClosedKeyDown : FpClosedKeyBase
{
    public string Key { get; set; } = string.Empty;
}

public class FpClosedOpenDescendant : FpClosedEvent
{
    public string Tag { get; set; } = string.Empty;
}

public sealed class FpClosedUnregisteredGrandchild : FpClosedOpenDescendant
{
    public int Extra { get; set; }
}

public closed class FpGlobalClosedNode
{
    public string Id { get; set; } = string.Empty;
}

public sealed class FpGlobalClosedLeaf : FpGlobalClosedNode
{
    public int Weight { get; set; }
}

public sealed class FpClosedContainer
{
    public FpClosedEvent? Primary { get; set; }
    public List<FpClosedEvent?>? Events { get; set; }
    public Dictionary<string, FpClosedEvent?>? ByKey { get; set; }
}
#endif

// --- Regression models for #1352 adversarial review items 1-7 ---

public sealed class FpReg1Leaf
{
    public string Text { get; set; } = string.Empty;
}

public sealed class FpReg1LeafConverter : XmlConverter<FpReg1Leaf>
{
    public override FpReg1Leaf Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string text = reader.ReadElementContentAsString();
        return new FpReg1Leaf { Text = text };
    }

    public override void Write(CoreXmlWriter writer, FpReg1Leaf value, XmlSerializerOptions options) =>
        writer.WriteString(value.Text);
}

[XmlPolymorphic]
[XmlDerivedType(typeof(FpReg1PolyWithList), "WithList")]
[XmlDerivedType(typeof(FpReg1PolyWithDict), "WithDict")]
[XmlDerivedType(typeof(FpReg1PolyWithLeaf), "WithLeaf")]
[XmlDerivedType(typeof(FpReg1PolyWithGrandchild), "WithGrandchild")]
public abstract class FpReg1Base
{
    public string Title { get; set; } = string.Empty;
}

[XmlRoot("WithList", Namespace = "urn:reg1")]
public sealed class FpReg1PolyWithList : FpReg1Base
{
    [XmlElement(Namespace = "urn:reg1")]
    public List<string>? Tags { get; set; }
}

[XmlRoot("WithDict", Namespace = "urn:reg1")]
public sealed class FpReg1PolyWithDict : FpReg1Base
{
    [XmlElement(Namespace = "urn:reg1")]
    public Dictionary<string, string>? Meta { get; set; }
}

[XmlRoot("WithLeaf", Namespace = "urn:reg1")]
public sealed class FpReg1PolyWithLeaf : FpReg1Base
{
    [XmlElement(Namespace = "urn:reg1")]
    [XmlConverter(typeof(FpReg1LeafConverter))]
    public FpReg1Leaf? Leaf { get; set; }
}

public sealed class FpReg1Mid
{
    [XmlElement(Namespace = "urn:reg1")]
    public List<int>? Nums { get; set; }
}

[XmlRoot("WithGrandchild", Namespace = "urn:reg1")]
public sealed class FpReg1PolyWithGrandchild : FpReg1Base
{
    public FpReg1Mid? Mid { get; set; }
}

public sealed class FpReg1Host
{
    public FpReg1Base? Item { get; set; }
    public List<FpReg1Base?>? Items { get; set; }
    public Dictionary<string, FpReg1Base?>? Map { get; set; }
}

[XmlPolymorphic]
[XmlDerivedType(typeof(FpReg2ShapeSub), "Sub")]
public class FpReg2Shape
{
    public string? Label { get; set; }
}

public sealed class FpReg2ShapeSub : FpReg2Shape
{
    public int Code { get; set; }
}

[XmlPolymorphic]
[XmlDerivedType(typeof(FpReg2WrapperDerived), "WrapSub")]
public abstract class FpReg2WrapperBase
{
}

public sealed class FpReg2WrapperDerived : FpReg2WrapperBase
{
    public FpReg2Shape? Inner { get; set; }
}

public sealed class FpReg2Root
{
    public FpReg2WrapperBase? First { get; set; }
    public FpReg2Shape? Second { get; set; }
}

[XmlPolymorphic]
[XmlDerivedType(typeof(FpReg3ConcreteSub), "sub")]
public class FpReg3ConcreteNode
{
    public string? Name { get; set; }
    public FpReg3ConcreteNode? Child { get; set; }
}

public sealed class FpReg3ConcreteSub : FpReg3ConcreteNode
{
    public int Extra { get; set; }
}

[XmlPolymorphic]
[XmlDerivedType(typeof(FpReg3AbsSub), "sub")]
public abstract class FpReg3AbsNode
{
    public FpReg3AbsNode? Child { get; set; }
}

public sealed class FpReg3AbsSub : FpReg3AbsNode
{
    public int Val { get; set; }
}

[XmlPolymorphic]
[XmlDerivedType(typeof(FpReg3Circle), "Circle")]
[XmlDerivedType(typeof(FpReg3Holder), "Holder")]
public abstract class FpReg3Shape
{
}

[XmlPolymorphic]
[XmlDerivedType(typeof(FpReg3FilledCircle), "FilledCircle")]
public class FpReg3Circle : FpReg3Shape
{
    public int Radius { get; set; }
}

public sealed class FpReg3FilledCircle : FpReg3Circle
{
    public string Fill { get; set; } = string.Empty;
}

public sealed class FpReg3Holder : FpReg3Shape
{
    public FpReg3Circle? Inner { get; set; }
}

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
public struct FpReg4Point
{
    public int X { get; set; }
    public int Y { get; set; }
}

public sealed class FpReg4Host
{
    public FpShape? Shape { get; set; }
    public FpReg4Point Origin { get; set; }
    public FpReg4Point? OptOrigin { get; set; }
    public List<FpReg4Point>? Points { get; set; }
    public List<FpReg4Point?>? OptPoints { get; set; }
    [XmlElement("U", IsUnwrapped = true)]
    public List<FpReg4Point>? Unwrapped { get; set; }
    [XmlElement("NU", IsUnwrapped = true)]
    public List<FpReg4Point?>? NullableUnwrapped { get; set; }
    public Dictionary<string, FpReg4Point>? PointMap { get; set; }
    public Dictionary<string, FpReg4Point?>? OptPointMap { get; set; }
}

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
public struct FpReg4StructRoot
{
    public FpShape? Shape { get; set; }
    public int Id { get; set; }
}

[XmlPolymorphic]
[XmlDerivedType(typeof(FpReg5Derived), "Sub")]
public abstract class FpReg5Base
{
}

[XmlRoot("Sub", Namespace = "urn:reg5-derived")]
public sealed class FpReg5Derived : FpReg5Base
{
    [XmlElement(Namespace = "urn:reg5-other")]
    public string? Val { get; set; }

    [XmlElement(Namespace = "urn:reg5-other")]
    public string? NilVal { get; set; }
}

public sealed class FpReg5Root
{
    public FpReg5Base? Item { get; set; }
}

[XmlPolymorphic]
[XmlDerivedType(typeof(FpReg6ItemSameNs), "SameNs")]
[XmlDerivedType(typeof(FpReg6ItemOtherNs), "OtherNs")]
public abstract class FpReg6ItemBase
{
    public string Name { get; set; } = string.Empty;
}

[XmlRoot("SameNs", Namespace = "urn:reg6-item")]
public sealed class FpReg6ItemSameNs : FpReg6ItemBase
{
    public int Depth { get; set; }
}

[XmlRoot("OtherNs", Namespace = "urn:reg6-other")]
public sealed class FpReg6ItemOtherNs : FpReg6ItemBase
{
    public int Alt { get; set; }
}

[XmlPolymorphic]
[XmlDerivedType(typeof(FpReg6OuterDerived), "OuterSub")]
public abstract class FpReg6OuterBase
{
}

public sealed class FpReg6OuterDerived : FpReg6OuterBase
{
    [XmlArray("Items", Namespace = "urn:reg6-root")]
    [XmlArrayItem("Entry", Namespace = "urn:reg6-item")]
    public List<FpReg6ItemBase?>? Items { get; set; }
}

[XmlRoot("FpReg6Root", Namespace = "urn:reg6-root")]
public sealed class FpReg6Root
{
    public FpReg6OuterBase? Outer { get; set; }
    [XmlArray("Direct", Namespace = "urn:reg6-root")]
    [XmlArrayItem("Entry", Namespace = "urn:reg6-item")]
    public List<FpReg6ItemBase?>? Direct { get; set; }
}

public sealed class FpReg7Root
{
    [XmlAttribute("q")]
    public System.Xml.XmlQualifiedName? Q { get; set; }
    public FpShape? Child { get; set; }
}

public sealed class FastPathPolymorphicTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Stx = "urn:system-text-xml:polymorphism:v1";

    private sealed class OracleWriteStream : MemoryStream
    {
    }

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

    private static async Task<byte[]> SerializeWithStreamingFastPathAsync<T>(T value, XmlSerializerOptions options, string? expectedRootName = null)
    {
        if (value is not null)
        {
            bool hasPlan = ReflectionFastWrite.TryGetStreamingPlan(value, typeof(T), options, rootInfo: null, out _);
            if (!hasPlan)
            {
                string rootName = expectedRootName ?? (typeof(T).IsSZArray
                    ? "ArrayOf" + (typeof(T).GetElementType()!.Name)
                    : "ArrayOf" + typeof(T).GetGenericArguments()[0].Name);
                Assert.True(
                    ReflectionFastWrite.TryGetStreamingCollectionPlan(value, typeof(T), rootName, string.Empty, options, rootInfo: null, out _),
                    $"Expected streaming fast plan for {typeof(T).Name} (root '{rootName}').");
            }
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

    private static T AssertFullFastPathRoundtrip<T>(
        T value,
        XmlSerializerOptions options,
        Action<T> assertModel,
        bool checkCoreWriter = true,
        bool checkCoreReader = true,
        bool checkStreaming = true,
        bool checkDeferredRead = true)
    {
        if (!options.IsReadOnly) options.MakeReadOnly();
        byte[] oracleBytes = SerializeWithGeneralOracle(value, options);
        string oracleXml = Encoding.UTF8.GetString(oracleBytes);

        // Cold (iter 0) + warmed JIT compiled (iter 1..3)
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

            Assert.True(
                ReflectionFastRead.TryDeserializeSpan(oracleBytes.AsSpan(), typeof(T), options, rootInfo: null, out object? fastObj),
                $"Expected ReflectionFastRead.TryDeserializeSpan to engage for {typeof(T).Name} on iter {iter}.");
            lastRead = (T)fastObj!;
            assertModel(lastRead);
        }

        if (checkDeferredRead)
        {
            Assert.True(
                ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(oracleBytes.AsSpan(), typeof(T), options, rootInfo: null, out object? defObj),
                $"Expected ReflectionFastRead.TryDeserializeSpanInterpretedDeferred to engage for {typeof(T).Name}.");
            assertModel((T)defObj!);
        }

        if (checkCoreWriter && value is not null && !options.WriteIndented && !options.HasNamespacePrefixes &&
            !typeof(T).IsSZArray && !(typeof(T).IsGenericType && (typeof(T).GetGenericTypeDefinition() == typeof(List<>) || typeof(T).GetGenericTypeDefinition() == typeof(Dictionary<,>) || typeof(T).GetGenericTypeDefinition() == typeof(FrozenDictionary<,>) || typeof(T).GetGenericTypeDefinition() == typeof(ReadOnlyCollection<>) || typeof(T).GetGenericTypeDefinition() == typeof(ImmutableArray<>))))
        {
            byte[] cwBytes = SerializeWithCoreWriterFastPath(value, typeof(T), options);
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(cwBytes));
        }

        if (checkCoreReader && options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Skip &&
            !typeof(T).IsSZArray && !(typeof(T).IsGenericType && (typeof(T).GetGenericTypeDefinition() == typeof(List<>) || typeof(T).GetGenericTypeDefinition() == typeof(Dictionary<,>) || typeof(T).GetGenericTypeDefinition() == typeof(FrozenDictionary<,>) || typeof(T).GetGenericTypeDefinition() == typeof(ReadOnlyCollection<>) || typeof(T).GetGenericTypeDefinition() == typeof(ImmutableArray<>))))
        {
            using var ms = new MemoryStream(oracleBytes);
            using CoreXmlReader reader = options.CreateReader(ms);
            Assert.True(
                ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(T), options, rootInfo: null, out object? crObj),
                $"Expected ReflectionFastRead.TryDeserializeFromCoreReader to engage for {typeof(T).Name}.");
            assertModel((T)crObj!);
        }

        if (checkStreaming && value is not null && !options.HasNamespacePrefixes)
        {
            string rootLocalName = XElement.Parse(oracleXml).Name.LocalName;
            byte[] streamBytes = SerializeWithStreamingFastPathAsync(value, options, rootLocalName).GetAwaiter().GetResult();
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(streamBytes));
        }

        return lastRead!;
    }

    // -------------------------------------------------------------------------
    // 1. Root & Nested Polymorphism: xsi:type, Custom Discriminator, Default {stx}type
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RootPolymorphic_DefaultStx_XsiType_AndCustomDiscriminators_FastPathParity(bool indented)
    {
        var modes = new XmlSerializerOptions[]
        {
            new() { WriteIndented = indented }, // Default root-only {stx}type
            new() { UseXsiTypeDiscriminator = true, WriteIndented = indented },
            new() { TypeDiscriminatorAttribute = new("kind", "urn:fp:disc"), WriteIndented = indented },
            new() { TypeDiscriminatorAttribute = new("kind", ""), WriteIndented = indented },
        };

        foreach (XmlSerializerOptions opts in modes)
        {
            FpShape circle = new FpCircle { Label = "c1", Radius = 4.5, Note = null };
            AssertFullFastPathRoundtrip(circle, opts, r =>
            {
                var c = Assert.IsType<FpCircle>(r);
                Assert.Equal("c1", c.Label);
                Assert.Equal(4.5, c.Radius);
                Assert.Null(c.Note);
            });

            FpConcreteBase baseOnly = new FpConcreteBase { Name = "plain" };
            AssertFullFastPathRoundtrip(baseOnly, opts, r =>
            {
                Assert.Equal(typeof(FpConcreteBase), r.GetType());
                Assert.Equal("plain", r.Name);
            });

            FpConcreteBase derived = new FpConcreteDerivedA { Name = "sub", Rank = 9 };
            AssertFullFastPathRoundtrip(derived, opts, r =>
            {
                var d = Assert.IsType<FpConcreteDerivedA>(r);
                Assert.Equal("sub", d.Name);
                Assert.Equal(9, d.Rank);
            });

            IFpWidget iface = new FpIfaceImpl1 { Title = "w1", Weight = 12 };
            AssertFullFastPathRoundtrip(iface, opts, r =>
            {
                var w = Assert.IsType<FpIfaceImpl1>(r);
                Assert.Equal("w1", w.Title);
                Assert.Equal(12, w.Weight);
            });

            FpIncludePet pet = new FpIncludeDog { Name = "Rex", GoodBoy = true };
            AssertFullFastPathRoundtrip(pet, opts, r =>
            {
                var dog = Assert.IsType<FpIncludeDog>(r);
                Assert.Equal("Rex", dog.Name);
                Assert.True(dog.GoodBoy);
            });
        }
    }

    [Fact]
    public void ConcreteBase_ExplicitXsiType_SelfToken_FastPathRead()
    {
        var opts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        byte[] xml = Encoding.UTF8.GetBytes($"<FpConcreteBase xsi:type=\"FpConcreteBase\" xmlns:xsi=\"{Xsi}\"><Name>explicit-base</Name></FpConcreteBase>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(xml, typeof(FpConcreteBase), opts, null, out object? obj));
        Assert.Equal(typeof(FpConcreteBase), obj!.GetType());
        Assert.Equal("explicit-base", ((FpConcreteBase)obj).Name);

        using var ms = new MemoryStream(xml);
        using CoreXmlReader reader = opts.CreateReader(ms);
        Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(FpConcreteBase), opts, null, out object? crObj));
        Assert.Equal(typeof(FpConcreteBase), crObj!.GetType());
        Assert.Equal("explicit-base", ((FpConcreteBase)crObj).Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NestedContainer_AllPositions_XsiType_AndCustomDiscriminators_FastPathParity(bool indented)
    {
        var drawing = new FpDrawing
        {
            Primary = new FpCircle { Label = "main", Radius = 2.5, Note = null },
            Concrete = new FpConcreteBase { Name = "base-inst" },
            Widget = new FpIfaceImpl2 { Title = "w2", Tag = "blue" },
            ShapesList = [new FpCircle { Radius = 1 }, null, new FpRect { Width = 3, Height = 4 }],
            ShapesArray = [new FpRect { Width = 5, Height = 6 }, null],
            ReadOnlyShapes = [new FpCircle { Radius = 7 }],
            RocShapes = new ReadOnlyCollection<FpShape?>([new FpRect { Width = 8, Height = 9 }]),
            ImmShapes = [new FpCircle { Radius = 10 }, null],
            UnwrappedShapes = [new FpCircle { Radius = 11 }, new FpRect { Width = 12, Height = 13 }],
            ShapeMap = new Dictionary<string, FpShape?>(StringComparer.Ordinal)
            {
                ["c"] = new FpCircle { Radius = 14, Note = null },
                ["n"] = null,
                ["r"] = new FpRect { Width = 15, Height = 16 },
            },
            FrozenMap = new Dictionary<string, FpShape?>(StringComparer.Ordinal) { ["k"] = new FpCircle { Radius = 17 } }.ToFrozenDictionary(),
            ImmMap = ImmutableDictionary<string, FpShape?>.Empty.Add("im", new FpRect { Width = 18, Height = 19 }),
        };

        var modes = new XmlSerializerOptions[]
        {
            new() { UseXsiTypeDiscriminator = true, WriteIndented = indented },
            new() { TypeDiscriminatorAttribute = new("kind", "urn:fp:disc"), WriteIndented = indented },
            new() { TypeDiscriminatorAttribute = new("kind", ""), WriteIndented = indented },
        };

        foreach (XmlSerializerOptions opts in modes)
        {
            AssertFullFastPathRoundtrip(drawing, opts, r =>
            {
                Assert.Equal(2.5, Assert.IsType<FpCircle>(r.Primary).Radius);
                Assert.Null(Assert.IsType<FpCircle>(r.Primary).Note);
                Assert.Equal(typeof(FpConcreteBase), r.Concrete!.GetType());
                Assert.Equal("base-inst", r.Concrete.Name);
                Assert.Equal("blue", Assert.IsType<FpIfaceImpl2>(r.Widget).Tag);
                Assert.Equal(3, r.ShapesList!.Count);
                Assert.IsType<FpCircle>(r.ShapesList[0]);
                Assert.Null(r.ShapesList[1]);
                Assert.Equal(4, Assert.IsType<FpRect>(r.ShapesList[2]).Height);
                Assert.Equal(2, r.ShapesArray!.Length);
                Assert.Equal(5, Assert.IsType<FpRect>(r.ShapesArray[0]).Width);
                Assert.Null(r.ShapesArray[1]);
                Assert.Single(r.ReadOnlyShapes!);
                Assert.Single(r.RocShapes!);
                Assert.Equal(2, r.ImmShapes.Length);
                Assert.Null(r.ImmShapes[1]);
                Assert.Equal(2, r.UnwrappedShapes!.Count);
                Assert.Equal(11, Assert.IsType<FpCircle>(r.UnwrappedShapes[0]).Radius);
                Assert.Equal(3, r.ShapeMap!.Count);
                Assert.Null(r.ShapeMap["n"]);
                Assert.Equal(16, Assert.IsType<FpRect>(r.ShapeMap["r"]).Height);
                Assert.Equal(17, Assert.IsType<FpCircle>(r.FrozenMap!["k"]).Radius);
                Assert.Equal(19, Assert.IsType<FpRect>(r.ImmMap!["im"]).Height);
            });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RootCollectionsAndDictionaries_PolymorphicItems_FastPathParity(bool indented)
    {
        var modes = new XmlSerializerOptions[]
        {
            new() { UseXsiTypeDiscriminator = true, WriteIndented = indented },
            new() { TypeDiscriminatorAttribute = new("kind", "urn:fp:disc"), WriteIndented = indented },
            new() { TypeDiscriminatorAttribute = new("kind", ""), WriteIndented = indented },
        };

        var list = new List<FpShape?> { new FpCircle { Radius = 3 }, null, new FpRect { Width = 2, Height = 5 } };
        var arr = new FpShape?[] { new FpRect { Width = 4, Height = 7 }, new FpCircle { Radius = 1.5 } };
        var roc = new ReadOnlyCollection<FpShape?>([new FpCircle { Radius = 6 }]);
        var imm = ImmutableArray.Create<FpShape?>(new FpRect { Width = 9, Height = 10 });
        var dict = new Dictionary<string, FpShape?>(StringComparer.Ordinal)
        {
            ["a"] = new FpCircle { Radius = 2.25, Note = null },
            ["b"] = null,
            ["c"] = new FpRect { Width = 3, Height = 4 },
        };
        var frozen = dict.ToFrozenDictionary();

        foreach (XmlSerializerOptions opts in modes)
        {
            AssertFullFastPathRoundtrip(list, opts, r =>
            {
                Assert.Equal(3, r.Count);
                Assert.Equal(3, Assert.IsType<FpCircle>(r[0]).Radius);
                Assert.Null(r[1]);
                Assert.Equal(5, Assert.IsType<FpRect>(r[2]).Height);
            });
            AssertFullFastPathRoundtrip(arr, opts, r =>
            {
                Assert.Equal(2, r.Length);
                Assert.Equal(4, Assert.IsType<FpRect>(r[0]).Width);
                Assert.Equal(1.5, Assert.IsType<FpCircle>(r[1]).Radius);
            });
            AssertFullFastPathRoundtrip(roc, opts, r =>
            {
                Assert.Single(r);
                Assert.Equal(6, Assert.IsType<FpCircle>(r[0]).Radius);
            });
            AssertFullFastPathRoundtrip(imm, opts, r =>
            {
                Assert.Single(r);
                Assert.Equal(10, Assert.IsType<FpRect>(r[0]).Height);
            }, checkStreaming: false);
            AssertFullFastPathRoundtrip(dict, opts, r =>
            {
                Assert.Equal(3, r.Count);
                Assert.Equal(2.25, Assert.IsType<FpCircle>(r["a"]).Radius);
                Assert.Null(r["b"]);
                Assert.Equal(4, Assert.IsType<FpRect>(r["c"]).Height);
            });
            AssertFullFastPathRoundtrip(frozen, opts, r =>
            {
                Assert.Equal(3, r.Count);
                Assert.Equal(2.25, Assert.IsType<FpCircle>(r["a"]).Radius);
                Assert.Null(r["b"]);
            });
        }
    }

    // -------------------------------------------------------------------------
    // 2. Multi-Level Hierarchy, Cross-Namespace d2p1, Hoisted Namespaces, Positional Records
    // -------------------------------------------------------------------------

    [Fact]
    public void MultiLevelHierarchy_AndPositionalRecords_FastPathParity()
    {
        var opts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };

        FpAnimal dog = new FpDog { Species = "canis", WarmBlooded = true, Breed = "Collie" };
        AssertFullFastPathRoundtrip(dog, opts, r =>
        {
            var d = Assert.IsType<FpDog>(r);
            Assert.Equal("canis", d.Species);
            Assert.True(d.WarmBlooded);
            Assert.Equal("Collie", d.Breed);
        });

        FpAnimal mammal = new FpMammal { Species = "generic-mammal", WarmBlooded = true };
        AssertFullFastPathRoundtrip(mammal, opts, r =>
        {
            Assert.Equal(typeof(FpMammal), r.GetType());
            Assert.Equal("generic-mammal", r.Species);
        });

        FpMarkerBase marker = new FpLocatedMarker { Name = "pin", Location = new FpPointRecord(10, 20) };
        AssertFullFastPathRoundtrip(marker, opts, r =>
        {
            var m = Assert.IsType<FpLocatedMarker>(r);
            Assert.Equal("pin", m.Name);
            Assert.Equal(new FpPointRecord(10, 20), m.Location);
        });

        var canvas = new FpPolyCanvasRecord(
            "Board",
            new FpCircle { Radius = 5 },
            [new FpRect { Width = 2, Height = 3 }, null],
            new Dictionary<string, FpShape?>(StringComparer.Ordinal) { ["k"] = new FpCircle { Radius = 8 } });
        AssertFullFastPathRoundtrip(canvas, opts, r =>
        {
            Assert.Equal("Board", r.Title);
            Assert.Equal(5, Assert.IsType<FpCircle>(r.Primary).Radius);
            Assert.Equal(2, r.Shapes.Count);
            Assert.Null(r.Shapes[1]);
            Assert.Equal(8, Assert.IsType<FpCircle>(r.ByName["k"]).Radius);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CrossNamespaceDerived_D2P1_AndNestedShadowing_AndHoistedNamespaces_ExactWireParity(bool indented)
    {
        var opts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true, WriteIndented = indented };

        FpCrossNsVehicle car = new FpCrossNsCar
        {
            Vin = "V1",
            Doors = 4,
            Model = null, // Exercises nil child in d2p1-prefixed derived namespace without redundant xmlns:xsi!
            Engine = new FpCrossNsEngine { Horsepower = 300 },
        };
        AssertFullFastPathRoundtrip(car, opts, r =>
        {
            var c = Assert.IsType<FpCrossNsCar>(r);
            Assert.Equal("V1", c.Vin);
            Assert.Equal(4, c.Doors);
            Assert.Null(c.Model);
            Assert.Equal(300, c.Engine!.Horsepower);
        });

        // Nested cross-namespace shadowing: Boat (urn:fp:other) -> Tender Car (urn:fp:derived)
        FpCrossNsVehicle boat = new FpCrossNsBoat
        {
            Vin = "B1",
            LengthFeet = 40,
            Tender = car,
        };
        AssertFullFastPathRoundtrip(boat, opts, r =>
        {
            var b = Assert.IsType<FpCrossNsBoat>(r);
            Assert.Equal("B1", b.Vin);
            Assert.Equal(40, b.LengthFeet);
            var t = Assert.IsType<FpCrossNsCar>(b.Tender);
            Assert.Equal(300, t.Engine!.Horsepower);
        });

        // Hoisted XmlSerializerNamespaces with custom prefix for derived namespace AND xsi prebound
        var hoistedNs = new XmlSerializerNamespaces();
        hoistedNs.Add("b", "urn:fp:base");
        hoistedNs.Add("d", "urn:fp:derived");
        hoistedNs.Add("xsi", Xsi);
        var hoistedOpts = new XmlSerializerOptions
        {
            UseXsiTypeDiscriminator = true,
            WriteIndented = indented,
            Namespaces = hoistedNs,
        };
        AssertFullFastPathRoundtrip(car, hoistedOpts, r =>
        {
            var c = Assert.IsType<FpCrossNsCar>(r);
            Assert.Equal("V1", c.Vin);
            Assert.Equal(4, c.Doors);
            Assert.Equal(300, c.Engine!.Horsepower);
        }, checkCoreWriter: false, checkStreaming: false);
    }

    [Fact]
    public void DataContract_KnownType_XsiTypeAndITypeRead_FastPathParity()
    {
        XmlSerializerOptions dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        var env = new FpDcEnvelope
        {
            Main = new FpDcDerivedA { Id = 1, Tag = "alpha" },
            Items =
            [
                new FpDcBase { Id = 2 },
                new FpDcDerivedB { Id = 3, Score = 99 },
                null,
            ],
        };

        AssertFullFastPathRoundtrip(env, dcOpts, r =>
        {
            var m = Assert.IsType<FpDcDerivedA>(r.Main);
            Assert.Equal(1, m.Id);
            Assert.Equal("alpha", m.Tag);
            Assert.Equal(3, r.Items!.Count);
            Assert.Equal(typeof(FpDcBase), r.Items[0]!.GetType());
            Assert.Equal(99, Assert.IsType<FpDcDerivedB>(r.Items[1]).Score);
            Assert.Null(r.Items[2]);
        }, checkCoreReader: false, checkStreaming: false);

        // Verify i:type wire interoperability (DataContractSerializer convention) stays on fast path!
        byte[] iTypeXml = Encoding.UTF8.GetBytes(
            $"<FpDcBase xmlns=\"urn:fp:dc\" xmlns:i=\"{Xsi}\" i:type=\"FpDcDerivedA\"><Id>42</Id><Tag>from-i</Tag></FpDcBase>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(iTypeXml, typeof(FpDcBase), dcOpts, null, out object? fastObj));
        var d = Assert.IsType<FpDcDerivedA>(fastObj);
        Assert.Equal(42, d.Id);
        Assert.Equal("from-i", d.Tag);
    }

    // -------------------------------------------------------------------------
    // 3. Self-Referential Polymorphic AST, MaxDepth, and Cycle Detection
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelfReferentialAst_Roundtrip_MaxDepth_AndCycleRejection(bool indented)
    {
        var opts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true, WriteIndented = indented };
        FpExpr ast = new FpAddExpr
        {
            Left = new FpAddExpr
            {
                Left = new FpLitExpr { Value = 1 },
                Right = new FpLitExpr { Value = 2 },
            },
            Right = new FpLitExpr { Value = 3 },
        };

        AssertFullFastPathRoundtrip(ast, opts, r =>
        {
            var top = Assert.IsType<FpAddExpr>(r);
            var left = Assert.IsType<FpAddExpr>(top.Left);
            Assert.Equal(1, Assert.IsType<FpLitExpr>(left.Left).Value);
            Assert.Equal(2, Assert.IsType<FpLitExpr>(left.Right).Value);
            Assert.Equal(3, Assert.IsType<FpLitExpr>(top.Right).Value);
        });

        // MaxDepth exceeded on both write and read
        var shallow = new XmlSerializerOptions { UseXsiTypeDiscriminator = true, MaxDepth = 2 };
        byte[] deepWire = XmlSerializer.SerializeToUtf8Bytes(ast, opts);
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.SerializeToUtf8Bytes(ast, shallow));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpExpr>(deepWire.AsSpan(), shallow));

        // Runtime reference cycle must throw XmlProcessingException on fast write, CoreWriter, and Streaming
        var cyclic = new FpAddExpr();
        cyclic.Left = cyclic;
        Assert.Throws<XmlProcessingException>(() => ReflectionFastWrite.TrySerializeToBytes(cyclic, typeof(FpExpr), opts, null, out _));
        if (!indented)
        {
            Assert.Throws<XmlProcessingException>(() => SerializeWithCoreWriterFastPath(cyclic, typeof(FpExpr), opts));
        }
        Assert.Throws<XmlProcessingException>(() => SerializeWithStreamingFastPathAsync<FpExpr>(cyclic, opts).GetAwaiter().GetResult());
    }

    // -------------------------------------------------------------------------
    // 4. Multi-Prefixed Attributes & XML Namespaces 1.0 Expanded-Name Duplicate Check
    // -------------------------------------------------------------------------

    [Fact]
    public void FastXmlReader_MultiPrefixedAttributes_DistinctStayOnFastPath_DuplicatesRejected()
    {
        var opts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };

        // 2 distinct prefixed attributes on polymorphic element: xsi:type + a:tag -> stays on fast path!
        byte[] twoDistinctPoly = Encoding.UTF8.GetBytes(
            $"<FpShape xmlns:xsi=\"{Xsi}\" xmlns:a=\"urn:a\" xsi:type=\"circle\" a:tag=\"ok\"><Radius>3.5</Radius></FpShape>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(twoDistinctPoly, typeof(FpShape), opts, null, out object? polyObj));
        Assert.Equal(3.5, Assert.IsType<FpCircle>(polyObj).Radius);

        // 2 distinct prefixed attributes on ordinary element (different URIs, same local name) -> fast path!
        byte[] twoDistinct = Encoding.UTF8.GetBytes(
            "<FpAttrDupBox xmlns:a=\"urn:x\" xmlns:b=\"urn:y\" a:id=\"1\" b:id=\"2\"><Value>42</Value></FpAttrDupBox>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(twoDistinct, typeof(FpAttrDupBox), XmlSerializer.DefaultOptions, null, out object? boxObj));
        Assert.Equal(42, Assert.IsType<FpAttrDupBox>(boxObj).Value);

        // 3 distinct prefixed attributes (exercises >2 HashSet path) -> fast path!
        byte[] threeDistinct = Encoding.UTF8.GetBytes(
            "<FpAttrDupBox xmlns:a=\"urn:x\" xmlns:b=\"urn:y\" xmlns:c=\"urn:z\" a:id=\"1\" b:id=\"2\" c:id=\"3\"><Value>77</Value></FpAttrDupBox>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(threeDistinct, typeof(FpAttrDupBox), XmlSerializer.DefaultOptions, null, out object? boxObj3));
        Assert.Equal(77, Assert.IsType<FpAttrDupBox>(boxObj3).Value);

        // Duplicate expanded name (2 prefixes bound to SAME URI) -> strictly rejected!
        byte[] twoDup = Encoding.UTF8.GetBytes(
            "<FpAttrDupBox xmlns:a=\"urn:x\" xmlns:b=\"urn:x\" a:id=\"1\" b:id=\"2\"><Value>42</Value></FpAttrDupBox>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(twoDup, typeof(FpAttrDupBox), XmlSerializer.DefaultOptions, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpAttrDupBox>(twoDup.AsSpan()));

        // Duplicate expanded name among 3 prefixed attributes -> strictly rejected!
        byte[] threeDup = Encoding.UTF8.GetBytes(
            "<FpAttrDupBox xmlns:a=\"urn:x\" xmlns:b=\"urn:y\" xmlns:c=\"urn:x\" a:id=\"1\" b:id=\"2\" c:id=\"3\"><Value>42</Value></FpAttrDupBox>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(threeDup, typeof(FpAttrDupBox), XmlSerializer.DefaultOptions, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpAttrDupBox>(threeDup.AsSpan()));

        // Undeclared prefix on attribute -> strictly rejected!
        byte[] undeclared = Encoding.UTF8.GetBytes(
            "<FpAttrDupBox xmlns:a=\"urn:x\" a:id=\"1\" bogus:id=\"2\"><Value>42</Value></FpAttrDupBox>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(undeclared, typeof(FpAttrDupBox), XmlSerializer.DefaultOptions, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpAttrDupBox>(undeclared.AsSpan()));
    }

    // -------------------------------------------------------------------------
    // 5. Security Fail-Closed, Disallow, Nil, Budget, Purity, Cache Isolation
    // -------------------------------------------------------------------------

    [Fact]
    public void FailClosed_SecurityInvariants_WriteAndRead()
    {
        var xsiOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        var customOpts = new XmlSerializerOptions { TypeDiscriminatorAttribute = new("kind", "urn:fp:disc") };
        var disallowXsiOpts = new XmlSerializerOptions
        {
            UseXsiTypeDiscriminator = true,
            UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
        };
        var disallowCustomOpts = new XmlSerializerOptions
        {
            TypeDiscriminatorAttribute = new("kind", ""),
            UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
        };

        // 1. Unregistered subtype on write -> NotSupportedException (and budget estimate returns false without evaluating getters!)
        FpUnregisteredThrowingGetter.GetterHits = 0;
        var unregistered = new FpUnregisteredThrowingGetter();
        var buf = new ArrayBufferWriter<byte>();
        Assert.False(ReflectionFastWrite.TrySerializeToBufferWriterBounded(unregistered, typeof(FpShape), xsiOpts, rootInfo: null, buf, maxBytes: 4096));
        Assert.Equal(0, FpUnregisteredThrowingGetter.GetterHits);
        Assert.Throws<NotSupportedException>(() => XmlSerializer.SerializeToUtf8Bytes<FpShape>(new FpUnregisteredTriangle { Side = 3 }, xsiOpts));
        Assert.Throws<NotSupportedException>(() => XmlSerializer.SerializeToUtf8Bytes(new FpDrawing { Primary = new FpUnregisteredTriangle { Side = 3 } }, xsiOpts));

        // 2. Unregistered xsi:type & custom token on read -> XmlProcessingException
        byte[] unknownXsi = Encoding.UTF8.GetBytes($"<FpShape xmlns:xsi=\"{Xsi}\" xsi:type=\"Unknown\"><Radius>1</Radius></FpShape>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(unknownXsi, typeof(FpShape), xsiOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpShape>(unknownXsi.AsSpan(), xsiOpts));

        byte[] unknownCustom = Encoding.UTF8.GetBytes("<FpShape xmlns:p1=\"urn:fp:disc\" p1:kind=\"bogus\"><Radius>1</Radius></FpShape>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(unknownCustom, typeof(FpShape), customOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpShape>(unknownCustom.AsSpan(), customOpts));

        // 3. Spoofed namespace URI on xsi:type -> rejected!
        byte[] spoofedNs = Encoding.UTF8.GetBytes(
            $"<Vehicle xmlns=\"urn:fp:base\" xmlns:xsi=\"{Xsi}\" xmlns:evil=\"urn:evil\" xsi:type=\"evil:car\"><Vin>1</Vin></Vehicle>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(spoofedNs, typeof(FpCrossNsVehicle), xsiOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpCrossNsVehicle>(spoofedNs.AsSpan(), xsiOpts));

        // 4. Undeclared prefix in xsi:type -> rejected!
        byte[] undeclaredXsiPfx = Encoding.UTF8.GetBytes(
            $"<FpShape xmlns:xsi=\"{Xsi}\" xsi:type=\"missing:circle\"><Radius>1</Radius></FpShape>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(undeclaredXsiPfx, typeof(FpShape), xsiOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpShape>(undeclaredXsiPfx.AsSpan(), xsiOpts));

        // 5. Duplicate xsi:type via two prefixes bound to Xsi -> rejected!
        byte[] dupXsiType = Encoding.UTF8.GetBytes(
            $"<FpShape xmlns:x1=\"{Xsi}\" xmlns:x2=\"{Xsi}\" x1:type=\"circle\" x2:type=\"circle\"><Radius>1</Radius></FpShape>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(dupXsiType, typeof(FpShape), xsiOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpShape>(dupXsiType.AsSpan(), xsiOpts));

        // 6. Missing discriminator on abstract / interface base -> rejected!
        byte[] missingAbstract = Encoding.UTF8.GetBytes("<FpShape />");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(missingAbstract, typeof(FpShape), xsiOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpShape>(missingAbstract.AsSpan(), xsiOpts));

        byte[] missingIface = Encoding.UTF8.GetBytes("<IFpWidget />");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(missingIface, typeof(IFpWidget), xsiOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<IFpWidget>(missingIface.AsSpan(), xsiOpts));

        // 7. xsi:nil="true" on abstract / interface base -> returns null on BOTH fast span and CoreReader!
        byte[] nilAbstract = Encoding.UTF8.GetBytes($"<FpShape xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" />");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(nilAbstract, typeof(FpShape), xsiOpts, null, out object? nilObj));
        Assert.Null(nilObj);
        using (var ms = new MemoryStream(nilAbstract))
        using (CoreXmlReader r = xsiOpts.CreateReader(ms))
        {
            Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(r, typeof(FpShape), xsiOpts, null, out object? nilCr));
            Assert.Null(nilCr);
        }

        byte[] nilIface = Encoding.UTF8.GetBytes($"<IFpWidget xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" />");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(nilIface, typeof(IFpWidget), xsiOpts, null, out object? nilIfaceObj));
        Assert.Null(nilIfaceObj);

        // 8. xsi:nil="true" WITH discriminator -> strictly rejected!
        byte[] nilWithXsiType = Encoding.UTF8.GetBytes($"<FpShape xsi:nil=\"true\" xsi:type=\"circle\" xmlns:xsi=\"{Xsi}\" />");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(nilWithXsiType, typeof(FpShape), xsiOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpShape>(nilWithXsiType.AsSpan(), xsiOpts));

        byte[] nilWithStxType = Encoding.UTF8.GetBytes($"<FpShape xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" p1:type=\"circle\" xmlns:p1=\"{Stx}\" />");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(nilWithStxType, typeof(FpShape), XmlSerializer.DefaultOptions, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpShape>(nilWithStxType.AsSpan()));

        byte[] nilWithAltDisc = Encoding.UTF8.GetBytes($"<FpDrawing><Primary xsi:nil=\"true\" xsi:type=\"circle\" xmlns:xsi=\"{Xsi}\" /></FpDrawing>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(nilWithAltDisc, typeof(FpDrawing), customOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpDrawing>(nilWithAltDisc.AsSpan(), customOpts));

        // 9. Alternative discriminator under TypeDiscriminatorAttribute -> strictly rejected!
        byte[] altDiscOnElem = Encoding.UTF8.GetBytes($"<FpShape xsi:type=\"circle\" xmlns:xsi=\"{Xsi}\"><Radius>1</Radius></FpShape>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(altDiscOnElem, typeof(FpShape), customOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpShape>(altDiscOnElem.AsSpan(), customOpts));

        // 10. UnmappedMemberHandling.Disallow accepts discriminator, rejects extra unknown attributes!
        byte[] validDisallowXsi = Encoding.UTF8.GetBytes($"<FpShape xsi:type=\"circle\" label=\"ok\" xmlns:xsi=\"{Xsi}\"><Radius>2</Radius></FpShape>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(validDisallowXsi, typeof(FpShape), disallowXsiOpts, null, out object? disXsiObj));
        Assert.Equal("ok", Assert.IsType<FpCircle>(disXsiObj).Label);

        byte[] badDisallowXsi = Encoding.UTF8.GetBytes($"<FpShape xsi:type=\"circle\" extra=\"nope\" xmlns:xsi=\"{Xsi}\"><Radius>2</Radius></FpShape>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(badDisallowXsi, typeof(FpShape), disallowXsiOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpShape>(badDisallowXsi.AsSpan(), disallowXsiOpts));

        byte[] validDisallowCustom = Encoding.UTF8.GetBytes("<FpShape kind=\"circle\" label=\"ok\"><Radius>2</Radius></FpShape>");
        Assert.True(ReflectionFastRead.TryDeserializeSpan(validDisallowCustom, typeof(FpShape), disallowCustomOpts, null, out object? disCustObj));
        Assert.Equal("ok", Assert.IsType<FpCircle>(disCustObj).Label);

        byte[] badDisallowCustom = Encoding.UTF8.GetBytes("<FpShape kind=\"circle\" extra=\"nope\"><Radius>2</Radius></FpShape>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(badDisallowCustom, typeof(FpShape), disallowCustomOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpShape>(badDisallowCustom.AsSpan(), disallowCustomOpts));
    }

    [Fact]
    public void ImpureConstructors_SingleExecutionPurity_OnMalformedTrailingXml()
    {
        var opts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };

        // Impure derived parameterless constructor: fast path declines without instantiating, general engine runs ctor once.
        byte[] badDerivedXml = Encoding.UTF8.GetBytes($"<FpImpurePolyBase xsi:type=\"impure\" xmlns:xsi=\"{Xsi}\"><Label>a</Label><Code>7</Code></FpImpurePolyBase><trailing />");
        FpImpureDerivedCtor.CtorCount = 0;
        Assert.False(ReflectionFastRead.TryDeserializeSpan(badDerivedXml, typeof(FpImpurePolyBase), opts, null, out _));
        Assert.Equal(0, FpImpureDerivedCtor.CtorCount);
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpImpurePolyBase>(badDerivedXml.AsSpan(), opts));
        Assert.Equal(1, FpImpureDerivedCtor.CtorCount);

        // Derived type containing impure parameterized child: deferred materialization runs fast path on valid XML and executes 0 times on malformed trailing XML!
        byte[] goodNestedXml = Encoding.UTF8.GetBytes($"<FpImpureNestedPolyBase xsi:type=\"withParam\" xmlns:xsi=\"{Xsi}\"><Id>5</Id><Child><Name>ok</Name></Child></FpImpureNestedPolyBase>");
        FpImpureParamChild.CtorCount = 0;
        Assert.True(ReflectionFastRead.TryDeserializeSpan(goodNestedXml, typeof(FpImpureNestedPolyBase), opts, null, out object? goodObj));
        Assert.Equal("ok", Assert.IsType<FpDerivedWithImpureParam>(goodObj).Child!.Name);
        Assert.Equal(1, FpImpureParamChild.CtorCount);

        byte[] badNestedXml = Encoding.UTF8.GetBytes($"<FpImpureNestedPolyBase xsi:type=\"withParam\" xmlns:xsi=\"{Xsi}\"><Id>5</Id><Child><Name>ok</Name></Child></FpImpureNestedPolyBase><trailing />");
        FpImpureParamChild.CtorCount = 0;
        Assert.False(ReflectionFastRead.TryDeserializeSpan(badNestedXml, typeof(FpImpureNestedPolyBase), opts, null, out _));
        Assert.Equal(0, FpImpureParamChild.CtorCount);
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpImpureNestedPolyBase>(badNestedXml.AsSpan(), opts));
        Assert.Equal(1, FpImpureParamChild.CtorCount);
    }

    [Fact]
    public void OptionsCacheIsolation_BetweenDefault_XsiType_AndCustomDiscriminator()
    {
        // Default options (root-only polymorphism) vs UseXsiTypeDiscriminator vs Custom must NEVER cross-contaminate!
        var defaultOpts = new XmlSerializerOptions();
        var xsiOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        var customOpts = new XmlSerializerOptions { TypeDiscriminatorAttribute = new("kind", "") };

        var box = new FpConcreteHolder { Concrete = new FpConcreteBase { Name = "ok" } };
        var boxDerived = new FpConcreteHolder { Concrete = new FpConcreteDerivedA { Name = "sub", Rank = 3 } };

        // Prime defaultOpts cache (Concrete is non-polymorphic nested under defaultOpts!)
        byte[] defBytes = SerializeWithGeneralOracle(box, defaultOpts);
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(box, typeof(FpConcreteHolder), defaultOpts, null, out byte[]? fastDefBytes));
        Assert.Equal(defBytes, fastDefBytes);
        Assert.True(ReflectionFastRead.TryDeserializeSpan(defBytes, typeof(FpConcreteHolder), defaultOpts, null, out object? fastDefObj));
        Assert.Equal("ok", Assert.IsType<FpConcreteHolder>(fastDefObj).Concrete!.Name);
        Assert.Throws<NotSupportedException>(() => XmlSerializer.SerializeToUtf8Bytes(boxDerived, defaultOpts));

        // Now xsiOpts must NOT reuse defaultOpts's non-polymorphic nested plan!
        AssertFullFastPathRoundtrip(boxDerived, xsiOpts, r =>
        {
            var d = Assert.IsType<FpConcreteDerivedA>(r.Concrete);
            Assert.Equal("sub", d.Name);
            Assert.Equal(3, d.Rank);
        });

        // And customOpts must emit kind="a", NOT xsi:type="a"!
        byte[] customOracle = SerializeWithGeneralOracle(boxDerived, customOpts);
        Assert.Contains("kind=\"a\"", Encoding.UTF8.GetString(customOracle), StringComparison.Ordinal);
        AssertFullFastPathRoundtrip(boxDerived, customOpts, r =>
        {
            Assert.Equal(3, Assert.IsType<FpConcreteDerivedA>(r.Concrete).Rank);
        });

        // Verify defaultOpts STILL rejects boxDerived after xsiOpts & customOpts were primed!
        Assert.Throws<NotSupportedException>(() => XmlSerializer.SerializeToUtf8Bytes(boxDerived, defaultOpts));
    }

#if NET11_0_OR_GREATER
    [Fact]
    public void CSharp15_ClosedHierarchy_FastPath_AndCacheIsolation()
    {
        var xsiOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };

        // 1. Per-type [XmlPolymorphic(InferClosedTypePolymorphism = true)] on closed hierarchy
        FpClosedEvent click = new FpClosedClick { Source = "ui", X = 10, Y = 20 };
        AssertFullFastPathRoundtrip(click, xsiOpts, r =>
        {
            var c = Assert.IsType<FpClosedClick>(r);
            Assert.Equal("ui", c.Source);
            Assert.Equal(10, c.X);
            Assert.Equal(20, c.Y);
        });

        // Nested closed branch (FpClosedKeyBase -> FpClosedKeyDown)
        FpClosedEvent keyDown = new FpClosedKeyDown { Source = "kbd", Shift = true, Key = "Enter" };
        AssertFullFastPathRoundtrip(keyDown, xsiOpts, r =>
        {
            var k = Assert.IsType<FpClosedKeyDown>(r);
            Assert.True(k.Shift);
            Assert.Equal("Enter", k.Key);
        });

        // Container with nested, List, and Dictionary of closed hierarchy
        var container = new FpClosedContainer
        {
            Primary = click,
            Events = [click, keyDown, new FpClosedOpenDescendant { Source = "ext", Tag = "t1" }, null],
            ByKey = new Dictionary<string, FpClosedEvent?>(StringComparer.Ordinal) { ["k"] = keyDown, ["n"] = null },
        };
        AssertFullFastPathRoundtrip(container, xsiOpts, r =>
        {
            Assert.Equal(10, Assert.IsType<FpClosedClick>(r.Primary).X);
            Assert.Equal(4, r.Events!.Count);
            Assert.Equal("Enter", Assert.IsType<FpClosedKeyDown>(r.Events[1]).Key);
            Assert.Equal("t1", Assert.IsType<FpClosedOpenDescendant>(r.Events[2]).Tag);
            Assert.Null(r.Events[3]);
            Assert.Equal("Enter", Assert.IsType<FpClosedKeyDown>(r.ByKey!["k"]).Key);
            Assert.Null(r.ByKey["n"]);
        });

        // Unregistered grandchild of open descendant must still fail closed!
        FpClosedEvent bad = new FpClosedUnregisteredGrandchild { Source = "bad", Tag = "x", Extra = 1 };
        Assert.Throws<NotSupportedException>(() => XmlSerializer.SerializeToUtf8Bytes(bad, xsiOpts));

        // 2. Global InferClosedTypePolymorphism = true vs false cache isolation!
        var closedOffOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true, InferClosedTypePolymorphism = false };
        var closedOnOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true, InferClosedTypePolymorphism = true };

        FpGlobalClosedNode leafNode = new FpGlobalClosedLeaf { Id = "leaf", Weight = 7 };

        // Prime closedOffOpts first -> leafNode MUST fail closed under closedOffOpts (abstract closed class without opt-in is non-polymorphic)
        Assert.False(ReflectionFastWrite.TrySerializeToBytes(leafNode, typeof(FpGlobalClosedNode), closedOffOpts, null, out _));
        Assert.Throws<NotSupportedException>(() => XmlSerializer.SerializeToUtf8Bytes(leafNode, closedOffOpts));

        // closedOnOpts MUST NOT inherit closedOffOpts's non-polymorphic/ineligible plan and MUST engage fast path!
        AssertFullFastPathRoundtrip(leafNode, closedOnOpts, r =>
        {
            var leaf = Assert.IsType<FpGlobalClosedLeaf>(r);
            Assert.Equal("leaf", leaf.Id);
            Assert.Equal(7, leaf.Weight);
        });

        // And closedOffOpts MUST STILL reject leafNode after closedOnOpts was primed!
        byte[] leafWire = XmlSerializer.SerializeToUtf8Bytes(leafNode, closedOnOpts);
        Assert.False(ReflectionFastWrite.TrySerializeToBytes(leafNode, typeof(FpGlobalClosedNode), closedOffOpts, null, out _));
        Assert.Throws<NotSupportedException>(() => XmlSerializer.SerializeToUtf8Bytes(leafNode, closedOffOpts));
        Assert.False(ReflectionFastRead.TryDeserializeSpan(leafWire, typeof(FpGlobalClosedNode), closedOffOpts, null, out _));
        Assert.Throws<NotSupportedException>(() => XmlSerializer.Deserialize<FpGlobalClosedNode>(leafWire.AsSpan(), closedOffOpts));
    }
#endif

    // -------------------------------------------------------------------------
    // Adversarial-Review Regression Tests (Items 1-7)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task CrossNamespaceDerived_WithComplexMembers_NeverEmitsPartialXml_OnCompiledCompactOrStreaming()
    {
        var opts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        opts.MakeReadOnly();

        FpReg1Base[] variants =
        [
            new FpReg1PolyWithList { Title = "list", Tags = ["a", "b"] },
            new FpReg1PolyWithDict { Title = "dict", Meta = new Dictionary<string, string>(StringComparer.Ordinal) { ["k"] = "v" } },
            new FpReg1PolyWithLeaf { Title = "leaf", Leaf = new FpReg1Leaf { Text = "payload" } },
            new FpReg1PolyWithGrandchild { Title = "gc", Mid = new FpReg1Mid { Nums = [1, 2, 3] } },
        ];

        foreach (FpReg1Base variant in variants)
        {
            var host = new FpReg1Host
            {
                Item = variant,
                Items = [variant, null],
                Map = new Dictionary<string, FpReg1Base?>(StringComparer.Ordinal) { ["x"] = variant, ["n"] = null },
            };

            byte[] hostOracle = SerializeWithGeneralOracle(host, opts);
            string hostOracleXml = Encoding.UTF8.GetString(hostOracle);
            _ = XDocument.Parse(hostOracleXml);

            // Warm >= 4 iterations to ensure JIT compiled / compact paths never emit truncated unclosed XML!
            for (int i = 0; i < 4; i++)
            {
                byte[] actual = XmlSerializer.SerializeToUtf8Bytes(host, opts);
                Assert.Equal(hostOracleXml, Encoding.UTF8.GetString(actual));
                if (ReflectionFastWrite.TrySerializeToBytes(host, typeof(FpReg1Host), opts, null, out byte[]? fastBytes))
                    Assert.Equal(hostOracleXml, Encoding.UTF8.GetString(fastBytes!));

                FpReg1Host roundTripped = XmlSerializer.Deserialize<FpReg1Host>(actual.AsSpan(), opts)!;
                Assert.Equal(variant.Title, roundTripped.Item!.Title);
            }

            // Streaming PipeWriter parity (including grandchild transitive detection -> must decline streaming fast path cleanly)
            Assert.False(ReflectionFastWrite.TryGetStreamingPlan(host, typeof(FpReg1Host), opts, null, out _));
            var pipe = new Pipe();
            Task writeTask = XmlSerializer.SerializeAsync(pipe.Writer, host, opts).ContinueWith(t =>
            {
                pipe.Writer.Complete(t.Exception?.GetBaseException());
                t.GetAwaiter().GetResult();
            }, TaskScheduler.Default);
            var ms = new MemoryStream();
            while (true)
            {
                ReadResult rr = await pipe.Reader.ReadAsync();
                foreach (ReadOnlyMemory<byte> seg in rr.Buffer) ms.Write(seg.Span);
                pipe.Reader.AdvanceTo(rr.Buffer.End);
                if (rr.IsCompleted) break;
            }
            await writeTask;
            Assert.Equal(hostOracleXml, Encoding.UTF8.GetString(ms.ToArray()));

            // Root List<FpReg1Base> & root Dictionary<string, FpReg1Base> (compact root writers)
            var rootList = new List<FpReg1Base> { variant };
            string listOracleXml = Encoding.UTF8.GetString(SerializeWithGeneralOracle(rootList, opts));
            for (int i = 0; i < 4; i++)
            {
                byte[] actualList = XmlSerializer.SerializeToUtf8Bytes(rootList, opts);
                Assert.Equal(listOracleXml, Encoding.UTF8.GetString(actualList));
                if (ReflectionFastWrite.TrySerializeToBytes(rootList, typeof(List<FpReg1Base>), opts, null, out byte[]? fastListBytes))
                    Assert.Equal(listOracleXml, Encoding.UTF8.GetString(fastListBytes!));
            }

            var rootDict = new Dictionary<string, FpReg1Base>(StringComparer.Ordinal) { ["k"] = variant };
            string dictOracleXml = Encoding.UTF8.GetString(SerializeWithGeneralOracle(rootDict, opts));
            for (int i = 0; i < 4; i++)
            {
                byte[] actualDict = XmlSerializer.SerializeToUtf8Bytes(rootDict, opts);
                Assert.Equal(dictOracleXml, Encoding.UTF8.GetString(actualDict));
                if (ReflectionFastWrite.TrySerializeToBytes(rootDict, typeof(Dictionary<string, FpReg1Base>), opts, null, out byte[]? fastDictBytes))
                    Assert.Equal(dictOracleXml, Encoding.UTF8.GetString(fastDictBytes!));
            }
        }
    }

    [Fact]
    public async Task XsiPreboundIsolation_SiblingPolymorphicProperty_EmitsXmlnsXsiOnNilChild()
    {
        var opts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        opts.MakeReadOnly();

        // Exact repro: First is null (never emits xmlns:xsi), Second is concrete base with Label == null!
        var rootNullFirst = new FpReg2Root
        {
            First = null,
            Second = new FpReg2Shape { Label = null },
        };

        byte[] oracleBytes = SerializeWithGeneralOracle(rootNullFirst, opts);
        string oracleXml = Encoding.UTF8.GetString(oracleBytes);
        _ = XDocument.Parse(oracleXml);
        Assert.Contains($"xmlns:xsi=\"{Xsi}\"", oracleXml, StringComparison.Ordinal);

        AssertFullFastPathRoundtrip(rootNullFirst, opts, r =>
        {
            Assert.Null(r.First);
            Assert.NotNull(r.Second);
            Assert.Null(r.Second!.Label);
        });

        byte[] streamBytes = await SerializeWithStreamingFastPathAsync(rootNullFirst, opts);
        Assert.Equal(oracleXml, Encoding.UTF8.GetString(streamBytes));

        // Also verify when First IS WrapperDerived (Inner.Label omits redundant xmlns:xsi, Second.Label STILL declares xmlns:xsi!)
        var rootBoth = new FpReg2Root
        {
            First = new FpReg2WrapperDerived { Inner = new FpReg2Shape { Label = null } },
            Second = new FpReg2Shape { Label = null },
        };
        byte[] bothOracle = SerializeWithGeneralOracle(rootBoth, opts);
        string bothOracleXml = Encoding.UTF8.GetString(bothOracle);
        _ = XDocument.Parse(bothOracleXml);
        AssertFullFastPathRoundtrip(rootBoth, opts, r =>
        {
            var wd = Assert.IsType<FpReg2WrapperDerived>(r.First);
            Assert.Null(wd.Inner!.Label);
            Assert.Null(r.Second!.Label);
        });
        byte[] bothStream = await SerializeWithStreamingFastPathAsync(rootBoth, opts);
        Assert.Equal(bothOracleXml, Encoding.UTF8.GetString(bothStream));
    }

    [Fact]
    public void ReadSessionSeparation_RootOnlySelfReferential_And_MultiLevelIntermediateProperty()
    {
        // 3a: Default root-only options must NEVER leak root polymorphism into self-referential nested children!
        var defaultOpts = new XmlSerializerOptions();
        defaultOpts.MakeReadOnly();

        byte[] concreteNestedStx = Encoding.UTF8.GetBytes(
            $"<FpReg3ConcreteNode stx:type=\"sub\" xmlns:stx=\"{Stx}\"><Name>root</Name><Child stx:type=\"sub\"><Name>nested</Name><Extra>42</Extra></Child><Extra>1</Extra></FpReg3ConcreteNode>");
        FpReg3ConcreteNode concreteOracle = XmlSerializer.Deserialize<FpReg3ConcreteNode>(concreteNestedStx.AsSpan(), defaultOpts)!;
        Assert.IsType<FpReg3ConcreteSub>(concreteOracle);
        Assert.Equal(typeof(FpReg3ConcreteNode), concreteOracle.Child!.GetType()); // Nested child MUST stay base type under default options!

        if (ReflectionFastRead.TryDeserializeSpan(concreteNestedStx, typeof(FpReg3ConcreteNode), defaultOpts, null, out object? fastConcrete))
        {
            var fastSub = Assert.IsType<FpReg3ConcreteSub>(fastConcrete);
            Assert.Equal(typeof(FpReg3ConcreteNode), fastSub.Child!.GetType());
        }

        byte[] absNestedStx = Encoding.UTF8.GetBytes(
            $"<FpReg3AbsNode stx:type=\"sub\" xmlns:stx=\"{Stx}\"><Child stx:type=\"sub\"><Val>2</Val></Child><Val>1</Val></FpReg3AbsNode>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(absNestedStx, typeof(FpReg3AbsNode), defaultOpts, null, out _));
        Assert.Throws<NotSupportedException>(() => XmlSerializer.Deserialize<FpReg3AbsNode>(absNestedStx.AsSpan(), defaultOpts));

        // 3b: Multi-level intermediate polymorphic property (Shape -> Circle -> FilledCircle; Holder : Shape has Circle? Inner)
        var xsiOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        xsiOpts.MakeReadOnly();

        FpReg3Shape holder = new FpReg3Holder
        {
            Inner = new FpReg3FilledCircle { Radius = 7, Fill = "blue" },
        };
        AssertFullFastPathRoundtrip(holder, xsiOpts, r =>
        {
            var h = Assert.IsType<FpReg3Holder>(r);
            var fc = Assert.IsType<FpReg3FilledCircle>(h.Inner);
            Assert.Equal(7, fc.Radius);
            Assert.Equal("blue", fc.Fill);
        });
    }

    [Fact]
    public void StructDispatch_InPolymorphicGraph_FailsClosedOnBogusXsiType()
    {
        var opts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        opts.MakeReadOnly();

        // Warm JIT struct readers (>= 4 iterations) on both FpReg4Host and FpReg4StructRoot
        var validHost = new FpReg4Host
        {
            Shape = new FpCircle { Radius = 3 },
            Origin = new FpReg4Point { X = 1, Y = 2 },
            OptOrigin = new FpReg4Point { X = 3, Y = 4 },
            Points = [new FpReg4Point { X = 5, Y = 6 }],
            OptPoints = [new FpReg4Point { X = 7, Y = 8 }, null],
            Unwrapped = [new FpReg4Point { X = 9, Y = 10 }],
            NullableUnwrapped = [new FpReg4Point { X = 11, Y = 12 }, null],
            PointMap = new Dictionary<string, FpReg4Point>(StringComparer.Ordinal) { ["p"] = new FpReg4Point { X = 13, Y = 14 } },
            OptPointMap = new Dictionary<string, FpReg4Point?>(StringComparer.Ordinal) { ["p"] = new FpReg4Point { X = 15, Y = 16 }, ["n"] = null },
        };
        AssertFullFastPathRoundtrip(validHost, opts, r =>
        {
            Assert.Equal(3, Assert.IsType<FpCircle>(r.Shape).Radius);
            Assert.Equal(1, r.Origin.X);
            Assert.Equal(15, r.OptPointMap!["p"]!.Value.X);
        });

        var validStructRoot = new FpReg4StructRoot { Shape = new FpCircle { Radius = 2 }, Id = 99 };
        AssertFullFastPathRoundtrip(validStructRoot, opts, r =>
        {
            Assert.Equal(2, Assert.IsType<FpCircle>(r.Shape).Radius);
            Assert.Equal(99, r.Id);
        });

        // Root struct with bogus xsi:type must fail closed
        byte[] bogusRoot = Encoding.UTF8.GetBytes($"<FpReg4StructRoot xsi:type=\"BogusType\" xmlns:xsi=\"{Xsi}\"><Id>1</Id></FpReg4StructRoot>");
        Assert.False(ReflectionFastRead.TryDeserializeSpan(bogusRoot, typeof(FpReg4StructRoot), opts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpReg4StructRoot>(bogusRoot.AsSpan(), opts));

        // Every nested struct / nullable struct / list / unwrapped / dict position with bogus xsi:type must fail closed!
        string[] bogusHostPayloads =
        [
            $"<FpReg4Host xmlns:xsi=\"{Xsi}\"><Origin xsi:type=\"BogusType\"><X>1</X><Y>2</Y></Origin></FpReg4Host>",
            $"<FpReg4Host xmlns:xsi=\"{Xsi}\"><OptOrigin xsi:type=\"BogusType\"><X>1</X><Y>2</Y></OptOrigin></FpReg4Host>",
            $"<FpReg4Host xmlns:xsi=\"{Xsi}\"><Points><Item xsi:type=\"BogusType\"><X>1</X><Y>2</Y></Item></Points></FpReg4Host>",
            $"<FpReg4Host xmlns:xsi=\"{Xsi}\"><OptPoints><Item xsi:type=\"BogusType\"><X>1</X><Y>2</Y></Item></OptPoints></FpReg4Host>",
            $"<FpReg4Host xmlns:xsi=\"{Xsi}\"><U xsi:type=\"BogusType\"><X>1</X><Y>2</Y></U></FpReg4Host>",
            $"<FpReg4Host xmlns:xsi=\"{Xsi}\"><NU xsi:type=\"BogusType\"><X>1</X><Y>2</Y></NU></FpReg4Host>",
            $"<FpReg4Host xmlns:xsi=\"{Xsi}\"><PointMap><Entry key=\"a\"><Value xsi:type=\"BogusType\"><X>1</X><Y>2</Y></Value></Entry></PointMap></FpReg4Host>",
            $"<FpReg4Host xmlns:xsi=\"{Xsi}\"><OptPointMap><Entry key=\"a\"><Value xsi:type=\"BogusType\"><X>1</X><Y>2</Y></Value></Entry></OptPointMap></FpReg4Host>",
        ];

        foreach (string xml in bogusHostPayloads)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            Assert.False(ReflectionFastRead.TryDeserializeSpan(utf8, typeof(FpReg4Host), opts, null, out _), $"Expected TryDeserializeSpan=false for: {xml}");
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FpReg4Host>(utf8.AsSpan(), opts));
        }
    }

    [Fact]
    public async Task ShadowedD2P1Prefix_FromOptionsNamespaces_MatchesGeneralOracleByteForByte()
    {
        var opts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        var ns = new XmlSerializerNamespaces();
        ns.Add("d2p1", "urn:reg5-other");
        opts.Namespaces = ns;
        opts.MakeReadOnly();

        var model = new FpReg5Root
        {
            Item = new FpReg5Derived { Val = "hello", NilVal = null },
        };

        byte[] oracleBytes = SerializeWithGeneralOracle(model, opts);
        string oracleXml = Encoding.UTF8.GetString(oracleBytes);

        // Verify XML namespace of <Val> is genuinely urn:reg5-other (NOT shadowed urn:reg5-derived!)
        XDocument doc = XDocument.Parse(oracleXml);
        XElement valElem = doc.Descendants().Single(e => string.Equals(e.Name.LocalName, "Val", StringComparison.Ordinal));
        Assert.Equal("urn:reg5-other", valElem.Name.NamespaceName);

        for (int i = 0; i < 4; i++)
        {
            byte[] actual = XmlSerializer.SerializeToUtf8Bytes(model, opts);
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(actual));
            if (ReflectionFastWrite.TrySerializeToBytes(model, typeof(FpReg5Root), opts, null, out byte[]? fastBytes))
                Assert.Equal(oracleXml, Encoding.UTF8.GetString(fastBytes!));
        }

        // Streaming PipeWriter parity
        var pipe = new Pipe();
        Task writeTask = XmlSerializer.SerializeAsync(pipe.Writer, model, opts).ContinueWith(t =>
        {
            pipe.Writer.Complete(t.Exception?.GetBaseException());
            t.GetAwaiter().GetResult();
        }, TaskScheduler.Default);
        var ms = new MemoryStream();
        while (true)
        {
            ReadResult rr = await pipe.Reader.ReadAsync();
            foreach (ReadOnlyMemory<byte> seg in rr.Buffer) ms.Write(seg.Span);
            pipe.Reader.AdvanceTo(rr.Buffer.End);
            if (rr.IsCompleted) break;
        }
        await writeTask;
        Assert.Equal(oracleXml, Encoding.UTF8.GetString(ms.ToArray()));

        // CoreXmlWriter & round-trip deserialize parity (options.HasNamespacePrefixes declines CoreWriter fast path cleanly)
        using (var cwMs = new MemoryStream())
        {
            using (CoreXmlWriter cw = opts.CreateCandidateWriter(cwMs))
            {
                XmlSerializer.Serialize(cw, model, opts);
                cw.Flush();
            }
            Assert.Equal(oracleXml, Encoding.UTF8.GetString(cwMs.ToArray()));
        }
        FpReg5Root roundTripped = XmlSerializer.Deserialize<FpReg5Root>(oracleBytes.AsSpan(), opts)!;
        var derived = Assert.IsType<FpReg5Derived>(roundTripped.Item);
        Assert.Equal("hello", derived.Val);
        Assert.Null(derived.NilVal);
    }

    [Fact]
    public async Task Streaming_NamespacedPolymorphicCollection_MatchesGeneralOracleByteForByte()
    {
        var opts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        opts.MakeReadOnly();

        var root = new FpReg6Root
        {
            Outer = new FpReg6OuterDerived
            {
                Items =
                [
                    new FpReg6ItemSameNs { Name = "same", Depth = 1 },
                    new FpReg6ItemOtherNs { Name = "other", Alt = 2 },
                    null,
                ],
            },
            Direct =
            [
                new FpReg6ItemSameNs { Name = "direct-same", Depth = 3 },
                new FpReg6ItemOtherNs { Name = "direct-other", Alt = 4 },
                null,
            ],
        };

        byte[] oracleBytes = SerializeWithGeneralOracle(root, opts);
        string oracleXml = Encoding.UTF8.GetString(oracleBytes);
        _ = XDocument.Parse(oracleXml);

        AssertFullFastPathRoundtrip(root, opts, r =>
        {
            var outer = Assert.IsType<FpReg6OuterDerived>(r.Outer);
            Assert.Equal(3, outer.Items!.Count);
            Assert.Equal(1, Assert.IsType<FpReg6ItemSameNs>(outer.Items[0]).Depth);
            Assert.Equal(2, Assert.IsType<FpReg6ItemOtherNs>(outer.Items[1]).Alt);
            Assert.Null(outer.Items[2]);
            Assert.Equal(3, r.Direct!.Count);
            Assert.Equal(3, Assert.IsType<FpReg6ItemSameNs>(r.Direct[0]).Depth);
            Assert.Equal(4, Assert.IsType<FpReg6ItemOtherNs>(r.Direct[1]).Alt);
            Assert.Null(r.Direct[2]);
        });

        byte[] streamBytes = await SerializeWithStreamingFastPathAsync(root, opts);
        Assert.Equal(oracleXml, Encoding.UTF8.GetString(streamBytes));
    }

    [Fact]
    public async Task QNameAttributeSyntheticBinding_IncrementsHistoryCount_MatchingNestedCustomDiscriminator()
    {
        var opts = new XmlSerializerOptions
        {
            TypeDiscriminatorAttribute = new XmlExpandedName("kind", "urn:reg7-disc"),
        };
        opts.MakeReadOnly();

        var root = new FpReg7Root
        {
            Q = new System.Xml.XmlQualifiedName("foo", "urn:reg7-q"),
            Child = new FpCircle { Radius = 2.5, Note = "ok" },
        };

        byte[] oracleBytes = SerializeWithGeneralOracle(root, opts);
        string oracleXml = Encoding.UTF8.GetString(oracleBytes);

        AssertFullFastPathRoundtrip(root, opts, r =>
        {
            Assert.Equal("foo", r.Q!.Name);
            Assert.Equal("urn:reg7-q", r.Q.Namespace);
            var c = Assert.IsType<FpCircle>(r.Child);
            Assert.Equal(2.5, c.Radius);
            Assert.Equal("ok", c.Note);
        });

        byte[] streamBytes = await SerializeWithStreamingFastPathAsync(root, opts);
        Assert.Equal(oracleXml, Encoding.UTF8.GetString(streamBytes));
    }
}
