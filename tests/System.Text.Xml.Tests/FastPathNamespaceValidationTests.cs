using System.Collections.Generic;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Issue #357: the one-pass fast path must match on expanded names (namespace + local name), not local
// names alone. Oracle rows R1-R10 recorded pre-fix on main and re-probed post-fix: a wrong default
// namespace on the root, on a nested element, or on a collection item was accepted where reflection
// throws ("Expected root") or skips the element as unknown. Every declined case below asserts the
// fallback's observable outcome; the controls keep the fast path engaged for namespace-free documents.
// Models with a root namespace stay ineligible for the generated path (R3-R5 pin that unchanged).
public class NsPlainModel
{
    [XmlElement("A")] public int A { get; set; }
}

[XmlSerializable(typeof(NsPlainModel))]
public partial class NsPlainContext : XmlSerializerContext;

public class NsInnerLeaf
{
    [XmlElement("V")] public int V { get; set; }
}

public class NsOuterModel
{
    [XmlElement("Inner")] public NsInnerLeaf? Inner { get; set; }
}

[XmlSerializable(typeof(NsOuterModel))]
public partial class NsOuterContext : XmlSerializerContext;

[XmlRoot("NsMappedModel", Namespace = "urn:x")]
public class NsMappedModel
{
    [XmlElement("A", Namespace = "urn:x")] public int A { get; set; }
}

[XmlSerializable(typeof(NsMappedModel))]
public partial class NsMappedContext : XmlSerializerContext;

[XmlRoot("NsClsModel", Namespace = "urn:x")]
public class NsClsModel
{
    [XmlElement("A")] public int A { get; set; }
}

[XmlSerializable(typeof(NsClsModel))]
public partial class NsClsContext : XmlSerializerContext;

public class NsElemMappedModel
{
    [XmlElement("A", Namespace = "urn:x")] public int A { get; set; }
}

[XmlSerializable(typeof(NsElemMappedModel))]
public partial class NsElemMappedContext : XmlSerializerContext;

public class NsBagLeaf
{
    [XmlElement("V")] public int V { get; set; }
}

public class NsBagModel
{
    [XmlElement("Items")] public List<NsBagLeaf>? Items { get; set; }
}

[XmlSerializable(typeof(NsBagModel))]
public partial class NsBagContext : XmlSerializerContext;

