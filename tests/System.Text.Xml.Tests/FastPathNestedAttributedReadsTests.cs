using System;
using System.Collections.Generic;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;
using SX = System.Text.Xml.Serialization;

namespace SystemTextXml.Tests;

// Issue #402: the generated read path accepted attribute-carrying tags only at a context root whose model
// declares attribute properties; nested-member and collection-item dispatch declined every attributed tag,
// so documents reflection reads successfully fell back to reflection. These facts pin the relaxed gates with
// the oracle rows from /var/tmp/stx-covwrite-probe02 (runs 6-10) plus the safety declines found while
// implementing: duplicate attributes, nil forms, and attributed self-closing shapes whose empty-pending path
// would silently drop attribute values.

public class RDAttrInner
{
    [SX.XmlAttribute("A")] public string A { get; set; } = "a";
    [SX.XmlElement("E")] public int E { get; set; }
}

public class RDPlainNested
{
    [SX.XmlElement("N")] public int N { get; set; }
}

public class RDOuter
{
    public RDAttrInner? At { get; set; }
    public List<RDAttrInner> Items { get; set; } = new();
    public RDPlainNested? Plain { get; set; }
}

public class RDTextAttr
{
    [SX.XmlText] public string T { get; set; } = "";
    [SX.XmlAttribute("A")] public string A { get; set; } = "d";
}

public class RDTextOuter
{
    public RDTextAttr? TA { get; set; }
}

public class RDReqAttrItem
{
    [SX.XmlAttribute("A"), SX.XmlRequired] public string A { get; set; } = "";
}

public class RDReqAttrOuter
{
    public List<RDReqAttrItem> Items { get; set; } = new();
}

[SX.XmlSerializable(typeof(RDReqAttrItem)), SX.XmlSerializable(typeof(RDReqAttrOuter)), SX.XmlSerializable(typeof(RDAttrInner)), SX.XmlSerializable(typeof(RDOuter)), SX.XmlSerializable(typeof(RDPlainNested))]
[SX.XmlSerializable(typeof(RDTextAttr)), SX.XmlSerializable(typeof(RDTextOuter))]
public partial class RDReadContext : XmlSerializerContext;

public class FastPathNestedAttributedReadsTests
{
    private static byte[] Utf(string s) => System.Text.Encoding.UTF8.GetBytes(s);

    private static RDReadContext Ctx() => new(new XmlSerializerOptions());

    [Fact]
    public void AttributedNestedOpenForm_Accepts_AndSkipsJunkAttribute()
    {
        // Oracle F1/F2: reflection reads the attributed nested member and skips the unknown attribute.
        var wire = Utf("<RDOuter><At A=\"x\" Z=\"junk\"><E>1</E></At><Items /></RDOuter>");
        var ctx = Ctx();
        Assert.True(ctx.TryDeserialize(typeof(RDOuter), wire, out var value));
        var doc = Assert.IsType<RDOuter>(value);
        Assert.NotNull(doc.At);
        Assert.Equal("x", doc.At!.A);
        Assert.Equal(1, doc.At.E);

        var reference = S.Deserialize(wire, typeof(RDOuter), new XmlSerializerOptions());
        var refDoc = Assert.IsType<RDOuter>(reference);
        Assert.Equal(refDoc.At!.A, doc.At.A);
        Assert.Equal(refDoc.At.E, doc.At.E);
    }

    [Fact]
    public void AttributedNestedEmptyOpenClose_Accepts_DefaultsMaterialized()
    {
        // Oracle F4/F5/D2: an empty open/close attributed child materializes defaults; absent attributes keep them.
        var wire = Utf("<RDOuter><At A=\"x\" E=\"9\"></At></RDOuter>");
        var ctx = Ctx();
        Assert.True(ctx.TryDeserialize(typeof(RDOuter), wire, out var value));
        var doc = Assert.IsType<RDOuter>(value);
        Assert.NotNull(doc.At);
        Assert.Equal("x", doc.At!.A);

        var reference = S.Deserialize(wire, typeof(RDOuter), new XmlSerializerOptions());
        var refDoc = Assert.IsType<RDOuter>(reference);
        Assert.Equal(refDoc.At!.E, doc.At.E);
    }

