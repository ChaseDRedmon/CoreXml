using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Dom;
using CoreXml.XPath;
using BclXPath = System.Xml.XPath;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.XPath.Tests;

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

    [Test]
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
        topComments.Count.ShouldBe(2);
        topComments[0].StringValue.ShouldBe(" prolog comment ");
        topComments[1].StringValue.ShouldBe(" epilog comment ");

        IReadOnlyList<XmlXPathNode> topPi = XmlXPathExpression.Compile("/processing-instruction('target-pi')", ns).EvaluateNodeSet(xdoc.RootNode);
        topPi.ShouldHaveSingleItem();
        topPi[0].StringValue.ShouldBe("alpha");

        // descendant:: and descendant-or-self::
        XmlXPathExpression.Compile("//d:item", ns).EvaluateNodeSet(xdoc.RootNode).Count.ShouldBe(4);
        XmlXPathExpression.Compile("/d:root/descendant::a:group", ns).EvaluateNodeSet(xdoc.RootNode).Count.ShouldBe(2);

        // Per-parent predicate evaluation: /d:root/a:group/d:item[1] MUST return i1 AND i3 (not just i1!).
        IReadOnlyList<XmlXPathNode> firstPerGroup = XmlXPathExpression.Compile("/d:root/a:group/d:item[1]", ns).EvaluateNodeSet(xdoc.RootNode);
        firstPerGroup.Select(static n => n.TryGetElementView(out XmlElementView e) ? e.GetAttribute("id") ?? string.Empty : string.Empty).ToArray().ShouldBe(["i1", "i3"]);

        // FilterExpr predicate evaluates in global forward document order: (//d:item)[2] returns i2.
        IReadOnlyList<XmlXPathNode> secondOverall = XmlXPathExpression.Compile("(//d:item)[2]", ns).EvaluateNodeSet(xdoc.RootNode);
        secondOverall.ShouldHaveSingleItem();
        secondOverall[0].TryGetElementView(out XmlElementView i2Elem).ShouldBeTrue();
        i2Elem.GetAttribute("id").ShouldBe("i2");

        // parent::, self::, ancestor::, ancestor-or-self:: (reverse-axis proximity position!)
        XmlXPathNode i2 = secondOverall[0];
        XmlXPathExpression.Compile("parent::*", ns).EvaluateNodeSet(i2)[0].LocalName.ShouldBe("group");
        XmlXPathExpression.Compile("self::*", ns).EvaluateNodeSet(i2)[0].LocalName.ShouldBe("item");
        XmlXPathExpression.Compile("ancestor::*[1]", ns).EvaluateNodeSet(i2)[0].LocalName.ShouldBe("group");
        XmlXPathExpression.Compile("ancestor::*[2]", ns).EvaluateNodeSet(i2)[0].LocalName.ShouldBe("root");
        XmlXPathExpression.Compile("ancestor-or-self::*[1]", ns).EvaluateNodeSet(i2)[0].LocalName.ShouldBe("item");

        // following-sibling:: and preceding-sibling:: (reverse-axis proximity position!)
        XmlXPathNode i4 = XmlXPathExpression.Compile("//d:item[@id='i4']", ns).EvaluateNodeSet(xdoc.RootNode)[0];
        XmlXPathExpression.Compile("preceding-sibling::d:item[1]/@id", ns).EvaluateString(i4).ShouldBe("i3");
        XmlXPathNode i1 = XmlXPathExpression.Compile("//d:item[@id='i1']", ns).EvaluateNodeSet(xdoc.RootNode)[0];
        XmlXPathExpression.Compile("following-sibling::d:item[1]/@id", ns).EvaluateString(i1).ShouldBe("i2");

        // following:: and preceding::
        IReadOnlyList<XmlXPathNode> followingItems = XmlXPathExpression.Compile("following::d:item", ns).EvaluateNodeSet(i2);
        followingItems.Select(static n => n.TryGetElementView(out XmlElementView e) ? e.GetAttribute("id") ?? string.Empty : string.Empty).ToArray().ShouldBe(["i3", "i4"]);

        IReadOnlyList<XmlXPathNode> precedingItems = XmlXPathExpression.Compile("preceding::d:item", ns).EvaluateNodeSet(i4);
        precedingItems.Select(static n => n.TryGetElementView(out XmlElementView e) ? e.GetAttribute("id") ?? string.Empty : string.Empty).ToArray().ShouldBe(["i1", "i2", "i3"]);
        // Closest preceding item is position 1 in reverse axis!
        XmlXPathExpression.Compile("preceding::d:item[1]/@id", ns).EvaluateString(i4).ShouldBe("i3");

        // attribute:: and namespace::
        XmlXPathExpression.Compile("attribute::b:tag", ns).EvaluateString(i2).ShouldBe("sale");
        XmlXPathExpression.Compile("namespace::a", ns).EvaluateString(i2).ShouldBe("urn:alpha");
        XmlXPathExpression.Compile("namespace::xml", ns).EvaluateString(i2).ShouldBe("http://www.w3.org/XML/1998/namespace");

        // Coalesced text node (One + <![CDATA[-Two]]> -> "One-Two")
        XmlXPathExpression.Compile("text()", ns).EvaluateString(i1).ShouldBe("One-Two");
        XmlXPathExpression.Compile("text()", ns).EvaluateNodeSet(i1).ShouldHaveSingleItem();
    }

    [Test]
    public void All27CoreFunctions_AndCurrent_MatchW3cXPath10Semantics()
    {
        using XmlDocument doc = XmlDocument.Parse(SampleXml);
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);
        XmlNamespaceContext ns = CreateSampleNamespaces();

        // Node-set functions
        XmlXPathExpression.Compile("count(//d:item)", ns).EvaluateNumber(xdoc.RootNode).ShouldBe(4.0);
        XmlXPathExpression.Compile("(//d:item)[position() = last()]/@id", ns).EvaluateString(xdoc.RootNode).ShouldBe("i4");
        XmlXPathExpression.Compile("id('i2')", ns).EvaluateString(xdoc.RootNode).ShouldBe("Three");
        XmlXPathExpression.Compile("count(id('i1 i3'))", ns).EvaluateNumber(xdoc.RootNode).ShouldBe(2.0);
        XmlXPathExpression.Compile("local-name(/d:root/a:group[1])", ns).EvaluateString(xdoc.RootNode).ShouldBe("group");
        XmlXPathExpression.Compile("namespace-uri(/d:root/a:group[1])", ns).EvaluateString(xdoc.RootNode).ShouldBe("urn:alpha");
        XmlXPathExpression.Compile("name(/d:root/a:group[1])", ns).EvaluateString(xdoc.RootNode).ShouldBe("a:group");

        // current() inside nested predicate (Schematron pattern!)
        XmlXPathNode g1 = XmlXPathExpression.Compile("//a:group[@id='g1']", ns).EvaluateNodeSet(xdoc.RootNode)[0];
        XmlXPathExpression.Compile("count(//a:group[@code = current()/@code]) = 1", ns).EvaluateBoolean(g1).ShouldBeTrue();

        // String functions (including Unicode scalar / surrogate-pair indexing!)
        XmlXPathExpression.Compile("concat('a', 'b', 'c')").EvaluateString(xdoc.RootNode).ShouldBe("abc");
        XmlXPathExpression.Compile("starts-with('hello', 'he')").EvaluateBoolean(xdoc.RootNode).ShouldBeTrue();
        XmlXPathExpression.Compile("contains('hello', 'ell')").EvaluateBoolean(xdoc.RootNode).ShouldBeTrue();
        XmlXPathExpression.Compile("substring-before('1999/04/01', '/')").EvaluateString(xdoc.RootNode).ShouldBe("1999");
        XmlXPathExpression.Compile("substring-after('1999/04/01', '/')").EvaluateString(xdoc.RootNode).ShouldBe("04/01");
        XmlXPathExpression.Compile("substring('12345', 1.5, 2.6)").EvaluateString(xdoc.RootNode).ShouldBe("234");
        XmlXPathExpression.Compile("substring('12345', 0, 3)").EvaluateString(xdoc.RootNode).ShouldBe("12");
        XmlXPathExpression.Compile("substring('12345', 0 div 0, 3)").EvaluateString(xdoc.RootNode).ShouldBe(string.Empty);
        XmlXPathExpression.Compile("substring('12345', -1 div 0, 1 div 0)").EvaluateString(xdoc.RootNode).ShouldBe(string.Empty);
        XmlXPathExpression.Compile("substring('12345', -1 div 0)").EvaluateString(xdoc.RootNode).ShouldBe("12345");
        // Surrogate pair emoji 😀 is 1 Unicode scalar in XPath 1.0!
        XmlXPathExpression.Compile("string-length('A😀B')").EvaluateNumber(xdoc.RootNode).ShouldBe(3.0);
        XmlXPathExpression.Compile("substring('A😀B', 2, 1)").EvaluateString(xdoc.RootNode).ShouldBe("😀");
        XmlXPathExpression.Compile("normalize-space('  a \t\r\n b   c  ')").EvaluateString(xdoc.RootNode).ShouldBe("a b c");
        XmlXPathExpression.Compile("translate('bar', 'abc', 'ABC')").EvaluateString(xdoc.RootNode).ShouldBe("BAr");
        XmlXPathExpression.Compile("translate('--aaa--', 'abc-', 'ABC')").EvaluateString(xdoc.RootNode).ShouldBe("AAA");
        XmlXPathExpression.Compile("string(12)").EvaluateString(xdoc.RootNode).ShouldBe("12");

        // Boolean functions + lang()
        XmlXPathExpression.Compile("true() and not(false()) and boolean('x') and not(boolean(''))").EvaluateBoolean(xdoc.RootNode).ShouldBeTrue();
        XmlXPathNode i1 = XmlXPathExpression.Compile("//d:item[@id='i1']", ns).EvaluateNodeSet(xdoc.RootNode)[0];
        XmlXPathNode i3 = XmlXPathExpression.Compile("//d:item[@id='i3']", ns).EvaluateNodeSet(xdoc.RootNode)[0];
        XmlXPathExpression.Compile("lang('en')").EvaluateBoolean(i1).ShouldBeTrue();
        XmlXPathExpression.Compile("lang('EN-us')").EvaluateBoolean(i1).ShouldBeTrue();
        XmlXPathExpression.Compile("lang('fr')").EvaluateBoolean(i1).ShouldBeFalse();
        XmlXPathExpression.Compile("lang('fr')").EvaluateBoolean(i3).ShouldBeTrue();
        XmlXPathExpression.Compile("lang('en')").EvaluateBoolean(i3).ShouldBeFalse();

        // Number functions + exact W3C XPath 1.0 round()
        XmlXPathExpression.Compile("sum(//d:item/@price)", ns).EvaluateNumber(xdoc.RootNode).ShouldBe(122.75);
        XmlXPathExpression.Compile("number(' 42.5 ')").EvaluateNumber(xdoc.RootNode).ShouldBe(42.5);
        double.IsNaN(XmlXPathExpression.Compile("number('+42')").EvaluateNumber(xdoc.RootNode)).ShouldBeTrue();
        XmlXPathExpression.Compile("floor(3.9)").EvaluateNumber(xdoc.RootNode).ShouldBe(3.0);
        XmlXPathExpression.Compile("floor(-3.1)").EvaluateNumber(xdoc.RootNode).ShouldBe(-4.0);
        XmlXPathExpression.Compile("ceiling(3.1)").EvaluateNumber(xdoc.RootNode).ShouldBe(4.0);
        XmlXPathExpression.Compile("round(1.5)").EvaluateNumber(xdoc.RootNode).ShouldBe(2.0);
        XmlXPathExpression.Compile("round(-1.5)").EvaluateNumber(xdoc.RootNode).ShouldBe(-1.0);
        double negZero = XmlXPathExpression.Compile("round(-0.5)").EvaluateNumber(xdoc.RootNode);
        (double.IsNegative(negZero) && negZero == 0.0).ShouldBeTrue();
        XmlXPathExpression.Compile("string(round(-0.5))").EvaluateString(xdoc.RootNode).ShouldBe("0");

        // IEEE 754 precision & ULP edge cases for round() and string(number)
        XmlXPathExpression.Compile("round(0.49999999999999994)").EvaluateNumber(xdoc.RootNode).ShouldBe(0.0);
        XmlXPathExpression.Compile("round(4503599627370497)").EvaluateNumber(xdoc.RootNode).ShouldBe(4503599627370497.0);
        XmlXPathValue.FromNumber(1.2345678901234567e-5).AsString().ShouldBe("0.000012345678901234568");
        XmlXPathValue.FromNumber(1.234567890123456e-5).AsString().ShouldBe("0.00001234567890123456");

        // default(XmlXPathNode).Kind must fail closed with InvalidOperationException
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _=default(XmlXPathNode).Kind);
    }

    [Test]
    public void ExistentialComparisons_LexicalDisambiguation_Variables_AndCustomFunctions_Work()
    {
        using XmlDocument doc = XmlDocument.Parse("<div xmlns:x=\"urn:x\"><mod>10</mod><and>5</and><or>2</or><n>1</n><n>2</n><n>3</n></div>");

        // Lexical disambiguation: element names named div, mod, and, or alongside operators!
        doc.EvaluateXPath("/div/mod div /div/and").AsNumber().ShouldBe(2.0);
        doc.EvaluateXPath("/div/and mod /div/or").AsNumber().ShouldBe(1.0);
        doc.EvaluateXPath("/div/n = 2 and /div/n != 2").AsBoolean().ShouldBeTrue(); // Existential: both true!
        doc.EvaluateXPath("/div/missing = /div/missing").AsBoolean().ShouldBeFalse();
        doc.EvaluateXPath("/div/n = true()").AsBoolean().ShouldBeTrue(); // NodeSet vs Boolean converts NodeSet via boolean()!

        // Layered variables & custom functions
        var parentCtx = new XmlXPathContext();
        parentCtx.SetVariable("limit", XmlXPathValue.FromNumber(2));
        parentCtx.SetFunction("double-val", static (args, _) => XmlXPathValue.FromNumber(args[0].AsNumber() * 2.0));

        XmlXPathContext childCtx = parentCtx.CreateChildScope();
        childCtx.SetVariable("bonus", XmlXPathValue.FromNumber(10));

        doc.EvaluateXPath("double-val($limit) + $bonus", context: childCtx).AsNumber().ShouldBe(14.0);
        doc.SelectNodes("/div/n[. > $limit]", context: childCtx).ShouldHaveSingleItem();
    }
    [TestCase("count(//d:item)")]
    [TestCase("sum(//d:item/@price)")]
    [TestCase("string(//d:item[@id='i1'])")]
    [TestCase("boolean(//d:item[@price > 50])")]
    [TestCase("boolean(//d:item[@price < 2])")]
    [TestCase("concat(//d:item[1]/@id, ':', count(/d:root/a:group/*))")]
    [TestCase("normalize-space(string(/d:root/a:group[1]/d:item[1]))")]
    [TestCase("string-length(//d:item[@b:tag='sale'])")]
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

        stxResult.ShouldBe(bclResult);
    }

    [Test]
    public void QuotasAndBudgets_FailClosed_AndCompiledExpressionIsThreadSafe()
    {
        // Expression length quota
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
                XmlXPathExpression.Compile("1 + 1 + 1", options: new XmlXPathOptions { MaxExpressionLength = 4 })).FailureKind.ShouldBe(            XmlXPathFailureKind.LimitExceeded);

        // AST depth quota
        string deepParens = new string('(', 20) + "1" + new string(')', 20);
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
                XmlXPathExpression.Compile(deepParens, options: new XmlXPathOptions { MaxAstDepth = 8 })).FailureKind.ShouldBe(            XmlXPathFailureKind.LimitExceeded);

        // Step budget quota across evaluations
        using XmlDocument doc = XmlDocument.Parse(SampleXml);
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);
        XmlNamespaceContext ns = CreateSampleNamespaces();
        XmlXPathExpression compiled = XmlXPathExpression.Compile("//d:item[@price > 5]", ns);

        var tinyBudget = new XmlXPathExecutionBudget(3);
        var ctx = new XmlXPathContext { Budget = tinyBudget };
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => compiled.EvaluateNodeSet(xdoc.RootNode, ctx)).FailureKind.ShouldBe(            XmlXPathFailureKind.LimitExceeded);

        // Thread safety: concurrent evaluation of one compiled expression
        Parallel.For(0, 64, _ =>
        {
            IReadOnlyList<XmlXPathNode> matched = compiled.EvaluateNodeSet(xdoc.RootNode);
            matched.Count.ShouldBe(3);
        });
    }

    [Test]
    public void IdFunction_NormalizesXmlIdWhitespacePerW3cSpec()
    {
        const string xml = "<root><a xml:id=\"  foo  \">first</a><b xml:id=\"\tbar\n\">second</b><c xml:id=\"baz\">third</c></root>";
        using XmlDocument doc = XmlDocument.Parse(xml);

        doc.EvaluateXPath("string(id('foo'))").AsString().ShouldBe("first");
        doc.EvaluateXPath("string(id('bar'))").AsString().ShouldBe("second");

        IReadOnlyList<XmlXPathNode> both = doc.SelectNodes("id('  foo   bar  ')");
        both.Count.ShouldBe(2);
        both[0].LocalName.ShouldBe("a");
        both[1].LocalName.ShouldBe("b");

        // substring-before / substring-after boundary cases (empty needle, prefix/suffix matches, miss)
        doc.EvaluateXPath("substring-before('abc', '')").AsString().ShouldBe(string.Empty);
        doc.EvaluateXPath("substring-before('abc', 'a')").AsString().ShouldBe(string.Empty);
        doc.EvaluateXPath("substring-before('abc', 'c')").AsString().ShouldBe("ab");
        doc.EvaluateXPath("substring-before('abc', 'z')").AsString().ShouldBe(string.Empty);

        doc.EvaluateXPath("substring-after('abc', '')").AsString().ShouldBe("abc");
        doc.EvaluateXPath("substring-after('abc', 'a')").AsString().ShouldBe("bc");
        doc.EvaluateXPath("substring-after('abc', 'c')").AsString().ShouldBe(string.Empty);
        doc.EvaluateXPath("substring-after('abc', 'z')").AsString().ShouldBe(string.Empty);
    }

    [Test]
    public void EmptyNamespaceContext_Bindings_AreImmutableAndNotMutableDictionary()
    {
        XmlNamespaceContext.Empty.Bindings.ShouldBeEmpty();
        (XmlNamespaceContext.Empty.Bindings is Dictionary<string, string>).ShouldBeFalse();
        (XmlNamespaceContext.Empty.Bindings is IDictionary<string, string> { IsReadOnly: false }).ShouldBeFalse();
    }
}
