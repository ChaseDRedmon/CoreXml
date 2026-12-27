using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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

    [Test]
    public void Serialize_IsByteIdenticalToReflection()
    {
        var order = CreateOrder();
        byte[] fast = S.SerializeToUtf8Bytes(order, Context);
        byte[] reflection = S.SerializeToUtf8Bytes(order, Options);
        fast.ShouldBe(reflection);
    }

    [Test]
    public void Deserialize_MatchesReflection()
    {
        var order = CreateOrder();
        byte[] xml = S.SerializeToUtf8Bytes(order, Context);
        var fast = S.Deserialize<AttrOrder>(xml, Context)!;
        var reflection = S.Deserialize<AttrOrder>(new MemoryStream(xml), Options)!;
        fast.Code.ShouldBe(reflection.Code);
        fast.OptionalCode.ShouldBe(reflection.OptionalCode);
        fast.Quantity.ShouldBe(reflection.Quantity);
        (fast.Item?.Id).ShouldBe(reflection.Item?.Id);
        (fast.Item?.Count).ShouldBe(reflection.Item?.Count);
        (fast.Item?.Name).ShouldBe(reflection.Item?.Name);
        fast.Items.Count.ShouldBe(reflection.Items.Count);
        for (int i = 0; i < reflection.Items.Count; i++)
        {
            fast.Items[i].Id.ShouldBe(reflection.Items[i].Id);
            fast.Items[i].Count.ShouldBe(reflection.Items[i].Count);
            fast.Items[i].Name.ShouldBe(reflection.Items[i].Name);
        }
    }

    [Test]
    public void RoundTrip_PreservesValues()
    {
        var order = CreateOrder();
        var back = S.Deserialize<AttrOrder>(S.SerializeToUtf8Bytes(order, Context), Context)!;
        back.Code.ShouldBe(order.Code);
        back.OptionalCode.ShouldBeNull();
        back.Quantity.ShouldBe(order.Quantity);
        back.Item!.Id.ShouldBe(order.Item!.Id);
        back.Item!.Count.ShouldBe(order.Item.Count);
        back.Item!.Name.ShouldBe(order.Item.Name);
        back.Items.Count.ShouldBe(order.Items.Count);
        for (int i = 0; i < order.Items.Count; i++)
        {
            back.Items[i].Id.ShouldBe(order.Items[i].Id);
            back.Items[i].Count.ShouldBe(order.Items[i].Count);
            back.Items[i].Name.ShouldBe(order.Items[i].Name);
        }
    }

    [Test]
    public void DispatchAssertions_SupportedModelsUseFastPath()
    {
        var item = new AttrItem { Id = "i", Count = 1, Name = "n" };
        Context.TrySerialize(typeof(AttrItem), item, out var sb).ShouldBeTrue();
        Context.TryDeserialize(typeof(AttrItem), sb!, out var v).ShouldBeTrue();
        var back = (AttrItem)v!;
        back.Id.ShouldBe(item.Id);
        back.Count.ShouldBe(item.Count);
        back.Name.ShouldBe(item.Name);
    }

    // Issue #358 rows below are each an oracle-probed line: the fast path and the reflection reader must agree.

    [Test]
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
            Context.TryDeserialize(typeof(AttrItem), xml, out var v).ShouldBeTrue();
            var fast = (AttrItem)v!;
            fast.Id.ShouldBe("abc");
            fast.Name.ShouldBe("n");
            var reflection = S.Deserialize<AttrItem>(new MemoryStream(xml), Options)!;
            fast.Id.ShouldBe(reflection.Id);
        }
    }

    [Test]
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
            Context.TryDeserialize(typeof(AttrItem), xml, out var v).ShouldBeTrue();
            var fast = (AttrItem)v!;
            fast.Id.ShouldBe("a b");
            var reflection = S.Deserialize<AttrItem>(new MemoryStream(xml), Options)!;
            fast.Id.ShouldBe(reflection.Id);
        }
        // Review follow-up: a lone CR and a value mixing literal whitespace with a reference normalize by the same rule.
        byte[][] more =
        [
            Encoding.UTF8.GetBytes("<AttrItem Id=\"a\rb\"><Name>n</Name></AttrItem>"),
            Encoding.UTF8.GetBytes("<AttrItem Id=\"a\t&#9;b\"><Name>n</Name></AttrItem>"),
        ];
        foreach (var xml in more)
        {
            Context.TryDeserialize(typeof(AttrItem), xml, out var v).ShouldBeTrue();
            var fast = (AttrItem)v!;
            var reflection = S.Deserialize<AttrItem>(new MemoryStream(xml), Options)!;
            fast.Id.ShouldBe(reflection.Id);
        }
    }

    [Test]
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
            Context.TryDeserialize(typeof(AttrItem), xml, out var v).ShouldBeTrue();
            var fast = (AttrItem)v!;
            var reflection = S.Deserialize<AttrItem>(new MemoryStream(xml), Options)!;
            fast.Id.ShouldBe(reflection.Id);
        }
    }

    [Test]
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
            Context.TryDeserialize(typeof(AttrItem), xml, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<AttrItem>(new MemoryStream(xml), Options));
        }
    }

    [Test]
    public void BareAttributeName_Declined()
    {
        // Oracle P16: a name without '=' is malformed; reflection throws "Expected '='".
        var xml = Encoding.UTF8.GetBytes("<AttrItem Id=\"x\" Bare><Name>n</Name></AttrItem>");
        Context.TryDeserialize(typeof(AttrItem), xml, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<AttrItem>(new MemoryStream(xml), Options));
    }

    [Test]
    public void FalseNilFromQuotedNamespaceText_Declined()
    {
        // Oracle P12: 'xmlns:inst=...' inside a quoted value is not a declaration; the unbound inst:nil prefix makes the
        // document malformed (reflection throws "Undeclared namespace prefix"). Before #358 the fast path bound the trap
        // text as a prefix and materialized a false nil.
        var xml = Encoding.UTF8.GetBytes("<FalseNilModel><First note='x xmlns:inst=\"http://www.w3.org/2001/XMLSchema-instance\"' inst:nil=\"true\"/></FalseNilModel>");
        NilCtx.TryDeserialize(typeof(FalseNilModel), xml, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FalseNilModel>(new MemoryStream(xml), Options));
    }

    [Test]
    public void GenuineNilAndForwardReferencePrefix_StillRead()
    {
        // Oracle P20/P13 controls: a genuinely bound xsi:nil still reads as null, and a declaration later on the same tag
        // is legal XML (declarations apply to the whole start tag) — the validator must not regress either.
        var genuine = Encoding.UTF8.GetBytes("<FalseNilModel><First xmlns:inst=\"http://www.w3.org/2001/XMLSchema-instance\" inst:nil=\"true\"/></FalseNilModel>");
        NilCtx.TryDeserialize(typeof(FalseNilModel), genuine, out var v1).ShouldBeTrue();
        ((FalseNilModel)v1!).First.ShouldBeNull();
        var forward = Encoding.UTF8.GetBytes("<FalseNilModel><First inst:nil=\"true\" xmlns:inst=\"http://www.w3.org/2001/XMLSchema-instance\"/></FalseNilModel>");
        NilCtx.TryDeserialize(typeof(FalseNilModel), forward, out var v2).ShouldBeTrue();
        ((FalseNilModel)v2!).First.ShouldBeNull();
        foreach (var xml in new[] { genuine, forward })
        {
            var reflection = S.Deserialize<FalseNilModel>(new MemoryStream(xml), Options)!;
            (((FalseNilModel)(xml == genuine ? v1 : v2)!).First is null).ShouldBe(reflection.First is null);
        }
    }

    [Test]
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
            Context.TryDeserialize(typeof(AttrItem), xml, out var v).ShouldBeTrue();
            var fast = (AttrItem)v!;
            fast.Id.ShouldBe("abc");
            var reflection = S.Deserialize<AttrItem>(new MemoryStream(xml), Options)!;
            fast.Id.ShouldBe(reflection.Id);
        }
    }

    [Test]
    public void QuotedDefaultNamespaceTextInsideValue_IsNotADeclaration()
    {
        // Review regression (P1): 'xmlns = "uri"' inside another attribute's quoted value must not fabricate a default
        // namespace. With the fabricated binding the nested Inner element passed its mapped-namespace check and the fast
        // path materialized values reflection leaves unmapped; the token walk skips whole values, so Inner stays
        // unmatched (and is skipped as an unknown element under #450), and both paths agree on a null Inner.
        var xml = Encoding.UTF8.GetBytes("<NsAttrModel RootAttr='x xmlns = \"http://example.com\"'><Inner><B xmlns=\"\">b</B></Inner></NsAttrModel>");
        NsCtx.TryDeserialize(typeof(NsAttrModel), xml, out var fastObj).ShouldBeTrue();
        var fast = fastObj.ShouldBeOfType<NsAttrModel>();
        var reflection = S.Deserialize<NsAttrModel>(new MemoryStream(xml), Options)!;
        reflection.Inner.ShouldBeNull();
        fast.Inner.ShouldBeNull();
    }
}
