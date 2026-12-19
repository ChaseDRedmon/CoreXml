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
}
