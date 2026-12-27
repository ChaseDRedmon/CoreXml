using System.Globalization;
using System.Text;
using CoreXml.Dom;
using CoreXml.Linking;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Linking.Tests;

public sealed class XLinkGraphTests
{
    [Test]
    public void Parse_SimpleLink_ExtractsAllAttributesAndChildTitles()
    {
        const string xml = """
            <root xmlns:xlink="http://www.w3.org/1999/xlink" xml:base="https://docs.example.com/base/doc.xml">
              <ref xlink:type="simple"
                   xlink:href="chapter1.xml#intro"
                   xlink:role="urn:role:chapter"
                   xlink:arcrole="urn:arc:next"
                   xlink:title="Chapter One"
                   xlink:show="embed"
                   xlink:actuate="onLoad">
                <label xlink:type="title" xml:lang="en">English Title</label>
              </ref>
              <emptyRef xlink:type="simple" xlink:show="new" xlink:actuate="onRequest"/>
            </root>
            """;

        XLinkGraph graph = XLinkGraph.Parse(Encoding.UTF8.GetBytes(xml));

        graph.SimpleLinks.Count.ShouldBe(2);
        XLinkSimpleLink first = graph.SimpleLinks[0];
        first.Href.ShouldBe("chapter1.xml#intro");
        first.ResolvedUri.ShouldBe("https://docs.example.com/base/chapter1.xml#intro");
        first.Role.ShouldBe("urn:role:chapter");
        first.ArcRole.ShouldBe("urn:arc:next");
        first.Title.ShouldBe("Chapter One");
        first.Show.ShouldBe(XLinkShow.Embed);
        first.Actuate.ShouldBe(XLinkActuate.OnLoad);
        first.Titles.ShouldHaveSingleItem();
        first.Titles[0].Text.ShouldBe("English Title");
        first.Titles[0].Language.ShouldBe("en");

        // XLink 1.1: simple link with missing href is allowed and leaves Href/ResolvedUri null.
        XLinkSimpleLink second = graph.SimpleLinks[1];
        second.Href.ShouldBeNull();
        second.ResolvedUri.ShouldBeNull();
        second.Show.ShouldBe(XLinkShow.New);
        second.Actuate.ShouldBe(XLinkActuate.OnRequest);
    }

    [Test]
    public void Parse_ExtendedLink_ExtractsLocatorsResourcesArcsAndTitles()
    {
        const string xml = """
            <pkg xmlns:xlink="http://www.w3.org/1999/xlink">
              <link xlink:type="extended" xlink:role="urn:role:bundle" xlink:title="Bundle">
                <t xlink:type="title" xml:lang="fr">Lien</t>
                <loc xlink:type="locator" xlink:href="#n1" xlink:label="A" xlink:role="urn:r:src" xlink:title="Node A"/>
                <loc xlink:type="locator" xlink:href="other.xml#n2" xlink:label="B"/>
                <res xlink:type="resource" xlink:label="L" xlink:role="urn:r:local">local text</res>
                <arc xlink:type="arc" xlink:from="A" xlink:to="B" xlink:arcrole="urn:arc:dep" xlink:show="replace" xlink:actuate="onRequest"/>
                <arc xlink:type="arc" xlink:from="L" xlink:to="A" xlink:arcrole="urn:arc:dep" xlink:show="other" xlink:actuate="other"/>
              </link>
            </pkg>
            """;

        XLinkGraph graph = XLinkGraph.Parse(Encoding.UTF8.GetBytes(xml));

        graph.ExtendedLinks.ShouldHaveSingleItem();
        XLinkExtendedLink ext = graph.ExtendedLinks[0];
        ext.Role.ShouldBe("urn:role:bundle");
        ext.Title.ShouldBe("Bundle");
        ext.Titles.ShouldHaveSingleItem();
        ext.Titles[0].Text.ShouldBe("Lien");
        ext.Titles[0].Language.ShouldBe("fr");
        ext.Locators.Count.ShouldBe(2);
        ext.Resources.ShouldHaveSingleItem();
        ext.Resources[0].TextContent.ShouldBe("local text");
        ext.Arcs.Count.ShouldBe(2);
        graph.ArcCount.ShouldBe(2);

        IReadOnlyList<XLinkArc> fromA = graph.GetOutgoingArcs("A");
        fromA.ShouldHaveSingleItem();
        fromA[0].To.ShouldBe("B");
        fromA[0].Show.ShouldBe(XLinkShow.Replace);
        fromA[0].Actuate.ShouldBe(XLinkActuate.OnRequest);
    }

