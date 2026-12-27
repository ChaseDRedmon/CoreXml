using System;
using System.Collections.Generic;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using SX = CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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

    [Test]
    public void AttributedNestedOpenForm_Accepts_AndSkipsJunkAttribute()
    {
        // Oracle F1/F2: reflection reads the attributed nested member and skips the unknown attribute.
        var wire = Utf("<RDOuter><At A=\"x\" Z=\"junk\"><E>1</E></At><Items /></RDOuter>");
        var ctx = Ctx();
        ctx.TryDeserialize(typeof(RDOuter), wire, out var value).ShouldBeTrue();
        var doc = value.ShouldBeOfType<RDOuter>();
        doc.At.ShouldNotBeNull();
        doc.At!.A.ShouldBe("x");
        doc.At.E.ShouldBe(1);

        var reference = S.Deserialize(wire, typeof(RDOuter), new XmlSerializerOptions());
        var refDoc = reference.ShouldBeOfType<RDOuter>();
        doc.At.A.ShouldBe(refDoc.At!.A);
        doc.At.E.ShouldBe(refDoc.At.E);
    }

    [Test]
    public void AttributedNestedEmptyOpenClose_Accepts_DefaultsMaterialized()
    {
        // Oracle F4/F5/D2: an empty open/close attributed child materializes defaults; absent attributes keep them.
        var wire = Utf("<RDOuter><At A=\"x\" E=\"9\"></At></RDOuter>");
        var ctx = Ctx();
        ctx.TryDeserialize(typeof(RDOuter), wire, out var value).ShouldBeTrue();
        var doc = value.ShouldBeOfType<RDOuter>();
        doc.At.ShouldNotBeNull();
        doc.At!.A.ShouldBe("x");

        var reference = S.Deserialize(wire, typeof(RDOuter), new XmlSerializerOptions());
        var refDoc = reference.ShouldBeOfType<RDOuter>();
        doc.At.E.ShouldBe(refDoc.At!.E);
    }

    [Test]
    public void AttributedCollectionItem_OpenForm_Accepts()
    {
        // Oracle H3: open-form attributed items read their attributes; the item loop relaxes only for models
        // that declare attribute properties.
        var wire = Utf("<RDOuter><Items><Item A=\"y\" J=\"junk\"><E>2</E></Item><Item A=\"z\"><E>3</E></Item></Items></RDOuter>");
        var ctx = Ctx();
        ctx.TryDeserialize(typeof(RDOuter), wire, out var value).ShouldBeTrue();
        var doc = value.ShouldBeOfType<RDOuter>();
        doc.Items.Count.ShouldBe(2);
        doc.Items[0].A.ShouldBe("y");
        doc.Items[0].E.ShouldBe(2);
        doc.Items[1].A.ShouldBe("z");

        var reference = S.Deserialize(wire, typeof(RDOuter), new XmlSerializerOptions());
        var refDoc = reference.ShouldBeOfType<RDOuter>();
        doc.Items.Count.ShouldBe(refDoc.Items.Count);
        for (int i = 0; i < doc.Items.Count; i++)
        {
            doc.Items[i].A.ShouldBe(refDoc.Items[i].A);
            doc.Items[i].E.ShouldBe(refDoc.Items[i].E);
        }
    }

    [Test]
    public void TextAndAttributeNestedModel_Accepts()
    {
        // Oracle T1: a model with both [XmlText] and [XmlAttribute] members composes with the relaxed gate.
        var wire = Utf("<RDTextOuter><TA A=\"x\">hello</TA></RDTextOuter>");
        var ctx = Ctx();
        ctx.TryDeserialize(typeof(RDTextOuter), wire, out var value).ShouldBeTrue();
        var doc = value.ShouldBeOfType<RDTextOuter>();
        doc.TA.ShouldNotBeNull();
        doc.TA!.A.ShouldBe("x");
        doc.TA.T.ShouldBe("hello");

        var reference = S.Deserialize(wire, typeof(RDTextOuter), new XmlSerializerOptions());
        var refDoc = reference.ShouldBeOfType<RDTextOuter>();
        doc.TA.T.ShouldBe(refDoc.TA!.T);
        doc.TA.A.ShouldBe(refDoc.TA.A);
    }

    [Test]
    public void DuplicateAttributes_Decline_ReflectionThrowsSameDocument()
    {
        // Oracle R2: reflection throws "Duplicate attribute name."; ValidateAttributeRegion's StructuralError
        // latch makes the relaxed gate decline instead of over-accepting the first value.
        var wire = Utf("<RDOuter><At A=\"x\" A=\"y\"><E>1</E></At></RDOuter>");
        Ctx().TryDeserialize(typeof(RDOuter), wire, out _).ShouldBeFalse();
        var ex = TestRecord.Exception(() => S.Deserialize(wire, typeof(RDOuter), new XmlSerializerOptions()));
        ex.ShouldNotBeNull();
        ex!.Message.ShouldContain("Duplicate attribute",Shouldly.Case.Sensitive);
    }

    [Test]
    public void AttributedSelfClosing_Accepts_PreservesAttributeValues()
    {
        // #450: attributed self-closing nested members and collection items now read on the fast path through
        // Read{M}, preserving every attribute value identically to reflection.
        var nestedWire = Utf("<RDOuter><At A=\"z\"/></RDOuter>");
        Ctx().TryDeserialize(typeof(RDOuter), nestedWire, out var nestedFastObj).ShouldBeTrue();
        var nestedFast = nestedFastObj.ShouldBeOfType<RDOuter>();
        var nestedRef = S.Deserialize(nestedWire, typeof(RDOuter), new XmlSerializerOptions()).ShouldBeOfType<RDOuter>();
        nestedFast.At!.A.ShouldBe("z");
        nestedFast.At!.A.ShouldBe(nestedRef.At!.A);
        nestedFast.At!.E.ShouldBe(nestedRef.At!.E);

        var itemWire = Utf("<RDOuter><Items><Item A=\"w\"/></Items></RDOuter>");
        Ctx().TryDeserialize(typeof(RDOuter), itemWire, out var itemFastObj).ShouldBeTrue();
        var itemFast = itemFastObj.ShouldBeOfType<RDOuter>();
        var itemRef = S.Deserialize(itemWire, typeof(RDOuter), new XmlSerializerOptions()).ShouldBeOfType<RDOuter>();
        itemFast.Items.ShouldHaveSingleItem();
        itemFast.Items[0].A.ShouldBe("w");
        itemFast.Items[0].A.ShouldBe(itemRef.Items[0].A);
        itemFast.Items[0].E.ShouldBe(itemRef.Items[0].E);
    }

    [Test]
    public void MalformedAttributeValues_Decline_NestedAndItem()
    {
        // Oracle S1/S2: a literal '<' in any attribute value is malformed; reflection throws
        // "'<' is not permitted in an attribute value." while the relaxed gates previously accepted
        // unknown values they never decoded. ValidateAttributeRegion now latches during the token walk.
        var nested = Utf("<RDOuter><At A=\"x\" Z=\"<\"></At></RDOuter>");
        Ctx().TryDeserialize(typeof(RDOuter), nested, out _).ShouldBeFalse();
        var nestedEx = TestRecord.Exception(() => S.Deserialize(nested, typeof(RDOuter), new XmlSerializerOptions()));
        nestedEx.ShouldNotBeNull();
        nestedEx!.Message.ShouldContain("not permitted in an attribute value",Shouldly.Case.Sensitive);

        var item = Utf("<RDOuter><Items><Item A=\"y\" Z=\"<\"><E>1</E></Item></Items></RDOuter>");
        Ctx().TryDeserialize(typeof(RDOuter), item, out _).ShouldBeFalse();
        var itemEx = TestRecord.Exception(() => S.Deserialize(item, typeof(RDOuter), new XmlSerializerOptions()));
        itemEx.ShouldNotBeNull();
        itemEx!.Message.ShouldContain("not permitted in an attribute value",Shouldly.Case.Sensitive);
    }

    [Test]
    public void PrefixedAttributeDuplicates_Decline_SinglePrefixedStillAccepts()
    {
        // Oracle S3/S4: reflection rejects duplicate expanded names bound through different prefixes
        // ("Duplicate expanded attribute name."), which the lexical duplicate latch cannot see. Two or more
        // non-declaration prefixed attributes now decline; a single bound prefixed attribute keeps its
        // acceptance (the fallback reader ignores its unknown expanded name exactly as before).
        var dup = Utf("<RDOuter><At A=\"x\" xmlns:p=\"urn:u\" xmlns:q=\"urn:u\" p:z=\"1\" q:z=\"2\"></At></RDOuter>");
        Ctx().TryDeserialize(typeof(RDOuter), dup, out _).ShouldBeFalse();
        var ex = TestRecord.Exception(() => S.Deserialize(dup, typeof(RDOuter), new XmlSerializerOptions()));
        ex.ShouldNotBeNull();
        ex!.Message.ShouldContain("Duplicate expanded attribute name",Shouldly.Case.Sensitive);

        var single = Utf("<RDOuter><At A=\"x\" xmlns:p=\"urn:u\" p:z=\"1\"></At></RDOuter>");
        Ctx().TryDeserialize(typeof(RDOuter), single, out var value).ShouldBeTrue();
        var doc = value.ShouldBeOfType<RDOuter>();
        doc.At!.A.ShouldBe("x");
        var refDoc = S.Deserialize(single, typeof(RDOuter), new XmlSerializerOptions()).ShouldBeOfType<RDOuter>();
        doc.At.A.ShouldBe(refDoc.At!.A);
    }

    [Test]
    public void AttributedItemModels_SelfClosingAttributeFree_Defaults_And_RequiredOpenForm_Accepts()
    {
        // Review coverage gaps: an attribute-FREE self-closing item of an attributed model still default-entries
        // (no attributes to lose), and a required-attribute item model accepts its open-form attributed tag.
        var freeWire = Utf("<RDOuter><Items><Item/><Item A=\"y\"><E>2</E></Item></Items></RDOuter>");
        Ctx().TryDeserialize(typeof(RDOuter), freeWire, out var freeValue).ShouldBeTrue();
        var freeDoc = freeValue.ShouldBeOfType<RDOuter>();
        freeDoc.Items.Count.ShouldBe(2);
        freeDoc.Items[0].A.ShouldBe("a"); // the declared default, as reflection materializes it

        var reqCtx = new RDReadContext(new XmlSerializerOptions());
        var reqWire = Utf("<RDReqAttrOuter><Items><Item A=\"q\"></Item></Items></RDReqAttrOuter>");
        reqCtx.TryDeserialize(typeof(RDReqAttrOuter), reqWire, out var reqValue).ShouldBeTrue();
        var reqDoc = reqValue.ShouldBeOfType<RDReqAttrOuter>();
        reqDoc.Items.ShouldHaveSingleItem();
        reqDoc.Items[0].A.ShouldBe("q");

        // The self-closing required-attribute item declines; reflection reports the missing member.
        var missWire = Utf("<RDReqAttrOuter><Items><Item/></Items></RDReqAttrOuter>");
        reqCtx.TryDeserialize(typeof(RDReqAttrOuter), missWire, out _).ShouldBeFalse();
        var reqEx = TestRecord.Exception(() => S.Deserialize(missWire, typeof(RDReqAttrOuter), new XmlSerializerOptions()));
        reqEx.ShouldNotBeNull();
        reqEx!.Message.ShouldContain("Required member",Shouldly.Case.Sensitive);
    }

    [Test]
    public void NilForms_FullFormAccepts_AttributedNilItemDeclines()
    {
        // #450: full-form nil element on a nullable property now accepts on the fast path; attributed nil collection
        // items still decline so reflection decides their semantics.
        var fullForm = Utf("<RDOuter><At xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"></At></RDOuter>");
        Ctx().TryDeserialize(typeof(RDOuter), fullForm, out var fullFastObj).ShouldBeTrue();
        var fullFast = fullFastObj.ShouldBeOfType<RDOuter>();
        var nullDoc = S.Deserialize(fullForm, typeof(RDOuter), new XmlSerializerOptions()).ShouldBeOfType<RDOuter>();
        fullFast.At.ShouldBeNull();
        nullDoc.At.ShouldBeNull();

        var nilItem = Utf("<RDOuter><Items><Item A=\"a\" xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"/></Items></RDOuter>");
        Ctx().TryDeserialize(typeof(RDOuter), nilItem, out _).ShouldBeFalse();
    }

    [Test]
    public void AttributelessNestedModel_KeepsDecliningAttributes_PolicyUnchanged()
    {
        // Oracle R1: the conservative posture for models WITHOUT attribute properties is unchanged (root-gate
        // symmetry); reflection accepts junk attributes there, a later policy decision may widen this.
        var wire = Utf("<RDOuter><Plain junk=\"v\"><N>1</N></Plain></RDOuter>");
        Ctx().TryDeserialize(typeof(RDOuter), wire, out _).ShouldBeFalse();
        var reference = S.Deserialize(wire, typeof(RDOuter), new XmlSerializerOptions());
        var refDoc = reference.ShouldBeOfType<RDOuter>();
        refDoc.Plain.ShouldNotBeNull();
        refDoc.Plain!.N.ShouldBe(1);

        // The attribute-free control still reads on the fast path.
        var okWire = Utf("<RDOuter><Plain><N>1</N></Plain></RDOuter>");
        Ctx().TryDeserialize(typeof(RDOuter), okWire, out var okValue).ShouldBeTrue();
        okValue.ShouldBeOfType<RDOuter>();
    }
}