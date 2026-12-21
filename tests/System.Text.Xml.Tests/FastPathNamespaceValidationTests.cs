using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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

public sealed class NsControlCharElementModel
{
    [XmlElement("Item", Namespace = "urn:line\r\n\turi")]
    public string? Item { get; set; }
}

[XmlSerializable(typeof(NsControlCharElementModel))]
public partial class NsControlCharElementContext : XmlSerializerContext;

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

public class NsInitModel
{
    [XmlElement("N")] public string? N { get; set; } = "init";
}

[XmlSerializable(typeof(NsInitModel))]
public partial class NsInitContext : XmlSerializerContext;

public class NsScalarBagModel
{
    [XmlElement("Items")] public List<int>? Items { get; set; }
}

[XmlSerializable(typeof(NsScalarBagModel))]
public partial class NsScalarBagContext : XmlSerializerContext;

public class NsTextModel
{
    [XmlText] public string? T { get; set; }
}

[XmlSerializable(typeof(NsTextModel))]
public partial class NsTextContext : XmlSerializerContext;

public class NsSiblingInner
{
    [XmlElement("V")] public int V { get; set; }
}

public class NsSiblingModel
{
    [XmlElement("Inner")] public NsSiblingInner? Inner { get; set; }
    [XmlElement("W")] public int W { get; set; }
}

[XmlSerializable(typeof(NsSiblingModel))]
public partial class NsSiblingContext : XmlSerializerContext;

// Issue #406: declarations binding the reserved XML namespace URI are invalid where reflection throws
// "Invalid namespace declaration." (oracle X6/X8, probe runs 19-21). The trigger is the bound URI, not the
// prefix spelling (X7 with an ordinary URI stays accepted), and the legal xml-prefix redefinition (X13)
// declines on the existing reserved-prefix rule - a documented perf-only fallback gap.
public class RsvLeaf
{
    [XmlAttribute("A")] public string A { get; set; } = "a";
}

public class RsvRoot { public RsvLeaf? At { get; set; } }

