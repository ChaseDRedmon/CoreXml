using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public class ExpandedScalarWriteModel
{
    public long L { get; set; }
    public long? NL { get; set; }
    public float F { get; set; }
    public float? NF { get; set; }
    public decimal M { get; set; }
    public decimal? NM { get; set; }
    public DateTime Dt { get; set; }
    public DateTime? NDt { get; set; }
    public DateTimeOffset Dto { get; set; }
    public DateTimeOffset? NDto { get; set; }
    public TimeSpan Ts { get; set; }
    public TimeSpan? NTs { get; set; }
    public Guid G { get; set; }
    public Guid? NG { get; set; }
    public List<decimal> Decimals { get; set; } = new();
    public List<Guid> Guids { get; set; } = new();
}

public class ExpandedScalarAttrModel
{
    [XmlAttribute("L")] public long L { get; set; }
    [XmlAttribute("F")] public float F { get; set; }
    [XmlAttribute("M")] public decimal M { get; set; }
    [XmlAttribute("Dt")] public DateTime Dt { get; set; }
    [XmlAttribute("Dto")] public DateTimeOffset Dto { get; set; }
    [XmlAttribute("Ts")] public TimeSpan Ts { get; set; }
    [XmlAttribute("G")] public Guid G { get; set; }
    [XmlText] public decimal TextValue { get; set; }
}

public class ExpandedOrderLine
{
    public string Sku { get; set; } = "";
    public int Qty { get; set; }
    public decimal Price { get; set; }
}

public class ExpandedOrder
{
    public Guid Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public decimal Total { get; set; }
    public List<ExpandedOrderLine> Lines { get; set; } = new();
}

public class AttrSelfCloseChild
{
    [XmlAttribute("Code")] public string Code { get; set; } = "default";
    [XmlAttribute("Count")] public int Count { get; set; }
    public string? Note { get; set; }
}

public class AttrSelfCloseReqAttr
{
    [XmlAttribute("Code"), XmlRequired] public string? Code { get; set; }
    public int Value { get; set; }
}

public class AttrSelfCloseReqElem
{
    [XmlAttribute("Code")] public string Code { get; set; } = "d";
    [XmlRequired] public string? Body { get; set; }
}

public class AttrSelfCloseOuter
{
    public AttrSelfCloseChild? Child { get; set; }
    public AttrSelfCloseReqAttr? ReqAttr { get; set; }
    public AttrSelfCloseReqElem? ReqElem { get; set; }
    public List<AttrSelfCloseChild> Items { get; set; } = new();
    public int Tail { get; set; }
}

public class IgnoreFastModel
{
    private int _countGets;
    private string? _name;
    private int _count;

    [XmlIgnore] public int CountGets => _countGets;

    [XmlAttribute("Tag")] public string? Tag { get; set; }
    [XmlAttribute("Rank")] public int Rank { get; set; }
    [XmlElement("Name")] public string? Name { get => _name; set => _name = value; }
    [XmlElement("Count")] public int Count { get { _countGets++; return _count; } set => _count = value; }
    public bool Flag { get; set; }
    public long Big { get; set; }
    public float Flt { get; set; }
    public double Dbl { get; set; }
    public decimal Dec { get; set; }
    public DateTime Dt { get; set; }
    public DateTimeOffset Dto { get; set; }
    public TimeSpan Ts { get; set; }
    public Guid G { get; set; }
    public ExpandedOrderLine? Nested { get; set; }
    public List<int>? Numbers { get; set; }
}

public class IgnoreRequiredModel
{
    [XmlAttribute("ReqAttr"), XmlRequired] public string? ReqAttr { get; set; }
    [XmlElement("ReqElem"), XmlRequired] public string? ReqElem { get; set; }
    [XmlElement("ReqNum"), XmlRequired] public int ReqNum { get; set; }
    [XmlElement("OptElem")] public string? OptElem { get; set; }
    [XmlElement("OptNum")] public int OptNum { get; set; }
}