    [Fact]
    public void AttributedCollectionItem_OpenForm_Accepts()
    {
        // Oracle H3: open-form attributed items read their attributes; the item loop relaxes only for models
        // that declare attribute properties.
        var wire = Utf("<RDOuter><Items><Item A=\"y\" J=\"junk\"><E>2</E></Item><Item A=\"z\"><E>3</E></Item></Items></RDOuter>");
        var ctx = Ctx();
        Assert.True(ctx.TryDeserialize(typeof(RDOuter), wire, out var value));
        var doc = Assert.IsType<RDOuter>(value);
        Assert.Equal(2, doc.Items.Count);
        Assert.Equal("y", doc.Items[0].A);
        Assert.Equal(2, doc.Items[0].E);
        Assert.Equal("z", doc.Items[1].A);

        var reference = S.Deserialize(wire, typeof(RDOuter), new XmlSerializerOptions());
        var refDoc = Assert.IsType<RDOuter>(reference);
        Assert.Equal(refDoc.Items.Count, doc.Items.Count);
        for (int i = 0; i < doc.Items.Count; i++)
        {
            Assert.Equal(refDoc.Items[i].A, doc.Items[i].A);
            Assert.Equal(refDoc.Items[i].E, doc.Items[i].E);
        }
    }

    [Fact]
    public void TextAndAttributeNestedModel_Accepts()
    {
        // Oracle T1: a model with both [XmlText] and [XmlAttribute] members composes with the relaxed gate.
        var wire = Utf("<RDTextOuter><TA A=\"x\">hello</TA></RDTextOuter>");
        var ctx = Ctx();
        Assert.True(ctx.TryDeserialize(typeof(RDTextOuter), wire, out var value));
        var doc = Assert.IsType<RDTextOuter>(value);
        Assert.NotNull(doc.TA);
        Assert.Equal("x", doc.TA!.A);
        Assert.Equal("hello", doc.TA.T);

        var reference = S.Deserialize(wire, typeof(RDTextOuter), new XmlSerializerOptions());
        var refDoc = Assert.IsType<RDTextOuter>(reference);
        Assert.Equal(refDoc.TA!.T, doc.TA.T);
        Assert.Equal(refDoc.TA.A, doc.TA.A);
    }

    [Fact]
    public void DuplicateAttributes_Decline_ReflectionThrowsSameDocument()
    {
        // Oracle R2: reflection throws "Duplicate attribute name."; ValidateAttributeRegion's StructuralError
        // latch makes the relaxed gate decline instead of over-accepting the first value.
        var wire = Utf("<RDOuter><At A=\"x\" A=\"y\"><E>1</E></At></RDOuter>");
        Assert.False(Ctx().TryDeserialize(typeof(RDOuter), wire, out _));
        var ex = Xunit.Record.Exception(() => S.Deserialize(wire, typeof(RDOuter), new XmlSerializerOptions()));
        Assert.NotNull(ex);
        Assert.Contains("Duplicate attribute", ex!.Message);
    }

