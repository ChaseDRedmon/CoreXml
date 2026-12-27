using System.Collections.Generic;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Issue #399: nested model members and collection items holding a subclass instance used to serialize the
// base view silently, while every reflection route throws NotSupportedException("Polymorphism requires an
// explicit converter (not implicit type truncation)."). The generated serializer methods now enforce exact
// runtime-type identity at entry (null keeps its existing nil behavior, mirroring reflection's own null skip).

public class NDChild
{
    [XmlElement("B")] public string? B { get; set; }
}

public class NDChildDerived : NDChild
{
    [XmlElement("D")] public string? D { get; set; }
}

public class NDParent
{
    [XmlElement("N")] public NDChild? N { get; set; }
}

public class NDListHolder
{
    [XmlElement("I")] public List<NDChild> Items { get; } = new();
}

public class NDTextNode
{
    // The self-closing empty-body rewrite (review P2-1) exists for nullable value-type text members.
    [XmlText] public int? T { get; set; }
}

public class NDTextDerived : NDTextNode
{
    [XmlElement("D")] public string? D { get; set; }
}

public class NDTextParent
{
    [XmlElement("C")] public NDTextNode? C { get; set; }
}

public class NDAttrChild
{
    // Side-effecting attribute getter: the fix must reject derived instances before any attribute read.
    public static int GetterRuns;

    [XmlAttribute("A")]
    public string A { get { GetterRuns++; return "a"; } }
}

public class NDAttrDerived : NDAttrChild
{
    [XmlElement("D")] public string? D { get; set; }
}

public class NDAttrParent
{
    [XmlElement("X")] public NDAttrChild? X { get; set; }
}

public class NDTextValChild
{
    // Side-effecting nullable-text getter: the round-2 fix must reject derived instances before the
    // branch condition reads it.
    public static int TextGetterRuns;

    [XmlText]
    public int? T { get { TextGetterRuns++; return null; } }
}

public class NDTextValDerived : NDTextValChild
{
    [XmlElement("D")] public string? D { get; set; }
}

public class NDTextValParent
{
    [XmlElement("C")] public NDTextValChild? C { get; set; }
}

[XmlSerializable(typeof(NDChild)), XmlSerializable(typeof(NDParent)), XmlSerializable(typeof(NDListHolder)), XmlSerializable(typeof(NDTextNode)), XmlSerializable(typeof(NDTextParent)), XmlSerializable(typeof(NDAttrParent)), XmlSerializable(typeof(NDTextValParent))]
public partial class NDDerivedContext : XmlSerializerContext;

public sealed class FastPathNestedDerivedTests
{
    private const string IdentityMessage = "Polymorphism requires an explicit converter (not implicit type truncation).";

    [Test]
    public void NestedDerivedMember_ThrowsReflectionParity()
    {
        var holder = new NDParent { N = new NDChildDerived { B = "b", D = "d" } };
        NDParent upcast = holder;

        var viaFast = TestRecord.Exception(() => new NDDerivedContext(new XmlSerializerOptions()).TrySerialize(typeof(NDParent), holder, out _));
        var viaGenericCtx = TestRecord.Exception(() => S.SerializeToUtf8Bytes(upcast, new NDDerivedContext(new XmlSerializerOptions())));
        var viaReflection = TestRecord.Exception(() => S.SerializeToUtf8Bytes((object)holder, typeof(NDParent), new XmlSerializerOptions()));

        viaFast.ShouldNotBeNull();
        viaGenericCtx.ShouldNotBeNull();
        viaReflection.ShouldNotBeNull();
        viaReflection.ShouldBeOfType<NotSupportedException>();
        viaReflection!.Message.ShouldBe(IdentityMessage);
        viaFast!.GetType().ShouldBe(viaReflection.GetType());
        viaFast.Message.ShouldBe(viaReflection.Message);
        viaGenericCtx!.GetType().ShouldBe(viaReflection.GetType());
        viaGenericCtx.Message.ShouldBe(viaReflection.Message);
    }

