using System.Text;
using CoreXml;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

/// <summary>
/// Issue #376: the fast path must decline every attribute-region shape reflection rejects and pin the
/// accepted shapes, so a future hardening pass cannot silently change either verdict. Each row of the
/// pre-fix oracle matrix (recorded on main 2e83a39 before any code changed) is asserted here through
/// both the context gate (<see cref="XmlSerializerContext.TryDeserialize"/>) and the public entry point,
/// which surfaces reflection's own exception after a decline.
/// </summary>
public sealed class FastPathAttributeShapeTests
{
    private static readonly XmlSerializerOptions Options = new();
    private static readonly AttrContext Ctx = new();

    private static byte[] Doc(string xml) => Encoding.UTF8.GetBytes(xml);

    /// <summary>The fast path declines (gate returns false without throwing) and the public entry point
    /// surfaces reflection's XmlProcessingException with the oracle message family.</summary>
    private static void Declines(string label, string doc, string messagePrefix)
    {
        Ctx.TryDeserialize(typeof(AttrOrder), Doc(doc), out _).ShouldBeFalse(label + ": gate must decline");
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<AttrOrder>(Doc(doc), Ctx));
        ex.Message.ShouldStartWith(messagePrefix,Shouldly.Case.Sensitive);
    }

    /// <summary>The gate must actually accept a legal shape (review P3: otherwise a control could pass
    /// vacuously through the reflection fallback) and the public values must match reflection.</summary>
    private static void AcceptedMatchesReflection(string doc)
    {
        Ctx.TryDeserialize(typeof(AttrOrder), Doc(doc), out _).ShouldBeTrue("gate must accept: " + doc);
        var fast = S.Deserialize<AttrOrder>(Doc(doc), Ctx)!;
        var reflection = S.Deserialize<AttrOrder>(new MemoryStream(Doc(doc)), Options)!;
        fast.ShouldNotBeNull();
        fast.Code.ShouldBe(reflection.Code);
        fast.OptionalCode.ShouldBe(reflection.OptionalCode);
        fast.Items.Count.ShouldBe(reflection.Items.Count);
        (fast.Item?.Id).ShouldBe(reflection.Item?.Id);
        (fast.Item?.Count).ShouldBe(reflection.Item?.Count);
        (fast.Item?.Name).ShouldBe(reflection.Item?.Name);
    }

    private static bool StructuralAfterRoot(string doc)
    {
        var r = new CoreXml.Internal.FastXmlReader(Encoding.UTF8.GetBytes(doc));
        r.SkipRootOpenTag();
        return r.StructuralError;
    }

    private static bool StructuralAfterNested(string doc)
    {
        var r = new CoreXml.Internal.FastXmlReader(Encoding.UTF8.GetBytes(doc));
        r.SkipRootOpenTag();
        r.NextTag(out _); // reads the nested start tag and validates its attribute region
        return r.StructuralError;
    }

    [Test]
    public void WellFormed_SelfClosing_And_Multiline_Controls_MatchReflection()
    {
        AcceptedMatchesReflection("<AttrOrder Code=\"C\" OptionalCode=\"o\"></AttrOrder>");
        // Trailing '/' sits outside the attribute region (ReadOpenTag's self-closing exclusion): a
        // legitimate self-closing tag with attributes must stay accepted, and nested values must agree.
        // 'S*' newlines and indentation between attributes are legal whitespace.
        AcceptedMatchesReflection("<AttrOrder\n  Code=\"C\"\n  OptionalCode=\"opt\">\n</AttrOrder>");
        // Case-sensitive distinct names and an xmlns-prefixed plain name are not duplicates/declarations
        // (the whitespace rule must not over-reject legal regions).
        AcceptedMatchesReflection("<AttrOrder Code=\"C\" code=\"c\"></AttrOrder>");
        AcceptedMatchesReflection("<AttrOrder xmlnsx=\"1\" Code=\"C\"></AttrOrder>");
        // The supported nested shape (attribute-free singular object) stays accepted end to end.
        AcceptedMatchesReflection("<AttrOrder Code=\"C\"><Item><Name>N</Name></Item></AttrOrder>");
    }

    [Test]
    public void AdjacentAttributesWithoutWhitespace_DeclineToReflection()
    {
        // Oracle: "Whitespace required between attributes." — root level (was accepted pre-fix).
        Declines("root adjacent", "<AttrOrder Code=\"C\"Quantity=\"5\"></AttrOrder>", "Whitespace required between attributes");
        // Nested variant through the singular Item property, which the fast path actually supports
        // (review P3: collection items reject on name/attribute eligibility before grammar ever runs).
        Declines("nested adjacent", "<AttrOrder Code=\"C\"><Item Id=\"a\"Count=\"7\"><Name>N</Name></Item></AttrOrder>", "Whitespace required between attributes");
    }

    [Test]
    public void DuplicateAttributeNames_DeclineToReflection()
    {
        // Oracle: "Duplicate attribute name." — mapped, unmapped and declaration duplicates (were accepted pre-fix).
        Declines("duplicate Code", "<AttrOrder Code=\"A\" Code=\"B\"></AttrOrder>", "Duplicate attribute name");
        Declines("duplicate Quantity", "<AttrOrder Code=\"C\" Quantity=\"9\" Quantity=\"5\"></AttrOrder>", "Duplicate attribute name");
        Declines("duplicate declaration", "<AttrOrder xmlns:p=\"u1\" xmlns:p=\"u2\" Code=\"C\"></AttrOrder>", "Duplicate attribute name");
        // Nested duplicate through the supported singular Item property (review P3).
        Declines("nested duplicate", "<AttrOrder Code=\"C\"><Item Id=\"a\" Id=\"b\"><Name>N</Name></Item></AttrOrder>", "Duplicate attribute name");
        // Matching legal controls stay accepted, so the rows above cannot pass vacuously: a case-distinct
        // near-duplicate and the supported attribute-free nested shape.
        AcceptedMatchesReflection("<AttrOrder Code=\"C\" code=\"c\"></AttrOrder>");
        AcceptedMatchesReflection("<AttrOrder Code=\"C\"><Item><Name>N</Name></Item></AttrOrder>");
    }

    [Test]
    public void InvalidQNameAttributeShapes_DeclineToReflection()
    {
        // Oracle: "Invalid XML name character." for the empty-prefix, empty-local and empty-name tokens.
        Declines("empty name", "<AttrOrder =\"x\" Code=\"C\"></AttrOrder>", "Invalid XML name character");
        Declines("leading colon", "<AttrOrder :=\"x\" Code=\"C\"></AttrOrder>", "Invalid XML name character");
        Declines("trailing colon", "<AttrOrder p:=\"x\" Code=\"C\"></AttrOrder>", "Invalid XML name character");
        // Oracle row S15: multiple colons decline as reflection reports them (unchanged family from #357).
        Declines("multiple colons", "<AttrOrder a:b:c=\"1\" Code=\"C\"></AttrOrder>", "Expected '='");
    }

    [Test]
    public void NamespaceDeclarationRules_MatchReflection()
    {
        // Prefixed declarations must bind a non-empty URI; the xml/xmlns prefixes are reserved; an empty
        // prefix is not a valid declaration name. All three were accepted pre-fix.
        Declines("empty-URI prefixed declaration", "<AttrOrder xmlns:p=\"\" Code=\"C\"></AttrOrder>", "Invalid namespace declaration");
        Declines("reserved xml prefix", "<AttrOrder xmlns:xml=\"http://evil\" Code=\"C\"></AttrOrder>", "Invalid namespace declaration");
        Declines("reserved xmlns prefix", "<AttrOrder xmlns:xmlns=\"u\" Code=\"C\"></AttrOrder>", "Invalid namespace declaration");
        Declines("empty-prefix declaration", "<AttrOrder xmlns:=\"u\" Code=\"C\"></AttrOrder>", "Invalid XML name character");
        // Accepted shapes stay accepted (oracle rows S7b/S16): the default empty declaration and a valid
        // prefixed declaration with a bound attribute.
        AcceptedMatchesReflection("<AttrOrder xmlns=\"\" Code=\"C\"></AttrOrder>");
        AcceptedMatchesReflection("<AttrOrder xmlns:p=\"urn:x\" p:attr=\"1\" Code=\"C\"></AttrOrder>");
    }

    [Test]
    public void UnboundAttributePrefix_DeclinesToReflection()
    {
        // Baseline from #357/#358 kept intact by this hardening pass.
        Declines("unbound prefix", "<AttrOrder p:x=\"1\" Code=\"C\"></AttrOrder>", "Undeclared namespace prefix");
    }

    [Test]
    public void ReaderLevel_StructuralError_IsSetPerMalformedShape_AndClearedForLegalRegions()
    {
        // Grammar enforcement proven independently of model eligibility (review P3): every malformed
        // start tag sets StructuralError when the reader itself validates it, and legal regions do not.
        foreach (var doc in new[]
                 {
                     "<AttrOrder =\"x\" Code=\"C\">", "<AttrOrder :=\"x\">", "<AttrOrder p:=\"x\">",
                     "<AttrOrder a:b:c=\"1\">", "<AttrOrder Code=\"A\" Code=\"B\">",
                     "<AttrOrder xmlns:p=\"u1\" xmlns:p=\"u2\">", "<AttrOrder xmlns:p=\"\">",
                     "<AttrOrder xmlns:xml=\"u\">", "<AttrOrder xmlns:xmlns=\"u\">", "<AttrOrder xmlns:=\"u\">",
                     "<AttrOrder Code=\"C\"Quantity=\"5\">",
                 })
            StructuralAfterRoot(doc).ShouldBeTrue(doc);
        // Nested start tags enforce the same grammar when NextTag reads them.
        foreach (var nested in new[] { "<Item Id=\"a\"Count=\"7\">", "<Item Id=\"a\" Id=\"b\">" })
            StructuralAfterNested("<AttrOrder Code=\"C\">" + nested + "</Item></AttrOrder>").ShouldBeTrue(nested);
        // Truncated openers decline through the flag instead of throwing or indexing past the end.
        foreach (var doc in new[] { "<AttrOrder /", "<AttrOrder", "<AttrOrder/", "<?xml version=\"1.0" })
        {
            var r = new CoreXml.Internal.FastXmlReader(Encoding.UTF8.GetBytes(doc));
            ReadOnlySpan<byte> name = default;
            bool threw = false;
            try { name = r.SkipRootOpenTag(); } catch { threw = true; }
            threw.ShouldBeFalse(doc);
            r.StructuralError.ShouldBeTrue(doc);
            name.Length.ShouldBe(0);
        }
        // Legal controls clear the flag, including a self-closing tag: '/' stays outside the attribute
        // region (ReadOpenTag's self-closing exclusion), so it never tokenizes as a bare-name error.
        foreach (var doc in new[] { "<AttrOrder Code=\"C\">", "<AttrOrder Code=\"C\"/>", "<AttrOrder\n Code=\"C\">\n</AttrOrder>", "<AttrOrder xmlns=\"\" Code=\"C\">", "<AttrOrder xmlns:p=\"urn:x\" p:attr=\"1\">" })
            StructuralAfterRoot(doc).ShouldBeFalse(doc);
        var selfClosing = new CoreXml.Internal.FastXmlReader(Encoding.UTF8.GetBytes("<AttrOrder Code=\"C\"/>"));
        selfClosing.SkipRootOpenTag();
        selfClosing.IsSelfClosing.ShouldBeTrue();
        selfClosing.StructuralError.ShouldBeFalse();
    }

    [Test]
    public void ReaderLevel_DuplicateDetection_SurvivesTheHashUpgrade()
    {
        // Review coverage gap: exercise the pairwise→hash upgrade (PairwiseDuplicateCap = 32) and
        // duplicates across the boundary, which small fixed documents never reach.
        static string Region(int attributes, string? extraDuplicate = null)
        {
            var sb = new StringBuilder("<AttrOrder");
            for (int i = 0; i < attributes; i++) sb.Append(" a").Append(i).Append("=\"").Append(i).Append('\"');
            if (extraDuplicate is not null) sb.Append(' ').Append(extraDuplicate);
            return sb.Append('>').ToString();
        }
        // Legal large regions stay accepted after the upgrade seeds.
        StructuralAfterRoot(Region(40)).ShouldBeFalse();
        // A duplicate of an early attribute inserted past the cap is still fatal (cross-boundary).
        StructuralAfterRoot(Region(32, "a5=\"dup\"")).ShouldBeTrue();
        // A duplicate of a pre-upgrade (buffered/seeded) name is fatal on the hash-set path.
        StructuralAfterRoot(Region(40, "a3=\"dup\"")).ShouldBeTrue();
        // A name first introduced after the upgrade is retained and fatal when repeated later
        // (review low: pins retention of post-upgrade additions, not just the seed).
        StructuralAfterRoot(Region(40, "a35=\"dup\"")).ShouldBeTrue();
    }

    [Test]
    public void TruncatedOpenersAndDeclarations_DeclineGracefully()
    {
        // Oracle: reflection reports truncated tokens as XmlProcessingException. Pre-fix the fast path
        // either threw InvalidOperationException ("missing end of tag/declaration") or crashed with
        // IndexOutOfRangeException on '<Name /' at EOF; all now decline through the gate, and the
        // public entry point surfaces reflection's exception instead.
        string[] docs =
        {
            "<AttrOrder Code=\"c\" /",   // EOF after the slash, attributes present
            "<AttrOrder /",             // EOF after the slash (the IndexOutOfRange shape)
            "<AttrOrder",               // bare truncated opener
            "<AttrOrder/",              // '/' swallowed into the name, then EOF
            "<?xml version=\"1.0",      // truncated declaration before any root
            "<?x",                      // minimal truncated declaration
        };
        foreach (var doc in docs)
        {
            Ctx.TryDeserialize(typeof(AttrOrder), Doc(doc), out _).ShouldBeFalse("gate must decline: " + doc);
            Exception? ex = null;
            try { S.Deserialize<AttrOrder>(Doc(doc), Ctx); } catch (Exception e) { ex = e; }
            ex.ShouldBeOfType<XmlProcessingException>(); // never InvalidOperationException or IndexOutOfRangeException
        }
    }

    [Test]
    public void SlashNotFollowedByGt_DeclinesToReflection()
    {
        // Oracle: "Expected '>'." — unchanged family from #358, pinned here so the truncation fix
        // cannot shift it.
        Declines("slash then name", "<AttrOrder Code=\"c\" /x></AttrOrder>", "Expected '>'");
    }
}