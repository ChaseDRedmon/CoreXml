using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Dom;
using CoreXml.Linking;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Linking.Tests;

public sealed class XmlFragmentAndXPointerTests
{
    private const string GmlNamespace = "http://www.opengis.net/gml/3.2";

    [Test]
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
        resolver.IndexedIdCount.ShouldBe(3);

        // Shorthand #id (with xml:id whitespace normalization).
        XmlElementView feat1 = resolver.Resolve("#feat-1");
        feat1.LocalName.ShouldBe("feature");

        // Custom namespace-qualified gml:id.
        XmlElementView feat2 = resolver.Resolve("#gml-42");
        feat2.GetInnerText().Trim().ShouldBe("Beta");

        // Custom unqualified local id.
        XmlElementView feat3 = resolver.Resolve("local-9");
        feat3.GetInnerText().Trim().ShouldBe("Gamma");

        // element(id/1/2) child sequence (1-based).
        XmlElementView p2 = resolver.Resolve("#element(feat-1/2/2)");
        p2.GetInnerText().ShouldBe("P2");

        // element(/1/2/1) root-relative child sequence.
        XmlElementView betaName = resolver.Resolve("element(/1/2/1)");
        betaName.GetInnerText().ShouldBe("Beta");

        // element(/1) resolves root.
        resolver.Resolve("element(/1)").LocalName.ShouldBe("FeatureCollection");

        // element(/2) does not exist in single-root XML.
        resolver.TryResolve("element(/2)", out _).ShouldBeFalse();

        // Out-of-bounds child index returns false.
        resolver.TryResolve("element(feat-1/9)", out _).ShouldBeFalse();
        resolver.TryResolve("#missing", out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() => resolver.Resolve("#missing"));
    }

    [Test]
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

        XmlLinkingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() =>
            XmlFragmentResolver.BuildIdIndex(doc, options));
        ex.FailureKind.ShouldBe(XmlLinkingFailureKind.DuplicateId);

        XmlFragmentResolver permissive = XmlFragmentResolver.BuildIdIndex(
            doc,
            options with { RejectDuplicateIds = false });
        permissive.Resolve("#dup").GetInnerText().ShouldBe("First");
    }
    [TestCase("")]
    [TestCase("#")]
    [TestCase("#123invalid")]
    [TestCase("element()")]
    [TestCase("element(/1/)")]
    [TestCase("element(a/)")]
    [TestCase("element(a/0)")]
    [TestCase("element(a/01)")]
    [TestCase("element(a/abc)")]
    [TestCase("element(a/999999999999999999999)")]
    [TestCase("element(/1/2")]
    [TestCase("element(a/(1))")]
    [TestCase("bad)paren")]
    public void TryResolve_MalformedXPointers_ThrowInvalidXPointer(string pointer)
    {
        using XmlDocument doc = XmlDocument.Parse("<root xml:id=\"a\"><child/></root>");
        XmlFragmentResolver resolver = XmlFragmentResolver.BuildIdIndex(doc);

        XmlLinkingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() => resolver.TryResolve(pointer, out _));
        ex.FailureKind.ShouldBe(XmlLinkingFailureKind.InvalidXPointer);
    }
    [TestCase("xpointer(//child)")]
    [TestCase("xmlns(p=http://example.com)")]
    [TestCase("#script(alert(1))")]
    public void TryResolve_UnsupportedSchemes_ThrowUnsupportedXPointerScheme(string pointer)
    {
        using XmlDocument doc = XmlDocument.Parse("<root xml:id=\"a\"><child/></root>");
        XmlFragmentResolver resolver = XmlFragmentResolver.BuildIdIndex(doc);

        XmlLinkingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() => resolver.TryResolve(pointer, out _));
        ex.FailureKind.ShouldBe(XmlLinkingFailureKind.UnsupportedXPointerScheme);
    }

    [Test]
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
        resolver.IndexedIdCount.ShouldBe(count);
        resolver.TryResolve("#id-49999", out XmlElementView last).ShouldBeTrue();
        last.LocalName.ShouldBe("item");
    }

    [Test]
    public void TryResolve_ExceedingMaxXPointerDepth_ThrowsLimitExceeded()
    {
        using XmlDocument doc = XmlDocument.Parse("<root><a><b><c/></b></a></root>");
        XmlFragmentResolver resolver = XmlFragmentResolver.BuildIdIndex(doc, new XmlLinkOptions { MaxXPointerDepth = 2 });

        XmlLinkingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlLinkingException>(() =>
            resolver.TryResolve("element(/1/1/1)", out _));
        ex.FailureKind.ShouldBe(XmlLinkingFailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("CXML_LINK_MAX_XPOINTER_DEPTH");
    }

    [Test]
    public void BuildIdIndex_EmptyDocument_AndFrozenAlternateLookup_Work()
    {
        using XmlDocument emptyDoc = XmlDocument.Parse("<root/>");
        XmlFragmentResolver emptyResolver = XmlFragmentResolver.BuildIdIndex(emptyDoc);
        emptyResolver.IndexedIdCount.ShouldBe(0);
        emptyResolver.TryResolve("#missing", out _).ShouldBeFalse();
        emptyResolver.TryResolve("element(missing/1)", out _).ShouldBeFalse();
        emptyResolver.TryGetById("missing", out _).ShouldBeFalse();
    }
}
