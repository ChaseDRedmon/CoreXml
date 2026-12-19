using System.Globalization;
using System.Text;
using System.Text.Xml.Dom;
using System.Text.Xml.Linking;
using Xunit;

namespace SystemTextXml.Linking.Tests;

public sealed class XLinkGraphTests
{
    [Fact]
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

        Assert.Equal(2, graph.SimpleLinks.Count);
        XLinkSimpleLink first = graph.SimpleLinks[0];
        Assert.Equal("chapter1.xml#intro", first.Href);
        Assert.Equal("https://docs.example.com/base/chapter1.xml#intro", first.ResolvedUri);
        Assert.Equal("urn:role:chapter", first.Role);
        Assert.Equal("urn:arc:next", first.ArcRole);
        Assert.Equal("Chapter One", first.Title);
        Assert.Equal(XLinkShow.Embed, first.Show);
        Assert.Equal(XLinkActuate.OnLoad, first.Actuate);
        Assert.Single(first.Titles);
        Assert.Equal("English Title", first.Titles[0].Text);
        Assert.Equal("en", first.Titles[0].Language);

        // XLink 1.1: simple link with missing href is allowed and leaves Href/ResolvedUri null.
        XLinkSimpleLink second = graph.SimpleLinks[1];
        Assert.Null(second.Href);
        Assert.Null(second.ResolvedUri);
        Assert.Equal(XLinkShow.New, second.Show);
        Assert.Equal(XLinkActuate.OnRequest, second.Actuate);
    }

    [Fact]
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

        Assert.Single(graph.ExtendedLinks);
        XLinkExtendedLink ext = graph.ExtendedLinks[0];
        Assert.Equal("urn:role:bundle", ext.Role);
        Assert.Equal("Bundle", ext.Title);
        Assert.Single(ext.Titles);
        Assert.Equal("Lien", ext.Titles[0].Text);
        Assert.Equal("fr", ext.Titles[0].Language);
        Assert.Equal(2, ext.Locators.Count);
        Assert.Single(ext.Resources);
        Assert.Equal("local text", ext.Resources[0].TextContent);
        Assert.Equal(2, ext.Arcs.Count);
        Assert.Equal(2, graph.ArcCount);

        IReadOnlyList<XLinkArc> fromA = graph.GetOutgoingArcs("A");
        Assert.Single(fromA);
        Assert.Equal("B", fromA[0].To);
        Assert.Equal(XLinkShow.Replace, fromA[0].Show);
        Assert.Equal(XLinkActuate.OnRequest, fromA[0].Actuate);
    }

    [Fact]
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
        Assert.Single(effective);
        Assert.Equal("C", effective[0].To);
        Assert.Equal("Winner", effective[0].Title);

        // Hook-based resolution: prohibit A->C explicitly and flip priority so A->B wins.
        IReadOnlyList<XLinkArc> hookResolved = graph.ResolveArcOverrides(
            arcrole: "urn:arc:sum",
            prioritySelector: static a => string.Equals(a.Use, "prohibited", StringComparison.Ordinal) ? 0 : 10,
            isProhibited: static a => string.Equals(a.To, "C", StringComparison.Ordinal));
        Assert.Single(hookResolved);
        Assert.Equal("B", hookResolved[0].To);

        // Traversal with applyArcOverrides respects prohibition.
        XLinkTraversalResult result = graph.Traverse("A", arcrole: "urn:arc:sum", applyArcOverrides: true);
        Assert.Single(result.Steps);
        Assert.Equal("C", result.Steps[0].ToLabel);
    }

    [Fact]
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
        XmlLinkingException ex1 = Assert.Throws<XmlLinkingException>(() => direct.Traverse("A"));
        Assert.Equal(XmlLinkingFailureKind.CycleDetected, ex1.FailureKind);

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
        XmlLinkingException ex2 = Assert.Throws<XmlLinkingException>(() => indirect.Traverse("A"));
        Assert.Equal(XmlLinkingFailureKind.CycleDetected, ex2.FailureKind);
    }

    [Fact]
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

        XmlLinkingException ex = Assert.Throws<XmlLinkingException>(() => graph.Traverse("L0", options));
        Assert.Equal(XmlLinkingFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("STX_LINK_MAX_EXPANDED", ex.FailureCode);
    }

    [Fact]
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
        XmlLinkingException depthEx = Assert.Throws<XmlLinkingException>(() =>
            graph.Traverse("N0", new XmlLinkOptions { MaxLinkDepth = 2 }));
        Assert.Equal(XmlLinkingFailureKind.LimitExceeded, depthEx.FailureKind);
        Assert.Equal("STX_LINK_MAX_DEPTH", depthEx.FailureCode);

        XmlLinkingException nodesEx = Assert.Throws<XmlLinkingException>(() =>
            XLinkGraph.Parse(Encoding.UTF8.GetBytes(chainXml), new XmlLinkOptions { MaxGraphNodes = 2 }));
        Assert.Equal(XmlLinkingFailureKind.LimitExceeded, nodesEx.FailureKind);
        Assert.Equal("STX_LINK_MAX_NODES", nodesEx.FailureCode);

        XmlLinkingException arcsEx = Assert.Throws<XmlLinkingException>(() =>
            XLinkGraph.Parse(Encoding.UTF8.GetBytes(chainXml), new XmlLinkOptions { MaxArcs = 2 }));
        Assert.Equal(XmlLinkingFailureKind.LimitExceeded, arcsEx.FailureKind);
        Assert.Equal("STX_LINK_MAX_ARCS", arcsEx.FailureCode);
    }

    [Fact]
    public void Parse_RejectsDtdFailClosed()
    {
        const string dtdXml = """
            <!DOCTYPE root [<!ENTITY lol "x">]>
            <root xmlns:xlink="http://www.w3.org/1999/xlink">
              <a xlink:type="simple" xlink:href="#x"/>
            </root>
            """;

        XmlLinkingException ex = Assert.Throws<XmlLinkingException>(() =>
            XLinkGraph.Parse(Encoding.UTF8.GetBytes(dtdXml)));
        Assert.Equal(XmlLinkingFailureKind.InvalidDocument, ex.FailureKind);
    }

    [Fact]
    public void Parse_ExistingXmlDocument_WithBaseUriOverride_ResolvesRelativeHrefs()
    {
        const string xml = """
            <root xmlns:xlink="http://www.w3.org/1999/xlink">
              <a xlink:type="simple" xlink:href="target.xml"/>
            </root>
            """;
        using XmlDocument doc = XmlDocument.Parse(xml);
        XLinkGraph graph = XLinkGraph.Parse(doc, new XmlLinkOptions { BaseUri = "https://example.org/dir/index.xml" });
        Assert.Single(graph.SimpleLinks);
        Assert.Equal("https://example.org/dir/target.xml", graph.SimpleLinks[0].ResolvedUri);
    }

    [Fact]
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

        Assert.Equal(2, graph.SimpleLinks.Count);
        Assert.Equal("https://example.org/root/nested/item.xml", graph.SimpleLinks[0].ResolvedUri);
        Assert.Equal("https://other.example.net/v2/leaf.xml", graph.SimpleLinks[1].ResolvedUri);
    }

    [Fact]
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
            Assert.Equal(["wildA", "expA"], fromOnlyA.Select(static a => a.Title!).ToArray());

            // Label solely in B receives ONLY B's wildcard arcs (never A's or D's).
            IReadOnlyList<XLinkArc> fromOnlyB = graph.GetOutgoingArcs("onlyB");
            Assert.Equal(["wildB", "prohibitInB"], fromOnlyB.Select(static a => a.Title!).ToArray());

            // Label defined in BOTH A and B receives A's wildcard then B's wildcards in document order.
            IReadOnlyList<XLinkArc> fromShared = graph.GetOutgoingArcs("shared");
            Assert.Equal(["wildA", "wildB", "prohibitInB"], fromShared.Select(static a => a.Title!).ToArray());

            // Label in C (no wildcards) receives only C's explicit arc.
            Assert.Equal(["expC"], graph.GetOutgoingArcs("onlyC").Select(static a => a.Title!).ToArray());

            // Label referenced only in explicit from (no local locator/resource) receives no wildcards.
            Assert.Equal(["expU"], graph.GetOutgoingArcs("unlabeled").Select(static a => a.Title!).ToArray());

            // Label defined in neither receives nothing.
            Assert.Empty(graph.GetOutgoingArcs("nonexistent"));

            // ResolveArcOverrides: B's prohibited wildcard to targetA MUST NOT suppress A's wildcard to targetA.
            IReadOnlyList<XLinkArc> resolvedR1 = graph.ResolveArcOverrides(arcrole: "urn:arc:r1");
            Assert.Equal(["wildA", "wildB", "expC", "wildD", "expU"], resolvedR1.Select(static a => a.Title!).ToArray());

            // Traverse with applyArcOverrides: false vs true and arcrole filtering.
            XLinkTraversalResult tOnlyANoOverride = graph.Traverse("onlyA", arcrole: "urn:arc:r1", applyArcOverrides: false);
            Assert.Equal(["targetA"], tOnlyANoOverride.Steps.Select(static s => s.ToLabel).ToArray());

            XLinkTraversalResult tOnlyAOverride = graph.Traverse("onlyA", arcrole: "urn:arc:r1", applyArcOverrides: true);
            Assert.Equal(["targetA"], tOnlyAOverride.Steps.Select(static s => s.ToLabel).ToArray());

            XLinkTraversalResult tOnlyBOverride = graph.Traverse("onlyB", arcrole: "urn:arc:r1", applyArcOverrides: true);
            Assert.Equal(["targetB"], tOnlyBOverride.Steps.Select(static s => s.ToLabel).ToArray());

            // Traverse emits sibling edges in its reverse-push loop order.
            XLinkTraversalResult tSharedOverride = graph.Traverse("shared", arcrole: "urn:arc:r1", applyArcOverrides: true);
            Assert.Equal(["targetB", "targetA"], tSharedOverride.Steps.Select(static s => s.ToLabel).ToArray());

            XLinkTraversalResult tSharedNoOverride = graph.Traverse("shared", arcrole: "urn:arc:r1", applyArcOverrides: false);
            Assert.Equal(["targetA", "targetB", "targetA"], tSharedNoOverride.Steps.Select(static s => s.ToLabel).ToArray());

            Assert.Empty(graph.Traverse("nonexistent", applyArcOverrides: true).Steps);
        }
    }

    [Fact]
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
        Assert.Equal(["new"], resolved.Select(static a => a.Title!).ToArray());

        XLinkTraversalResult trav = graph.Traverse("S", applyArcOverrides: true);
        Assert.Equal(["T2"], trav.Steps.Select(static s => s.ToLabel).ToArray());
    }

    [Fact]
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

        Assert.Equal(domGraph.ScannedNodeCount, streamGraph.ScannedNodeCount);
        Assert.Equal(domGraph.ArcCount, streamGraph.ArcCount);
        Assert.Equal(domGraph.SimpleLinks.Count, streamGraph.SimpleLinks.Count);
        for (int i = 0; i < domGraph.SimpleLinks.Count; i++)
        {
            XLinkSimpleLink d = domGraph.SimpleLinks[i];
            XLinkSimpleLink s = streamGraph.SimpleLinks[i];
            Assert.Equal(d.Href, s.Href);
            Assert.Equal(d.ResolvedUri, s.ResolvedUri);
            Assert.Equal(d.Role, s.Role);
            Assert.Equal(d.ArcRole, s.ArcRole);
            Assert.Equal(d.Title, s.Title);
            Assert.Equal(d.Show, s.Show);
            Assert.Equal(d.Actuate, s.Actuate);
            Assert.Equal(d.Titles.Select(static t => (t.Text, t.Language)), s.Titles.Select(static t => (t.Text, t.Language)));
        }

        Assert.Equal(domGraph.ExtendedLinks.Count, streamGraph.ExtendedLinks.Count);
        XLinkExtendedLink de = domGraph.ExtendedLinks[0];
        XLinkExtendedLink se = streamGraph.ExtendedLinks[0];
        Assert.Equal(de.Role, se.Role);
        Assert.Equal(de.Title, se.Title);
        Assert.Equal(de.Titles.Select(static t => (t.Text, t.Language)), se.Titles.Select(static t => (t.Text, t.Language)));
        Assert.Equal(de.Locators.Count, se.Locators.Count);
        Assert.Equal(de.Locators[0].Href, se.Locators[0].Href);
        Assert.Equal(de.Locators[0].ResolvedUri, se.Locators[0].ResolvedUri);
        Assert.Equal(de.Locators[0].Label, se.Locators[0].Label);
        Assert.Equal(de.Locators[0].Titles.Select(static t => (t.Text, t.Language)), se.Locators[0].Titles.Select(static t => (t.Text, t.Language)));
        Assert.Equal(de.Resources.Count, se.Resources.Count);
        Assert.Equal(de.Resources[0].TextContent, se.Resources[0].TextContent);
        Assert.Equal(de.Resources[0].Titles.Select(static t => (t.Text, t.Language)), se.Resources[0].Titles.Select(static t => (t.Text, t.Language)));
        Assert.Equal(de.Arcs.Count, se.Arcs.Count);
        for (int i = 0; i < de.Arcs.Count; i++)
        {
            XLinkArc da = de.Arcs[i];
            XLinkArc sa = se.Arcs[i];
            Assert.Equal(da.From, sa.From);
            Assert.Equal(da.To, sa.To);
            Assert.Equal(da.ArcRole, sa.ArcRole);
            Assert.Equal(da.Title, sa.Title);
            Assert.Equal(da.Show, sa.Show);
            Assert.Equal(da.Actuate, sa.Actuate);
            Assert.Equal(da.Order, sa.Order);
            Assert.Equal(da.Priority, sa.Priority);
            Assert.Equal(da.Use, sa.Use);
            Assert.Equal(da.Titles.Select(static t => (t.Text, t.Language)), sa.Titles.Select(static t => (t.Text, t.Language)));
        }

        // GetOutgoingArcs ordering matches between streaming and DOM parse.
        Assert.Equal(
            domGraph.GetOutgoingArcs("L1").Select(static a => a.Order),
            streamGraph.GetOutgoingArcs("L1").Select(static a => a.Order));
        Assert.Equal(
            domGraph.GetOutgoingArcs("R1").Select(static a => a.Order),
            streamGraph.GetOutgoingArcs("R1").Select(static a => a.Order));
    }

    [Fact]
    public void ParseStreaming_RejectsExceedingMaxDocumentBytesAndUnboundPrefix()
    {
        byte[] xml = Encoding.UTF8.GetBytes("<root xmlns:xlink=\"http://www.w3.org/1999/xlink\"><a xlink:type=\"simple\" xlink:href=\"#x\"/></root>");
        XmlLinkingException sizeEx = Assert.Throws<XmlLinkingException>(() =>
            XLinkGraph.Parse(xml, new XmlLinkOptions { MaxDocumentBytes = 10 }));
        Assert.Equal(XmlLinkingFailureKind.InvalidDocument, sizeEx.FailureKind);
        Assert.Equal("STX_LINK_INVALID_DOCUMENT", sizeEx.FailureCode);

        byte[] unbound = Encoding.UTF8.GetBytes("<root><a unbound:attr=\"1\"/></root>");
        XmlLinkingException nsEx = Assert.Throws<XmlLinkingException>(() => XLinkGraph.Parse(unbound));
        Assert.Equal(XmlLinkingFailureKind.InvalidDocument, nsEx.FailureKind);
        Assert.Equal("STX_LINK_INVALID_DOCUMENT", nsEx.FailureCode);
    }
}
