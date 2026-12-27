using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(true)]
    [TestCase(false)]
    public void EmptyBodies_MatchReflection(bool writeIndented)
    {
        var shape = new FastPathEmptyBodyShape();
        byte[] fast = S.SerializeToUtf8Bytes(shape, new FastPathEmptyBodyContext(new XmlSerializerOptions { WriteIndented = writeIndented }));
        byte[] reflection = S.SerializeToUtf8Bytes(shape, new XmlSerializerOptions { WriteIndented = writeIndented });
        Encoding.UTF8.GetString(fast).ShouldBe(Encoding.UTF8.GetString(reflection));
    }
    [TestCase(true)]
    [TestCase(false)]
    public void EmptyText_MatchReflection(bool writeIndented)
    {
        var holder = new FastPathTextHolder { T = new FastPathTextChild(), L = { new FastPathTextChild() } };
        byte[] fast = S.SerializeToUtf8Bytes(holder, new FastPathTextContext(new XmlSerializerOptions { WriteIndented = writeIndented }));
        byte[] reflection = S.SerializeToUtf8Bytes(holder, new XmlSerializerOptions { WriteIndented = writeIndented });
        Encoding.UTF8.GetString(fast).ShouldBe(Encoding.UTF8.GetString(reflection));
    }
    [TestCase(true)]
    [TestCase(false)]
    public void PopulatedText_MatchReflection(bool writeIndented)
    {
        var holder = new FastPathTextHolder { T = new FastPathTextChild { Text = "x" }, L = { new FastPathTextChild { Text = "y" } } };
        byte[] fast = S.SerializeToUtf8Bytes(holder, new FastPathTextContext(new XmlSerializerOptions { WriteIndented = writeIndented }));
        byte[] reflection = S.SerializeToUtf8Bytes(holder, new XmlSerializerOptions { WriteIndented = writeIndented });
        Encoding.UTF8.GetString(fast).ShouldBe(Encoding.UTF8.GetString(reflection));
    }
    [TestCase(true)]
    [TestCase(false)]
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
        Encoding.UTF8.GetString(fast).ShouldBe(Encoding.UTF8.GetString(reflection));
    }
}

// #392 regression facts for the stock-aligned empty-content spelling: the three string-item write
// spellings, the generated reader's self-closing acceptance (with its nil and duplicate controls).
public sealed class FastPathEmptyStringSpellTests
{
    private static readonly FastPathEmptyReadContext Ctx = new();
    private static byte[] Doc(string xml) => Encoding.UTF8.GetBytes(xml);

    [Test]
    public void StringItems_Use_The_Three_StockSpellings()
    {
        var model = new FastPathItemSpellings { Items = ["x", "", null!] };
        byte[] fastBytes = S.SerializeToUtf8Bytes(model, new FastPathItemSpellingsContext(new XmlSerializerOptions()));
        byte[] reflectionBytes = S.SerializeToUtf8Bytes(model, new XmlSerializerOptions());
        string fast = Encoding.UTF8.GetString(fastBytes);
        // #413: null collection items match reflection with xsi:nil instead of <Item></Item>.
        fast.ShouldContain("<Item>x</Item><Item /><Item xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />",Shouldly.Case.Sensitive);
        fastBytes.ShouldBe(reflectionBytes);
    }

    [Test]
    public void EmptyStrings_RoundTrip_ThroughTheGeneratedReader()
    {
        var model = new FastPathEmptyReadModel { S = "", Items = ["", "x"] };
        Ctx.TrySerialize(typeof(FastPathEmptyReadModel), model, out var bytes).ShouldBeTrue();
        string wire = Encoding.UTF8.GetString(bytes!);
        wire.ShouldContain("<S />",Shouldly.Case.Sensitive);
        wire.ShouldContain("<Item /><Item>x</Item>",Shouldly.Case.Sensitive);
        Ctx.TryDeserialize(typeof(FastPathEmptyReadModel), Doc(wire), out var read).ShouldBeTrue();
        var value = read.ShouldBeOfType<FastPathEmptyReadModel>();
        value.S.ShouldBe("");
        value.Items.ShouldBe(["", "x"]);
    }

