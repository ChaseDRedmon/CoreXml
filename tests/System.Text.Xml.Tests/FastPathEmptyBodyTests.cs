using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public class FastPathEmptyBodyShape
{
    public string[] Arr { get; set; } = Array.Empty<string>();
    public List<string> Items { get; set; } = new();
    public FastPathEmptyBodyNested? N { get; set; }
}

public class FastPathEmptyBodyNested
{
    [XmlAttribute("A")] public string A { get; set; } = "x";
}

public class FastPathTextChild
{
    [XmlText] public string Text { get; set; } = "";
}

public class FastPathTextHolder
{
    public FastPathTextChild? T { get; set; }
    public FastPathTextChild T2 { get; set; } = new();
    public List<FastPathTextChild> L { get; set; } = new();
}

[XmlSerializable(typeof(FastPathEmptyBodyShape))]
public partial class FastPathEmptyBodyContext : XmlSerializerContext;

[XmlSerializable(typeof(FastPathTextHolder))]
public partial class FastPathTextContext : XmlSerializerContext;

public class FastPathItemSpellings
{
    public string[] Items { get; set; } = Array.Empty<string>();
}

[XmlSerializable(typeof(FastPathItemSpellings))]
public partial class FastPathItemSpellingsContext : XmlSerializerContext;

public class FastPathEmptyReadModel
{
    public string? S { get; set; }
    public string[] Items { get; set; } = Array.Empty<string>();
}

[XmlSerializable(typeof(FastPathEmptyReadModel))]
public partial class FastPathEmptyReadContext : XmlSerializerContext;

// Self-closing empty-element coverage (issue #279 rank: empty object/collection reads). The contracts were
// oracle-derived before implementation: /var/tmp/stx-cov-probe01 run-1..run-8 logs, three-way FAST/REF columns.
public class FastPathSelfClosingInner
{
    public string? V { get; set; }
}

public class FastPathSelfClosingElem
{
    public int E { get; set; }
}

public class FastPathSelfClosingHolder
{
    public FastPathSelfClosingInner? N { get; set; }
    public List<FastPathSelfClosingElem> Elems { get; set; } = new();
}

[XmlSerializable(typeof(FastPathSelfClosingHolder))]
public partial class FastPathSelfClosingContext : XmlSerializerContext;

// Required-member shapes for the review-fix regression: #360's presence checks live at Read… completion, so
// self-closing acceptance must decline these models instead of constructing an empty pending that skips them.
public class FastPathRequiredInner
{
    [XmlRequired] public string? V { get; set; }
}

public class FastPathRequiredItem
{
    [XmlRequired] public int N { get; set; }
}

public class FastPathRequiredHolder
{
    public FastPathRequiredInner? R { get; set; }
    public List<FastPathRequiredItem> Its { get; set; } = new();
}

[XmlSerializable(typeof(FastPathRequiredHolder))]
public partial class FastPathRequiredContext : XmlSerializerContext;

// Required-ATTRIBUTE shapes (round-2 review finding): same exclusion must cover [XmlAttribute, XmlRequired]
// members on nested objects and collection items; oracle rows attrreq-* in /var/tmp/stx-cov-probe01/run-13.log.
public class FastPathAttrReqInner
{
    [XmlAttribute("A"), XmlRequired] public string? A { get; set; }
}

public class FastPathAttrReqItem
{
    [XmlAttribute("A"), XmlRequired] public int A { get; set; }
}

public class FastPathAttrReqHolder
{
    public FastPathAttrReqInner? At { get; set; }
    public List<FastPathAttrReqItem> Items { get; set; } = new();
}

[XmlSerializable(typeof(FastPathAttrReqHolder))]
public partial class FastPathAttrReqContext : XmlSerializerContext;

