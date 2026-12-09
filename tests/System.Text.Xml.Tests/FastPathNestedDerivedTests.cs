using System.Collections.Generic;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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

[XmlSerializable(typeof(NDChild)), XmlSerializable(typeof(NDParent)), XmlSerializable(typeof(NDListHolder))]
public partial class NDDerivedContext : XmlSerializerContext;

public sealed class FastPathNestedDerivedTests
{
    private const string IdentityMessage = "Polymorphism requires an explicit converter (not implicit type truncation).";

    [Fact]
    public void NestedDerivedMember_ThrowsReflectionParity()
    {
        var holder = new NDParent { N = new NDChildDerived { B = "b", D = "d" } };
        NDParent upcast = holder;

        var viaFast = Xunit.Record.Exception(() => new NDDerivedContext(new XmlSerializerOptions()).TrySerialize(typeof(NDParent), holder, out _));
        var viaGenericCtx = Xunit.Record.Exception(() => S.SerializeToUtf8Bytes(upcast, new NDDerivedContext(new XmlSerializerOptions())));
        var viaReflection = Xunit.Record.Exception(() => S.SerializeToUtf8Bytes((object)holder, typeof(NDParent), new XmlSerializerOptions()));

        Assert.NotNull(viaFast);
        Assert.NotNull(viaGenericCtx);
        Assert.NotNull(viaReflection);
        Assert.IsType<NotSupportedException>(viaReflection);
        Assert.Equal(IdentityMessage, viaReflection!.Message);
        Assert.Equal(viaReflection.GetType(), viaFast!.GetType());
        Assert.Equal(viaReflection.Message, viaFast.Message);
        Assert.Equal(viaReflection.GetType(), viaGenericCtx!.GetType());
        Assert.Equal(viaReflection.Message, viaGenericCtx.Message);
    }

    [Fact]
    public void CollectionItemDerived_ThrowsReflectionParity()
    {
        var holder = new NDListHolder { Items = { new NDChildDerived { B = "b", D = "d" } } };

        var viaFast = Xunit.Record.Exception(() => new NDDerivedContext(new XmlSerializerOptions()).TrySerialize(typeof(NDListHolder), holder, out _));
        var viaReflection = Xunit.Record.Exception(() => S.SerializeToUtf8Bytes((object)holder, typeof(NDListHolder), new XmlSerializerOptions()));

        Assert.NotNull(viaFast);
        Assert.NotNull(viaReflection);
        Assert.IsType<NotSupportedException>(viaReflection);
        Assert.Equal(IdentityMessage, viaReflection!.Message);
        Assert.Equal(viaReflection.GetType(), viaFast!.GetType());
        Assert.Equal(viaReflection.Message, viaFast.Message);
    }

    [Fact]
    public void ExactGraphs_StayByteExact()
    {
        // The identity guard must not disturb exact-runtime-type graphs at any depth: nested member and item.
        var holder = new NDParent { N = new NDChild { B = "b" } };
        byte[] holderWire = S.SerializeToUtf8Bytes(holder, new XmlSerializerOptions());
        var list = new NDListHolder { Items = { new NDChild { B = "b" } } };
        byte[] listWire = S.SerializeToUtf8Bytes(list, new XmlSerializerOptions());

        var ctx = new NDDerivedContext(new XmlSerializerOptions());
        Assert.True(ctx.TrySerialize(typeof(NDParent), holder, out var holderFast));
        Assert.Equal(holderWire, holderFast);
        Assert.True(ctx.TrySerialize(typeof(NDListHolder), list, out var listFast));
        Assert.Equal(listWire, listFast);
    }

    [Fact]
    public void NullNestedMember_NilElementByteParity()
    {
        // Reflection's identity check skips nulls (XmlSerializer.cs:738) and the emitted guard mirrors that:
        // a null nested member keeps writing its nil element, byte-exactly like reflection.
        var holder = new NDParent();
        byte[] wire = S.SerializeToUtf8Bytes(holder, new XmlSerializerOptions());
        Assert.Contains("xsi:nil", System.Text.Encoding.UTF8.GetString(wire));

        var ctx = new NDDerivedContext(new XmlSerializerOptions());
        Assert.True(ctx.TrySerialize(typeof(NDParent), holder, out var fast));
        Assert.Equal(wire, fast);
    }
}