    [Test]
    public void NilAndMixedSpellingDuplicates_KeepTheirContracts()
    {
        // xsi:nil still reads as null through the nil branch that precedes the self-close acceptance.
        Ctx.TryDeserialize(typeof(FastPathEmptyReadModel),
            Doc("<FastPathEmptyReadModel><S xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></FastPathEmptyReadModel>"),
            out var nil).ShouldBeTrue();
        nil.ShouldBeOfType<FastPathEmptyReadModel>().S.ShouldBeNull();
        // One member seen twice in either spelling order declines (#360 seen flag covers both shapes).
        Ctx.TryDeserialize(typeof(FastPathEmptyReadModel),
            Doc("<FastPathEmptyReadModel><S /><S>x</S></FastPathEmptyReadModel>"), out _).ShouldBeFalse();
        Ctx.TryDeserialize(typeof(FastPathEmptyReadModel),
            Doc("<FastPathEmptyReadModel><S>x</S><S /></FastPathEmptyReadModel>"), out _).ShouldBeFalse();
    }
}
/// <summary>Self-closing empty elements in object and collection positions read like their paired-empty
/// counterparts (#279 coverage rank). Every acceptance here was proven against reflection first: the probe
/// logs under /var/tmp/stx-cov-probe01 show FAST/REF agreement on each shape, and the deferred ranks
/// (attributed self-closing tags, unknown-child skipping, root self-closing) stay declined so fallback decides.</summary>
public sealed class FastPathEmptySelfClosingTests
{
    private static byte[] Doc(string s) => Encoding.UTF8.GetBytes(s);

    [Test]
    public void SelfClosingNestedObject_MaterializesDefaultLikePairedAndReflection()
    {
        var fast = new FastPathSelfClosingContext(new XmlSerializerOptions());
        fast.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc("<FastPathSelfClosingHolder><N /></FastPathSelfClosingHolder>"), out var v).ShouldBeTrue();
        var n = (FastPathSelfClosingHolder)v!;
        n.N.ShouldNotBeNull();                       // reflection instantiates on <N />, not null (probe at-selfclosing)
        n.N!.V.ShouldBeNull();                      // unseen members keep their defaults, as the paired form yields

