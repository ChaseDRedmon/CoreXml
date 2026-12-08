using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public class AttrItem
{
    [XmlAttribute("Id")] public string Id { get; set; } = string.Empty;
    [XmlAttribute("Count")] public int Count { get; set; }
    public string Name { get; set; } = string.Empty;
}

public class AttrOrder
{
    [XmlAttribute("Code")] public string Code { get; set; } = string.Empty;
    [XmlAttribute("OptionalCode")] public string? OptionalCode { get; set; }
    public int Quantity { get; set; }
    public AttrItem? Item { get; set; }
    public List<AttrItem> Items { get; set; } = new();
}

[XmlSerializable(typeof(AttrOrder))]
public partial class AttrContext : XmlSerializerContext;

// Nullable-member shapes for the quoted-namespace-trap and genuine-nil cases (issue #358).
public class FalseNilLeaf
{
    [XmlAttribute("note")] public string Note { get; set; } = "";
    [XmlElement("Text")] public string? Text { get; set; }
}

public class FalseNilModel
{
    [XmlElement("First")] public FalseNilLeaf? First { get; set; }
}

[XmlSerializable(typeof(FalseNilModel))]
public partial class FalseNilContext : XmlSerializerContext;

public sealed class FastPathAttributeTests
{
    private static readonly XmlSerializerOptions Options = new();
    private static readonly AttrContext Context = new();
    private static readonly FalseNilContext NilCtx = new();
    private static readonly NsContext NsCtx = new();

    private static AttrOrder CreateOrder() => new AttrOrder
    {
        Code = "ORD & 1",
        OptionalCode = null,
        Quantity = 5,
        Item = new AttrItem { Id = "a<b", Count = 3, Name = "W & D" },
        Items =
        {
            new AttrItem { Id = "i1", Count = 1, Name = "A" },
            new AttrItem { Id = "i2", Count = 2, Name = "B" },
        },
    };

    [Fact]
    public void Serialize_IsByteIdenticalToReflection()
    {
        var order = CreateOrder();
        byte[] fast = S.SerializeToUtf8Bytes(order, Context);
        byte[] reflection = S.SerializeToUtf8Bytes(order, Options);
        Assert.Equal(reflection, fast);
    }

