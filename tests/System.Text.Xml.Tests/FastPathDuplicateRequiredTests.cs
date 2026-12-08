using System.Collections.Generic;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Issue #360: the one-pass fast path must decline documents whose members repeat or whose required
// members are absent, instead of overwriting silently or materializing defaults. Every declined case
// below is a document the reflection path rejects with XmlProcessingException; the control case keeps
// the fast path active when the required member is present. Oracle rows R1-R8 recorded pre-fix on main.
public class DupModel
{
    [XmlElement("A")] public int A { get; set; }
}

[XmlSerializable(typeof(DupModel))]
public partial class DupContext : XmlSerializerContext;

public class ReqModel
{
    [XmlElement("Opt")] public int Opt { get; set; }
    [XmlRequired]
    [XmlElement("R")] public string? R { get; set; }
}

[XmlSerializable(typeof(ReqModel))]
public partial class ReqContext : XmlSerializerContext;

public class NilDupModel
{
    [XmlElement("N")] public string? N { get; set; }
}

[XmlSerializable(typeof(NilDupModel))]
public partial class NilDupContext : XmlSerializerContext;

public class AttrReqModel
{
    [XmlAttribute("X")]
    [XmlRequired] public string? X { get; set; }
    [XmlElement("A")] public int A { get; set; }
}

[XmlSerializable(typeof(AttrReqModel))]
public partial class AttrReqContext : XmlSerializerContext;

public class ReqInner
{
    [XmlRequired]
    [XmlElement("V")] public int V { get; set; }
}

public class ReqOuterModel
{
    [XmlElement("Inner")] public ReqInner? Inner { get; set; }
}

[XmlSerializable(typeof(ReqOuterModel))]
public partial class ReqOuterContext : XmlSerializerContext;

public class ReqCollModel
{
    [XmlRequired]
    [XmlElement("Items")] public List<int>? Items { get; set; }
}

[XmlSerializable(typeof(ReqCollModel))]
public partial class ReqCollContext : XmlSerializerContext;

public class ValAttrReqModel
{
    [XmlAttribute("N")]
    [XmlRequired] public int N { get; set; }
}

[XmlSerializable(typeof(ValAttrReqModel))]
public partial class ValAttrReqContext : XmlSerializerContext;

public class TextAttrReqModel
{
    [XmlText] public string? T { get; set; }
    [XmlAttribute("X")]
    [XmlRequired] public string? X { get; set; }
}

[XmlSerializable(typeof(TextAttrReqModel))]
public partial class TextAttrReqContext : XmlSerializerContext;