public class IgnoreNeverOverrideModel
{
    [XmlAttribute("KeepAttr"), XmlIgnore(Condition = XmlIgnoreCondition.Never)] public int KeepAttr { get; set; }
    [XmlAttribute("KeepOptAttr"), XmlIgnore(Condition = XmlIgnoreCondition.Never)] public string? KeepOptAttr { get; set; }
    [XmlElement("KeepNull"), XmlIgnore(Condition = XmlIgnoreCondition.Never)] public string? KeepNull { get; set; }
    [XmlElement("KeepZero"), XmlIgnore(Condition = XmlIgnoreCondition.Never)] public int KeepZero { get; set; }
    [XmlElement("NullableZero")] public int? NullableZero { get; set; }
    [XmlElement("NullableDecZero")] public decimal? NullableDecZero { get; set; }
    [XmlElement("DropNull")] public string? DropNull { get; set; }
    [XmlElement("DropZero")] public int DropZero { get; set; }
}

[XmlSerializable(typeof(ExpandedScalarWriteModel))]
[XmlSerializable(typeof(ExpandedScalarAttrModel))]
[XmlSerializable(typeof(ExpandedOrderLine))]
[XmlSerializable(typeof(ExpandedOrder))]
[XmlSerializable(typeof(AttrSelfCloseChild))]
[XmlSerializable(typeof(AttrSelfCloseReqAttr))]
[XmlSerializable(typeof(AttrSelfCloseReqElem))]
[XmlSerializable(typeof(AttrSelfCloseOuter))]
[XmlSerializable(typeof(IgnoreFastModel))]
[XmlSerializable(typeof(IgnoreRequiredModel))]
[XmlSerializable(typeof(IgnoreNeverOverrideModel))]
public partial class FastPath450Context : XmlSerializerContext;