    [Test]
    public void ResolveArcOverrides_PriorityAndProhibitionSemantics_WorkWithAttributesAndHooks()
    {
        const string xml = """
            <root xmlns:xlink="http://www.w3.org/1999/xlink">
              <link xlink:type="extended">
                <arc xlink:type="arc" xlink:from="A" xlink:to="B" xlink:arcrole="urn:arc:sum" priority="1" use="optional"/>
                <arc xlink:type="arc" xlink:from="A" xlink:to="B" xlink:arcrole="urn:arc:sum" priority="5" use="prohibited"/>
                <arc xlink:type="arc" xlink:from="A" xlink:to="C" xlink:arcrole="urn:arc:sum" priority="1" use="optional"/>
                <arc xlink:type="arc" xlink:from="A" xlink:to="C" xlink:arcrole="urn:arc:sum" priority="2" use="optional" xlink:title="Winner"/>
                <arc xlink:type="arc" xlink:from="A" xlink:to="D" xlink:arcrole="urn:arc:other" priority="1"/>
              </link>
            </root>
            """;

        XLinkGraph graph = XLinkGraph.Parse(Encoding.UTF8.GetBytes(xml));

        // Attribute-based resolution: A->B prohibited at priority 5, A->C overridden to priority 2 "Winner", A->D filtered out by arcrole.
        IReadOnlyList<XLinkArc> effective = graph.ResolveArcOverrides(arcrole: "urn:arc:sum");
        effective.ShouldHaveSingleItem();
        effective[0].To.ShouldBe("C");
        effective[0].Title.ShouldBe("Winner");

        // Hook-based resolution: prohibit A->C explicitly and flip priority so A->B wins.
        IReadOnlyList<XLinkArc> hookResolved = graph.ResolveArcOverrides(
            arcrole: "urn:arc:sum",
            prioritySelector: static a => string.Equals(a.Use, "prohibited", StringComparison.Ordinal) ? 0 : 10,
            isProhibited: static a => string.Equals(a.To, "C", StringComparison.Ordinal));
        hookResolved.ShouldHaveSingleItem();
        hookResolved[0].To.ShouldBe("B");

        // Traversal with applyArcOverrides respects prohibition.
        XLinkTraversalResult result = graph.Traverse("A", arcrole: "urn:arc:sum", applyArcOverrides: true);
        result.Steps.ShouldHaveSingleItem();
        result.Steps[0].ToLabel.ShouldBe("C");
    }

    [Test]
    public void Traverse_DetectsDirectAndIndirectCycles()
    {
        const string directXml = """
            <root xmlns:xlink="http://www.w3.org/1999/xlink">
              <link xlink:type="extended">
                <arc xlink:type="arc" xlink:from="A" xlink:to="A"/>
              </link>
            </root>
            """;

        XLinkGraph direct = XLinkGraph.Parse(Encoding.UTF8.GetBytes(directXml));
        XmlLinkingException ex1 = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() => direct.Traverse("A"));
        ex1.FailureKind.ShouldBe(XmlLinkingFailureKind.CycleDetected);

        const string indirectXml = """
            <root xmlns:xlink="http://www.w3.org/1999/xlink">
              <link xlink:type="extended">
                <arc xlink:type="arc" xlink:from="A" xlink:to="B"/>
                <arc xlink:type="arc" xlink:from="B" xlink:to="C"/>
                <arc xlink:type="arc" xlink:from="C" xlink:to="A"/>
              </link>
            </root>
            """;

