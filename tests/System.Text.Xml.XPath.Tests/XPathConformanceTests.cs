using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Text.Xml.XPath;
using BclXPath = System.Xml.XPath;
using Xunit;

namespace SystemTextXml.XPath.Tests;

public sealed class XPathConformanceTests
{
    private const string SampleXml =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
        "<!-- prolog comment -->" +
        "<?target-pi alpha?>" +
        "<root xmlns=\"urn:default\" xmlns:a=\"urn:alpha\" xmlns:b=\"urn:beta\" xml:lang=\"en-US\" id=\"r0\">" +
        "  <a:group id=\"g1\" code=\"10\">" +
        "    <item id=\"i1\" price=\"12.50\">One<![CDATA[-Two]]></item>" +
        "    <item id=\"i2\" price=\"7.25\" b:tag=\"sale\">Three</item>" +
        "    <!-- mid comment -->" +
        "    <?item-pi beta?>" +
        "  </a:group>" +
        "  <a:group id=\"g2\" code=\"20\" xml:lang=\"fr\">" +
        "    <item id=\"i3\" price=\"3.00\">Four</item>" +
        "    <item id=\"i4\" price=\"100.00\">Five</item>" +
        "  </a:group>" +
        "</root>" +
        "<!-- epilog comment -->";

    private static XmlNamespaceContext CreateSampleNamespaces() =>
        new XmlNamespaceContext()
            .AddNamespace("d", "urn:default")
            .AddNamespace("a", "urn:alpha")
            .AddNamespace("b", "urn:beta");

    [Fact]
    public void AllThirteenAxes_ReturnExactDocumentOrderAndReverseProximityPositions()
    {
        using XmlDocument doc = XmlDocument.Parse(SampleXml, new Utf8XmlReaderOptions
        {
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        });
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);
        XmlNamespaceContext ns = CreateSampleNamespaces();

        // child:: and prolog/epilog comments + PIs under '/'
        IReadOnlyList<XmlXPathNode> topComments = XmlXPathExpression.Compile("/comment()", ns).EvaluateNodeSet(xdoc.RootNode);
        Assert.Equal(2, topComments.Count);
        Assert.Equal(" prolog comment ", topComments[0].StringValue);
        Assert.Equal(" epilog comment ", topComments[1].StringValue);

        IReadOnlyList<XmlXPathNode> topPi = XmlXPathExpression.Compile("/processing-instruction('target-pi')", ns).EvaluateNodeSet(xdoc.RootNode);
        Assert.Single(topPi);
        Assert.Equal("alpha", topPi[0].StringValue);

        // descendant:: and descendant-or-self::
        Assert.Equal(4, XmlXPathExpression.Compile("//d:item", ns).EvaluateNodeSet(xdoc.RootNode).Count);
        Assert.Equal(2, XmlXPathExpression.Compile("/d:root/descendant::a:group", ns).EvaluateNodeSet(xdoc.RootNode).Count);

        // Per-parent predicate evaluation: /d:root/a:group/d:item[1] MUST return i1 AND i3 (not just i1!).
        IReadOnlyList<XmlXPathNode> firstPerGroup = XmlXPathExpression.Compile("/d:root/a:group/d:item[1]", ns).EvaluateNodeSet(xdoc.RootNode);
        Assert.Equal(["i1", "i3"], firstPerGroup.Select(static n => n.TryGetElementView(out XmlElementView e) ? e.GetAttribute("id") ?? string.Empty : string.Empty).ToArray());

        // FilterExpr predicate evaluates in global forward document order: (//d:item)[2] returns i2.
        IReadOnlyList<XmlXPathNode> secondOverall = XmlXPathExpression.Compile("(//d:item)[2]", ns).EvaluateNodeSet(xdoc.RootNode);
        Assert.Single(secondOverall);
        Assert.True(secondOverall[0].TryGetElementView(out XmlElementView i2Elem));
        Assert.Equal("i2", i2Elem.GetAttribute("id"));

        // parent::, self::, ancestor::, ancestor-or-self:: (reverse-axis proximity position!)
        XmlXPathNode i2 = secondOverall[0];
        Assert.Equal("group", XmlXPathExpression.Compile("parent::*", ns).EvaluateNodeSet(i2)[0].LocalName);
        Assert.Equal("item", XmlXPathExpression.Compile("self::*", ns).EvaluateNodeSet(i2)[0].LocalName);
        Assert.Equal("group", XmlXPathExpression.Compile("ancestor::*[1]", ns).EvaluateNodeSet(i2)[0].LocalName);
        Assert.Equal("root", XmlXPathExpression.Compile("ancestor::*[2]", ns).EvaluateNodeSet(i2)[0].LocalName);
        Assert.Equal("item", XmlXPathExpression.Compile("ancestor-or-self::*[1]", ns).EvaluateNodeSet(i2)[0].LocalName);