    [Fact]
    public void Deserialize_MatchesReflection()
    {
        var order = CreateOrder();
        byte[] xml = S.SerializeToUtf8Bytes(order, Context);
        var fast = S.Deserialize<AttrOrder>(xml, Context)!;
        var reflection = S.Deserialize<AttrOrder>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Code, fast.Code);
        Assert.Equal(reflection.OptionalCode, fast.OptionalCode);
        Assert.Equal(reflection.Quantity, fast.Quantity);
        Assert.Equal(reflection.Item?.Id, fast.Item?.Id);
        Assert.Equal(reflection.Item?.Count, fast.Item?.Count);
        Assert.Equal(reflection.Item?.Name, fast.Item?.Name);
        Assert.Equal(reflection.Items.Count, fast.Items.Count);
        for (int i = 0; i < reflection.Items.Count; i++)
        {
            Assert.Equal(reflection.Items[i].Id, fast.Items[i].Id);
            Assert.Equal(reflection.Items[i].Count, fast.Items[i].Count);
            Assert.Equal(reflection.Items[i].Name, fast.Items[i].Name);
        }
    }

    [Fact]
    public void RoundTrip_PreservesValues()
    {
        var order = CreateOrder();
        var back = S.Deserialize<AttrOrder>(S.SerializeToUtf8Bytes(order, Context), Context)!;
        Assert.Equal(order.Code, back.Code);
        Assert.Null(back.OptionalCode);
        Assert.Equal(order.Quantity, back.Quantity);
        Assert.Equal(order.Item!.Id, back.Item!.Id);
        Assert.Equal(order.Item.Count, back.Item!.Count);
        Assert.Equal(order.Item.Name, back.Item!.Name);
        Assert.Equal(order.Items.Count, back.Items.Count);
        for (int i = 0; i < order.Items.Count; i++)
        {
            Assert.Equal(order.Items[i].Id, back.Items[i].Id);
            Assert.Equal(order.Items[i].Count, back.Items[i].Count);
            Assert.Equal(order.Items[i].Name, back.Items[i].Name);
        }
    }

    [Fact]
    public void DispatchAssertions_SupportedModelsUseFastPath()
    {
        var item = new AttrItem { Id = "i", Count = 1, Name = "n" };
        Assert.True(Context.TrySerialize(typeof(AttrItem), item, out var sb));
        Assert.True(Context.TryDeserialize(typeof(AttrItem), sb!, out var v));
        var back = (AttrItem)v!;
        Assert.Equal(item.Id, back.Id);
        Assert.Equal(item.Count, back.Count);
        Assert.Equal(item.Name, back.Name);
    }

    // Issue #358 rows below are each an oracle-probed line: the fast path and the reflection reader must agree.

    [Fact]
    public void WhitespaceAroundEquals_BindsValue_UsesFastPath()
    {
        // Oracle P1/P3/P17: XML allows 'S*' on both sides of '='; before #358 the value was silently lost (Id defaulted to "").
        byte[][] docs =
        [
            Encoding.UTF8.GetBytes("<AttrItem Id = \"abc\"><Name>n</Name></AttrItem>"),
            Encoding.UTF8.GetBytes("<AttrItem Id=\"abc\" ><Name>n</Name></AttrItem>"),
            Encoding.UTF8.GetBytes("<AttrItem Id   =   \"abc\"><Name>n</Name></AttrItem>"),
        ];
        foreach (var xml in docs)
        {
            Assert.True(Context.TryDeserialize(typeof(AttrItem), xml, out var v));
            var fast = (AttrItem)v!;
            Assert.Equal("abc", fast.Id);
            Assert.Equal("n", fast.Name);
            var reflection = S.Deserialize<AttrItem>(new MemoryStream(xml), Options)!;
            Assert.Equal(reflection.Id, fast.Id);
        }
    }

    [Fact]
    public void LiteralAttributeWhitespace_NormalizesToSpace_MatchesReflection()
    {
        // Oracle P5/P7/P9: literal tab, LF and CRLF in an attribute value normalize to one space each; CRLF folds to a single space.
        byte[][] docs =
        [
            Encoding.UTF8.GetBytes("<AttrItem Id=\"a\tb\"><Name>n</Name></AttrItem>"),
            Encoding.UTF8.GetBytes("<AttrItem Id=\"a\nb\"><Name>n</Name></AttrItem>"),
            Encoding.UTF8.GetBytes("<AttrItem Id=\"a\r\nb\"><Name>n</Name></AttrItem>"),
        ];
        foreach (var xml in docs)
        {
            Assert.True(Context.TryDeserialize(typeof(AttrItem), xml, out var v));
            var fast = (AttrItem)v!;
            Assert.Equal("a b", fast.Id);
            var reflection = S.Deserialize<AttrItem>(new MemoryStream(xml), Options)!;
            Assert.Equal(reflection.Id, fast.Id);
        }
        // Review follow-up: a lone CR and a value mixing literal whitespace with a reference normalize by the same rule.
        byte[][] more =
        [
            Encoding.UTF8.GetBytes("<AttrItem Id=\"a\rb\"><Name>n</Name></AttrItem>"),
            Encoding.UTF8.GetBytes("<AttrItem Id=\"a\t&#9;b\"><Name>n</Name></AttrItem>"),
        ];
        foreach (var xml in more)
        {
            Assert.True(Context.TryDeserialize(typeof(AttrItem), xml, out var v));
            var fast = (AttrItem)v!;
            var reflection = S.Deserialize<AttrItem>(new MemoryStream(xml), Options)!;
            Assert.Equal(reflection.Id, fast.Id);
        }
    }

    [Fact]
    public void CharacterReferencesInAttributeValue_AreNotNormalized()
    {
        // Oracle P6/P8: references decode after normalization, so a referenced tab or LF stays itself in both paths.
        byte[][] docs =
        [
            Encoding.UTF8.GetBytes("<AttrItem Id=\"a&#9;b\"><Name>n</Name></AttrItem>"),
            Encoding.UTF8.GetBytes("<AttrItem Id=\"a&#10;b\"><Name>n</Name></AttrItem>"),
        ];
        foreach (var xml in docs)
        {
            Assert.True(Context.TryDeserialize(typeof(AttrItem), xml, out var v));
            var fast = (AttrItem)v!;
            var reflection = S.Deserialize<AttrItem>(new MemoryStream(xml), Options)!;
            Assert.Equal(reflection.Id, fast.Id);
        }
    }

    [Fact]
    public void UnquotedAttributeValue_Declined()
    {
        // Oracle P15/P4: attribute values must be quoted; reflection throws "Quoted attribute value required".
        // Before #358 the fast path silently kept the member default instead of declining.
        byte[][] docs =
        [
            Encoding.UTF8.GetBytes("<AttrItem Id=x><Name>n</Name></AttrItem>"),
            Encoding.UTF8.GetBytes("<AttrItem Id=\"x\" Count = 7><Name>n</Name></AttrItem>"),
        ];
        foreach (var xml in docs)
        {
            Assert.False(Context.TryDeserialize(typeof(AttrItem), xml, out _));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<AttrItem>(new MemoryStream(xml), Options));
        }
    }

    [Fact]
    public void BareAttributeName_Declined()
    {
        // Oracle P16: a name without '=' is malformed; reflection throws "Expected '='".
        var xml = Encoding.UTF8.GetBytes("<AttrItem Id=\"x\" Bare><Name>n</Name></AttrItem>");
        Assert.False(Context.TryDeserialize(typeof(AttrItem), xml, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<AttrItem>(new MemoryStream(xml), Options));
    }

    [Fact]
    public void FalseNilFromQuotedNamespaceText_Declined()
    {
        // Oracle P12: 'xmlns:inst=...' inside a quoted value is not a declaration; the unbound inst:nil prefix makes the
        // document malformed (reflection throws "Undeclared namespace prefix"). Before #358 the fast path bound the trap
        // text as a prefix and materialized a false nil.
        var xml = Encoding.UTF8.GetBytes("<FalseNilModel><First note='x xmlns:inst=\"http://www.w3.org/2001/XMLSchema-instance\"' inst:nil=\"true\"/></FalseNilModel>");
        Assert.False(NilCtx.TryDeserialize(typeof(FalseNilModel), xml, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<FalseNilModel>(new MemoryStream(xml), Options));
    }

    [Fact]
    public void GenuineNilAndForwardReferencePrefix_StillRead()
    {
        // Oracle P20/P13 controls: a genuinely bound xsi:nil still reads as null, and a declaration later on the same tag
        // is legal XML (declarations apply to the whole start tag) — the validator must not regress either.
        var genuine = Encoding.UTF8.GetBytes("<FalseNilModel><First xmlns:inst=\"http://www.w3.org/2001/XMLSchema-instance\" inst:nil=\"true\"/></FalseNilModel>");
        Assert.True(NilCtx.TryDeserialize(typeof(FalseNilModel), genuine, out var v1));
        Assert.Null(((FalseNilModel)v1!).First);
        var forward = Encoding.UTF8.GetBytes("<FalseNilModel><First inst:nil=\"true\" xmlns:inst=\"http://www.w3.org/2001/XMLSchema-instance\"/></FalseNilModel>");
        Assert.True(NilCtx.TryDeserialize(typeof(FalseNilModel), forward, out var v2));
        Assert.Null(((FalseNilModel)v2!).First);
        foreach (var xml in new[] { genuine, forward })
        {
            var reflection = S.Deserialize<FalseNilModel>(new MemoryStream(xml), Options)!;
            Assert.Equal(reflection.First is null, ((FalseNilModel)(xml == genuine ? v1 : v2)!).First is null);
        }
    }

    [Fact]
    public void DeclaredPrefixes_UnusedOrUnmapped_KeepWorking()
    {
        // Oracle P18/P19 controls: a declared prefix (even bound to an attribute the model does not map) is legal and
        // must not trip the prefix validation.
        byte[][] docs =
        [
            Encoding.UTF8.GetBytes("<AttrItem xmlns:i=\"urn:i\" Id=\"abc\"><Name>n</Name></AttrItem>"),
            Encoding.UTF8.GetBytes("<AttrItem xmlns:i=\"urn:i\" i:note=\"x\" Id=\"abc\"><Name>n</Name></AttrItem>"),
        ];
        foreach (var xml in docs)
        {
            Assert.True(Context.TryDeserialize(typeof(AttrItem), xml, out var v));
            var fast = (AttrItem)v!;
            Assert.Equal("abc", fast.Id);
            var reflection = S.Deserialize<AttrItem>(new MemoryStream(xml), Options)!;
            Assert.Equal(reflection.Id, fast.Id);
        }
    }

    [Fact]
    public void QuotedDefaultNamespaceTextInsideValue_IsNotADeclaration()
    {
        // Review regression (P1): 'xmlns = "uri"' inside another attribute's quoted value must not fabricate a default
        // namespace. With the fabricated binding the nested Inner element passed its mapped-namespace check and the fast
        // path materialized values reflection leaves unmapped; the token walk now skips whole values, so Inner stays
        // unmatched, the fast path declines, and both paths agree on a null Inner.
        var xml = Encoding.UTF8.GetBytes("<NsAttrModel RootAttr='x xmlns = \"http://example.com\"'><Inner><B xmlns=\"\">b</B></Inner></NsAttrModel>");
        Assert.False(NsCtx.TryDeserialize(typeof(NsAttrModel), xml, out _));
        var fast = S.Deserialize<NsAttrModel>(xml, NsCtx)!;
        var reflection = S.Deserialize<NsAttrModel>(new MemoryStream(xml), Options)!;
        Assert.Null(reflection.Inner);
        Assert.Equal(reflection.Inner is null, fast.Inner is null);
    }
}