        XLinkGraph indirect = XLinkGraph.Parse(Encoding.UTF8.GetBytes(indirectXml));
        XmlLinkingException ex2 = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() => indirect.Traverse("A"));
        ex2.FailureKind.ShouldBe(XmlLinkingFailureKind.CycleDetected);
    }

    [Test]
    public void Traverse_DiamondDagExpansionBomb_EnforcesMaxExpandedLinks()
    {
        // L0 -> 10x L1_i -> 10x L2_j -> 10x L3_k -> 10x L4_m (10^4 paths if unbounded).
        var sb = new StringBuilder();
        sb.Append("<root xmlns:xlink=\"http://www.w3.org/1999/xlink\"><link xlink:type=\"extended\">");
        for (int i = 0; i < 10; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<arc xlink:type=\"arc\" xlink:from=\"L0\" xlink:to=\"L1_{i}\"/>");
        for (int i = 0; i < 10; i++)
            for (int j = 0; j < 10; j++)
                sb.Append(CultureInfo.InvariantCulture, $"<arc xlink:type=\"arc\" xlink:from=\"L1_{i}\" xlink:to=\"L2_{j}\"/>");
        for (int j = 0; j < 10; j++)
            for (int k = 0; k < 10; k++)
                sb.Append(CultureInfo.InvariantCulture, $"<arc xlink:type=\"arc\" xlink:from=\"L2_{j}\" xlink:to=\"L3_{k}\"/>");
        sb.Append("</link></root>");

        XLinkGraph graph = XLinkGraph.Parse(Encoding.UTF8.GetBytes(sb.ToString()));
        var options = new XmlLinkOptions { MaxLinkDepth = 16, MaxExpandedLinks = 250 };

        XmlLinkingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() => graph.Traverse("L0", options));
        ex.FailureKind.ShouldBe(XmlLinkingFailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("CXML_LINK_MAX_EXPANDED");
    }

    [Test]
    public void Traverse_EnforcesMaxLinkDepth_AndParseEnforcesMaxGraphNodesAndMaxArcs()
    {
        const string chainXml = """
            <root xmlns:xlink="http://www.w3.org/1999/xlink">
              <link xlink:type="extended">
                <arc xlink:type="arc" xlink:from="N0" xlink:to="N1"/>
                <arc xlink:type="arc" xlink:from="N1" xlink:to="N2"/>
                <arc xlink:type="arc" xlink:from="N2" xlink:to="N3"/>
              </link>
            </root>
            """;

        XLinkGraph graph = XLinkGraph.Parse(Encoding.UTF8.GetBytes(chainXml));
        XmlLinkingException depthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() =>
            graph.Traverse("N0", new XmlLinkOptions { MaxLinkDepth = 2 }));
        depthEx.FailureKind.ShouldBe(XmlLinkingFailureKind.LimitExceeded);
        depthEx.FailureCode.ShouldBe("CXML_LINK_MAX_DEPTH");

        XmlLinkingException nodesEx = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() =>
            XLinkGraph.Parse(Encoding.UTF8.GetBytes(chainXml), new XmlLinkOptions { MaxGraphNodes = 2 }));
        nodesEx.FailureKind.ShouldBe(XmlLinkingFailureKind.LimitExceeded);
        nodesEx.FailureCode.ShouldBe("CXML_LINK_MAX_NODES");

        XmlLinkingException arcsEx = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() =>
            XLinkGraph.Parse(Encoding.UTF8.GetBytes(chainXml), new XmlLinkOptions { MaxArcs = 2 }));
        arcsEx.FailureKind.ShouldBe(XmlLinkingFailureKind.LimitExceeded);
        arcsEx.FailureCode.ShouldBe("CXML_LINK_MAX_ARCS");
    }

    [Test]
    public void Parse_RejectsDtdFailClosed()
    {
        const string dtdXml = """
            <!DOCTYPE root [<!ENTITY lol "x">]>
            <root xmlns:xlink="http://www.w3.org/1999/xlink">
              <a xlink:type="simple" xlink:href="#x"/>
            </root>
            """;

        XmlLinkingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() =>
            XLinkGraph.Parse(Encoding.UTF8.GetBytes(dtdXml)));
        ex.FailureKind.ShouldBe(XmlLinkingFailureKind.InvalidDocument);
    }

    [Test]
    public void Parse_ExistingXmlDocument_WithBaseUriOverride_ResolvesRelativeHrefs()
    {
        const string xml = """
            <root xmlns:xlink="http://www.w3.org/1999/xlink">
              <a xlink:type="simple" xlink:href="target.xml"/>
            </root>
            """;
        using XmlDocument doc = XmlDocument.Parse(xml);
        XLinkGraph graph = XLinkGraph.Parse(doc, new XmlLinkOptions { BaseUri = "https://example.org/dir/index.xml" });
        graph.SimpleLinks.ShouldHaveSingleItem();
        graph.SimpleLinks[0].ResolvedUri.ShouldBe("https://example.org/dir/target.xml");
    }

    [Test]
    public void Parse_Utf8WithBaseUri_PreservesNestedXmlBase()
    {
        const string xml = """
            <root xmlns:xlink="http://www.w3.org/1999/xlink">
              <section xml:base="nested/">
                <a xlink:type="simple" xlink:href="item.xml"/>
              </section>
              <section xml:base="https://other.example.net/v2/">
                <b xlink:type="simple" xlink:href="leaf.xml"/>
              </section>
            </root>
            """;

        XLinkGraph graph = XLinkGraph.Parse(
            Encoding.UTF8.GetBytes(xml),
            new XmlLinkOptions { BaseUri = "https://example.org/root/doc.xml" });

        graph.SimpleLinks.Count.ShouldBe(2);
        graph.SimpleLinks[0].ResolvedUri.ShouldBe("https://example.org/root/nested/item.xml");
        graph.SimpleLinks[1].ResolvedUri.ShouldBe("https://other.example.net/v2/leaf.xml");
    }

    [Test]
    public void WildcardFromArcs_AreScopedPerExtendedLink_AcrossGetOutgoingTraverseAndOverrides()
    {
        const string xml = """
            <root xmlns:xlink="http://www.w3.org/1999/xlink">
              <link xlink:type="extended" xlink:title="A">
                <loc xlink:type="locator" xlink:href="#a" xlink:label="onlyA"/>
                <loc xlink:type="locator" xlink:href="#a2" xlink:label="onlyA"/>
                <res xlink:type="resource" xlink:label="shared">local-shared-A</res>
                <arc xlink:type="arc" xlink:to="targetA" xlink:arcrole="urn:arc:r1" priority="1" xlink:title="wildA"/>
                <arc xlink:type="arc" xlink:from="onlyA" xlink:to="explicitA" xlink:arcrole="urn:arc:r2" xlink:title="expA"/>
              </link>
              <link xlink:type="extended" xlink:title="B">
                <loc xlink:type="locator" xlink:href="#b" xlink:label="onlyB"/>
                <loc xlink:type="locator" xlink:href="#s" xlink:label="shared"/>
                <arc xlink:type="arc" xlink:from="" xlink:to="targetB" xlink:arcrole="urn:arc:r1" xlink:title="wildB"/>
                <arc xlink:type="arc" xlink:from="" xlink:to="targetA" xlink:arcrole="urn:arc:r1" priority="99" use="prohibited" xlink:title="prohibitInB"/>
              </link>
              <link xlink:type="extended" xlink:title="C-no-wildcards">
                <loc xlink:type="locator" xlink:href="#c" xlink:label="onlyC"/>
                <arc xlink:type="arc" xlink:from="onlyC" xlink:to="targetC" xlink:arcrole="urn:arc:r1" xlink:title="expC"/>
              </link>
              <link xlink:type="extended" xlink:title="D-wildcard-no-labels">
                <arc xlink:type="arc" xlink:to="orphanTarget" xlink:arcrole="urn:arc:r1" xlink:title="wildD"/>
              </link>
              <link xlink:type="extended" xlink:title="E-explicit-without-locator">
                <arc xlink:type="arc" xlink:from="unlabeled" xlink:to="targetU" xlink:arcrole="urn:arc:r1" xlink:title="expU"/>
              </link>
            </root>
            """;

        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        using XmlDocument dom = XmlDocument.Parse(utf8);
        foreach (XLinkGraph graph in new[] { XLinkGraph.Parse(utf8), XLinkGraph.Parse(dom) })
        {
            // Label solely in A receives A's wildcard ONCE (despite duplicate loc label) + A's explicit arc, sorted by document order.
            IReadOnlyList<XLinkArc> fromOnlyA = graph.GetOutgoingArcs("onlyA");
            fromOnlyA.Select(static a => a.Title!).ToArray().ShouldBe(["wildA", "expA"]);

            // Label solely in B receives ONLY B's wildcard arcs (never A's or D's).
            IReadOnlyList<XLinkArc> fromOnlyB = graph.GetOutgoingArcs("onlyB");
            fromOnlyB.Select(static a => a.Title!).ToArray().ShouldBe(["wildB", "prohibitInB"]);

            // Label defined in BOTH A and B receives A's wildcard then B's wildcards in document order.
            IReadOnlyList<XLinkArc> fromShared = graph.GetOutgoingArcs("shared");
            fromShared.Select(static a => a.Title!).ToArray().ShouldBe(["wildA", "wildB", "prohibitInB"]);

            // Label in C (no wildcards) receives only C's explicit arc.
            graph.GetOutgoingArcs("onlyC").Select(static a => a.Title!).ToArray().ShouldBe(["expC"]);

            // Label referenced only in explicit from (no local locator/resource) receives no wildcards.
            graph.GetOutgoingArcs("unlabeled").Select(static a => a.Title!).ToArray().ShouldBe(["expU"]);

            // Label defined in neither receives nothing.
            graph.GetOutgoingArcs("nonexistent").ShouldBeEmpty();

            // ResolveArcOverrides: B's prohibited wildcard to targetA MUST NOT suppress A's wildcard to targetA.
            IReadOnlyList<XLinkArc> resolvedR1 = graph.ResolveArcOverrides(arcrole: "urn:arc:r1");
            resolvedR1.Select(static a => a.Title!).ToArray().ShouldBe(["wildA", "wildB", "expC", "wildD", "expU"]);

            // Traverse with applyArcOverrides: false vs true and arcrole filtering.
            XLinkTraversalResult tOnlyANoOverride = graph.Traverse("onlyA", arcrole: "urn:arc:r1", applyArcOverrides: false);
            tOnlyANoOverride.Steps.Select(static s => s.ToLabel).ToArray().ShouldBe(["targetA"]);

            XLinkTraversalResult tOnlyAOverride = graph.Traverse("onlyA", arcrole: "urn:arc:r1", applyArcOverrides: true);
            tOnlyAOverride.Steps.Select(static s => s.ToLabel).ToArray().ShouldBe(["targetA"]);

            XLinkTraversalResult tOnlyBOverride = graph.Traverse("onlyB", arcrole: "urn:arc:r1", applyArcOverrides: true);
            tOnlyBOverride.Steps.Select(static s => s.ToLabel).ToArray().ShouldBe(["targetB"]);

            // Traverse emits sibling edges in its reverse-push loop order.
            XLinkTraversalResult tSharedOverride = graph.Traverse("shared", arcrole: "urn:arc:r1", applyArcOverrides: true);
            tSharedOverride.Steps.Select(static s => s.ToLabel).ToArray().ShouldBe(["targetB", "targetA"]);

            XLinkTraversalResult tSharedNoOverride = graph.Traverse("shared", arcrole: "urn:arc:r1", applyArcOverrides: false);
            tSharedNoOverride.Steps.Select(static s => s.ToLabel).ToArray().ShouldBe(["targetA", "targetB", "targetA"]);

            graph.Traverse("nonexistent", applyArcOverrides: true).Steps.ShouldBeEmpty();
        }
    }

    [Test]
    public void WildcardFromArcs_SameExtendedLink_OverrideAndProhibitWorks()
    {
        const string xml = """
            <root xmlns:xlink="http://www.w3.org/1999/xlink">
              <link xlink:type="extended">
                <loc xlink:type="locator" xlink:href="#s" xlink:label="S"/>
                <arc xlink:type="arc" xlink:to="T1" priority="1" use="optional" xlink:title="low"/>
                <arc xlink:type="arc" xlink:to="T1" priority="5" use="prohibited" xlink:title="block"/>
                <arc xlink:type="arc" xlink:to="T2" priority="1" xlink:title="old"/>
                <arc xlink:type="arc" xlink:to="T2" priority="2" xlink:title="new"/>
              </link>
            </root>
            """;

        XLinkGraph graph = XLinkGraph.Parse(Encoding.UTF8.GetBytes(xml));
        IReadOnlyList<XLinkArc> resolved = graph.ResolveArcOverrides();
        resolved.Select(static a => a.Title!).ToArray().ShouldBe(["new"]);

        XLinkTraversalResult trav = graph.Traverse("S", applyArcOverrides: true);
        trav.Steps.Select(static s => s.ToLabel).ToArray().ShouldBe(["T2"]);
    }

    [Test]
    public void ParseStreaming_MatchesDomParse_OnComplexNamespacesBaseTitlesAndAttributes()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <!-- leading comment -->
            <root xmlns:xlink="http://www.w3.org/1999/xlink" xml:base="https://example.org/a/b.xml">
              <ignored gml:id="x" xmlns:gml="http://www.opengis.net/gml/3.2" data-x="1"/>
              <shadowed xmlns:xlink="http://not-xlink.example.org">
                <fake xlink:type="simple" xlink:href="should-ignore.xml"/>
              </shadowed>
              <late xl:type="simple" xl:href="item&amp;1.xml" xl:role="r" xl:arcrole="ar" xl:title="t&amp;t" xl:show="embed" xl:actuate="onLoad" xmlns:xl="http://www.w3.org/1999/xlink">
                <label xl:type="title" xml:lang="de">Titel &amp; Mehr</label>
              </late>
              <emptyHref xlink:type="simple" xlink:href=""/>
              <noHref xlink:type="simple"/>
              <section xml:base="sub/">
                <ext xlink:type="extended" xlink:role="extRole" xlink:title="extTitle">
                  <et xlink:type="title" xml:lang="en">Ext Title</et>
                  <loc xlink:type="locator" xlink:href="loc.xml#frag" xlink:label="L1" xlink:role="lr" xlink:title="lt">
                    <lt xlink:type="title" xml:lang="es">Loc<![CDATA[ & ]]>Title</lt>
                  </loc>
                  <res xlink:type="resource" xlink:label="R1" xlink:role="rr" xlink:title="rt">before <b>mid</b><rt xlink:type="title" xml:lang="it">ResTitle</rt><![CDATA[ after]]></res>
                  <arc xlink:type="arc" xlink:from="L1" xlink:to="R1" xlink:arcrole="urn:a" xlink:title="at" xlink:show="new" xlink:actuate="onRequest" priority=" +7 " use="optional">
                    <at xlink:type="title" xml:lang="ja">ArcTitle</at>
                  </arc>
                  <arc xlink:type="arc" xlink:to="L1" priority="-3" use="prohibited"/>
                  <arc xlink:type="arc" xlink:from="R1" xlink:to="L1" priority="notanint" use="custom"/>
                </ext>
              </section>
              <resetBase xml:base="">
                <rel xlink:type="simple" xlink:href="top.xml"/>
              </resetBase>
            </root>
            """;

        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        using XmlDocument dom = XmlDocument.Parse(utf8);
        XLinkGraph streamGraph = XLinkGraph.Parse(utf8);
        XLinkGraph domGraph = XLinkGraph.Parse(dom);

        streamGraph.ScannedNodeCount.ShouldBe(domGraph.ScannedNodeCount);
        streamGraph.ArcCount.ShouldBe(domGraph.ArcCount);
        streamGraph.SimpleLinks.Count.ShouldBe(domGraph.SimpleLinks.Count);
        for (int i = 0; i < domGraph.SimpleLinks.Count; i++)
        {
            XLinkSimpleLink d = domGraph.SimpleLinks[i];
            XLinkSimpleLink s = streamGraph.SimpleLinks[i];
            s.Href.ShouldBe(d.Href);
            s.ResolvedUri.ShouldBe(d.ResolvedUri);
            s.Role.ShouldBe(d.Role);
            s.ArcRole.ShouldBe(d.ArcRole);
            s.Title.ShouldBe(d.Title);
            s.Show.ShouldBe(d.Show);
            s.Actuate.ShouldBe(d.Actuate);
            s.Titles.Select(static t => (t.Text, t.Language)).ShouldBe(d.Titles.Select(static t => (t.Text, t.Language)));
        }

        streamGraph.ExtendedLinks.Count.ShouldBe(domGraph.ExtendedLinks.Count);
        XLinkExtendedLink de = domGraph.ExtendedLinks[0];
        XLinkExtendedLink se = streamGraph.ExtendedLinks[0];
        se.Role.ShouldBe(de.Role);
        se.Title.ShouldBe(de.Title);
        se.Titles.Select(static t => (t.Text, t.Language)).ShouldBe(de.Titles.Select(static t => (t.Text, t.Language)));
        se.Locators.Count.ShouldBe(de.Locators.Count);
        se.Locators[0].Href.ShouldBe(de.Locators[0].Href);
        se.Locators[0].ResolvedUri.ShouldBe(de.Locators[0].ResolvedUri);
        se.Locators[0].Label.ShouldBe(de.Locators[0].Label);
        se.Locators[0].Titles.Select(static t => (t.Text, t.Language)).ShouldBe(de.Locators[0].Titles.Select(static t => (t.Text, t.Language)));
        se.Resources.Count.ShouldBe(de.Resources.Count);
        se.Resources[0].TextContent.ShouldBe(de.Resources[0].TextContent);
        se.Resources[0].Titles.Select(static t => (t.Text, t.Language)).ShouldBe(de.Resources[0].Titles.Select(static t => (t.Text, t.Language)));
        se.Arcs.Count.ShouldBe(de.Arcs.Count);
        for (int i = 0; i < de.Arcs.Count; i++)
        {
            XLinkArc da = de.Arcs[i];
            XLinkArc sa = se.Arcs[i];
            sa.From.ShouldBe(da.From);
            sa.To.ShouldBe(da.To);
            sa.ArcRole.ShouldBe(da.ArcRole);
            sa.Title.ShouldBe(da.Title);
            sa.Show.ShouldBe(da.Show);
            sa.Actuate.ShouldBe(da.Actuate);
            sa.Order.ShouldBe(da.Order);
            sa.Priority.ShouldBe(da.Priority);
            sa.Use.ShouldBe(da.Use);
            sa.Titles.Select(static t => (t.Text, t.Language)).ShouldBe(da.Titles.Select(static t => (t.Text, t.Language)));
        }

        // GetOutgoingArcs ordering matches between streaming and DOM parse.
        streamGraph.GetOutgoingArcs("L1").Select(static a => a.Order).ShouldBe(            domGraph.GetOutgoingArcs("L1").Select(static a => a.Order));
        streamGraph.GetOutgoingArcs("R1").Select(static a => a.Order).ShouldBe(            domGraph.GetOutgoingArcs("R1").Select(static a => a.Order));
    }

    [Test]
    public void ParseStreaming_RejectsExceedingMaxDocumentBytesAndUnboundPrefix()
    {
        byte[] xml = Encoding.UTF8.GetBytes("<root xmlns:xlink=\"http://www.w3.org/1999/xlink\"><a xlink:type=\"simple\" xlink:href=\"#x\"/></root>");
        XmlLinkingException sizeEx = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() =>
            XLinkGraph.Parse(xml, new XmlLinkOptions { MaxDocumentBytes = 10 }));
        sizeEx.FailureKind.ShouldBe(XmlLinkingFailureKind.InvalidDocument);
        sizeEx.FailureCode.ShouldBe("CXML_LINK_INVALID_DOCUMENT");

        byte[] unbound = Encoding.UTF8.GetBytes("<root><a unbound:attr=\"1\"/></root>");
        XmlLinkingException nsEx = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() => XLinkGraph.Parse(unbound));
        nsEx.FailureKind.ShouldBe(XmlLinkingFailureKind.InvalidDocument);
        nsEx.FailureCode.ShouldBe("CXML_LINK_INVALID_DOCUMENT");
    }
}