        // following-sibling:: and preceding-sibling:: (reverse-axis proximity position!)
        XmlXPathNode i4 = XmlXPathExpression.Compile("//d:item[@id='i4']", ns).EvaluateNodeSet(xdoc.RootNode)[0];
        Assert.Equal("i3", XmlXPathExpression.Compile("preceding-sibling::d:item[1]/@id", ns).EvaluateString(i4));
        XmlXPathNode i1 = XmlXPathExpression.Compile("//d:item[@id='i1']", ns).EvaluateNodeSet(xdoc.RootNode)[0];
        Assert.Equal("i2", XmlXPathExpression.Compile("following-sibling::d:item[1]/@id", ns).EvaluateString(i1));

        // following:: and preceding::
        IReadOnlyList<XmlXPathNode> followingItems = XmlXPathExpression.Compile("following::d:item", ns).EvaluateNodeSet(i2);
        Assert.Equal(["i3", "i4"], followingItems.Select(static n => n.TryGetElementView(out XmlElementView e) ? e.GetAttribute("id") ?? string.Empty : string.Empty).ToArray());

        IReadOnlyList<XmlXPathNode> precedingItems = XmlXPathExpression.Compile("preceding::d:item", ns).EvaluateNodeSet(i4);
        Assert.Equal(["i1", "i2", "i3"], precedingItems.Select(static n => n.TryGetElementView(out XmlElementView e) ? e.GetAttribute("id") ?? string.Empty : string.Empty).ToArray());
        // Closest preceding item is position 1 in reverse axis!
        Assert.Equal("i3", XmlXPathExpression.Compile("preceding::d:item[1]/@id", ns).EvaluateString(i4));

        // attribute:: and namespace::
        Assert.Equal("sale", XmlXPathExpression.Compile("attribute::b:tag", ns).EvaluateString(i2));
        Assert.Equal("urn:alpha", XmlXPathExpression.Compile("namespace::a", ns).EvaluateString(i2));
        Assert.Equal("http://www.w3.org/XML/1998/namespace", XmlXPathExpression.Compile("namespace::xml", ns).EvaluateString(i2));

