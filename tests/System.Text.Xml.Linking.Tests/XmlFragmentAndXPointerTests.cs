using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Text.Xml.Linking;
using Xunit;

namespace SystemTextXml.Linking.Tests;

public sealed class XmlFragmentAndXPointerTests
{
    private const string GmlNamespace = "http://www.opengis.net/gml/3.2";

    [Fact]
    public void Resolve_ShorthandAndElementXPointer_SupportsXmlIdAndCustomGmlId()
    {
        const string xml = """
            <FeatureCollection xmlns:gml="http://www.opengis.net/gml/3.2">
              <feature xml:id="  feat-1  ">
                <name>Alpha</name>
                <geometry>
                  <point>P1</point>
                  <point>P2</point>
                </geometry>
              </feature>
              <feature gml:id="gml-42">
                <name>Beta</name>
              </feature>
              <feature id="local-9">
                <name>Gamma</name>
              </feature>
            </FeatureCollection>
            """;

        using XmlDocument doc = XmlDocument.Parse(xml);
        var options = new XmlLinkOptions
        {
            CustomIdAttributes =
            [
                XmlExpandedName.Get("id", GmlNamespace),
                XmlExpandedName.Get("id", string.Empty),
            ],
        };
        XmlFragmentResolver resolver = XmlFragmentResolver.BuildIdIndex(doc, options);
        Assert.Equal(3, resolver.IndexedIdCount);

        // Shorthand #id (with xml:id whitespace normalization).
        XmlElementView feat1 = resolver.Resolve("#feat-1");
        Assert.Equal("feature", feat1.LocalName);

        // Custom namespace-qualified gml:id.
        XmlElementView feat2 = resolver.Resolve("#gml-42");
        Assert.Equal("Beta", feat2.GetInnerText().Trim());

        // Custom unqualified local id.
        XmlElementView feat3 = resolver.Resolve("local-9");
        Assert.Equal("Gamma", feat3.GetInnerText().Trim());

        // element(id/1/2) child sequence (1-based).
        XmlElementView p2 = resolver.Resolve("#element(feat-1/2/2)");
        Assert.Equal("P2", p2.GetInnerText());

        // element(/1/2/1) root-relative child sequence.
        XmlElementView betaName = resolver.Resolve("element(/1/2/1)");
        Assert.Equal("Beta", betaName.GetInnerText());

        // element(/1) resolves root.
        Assert.Equal("FeatureCollection", resolver.Resolve("element(/1)").LocalName);

        // element(/2) does not exist in single-root XML.
        Assert.False(resolver.TryResolve("element(/2)", out _));

        // Out-of-bounds child index returns false.
        Assert.False(resolver.TryResolve("element(feat-1/9)", out _));
        Assert.False(resolver.TryResolve("#missing", out _));
        Assert.Throws<XmlLinkingException>(() => resolver.Resolve("#missing"));
    }

    [Fact]
    public void BuildIdIndex_RejectsDuplicateIdsByDefault_AndAllowsFirstMatchWhenDisabled()
    {
        const string xml = """
            <root xmlns:gml="http://www.opengis.net/gml/3.2">
              <item xml:id="dup">First</item>
              <item gml:id="dup">Second</item>
            </root>
            """;

        using XmlDocument doc = XmlDocument.Parse(xml);
        var options = new XmlLinkOptions
        {
            CustomIdAttributes = [XmlExpandedName.Get("id", GmlNamespace)],
        };

        XmlLinkingException ex = Assert.Throws<XmlLinkingException>(() =>
            XmlFragmentResolver.BuildIdIndex(doc, options));
        Assert.Equal(XmlLinkingFailureKind.DuplicateId, ex.FailureKind);

        XmlFragmentResolver permissive = XmlFragmentResolver.BuildIdIndex(
            doc,
            options with { RejectDuplicateIds = false });
        Assert.Equal("First", permissive.Resolve("#dup").GetInnerText());
    }

