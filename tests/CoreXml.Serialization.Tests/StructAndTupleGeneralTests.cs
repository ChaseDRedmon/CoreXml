using System.Buffers;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class StructAndTupleGeneralTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    #region Mutable Struct DTOs

    [Test]
    public async Task MutableStruct_RoundTrips_AllTransports_Attributes_Text_Nested_Collections_And_Nullable()
    {
        var point = new GeoPoint { X = 12, Y = -34 };
        await AssertAllTransportsRoundTripAsync(point, "<GeoPoint><X>12</X><Y>-34</Y></GeoPoint>");

        // Nullable<TStruct> at root (non-null and null)
        GeoPoint? somePoint = point;
        await AssertAllTransportsRoundTripAsync(somePoint, "<GeoPoint><X>12</X><Y>-34</Y></GeoPoint>");
        GeoPoint? nullPoint = null;
        string nilXml = S.Serialize(nullPoint);
        nilXml.ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        S.Deserialize<GeoPoint?>(nilXml).ShouldBeNull();
        S.Deserialize<GeoPoint?>(Encoding.UTF8.GetBytes(nilXml).AsSpan()).ShouldBeNull();
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(nilXml)))
            (await S.DeserializeAsync<GeoPoint?>(ms)).ShouldBeNull();
        (await DeserializeViaChunkedPipeAsync<GeoPoint?>(Encoding.UTF8.GetBytes(nilXml))).ShouldBeNull();

        // Explicit parameterless constructor preserves defaults for omitted elements
        var explicitDefault = S.Deserialize<ExplicitDefaultStruct>("<ExplicitDefaultStruct><X>5</X></ExplicitDefaultStruct>");
        explicitDefault.X.ShouldBe(5);
        explicitDefault.Tag.ShouldBe("seeded");

        // [XmlAttribute], [XmlText], [XmlRoot], [XmlPropertyOrder], [XmlIgnore], [XmlIncludeMember] field
        var tagged = new TaggedTextStruct { Code = "A1", Body = "hello <world>" };
        await AssertAllTransportsRoundTripAsync(tagged, "<Tagged code=\"A1\">hello &lt;world&gt;</Tagged>");

        var withField = new FieldBearingStruct { Label = "ok" };
        withField.Code = 77;
        await AssertAllTransportsRoundTripAsync(withField, "<FieldBearingStruct><Label>ok</Label><Code>77</Code></FieldBearingStruct>");

        // Empty struct
        await AssertAllTransportsRoundTripAsync(new EmptyUserStruct(), "<EmptyUserStruct />");

        // Nested public struct inside class
        var nestedOuter = new OuterStructHost.InnerStruct { Id = 9, Name = "inner" };
        await AssertAllTransportsRoundTripAsync(nestedOuter, "<InnerStruct><Id>9</Id><Name>inner</Name></InnerStruct>");

        // Nested struct inside struct, nested class inside struct, collections inside struct, and collections/dictionaries of struct
        var envelope = new StructCompositeEnvelope
        {
            Segment = new LineSegment
            {
                Start = new GeoPoint { X = 1, Y = 2 },
                End = new GeoPoint { X = 3, Y = 4 },
                Metadata = new NestedLeafModel { Id = 10, Name = "seg" },
                Labels = ["a", "b"]
            },
            EmptyEndSegment = new LineSegment
            {
                Start = new GeoPoint { X = 5, Y = 6 },
                End = null,
                Metadata = null,
                Labels = []
            },
            Points = [new GeoPoint { X = 7, Y = 8 }, new GeoPoint { X = 9, Y = 10 }],
            NullablePoints = [null, new GeoPoint { X = 11, Y = 12 }],
            PointMap = new Dictionary<string, GeoPoint>(StringComparer.Ordinal)
            {
                ["origin"] = new GeoPoint { X = 0, Y = 0 },
                ["target"] = new GeoPoint { X = 99, Y = -1 }
            }
        };

        StructCompositeEnvelope copy = await RoundTripAllTransportsAsync(envelope);
        copy.Segment.Start.ShouldBe(envelope.Segment.Start);
        copy.Segment.End.ShouldBe(envelope.Segment.End);
        copy.Segment.Metadata!.Id.ShouldBe(10);
        copy.Segment.Metadata.Name.ShouldBe("seg");
        (copy.Segment.Labels!).ShouldBe(["a", "b"]);
        copy.EmptyEndSegment.Start.ShouldBe(new GeoPoint { X = 5, Y = 6 });
        copy.EmptyEndSegment.End.ShouldBeNull();
        copy.EmptyEndSegment.Metadata.ShouldBeNull();
        (copy.EmptyEndSegment.Labels!).ShouldBeEmpty();
        copy.Points.ShouldBe(envelope.Points);
        copy.NullablePoints.ShouldBe(envelope.NullablePoints);
        copy.PointMap!["origin"].ShouldBe(envelope.PointMap["origin"]);
        copy.PointMap["target"].ShouldBe(envelope.PointMap["target"]);
    }

    [Test]
    public async Task Struct_Init_Required_DefaultValue_XmlConstructor_And_NullOmission_WorkAcrossSyncAndAsync()
    {
        // Struct with init-only properties (implicit default ctor, default PreserveInitOnlyPropertyDefaults = false)
        var initVal = new InitOnlyUserStruct { A = 42, B = "beta" };
        await AssertAllTransportsRoundTripAsync(initVal, "<InitOnlyUserStruct><A>42</A><B>beta</B></InitOnlyUserStruct>");
        S.Deserialize<InitOnlyUserStruct>("<InitOnlyUserStruct />").ShouldBe(new InitOnlyUserStruct { A = 0, B = null });

        // Readonly struct with init-only properties + explicit parameterless ctor under both PreserveInitOnlyPropertyDefaults modes
        var preserveOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };
        ReadOnlyInitStruct preserved = S.Deserialize<ReadOnlyInitStruct>("<ReadOnlyInitStruct><X>7</X></ReadOnlyInitStruct>", preserveOpts);
        preserved.X.ShouldBe(7);
        preserved.Y.ShouldBe(99);
        ReadOnlyInitStruct legacy = S.Deserialize<ReadOnlyInitStruct>("<ReadOnlyInitStruct><X>7</X></ReadOnlyInitStruct>");
        legacy.X.ShouldBe(7);
        legacy.Y.ShouldBe(0);

        // C# required members on struct with PreserveInitOnlyPropertyDefaults = true
        var reqVal = new CSharpRequiredStruct { Id = 5, Name = "req" };
        string reqXml = S.Serialize(reqVal, preserveOpts);
        S.Deserialize<CSharpRequiredStruct>(reqXml, preserveOpts).ShouldBe(reqVal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<CSharpRequiredStruct>("<CSharpRequiredStruct><Id>5</Id></CSharpRequiredStruct>", preserveOpts));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(CSharpRequiredStruct)));

        // C# required members with [SetsRequiredMembers] parameterized ctor works under default options
        var setsReq = new SetsRequiredStruct(11, "set");
        await AssertAllTransportsRoundTripAsync(setsReq, "<SetsRequiredStruct><Id>11</Id><Name>set</Name></SetsRequiredStruct>");

        // [XmlRequired] on mutable struct
        var xmlReq = new XmlRequiredStruct { Code = "K1", Count = 3 };
        await AssertAllTransportsRoundTripAsync(xmlReq, "<XmlRequiredStruct><Code>K1</Code><Count>3</Count></XmlRequiredStruct>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<XmlRequiredStruct>("<XmlRequiredStruct><Count>3</Count></XmlRequiredStruct>"));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await DeserializeViaChunkedPipeAsync<XmlRequiredStruct>("<XmlRequiredStruct><Count>3</Count></XmlRequiredStruct>"u8.ToArray()));

        // Partial parameterized ctor + mutable unbound property
        var partial = new PartialCtorStruct(7) { Extra = "tail" };
        await AssertAllTransportsRoundTripAsync(partial, "<PartialCtorStruct><Id>7</Id><Extra>tail</Extra></PartialCtorStruct>");

        // [XmlConstructor] disambiguates multi-constructor struct
        var marked = new MultiCtorMarkedStruct(8, "chosen");
        await AssertAllTransportsRoundTripAsync(marked, "<MultiCtorMarkedStruct><A>8</A><B>chosen</B></MultiCtorMarkedStruct>");

        // [DefaultValue] + ApplyDefaultValuesOnRead on struct
        var applyDefaultsOpts = new XmlSerializerOptions { ApplyDefaultValuesOnRead = true };
        DefaultAttrStruct defRead = S.Deserialize<DefaultAttrStruct>("<DefaultAttrStruct />", applyDefaultsOpts);
        defRead.Port.ShouldBe(42);

        // Nullable<TStruct> omission under WhenWritingNull and WhenWritingDefault (while non-nullable struct keeps existing WhenWritingDefault contract)
        var nullableHost = new NullableStructHost { Optional = null, Present = new GeoPoint { X = 1, Y = 2 } };
        var omitNullOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
        string omitNullXml = S.Serialize(nullableHost, omitNullOpts);
        omitNullXml.ShouldBe("<NullableStructHost><Present><X>1</X><Y>2</Y></Present></NullableStructHost>");

        var omitDefaultOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        string omitDefaultXml = S.Serialize(nullableHost, omitDefaultOpts);
        omitDefaultXml.ShouldBe("<NullableStructHost><Present><X>1</X><Y>2</Y></Present></NullableStructHost>");

        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
            S.Serialize(new NonNullableStructHost { Required = new GeoPoint { X = 1, Y = 2 } }, omitDefaultOpts));
    }

    #endregion

    #region Readonly Record Structs & Closed Generic Structs

    [Test]
    public async Task ReadOnlyRecordStruct_And_ClosedGenericStructs_RoundTrip_SyncAndAsync()
    {
        var money = new MoneyAmount(19.95m, "USD");
        await AssertAllTransportsRoundTripAsync(money, "<MoneyAmount><Amount>19.95</Amount><Currency>USD</Currency></MoneyAmount>");

        // Nullable<MoneyAmount>
        MoneyAmount? someMoney = money;
        await AssertAllTransportsRoundTripAsync(someMoney, "<MoneyAmount><Amount>19.95</Amount><Currency>USD</Currency></MoneyAmount>");
        MoneyAmount? nilMoney = null;
        string nilMoneyXml = S.Serialize(nilMoney);
        S.Deserialize<MoneyAmount?>(nilMoneyXml).ShouldBeNull();
        (await DeserializeViaChunkedPipeAsync<MoneyAmount?>(Encoding.UTF8.GetBytes(nilMoneyXml))).ShouldBeNull();

        // Nested readonly record struct + collections + nullable property
        var invoice = new InvoiceLine(
            "SKU-01",
            new MoneyAmount(25.50m, "EUR"),
            null,
            [new MoneyAmount(1.25m, "EUR"), new MoneyAmount(2.75m, "EUR")]);
        InvoiceLine invoiceCopy = await RoundTripAllTransportsAsync(invoice);
        invoiceCopy.Sku.ShouldBe("SKU-01");
        invoiceCopy.UnitPrice.ShouldBe(invoice.UnitPrice);
        invoiceCopy.Discount.ShouldBeNull();
        invoiceCopy.Fees.ShouldBe(invoice.Fees);

        // Positional readonly record struct with [property: XmlAttribute] and [property: XmlText]
        var attrMoney = new CompactMoney("GBP", 42.5m);
        await AssertAllTransportsRoundTripAsync(attrMoney, "<CompactMoney currency=\"GBP\">42.5</CompactMoney>");

        // Default parameter values + RespectRequiredConstructorParameters
        var strictCtorOpts = new XmlSerializerOptions { RespectRequiredConstructorParameters = true };
        BoundedWindow defaultWin = S.Deserialize<BoundedWindow>("<BoundedWindow />", strictCtorOpts);
        defaultWin.ShouldBe(new BoundedWindow(0, 100));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<MoneyAmount>("<MoneyAmount><Amount>1</Amount></MoneyAmount>", strictCtorOpts));

        // Mutable record struct
        var coords = new MutableCoords(3, 4);
        await AssertAllTransportsRoundTripAsync(coords, "<MutableCoords><X>3</X><Y>4</Y></MutableCoords>");

        // Closed generic structs: Range<DateOnly>, Box<int>, and [XmlRoot]-annotated generic struct
        var range = new ValueRange<DateOnly>(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));
        await AssertAllTransportsRoundTripAsync(range, "<ValueRange_x0060_1><Min>2026-01-01</Min><Max>2026-12-31</Max></ValueRange_x0060_1>");

        var box = new ValueBox<int> { Value = 123 };
        await AssertAllTransportsRoundTripAsync(box, "<ValueBox_x0060_1><Value>123</Value></ValueBox_x0060_1>");

        var namedRange = new NamedRange<DateOnly>(new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 15));
        await AssertAllTransportsRoundTripAsync(namedRange, "<DateRange><Min>2026-03-01</Min><Max>2026-03-15</Max></DateRange>");
    }

    #endregion

    #region KeyValuePair, ValueTuple, and Tuple

    [Test]
    public async Task KeyValuePair_RoundTrips_Root_Nested_Nullable_Collections_And_NamingPolicy()
    {
        var kvp = new KeyValuePair<string, int>("answer", 42);
        await AssertAllTransportsRoundTripAsync(kvp, "<KeyValuePair><Key>answer</Key><Value>42</Value></KeyValuePair>");

        var nestedKvp = new KeyValuePair<string, NestedLeafModel>("leaf", new NestedLeafModel { Id = 7, Name = "oak" });
        KeyValuePair<string, NestedLeafModel> nestedCopy = await RoundTripAllTransportsAsync(nestedKvp);
        nestedCopy.Key.ShouldBe("leaf");
        nestedCopy.Value.Id.ShouldBe(7);
        nestedCopy.Value.Name.ShouldBe("oak");

        // Nullable KeyValuePair<string, int>?
        KeyValuePair<string, int>? someKvp = kvp;
        await AssertAllTransportsRoundTripAsync(someKvp, "<KeyValuePair><Key>answer</Key><Value>42</Value></KeyValuePair>");
        KeyValuePair<string, int>? nilKvp = null;
        string nilXml = S.Serialize(nilKvp);
        nilXml.ShouldContain("<KeyValuePair ",Shouldly.Case.Sensitive);
        S.Deserialize<KeyValuePair<string, int>?>(nilXml).ShouldBeNull();
        (await DeserializeViaChunkedPipeAsync<KeyValuePair<string, int>?>(Encoding.UTF8.GetBytes(nilXml))).ShouldBeNull();

        // Collection & property positions
        var host = new TupleAndPairHost
        {
            Pair = new KeyValuePair<string, int>("k", 9),
            OptionalPair = null,
            Pairs = [new KeyValuePair<string, int>("a", 1), new KeyValuePair<string, int>("b", 2)],
            Pair2 = (10, "ten"),
            OptionalTuple = (20, "twenty"),
            ValueTuples = [(1, "one"), (2, "two")],
            RefTuple = Tuple.Create(30, "thirty")
        };
        TupleAndPairHost hostCopy = await RoundTripAllTransportsAsync(host);
        hostCopy.Pair.ShouldBe(host.Pair);
        hostCopy.OptionalPair.ShouldBeNull();
        hostCopy.Pairs.ShouldBe(host.Pairs);
        hostCopy.Pair2.ShouldBe(host.Pair2);
        hostCopy.OptionalTuple.ShouldBe(host.OptionalTuple);
        hostCopy.ValueTuples.ShouldBe(host.ValueTuples);
        hostCopy.RefTuple.ShouldBe(host.RefTuple);

        // PropertyNamingPolicy
        var camelOpts = new XmlSerializerOptions { PropertyNamingPolicy = XmlNamingPolicy.CamelCase };
        string camelXml = S.Serialize(kvp, camelOpts);
        camelXml.ShouldBe("<KeyValuePair><key>answer</key><value>42</value></KeyValuePair>");
        S.Deserialize<KeyValuePair<string, int>>(camelXml, camelOpts).ShouldBe(kvp);
    }

    [Test]
    public async Task ValueTuple_RoundTrips_AllArities_Nested_Rest_Nullable_Arrays_And_Options()
    {
        // 0-arity ValueTuple
        await AssertAllTransportsRoundTripAsync(default(ValueTuple), "<ValueTuple />");

        // 1-tuple
        await AssertAllTransportsRoundTripAsync(ValueTuple.Create(42), "<ValueTuple><Item1>42</Item1></ValueTuple>");

        // 2-tuple
        await AssertAllTransportsRoundTripAsync((7, "seven"), "<ValueTuple><Item1>7</Item1><Item2>seven</Item2></ValueTuple>");

        // 4-tuple with DateOnly and nested reference model
        var quad = (1, "two", new DateOnly(2026, 6, 15), new NestedLeafModel { Id = 4, Name = "four" });
        var quadCopy = await RoundTripAllTransportsAsync(quad);
        quadCopy.Item1.ShouldBe(1);
        quadCopy.Item2.ShouldBe("two");
        quadCopy.Item3.ShouldBe(new DateOnly(2026, 6, 15));
        quadCopy.Item4.Id.ShouldBe(4);
        quadCopy.Item4.Name.ShouldBe("four");

        // 8-tuple and 9-tuple with Rest
        var oct = (1, 2, 3, 4, 5, 6, 7, 8);
        await AssertAllTransportsRoundTripAsync(oct,
            "<ValueTuple><Item1>1</Item1><Item2>2</Item2><Item3>3</Item3><Item4>4</Item4><Item5>5</Item5><Item6>6</Item6><Item7>7</Item7><Rest><Item1>8</Item1></Rest></ValueTuple>");

        var nonuple = (1, 2, 3, 4, 5, 6, 7, 8, "nine");
        var nonupleCopy = await RoundTripAllTransportsAsync(nonuple);
        nonupleCopy.ShouldBe(nonuple);

        // Nullable (int, string)?
        (int, string)? someVt = (5, "five");
        await AssertAllTransportsRoundTripAsync(someVt, "<ValueTuple><Item1>5</Item1><Item2>five</Item2></ValueTuple>");
        (int, string)? nilVt = null;
        string nilXml = S.Serialize(nilVt);
        nilXml.ShouldContain("<ValueTuple ",Shouldly.Case.Sensitive);
        S.Deserialize<(int, string)?>(nilXml).ShouldBeNull();
        (await DeserializeViaChunkedPipeAsync<(int, string)?>(Encoding.UTF8.GetBytes(nilXml))).ShouldBeNull();

        // ValueTuple<int, string>[] and Dictionary<string, (int, string)>
        ValueTuple<int, string>[] arr = [(1, "a"), (2, "b")];
        (await RoundTripAllTransportsAsync(arr)).ShouldBe(arr);

        var dict = new Dictionary<string, (int, string)>(StringComparer.Ordinal) { ["x"] = (1, "a"), ["y"] = (2, "b") };
        Dictionary<string, (int, string)> dictCopy = await RoundTripAllTransportsAsync(dict);
        dictCopy["x"].ShouldBe(dict["x"]);
        dictCopy["y"].ShouldBe(dict["y"]);

        // CamelCase naming policy + RespectRequiredConstructorParameters
        var camelOpts = new XmlSerializerOptions { PropertyNamingPolicy = XmlNamingPolicy.CamelCase };
        string camelXml = S.Serialize((3, "c"), camelOpts);
        camelXml.ShouldBe("<ValueTuple><item1>3</item1><item2>c</item2></ValueTuple>");
        S.Deserialize<(int, string)>(camelXml, camelOpts).ShouldBe((3, "c"));

        var reqCtorOpts = new XmlSerializerOptions { RespectRequiredConstructorParameters = true };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<(int, string)>("<ValueTuple><Item1>3</Item1></ValueTuple>", reqCtorOpts));
        S.Deserialize<(int, string?)>("<ValueTuple><Item1>3</Item1></ValueTuple>").ShouldBe((3, (string?)null));
    }

    [Test]
    public async Task Tuple_RoundTrips_AllArities_Nested_Rest_Null_And_Transports()
    {
        // 1-tuple
        await AssertAllTransportsRoundTripAsync(Tuple.Create(42), "<Tuple><Item1>42</Item1></Tuple>");

        // 2-tuple
        await AssertAllTransportsRoundTripAsync(Tuple.Create(7, "seven"), "<Tuple><Item1>7</Item1><Item2>seven</Item2></Tuple>");

        // 3-tuple with NestedLeafModel
        var triple = Tuple.Create(1, "two", new NestedLeafModel { Id = 3, Name = "three" });
        Tuple<int, string, NestedLeafModel> tripleCopy = await RoundTripAllTransportsAsync(triple);
        tripleCopy.Item1.ShouldBe(1);
        tripleCopy.Item2.ShouldBe("two");
        tripleCopy.Item3.Id.ShouldBe(3);
        tripleCopy.Item3.Name.ShouldBe("three");

        // 8-tuple with Rest
        var oct = Tuple.Create(1, 2, 3, 4, 5, 6, 7, 8);
        await AssertAllTransportsRoundTripAsync(oct,
            "<Tuple><Item1>1</Item1><Item2>2</Item2><Item3>3</Item3><Item4>4</Item4><Item5>5</Item5><Item6>6</Item6><Item7>7</Item7><Rest><Item1>8</Item1></Rest></Tuple>");

        // Null Tuple<int, string>
        Tuple<int, string>? nilTuple = null;
        string nilXml = S.Serialize(nilTuple);
        nilXml.ShouldContain("<Tuple ",Shouldly.Case.Sensitive);
        S.Deserialize<Tuple<int, string>?>(nilXml).ShouldBeNull();
        (await DeserializeViaChunkedPipeAsync<Tuple<int, string>?>(Encoding.UTF8.GetBytes(nilXml))).ShouldBeNull();
    }

    #endregion

    #region Capabilities, Security, and Error Cases

    [Test]
    public void Capabilities_CanSerialize_CanDeserialize_CanDeserializeAsync_Cover_Structs_Nullables_Pairs_Tuples_And_Rejections()
    {
        Type[] supported =
        [
            typeof(GeoPoint),
            typeof(GeoPoint?),
            typeof(MoneyAmount),
            typeof(MoneyAmount?),
            typeof(ValueRange<DateOnly>),
            typeof(ValueBox<int>),
            typeof(KeyValuePair<string, int>),
            typeof(KeyValuePair<string, int>?),
            typeof(ValueTuple),
            typeof(ValueTuple<int>),
            typeof(ValueTuple<int, string>),
            typeof(ValueTuple<int, string>?),
            typeof(ValueTuple<int, int, int, int, int, int, int, ValueTuple<int>>),
            typeof(Tuple<int>),
            typeof(Tuple<int, string>),
            typeof(Tuple<int, int, int, int, int, int, int, Tuple<int>>)
        ];

        foreach (Type t in supported)
        {
            S.CanSerialize(t).ShouldBeTrue($"CanSerialize failed for {t}");
            S.CanDeserialize(t).ShouldBeTrue($"CanDeserialize failed for {t}");
            S.CanDeserializeAsync(t).ShouldBeTrue($"CanDeserializeAsync failed for {t}");
        }

        // Declared nullable vs runtime non-nullable struct
        S.CanSerialize(typeof(GeoPoint?), typeof(GeoPoint)).ShouldBeTrue();
        S.CanSerialize(typeof(MoneyAmount?), typeof(MoneyAmount)).ShouldBeTrue();
        S.CanSerialize(typeof(KeyValuePair<string, int>?), typeof(KeyValuePair<string, int>)).ShouldBeTrue();
        S.CanSerialize(typeof((int, string)?), typeof((int, string))).ShouldBeTrue();

        // Rejected types: ref structs, special runtime value types, primitives (IntPtr/UIntPtr), open generics, ValueType, non-visible structs, object members
        Type[] unsupported =
        [
            typeof(MyRefStruct),
            typeof(Span<int>),
            typeof(ReadOnlySpan<char>),
            typeof(TypedReference),
            typeof(ArgIterator),
            typeof(RuntimeArgumentHandle),
            typeof(nint),
            typeof(nuint),
            typeof(void),
            typeof(ValueType),
            typeof(Nullable<>),
            typeof(KeyValuePair<,>),
            typeof(ValueTuple<,>),
            typeof(Tuple<,>),
            typeof(InternalHiddenStruct),
            typeof(PrivateHiddenStruct),
            typeof(OpaqueFieldOnlyStruct),
            typeof(RefLikePropertyStruct),
            typeof(Memory<int>),
            typeof(ReadOnlyMemory<char>),
            typeof(CancellationToken),
            typeof(ValueTask),
            typeof(ValueTask<int>),
            typeof(RuntimeTypeHandle),
            typeof(GCHandle),
            typeof(GCHandle<string>),
            typeof(WeakGCHandle<string>),
            typeof(PinnedGCHandle<string>),
            typeof(RefReturnPropertyStruct),
            typeof(StructWithAnyElement),
            typeof(StructWithAnyAttribute),
            typeof(ValueTuple<int, int, int, int, int, int, int, int>)
        ];

        foreach (Type t in unsupported)
        {
            S.CanSerialize(t).ShouldBeFalse($"CanSerialize should be false for {t}");
            S.CanDeserialize(t).ShouldBeFalse($"CanDeserialize should be false for {t}");
            S.CanDeserializeAsync(t).ShouldBeFalse($"CanDeserializeAsync should be false for {t}");
        }

        // Object members inside KVP/ValueTuple/Tuple still fail CanSerialize without object converter
        S.CanSerialize(typeof(KeyValuePair<string, object>)).ShouldBeFalse();
        S.CanSerialize(typeof(ValueTuple<int, object>)).ShouldBeFalse();
        S.CanSerialize(typeof(Tuple<int, object>)).ShouldBeFalse();
    }

    [Test]
    public async Task Security_And_Error_Cases_Enforce_Nil_RefStruct_Depth_Duplicates_Unmapped_And_References()
    {
        // 1. xsi:nil="true" on non-nullable struct / readonly record struct / KeyValuePair / ValueTuple rejected on sync + async
        string[] nonNullableNils =
        [
            $"<GeoPoint xmlns:i='{Xsi}' i:nil='true'/>",
            $"<MoneyAmount xmlns:i='{Xsi}' i:nil='true'/>",
            $"<KeyValuePair xmlns:i='{Xsi}' i:nil='true'/>",
            $"<ValueTuple xmlns:i='{Xsi}' i:nil='true'/>"
        ];
        Type[] nonNullableTypes = [typeof(GeoPoint), typeof(MoneyAmount), typeof(KeyValuePair<string, int>), typeof((int, string))];
        for (int i = 0; i < nonNullableTypes.Length; i++)
        {
            Type t = nonNullableTypes[i];
            string xml = nonNullableNils[i];
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, t));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(utf8.AsSpan(), t));
            using var ms = new MemoryStream(utf8);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync(ms, t).AsTask());
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => DeserializeViaChunkedPipeAsync(utf8, t));
        }

        // Null write for non-nullable struct rejected
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize((object?)null, typeof(GeoPoint)));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize((object?)null, typeof(MoneyAmount)));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize((object?)null, typeof((int, string))));

        // 2. ref struct and unsupported runtime value types rejected directly
        foreach (Type bad in new[]
        {
            typeof(MyRefStruct), typeof(Span<int>), typeof(ReadOnlySpan<char>),
            typeof(TypedReference), typeof(ArgIterator), typeof(RuntimeArgumentHandle),
            typeof(nint), typeof(nuint), typeof(ValueType), typeof(Nullable<>),
            typeof(InternalHiddenStruct), typeof(PrivateHiddenStruct),
            typeof(OpaqueFieldOnlyStruct), typeof(RefLikePropertyStruct),
            typeof(Memory<int>), typeof(ReadOnlyMemory<char>),
            typeof(CancellationToken), typeof(ValueTask), typeof(ValueTask<int>),
            typeof(RuntimeTypeHandle),
            typeof(GCHandle), typeof(GCHandle<string>), typeof(WeakGCHandle<string>), typeof(PinnedGCHandle<string>),
            typeof(RefReturnPropertyStruct),
            typeof(ValueTuple<int, int, int, int, int, int, int, int>)
        })
        {
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(bad));
        }
        // Wildcards on structs fail closed with InvalidOperationException (not unhandled MakeGenericMethod ArgumentException)
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(StructWithAnyElement)));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(StructWithAnyAttribute)));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(default(StructWithAnyElement)));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(default(StructWithAnyAttribute)));
        // Struct with ref-returning property fails directly with NotSupportedException
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(default(RefReturnPropertyStruct)));
        // Invalid 8-arity ValueTuple with non-ValueTuple TRest fails cleanly with NotSupportedException
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<ValueTuple<int, int, int, int, int, int, int, int>>(
            "<ValueTuple><Item1>1</Item1><Item2>2</Item2><Item3>3</Item3><Item4>4</Item4><Item5>5</Item5><Item6>6</Item6><Item7>7</Item7><Rest>8</Rest></ValueTuple>"));
        // Explicit private/internal parameterless struct constructors (IL/F#/VB metadata) are NOT bypassed via GetUninitializedObject
        Type privateParamlessType = DefineStructWithNonPublicParameterlessCtor("PrivateParameterlessStruct", MethodAttributes.Private, isInitOnly: false, markXmlConstructor: false);
        Type internalParamlessType = DefineStructWithNonPublicParameterlessCtor("InternalParameterlessStruct", MethodAttributes.Assembly, isInitOnly: false, markXmlConstructor: false);
        ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(privateParamlessType)!.CreateObject.ShouldBeNull();
        ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(internalParamlessType)!.CreateObject.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<PrivateParameterlessStruct><Value>5</Value></PrivateParameterlessStruct>", privateParamlessType));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<InternalParameterlessStruct><Value>5</Value></InternalParameterlessStruct>", internalParamlessType));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => DeserializeViaChunkedPipeAsync(Encoding.UTF8.GetBytes("<PrivateParameterlessStruct><Value>5</Value></PrivateParameterlessStruct>"), privateParamlessType));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => DeserializeViaChunkedPipeAsync(Encoding.UTF8.GetBytes("<InternalParameterlessStruct><Value>5</Value></InternalParameterlessStruct>"), internalParamlessType));
        // Init-only structs with private/internal parameterless ctors cannot bypass via implicit struct init or GetUninitializedObject
        Type privateInitType = DefineStructWithNonPublicParameterlessCtor("PrivateParameterlessInitStruct", MethodAttributes.Private, isInitOnly: true, markXmlConstructor: false);
        Type internalInitType = DefineStructWithNonPublicParameterlessCtor("InternalParameterlessInitStruct", MethodAttributes.Assembly, isInitOnly: true, markXmlConstructor: false);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(privateInitType));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(internalInitType));
        var preserveInitOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<PrivateParameterlessInitStruct><Value>5</Value></PrivateParameterlessInitStruct>", privateInitType, preserveInitOpts));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<InternalParameterlessInitStruct><Value>5</Value></InternalParameterlessInitStruct>", internalInitType, preserveInitOpts));
        // Explicit [XmlConstructor] on a private parameterless struct constructor continues to work
        Type markedPrivateType = DefineStructWithNonPublicParameterlessCtor("MarkedPrivateParameterlessStruct", MethodAttributes.Private, isInitOnly: false, markXmlConstructor: true);
        object markedSync = S.Deserialize("<MarkedPrivateParameterlessStruct><Value>12</Value></MarkedPrivateParameterlessStruct>", markedPrivateType)!;
        ((bool)markedPrivateType.GetProperty("Initialized")!.GetValue(markedSync)!).ShouldBeTrue();
        ((int)markedPrivateType.GetProperty("Value")!.GetValue(markedSync)!).ShouldBe(12);
        object markedAsync = (await DeserializeViaChunkedPipeAsync(
            Encoding.UTF8.GetBytes("<MarkedPrivateParameterlessStruct><Value>34</Value></MarkedPrivateParameterlessStruct>"), markedPrivateType))!;
        ((bool)markedPrivateType.GetProperty("Initialized")!.GetValue(markedAsync)!).ShouldBeTrue();
        ((int)markedPrivateType.GetProperty("Value")!.GetValue(markedAsync)!).ShouldBe(34);
        // Field-backed [XmlChoiceIdentifier] on a struct mutates the boxed struct in place (not a temporary copy)
        var choiceNum = new StructWithFieldChoiceIdentifier { Payload = 42, Kind = StructChoiceKind.Number };
        await AssertAllTransportsRoundTripAsync(choiceNum, "<StructWithFieldChoiceIdentifier><Number>42</Number></StructWithFieldChoiceIdentifier>");
        var choiceText = new StructWithFieldChoiceIdentifier { Payload = "hello", Kind = StructChoiceKind.Text };
        await AssertAllTransportsRoundTripAsync(choiceText, "<StructWithFieldChoiceIdentifier><Text>hello</Text></StructWithFieldChoiceIdentifier>");
        // Empty 0-field struct and explicitly [XmlRoot]-annotated struct are admitted
        await AssertAllTransportsRoundTripAsync(default(EmptyMarkerStruct), "<EmptyMarkerStruct />");
        S.Serialize(new AnnotatedEmptyStruct()).ShouldBe("<marker />");
        _ = S.Deserialize<AnnotatedEmptyStruct>("<marker />");
        // Struct with ref-like property fails directly with NotSupportedException (not TargetInvocationException)
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(default(RefLikePropertyStruct)));
        // Opaque field-only struct without [XmlIncludeMember] fails instead of silently dropping fields
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new OpaqueFieldOnlyStruct { Secret = 42 }));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<OpaqueFieldOnlyStruct>("<OpaqueFieldOnlyStruct />"));
        // Nullable<TStruct> is unwrapped by XmlSerializer, not directly a DTO contract
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(GeoPoint?)));

        // 3. MaxDepth enforced across nested structs and 8-tuples (sync + async)
        var shallowOpts = new XmlSerializerOptions { MaxDepth = 2 };
        const string deepOctXml = "<ValueTuple><Item1>1</Item1><Item2>2</Item2><Item3>3</Item3><Item4>4</Item4><Item5>5</Item5><Item6>6</Item6><Item7>7</Item7><Rest><Item1>8</Item1></Rest></ValueTuple>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<(int, int, int, int, int, int, int, int)>(deepOctXml, shallowOpts));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() =>
            DeserializeViaChunkedPipeAsync<(int, int, int, int, int, int, int, int)>(Encoding.UTF8.GetBytes(deepOctXml), shallowOpts));

        const string deepSegXml = "<LineSegment><Start><X>1</X><Y>2</Y></Start></LineSegment>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<LineSegment>(deepSegXml, shallowOpts));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() =>
            DeserializeViaChunkedPipeAsync<LineSegment>(Encoding.UTF8.GetBytes(deepSegXml), shallowOpts));

        // 4. Duplicate elements and duplicate attributes rejected (sync + async)
        string[] dupPayloads =
        [
            "<GeoPoint><X>1</X><X>2</X></GeoPoint>",
            "<MoneyAmount><Amount>1</Amount><Amount>2</Amount><Currency>USD</Currency></MoneyAmount>",
            "<KeyValuePair><Key>a</Key><Key>b</Key><Value>1</Value></KeyValuePair>",
            "<ValueTuple><Item1>1</Item1><Item1>2</Item1><Item2>a</Item2></ValueTuple>",
            "<Tuple><Item1>1</Item1><Item1>2</Item1><Item2>a</Item2></Tuple>",
            "<Tagged code='a' code='b'>body</Tagged>"
        ];
        Type[] dupTypes =
        [
            typeof(GeoPoint), typeof(MoneyAmount), typeof(KeyValuePair<string, int>),
            typeof((int, string)), typeof(Tuple<int, string>), typeof(TaggedTextStruct)
        ];
        for (int i = 0; i < dupTypes.Length; i++)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(dupPayloads[i]);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(dupPayloads[i], dupTypes[i]));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => DeserializeViaChunkedPipeAsync(utf8, dupTypes[i]));
        }

        // 5. UnmappedMemberHandling.Disallow rejects unknown elements & attributes (sync + async)
        var disallowOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        (Type Type, string Xml)[] unmappedCases =
        [
            (typeof(GeoPoint), "<GeoPoint extra='1'><X>1</X><Y>2</Y></GeoPoint>"),
            (typeof(GeoPoint), "<GeoPoint><X>1</X><Unknown>2</Unknown></GeoPoint>"),
            (typeof(MoneyAmount), "<MoneyAmount><Amount>1</Amount><Currency>USD</Currency><Extra>x</Extra></MoneyAmount>"),
            (typeof(KeyValuePair<string, int>), "<KeyValuePair><Key>a</Key><Value>1</Value><Extra>x</Extra></KeyValuePair>"),
            (typeof((int, string)), "<ValueTuple extra='1'><Item1>1</Item1><Item2>a</Item2></ValueTuple>"),
            (typeof((int, string)), "<ValueTuple><Item1>1</Item1><Item2>a</Item2><Item3>b</Item3></ValueTuple>"),
            (typeof(Tuple<int, string>), "<Tuple><Item1>1</Item1><Item2>a</Item2><Extra>b</Extra></Tuple>")
        ];
        foreach ((Type type, string xml) in unmappedCases)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, type, disallowOpts));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => DeserializeViaChunkedPipeAsync(utf8, type, disallowOpts));
        }

        // 6. PreserveObjectReferences emits NO z:id on structs, while preserving shared reference-type children inside structs/tuples
        var preserveOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        var sharedLeaf = new NestedLeafModel { Id = 55, Name = "shared" };
        var refHost = new StructWithSharedReferenceHost
        {
            PointA = new GeoPoint { X = 1, Y = 2 },
            PointB = new GeoPoint { X = 1, Y = 2 },
            MoneyA = new MoneyAmount(10m, "USD"),
            TupleWithShared = (sharedLeaf, sharedLeaf),
            PairWithShared = new KeyValuePair<string, NestedLeafModel>("k", sharedLeaf)
        };
        string refXml = S.Serialize(refHost, preserveOpts);
        XElement refRoot = XElement.Parse(refXml);
        XName zId = XName.Get("id", XmlReferenceHandler.ReferenceNamespace);
        XName zRef = XName.Get("ref", XmlReferenceHandler.ReferenceNamespace);

        refRoot.Element("PointA")!.Attribute(zId).ShouldBeNull();
        refRoot.Element("PointB")!.Attribute(zId).ShouldBeNull();
        refRoot.Element("MoneyA")!.Attribute(zId).ShouldBeNull();
        refRoot.Element("TupleWithShared")!.Attribute(zId).ShouldBeNull();
        refRoot.Element("PairWithShared")!.Attribute(zId).ShouldBeNull();

        StructWithSharedReferenceHost refCopy = S.Deserialize<StructWithSharedReferenceHost>(refXml, preserveOpts)!;
        refCopy.PointA.ShouldBe(refHost.PointA);
        refCopy.MoneyA.ShouldBe(refHost.MoneyA);
        refCopy.TupleWithShared.Item2.ShouldBeSameAs(refCopy.TupleWithShared.Item1);
        refCopy.PairWithShared.Value.ShouldBeSameAs(refCopy.TupleWithShared.Item1);
        refCopy.TupleWithShared.Item1.Id.ShouldBe(55);

        // And z:id on a struct element is rejected on read
        string badRefOnStruct = $"<GeoPoint xmlns:z='{XmlReferenceHandler.ReferenceNamespace}' z:id='1'><X>1</X><Y>2</Y></GeoPoint>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<GeoPoint>(badRefOnStruct, preserveOpts));
        refRoot.Element("PointB")!.Attribute(zRef).ShouldBeNull();
    }

    #endregion

    #region Transport Helpers

    private static async Task AssertAllTransportsRoundTripAsync<T>(T value, string expectedXml, XmlSerializerOptions? options = null)
    {
        string xml = S.Serialize(value, options);
        xml.ShouldBe(expectedXml);

        byte[] utf8 = S.SerializeToUtf8Bytes(value, options);
        Encoding.UTF8.GetString(utf8).ShouldBe(expectedXml);

        // Sync Stream write
        using (var outStream = new MemoryStream())
        {
            S.Serialize(outStream, value, options);
            Encoding.UTF8.GetString(outStream.ToArray()).ShouldBe(expectedXml);
        }

        // Async Stream write
        using (var asyncOutStream = new MemoryStream())
        {
            await S.SerializeAsync(asyncOutStream, value, options);
            Encoding.UTF8.GetString(asyncOutStream.ToArray()).ShouldBe(expectedXml);
        }

        // Async PipeWriter write
        var pipe = new Pipe();
        Task writeTask = S.SerializeAsync(pipe.Writer, value, options);
        await writeTask;
        await pipe.Writer.CompleteAsync();
        byte[] pipeBytes = await ReadAllPipeBytesAsync(pipe.Reader);
        Encoding.UTF8.GetString(pipeBytes).ShouldBe(expectedXml);

        // Sync string, char span, UTF-8 span, Stream read
        S.Deserialize<T>(xml, options).ShouldBe(value);
        S.Deserialize<T>(xml.AsSpan(), options).ShouldBe(value);
        S.Deserialize<T>(utf8.AsSpan(), options).ShouldBe(value);
        using (var inStream = new MemoryStream(utf8))
            S.Deserialize<T>(inStream, options).ShouldBe(value);

        // Async Stream read (MemoryStream + non-seekable Stream)
        using (var asyncInStream = new MemoryStream(utf8))
            (await S.DeserializeAsync<T>(asyncInStream, options)).ShouldBe(value);
        using (var nonSeekable = new NonSeekableReadStream(utf8))
            (await S.DeserializeAsync<T>(nonSeekable, options)).ShouldBe(value);

        // Async PipeReader read (chunked multi-segment to exercise StreamingDeserializer directly)
        (await DeserializeViaChunkedPipeAsync<T>(utf8, options)).ShouldBe(value);
    }

    private static async Task<T> RoundTripAllTransportsAsync<T>(T value, XmlSerializerOptions? options = null)
    {
        string xml = S.Serialize(value, options);
        byte[] utf8 = S.SerializeToUtf8Bytes(value, options);
        Encoding.UTF8.GetString(utf8).ShouldBe(xml);

        using (var asyncOut = new MemoryStream())
        {
            await S.SerializeAsync(asyncOut, value, options);
            Encoding.UTF8.GetString(asyncOut.ToArray()).ShouldBe(xml);
        }

        var outPipe = new Pipe();
        await S.SerializeAsync(outPipe.Writer, value, options);
        await outPipe.Writer.CompleteAsync();
        byte[] pipeBytes = await ReadAllPipeBytesAsync(outPipe.Reader);
        Encoding.UTF8.GetString(pipeBytes).ShouldBe(xml);

        T fromString = S.Deserialize<T>(xml, options)!;
        T fromUtf8 = S.Deserialize<T>(utf8.AsSpan(), options)!;
        using var asyncStream = new MemoryStream(utf8);
        T fromAsyncStream = (await S.DeserializeAsync<T>(asyncStream, options))!;
        T fromChunkedPipe = (await DeserializeViaChunkedPipeAsync<T>(utf8, options))!;

        S.Serialize(fromString, options).ShouldBe(xml);
        S.Serialize(fromUtf8, options).ShouldBe(xml);
        S.Serialize(fromAsyncStream, options).ShouldBe(xml);
        S.Serialize(fromChunkedPipe, options).ShouldBe(xml);
        return fromChunkedPipe;
    }

    private static async Task<T?> DeserializeViaChunkedPipeAsync<T>(byte[] utf8, XmlSerializerOptions? options = null)
    {
        var pipe = new Pipe();
        Task writerTask = Task.Run(async () =>
        {
            const int chunkSize = 7;
            for (int offset = 0; offset < utf8.Length; offset += chunkSize)
            {
                int count = Math.Min(chunkSize, utf8.Length - offset);
                await pipe.Writer.WriteAsync(utf8.AsMemory(offset, count));
            }
            await pipe.Writer.CompleteAsync();
        });

        try
        {
            return await S.DeserializeAsync<T>(pipe.Reader, options);
        }
        finally
        {
            await writerTask;
            await pipe.Reader.CompleteAsync();
        }
    }

    private static async Task<object?> DeserializeViaChunkedPipeAsync(byte[] utf8, Type returnType, XmlSerializerOptions? options = null)
    {
        var pipe = new Pipe();
        Task writerTask = Task.Run(async () =>
        {
            const int chunkSize = 7;
            for (int offset = 0; offset < utf8.Length; offset += chunkSize)
            {
                int count = Math.Min(chunkSize, utf8.Length - offset);
                await pipe.Writer.WriteAsync(utf8.AsMemory(offset, count));
            }
            await pipe.Writer.CompleteAsync();
        });

        try
        {
            return await S.DeserializeAsync(pipe.Reader, returnType, options);
        }
        finally
        {
            await writerTask;
            await pipe.Reader.CompleteAsync();
        }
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

    private sealed class NonSeekableReadStream(byte[] data) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int take = Math.Min(Math.Min(count, 11), data.Length - _pos);
            if (take <= 0) return 0;
            Array.Copy(data, _pos, buffer, offset, take);
            _pos += take;
            return take;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    #endregion

    #region Fixtures

    [StructLayout(LayoutKind.Auto)]
    public struct GeoPoint : IEquatable<GeoPoint>
    {
        public int X { get; set; }
        public int Y { get; set; }
        public bool Equals(GeoPoint other) => X == other.X && Y == other.Y;
        public override bool Equals(object? obj) => obj is GeoPoint other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y);
    }

    public struct ExplicitDefaultStruct
    {
        public ExplicitDefaultStruct()
        {
            X = 10;
            Tag = "seeded";
        }
        public int X { get; set; }
        public string? Tag { get; set; }
    }

    [XmlRoot("Tagged")]
    public struct TaggedTextStruct : IEquatable<TaggedTextStruct>
    {
        [XmlAttribute("code")] public string? Code { get; set; }
        [XmlText] public string? Body { get; set; }
        [XmlIgnore] public int Ignored => 999;
        public bool Equals(TaggedTextStruct other) =>
            string.Equals(Code, other.Code, StringComparison.Ordinal) &&
            string.Equals(Body, other.Body, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is TaggedTextStruct other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Code, Body);
    }

    public struct FieldBearingStruct : IEquatable<FieldBearingStruct>
    {
        public string? Label { get; set; }
        [XmlIncludeMember] public int Code;
        public bool Equals(FieldBearingStruct other) =>
            string.Equals(Label, other.Label, StringComparison.Ordinal) && Code == other.Code;
        public override bool Equals(object? obj) => obj is FieldBearingStruct other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Label, Code);
    }

    public struct EmptyUserStruct : IEquatable<EmptyUserStruct>
    {
        public bool Equals(EmptyUserStruct other) => true;
        public override bool Equals(object? obj) => obj is EmptyUserStruct;
        public override int GetHashCode() => 0;
    }

    public sealed class OuterStructHost
    {
        public struct InnerStruct : IEquatable<InnerStruct>
        {
            public int Id { get; set; }
            public string? Name { get; set; }
            public bool Equals(InnerStruct other) => Id == other.Id && string.Equals(Name, other.Name, StringComparison.Ordinal);
            public override bool Equals(object? obj) => obj is InnerStruct other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(Id, Name);
        }
    }

    public sealed class NestedLeafModel
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    public struct LineSegment
    {
        public GeoPoint Start { get; set; }
        public GeoPoint? End { get; set; }
        public NestedLeafModel? Metadata { get; set; }
        public List<string>? Labels { get; set; }
    }

    public sealed class StructCompositeEnvelope
    {
        public LineSegment Segment { get; set; }
        public LineSegment EmptyEndSegment { get; set; }
        public List<GeoPoint>? Points { get; set; }
        public List<GeoPoint?>? NullablePoints { get; set; }
        public Dictionary<string, GeoPoint>? PointMap { get; set; }
    }

    public struct InitOnlyUserStruct : IEquatable<InitOnlyUserStruct>
    {
        public int A { get; init; }
        public string? B { get; init; }
        public bool Equals(InitOnlyUserStruct other) => A == other.A && string.Equals(B, other.B, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is InitOnlyUserStruct other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(A, B);
    }

    [StructLayout(LayoutKind.Auto)]
    public readonly struct ReadOnlyInitStruct
    {
        public ReadOnlyInitStruct()
        {
            X = 11;
            Y = 99;
        }
        public int X { get; init; }
        public int Y { get; init; }
    }

    public struct CSharpRequiredStruct : IEquatable<CSharpRequiredStruct>
    {
        public required int Id { get; init; }
        public required string Name { get; set; }
        public bool Equals(CSharpRequiredStruct other) => Id == other.Id && string.Equals(Name, other.Name, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is CSharpRequiredStruct other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Id, Name);
    }

    public struct SetsRequiredStruct : IEquatable<SetsRequiredStruct>
    {
        [SetsRequiredMembers]
        public SetsRequiredStruct(int id, string name)
        {
            Id = id;
            Name = name;
        }
        public required int Id { get; init; }
        public required string Name { get; init; }
        public bool Equals(SetsRequiredStruct other) => Id == other.Id && string.Equals(Name, other.Name, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is SetsRequiredStruct other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Id, Name);
    }

    public struct XmlRequiredStruct : IEquatable<XmlRequiredStruct>
    {
        [XmlRequired] public string? Code { get; set; }
        public int Count { get; set; }
        public bool Equals(XmlRequiredStruct other) => string.Equals(Code, other.Code, StringComparison.Ordinal) && Count == other.Count;
        public override bool Equals(object? obj) => obj is XmlRequiredStruct other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Code, Count);
    }

    public struct PartialCtorStruct : IEquatable<PartialCtorStruct>
    {
        public PartialCtorStruct(int id)
        {
            Id = id;
            Extra = null;
        }
        public int Id { get; }
        public string? Extra { get; set; }
        public bool Equals(PartialCtorStruct other) => Id == other.Id && string.Equals(Extra, other.Extra, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is PartialCtorStruct other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Id, Extra);
    }

    public struct MultiCtorMarkedStruct : IEquatable<MultiCtorMarkedStruct>
    {
        public MultiCtorMarkedStruct(int a)
        {
            A = a;
            B = "fallback";
        }
        [XmlConstructor]
        public MultiCtorMarkedStruct(int a, string? b)
        {
            A = a;
            B = b;
        }
        public int A { get; }
        public string? B { get; }
        public bool Equals(MultiCtorMarkedStruct other) => A == other.A && string.Equals(B, other.B, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is MultiCtorMarkedStruct other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(A, B);
    }

    public struct DefaultAttrStruct
    {
        [DefaultValue(42)]
        public int Port { get; set; }
    }

    public sealed class NullableStructHost
    {
        public GeoPoint? Optional { get; set; }
        public GeoPoint? Present { get; set; }
    }

    public sealed class NonNullableStructHost
    {
        public GeoPoint Required { get; set; }
    }

    public readonly record struct MoneyAmount(decimal Amount, string Currency);
    [StructLayout(LayoutKind.Auto)]
    public readonly record struct BoundedWindow(int Min = 0, int Max = 100);
    public readonly record struct CompactMoney([property: XmlAttribute("currency")] string Currency, [property: XmlText] decimal Value);
    public readonly record struct InvoiceLine(string Sku, MoneyAmount UnitPrice, MoneyAmount? Discount, List<MoneyAmount> Fees);
    [StructLayout(LayoutKind.Auto)]
    public record struct MutableCoords(int X, int Y);
    public readonly record struct ValueRange<T>(T Min, T Max);

    public struct ValueBox<T> : IEquatable<ValueBox<T>>
    {
        public T Value { get; set; }
        public bool Equals(ValueBox<T> other) => EqualityComparer<T>.Default.Equals(Value, other.Value);
        public override bool Equals(object? obj) => obj is ValueBox<T> other && Equals(other);
        public override int GetHashCode() => Value is null ? 0 : EqualityComparer<T>.Default.GetHashCode(Value);
    }

    [XmlRoot("DateRange")]
    public readonly record struct NamedRange<T>(T Min, T Max);

    public sealed class TupleAndPairHost
    {
        public KeyValuePair<string, int> Pair { get; set; }
        public KeyValuePair<string, int>? OptionalPair { get; set; }
        public List<KeyValuePair<string, int>>? Pairs { get; set; }
        public (int, string) Pair2 { get; set; }
        public (int, string)? OptionalTuple { get; set; }
        public (int, string)[]? ValueTuples { get; set; }
        public Tuple<int, string>? RefTuple { get; set; }
    }

    public sealed class StructWithSharedReferenceHost
    {
        public GeoPoint PointA { get; set; }
        public GeoPoint PointB { get; set; }
        public MoneyAmount MoneyA { get; set; }
        public (NestedLeafModel, NestedLeafModel) TupleWithShared { get; set; }
        public KeyValuePair<string, NestedLeafModel> PairWithShared { get; set; }
    }

    public ref struct MyRefStruct
    {
        public int X { get; set; }
    }

    internal struct InternalHiddenStruct
    {
        public int X { get; set; }
    }

    private struct PrivateHiddenStruct
    {
        public int X { get; set; }
    }

    public struct OpaqueFieldOnlyStruct
    {
        public int Secret;
    }

    public struct RefLikePropertyStruct
    {
        public ReadOnlySpan<char> Slice => ReadOnlySpan<char>.Empty;
    }

    public struct EmptyMarkerStruct
    {
    }

    [XmlRoot("marker")]
    public struct AnnotatedEmptyStruct
    {
        private readonly int _unused;
        public AnnotatedEmptyStruct(int unused) => _unused = unused;
    }

    public enum StructChoiceKind
    {
        None,
        Number,
        Text
    }

    public struct StructWithFieldChoiceIdentifier : IEquatable<StructWithFieldChoiceIdentifier>
    {
        [XmlElement("Number", typeof(int))]
        [XmlElement("Text", typeof(string))]
        [XmlChoiceIdentifier(nameof(Kind))]
        public object? Payload { get; set; }

        [XmlIgnore]
        public StructChoiceKind Kind;

        public bool Equals(StructWithFieldChoiceIdentifier other) =>
            Kind == other.Kind && Equals(Payload, other.Payload);

        public override bool Equals(object? obj) => obj is StructWithFieldChoiceIdentifier other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Kind, Payload);
    }

    public struct StructWithAnyElement
    {
        [XmlAnyElement]
        public List<CoreXml.Nodes.XmlElementNode>? Extras { get; set; }
    }

    public struct StructWithAnyAttribute
    {
        [XmlAnyAttribute]
        public List<CoreXml.Nodes.XmlAttributeNode>? ExtraAttrs { get; set; }
    }

    public struct RefReturnPropertyStruct
    {
        private static int s_value;
        public ref int Value => ref s_value;
    }

    private static Type DefineStructWithNonPublicParameterlessCtor(
        string name,
        MethodAttributes ctorVisibility,
        bool isInitOnly,
        bool markXmlConstructor)
    {
        AssemblyBuilder asm = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("DynamicStructCtor_" + name),
            AssemblyBuilderAccess.Run);
        ModuleBuilder mod = asm.DefineDynamicModule("Main");
        TypeBuilder tb = mod.DefineType(
            name,
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout | TypeAttributes.BeforeFieldInit,
            typeof(ValueType));

        FieldBuilder valueField = tb.DefineField("_value", typeof(int), FieldAttributes.Private);
        FieldBuilder? initField = markXmlConstructor ? tb.DefineField("_initialized", typeof(bool), FieldAttributes.Private) : null;

        ConstructorBuilder cb = tb.DefineConstructor(
            ctorVisibility | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            CallingConventions.Standard,
            Type.EmptyTypes);
        if (markXmlConstructor)
            cb.SetCustomAttribute(new CustomAttributeBuilder(typeof(XmlConstructorAttribute).GetConstructor(Type.EmptyTypes)!, []));
        ILGenerator ctorIl = cb.GetILGenerator();
        ctorIl.Emit(OpCodes.Ldarg_0);
        ctorIl.Emit(OpCodes.Ldc_I4, 99);
        ctorIl.Emit(OpCodes.Stfld, valueField);
        if (initField is not null)
        {
            ctorIl.Emit(OpCodes.Ldarg_0);
            ctorIl.Emit(OpCodes.Ldc_I4_1);
            ctorIl.Emit(OpCodes.Stfld, initField);
        }
        ctorIl.Emit(OpCodes.Ret);

        PropertyBuilder prop = tb.DefineProperty("Value", PropertyAttributes.None, typeof(int), null);
        MethodBuilder getter = tb.DefineMethod(
            "get_Value",
            MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName,
            typeof(int),
            Type.EmptyTypes);
        ILGenerator getIl = getter.GetILGenerator();
        getIl.Emit(OpCodes.Ldarg_0);
        getIl.Emit(OpCodes.Ldfld, valueField);
        getIl.Emit(OpCodes.Ret);
        prop.SetGetMethod(getter);

        MethodBuilder setter = tb.DefineMethod(
            "set_Value",
            MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName,
            CallingConventions.HasThis,
            typeof(void),
            isInitOnly ? [typeof(IsExternalInit)] : null,
            null,
            [typeof(int)],
            null,
            null);
        ILGenerator setIl = setter.GetILGenerator();
        setIl.Emit(OpCodes.Ldarg_0);
        setIl.Emit(OpCodes.Ldarg_1);
        setIl.Emit(OpCodes.Stfld, valueField);
        setIl.Emit(OpCodes.Ret);
        prop.SetSetMethod(setter);

        if (initField is not null)
        {
            PropertyBuilder initProp = tb.DefineProperty("Initialized", PropertyAttributes.None, typeof(bool), null);
            initProp.SetCustomAttribute(new CustomAttributeBuilder(typeof(XmlIgnoreAttribute).GetConstructor(Type.EmptyTypes)!, []));
            MethodBuilder initGetter = tb.DefineMethod(
                "get_Initialized",
                MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName,
                typeof(bool),
                Type.EmptyTypes);
            ILGenerator initGetIl = initGetter.GetILGenerator();
            initGetIl.Emit(OpCodes.Ldarg_0);
            initGetIl.Emit(OpCodes.Ldfld, initField);
            initGetIl.Emit(OpCodes.Ret);
            initProp.SetGetMethod(initGetter);
        }

        return tb.CreateType()!;
    }

    #endregion
}
