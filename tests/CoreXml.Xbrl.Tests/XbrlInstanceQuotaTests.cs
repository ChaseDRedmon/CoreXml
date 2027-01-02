using System.Globalization;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Xbrl.Tests;

[TestFixture]
public sealed class XbrlInstanceQuotaTests
{
    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(int.MinValue)]
    public void XbrlLimits_Validate_RejectsNonPositiveFootnoteAndRelationshipLimits(int invalidValue)
    {
        var fnLimits = new XbrlLimits { MaxFootnoteLinks = invalidValue };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => fnLimits.Validate());

        var relLimits = new XbrlLimits { MaxRelationshipPairs = invalidValue };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => relLimits.Validate());
    }

    [Test]
    public void XbrlLimits_DefaultsAndCloneValidated_PreserveCustomValues()
    {
        XbrlLimits.Default.MaxFootnoteLinks.ShouldBe(100_000);
        XbrlLimits.Default.MaxRelationshipPairs.ShouldBe(100_000);

        var custom = new XbrlLimits { MaxFootnoteLinks = 7, MaxRelationshipPairs = 9 };
        custom.Validate();

        const string minimalInstance = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance"
                        xmlns:link="http://www.xbrl.org/2003/linkbase"
                        xmlns:xlink="http://www.w3.org/1999/xlink"
                        xmlns:eg="urn:stx:eg">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity>
                <xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period>
              </xbrli:context>
              <eg:Item id="f1" contextRef="c1">A</eg:Item>
              <link:footnoteLink xlink:type="extended" xlink:role="http://www.xbrl.org/2003/role/link">
                <link:loc xlink:type="locator" xlink:href="#f1" xlink:label="L"/>
                <link:footnote xlink:type="resource" id="fn1" xlink:label="F" xml:lang="en">Note</link:footnote>
                <link:footnoteArc xlink:type="arc" xlink:from="L" xlink:to="F"/>
              </link:footnoteLink>
            </xbrli:xbrl>
            """;

        XbrlInstance parsed = XbrlInstanceReader.Parse(minimalInstance, custom);
        parsed.Facts.ShouldHaveSingleItem().FootnoteRefs.ShouldBe(["fn1"]);
    }

    [Test]
    public void Parse_FootnoteLinkCartesianBomb_EnforcesExactMaxFootnoteLinksBoundary()
    {
        var sb = new StringBuilder();
        sb.Append("""
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance"
                        xmlns:link="http://www.xbrl.org/2003/linkbase"
                        xmlns:xlink="http://www.w3.org/1999/xlink"
                        xmlns:eg="urn:stx:eg">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity>
                <xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period>
              </xbrli:context>
            """);

        for (int i = 0; i < 10; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<eg:Item id=\"f{i}\" contextRef=\"c1\">Val{i}</eg:Item>");

        // 10 locators x 10 footnotes x 2 arcs = 200 evaluations.
        sb.Append("<link:footnoteLink xlink:type=\"extended\" xlink:role=\"http://www.xbrl.org/2003/role/link\">");
        for (int i = 0; i < 10; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<link:loc xlink:type=\"locator\" xlink:href=\"#f{i}\" xlink:label=\"L\"/>");
        for (int i = 0; i < 10; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<link:footnote xlink:type=\"resource\" id=\"fn{i}\" xlink:label=\"F\" xml:lang=\"en\">Note {i}</link:footnote>");
        sb.Append("<link:footnoteArc xlink:type=\"arc\" xlink:from=\"L\" xlink:to=\"F\" priority=\"1\"/>");
        sb.Append("<link:footnoteArc xlink:type=\"arc\" xlink:from=\"L\" xlink:to=\"F\" priority=\"2\"/>");
        sb.Append("</link:footnoteLink></xbrli:xbrl>");

        string xml = sb.ToString();

        // Exact boundary 200 succeeds and deduplicates winners per (FactId, FootnoteId).
        XbrlInstance ok = XbrlInstanceReader.Parse(xml, new XbrlLimits { MaxFootnoteLinks = 200 });
        ok.Facts.Count.ShouldBe(10);
        for (int i = 0; i < 10; i++)
            ok.Facts[i].FootnoteRefs.Count.ShouldBe(10);

        // 199 fails closed with LimitExceeded + CXML_XBRL_MAX_FOOTNOTE_LINKS.
        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(
            () => XbrlInstanceReader.Parse(xml, new XbrlLimits { MaxFootnoteLinks = 199 }));
        ex.FailureKind.ShouldBe(XbrlFailureKind.LimitExceeded);
        ex.Code.ShouldBe("CXML_XBRL_MAX_FOOTNOTE_LINKS");
    }

    [Test]
    public void Parse_MultipleFootnoteLinks_PreservesPriorityProhibitionAndAccumulatesQuota()
    {
        const string multiLinkXml = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance"
                        xmlns:link="http://www.xbrl.org/2003/linkbase"
                        xmlns:xlink="http://www.w3.org/1999/xlink"
                        xmlns:eg="urn:stx:eg">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity>
                <xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period>
              </xbrli:context>
              <eg:Item id="f1" contextRef="c1">Val</eg:Item>
              <link:footnoteLink xlink:type="extended" xlink:role="http://www.xbrl.org/2003/role/link">
                <link:loc xlink:type="locator" xlink:href="#f1" xlink:label="L1"/>
                <link:footnote xlink:type="resource" id="fn_keep" xlink:label="F_keep" xml:lang="en">Keep</link:footnote>
                <link:footnote xlink:type="resource" id="fn_drop" xlink:label="F_drop" xml:lang="en">Drop</link:footnote>
                <link:footnoteArc xlink:type="arc" xlink:from="L1" xlink:to="F_keep" priority="1" use="prohibited"/>
                <link:footnoteArc xlink:type="arc" xlink:from="L1" xlink:to="F_keep" priority="2"/>
                <link:footnoteArc xlink:type="arc" xlink:from="L1" xlink:to="F_drop" priority="1"/>
              </link:footnoteLink>
              <link:footnoteLink xlink:type="extended" xlink:role="http://www.xbrl.org/2003/role/link">
                <link:loc xlink:type="locator" xlink:href="#f1" xlink:label="L2"/>
                <link:footnote xlink:type="resource" id="fn_keep_override" xlink:label="F_keep2" xml:lang="en">Keep2</link:footnote>
                <link:footnoteArc xlink:type="arc" xlink:from="L2" xlink:to="F_keep2" priority="1"/>
              </link:footnoteLink>
              <link:footnoteLink xlink:type="extended" xlink:role="http://www.xbrl.org/2003/role/link">
                <link:loc xlink:type="locator" xlink:href="#f1" xlink:label="L3"/>
                <link:footnote xlink:type="resource" id="fn_drop_prohibit" xlink:label="F_drop_p" xml:lang="en">DropP</link:footnote>
                <link:footnoteArc xlink:type="arc" xlink:from="L3" xlink:to="F_drop_p" priority="5" use="prohibited"/>
                <link:footnoteArc xlink:type="arc" xlink:from="L3" xlink:to="F_drop_p" priority="3"/>
              </link:footnoteLink>
            </xbrli:xbrl>
            """;

        // Total evaluations across the 3 footnoteLink elements = 3 + 1 + 2 = 6.
        XbrlInstance ok = XbrlInstanceReader.Parse(multiLinkXml, new XbrlLimits { MaxFootnoteLinks = 6 });
        XbrlFact fact = ok.Facts.ShouldHaveSingleItem();
        fact.FootnoteRefs.ShouldBe(["fn_keep", "fn_drop", "fn_keep_override"]);

        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(
            () => XbrlInstanceReader.Parse(multiLinkXml, new XbrlLimits { MaxFootnoteLinks = 5 }));
        ex.FailureKind.ShouldBe(XbrlFailureKind.LimitExceeded);
        ex.Code.ShouldBe("CXML_XBRL_MAX_FOOTNOTE_LINKS");
    }
}