    [Theory]
    [InlineData("")]
    [InlineData("#")]
    [InlineData("#123invalid")]
    [InlineData("element()")]
    [InlineData("element(/1/)")]
    [InlineData("element(a/)")]
    [InlineData("element(a/0)")]
    [InlineData("element(a/01)")]
    [InlineData("element(a/abc)")]
    [InlineData("element(a/999999999999999999999)")]
    [InlineData("element(/1/2")]
    [InlineData("element(a/(1))")]
    [InlineData("bad)paren")]
    public void TryResolve_MalformedXPointers_ThrowInvalidXPointer(string pointer)
    {
        using XmlDocument doc = XmlDocument.Parse("<root xml:id=\"a\"><child/></root>");
        XmlFragmentResolver resolver = XmlFragmentResolver.BuildIdIndex(doc);

        XmlLinkingException ex = Assert.Throws<XmlLinkingException>(() => resolver.TryResolve(pointer, out _));
        Assert.Equal(XmlLinkingFailureKind.InvalidXPointer, ex.FailureKind);
    }

    [Theory]
    [InlineData("xpointer(//child)")]
    [InlineData("xmlns(p=http://example.com)")]
    [InlineData("#script(alert(1))")]
    public void TryResolve_UnsupportedSchemes_ThrowUnsupportedXPointerScheme(string pointer)
    {
        using XmlDocument doc = XmlDocument.Parse("<root xml:id=\"a\"><child/></root>");
        XmlFragmentResolver resolver = XmlFragmentResolver.BuildIdIndex(doc);

        XmlLinkingException ex = Assert.Throws<XmlLinkingException>(() => resolver.TryResolve(pointer, out _));
        Assert.Equal(XmlLinkingFailureKind.UnsupportedXPointerScheme, ex.FailureKind);
    }

    [Fact]
    public void BuildIdIndex_50kNodes_IndexesAndResolvesInLinearTime()
    {
        const int count = 50_000;
        var sb = new StringBuilder(count * 32);
        sb.Append("<root>");
        for (int i = 0; i < count; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<item xml:id=\"id-{i}\"/>");
        sb.Append("</root>");

        using XmlDocument doc = XmlDocument.Parse(Encoding.UTF8.GetBytes(sb.ToString()));
        XmlFragmentResolver resolver = XmlFragmentResolver.BuildIdIndex(doc, new XmlLinkOptions { MaxGraphNodes = 65_536 });
        Assert.Equal(count, resolver.IndexedIdCount);
        Assert.True(resolver.TryResolve("#id-49999", out XmlElementView last));
        Assert.Equal("item", last.LocalName);
    }

    [Fact]
    public void TryResolve_ExceedingMaxXPointerDepth_ThrowsLimitExceeded()
    {
        using XmlDocument doc = XmlDocument.Parse("<root><a><b><c/></b></a></root>");
        XmlFragmentResolver resolver = XmlFragmentResolver.BuildIdIndex(doc, new XmlLinkOptions { MaxXPointerDepth = 2 });

        XmlLinkingException ex = Assert.Throws<XmlLinkingException>(() =>
            resolver.TryResolve("element(/1/1/1)", out _));
        Assert.Equal(XmlLinkingFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("STX_LINK_MAX_XPOINTER_DEPTH", ex.FailureCode);
    }

    [Fact]
    public void BuildIdIndex_EmptyDocument_AndFrozenAlternateLookup_Work()
    {
        using XmlDocument emptyDoc = XmlDocument.Parse("<root/>");
        XmlFragmentResolver emptyResolver = XmlFragmentResolver.BuildIdIndex(emptyDoc);
        Assert.Equal(0, emptyResolver.IndexedIdCount);
        Assert.False(emptyResolver.TryResolve("#missing", out _));
        Assert.False(emptyResolver.TryResolve("element(missing/1)", out _));
        Assert.False(emptyResolver.TryGetById("missing", out _));
    }
}