    [Fact]
    public void AttributedSelfClosing_Accepts_PreservesAttributeValues()
    {
        // #450: attributed self-closing nested members and collection items now read on the fast path through
        // Read{M}, preserving every attribute value identically to reflection.
        var nestedWire = Utf("<RDOuter><At A=\"z\"/></RDOuter>");
        Assert.True(Ctx().TryDeserialize(typeof(RDOuter), nestedWire, out var nestedFastObj));
        var nestedFast = Assert.IsType<RDOuter>(nestedFastObj);
        var nestedRef = Assert.IsType<RDOuter>(S.Deserialize(nestedWire, typeof(RDOuter), new XmlSerializerOptions()));
        Assert.Equal("z", nestedFast.At!.A);
        Assert.Equal(nestedRef.At!.A, nestedFast.At!.A);
        Assert.Equal(nestedRef.At!.E, nestedFast.At!.E);

        var itemWire = Utf("<RDOuter><Items><Item A=\"w\"/></Items></RDOuter>");
        Assert.True(Ctx().TryDeserialize(typeof(RDOuter), itemWire, out var itemFastObj));
        var itemFast = Assert.IsType<RDOuter>(itemFastObj);
        var itemRef = Assert.IsType<RDOuter>(S.Deserialize(itemWire, typeof(RDOuter), new XmlSerializerOptions()));
        Assert.Single(itemFast.Items);
        Assert.Equal("w", itemFast.Items[0].A);
        Assert.Equal(itemRef.Items[0].A, itemFast.Items[0].A);
        Assert.Equal(itemRef.Items[0].E, itemFast.Items[0].E);
    }

    [Fact]
    public void MalformedAttributeValues_Decline_NestedAndItem()
    {
        // Oracle S1/S2: a literal '<' in any attribute value is malformed; reflection throws
        // "'<' is not permitted in an attribute value." while the relaxed gates previously accepted
        // unknown values they never decoded. ValidateAttributeRegion now latches during the token walk.
        var nested = Utf("<RDOuter><At A=\"x\" Z=\"<\"></At></RDOuter>");
        Assert.False(Ctx().TryDeserialize(typeof(RDOuter), nested, out _));
        var nestedEx = Xunit.Record.Exception(() => S.Deserialize(nested, typeof(RDOuter), new XmlSerializerOptions()));
        Assert.NotNull(nestedEx);
        Assert.Contains("not permitted in an attribute value", nestedEx!.Message);

        var item = Utf("<RDOuter><Items><Item A=\"y\" Z=\"<\"><E>1</E></Item></Items></RDOuter>");
        Assert.False(Ctx().TryDeserialize(typeof(RDOuter), item, out _));
        var itemEx = Xunit.Record.Exception(() => S.Deserialize(item, typeof(RDOuter), new XmlSerializerOptions()));
        Assert.NotNull(itemEx);
        Assert.Contains("not permitted in an attribute value", itemEx!.Message);
    }

    [Fact]
    public void PrefixedAttributeDuplicates_Decline_SinglePrefixedStillAccepts()
    {
        // Oracle S3/S4: reflection rejects duplicate expanded names bound through different prefixes
        // ("Duplicate expanded attribute name."), which the lexical duplicate latch cannot see. Two or more
        // non-declaration prefixed attributes now decline; a single bound prefixed attribute keeps its
        // acceptance (the fallback reader ignores its unknown expanded name exactly as before).
        var dup = Utf("<RDOuter><At A=\"x\" xmlns:p=\"urn:u\" xmlns:q=\"urn:u\" p:z=\"1\" q:z=\"2\"></At></RDOuter>");
        Assert.False(Ctx().TryDeserialize(typeof(RDOuter), dup, out _));
        var ex = Xunit.Record.Exception(() => S.Deserialize(dup, typeof(RDOuter), new XmlSerializerOptions()));
        Assert.NotNull(ex);
        Assert.Contains("Duplicate expanded attribute name", ex!.Message);

        var single = Utf("<RDOuter><At A=\"x\" xmlns:p=\"urn:u\" p:z=\"1\"></At></RDOuter>");
        Assert.True(Ctx().TryDeserialize(typeof(RDOuter), single, out var value));
        var doc = Assert.IsType<RDOuter>(value);
        Assert.Equal("x", doc.At!.A);
        var refDoc = Assert.IsType<RDOuter>(S.Deserialize(single, typeof(RDOuter), new XmlSerializerOptions()));
        Assert.Equal(refDoc.At!.A, doc.At.A);
    }