// Empty collection bodies, empty attribute-only nested models, and populated graphs must be
// byte-identical to the reflection writer in both compact and indented modes: the generated
// one-pass write path rewrites an open tag as self-closing whenever its body stays empty
// (the writer's empty-element spelling), matching '<Arr />' and '<N A="x" />'.
public sealed class FastPathEmptyBodyTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EmptyBodies_MatchReflection(bool writeIndented)
    {
        var shape = new FastPathEmptyBodyShape();
        byte[] fast = S.SerializeToUtf8Bytes(shape, new FastPathEmptyBodyContext(new XmlSerializerOptions { WriteIndented = writeIndented }));
        byte[] reflection = S.SerializeToUtf8Bytes(shape, new XmlSerializerOptions { WriteIndented = writeIndented });
        Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast));
    }

    // A written text member commits the reflection writer to an explicit closing tag even for
    // "" (WriteString calls CloseStart unconditionally), so nested and item elements with a text
    // member must keep '</N>' spelling; null string text throws in reflection instead of
    // self-closing, which keeps the rule unambiguous.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EmptyText_MatchReflection(bool writeIndented)
    {
        var holder = new FastPathTextHolder { T = new FastPathTextChild(), L = { new FastPathTextChild() } };
        byte[] fast = S.SerializeToUtf8Bytes(holder, new FastPathTextContext(new XmlSerializerOptions { WriteIndented = writeIndented }));
        byte[] reflection = S.SerializeToUtf8Bytes(holder, new XmlSerializerOptions { WriteIndented = writeIndented });
        Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PopulatedText_MatchReflection(bool writeIndented)
    {
        var holder = new FastPathTextHolder { T = new FastPathTextChild { Text = "x" }, L = { new FastPathTextChild { Text = "y" } } };
        byte[] fast = S.SerializeToUtf8Bytes(holder, new FastPathTextContext(new XmlSerializerOptions { WriteIndented = writeIndented }));
        byte[] reflection = S.SerializeToUtf8Bytes(holder, new XmlSerializerOptions { WriteIndented = writeIndented });
        Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Populated_MatchReflection(bool writeIndented)
    {
        var shape = new FastPathEmptyBodyShape
        {
            Arr = new[] { "a", "b" },
            Items = new List<string> { "x" },
            N = new FastPathEmptyBodyNested(),
        };
        byte[] fast = S.SerializeToUtf8Bytes(shape, new FastPathEmptyBodyContext(new XmlSerializerOptions { WriteIndented = writeIndented }));
        byte[] reflection = S.SerializeToUtf8Bytes(shape, new XmlSerializerOptions { WriteIndented = writeIndented });
        Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast));
    }
}

// #392 regression facts for the stock-aligned empty-content spelling: the three string-item write
// spellings, the generated reader's self-closing acceptance (with its nil and duplicate controls).
public sealed class FastPathEmptyStringSpellTests
{
    private static readonly FastPathEmptyReadContext Ctx = new();
    private static byte[] Doc(string xml) => Encoding.UTF8.GetBytes(xml);

    [Fact]
    public void StringItems_Use_The_Three_StockSpellings()
    {
        var model = new FastPathItemSpellings { Items = ["x", "", null!] };
        string fast = Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(model, new FastPathItemSpellingsContext(new XmlSerializerOptions())));
        Assert.Contains("<Item>x</Item><Item /><Item></Item>", fast);
        // Non-null items match reflection byte-for-byte in both stock spellings.
        var parity = new FastPathItemSpellings { Items = ["x", ""] };
        Assert.Equal(
            S.SerializeToUtf8Bytes(parity, new XmlSerializerOptions()),
            S.SerializeToUtf8Bytes(parity, new FastPathItemSpellingsContext(new XmlSerializerOptions())));
    }

    [Fact]
    public void EmptyStrings_RoundTrip_ThroughTheGeneratedReader()
    {
        var model = new FastPathEmptyReadModel { S = "", Items = ["", "x"] };
        Assert.True(Ctx.TrySerialize(typeof(FastPathEmptyReadModel), model, out var bytes));
        string wire = Encoding.UTF8.GetString(bytes!);
        Assert.Contains("<S />", wire);
        Assert.Contains("<Item /><Item>x</Item>", wire);
        Assert.True(Ctx.TryDeserialize(typeof(FastPathEmptyReadModel), Doc(wire), out var read));
        var value = Assert.IsType<FastPathEmptyReadModel>(read);
        Assert.Equal("", value.S);
        Assert.Equal(["", "x"], value.Items);
    }

    [Fact]
    public void NilAndMixedSpellingDuplicates_KeepTheirContracts()
    {
        // xsi:nil still reads as null through the nil branch that precedes the self-close acceptance.
        Assert.True(Ctx.TryDeserialize(typeof(FastPathEmptyReadModel),
            Doc("<FastPathEmptyReadModel><S xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></FastPathEmptyReadModel>"),
            out var nil));
        Assert.Null(Assert.IsType<FastPathEmptyReadModel>(nil).S);
        // One member seen twice in either spelling order declines (#360 seen flag covers both shapes).
        Assert.False(Ctx.TryDeserialize(typeof(FastPathEmptyReadModel),
            Doc("<FastPathEmptyReadModel><S /><S>x</S></FastPathEmptyReadModel>"), out _));
        Assert.False(Ctx.TryDeserialize(typeof(FastPathEmptyReadModel),
            Doc("<FastPathEmptyReadModel><S>x</S><S /></FastPathEmptyReadModel>"), out _));
    }
}
/// <summary>Self-closing empty elements in object and collection positions read like their paired-empty
/// counterparts (#279 coverage rank). Every acceptance here was proven against reflection first: the probe
/// logs under /var/tmp/stx-cov-probe01 show FAST/REF agreement on each shape, and the deferred ranks
/// (attributed self-closing tags, unknown-child skipping, root self-closing) stay declined so fallback decides.</summary>
public sealed class FastPathEmptySelfClosingTests
{
    private static byte[] Doc(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void SelfClosingNestedObject_MaterializesDefaultLikePairedAndReflection()
    {
        var fast = new FastPathSelfClosingContext(new XmlSerializerOptions());
        Assert.True(fast.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc("<FastPathSelfClosingHolder><N /></FastPathSelfClosingHolder>"), out var v));
        var n = (FastPathSelfClosingHolder)v!;
        Assert.NotNull(n.N);                       // reflection instantiates on <N />, not null (probe at-selfclosing)
        Assert.Null(n.N!.V);                      // unseen members keep their defaults, as the paired form yields

        string pairedDoc = "<FastPathSelfClosingHolder><N></N></FastPathSelfClosingHolder>";
        var fastPaired = new FastPathSelfClosingContext(new XmlSerializerOptions());
        Assert.True(fastPaired.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc(pairedDoc), out var pv));
        Assert.NotNull(((FastPathSelfClosingHolder)pv!).N);