        // Coalesced text node (One + <![CDATA[-Two]]> -> "One-Two")
        Assert.Equal("One-Two", XmlXPathExpression.Compile("text()", ns).EvaluateString(i1));
        Assert.Single(XmlXPathExpression.Compile("text()", ns).EvaluateNodeSet(i1));
    }

    [Fact]
    public void All27CoreFunctions_AndCurrent_MatchW3cXPath10Semantics()
    {
        using XmlDocument doc = XmlDocument.Parse(SampleXml);
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);
        XmlNamespaceContext ns = CreateSampleNamespaces();

        // Node-set functions
        Assert.Equal(4.0, XmlXPathExpression.Compile("count(//d:item)", ns).EvaluateNumber(xdoc.RootNode));
        Assert.Equal("i4", XmlXPathExpression.Compile("(//d:item)[position() = last()]/@id", ns).EvaluateString(xdoc.RootNode));
        Assert.Equal("Three", XmlXPathExpression.Compile("id('i2')", ns).EvaluateString(xdoc.RootNode));
        Assert.Equal(2.0, XmlXPathExpression.Compile("count(id('i1 i3'))", ns).EvaluateNumber(xdoc.RootNode));
        Assert.Equal("group", XmlXPathExpression.Compile("local-name(/d:root/a:group[1])", ns).EvaluateString(xdoc.RootNode));
        Assert.Equal("urn:alpha", XmlXPathExpression.Compile("namespace-uri(/d:root/a:group[1])", ns).EvaluateString(xdoc.RootNode));
        Assert.Equal("a:group", XmlXPathExpression.Compile("name(/d:root/a:group[1])", ns).EvaluateString(xdoc.RootNode));

        // current() inside nested predicate (Schematron pattern!)
        XmlXPathNode g1 = XmlXPathExpression.Compile("//a:group[@id='g1']", ns).EvaluateNodeSet(xdoc.RootNode)[0];
        Assert.True(XmlXPathExpression.Compile("count(//a:group[@code = current()/@code]) = 1", ns).EvaluateBoolean(g1));

        // String functions (including Unicode scalar / surrogate-pair indexing!)
        Assert.Equal("abc", XmlXPathExpression.Compile("concat('a', 'b', 'c')").EvaluateString(xdoc.RootNode));
        Assert.True(XmlXPathExpression.Compile("starts-with('hello', 'he')").EvaluateBoolean(xdoc.RootNode));
        Assert.True(XmlXPathExpression.Compile("contains('hello', 'ell')").EvaluateBoolean(xdoc.RootNode));
        Assert.Equal("1999", XmlXPathExpression.Compile("substring-before('1999/04/01', '/')").EvaluateString(xdoc.RootNode));
        Assert.Equal("04/01", XmlXPathExpression.Compile("substring-after('1999/04/01', '/')").EvaluateString(xdoc.RootNode));
        Assert.Equal("234", XmlXPathExpression.Compile("substring('12345', 1.5, 2.6)").EvaluateString(xdoc.RootNode));
        Assert.Equal("12", XmlXPathExpression.Compile("substring('12345', 0, 3)").EvaluateString(xdoc.RootNode));
        Assert.Equal(string.Empty, XmlXPathExpression.Compile("substring('12345', 0 div 0, 3)").EvaluateString(xdoc.RootNode));
        Assert.Equal(string.Empty, XmlXPathExpression.Compile("substring('12345', -1 div 0, 1 div 0)").EvaluateString(xdoc.RootNode));
        Assert.Equal("12345", XmlXPathExpression.Compile("substring('12345', -1 div 0)").EvaluateString(xdoc.RootNode));
        // Surrogate pair emoji 😀 is 1 Unicode scalar in XPath 1.0!
        Assert.Equal(3.0, XmlXPathExpression.Compile("string-length('A😀B')").EvaluateNumber(xdoc.RootNode));
        Assert.Equal("😀", XmlXPathExpression.Compile("substring('A😀B', 2, 1)").EvaluateString(xdoc.RootNode));
        Assert.Equal("a b c", XmlXPathExpression.Compile("normalize-space('  a \t\r\n b   c  ')").EvaluateString(xdoc.RootNode));
        Assert.Equal("BAr", XmlXPathExpression.Compile("translate('bar', 'abc', 'ABC')").EvaluateString(xdoc.RootNode));
        Assert.Equal("AAA", XmlXPathExpression.Compile("translate('--aaa--', 'abc-', 'ABC')").EvaluateString(xdoc.RootNode));
        Assert.Equal("12", XmlXPathExpression.Compile("string(12)").EvaluateString(xdoc.RootNode));

        // Boolean functions + lang()
        Assert.True(XmlXPathExpression.Compile("true() and not(false()) and boolean('x') and not(boolean(''))").EvaluateBoolean(xdoc.RootNode));
        XmlXPathNode i1 = XmlXPathExpression.Compile("//d:item[@id='i1']", ns).EvaluateNodeSet(xdoc.RootNode)[0];
        XmlXPathNode i3 = XmlXPathExpression.Compile("//d:item[@id='i3']", ns).EvaluateNodeSet(xdoc.RootNode)[0];
        Assert.True(XmlXPathExpression.Compile("lang('en')").EvaluateBoolean(i1));
        Assert.True(XmlXPathExpression.Compile("lang('EN-us')").EvaluateBoolean(i1));
        Assert.False(XmlXPathExpression.Compile("lang('fr')").EvaluateBoolean(i1));
        Assert.True(XmlXPathExpression.Compile("lang('fr')").EvaluateBoolean(i3));
        Assert.False(XmlXPathExpression.Compile("lang('en')").EvaluateBoolean(i3));

        // Number functions + exact W3C XPath 1.0 round()
        Assert.Equal(122.75, XmlXPathExpression.Compile("sum(//d:item/@price)", ns).EvaluateNumber(xdoc.RootNode));
        Assert.Equal(42.5, XmlXPathExpression.Compile("number(' 42.5 ')").EvaluateNumber(xdoc.RootNode));
        Assert.True(double.IsNaN(XmlXPathExpression.Compile("number('+42')").EvaluateNumber(xdoc.RootNode)));
        Assert.Equal(3.0, XmlXPathExpression.Compile("floor(3.9)").EvaluateNumber(xdoc.RootNode));
        Assert.Equal(-4.0, XmlXPathExpression.Compile("floor(-3.1)").EvaluateNumber(xdoc.RootNode));
        Assert.Equal(4.0, XmlXPathExpression.Compile("ceiling(3.1)").EvaluateNumber(xdoc.RootNode));
        Assert.Equal(2.0, XmlXPathExpression.Compile("round(1.5)").EvaluateNumber(xdoc.RootNode));
        Assert.Equal(-1.0, XmlXPathExpression.Compile("round(-1.5)").EvaluateNumber(xdoc.RootNode));
        double negZero = XmlXPathExpression.Compile("round(-0.5)").EvaluateNumber(xdoc.RootNode);
        Assert.True(double.IsNegative(negZero) && negZero == 0.0);
        Assert.Equal("0", XmlXPathExpression.Compile("string(round(-0.5))").EvaluateString(xdoc.RootNode));

        // IEEE 754 precision & ULP edge cases for round() and string(number)
        Assert.Equal(0.0, XmlXPathExpression.Compile("round(0.49999999999999994)").EvaluateNumber(xdoc.RootNode));
        Assert.Equal(4503599627370497.0, XmlXPathExpression.Compile("round(4503599627370497)").EvaluateNumber(xdoc.RootNode));
        Assert.Equal("0.000012345678901234568", XmlXPathValue.FromNumber(1.2345678901234567e-5).AsString());
        Assert.Equal("0.00001234567890123456", XmlXPathValue.FromNumber(1.234567890123456e-5).AsString());

        // default(XmlXPathNode).Kind must fail closed with InvalidOperationException
        Assert.Throws<InvalidOperationException>(() => default(XmlXPathNode).Kind);
    }

    [Fact]
    public void ExistentialComparisons_LexicalDisambiguation_Variables_AndCustomFunctions_Work()
    {
        using XmlDocument doc = XmlDocument.Parse("<div xmlns:x=\"urn:x\"><mod>10</mod><and>5</and><or>2</or><n>1</n><n>2</n><n>3</n></div>");

        // Lexical disambiguation: element names named div, mod, and, or alongside operators!
        Assert.Equal(2.0, doc.EvaluateXPath("/div/mod div /div/and").AsNumber());
        Assert.Equal(1.0, doc.EvaluateXPath("/div/and mod /div/or").AsNumber());
        Assert.True(doc.EvaluateXPath("/div/n = 2 and /div/n != 2").AsBoolean()); // Existential: both true!
        Assert.False(doc.EvaluateXPath("/div/missing = /div/missing").AsBoolean());
        Assert.True(doc.EvaluateXPath("/div/n = true()").AsBoolean()); // NodeSet vs Boolean converts NodeSet via boolean()!

        // Layered variables & custom functions
        var parentCtx = new XmlXPathContext();
        parentCtx.SetVariable("limit", XmlXPathValue.FromNumber(2));
        parentCtx.SetFunction("double-val", static (args, _) => XmlXPathValue.FromNumber(args[0].AsNumber() * 2.0));

        XmlXPathContext childCtx = parentCtx.CreateChildScope();
        childCtx.SetVariable("bonus", XmlXPathValue.FromNumber(10));

        Assert.Equal(14.0, doc.EvaluateXPath("double-val($limit) + $bonus", context: childCtx).AsNumber());
        Assert.Single(doc.SelectNodes("/div/n[. > $limit]", context: childCtx));
    }

    [Theory]
    [InlineData("count(//d:item)")]
    [InlineData("sum(//d:item/@price)")]
    [InlineData("string(//d:item[@id='i1'])")]
    [InlineData("boolean(//d:item[@price > 50])")]
    [InlineData("boolean(//d:item[@price < 2])")]
    [InlineData("concat(//d:item[1]/@id, ':', count(/d:root/a:group/*))")]
    [InlineData("normalize-space(string(/d:root/a:group[1]/d:item[1]))")]
    [InlineData("string-length(//d:item[@b:tag='sale'])")]
    public void DifferentialOracle_MatchesBclXPathDocument(string expr)
    {
        using XmlDocument stxDoc = XmlDocument.Parse(SampleXml);
        XmlNamespaceContext stxNs = CreateSampleNamespaces();
        string stxResult = stxDoc.EvaluateXPath(expr, stxNs).AsString();

        using var reader = new StringReader(SampleXml);
        var bclDoc = new BclXPath.XPathDocument(reader);
        BclXPath.XPathNavigator nav = bclDoc.CreateNavigator();
        var bclNs = new System.Xml.XmlNamespaceManager(nav.NameTable);
        bclNs.AddNamespace("d", "urn:default");
        bclNs.AddNamespace("a", "urn:alpha");
        bclNs.AddNamespace("b", "urn:beta");

        object bclRaw = nav.Evaluate(expr, bclNs);
        string bclResult = bclRaw switch
        {
            bool b => b ? "true" : "false",
            double d => d.ToString(CultureInfo.InvariantCulture),
            string s => s,
            _ => bclRaw.ToString() ?? string.Empty,
        };

        Assert.Equal(bclResult, stxResult);
    }

    [Fact]
    public void QuotasAndBudgets_FailClosed_AndCompiledExpressionIsThreadSafe()
    {
        // Expression length quota
        Assert.Equal(
            XmlXPathFailureKind.LimitExceeded,
            Assert.Throws<XmlXPathException>(() =>
                XmlXPathExpression.Compile("1 + 1 + 1", options: new XmlXPathOptions { MaxExpressionLength = 4 })).FailureKind);

        // AST depth quota
        string deepParens = new string('(', 20) + "1" + new string(')', 20);
        Assert.Equal(
            XmlXPathFailureKind.LimitExceeded,
            Assert.Throws<XmlXPathException>(() =>
                XmlXPathExpression.Compile(deepParens, options: new XmlXPathOptions { MaxAstDepth = 8 })).FailureKind);

        // Step budget quota across evaluations
        using XmlDocument doc = XmlDocument.Parse(SampleXml);
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);
        XmlNamespaceContext ns = CreateSampleNamespaces();
        XmlXPathExpression compiled = XmlXPathExpression.Compile("//d:item[@price > 5]", ns);

        var tinyBudget = new XmlXPathExecutionBudget(3);
        var ctx = new XmlXPathContext { Budget = tinyBudget };
        Assert.Equal(
            XmlXPathFailureKind.LimitExceeded,
            Assert.Throws<XmlXPathException>(() => compiled.EvaluateNodeSet(xdoc.RootNode, ctx)).FailureKind);

        // Thread safety: concurrent evaluation of one compiled expression
        Parallel.For(0, 64, _ =>
        {
            IReadOnlyList<XmlXPathNode> matched = compiled.EvaluateNodeSet(xdoc.RootNode);
            Assert.Equal(3, matched.Count);
        });
    }

    [Fact]
    public void IdFunction_NormalizesXmlIdWhitespacePerW3cSpec()
    {
        const string xml = "<root><a xml:id=\"  foo  \">first</a><b xml:id=\"\tbar\n\">second</b><c xml:id=\"baz\">third</c></root>";
        using XmlDocument doc = XmlDocument.Parse(xml);

        Assert.Equal("first", doc.EvaluateXPath("string(id('foo'))").AsString());
        Assert.Equal("second", doc.EvaluateXPath("string(id('bar'))").AsString());

        IReadOnlyList<XmlXPathNode> both = doc.SelectNodes("id('  foo   bar  ')");
        Assert.Equal(2, both.Count);
        Assert.Equal("a", both[0].LocalName);
        Assert.Equal("b", both[1].LocalName);

        // substring-before / substring-after boundary cases (empty needle, prefix/suffix matches, miss)
        Assert.Equal(string.Empty, doc.EvaluateXPath("substring-before('abc', '')").AsString());
        Assert.Equal(string.Empty, doc.EvaluateXPath("substring-before('abc', 'a')").AsString());
        Assert.Equal("ab", doc.EvaluateXPath("substring-before('abc', 'c')").AsString());
        Assert.Equal(string.Empty, doc.EvaluateXPath("substring-before('abc', 'z')").AsString());

        Assert.Equal("abc", doc.EvaluateXPath("substring-after('abc', '')").AsString());
        Assert.Equal("bc", doc.EvaluateXPath("substring-after('abc', 'a')").AsString());
        Assert.Equal(string.Empty, doc.EvaluateXPath("substring-after('abc', 'c')").AsString());
        Assert.Equal(string.Empty, doc.EvaluateXPath("substring-after('abc', 'z')").AsString());
    }

    [Fact]
    public void EmptyNamespaceContext_Bindings_AreImmutableAndNotMutableDictionary()
    {
        Assert.Empty(XmlNamespaceContext.Empty.Bindings);
        Assert.False(XmlNamespaceContext.Empty.Bindings is Dictionary<string, string>);
        Assert.False(XmlNamespaceContext.Empty.Bindings is IDictionary<string, string> { IsReadOnly: false });
    }
}