public sealed class FastPathDuplicateRequiredTests
{
    private static void Declined(XmlSerializerContext ctx, System.Type type, string doc, string fragment)
    {
        Assert.False(ctx.TryDeserialize(type, Encoding.UTF8.GetBytes(doc), out _));
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize(doc, type, ctx));
        Assert.Contains(fragment, ex.Message);
    }

    [Fact]
    public void DuplicateScalarElement_DeclinedToReflection()
    {
        // Reflection: "Duplicate member 'A'." — the fast path used to return 2 (silent overwrite).
        Declined(new DupContext(), typeof(DupModel), "<DupModel><A>1</A><A>2</A></DupModel>", "Duplicate member");
    }

    [Fact]
    public void NestedDuplicateMember_DeclinedToReflection()
    {
        // The nested model's own reader declines, so the duplicate is caught at its depth.
        Declined(new OuterContext(), typeof(OuterModel), "<OuterModel><Inner><V>1</V><V>2</V></Inner></OuterModel>", "Duplicate member");
    }

    [Fact]
    public void ValueThenNilSameMember_DeclinedToReflection()
    {
        // A nil occurrence after a value is still the second occurrence of the member.
        Declined(new NilDupContext(), typeof(NilDupModel),
            "<NilDupModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><N>x</N><N xsi:nil=\"true\"/></NilDupModel>",
            "Duplicate member");
    }

    [Fact]
    public void MissingRequiredElement_DeclinedToReflection()
    {
        // Reflection: "Required member 'R' is missing." — the fast path used to materialize R=null.
        Declined(new ReqContext(), typeof(ReqModel), "<ReqModel><Opt>5</Opt></ReqModel>", "Required member");
    }

    [Fact]
    public void RequiredElementPresent_StillFastPath()
    {
        // Control: the same model with its required member present keeps the fast path engaged.
        var ctx = new ReqContext();
        Assert.True(ctx.TryDeserialize(typeof(ReqModel), Encoding.UTF8.GetBytes("<ReqModel><Opt>5</Opt><R>x</R></ReqModel>"), out var v));
        var m = (ReqModel)v!;
        Assert.Equal(5, m.Opt);
        Assert.Equal("x", m.R);
    }

    [Fact]
    public void MissingRequiredAttribute_DeclinedToReflection()
    {
        // Reflection: "Required member 'X' is missing." — the raw attribute fields are null only when absent.
        Declined(new AttrReqContext(), typeof(AttrReqModel), "<AttrReqModel><A>1</A></AttrReqModel>", "Required member");
    }

    [Fact]
    public void DuplicateCollectionWrapper_Declined()
    {
        // Repeated collection wrapper elements were already declined before #360 (item-name mismatch);
        // this pins that parity so the new duplicate checks do not regress it.
        Declined(new CollContext(), typeof(CollModel), "<CollModel><Items><V>1</V></Items><Items><V>2</V></Items></CollModel>", "Duplicate member");
    }

    [Fact]
    public void DuplicateNilOrderings_Declined()
    {
        // Both nil-first orderings decline: the nil branch stamps the seen flag like any occurrence.
        const string ns = "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";
        Declined(new NilDupContext(), typeof(NilDupModel),
            $"<NilDupModel {ns}><N xsi:nil=\"true\"/><N>x</N></NilDupModel>", "Duplicate member");
        Declined(new NilDupContext(), typeof(NilDupModel),
            $"<NilDupModel {ns}><N xsi:nil=\"true\"/><N xsi:nil=\"true\"/></NilDupModel>", "Duplicate member");
    }

    [Fact]
    public void DuplicateWithInvalidSecondValue_DeclinesBeforeParse()
    {
        // The duplicate check runs before parsing, so the invalid second value never throws inside the fast path.
        Declined(new DupContext(), typeof(DupModel), "<DupModel><A>1</A><A>notanint</A></DupModel>", "Duplicate member");
    }

    [Fact]
    public void MissingRequiredInNestedModel_Declined()
    {
        // The nested model's own completion check declines; the null propagates through the parent branch.
        Declined(new ReqOuterContext(), typeof(ReqOuterModel), "<ReqOuterModel><Inner></Inner></ReqOuterModel>", "Required member");
    }

    [Fact]
    public void MissingRequiredCollectionMember_Declined()
    {
        Declined(new ReqCollContext(), typeof(ReqCollModel), "<ReqCollModel></ReqCollModel>", "Required member");
    }

    [Fact]
    public void MissingRequiredValueTypeAttribute_Declined()
    {
        // The raw attribute field is null only when absent, so a required value type needs no sentinel.
        Declined(new ValAttrReqContext(), typeof(ValAttrReqModel), "<ValAttrReqModel></ValAttrReqModel>", "Required member");
    }

    [Fact]
    public void RequiredValueTypeAttributePresentAsZero_StillFastPath()
    {
        // Control: N="0" is present and distinct from absent — the fast path stays engaged.
        var ctx = new ValAttrReqContext();
        Assert.True(ctx.TryDeserialize(typeof(ValAttrReqModel), Encoding.UTF8.GetBytes("<ValAttrReqModel N=\"0\"></ValAttrReqModel>"), out var v));
        Assert.Equal(0, ((ValAttrReqModel)v!).N);
    }

    [Fact]
    public void TextOnlyModelRequiredAttribute()
    {
        // The text-only shape carries its own required-attribute emission point.
        Declined(new TextAttrReqContext(), typeof(TextAttrReqModel), "<TextAttrReqModel>hi</TextAttrReqModel>", "Required member");
        var ctx = new TextAttrReqContext();
        Assert.True(ctx.TryDeserialize(typeof(TextAttrReqModel), Encoding.UTF8.GetBytes("<TextAttrReqModel X=\"a\">hi</TextAttrReqModel>"), out var v));
        Assert.Equal("hi", ((TextAttrReqModel)v!).T);
        Assert.Equal("a", ((TextAttrReqModel)v!).X);
    }
}