        // Reflection parity on the same document, field by field.
        var reflection = S.Deserialize<FastPathSelfClosingHolder>(Doc("<FastPathSelfClosingHolder><N /></FastPathSelfClosingHolder>"), new XmlSerializerOptions())!;
        Assert.NotNull(reflection.N);
        Assert.Null(reflection.N!.V);
        Assert.Equal(n.N is not null, reflection.N is not null);
    }

    [Fact]
    public void SelfClosingWrappers_YieldEmptyCollections_OnObjectAndStringShapes()
    {
        var holderCtx = new FastPathSelfClosingContext(new XmlSerializerOptions());
        Assert.True(holderCtx.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc("<FastPathSelfClosingHolder><Elems /></FastPathSelfClosingHolder>"), out var hv));
        var holder = (FastPathSelfClosingHolder)hv!;
        Assert.NotNull(holder.Elems);
        Assert.Empty(holder.Elems);

        // String array and string list wrappers take the same acceptance.
        var shapeCtx = new FastPathEmptyBodyContext(new XmlSerializerOptions());
        const string doc = "<FastPathEmptyBodyShape><Arr /><Items /></FastPathEmptyBodyShape>";
        Assert.True(shapeCtx.TryDeserialize(typeof(FastPathEmptyBodyShape), Doc(doc), out var sv));
        var shape = (FastPathEmptyBodyShape)sv!;
        Assert.NotNull(shape.Arr); Assert.Empty(shape.Arr);
        Assert.NotNull(shape.Items); Assert.Empty(shape.Items);

        // Reflection agrees on both shapes.
        var refHolder = S.Deserialize<FastPathSelfClosingHolder>(Doc("<FastPathSelfClosingHolder><Elems /></FastPathSelfClosingHolder>"), new XmlSerializerOptions())!;
        Assert.NotNull(refHolder.Elems); Assert.Empty(refHolder.Elems);
        var refShape = S.Deserialize<FastPathEmptyBodyShape>(Doc(doc), new XmlSerializerOptions())!;
        Assert.NotNull(refShape.Arr); Assert.Empty(refShape.Arr);
    }

    [Fact]
    public void SelfClosingModelItems_MaterializeDefaultEntries()
    {
        const string doc = "<FastPathSelfClosingHolder><Elems><Item /><Item /></Elems></FastPathSelfClosingHolder>";
        var ctx = new FastPathSelfClosingContext(new XmlSerializerOptions());
        Assert.True(ctx.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc(doc), out var v));
        var holder = (FastPathSelfClosingHolder)v!;
        Assert.Equal(2, holder.Elems.Count);      // probe items-selfclosing-entries-FIXED: [E=0,E=0]
        Assert.All(holder.Elems, e => Assert.Equal(0, e.E));

        var reflection = S.Deserialize<FastPathSelfClosingHolder>(Doc(doc), new XmlSerializerOptions())!;
        Assert.Equal(reflection.Elems.Count, holder.Elems.Count);
    }

    [Fact]
    public void DuplicateSelfClosingObjectMember_DeclinesAndReflectionThrowsIdentically()
    {
        const string doc = "<FastPathSelfClosingHolder><N /><N /></FastPathSelfClosingHolder>";
        var gate = new FastPathSelfClosingContext(new XmlSerializerOptions());
        Assert.False(gate.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc(doc), out _));   // seen flag declines...

        // ...and reflection throws "Duplicate member", so the public route surfaces that throw either way.
        var pub = new FastPathSelfClosingContext(new XmlSerializerOptions());
        var viaCtx = Xunit.Record.Exception(() => S.Deserialize<FastPathSelfClosingHolder>(Doc(doc), pub));
        var viaRef = Xunit.Record.Exception(() => S.Deserialize<FastPathSelfClosingHolder>(Doc(doc), new XmlSerializerOptions()));
        Assert.NotNull(viaCtx);
        Assert.Equal(viaRef!.Message, viaCtx.Message);
        Assert.Contains("Duplicate member", viaCtx.Message);
    }

    [Fact]
    public void AttributedSelfClosingAndUnknownSiblings_StillDeclineForFallback()
    {
        // Deferred ranks stay fail-closed: reflection ignores an unrelated attribute here (probe
        // inner-with-unrelated-attr) and skips unknown children (items-junk-sibling); the generated route
        // declines both so fallback decides, with no divergence.
        var ctx = new FastPathSelfClosingContext(new XmlSerializerOptions());
        Assert.False(ctx.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc("<FastPathSelfClosingHolder><N foo=\"1\" /></FastPathSelfClosingHolder>"), out _));
        Assert.False(ctx.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc("<FastPathSelfClosingHolder><Elems><Item /><Junk /></Elems></FastPathSelfClosingHolder>"), out _));
    }

    [Fact]
    public void TextMemberModels_StayDeclinedWhilePairedFormsAndWrappersKeepAccepting()
    {
        // Oracle runs 9-10: the paired-empty path captures empty text through the reader loop and an empty
        // pending cannot reproduce that (null vs ""), so self-closing shapes of text-child members decline to
        // reflection, while the empty collection wrapper (no item construction involved) still accepts.
        var ctx = new FastPathTextContext(new XmlSerializerOptions());
        Assert.False(ctx.TryDeserialize(typeof(FastPathTextHolder), Doc("<FastPathTextHolder><T /></FastPathTextHolder>"), out _));
        Assert.False(ctx.TryDeserialize(typeof(FastPathTextHolder), Doc("<FastPathTextHolder><L><Item /><Item /></L></FastPathTextHolder>"), out _));

        // The public route falls back and matches reflection exactly.
        const string doc = "<FastPathTextHolder><T /><L><Item /><Item /></L></FastPathTextHolder>";
        var pub = new FastPathTextContext(new XmlSerializerOptions());
        var viaCtx = S.Deserialize<FastPathTextHolder>(Doc(doc), pub)!;
        var viaRef = S.Deserialize<FastPathTextHolder>(Doc(doc), new XmlSerializerOptions())!;
        Assert.NotNull(viaCtx.T);
        Assert.Equal(viaRef.T!.Text, viaCtx.T!.Text);
        Assert.Equal(viaRef.L.Count, viaCtx.L.Count);

        // Paired-empty object and empty wrapper acceptance are unchanged by the exclusion.
        Assert.True(ctx.TryDeserialize(typeof(FastPathTextHolder), Doc("<FastPathTextHolder><T></T></FastPathTextHolder>"), out var pv));
        Assert.Equal("", ((FastPathTextHolder)pv!).T!.Text);
        Assert.True(ctx.TryDeserialize(typeof(FastPathTextHolder), Doc("<FastPathTextHolder><L /></FastPathTextHolder>"), out var lv));
        Assert.Empty(((FastPathTextHolder)lv!).L);
    }
    [Fact]
    public void SelfClosingWithMissingRequiredMembers_DeclinesAndReflectionThrowsIdentically()
    {
        // Review P2 (oracle run-11/12): an empty pending would skip Read…'s required-presence checks and
        // silently accept what reflection rejects with "Required member 'X' is missing.", so models with any
        // [XmlRequired] member decline at both self-closing acceptance sites.
        const string nestedDoc = "<FastPathRequiredHolder><R /></FastPathRequiredHolder>";
        const string itemDoc = "<FastPathRequiredHolder><Its><Item /></Its></FastPathRequiredHolder>";
        var gate = new FastPathRequiredContext(new XmlSerializerOptions());
        Assert.False(gate.TryDeserialize(typeof(FastPathRequiredHolder), Doc(nestedDoc), out _));
        Assert.False(gate.TryDeserialize(typeof(FastPathRequiredHolder), Doc(itemDoc), out _));

        // The public route surfaces reflection's throw unchanged on both shapes.
        var pub = new FastPathRequiredContext(new XmlSerializerOptions());
        var nestedCtx = Xunit.Record.Exception(() => S.Deserialize<FastPathRequiredHolder>(Doc(nestedDoc), pub));
        var nestedRef = Xunit.Record.Exception(() => S.Deserialize<FastPathRequiredHolder>(Doc(nestedDoc), new XmlSerializerOptions()));
        Assert.NotNull(nestedCtx);
        Assert.Contains("Required member 'V'", nestedCtx!.Message);
        Assert.Equal(nestedRef!.Message, nestedCtx.Message);
        var itemCtx = Xunit.Record.Exception(() => S.Deserialize<FastPathRequiredHolder>(Doc(itemDoc), pub));
        var itemRef = Xunit.Record.Exception(() => S.Deserialize<FastPathRequiredHolder>(Doc(itemDoc), new XmlSerializerOptions()));
        Assert.NotNull(itemCtx);
        Assert.Contains("Required member 'N'", itemCtx!.Message);
        Assert.Equal(itemRef!.Message, itemCtx.Message);

        // Eligibility is not lost broadly: a populated required member still takes the fast route, and an
        // empty wrapper (zero items constructs nothing) keeps its acceptance for required-item collections.
        var ok = new FastPathRequiredContext(new XmlSerializerOptions());
        Assert.True(ok.TryDeserialize(typeof(FastPathRequiredHolder), Doc("<FastPathRequiredHolder><R><V>x</V></R></FastPathRequiredHolder>"), out var pv));
        Assert.Equal("x", ((FastPathRequiredHolder)pv!).R!.V);
        Assert.True(ok.TryDeserialize(typeof(FastPathRequiredHolder), Doc("<FastPathRequiredHolder><Its /></FastPathRequiredHolder>"), out var iv));
        Assert.Empty(((FastPathRequiredHolder)iv!).Its);
    }
    [Fact]
    public void SelfClosingWithMissingRequiredAttributes_DeclinesAndReflectionThrowsIdentically()
    {
        // Round-2 finding: the element-only regression did not cover [XmlAttribute, XmlRequired]. Both the
        // nested and item acceptance sites must decline these too (probe run-13: REF throws "Required member
        // 'A' is missing." for both shapes; post-exclusion FAST declines and fallback matches exactly).
        const string nestedDoc = "<FastPathAttrReqHolder><At /></FastPathAttrReqHolder>";
        const string itemDoc = "<FastPathAttrReqHolder><Items><Item /></Items></FastPathAttrReqHolder>";
        var gate = new FastPathAttrReqContext(new XmlSerializerOptions());
        Assert.False(gate.TryDeserialize(typeof(FastPathAttrReqHolder), Doc(nestedDoc), out _));
        Assert.False(gate.TryDeserialize(typeof(FastPathAttrReqHolder), Doc(itemDoc), out _));

        var pub = new FastPathAttrReqContext(new XmlSerializerOptions());
        var nestedCtx = Xunit.Record.Exception(() => S.Deserialize<FastPathAttrReqHolder>(Doc(nestedDoc), pub));
        var nestedRef = Xunit.Record.Exception(() => S.Deserialize<FastPathAttrReqHolder>(Doc(nestedDoc), new XmlSerializerOptions()));
        Assert.NotNull(nestedCtx);
        Assert.Contains("Required member 'A'", nestedCtx!.Message);
        Assert.Equal(nestedRef!.Message, nestedCtx.Message);
        var itemCtx = Xunit.Record.Exception(() => S.Deserialize<FastPathAttrReqHolder>(Doc(itemDoc), pub));
        var itemRef = Xunit.Record.Exception(() => S.Deserialize<FastPathAttrReqHolder>(Doc(itemDoc), new XmlSerializerOptions()));
        Assert.NotNull(itemCtx);
        Assert.Contains("Required member 'A'", itemCtx!.Message);
        Assert.Equal(itemRef!.Message, itemCtx.Message);
    }
}
