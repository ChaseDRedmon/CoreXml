using CoreXml;
using CoreXml.Dom;
using CoreXml.XPath;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.XPath.Tests;

public sealed class P29XPathAllocationAndLexerTests
{
    private const string SampleXml = """
        <root xmlns="urn:default" xmlns:a="urn:alpha" xmlns:b="urn:beta">
          <a:group id="g1"><item code="1" b:tag="x">alpha</item><item code="2">beta</item><item code="3">gamma</item></a:group>
          <a:group id="g2"><item code="4" b:tag="y">delta</item><item code="5">epsilon</item><item code="6">zeta</item></a:group>
          <a:group id="g3"><item code="7" b:tag="z">eta</item><item code="8">theta</item><item code="9">iota</item></a:group>
        </root>
        """;

    [Test]
    public void XPathEvaluation_Allocations_AreBounded()
    {
        using XmlDocument doc = XmlDocument.Parse(SampleXml);
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);
        XmlNamespaceContext ns = new XmlNamespaceContext()
            .AddNamespace("d", "urn:default")
            .AddNamespace("a", "urn:alpha")
            .AddNamespace("b", "urn:beta");

        XmlXPathExpression pathExpr = XmlXPathExpression.Compile("/d:root/a:group/d:item[@code >= 2]", ns);
        XmlXPathExpression descExpr = XmlXPathExpression.Compile("count(//d:item) + string-length(translate(//d:item[1], 'abcde', 'ABCDE'))", ns);
        XmlXPathExpression translateExpr = XmlXPathExpression.Compile("translate('abracadabra-abracadabra', 'abc', 'XYZ')");

        // Warmup
        pathExpr.EvaluateNodeSet(xdoc.RootNode).Count.ShouldBe(8);
        descExpr.EvaluateNumber(xdoc.RootNode).ShouldBe(14.0);
        translateExpr.EvaluateString(xdoc.RootNode).ShouldBe("XYrXZXdXYrX-XYrXZXdXYrX");

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++)
        {
            _ = pathExpr.EvaluateNodeSet(xdoc.RootNode);
            _ = descExpr.EvaluateNumber(xdoc.RootNode);
            _ = translateExpr.EvaluateString(xdoc.RootNode);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        TestContext.Out.WriteLine($"XPath 10x multi-eval allocated: {allocated} bytes (baseline: 132080)");
        // Baseline: 132,080 bytes
        (allocated < 65_000).ShouldBeTrue($"XPath 10x multi-eval allocated {allocated} bytes (expected < 65,000).");
    }

    [Test]
    public void XPathLexer_NcName_And_XmlXPathValue_Equality_MatchNormativeRules()
    {
        using XmlDocument doc = XmlDocument.Parse("<root/>");
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);

        // Valid BMP XML 1.0 NameStart/NameChars
        XmlXPathExpression.Compile("/\u00C0\u00B7\u0300").ShouldNotBeNull(); // À·̀
        XmlXPathExpression.Compile("/\u3042\u203F\u2040").ShouldNotBeNull(); // あ‿⁀

        // Valid supplementary-plane XML 1.0 5e NameStartChar (U+10000..U+EFFFF)
        XmlXPathExpression.Compile("/\U00010400\U00020000").ShouldNotBeNull();

        // Non-NCName Unicode letters (char.IsLetter == true, but NOT XML 1.0 NameStartChar/NameChar)
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPathExpression.Compile("/\u00B5")); // U+00B5 MICRO SIGN
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPathExpression.Compile("/\u00AA")); // U+00AA FEMININE ORDINAL INDICATOR
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPathExpression.Compile("/a\u00BA")); // U+00BA MASCULINE ORDINAL INDICATOR

        // Valid NameChar that is NOT valid NameStartChar
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPathExpression.Compile("/\u00B7")); // middle dot
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPathExpression.Compile("/\u0300")); // combining grave accent
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPathExpression.Compile("/\u037E")); // Greek question mark

        // Surrogate-aware substring & translate without StringBuilder/List<Rune>
        XmlXPathExpression.Compile("substring('A😀B', 2, 1)").EvaluateString(xdoc.RootNode).ShouldBe("😀");
        XmlXPathExpression.Compile("translate('A😀B', '😀', '😎')").EvaluateString(xdoc.RootNode).ShouldBe("A😎B");

        // XmlXPathValue IEquatable<T> across all kinds
        XmlXPathValue vNum1 = XmlXPathValue.FromNumber(42.0);
        XmlXPathValue vNum2 = XmlXPathValue.FromNumber(42.0);
        XmlXPathValue vNaN1 = XmlXPathValue.FromNumber(double.NaN);
        XmlXPathValue vNaN2 = XmlXPathValue.FromNumber(double.NaN);
        XmlXPathValue vBool = XmlXPathValue.FromBoolean(true);
        XmlXPathValue vStr = XmlXPathValue.FromString("42");

        vNum1.Equals(vNum2).ShouldBeTrue();
        (vNum1 == vNum2).ShouldBeTrue();
        (vNum1 != vNum2).ShouldBeFalse();
        vNum2.GetHashCode().ShouldBe(vNum1.GetHashCode());
        vNaN1.Equals(vNaN2).ShouldBeTrue();
        vNaN2.GetHashCode().ShouldBe(vNaN1.GetHashCode());
        vNum1.Equals(vStr).ShouldBeFalse();
        vBool.Equals(XmlXPathValue.FromBoolean(false)).ShouldBeFalse();
        (XmlXPathValue.FromNode(xdoc.RootNode) == XmlXPathValue.FromNode(xdoc.RootNode)).ShouldBeTrue();
        XmlXPathValue.FromNodeSet([xdoc.RootNode]).GetHashCode().ShouldBe(            XmlXPathValue.FromNode(xdoc.RootNode).GetHashCode());
    }
}