        string pairedDoc = "<FastPathSelfClosingHolder><N></N></FastPathSelfClosingHolder>";
        var fastPaired = new FastPathSelfClosingContext(new XmlSerializerOptions());
        fastPaired.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc(pairedDoc), out var pv).ShouldBeTrue();
        ((FastPathSelfClosingHolder)pv!).N.ShouldNotBeNull();

        // Reflection parity on the same document, field by field.
        var reflection = S.Deserialize<FastPathSelfClosingHolder>(Doc("<FastPathSelfClosingHolder><N /></FastPathSelfClosingHolder>"), new XmlSerializerOptions())!;
        reflection.N.ShouldNotBeNull();
        reflection.N!.V.ShouldBeNull();
        (reflection.N is not null).ShouldBe(n.N is not null);
    }

    [Test]
    public void SelfClosingWrappers_YieldEmptyCollections_OnObjectAndStringShapes()
    {
        var holderCtx = new FastPathSelfClosingContext(new XmlSerializerOptions());
        holderCtx.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc("<FastPathSelfClosingHolder><Elems /></FastPathSelfClosingHolder>"), out var hv).ShouldBeTrue();
        var holder = (FastPathSelfClosingHolder)hv!;
        holder.Elems.ShouldNotBeNull();
        holder.Elems.ShouldBeEmpty();

        // String array and string list wrappers take the same acceptance.
        var shapeCtx = new FastPathEmptyBodyContext(new XmlSerializerOptions());
        const string doc = "<FastPathEmptyBodyShape><Arr /><Items /></FastPathEmptyBodyShape>";
        shapeCtx.TryDeserialize(typeof(FastPathEmptyBodyShape), Doc(doc), out var sv).ShouldBeTrue();
        var shape = (FastPathEmptyBodyShape)sv!;
        shape.Arr.ShouldNotBeNull(); shape.Arr.ShouldBeEmpty();
        shape.Items.ShouldNotBeNull(); shape.Items.ShouldBeEmpty();

        // Reflection agrees on both shapes.
        var refHolder = S.Deserialize<FastPathSelfClosingHolder>(Doc("<FastPathSelfClosingHolder><Elems /></FastPathSelfClosingHolder>"), new XmlSerializerOptions())!;
        refHolder.Elems.ShouldNotBeNull(); refHolder.Elems.ShouldBeEmpty();
        var refShape = S.Deserialize<FastPathEmptyBodyShape>(Doc(doc), new XmlSerializerOptions())!;
        refShape.Arr.ShouldNotBeNull(); refShape.Arr.ShouldBeEmpty();
    }

    [Test]
    public void SelfClosingModelItems_MaterializeDefaultEntries()
    {
        const string doc = "<FastPathSelfClosingHolder><Elems><Item /><Item /></Elems></FastPathSelfClosingHolder>";
        var ctx = new FastPathSelfClosingContext(new XmlSerializerOptions());
        ctx.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc(doc), out var v).ShouldBeTrue();
        var holder = (FastPathSelfClosingHolder)v!;
        holder.Elems.Count.ShouldBe(2);      // probe items-selfclosing-entries-FIXED: [E=0,E=0]
        holder.Elems.ShouldAllMatch(e => e.E.ShouldBe(0));

        var reflection = S.Deserialize<FastPathSelfClosingHolder>(Doc(doc), new XmlSerializerOptions())!;
        holder.Elems.Count.ShouldBe(reflection.Elems.Count);
    }

    [Test]
    public void DuplicateSelfClosingObjectMember_DeclinesAndReflectionThrowsIdentically()
    {
        const string doc = "<FastPathSelfClosingHolder><N /><N /></FastPathSelfClosingHolder>";
        var gate = new FastPathSelfClosingContext(new XmlSerializerOptions());
        gate.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc(doc), out _).ShouldBeFalse();   // seen flag declines...

        // ...and reflection throws "Duplicate member", so the public route surfaces that throw either way.
        var pub = new FastPathSelfClosingContext(new XmlSerializerOptions());
        var viaCtx = TestRecord.Exception(() => S.Deserialize<FastPathSelfClosingHolder>(Doc(doc), pub));
        var viaRef = TestRecord.Exception(() => S.Deserialize<FastPathSelfClosingHolder>(Doc(doc), new XmlSerializerOptions()));
        viaCtx.ShouldNotBeNull();
        viaCtx.Message.ShouldBe(viaRef!.Message);
        viaCtx.Message.ShouldContain("Duplicate member",Shouldly.Case.Sensitive);
    }

    [Test]
    public void AttributedSelfClosingAndUnknownSiblings_StillDeclineForFallback()
    {
        // Deferred ranks stay fail-closed: reflection ignores an unrelated attribute here (probe
        // inner-with-unrelated-attr) and skips unknown children (items-junk-sibling); the generated route
        // declines both so fallback decides, with no divergence.
        var ctx = new FastPathSelfClosingContext(new XmlSerializerOptions());
        ctx.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc("<FastPathSelfClosingHolder><N foo=\"1\" /></FastPathSelfClosingHolder>"), out _).ShouldBeFalse();
        ctx.TryDeserialize(typeof(FastPathSelfClosingHolder), Doc("<FastPathSelfClosingHolder><Elems><Item /><Junk /></Elems></FastPathSelfClosingHolder>"), out _).ShouldBeFalse();
    }

    [Test]
    public void TextMemberModels_StayDeclinedWhilePairedFormsAndWrappersKeepAccepting()
    {
        // Oracle runs 9-10: the paired-empty path captures empty text through the reader loop and an empty
        // pending cannot reproduce that (null vs ""), so self-closing shapes of text-child members decline to
        // reflection, while the empty collection wrapper (no item construction involved) still accepts.
        var ctx = new FastPathTextContext(new XmlSerializerOptions());
        ctx.TryDeserialize(typeof(FastPathTextHolder), Doc("<FastPathTextHolder><T /></FastPathTextHolder>"), out _).ShouldBeFalse();
        ctx.TryDeserialize(typeof(FastPathTextHolder), Doc("<FastPathTextHolder><L><Item /><Item /></L></FastPathTextHolder>"), out _).ShouldBeFalse();

        // The public route falls back and matches reflection exactly.
        const string doc = "<FastPathTextHolder><T /><L><Item /><Item /></L></FastPathTextHolder>";
        var pub = new FastPathTextContext(new XmlSerializerOptions());
        var viaCtx = S.Deserialize<FastPathTextHolder>(Doc(doc), pub)!;
        var viaRef = S.Deserialize<FastPathTextHolder>(Doc(doc), new XmlSerializerOptions())!;
        viaCtx.T.ShouldNotBeNull();
        viaCtx.T!.Text.ShouldBe(viaRef.T!.Text);
        viaCtx.L.Count.ShouldBe(viaRef.L.Count);

        // Paired-empty object and empty wrapper acceptance are unchanged by the exclusion.
        ctx.TryDeserialize(typeof(FastPathTextHolder), Doc("<FastPathTextHolder><T></T></FastPathTextHolder>"), out var pv).ShouldBeTrue();
        ((FastPathTextHolder)pv!).T!.Text.ShouldBe("");
        ctx.TryDeserialize(typeof(FastPathTextHolder), Doc("<FastPathTextHolder><L /></FastPathTextHolder>"), out var lv).ShouldBeTrue();
        ((FastPathTextHolder)lv!).L.ShouldBeEmpty();
    }
    [Test]
    public void SelfClosingWithMissingRequiredMembers_DeclinesAndReflectionThrowsIdentically()
    {
        // Review P2 (oracle run-11/12): an empty pending would skip Read…'s required-presence checks and
        // silently accept what reflection rejects with "Required member 'X' is missing.", so models with any
        // [XmlRequired] member decline at both self-closing acceptance sites.
        const string nestedDoc = "<FastPathRequiredHolder><R /></FastPathRequiredHolder>";
        const string itemDoc = "<FastPathRequiredHolder><Its><Item /></Its></FastPathRequiredHolder>";
        var gate = new FastPathRequiredContext(new XmlSerializerOptions());
        gate.TryDeserialize(typeof(FastPathRequiredHolder), Doc(nestedDoc), out _).ShouldBeFalse();
        gate.TryDeserialize(typeof(FastPathRequiredHolder), Doc(itemDoc), out _).ShouldBeFalse();

        // The public route surfaces reflection's throw unchanged on both shapes.
        var pub = new FastPathRequiredContext(new XmlSerializerOptions());
        var nestedCtx = TestRecord.Exception(() => S.Deserialize<FastPathRequiredHolder>(Doc(nestedDoc), pub));
        var nestedRef = TestRecord.Exception(() => S.Deserialize<FastPathRequiredHolder>(Doc(nestedDoc), new XmlSerializerOptions()));
        nestedCtx.ShouldNotBeNull();
        nestedCtx!.Message.ShouldContain("Required member 'V'",Shouldly.Case.Sensitive);
        nestedCtx.Message.ShouldBe(nestedRef!.Message);
        var itemCtx = TestRecord.Exception(() => S.Deserialize<FastPathRequiredHolder>(Doc(itemDoc), pub));
        var itemRef = TestRecord.Exception(() => S.Deserialize<FastPathRequiredHolder>(Doc(itemDoc), new XmlSerializerOptions()));
        itemCtx.ShouldNotBeNull();
        itemCtx!.Message.ShouldContain("Required member 'N'",Shouldly.Case.Sensitive);
        itemCtx.Message.ShouldBe(itemRef!.Message);

        // Eligibility is not lost broadly: a populated required member still takes the fast route, and an
        // empty wrapper (zero items constructs nothing) keeps its acceptance for required-item collections.
        var ok = new FastPathRequiredContext(new XmlSerializerOptions());
        ok.TryDeserialize(typeof(FastPathRequiredHolder), Doc("<FastPathRequiredHolder><R><V>x</V></R></FastPathRequiredHolder>"), out var pv).ShouldBeTrue();
        ((FastPathRequiredHolder)pv!).R!.V.ShouldBe("x");
        ok.TryDeserialize(typeof(FastPathRequiredHolder), Doc("<FastPathRequiredHolder><Its /></FastPathRequiredHolder>"), out var iv).ShouldBeTrue();
        ((FastPathRequiredHolder)iv!).Its.ShouldBeEmpty();
    }
    [Test]
    public void SelfClosingWithMissingRequiredAttributes_DeclinesAndReflectionThrowsIdentically()
    {
        // Round-2 finding: the element-only regression did not cover [XmlAttribute, XmlRequired]. Both the
        // nested and item acceptance sites must decline these too (probe run-13: REF throws "Required member
        // 'A' is missing." for both shapes; post-exclusion FAST declines and fallback matches exactly).
        const string nestedDoc = "<FastPathAttrReqHolder><At /></FastPathAttrReqHolder>";
        const string itemDoc = "<FastPathAttrReqHolder><Items><Item /></Items></FastPathAttrReqHolder>";
        var gate = new FastPathAttrReqContext(new XmlSerializerOptions());
        gate.TryDeserialize(typeof(FastPathAttrReqHolder), Doc(nestedDoc), out _).ShouldBeFalse();
        gate.TryDeserialize(typeof(FastPathAttrReqHolder), Doc(itemDoc), out _).ShouldBeFalse();

        var pub = new FastPathAttrReqContext(new XmlSerializerOptions());
        var nestedCtx = TestRecord.Exception(() => S.Deserialize<FastPathAttrReqHolder>(Doc(nestedDoc), pub));
        var nestedRef = TestRecord.Exception(() => S.Deserialize<FastPathAttrReqHolder>(Doc(nestedDoc), new XmlSerializerOptions()));
        nestedCtx.ShouldNotBeNull();
        nestedCtx!.Message.ShouldContain("Required member 'A'",Shouldly.Case.Sensitive);
        nestedCtx.Message.ShouldBe(nestedRef!.Message);
        var itemCtx = TestRecord.Exception(() => S.Deserialize<FastPathAttrReqHolder>(Doc(itemDoc), pub));
        var itemRef = TestRecord.Exception(() => S.Deserialize<FastPathAttrReqHolder>(Doc(itemDoc), new XmlSerializerOptions()));
        itemCtx.ShouldNotBeNull();
        itemCtx!.Message.ShouldContain("Required member 'A'",Shouldly.Case.Sensitive);
        itemCtx.Message.ShouldBe(itemRef!.Message);
    }
}
