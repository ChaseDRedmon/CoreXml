using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Text.Xml.XPath;
using Xunit;
using Xunit.Abstractions;

namespace SystemTextXml.XPath.Tests;

public sealed class P29XPathAllocationAndLexerTests(ITestOutputHelper output)
{
    private const string SampleXml = """
        <root xmlns="urn:default" xmlns:a="urn:alpha" xmlns:b="urn:beta">
          <a:group id="g1"><item code="1" b:tag="x">alpha</item><item code="2">beta</item><item code="3">gamma</item></a:group>
          <a:group id="g2"><item code="4" b:tag="y">delta</item><item code="5">epsilon</item><item code="6">zeta</item></a:group>
          <a:group id="g3"><item code="7" b:tag="z">eta</item><item code="8">theta</item><item code="9">iota</item></a:group>
        </root>
        """;

    [Fact]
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
        Assert.Equal(8, pathExpr.EvaluateNodeSet(xdoc.RootNode).Count);
        Assert.Equal(14.0, descExpr.EvaluateNumber(xdoc.RootNode));
        Assert.Equal("XYrXZXdXYrX-XYrXZXdXYrX", translateExpr.EvaluateString(xdoc.RootNode));

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++)
        {
            _ = pathExpr.EvaluateNodeSet(xdoc.RootNode);
            _ = descExpr.EvaluateNumber(xdoc.RootNode);
            _ = translateExpr.EvaluateString(xdoc.RootNode);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        output.WriteLine($"XPath 10x multi-eval allocated: {allocated} bytes (baseline: 132080)");
        // Baseline: 132,080 bytes
        Assert.True(allocated < 65_000, $"XPath 10x multi-eval allocated {allocated} bytes (expected < 65,000).");
    }

    [Fact]
    public void XPathLexer_NcName_And_XmlXPathValue_Equality_MatchNormativeRules()
    {
        using XmlDocument doc = XmlDocument.Parse("<root/>");
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);

        // Valid BMP XML 1.0 NameStart/NameChars
        Assert.NotNull(XmlXPathExpression.Compile("/\u00C0\u00B7\u0300")); // À·̀
        Assert.NotNull(XmlXPathExpression.Compile("/\u3042\u203F\u2040")); // あ‿⁀

        // Valid supplementary-plane XML 1.0 5e NameStartChar (U+10000..U+EFFFF)
        Assert.NotNull(XmlXPathExpression.Compile("/\U00010400\U00020000"));

        // Non-NCName Unicode letters (char.IsLetter == true, but NOT XML 1.0 NameStartChar/NameChar)
        Assert.Throws<XmlXPathException>(() => XmlXPathExpression.Compile("/\u00B5")); // U+00B5 MICRO SIGN
        Assert.Throws<XmlXPathException>(() => XmlXPathExpression.Compile("/\u00AA")); // U+00AA FEMININE ORDINAL INDICATOR
        Assert.Throws<XmlXPathException>(() => XmlXPathExpression.Compile("/a\u00BA")); // U+00BA MASCULINE ORDINAL INDICATOR

        // Valid NameChar that is NOT valid NameStartChar
        Assert.Throws<XmlXPathException>(() => XmlXPathExpression.Compile("/\u00B7")); // middle dot
        Assert.Throws<XmlXPathException>(() => XmlXPathExpression.Compile("/\u0300")); // combining grave accent
        Assert.Throws<XmlXPathException>(() => XmlXPathExpression.Compile("/\u037E")); // Greek question mark

        // Surrogate-aware substring & translate without StringBuilder/List<Rune>
        Assert.Equal("😀", XmlXPathExpression.Compile("substring('A😀B', 2, 1)").EvaluateString(xdoc.RootNode));
        Assert.Equal("A😎B", XmlXPathExpression.Compile("translate('A😀B', '😀', '😎')").EvaluateString(xdoc.RootNode));

        // XmlXPathValue IEquatable<T> across all kinds
        XmlXPathValue vNum1 = XmlXPathValue.FromNumber(42.0);
        XmlXPathValue vNum2 = XmlXPathValue.FromNumber(42.0);
        XmlXPathValue vNaN1 = XmlXPathValue.FromNumber(double.NaN);
        XmlXPathValue vNaN2 = XmlXPathValue.FromNumber(double.NaN);
        XmlXPathValue vBool = XmlXPathValue.FromBoolean(true);
        XmlXPathValue vStr = XmlXPathValue.FromString("42");

        Assert.True(vNum1.Equals(vNum2));
        Assert.True(vNum1 == vNum2);
        Assert.False(vNum1 != vNum2);
        Assert.Equal(vNum1.GetHashCode(), vNum2.GetHashCode());
        Assert.True(vNaN1.Equals(vNaN2));
        Assert.Equal(vNaN1.GetHashCode(), vNaN2.GetHashCode());
        Assert.False(vNum1.Equals(vStr));
        Assert.False(vBool.Equals(XmlXPathValue.FromBoolean(false)));
        Assert.True(XmlXPathValue.FromNode(xdoc.RootNode) == XmlXPathValue.FromNode(xdoc.RootNode));
        Assert.Equal(
            XmlXPathValue.FromNode(xdoc.RootNode).GetHashCode(),
            XmlXPathValue.FromNodeSet([xdoc.RootNode]).GetHashCode());
    }
}