public sealed class FastPathExpansion450Tests
{
    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);
    private static FastPath450Context Ctx(XmlSerializerOptions? options = null) =>
        options is null ? new FastPath450Context() : new FastPath450Context(options);

    // ---- 1. Expanded write scalar coverage ----

    [Fact]
    public void ExpandedWriteScalars_AllTypesAndEdgeValues_FastPathAndByteIdentical()
    {
        var guid = new Guid("12345678-9abc-def0-1234-56789abcdef0");
        ExpandedScalarWriteModel[] cases =
        [
            new()
            {
                L = long.MinValue, NL = long.MaxValue,
                F = -0f, NF = float.PositiveInfinity,
                M = new decimal(0, 0, 0, true, 2), // -0.00m
                NM = decimal.MaxValue,
                Dt = new DateTime(2026, 4, 15, 13, 45, 59, DateTimeKind.Utc).AddTicks(1),
                NDt = new DateTime(2026, 4, 15, 13, 45, 59, DateTimeKind.Unspecified).AddTicks(5_000_000),
                Dto = new DateTimeOffset(2026, 4, 15, 13, 45, 59, TimeSpan.Zero).AddTicks(1_234_500),
                NDto = new DateTimeOffset(2026, 4, 15, 13, 45, 59, TimeSpan.FromHours(-7)),
                Ts = TimeSpan.MinValue,
                NTs = TimeSpan.Zero,
                G = Guid.Empty,
                NG = guid,
                Decimals = [0m, 1.20m, -99.95m, decimal.MinValue],
                Guids = [Guid.Empty, guid],
            },
            new()
            {
                L = 0, NL = null,
                F = float.NegativeInfinity, NF = float.NaN,
                M = decimal.MinValue, NM = null,
                Dt = new DateTime(2026, 6, 1, 8, 0, 0, DateTimeKind.Local),
                NDt = null,
                Dto = new DateTimeOffset(2026, 6, 1, 8, 0, 0, new TimeSpan(5, 30, 0)),
                NDto = null,
                Ts = TimeSpan.MaxValue,
                NTs = new TimeSpan(-3, 0, 0, 0),
                G = guid,
                NG = null,
                Decimals = [],
                Guids = [],
            },
            new()
            {
                L = 42, NL = -42,
                F = 1.2345679f, NF = float.MinValue,
                M = 1234567890.012345m, NM = -0.0001m,
                Dt = DateTime.MinValue,
                NDt = DateTime.MaxValue,
                Dto = DateTimeOffset.MinValue,
                NDto = DateTimeOffset.MaxValue,
                Ts = new TimeSpan(2, 3, 4, 5, 670),
                NTs = TimeSpan.FromTicks(-1),
                G = guid,
                NG = Guid.Empty,
                Decimals = [1m],
                Guids = [guid],
            },
        ];

        foreach (var model in cases)
        {
            byte[] reflection = S.SerializeToUtf8Bytes(model, new XmlSerializerOptions());
            var ctx = Ctx();
            Assert.True(ctx.TrySerialize(typeof(ExpandedScalarWriteModel), model, out byte[]? fast));
            Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast!));

            // Round-trip on the fast read path as well.
            Assert.True(ctx.TryDeserialize(typeof(ExpandedScalarWriteModel), fast!, out object? readObj));
            var read = Assert.IsType<ExpandedScalarWriteModel>(readObj);
            Assert.Equal(model.L, read.L);
            Assert.Equal(model.NL, read.NL);
            Assert.Equal(model.M, read.M);
            Assert.Equal(model.NM, read.NM);
            Assert.Equal(model.Ts, read.Ts);
            Assert.Equal(model.NTs, read.NTs);
            Assert.Equal(model.G, read.G);
            Assert.Equal(model.NG, read.NG);
            Assert.Equal(model.Decimals, read.Decimals);
            Assert.Equal(model.Guids, read.Guids);
        }
    }

    [Fact]
    public void ExpandedWriteScalars_AttributesAndXmlText_FastPathAndByteIdentical()
    {
        var model = new ExpandedScalarAttrModel
        {
            L = 9876543210123L,
            F = 3.5f,
            M = 19.99m,
            Dt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            Dto = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)),
            Ts = TimeSpan.FromMinutes(90),
            G = new Guid("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            TextValue = -123.450m,
        };
        byte[] reflection = S.SerializeToUtf8Bytes(model, new XmlSerializerOptions());
        var ctx = Ctx();
        Assert.True(ctx.TrySerialize(typeof(ExpandedScalarAttrModel), model, out byte[]? fast));
        Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast!));
        Assert.True(ctx.TryDeserialize(typeof(ExpandedScalarAttrModel), fast!, out object? readObj));
        var read = Assert.IsType<ExpandedScalarAttrModel>(readObj);
        Assert.Equal(model.L, read.L);
        Assert.Equal(model.M, read.M);
        Assert.Equal(model.Ts, read.Ts);
        Assert.Equal(model.G, read.G);
        Assert.Equal(model.TextValue, read.TextValue);
    }

    [Fact]
    public void OrderLikeNestedModel_UsesFastWriteAndReadPaths_MatchesReflection()
    {
        var order = new ExpandedOrder
        {
            Id = new Guid("01020304-0506-0708-090a-0b0c0d0e0f10"),
            CreatedAt = new DateTime(2026, 3, 10, 12, 30, 0, DateTimeKind.Utc),
            Total = 149.95m,
            Lines =
            [
                new() { Sku = "SKU-1", Qty = 2, Price = 49.975m },
                new() { Sku = "SKU-2", Qty = 1, Price = 50.00m },
            ],
        };
        byte[] reflection = S.SerializeToUtf8Bytes(order, new XmlSerializerOptions());
        var ctx = Ctx();
        Assert.True(ctx.TrySerialize(typeof(ExpandedOrder), order, out byte[]? fast));
        Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast!));
        Assert.True(ctx.TryDeserialize(typeof(ExpandedOrder), fast!, out object? readObj));
        var read = Assert.IsType<ExpandedOrder>(readObj);
        Assert.Equal(order.Id, read.Id);
        Assert.Equal(order.CreatedAt, read.CreatedAt);
        Assert.Equal(order.Total, read.Total);
        Assert.Equal(2, read.Lines.Count);
        Assert.Equal(49.975m, read.Lines[0].Price);
    }

    // ---- 2a. Unknown child element skipping (U1-U7) ----

    [Theory]
    [InlineData("<ExpandedOrderLine><Extra/><Sku>A</Sku><Qty>2</Qty><Price>1.5</Price></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine><Extra a=\"1\" b='x&amp;y'/><Sku>A</Sku><Qty>2</Qty><Price>1.5</Price></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine><Sku>A</Sku><Extra>text &amp; &#65; <!-- c --><![CDATA[<not>a&tag;]]><?pi ok?></Extra><Qty>2</Qty><Price>1.5</Price></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine><Extra xmlns=\"urn:u\" xmlns:p=\"urn:p\"><p:Sub a=\"1\"><Inner>ok</Inner><Self/></p:Sub></Extra><Sku>A</Sku><Qty>2</Qty><Price>1.5</Price><Tail>ignored</Tail></ExpandedOrderLine>")]
    public void UnknownChildElements_U1ToU4_SkippedOnFastPath_MatchesReflection(string xml)
    {
        var bytes = Utf8(xml);
        Assert.True(Ctx().TryDeserialize(typeof(ExpandedOrderLine), bytes, out object? fastObj));
        var fast = Assert.IsType<ExpandedOrderLine>(fastObj);
        var reflection = S.Deserialize<ExpandedOrderLine>(new MemoryStream(bytes), new XmlSerializerOptions())!;
        Assert.Equal(reflection.Sku, fast.Sku);
        Assert.Equal(reflection.Qty, fast.Qty);
        Assert.Equal(reflection.Price, fast.Price);
    }

    [Theory]
    [InlineData("<ExpandedOrderLine><Extra><Sub></Wrong></Extra><Sku>A</Sku></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine><Extra>&bogus;</Extra><Sku>A</Sku></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine><Extra>bad ]]> text</Extra><Sku>A</Sku></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine><Extra><p:Sub/></Extra><Sku>A</Sku></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine><Extra><!-- bad -- comment --></Extra><Sku>A</Sku></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine><Extra><Sub a=\"<\"/></Extra><Sku>A</Sku></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine><Extra>&#0;</Extra><Sku>A</Sku></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine><1Bad/></ExpandedOrderLine>")]
    public void MalformedUnknownSubtree_U5ToU7_DeclinesAndReflectionThrows(string xml)
    {
        var bytes = Utf8(xml);
        Assert.False(Ctx().TryDeserialize(typeof(ExpandedOrderLine), bytes, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ExpandedOrderLine>(bytes, Ctx()));
    }

    [Fact]
    public void MalformedUnknownSubtree_IllegalBytesAndDeepNesting_DeclineAndReflectionThrows()
    {
        byte[] badCdata = Utf8("<ExpandedOrderLine><Extra><![CDATA[X]]></Extra><Sku>A</Sku></ExpandedOrderLine>");
        badCdata[Array.IndexOf(badCdata, (byte)'X')] = 0x01;
        Assert.False(Ctx().TryDeserialize(typeof(ExpandedOrderLine), badCdata, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ExpandedOrderLine>(badCdata, Ctx()));

        byte[] badUtf8 = Utf8("<ExpandedOrderLine><Extra>X</Extra><Sku>A</Sku></ExpandedOrderLine>");
        badUtf8[Array.IndexOf(badUtf8, (byte)'X')] = 0xFF;
        Assert.False(Ctx().TryDeserialize(typeof(ExpandedOrderLine), badUtf8, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ExpandedOrderLine>(badUtf8, Ctx()));

        var deep = new StringBuilder("<ExpandedOrderLine>");
        for (int i = 0; i < 66; i++) deep.Append("<E>");
        for (int i = 0; i < 66; i++) deep.Append("</E>");
        deep.Append("<Sku>A</Sku></ExpandedOrderLine>");
        byte[] deepBytes = Utf8(deep.ToString());
        Assert.False(Ctx().TryDeserialize(typeof(ExpandedOrderLine), deepBytes, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ExpandedOrderLine>(deepBytes, Ctx()));
    }

    [Fact]
    public void KnownPropertyWithUnsupportedAttribute_DeclinesInsteadOfSkipping()
    {
        var bytes = Utf8("<ExpandedOrderLine><Qty extra=\"1\">7</Qty><Sku>A</Sku></ExpandedOrderLine>");
        Assert.False(Ctx().TryDeserialize(typeof(ExpandedOrderLine), bytes, out _));
        var result = S.Deserialize<ExpandedOrderLine>(bytes, Ctx())!;
        Assert.Equal(7, result.Qty);
        Assert.Equal("A", result.Sku);
    }

    // ---- 2b. Legal xmlns:xml redefinition (X13) ----

    [Theory]
    [InlineData("<ExpandedOrderLine xmlns:xml=\"http://www.w3.org/XML/1998/namespace\"><Sku>A</Sku><Qty>3</Qty><Price>2</Price></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine xmlns:xml='http://www.w3.org/XML/1998/namespace'><Sku xmlns:xml=\"http://www.w3.org/XML/1998/namespace\">A</Sku><Qty>3</Qty><Price>2</Price></ExpandedOrderLine>")]
    public void LegalXmlNamespaceRedefinition_X13_AcceptsOnFastPath(string xml)
    {
        var bytes = Utf8(xml);
        Assert.True(Ctx().TryDeserialize(typeof(ExpandedOrderLine), bytes, out object? fastObj));
        var fast = Assert.IsType<ExpandedOrderLine>(fastObj);
        var reflection = S.Deserialize<ExpandedOrderLine>(new MemoryStream(bytes), new XmlSerializerOptions())!;
        Assert.Equal(reflection.Sku, fast.Sku);
        Assert.Equal(reflection.Qty, fast.Qty);
        Assert.Equal(reflection.Price, fast.Price);
    }

    [Theory]
    [InlineData("<ExpandedOrderLine xmlns:xml=\"http://example.com\"><Sku>A</Sku></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine xmlns:xml=\"\"><Sku>A</Sku></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine xmlns:xml=\" http://www.w3.org/XML/1998/namespace \"><Sku>A</Sku></ExpandedOrderLine>")]
    [InlineData("<ExpandedOrderLine xmlns:xml=\"http://www.w3.org/XML/1998/namespace\" xmlns:xml=\"http://www.w3.org/XML/1998/namespace\"><Sku>A</Sku></ExpandedOrderLine>")]
    public void InvalidXmlNamespaceRedefinition_StillDeclinesAndReflectionThrows(string xml)
    {
        var bytes = Utf8(xml);
        Assert.False(Ctx().TryDeserialize(typeof(ExpandedOrderLine), bytes, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ExpandedOrderLine>(bytes, Ctx()));
    }

    // ---- 2c. Non-self-closing xsi:nil="true" full form ----

    [Theory]
    [InlineData("<AttrSelfCloseOuter xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Child xsi:nil=\"true\"></Child><Tail>5</Tail></AttrSelfCloseOuter>")]
    [InlineData("<AttrSelfCloseOuter xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Child xsi:nil=\"true\">  \t\r\n  </Child><Tail>5</Tail></AttrSelfCloseOuter>")]
    [InlineData("<AttrSelfCloseOuter xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Child xsi:nil=\"1\"><!-- note --><?pi ok?></Child><Tail>5</Tail></AttrSelfCloseOuter>")]
    public void NonSelfClosingNilElement_ValidBody_AcceptsOnFastPath(string xml)
    {
        var bytes = Utf8(xml);
        Assert.True(Ctx().TryDeserialize(typeof(AttrSelfCloseOuter), bytes, out object? fastObj));
        var fast = Assert.IsType<AttrSelfCloseOuter>(fastObj);
        var reflection = S.Deserialize<AttrSelfCloseOuter>(new MemoryStream(bytes), new XmlSerializerOptions())!;
        Assert.Null(fast.Child);
        Assert.Null(reflection.Child);
        Assert.Equal(5, fast.Tail);
    }

    [Theory]
    [InlineData("<AttrSelfCloseOuter xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Child xsi:nil=\"true\">text</Child></AttrSelfCloseOuter>")]
    [InlineData("<AttrSelfCloseOuter xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Child xsi:nil=\"true\"><Note>x</Note></Child></AttrSelfCloseOuter>")]
    [InlineData("<AttrSelfCloseOuter xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Child xsi:nil=\"true\"><!-- -- --></Child></AttrSelfCloseOuter>")]
    [InlineData("<AttrSelfCloseOuter xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Child xsi:nil=\"true\"></Wrong></AttrSelfCloseOuter>")]
    public void NonSelfClosingNilElement_InvalidBody_DeclinesAndReflectionThrows(string xml)
    {
        var bytes = Utf8(xml);
        Assert.False(Ctx().TryDeserialize(typeof(AttrSelfCloseOuter), bytes, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<AttrSelfCloseOuter>(bytes, Ctx()));
    }

    // ---- 2d. Attributed self-closing elements (root, nested, collection item) ----

    [Fact]
    public void AttributedSelfClosing_RootNestedAndItems_AcceptsOnFastPath()
    {
        var rootBytes = Utf8("<AttrSelfCloseChild Code=\"R\" Count=\"4\" />");
        Assert.True(Ctx().TryDeserialize(typeof(AttrSelfCloseChild), rootBytes, out object? rootObj));
        var rootFast = Assert.IsType<AttrSelfCloseChild>(rootObj);
        var rootRef = S.Deserialize<AttrSelfCloseChild>(new MemoryStream(rootBytes), new XmlSerializerOptions())!;
        Assert.Equal(rootRef.Code, rootFast.Code);
        Assert.Equal(rootRef.Count, rootFast.Count);

        var outerBytes = Utf8("<AttrSelfCloseOuter><Child xmlns:p=\"urn:p\" Code=\"C\" Count=\"2\" /><ReqAttr Code=\"REQ\" /><Items><Item Code=\"I1\" Count=\"1\" /><Item Code=\"I2\" Count=\"2\" /></Items><Tail>9</Tail></AttrSelfCloseOuter>");
        Assert.True(Ctx().TryDeserialize(typeof(AttrSelfCloseOuter), outerBytes, out object? outerObj));
        var outerFast = Assert.IsType<AttrSelfCloseOuter>(outerObj);
        var outerRef = S.Deserialize<AttrSelfCloseOuter>(new MemoryStream(outerBytes), new XmlSerializerOptions())!;
        Assert.Equal(outerRef.Child!.Code, outerFast.Child!.Code);
        Assert.Equal(outerRef.Child.Count, outerFast.Child.Count);
        Assert.Equal("REQ", outerFast.ReqAttr!.Code);
        Assert.Equal(2, outerFast.Items.Count);
        Assert.Equal("I1", outerFast.Items[0].Code);
        Assert.Equal("I2", outerFast.Items[1].Code);
        Assert.Equal(9, outerFast.Tail);
    }

    [Fact]
    public void AttributedSelfClosing_MissingRequiredAttrOrElem_DeclinesAndReflectionThrows()
    {
        var missingReqAttrRoot = Utf8("<AttrSelfCloseReqAttr />");
        Assert.False(Ctx().TryDeserialize(typeof(AttrSelfCloseReqAttr), missingReqAttrRoot, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<AttrSelfCloseReqAttr>(missingReqAttrRoot, Ctx()));

        var missingReqElemRoot = Utf8("<AttrSelfCloseReqElem Code=\"ok\" />");
        Assert.False(Ctx().TryDeserialize(typeof(AttrSelfCloseReqElem), missingReqElemRoot, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<AttrSelfCloseReqElem>(missingReqElemRoot, Ctx()));

        var missingReqElemNested = Utf8("<AttrSelfCloseOuter><ReqElem Code=\"ok\" /></AttrSelfCloseOuter>");
        Assert.False(Ctx().TryDeserialize(typeof(AttrSelfCloseOuter), missingReqElemNested, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<AttrSelfCloseOuter>(missingReqElemNested, Ctx()));
    }

    // ---- 3. Ignore-condition fast-path activation ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IgnoreNullValues_And_WhenWritingNull_FastPathWriteAndRead_MatchReflection(bool writeIndented)
    {
        var emptyAll = new IgnoreFastModel { Tag = null, Name = null, Nested = null, Numbers = null };
        var partial = new IgnoreFastModel
        {
            Tag = "t", Rank = 0, Name = null, Count = 0, Flag = false,
            Nested = new ExpandedOrderLine { Sku = "S", Qty = 1, Price = 2m },
            Numbers = null,
        };

        foreach (var model in new[] { emptyAll, partial })
        {
            foreach (var makeOpts in new Func<XmlSerializerOptions>[]
                     {
                         () => new XmlSerializerOptions { IgnoreNullValues = true, WriteIndented = writeIndented },
                         () => new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull, WriteIndented = writeIndented },
                     })
            {
                byte[] reflection = S.SerializeToUtf8Bytes(model, makeOpts());
                var ctx = Ctx(makeOpts());
                Assert.True(ctx.TrySerialize(typeof(IgnoreFastModel), model, out byte[]? fast));
                Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast!));
                Assert.True(ctx.TryDeserialize(typeof(IgnoreFastModel), fast!, out _));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhenWritingDefault_FastPath_AllScalarDefaultsAndAllOmittedSelfClose_MatchReflection(bool writeIndented)
    {
        var allDefault = new IgnoreFastModel
        {
            Flt = -0f,
            Dbl = -0d,
            Dec = new decimal(0, 0, 0, true, 2), // -0.00m is default
        };
        var withNaN = new IgnoreFastModel
        {
            Flt = float.NaN,
            Dbl = double.NaN,
            Dec = 0.01m,
            Rank = 5,
            Count = 1,
            Flag = true,
            Big = 1,
            Dt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Dto = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            Ts = TimeSpan.FromSeconds(1),
            G = new Guid("11111111-1111-1111-1111-111111111111"),
        };

        foreach (var model in new[] { allDefault, withNaN })
        {
            byte[] reflection = S.SerializeToUtf8Bytes(model, new XmlSerializerOptions
            {
                DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
                WriteIndented = writeIndented,
            });
            var ctx = Ctx(new XmlSerializerOptions
            {
                DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
                WriteIndented = writeIndented,
            });
            Assert.True(ctx.TrySerialize(typeof(IgnoreFastModel), model, out byte[]? fast));
            Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast!));
            if (ReferenceEquals(model, allDefault))
                Assert.Equal("<IgnoreFastModel />", Encoding.UTF8.GetString(fast!));
        }

        // Getter-once verification under WhenWritingDefault: Count getter runs exactly once.
        var counterModel = new IgnoreFastModel { Count = 0 };
        var counterCtx = Ctx(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        Assert.True(counterCtx.TrySerialize(typeof(IgnoreFastModel), counterModel, out _));
        Assert.Equal(1, counterModel.CountGets);
    }

    [Fact]
    public void IgnoreConditions_RespectRequiredMembers_AndThrowOnNullRequiredAttribute()
    {
        var validRequired = new IgnoreRequiredModel
        {
            ReqAttr = "ok",
            ReqElem = null,
            ReqNum = 0,
            OptElem = null,
            OptNum = 0,
        };
        foreach (var makeOpts in new Func<XmlSerializerOptions>[]
                 {
                     () => new XmlSerializerOptions { IgnoreNullValues = true },
                     () => new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull },
                     () => new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault },
                 })
        {
            byte[] reflection = S.SerializeToUtf8Bytes(validRequired, makeOpts());
            var ctx = Ctx(makeOpts());
            Assert.True(ctx.TrySerialize(typeof(IgnoreRequiredModel), validRequired, out byte[]? fast));
            Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast!));
        }

        var nullReqAttr = new IgnoreRequiredModel { ReqAttr = null, ReqElem = "x" };
        var refEx = Assert.Throws<XmlProcessingException>(() => S.SerializeToUtf8Bytes(nullReqAttr, new XmlSerializerOptions()));
        var fastEx = Assert.Throws<XmlProcessingException>(() => Ctx().TrySerialize(typeof(IgnoreRequiredModel), nullReqAttr, out _));
        Assert.Equal(refEx.Message, fastEx.Message);
    }

    [Fact]
    public void IgnoreConditionNeverOverride_And_NullableZero_MatchReflectionOnFastPath()
    {
        var model = new IgnoreNeverOverrideModel
        {
            KeepAttr = 0,
            KeepOptAttr = null,
            KeepNull = null,
            KeepZero = 0,
            NullableZero = 0,
            NullableDecZero = 0m,
            DropNull = null,
            DropZero = 0,
        };
        foreach (var makeOpts in new Func<XmlSerializerOptions>[]
                 {
                     () => new XmlSerializerOptions { IgnoreNullValues = true },
                     () => new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull },
                     () => new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault },
                     () => new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault, WriteIndented = true },
                 })
        {
            byte[] reflection = S.SerializeToUtf8Bytes(model, makeOpts());
            var ctx = Ctx(makeOpts());
            Assert.True(ctx.TrySerialize(typeof(IgnoreNeverOverrideModel), model, out byte[]? fast));
            Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast!));
        }
    }

    [Fact]
    public void SelfClosingPrefixIsolation_TextDecline_And_SkipElementSelfClosingValidation()
    {
        // Attributed self-closing on an [XmlText] model still declines so [XmlText] semantics stay with reflection.
        var attrTextSelfClose = Utf8("<ExpandedScalarAttrModel L=\"1\" />");
        Assert.False(Ctx().TryDeserialize(typeof(ExpandedScalarAttrModel), attrTextSelfClose, out _));

        // Prefix declared on a skipped unknown sibling or self-closing attributed child must not leak to the next sibling.
        var skippedPrefixLeak = Utf8("<ExpandedOrderLine><Extra xmlns:p=\"urn:p\"/><p:Leak/><Sku>A</Sku></ExpandedOrderLine>");
        Assert.False(Ctx().TryDeserialize(typeof(ExpandedOrderLine), skippedPrefixLeak, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ExpandedOrderLine>(skippedPrefixLeak, Ctx()));

        var attrPrefixLeak = Utf8("<AttrSelfCloseOuter><Child xmlns:p=\"urn:p\" Code=\"C\"/><p:Leak/></AttrSelfCloseOuter>");
        Assert.False(Ctx().TryDeserialize(typeof(AttrSelfCloseOuter), attrPrefixLeak, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<AttrSelfCloseOuter>(attrPrefixLeak, Ctx()));

        // FastXmlReader.SkipElement() validates self-closing tag names just like TrySkipElement().
        foreach (var badDoc in new[] { "<Root><1bad/></Root>", "<Root><unbound:tag/></Root>" })
        {
            var r = new System.Text.Xml.Internal.FastXmlReader(Utf8(badDoc));
            r.SkipRootOpenTag();
            Assert.True(r.NextTag(out _));
            r.SkipElement();
            Assert.True(r.StructuralError, badDoc);
        }
    }
}