[XmlSerializable(typeof(RsvLeaf)), XmlSerializable(typeof(RsvRoot))]
public partial class RsvContext : XmlSerializerContext;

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
    public void WrongNestedElementNamespace_SkippedOnFastPathLikeReflection()
    {
        // R2 (#450): mismatched nested element is unknown and skipped on the fast path, matching reflection.
        var ctx = new NsOuterContext();
        var doc = "<NsOuterModel><Inner xmlns=\"urn:wrong\"><V>7</V></Inner></NsOuterModel>";
        Assert.True(ctx.TryDeserialize(typeof(NsOuterModel), Encoding.UTF8.GetBytes(doc), out var fastObj));
        var outer = Assert.IsType<NsOuterModel>(fastObj);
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
    public void RootNamespaceModel_ReadsOnFastPath()
    {
        // R3 (#458): a model with a non-reserved root namespace now reads directly on the generated fast path.
        var ctx = new NsMappedContext();
        Assert.True(ctx.TryDeserialize(typeof(NsMappedModel), Encoding.UTF8.GetBytes("<NsMappedModel xmlns=\"urn:x\"><A>1</A></NsMappedModel>"), out var fastObj));
        var fastModel = Assert.IsType<NsMappedModel>(fastObj);
        Assert.Equal(1, fastModel.A);
        var model = Assert.IsType<NsMappedModel>(S.Deserialize("<NsMappedModel xmlns=\"urn:x\"><A>1</A></NsMappedModel>", typeof(NsMappedModel), ctx));
        Assert.Equal(1, model.A);
    }

    [Fact]
    public void RootNamespaceModel_WrongRoot_StillReflectionThrow()
    {
        // R4 control: the wrong-root document for the mapped model keeps reflection's throw.
        Declined(new NsMappedContext(), typeof(NsMappedModel),
            "<NsMappedModel xmlns=\"urn:y\"><A>1</A></NsMappedModel>", "Expected root '{urn:x}NsMappedModel'");
    }

    [Fact]
    public void ClassNamespaceWithUnmappedMember_SkippedOnFastPathLikeReflection()
    {
        // R5 (#458): class-level namespace with an unmapped member — the fast path matches reflection and skips <A> in urn:x (A=0).
        var ctx = new NsClsContext();
        Assert.True(ctx.TryDeserialize(typeof(NsClsModel), Encoding.UTF8.GetBytes("<NsClsModel xmlns=\"urn:x\"><A>1</A></NsClsModel>"), out var fastObj));
        var fastModel = Assert.IsType<NsClsModel>(fastObj);
        Assert.Equal(0, fastModel.A);
        var model = Assert.IsType<NsClsModel>(S.Deserialize("<NsClsModel xmlns=\"urn:x\"><A>1</A></NsClsModel>", typeof(NsClsModel), ctx));
        Assert.Equal(0, model.A);
    }

    [Fact]
    public void MappedMemberNamespaceFreeDocument_SkippedOnFastPathLikeReflection()
    {
        // R8b (#450): mapped member requires urn:x; namespace-free element is skipped on the fast path (A=0).
        var ctx = new NsElemMappedContext();
        Assert.True(ctx.TryDeserialize(typeof(NsElemMappedModel), Encoding.UTF8.GetBytes("<NsElemMappedModel><A>1</A></NsElemMappedModel>"), out var fastObj));
        var model = Assert.IsType<NsElemMappedModel>(fastObj);
        Assert.Equal(0, model.A);
    }

    [Fact]
    public void WrongNamespaceNilMember_SkippedOnFastPathLikeReflection()
    {
        // N1 (#450): wrong-namespace nil element is unknown and skipped on the fast path, keeping "init".
        var ctx = new NsInitContext();
        var doc = "<NsInitModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><N xmlns=\"urn:wrong\" xsi:nil=\"true\"/></NsInitModel>";
        Assert.True(ctx.TryDeserialize(typeof(NsInitModel), Encoding.UTF8.GetBytes(doc), out var fastObj));
        var model = Assert.IsType<NsInitModel>(fastObj);
        Assert.Equal("init", model.N);
    }

    [Fact]
    public void WrongNamespaceSecondSameNameElement_SkippedWithoutDuplicateError()
    {
        // N2 (#450): valid member followed by a wrong-namespace same-local-name element skips the unknown element on the fast path.
        var ctx = new NsPlainContext();
        var doc = "<NsPlainModel><A>1</A><A xmlns=\"urn:wrong\">2</A></NsPlainModel>";
        Assert.True(ctx.TryDeserialize(typeof(NsPlainModel), Encoding.UTF8.GetBytes(doc), out var fastObj));
        var model = Assert.IsType<NsPlainModel>(fastObj);
        Assert.Equal(1, model.A);
    }

    [Fact]
    public void WrongNamespaceWrapper_WithNamespaceFreeItem_SkippedOnFastPathLikeReflection()
    {
        // N3 (#450): wrong-namespace collection wrapper is skipped as unknown on the fast path, leaving Items null.
        var ctx = new NsBagContext();
        var doc = "<NsBagModel><Items xmlns=\"urn:wrong\"><Item xmlns=\"\"><V>1</V></Item></Items></NsBagModel>";
        Assert.True(ctx.TryDeserialize(typeof(NsBagModel), Encoding.UTF8.GetBytes(doc), out var fastObj));
        var bag = Assert.IsType<NsBagModel>(fastObj);
        Assert.Null(bag.Items);
    }

    [Fact]
    public void ScalarCollectionItemWrongNamespace_DeclinedToReflectionSkip()
    {
        // N4: the item check also covers scalar collections — reflection skips the unknown item and leaves
        // an empty (non-null) collection; the fast path used to read the item.
        var ctx = new NsScalarBagContext();
        var doc = "<NsScalarBagModel><Items><Item xmlns=\"urn:wrong\">3</Item></Items></NsScalarBagModel>";
        Assert.False(ctx.TryDeserialize(typeof(NsScalarBagModel), Encoding.UTF8.GetBytes(doc), out _));
        var bag = Assert.IsType<NsScalarBagModel>(S.Deserialize(doc, typeof(NsScalarBagModel), ctx)!);
        Assert.NotNull(bag.Items);
        Assert.Empty(bag.Items!);
    }

    [Fact]
    public void TextOnlyModel_WrongRootNamespace_DeclinedToReflectionThrow()
    {
        // N5: the root guard protects text-only shapes independently of the element loop.
        Declined(new NsTextContext(), typeof(NsTextModel),
            "<NsTextModel xmlns=\"urn:wrong\">hi</NsTextModel>", "Expected root");
    }

    [Fact]
    public void NamespacedChildThenSibling_SkippedOnFastPathLikeReflection()
    {
        // N6 (#450): namespaced child is unknown and skipped on the fast path, then sibling W=2 is read.
        var ctx = new NsSiblingContext();
        var doc = "<NsSiblingModel><Inner xmlns=\"urn:x\"><V>1</V></Inner><W>2</W></NsSiblingModel>";
        Assert.True(ctx.TryDeserialize(typeof(NsSiblingModel), Encoding.UTF8.GetBytes(doc), out var fastObj));
        var model = Assert.IsType<NsSiblingModel>(fastObj);
        Assert.Null(model.Inner);
        Assert.Equal(2, model.W);
    }

    // ---- Issue #406: reserved XML namespace URI declarations ----

    [Fact]
    public void ReservedUriDeclaration_Declines()
    {
        const string Reserved = "http://www.w3.org/XML/1998/namespace";

        // X6 shape: declaration inside an attributed nested tag.
        var x6 = Encoding.UTF8.GetBytes("<RsvRoot><At A=\"x\" xmlns:m2=\"" + Reserved + "\"></At></RsvRoot>");
        Assert.False(new RsvContext(new XmlSerializerOptions()).TryDeserialize(typeof(RsvRoot), x6, out _));
        var ex = Xunit.Record.Exception(() => S.Deserialize(x6, typeof(RsvRoot), new XmlSerializerOptions()));
        Assert.NotNull(ex);
        Assert.Contains("Invalid namespace declaration", ex!.Message);

        // X8 shape: declaration on the root tag.
        var x8 = Encoding.UTF8.GetBytes("<RsvRoot xmlns:m3=\"" + Reserved + "\"><At A=\"x\"></At></RsvRoot>");
        Assert.False(new RsvContext(new XmlSerializerOptions()).TryDeserialize(typeof(RsvRoot), x8, out _));
    }

    [Fact]
    public void ReservedPrefixFormWithOrdinaryUri_StillAccepts()
    {
        // X7: the reserved-prefix FORM ("xmlx") with an ordinary URI is not the trigger - acceptance unchanged.
        var wire = Encoding.UTF8.GetBytes("<RsvRoot xmlns:xmlx=\"urn:x\"><At A=\"ok\"></At></RsvRoot>");
        Assert.True(new RsvContext(new XmlSerializerOptions()).TryDeserialize(typeof(RsvRoot), wire, out var value));
        var doc = Assert.IsType<RsvRoot>(value);
        Assert.Equal("ok", doc.At!.A);
    }

    [Fact]
    public void DefaultReservedUriDeclaration_StillDeclines()
    {
        // X12: the default-namespace form already failed closed through name resolution; pinned so a future
        // change cannot flip it into acceptance. Ordinary prefixed declarations stay accepted (URI-equality latch only).
        var wire = Encoding.UTF8.GetBytes("<RsvRoot xmlns=\"http://www.w3.org/XML/1998/namespace\"><At A=\"x\"></At></RsvRoot>");
        Assert.False(new RsvContext(new XmlSerializerOptions()).TryDeserialize(typeof(RsvRoot), wire, out _));

        var ordinary = Encoding.UTF8.GetBytes("<RsvRoot xmlns:plain=\"urn:p\"><At A=\"y\"></At></RsvRoot>");
        Assert.True(new RsvContext(new XmlSerializerOptions()).TryDeserialize(typeof(RsvRoot), ordinary, out var ov));
        Assert.Equal("y", Assert.IsType<RsvRoot>(ov).At!.A);
    }

    // ---- Issue #938 (L-10): Element property namespace validation & \r\n\t escaping ----

    [Theory]
    [InlineData("[XmlElement(\"Bad\", Namespace = \"http://www.w3.org/XML/1998/namespace\")]")]
    [InlineData("[XmlElement(\"Bad\", Namespace = \"urn:bad\\u0001\")]")]
    [InlineData("[XmlElement(\"Bad\", Namespace = \"urn:bad\\uD800\")]")]
    [InlineData("[XmlElement(\"Bad\", Namespace = \"urn:bad\\uFFFE\")]")]
    public void L10_ElementInvalidNamespace_EmitsStxg002(string attributeSyntax)
    {
        string source = $$"""
            using System.Text.Xml.Serialization;
            namespace GenNsTest;
            public sealed class BadModel
            {
                {{attributeSyntax}}
                public string? Bad { get; set; }
            }
            [XmlSerializable(typeof(BadModel))]
            public partial class BadNsContext : XmlSerializerContext;
            """;

        SyntaxTree tree = CSharpSyntaxTree.ParseText(source);
        IEnumerable<MetadataReference> refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Append(typeof(S).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create("GenNsTest", [tree], refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var generator = new System.Text.Xml.SourceGeneration.XmlSerializerGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generator).RunGenerators(compilation);
        var diagnostics = driver.GetRunResult().Diagnostics;
        Assert.Contains(diagnostics, d => string.Equals(d.Id, "STXG002", StringComparison.Ordinal));
    }

    [Fact]
    public void L10_ElementWhitespaceNamespace_EscapesAndRoundTrips()
    {
        var ctx = new NsControlCharElementContext(new XmlSerializerOptions());
        var model = new NsControlCharElementModel { Item = "hello" };
        Assert.False(ctx.TrySerialize(typeof(NsControlCharElementModel), model, out _));

        string xml = S.Serialize(model, ctx);
        Assert.Contains("&#xD;", xml, StringComparison.Ordinal);
        Assert.Contains("&#xA;", xml, StringComparison.Ordinal);
        Assert.Contains("&#x9;", xml, StringComparison.Ordinal);

        NsControlCharElementModel? roundTrip = S.Deserialize<NsControlCharElementModel>(xml, ctx);
        Assert.NotNull(roundTrip);
        Assert.Equal("hello", roundTrip!.Item);
    }
}