using System.Text;
using System.Text.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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
        Assert.False(Ctx.TryDeserialize(typeof(AttrOrder), Doc(doc), out _), label + ": gate must decline");
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize<AttrOrder>(Doc(doc), Ctx));
        Assert.StartsWith(messagePrefix, ex.Message);
    }

    private static void AcceptedMatchesReflection(string doc)
    {
        var fast = S.Deserialize<AttrOrder>(Doc(doc), Ctx)!;
        var reflection = S.Deserialize<AttrOrder>(new MemoryStream(Doc(doc)), Options)!;
        Assert.NotNull(fast);
        Assert.Equal(reflection.Code, fast.Code);
        Assert.Equal(reflection.OptionalCode, fast.OptionalCode);
        Assert.Equal(reflection.Items.Count, fast.Items.Count);
    }

    [Fact]
    public void WellFormed_SelfClosing_And_Multiline_Controls_MatchReflection()
    {
        AcceptedMatchesReflection("<AttrOrder Code=\"C\" OptionalCode=\"o\"></AttrOrder>");
        // Trailing '/' sits outside the attribute region (ReadOpenTag's self-closing exclusion): a
        // legitimate self-closing tag with attributes must stay accepted, and nested values must agree.
        var doc = "<AttrOrder Code=\"C\"><Items><Item Id=\"a\" Count=\"7\"/></Items></AttrOrder>";
        var fast = S.Deserialize<AttrOrder>(Doc(doc), Ctx)!;
        var reflection = S.Deserialize<AttrOrder>(new MemoryStream(Doc(doc)), Options)!;
        Assert.Equal(reflection.Code, fast.Code);
        Assert.Single(fast.Items);
        Assert.Equal(reflection.Items[0].Id, fast.Items[0].Id);
        Assert.Equal(reflection.Items[0].Count, fast.Items[0].Count);
        // 'S*' newlines and indentation between attributes are legal whitespace.
        AcceptedMatchesReflection("<AttrOrder\n  Code=\"C\"\n  OptionalCode=\"opt\">\n</AttrOrder>");
    }

    [Fact]
    public void AdjacentAttributesWithoutWhitespace_DeclineToReflection()
    {
        // Oracle: "Whitespace required between attributes." — root level (was accepted pre-fix).
        Declines("root adjacent", "<AttrOrder Code=\"C\"Quantity=\"5\"></AttrOrder>", "Whitespace required between attributes");
        // Nested variant declines through the element loop's structural-error check.
        Declines("nested adjacent", "<AttrOrder Code=\"C\"><Items><AttrItem Id=\"a\"Count=\"7\"></AttrItem></Items></AttrOrder>", "Whitespace required between attributes");
    }

    [Fact]
    public void DuplicateAttributeNames_DeclineToReflection()
    {
        // Oracle: "Duplicate attribute name." — mapped, unmapped and declaration duplicates (were accepted pre-fix).
        Declines("duplicate Code", "<AttrOrder Code=\"A\" Code=\"B\"></AttrOrder>", "Duplicate attribute name");
        Declines("duplicate Quantity", "<AttrOrder Code=\"C\" Quantity=\"9\" Quantity=\"5\"></AttrOrder>", "Duplicate attribute name");
        Declines("duplicate declaration", "<AttrOrder xmlns:p=\"u1\" xmlns:p=\"u2\" Code=\"C\"></AttrOrder>", "Duplicate attribute name");
        // Nested duplicate declines through the element loop.
        Declines("nested duplicate", "<AttrOrder Code=\"C\"><Items><AttrItem Id=\"a\" Id=\"b\"></AttrItem></Items></AttrOrder>", "Duplicate attribute name");
    }

    [Fact]
    public void InvalidQNameAttributeShapes_DeclineToReflection()
    {
        // Oracle: "Invalid XML name character." for the empty-prefix, empty-local and empty-name tokens.
        Declines("empty name", "<AttrOrder =\"x\" Code=\"C\"></AttrOrder>", "Invalid XML name character");
        Declines("leading colon", "<AttrOrder :=\"x\" Code=\"C\"></AttrOrder>", "Invalid XML name character");
        Declines("trailing colon", "<AttrOrder p:=\"x\" Code=\"C\"></AttrOrder>", "Invalid XML name character");
    }

    [Fact]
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

    [Fact]
    public void UnboundAttributePrefix_DeclinesToReflection()
    {
        // Baseline from #357/#358 kept intact by this hardening pass.
        Declines("unbound prefix", "<AttrOrder p:x=\"1\" Code=\"C\"></AttrOrder>", "Undeclared namespace prefix");
    }

    [Fact]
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
            Assert.False(Ctx.TryDeserialize(typeof(AttrOrder), Doc(doc), out _), "gate must decline: " + doc);
            Exception? ex = null;
            try { S.Deserialize<AttrOrder>(Doc(doc), Ctx); } catch (Exception e) { ex = e; }
            Assert.IsType<XmlProcessingException>(ex); // never InvalidOperationException or IndexOutOfRangeException
        }
    }

    [Fact]
    public void SlashNotFollowedByGt_DeclinesToReflection()
    {
        // Oracle: "Expected '>'." — unchanged family from #358, pinned here so the truncation fix
        // cannot shift it.
        Declines("slash then name", "<AttrOrder Code=\"c\" /x></AttrOrder>", "Expected '>'");
    }
}