    [Test]
    public void CollectionItemDerived_ThrowsReflectionParity()
    {
        var holder = new NDListHolder { Items = { new NDChildDerived { B = "b", D = "d" } } };

        var viaFast = TestRecord.Exception(() => new NDDerivedContext(new XmlSerializerOptions()).TrySerialize(typeof(NDListHolder), holder, out _));
        var viaReflection = TestRecord.Exception(() => S.SerializeToUtf8Bytes((object)holder, typeof(NDListHolder), new XmlSerializerOptions()));

        viaFast.ShouldNotBeNull();
        viaReflection.ShouldNotBeNull();
        viaReflection.ShouldBeOfType<NotSupportedException>();
        viaReflection!.Message.ShouldBe(IdentityMessage);
        viaFast!.GetType().ShouldBe(viaReflection.GetType());
        viaFast.Message.ShouldBe(viaReflection.Message);
    }

    // Review P2-1: the nullable-text self-closing rewrite never invokes Serialize{M}, so without a site
    // guard a derived child with null text serializes silently instead of throwing reflection's identity error.
    [Test]
    public void NullTextDerivedChild_SelfClosingPathThrowsReflectionParity()
    {
        var parent = new NDTextParent { C = new NDTextDerived { T = null, D = "d" } };

        var viaFast = TestRecord.Exception(() => new NDDerivedContext(new XmlSerializerOptions()).TrySerialize(typeof(NDTextParent), parent, out _));
        var viaReflection = TestRecord.Exception(() => S.SerializeToUtf8Bytes((object)parent, typeof(NDTextParent), new XmlSerializerOptions()));

        viaFast.ShouldNotBeNull();
        viaReflection.ShouldNotBeNull();
        viaReflection.ShouldBeOfType<NotSupportedException>();
        viaReflection!.Message.ShouldBe(IdentityMessage);
        viaFast!.GetType().ShouldBe(viaReflection.GetType());
        viaFast.Message.ShouldBe(viaReflection.Message);

        // Exact control: the same shape with an exact-typed child keeps its self-closing bytes.
        var exactParent = new NDTextParent { C = new NDTextNode() };
        byte[] wire = S.SerializeToUtf8Bytes(exactParent, new XmlSerializerOptions());
        System.Text.Encoding.UTF8.GetString(wire).ShouldContain("/>",Shouldly.Case.Sensitive);
        var ctx = new NDDerivedContext(new XmlSerializerOptions());
        ctx.TrySerialize(typeof(NDTextParent), exactParent, out var fast).ShouldBeTrue();
        fast.ShouldBe(wire);
    }

    // Review P2-2: AppendAttributes ran before the identity check, so a derived instance's attribute getter
    // executed (or threw) where reflection rejects the runtime type first. The guard now precedes attribute reads.
    [Test]
    public void DerivedChild_AttributeGetterNeverRuns_IdentityThrowParity()
    {
        NDAttrChild.GetterRuns = 0;
        var parent = new NDAttrParent { X = new NDAttrDerived { D = "d" } };

        var viaFast = TestRecord.Exception(() => new NDDerivedContext(new XmlSerializerOptions()).TrySerialize(typeof(NDAttrParent), parent, out _));
        var viaReflection = TestRecord.Exception(() => S.SerializeToUtf8Bytes((object)parent, typeof(NDAttrParent), new XmlSerializerOptions()));

        viaFast.ShouldNotBeNull();
        viaReflection.ShouldNotBeNull();
        viaReflection.ShouldBeOfType<NotSupportedException>();
        viaReflection!.Message.ShouldBe(IdentityMessage);
        viaFast!.GetType().ShouldBe(viaReflection.GetType());
        viaFast.Message.ShouldBe(viaReflection.Message);
        NDAttrChild.GetterRuns.ShouldBe(0);

        // Exact control: the same shape with an exact-typed child writes and reads its attribute exactly once.
        NDAttrChild.GetterRuns = 0;
        var exact = new NDAttrParent { X = new NDAttrChild() };
        byte[] wire = S.SerializeToUtf8Bytes(exact, new XmlSerializerOptions());
        NDAttrChild.GetterRuns.ShouldBe(1);
        var ctx = new NDDerivedContext(new XmlSerializerOptions());
        ctx.TrySerialize(typeof(NDAttrParent), exact, out var fast).ShouldBeTrue();
        fast.ShouldBe(wire);
    }