public sealed class FastPathNamespaceValidationTests
{
    private static void Declined(XmlSerializerContext ctx, System.Type type, string doc, string fragment)
    {
        Assert.False(ctx.TryDeserialize(type, Encoding.UTF8.GetBytes(doc), out _));
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize(doc, type, ctx));
        Assert.Contains(fragment, ex.Message);
    }

    [Fact]
    public void WrongRootDefaultNamespace_DeclinedToReflection()
    {
        // R1: reflection throws "Expected root '{}...'"; the fast path used to return A=1.
        Declined(new NsPlainContext(), typeof(NsPlainModel),
            "<NsPlainModel xmlns=\"urn:wrong\"><A>1</A></NsPlainModel>", "Expected root");
    }

    [Fact]
    public void WrongNestedElementNamespace_DeclinedToReflectionSkip()
    {
        // R2: reflection treats the mismatched nested element as unknown and skips it (default policy);
        // the fast path used to map it (Inner.V=7). The decline hands the document to that skip.
        var ctx = new NsOuterContext();
        var doc = "<NsOuterModel><Inner xmlns=\"urn:wrong\"><V>7</V></Inner></NsOuterModel>";
        Assert.False(ctx.TryDeserialize(typeof(NsOuterModel), Encoding.UTF8.GetBytes(doc), out _));
        var model = S.Deserialize(doc, typeof(NsOuterModel), ctx);
        var outer = Assert.IsType<NsOuterModel>(model);
        Assert.Null(outer.Inner);
    }

    [Fact]
    public void MemberMappedWithoutRootNamespace_WrongRoot_DeclinedToReflection()
    {
        // R8: member-level namespace mapping leaves the model eligible (its root has no namespace), but a
        // namespaced root document must still decline — reflection throws "Expected root '{}...'".
        Declined(new NsElemMappedContext(), typeof(NsElemMappedModel),
            "<NsElemMappedModel xmlns=\"urn:x\"><A>1</A></NsElemMappedModel>", "Expected root");
    }

    [Fact]
    public void CollectionItemWrongNamespace_DeclinedToReflectionSkip()
    {
        // R9: reflection skips the unknown item element and materializes an empty collection; the fast path
        // used to read the item (Items=1). The unconditional item check declines it instead.
        var ctx = new NsBagContext();
        var doc = "<NsBagModel><Items><Item xmlns=\"urn:wrong\"><V>1</V></Item></Items></NsBagModel>";
        Assert.False(ctx.TryDeserialize(typeof(NsBagModel), Encoding.UTF8.GetBytes(doc), out _));
        var bag = Assert.IsType<NsBagModel>(S.Deserialize(doc, typeof(NsBagModel), ctx)!);
        Assert.NotNull(bag.Items);
        Assert.Empty(bag.Items!);
    }

    [Fact]
    public void NamespaceFreeDocument_StillFastPath()
    {
        // R6 control: no namespaces anywhere keeps the fast path engaged.
        var ctx = new NsPlainContext();
        Assert.True(ctx.TryDeserialize(typeof(NsPlainModel), Encoding.UTF8.GetBytes("<NsPlainModel><A>1</A></NsPlainModel>"), out var v));
        Assert.Equal(1, ((NsPlainModel)v!).A);
    }

    [Fact]
    public void ExplicitEmptyDefaultNamespace_DeclaresNone_StillFastPath()
    {
        // R7 control: xmlns="" breaks back to no namespace (the reader resolves it to null), matching
        // reflection's lookup, so the fast path stays engaged.
        var ctx = new NsPlainContext();
        Assert.True(ctx.TryDeserialize(typeof(NsPlainModel), Encoding.UTF8.GetBytes("<NsPlainModel xmlns=\"\"><A>1</A></NsPlainModel>"), out var v));
        Assert.Equal(1, ((NsPlainModel)v!).A);
    }

    [Fact]
    public void CollectionControl_StillFastPath()
    {
        // R10 control: the namespace-free wrapper/item shape keeps reading on the fast path.
        var ctx = new NsBagContext();
        Assert.True(ctx.TryDeserialize(typeof(NsBagModel), Encoding.UTF8.GetBytes("<NsBagModel><Items><Item><V>7</V></Item></Items></NsBagModel>"), out var v));
        var bag = (NsBagModel)v!;
        Assert.NotNull(bag.Items);
        Assert.Single(bag.Items!);
        Assert.Equal(7, bag.Items![0].V);
    }

    [Fact]
    public void RootNamespaceModel_StaysOnReflection()
    {
        // R3 control: a model with a root namespace is ineligible for the generated path (unchanged by this
        // fix) and reflection reads it correctly.
        var ctx = new NsMappedContext();
        Assert.False(ctx.TryDeserialize(typeof(NsMappedModel), Encoding.UTF8.GetBytes("<NsMappedModel xmlns=\"urn:x\"><A>1</A></NsMappedModel>"), out _));
        var model = Assert.IsType<NsMappedModel>(S.Deserialize("<NsMappedModel xmlns=\"urn:x\"><A>1</A></NsMappedModel>", typeof(NsMappedModel), ctx));
        Assert.Equal(1, model.A);
    }

    [Fact]
    public void RootNamespaceModel_WrongRoot_StillReflectionThrow()
    {
        // R4 control: the wrong-root document for the ineligible mapped model keeps reflection's throw.
        Declined(new NsMappedContext(), typeof(NsMappedModel),
            "<NsMappedModel xmlns=\"urn:y\"><A>1</A></NsMappedModel>", "Expected root '{urn:x}NsMappedModel'");
    }

    [Fact]
    public void ClassNamespaceWithUnmappedMember_FallsBackToReflection()
    {
        // R5 control: class-level namespace with an unmapped member — reflection skips the member (A=0);
        // the fast path declines, unchanged by this fix.
        var ctx = new NsClsContext();
        Assert.False(ctx.TryDeserialize(typeof(NsClsModel), Encoding.UTF8.GetBytes("<NsClsModel xmlns=\"urn:x\"><A>1</A></NsClsModel>"), out _));
        var model = Assert.IsType<NsClsModel>(S.Deserialize("<NsClsModel xmlns=\"urn:x\"><A>1</A></NsClsModel>", typeof(NsClsModel), ctx));
        Assert.Equal(0, model.A);
    }

    [Fact]
    public void MappedMemberNamespaceFreeDocument_DeclinedUnchanged()
    {
        // R8b control: the mapped member requires urn:x; a namespace-free document declines on both sides
        // of this fix (reflection skips the member, A=0).
        var ctx = new NsElemMappedContext();
        Assert.False(ctx.TryDeserialize(typeof(NsElemMappedModel), Encoding.UTF8.GetBytes("<NsElemMappedModel><A>1</A></NsElemMappedModel>"), out _));
        var model = Assert.IsType<NsElemMappedModel>(S.Deserialize("<NsElemMappedModel><A>1</A></NsElemMappedModel>", typeof(NsElemMappedModel), ctx));
        Assert.Equal(0, model.A);
    }
}