    [Fact]
    public void AttributedItemModels_SelfClosingAttributeFree_Defaults_And_RequiredOpenForm_Accepts()
    {
        // Review coverage gaps: an attribute-FREE self-closing item of an attributed model still default-entries
        // (no attributes to lose), and a required-attribute item model accepts its open-form attributed tag.
        var freeWire = Utf("<RDOuter><Items><Item/><Item A=\"y\"><E>2</E></Item></Items></RDOuter>");
        Assert.True(Ctx().TryDeserialize(typeof(RDOuter), freeWire, out var freeValue));
        var freeDoc = Assert.IsType<RDOuter>(freeValue);
        Assert.Equal(2, freeDoc.Items.Count);
        Assert.Equal("a", freeDoc.Items[0].A); // the declared default, as reflection materializes it

        var reqCtx = new RDReadContext(new XmlSerializerOptions());
        var reqWire = Utf("<RDReqAttrOuter><Items><Item A=\"q\"></Item></Items></RDReqAttrOuter>");
        Assert.True(reqCtx.TryDeserialize(typeof(RDReqAttrOuter), reqWire, out var reqValue));
        var reqDoc = Assert.IsType<RDReqAttrOuter>(reqValue);
        Assert.Single(reqDoc.Items);
        Assert.Equal("q", reqDoc.Items[0].A);

        // The self-closing required-attribute item declines; reflection reports the missing member.
        var missWire = Utf("<RDReqAttrOuter><Items><Item/></Items></RDReqAttrOuter>");
        Assert.False(reqCtx.TryDeserialize(typeof(RDReqAttrOuter), missWire, out _));
        var reqEx = Xunit.Record.Exception(() => S.Deserialize(missWire, typeof(RDReqAttrOuter), new XmlSerializerOptions()));
        Assert.NotNull(reqEx);
        Assert.Contains("Required member", reqEx!.Message);
    }

    [Fact]
    public void NilForms_FullFormAccepts_AttributedNilItemDeclines()
    {
        // #450: full-form nil element on a nullable property now accepts on the fast path; attributed nil collection
        // items still decline so reflection decides their semantics.
        var fullForm = Utf("<RDOuter><At xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"></At></RDOuter>");
        Assert.True(Ctx().TryDeserialize(typeof(RDOuter), fullForm, out var fullFastObj));
        var fullFast = Assert.IsType<RDOuter>(fullFastObj);
        var nullDoc = Assert.IsType<RDOuter>(S.Deserialize(fullForm, typeof(RDOuter), new XmlSerializerOptions()));
        Assert.Null(fullFast.At);
        Assert.Null(nullDoc.At);

        var nilItem = Utf("<RDOuter><Items><Item A=\"a\" xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"/></Items></RDOuter>");
        Assert.False(Ctx().TryDeserialize(typeof(RDOuter), nilItem, out _));
    }

    [Fact]
    public void AttributelessNestedModel_KeepsDecliningAttributes_PolicyUnchanged()
    {
        // Oracle R1: the conservative posture for models WITHOUT attribute properties is unchanged (root-gate
        // symmetry); reflection accepts junk attributes there, a later policy decision may widen this.
        var wire = Utf("<RDOuter><Plain junk=\"v\"><N>1</N></Plain></RDOuter>");
        Assert.False(Ctx().TryDeserialize(typeof(RDOuter), wire, out _));
        var reference = S.Deserialize(wire, typeof(RDOuter), new XmlSerializerOptions());
        var refDoc = Assert.IsType<RDOuter>(reference);
        Assert.NotNull(refDoc.Plain);
        Assert.Equal(1, refDoc.Plain!.N);

        // The attribute-free control still reads on the fast path.
        var okWire = Utf("<RDOuter><Plain><N>1</N></Plain></RDOuter>");
        Assert.True(Ctx().TryDeserialize(typeof(RDOuter), okWire, out var okValue));
        Assert.IsType<RDOuter>(okValue);
    }
}