    // Review round-2 P2: the nullable-text branch condition itself read a derived child's text getter
    // before any guard fired. One guard now precedes every __cn read in the block.
    [Test]
    public void DerivedChild_TextGetterNeverRuns_IdentityThrowParity()
    {
        NDTextValChild.TextGetterRuns = 0;
        var parent = new NDTextValParent { C = new NDTextValDerived { D = "d" } };

        var viaFast = TestRecord.Exception(() => new NDDerivedContext(new XmlSerializerOptions()).TrySerialize(typeof(NDTextValParent), parent, out _));
        var viaReflection = TestRecord.Exception(() => S.SerializeToUtf8Bytes((object)parent, typeof(NDTextValParent), new XmlSerializerOptions()));

        viaFast.ShouldNotBeNull();
        viaReflection.ShouldNotBeNull();
        viaReflection.ShouldBeOfType<NotSupportedException>();
        viaReflection!.Message.ShouldBe(IdentityMessage);
        viaFast!.GetType().ShouldBe(viaReflection.GetType());
        viaFast.Message.ShouldBe(viaReflection.Message);
        NDTextValChild.TextGetterRuns.ShouldBe(0);

        // Exact control: the same shape with an exact-typed child self-closes after one getter read.
        NDTextValChild.TextGetterRuns = 0;
        var exact = new NDTextValParent { C = new NDTextValChild() };
        byte[] wire = S.SerializeToUtf8Bytes(exact, new XmlSerializerOptions());
        NDTextValChild.TextGetterRuns.ShouldBe(1);
        var ctx = new NDDerivedContext(new XmlSerializerOptions());
        ctx.TrySerialize(typeof(NDTextValParent), exact, out var fast).ShouldBeTrue();
        fast.ShouldBe(wire);
    }

    [Test]
    public void ExactGraphs_StayByteExact()
    {
        // The identity guard must not disturb exact-runtime-type graphs at any depth: nested member and item.
        var holder = new NDParent { N = new NDChild { B = "b" } };
        byte[] holderWire = S.SerializeToUtf8Bytes(holder, new XmlSerializerOptions());
        var list = new NDListHolder { Items = { new NDChild { B = "b" } } };
        byte[] listWire = S.SerializeToUtf8Bytes(list, new XmlSerializerOptions());

        var ctx = new NDDerivedContext(new XmlSerializerOptions());
        ctx.TrySerialize(typeof(NDParent), holder, out var holderFast).ShouldBeTrue();
        holderFast.ShouldBe(holderWire);
        ctx.TrySerialize(typeof(NDListHolder), list, out var listFast).ShouldBeTrue();
        listFast.ShouldBe(listWire);
    }

    [Test]
    public void NullNestedMember_NilElementByteParity()
    {
        // Reflection's identity check skips nulls (XmlSerializer.cs:738) and the emitted guard mirrors that:
        // a null nested member keeps writing its nil element, byte-exactly like reflection.
        var holder = new NDParent();
        byte[] wire = S.SerializeToUtf8Bytes(holder, new XmlSerializerOptions());
        System.Text.Encoding.UTF8.GetString(wire).ShouldContain("xsi:nil",Shouldly.Case.Sensitive);

        var ctx = new NDDerivedContext(new XmlSerializerOptions());
        ctx.TrySerialize(typeof(NDParent), holder, out var fast).ShouldBeTrue();
        fast.ShouldBe(wire);
    }
}
