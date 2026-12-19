using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Xml.Dom;
using System.Text.Xml.XPath;
using System.Text.Xml.XPath2;
using Xunit;

namespace SystemTextXml.XPath2.Tests;

public sealed class AdversarialBudgetTests
{
    [Fact]
    public void HugeRange_FailsImmediatelyWithoutAllocating()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("1 to 1000000000000").Evaluate(doc));
        Assert.Equal("STX_XPATH2_LIMIT_SEQUENCE_LENGTH", ex.FailureCode);
    }

    [Fact]
    public void NestedForLoop_ExhaustsStepBudget()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        var ctx = new XmlXPath2Context { Options = new XmlXPath2Options { MaxEvaluationSteps = 500 } };
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("for $a in 1 to 100, $b in 1 to 100 return $a + $b").Evaluate(doc, ctx));
        Assert.Equal("STX_XPATH_LIMIT_STEPS", ex.FailureCode);
    }

    [Theory]
    [InlineData("matches('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa!', '(a+)+$')")]
    [InlineData("matches('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa!', '(a|aa)+$')")]
    [InlineData("matches('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', '(a*)*b')")]
    public void ReDoSPatterns_CompleteQuicklyUnderNonBacktracking(string expr)
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        var sw = Stopwatch.StartNew();
        bool result = XmlXPath2Expression.Compile(expr).EvaluateBoolean(doc);
        sw.Stop();
        Assert.False(result);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Regex took too long: {sw.Elapsed}");
    }

    [Theory]
    [InlineData("matches('aa', '(a)\\1')")]
    [InlineData("matches('aa', '(?<g>a)\\k<g>')")]
    [InlineData("matches('ab', 'a(?=b)')")]
    [InlineData("matches('ac', 'a(?!b)')")]
    [InlineData("matches('ab', '(?<=a)b')")]
    [InlineData("matches('cb', '(?<!a)b')")]
    [InlineData("matches('aa', '(?>a+)a')")]
    [InlineData("replace('ab', '(a)', '$1x')")]
    public void ForbiddenRegexConstructs_FailClosed(string expr)
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile(expr).Evaluate(doc));
        Assert.Equal("STX_XPATH2_UNSUPPORTED_REGEX", ex.FailureCode);
    }

    [Fact]
    public void RegexPatternLengthLimit_Enforced()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        string longPat = new('a', 100);
        var ctx = new XmlXPath2Context { Options = new XmlXPath2Options { MaxRegexPatternLength = 32 } };
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile($"matches('abc', '{longPat}')").Evaluate(doc, ctx));
        Assert.Equal("STX_XPATH2_LIMIT_REGEX_PATTERN", ex.FailureCode);
    }

    [Fact]
    public void StringAmplification_HitsMaxStringLengthAndTotalBudget()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        var opts = new XmlXPath2Options { MaxStringLength = 128, MaxTotalStringChars = 256 };
        var ctx = new XmlXPath2Context { Options = opts };

        XmlXPathException exJoin = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("string-join(for $i in 1 to 100 return 'abcd', '')").Evaluate(doc, ctx));
        Assert.Equal("STX_XPATH2_LIMIT_STRING_LENGTH", exJoin.FailureCode);

        XmlXPathException exReplace = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("replace('aaaaaaaaaaaaaaaaaaaa', 'a', '1234567890')").Evaluate(doc, ctx));
        Assert.Equal("STX_XPATH2_LIMIT_STRING_LENGTH", exReplace.FailureCode);
    }

    [Theory]
    [InlineData("doc('file:///etc/passwd')")]
    [InlineData("doc('http://169.254.169.254/latest/meta-data/')")]
    [InlineData("doc-available('file:///etc/passwd')")]
    [InlineData("document('file:///etc/passwd')")]
    public void ExternalDocumentFunctions_FailClosedByDefault(string expr)
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile(expr).Evaluate(doc));
        Assert.Equal("STX_XPATH2_EXTERNAL_DOCUMENT_DENIED", ex.FailureCode);
    }

    [Fact]
    public void AstDepthAndEvaluationDepthAndCancellation_Enforced()
    {
        string deep = new string('(', 40) + "1" + new string(')', 40);
        XmlXPathException astEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile(deep, options: new XmlXPath2Options { MaxAstDepth = 20 }));
        Assert.Equal("STX_XPATH2_LIMIT_AST_DEPTH", astEx.FailureCode);

        using XmlDocument doc = XmlDocument.Parse("<r/>");
        string evalDeep = string.Concat(Enumerable.Repeat("not(", 12)) + "true()" + new string(')', 12);
        XmlXPath2Expression compiled = XmlXPath2Expression.Compile(evalDeep);
        XmlXPathException depthEx = Assert.Throws<XmlXPathException>(() =>
            compiled.Evaluate(doc, new XmlXPath2Context { Options = new XmlXPath2Options { MaxEvaluationDepth = 4 } }));
        Assert.Equal("STX_XPATH2_LIMIT_DEPTH", depthEx.FailureCode);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            XmlXPath2Expression.Compile("1 to 500").Evaluate(doc, new XmlXPath2Context { CancellationToken = cts.Token }));
    }

    [Fact]
    public void GeneralComparison_DistinctValues_Translate_AndDeepEqual_AreBudgeted()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        var tightSteps = new XmlXPath2Context { Options = new XmlXPath2Options { MaxEvaluationSteps = 5_000 } };

        // Quadratic general comparison must trip step budget instead of running 1,000,000 pairs.
        XmlXPathException cmpEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("(1 to 1000) = (1001 to 2000)").Evaluate(doc, tightSteps));
        Assert.Equal("STX_XPATH_LIMIT_STEPS", cmpEx.FailureCode);

        // Hash-backed distinct-values handles 5,000 items quickly and respects step budget.
        var sw = Stopwatch.StartNew();
        long distinctCount = XmlXPath2Expression.Compile("count(distinct-values(1 to 5000))").Evaluate(doc)[0].AsInteger();
        sw.Stop();
        Assert.Equal(5000L, distinctCount);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"distinct-values took too long: {sw.Elapsed}");

        // Mixed numeric/string distinct-values parity (including xs:float vs xs:decimal/xs:integer).
        Assert.Equal(1L, XmlXPath2Expression.Compile("count(distinct-values((xs:decimal('0.1'), xs:float('0.1'))))").Evaluate(doc)[0].AsInteger());
        Assert.Equal(1L, XmlXPath2Expression.Compile("count(distinct-values((xs:float('0.1'), xs:decimal('0.1'))))").Evaluate(doc)[0].AsInteger());
        Assert.Equal(1L, XmlXPath2Expression.Compile("count(distinct-values((xs:integer(16777217), xs:float('16777216'))))").Evaluate(doc)[0].AsInteger());
        Assert.Equal(1L, XmlXPath2Expression.Compile("count(distinct-values((xs:float('16777216'), xs:integer(16777217))))").Evaluate(doc)[0].AsInteger());
        Assert.Equal(1L, XmlXPath2Expression.Compile("count(distinct-values((xs:integer(1), xs:decimal('1.0'), xs:double('1.0'))))").Evaluate(doc)[0].AsInteger());
        Assert.Equal(1L, XmlXPath2Expression.Compile("count(distinct-values((xs:string('1'), xs:untypedAtomic('1'))))").Evaluate(doc)[0].AsInteger());

        // Dictionary-backed translate enforces MaxStringLength and stays linear.
        string bigMap = new string('a', 2000) + "b";
        string translated = XmlXPath2Expression.Compile($"translate('ab', '{bigMap}', '{new string('x', 2000)}y')").EvaluateString(doc);
        Assert.Equal("xy", translated);
        XmlXPathException transLenEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("translate('abcdefghij', 'a', 'z')").Evaluate(doc, new XmlXPath2Context { Options = new XmlXPath2Options { MaxStringLength = 5 } }));
        Assert.Equal("STX_XPATH2_LIMIT_STRING_LENGTH", transLenEx.FailureCode);

        // Hash-indexed deep-equal on elements with many attributes respects step budget and ImplicitTimezone.
        string attrs = string.Concat(Enumerable.Range(0, 60).Select(i => $" a{i}='{i}'"));
        using XmlDocument attrDoc = XmlDocument.Parse($"<r><x{attrs}/><y{attrs}/></r>");
        Assert.True(XmlXPath2Expression.Compile("deep-equal(/r/x, /r/x)").EvaluateBoolean(attrDoc));
        XmlXPathException deEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("deep-equal(/r/x, /r/x)").Evaluate(attrDoc, new XmlXPath2Context { Options = new XmlXPath2Options { MaxEvaluationSteps = 40 } }));
        Assert.Equal("STX_XPATH_LIMIT_STEPS", deEx.FailureCode);

        var plusTwo = new XmlXPath2Context { ImplicitTimezone = TimeSpan.FromHours(2) };
        Assert.True(XmlXPath2Expression.Compile("deep-equal(xs:dateTime('2025-01-01T12:00:00'), xs:dateTime('2025-01-01T10:00:00Z'))").EvaluateBoolean(doc, plusTwo));
        Assert.False(XmlXPath2Expression.Compile("deep-equal(xs:dateTime('2025-01-01T12:00:00'), xs:dateTime('2025-01-01T10:00:00Z'))").EvaluateBoolean(doc));
    }

    [Fact]
    public void RoundExtremePrecision_SignedZeroNaNHash_CrossDocOrder_ConcatLinear_AndSpecFixes()
    {
        using XmlDocument doc = XmlDocument.Parse("<r><a/></r>");

        // Extreme precision in round / round-half-to-even must not throw OverflowException or produce NaN.
        Assert.Equal(2.5m, XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('2.5'), 1000000000000)").EvaluateDecimal(doc));
        Assert.Equal(0m, XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('2.5'), -1000000000000)").EvaluateDecimal(doc));
        Assert.Equal(1.5, XmlXPath2Expression.Compile("round-half-to-even(xs:double('1.5'), 400)").EvaluateDouble(doc));
        Assert.Equal(0.0, XmlXPath2Expression.Compile("round-half-to-even(xs:double('1.5'), -400)").EvaluateDouble(doc));
        Assert.False(double.IsNaN(XmlXPath2Expression.Compile("round(xs:double('1e300'), 20)").EvaluateDouble(doc)));
        Assert.Equal(2.5m, XmlXPath2Expression.Compile("round(xs:decimal('2.5'), 1000000000000)").EvaluateDecimal(doc));
        Assert.Equal(0m, XmlXPath2Expression.Compile("round(xs:decimal('2.5'), -1000000000000)").EvaluateDecimal(doc));
        XmlXPathException roundOv = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('79228162514264337593543950335'), -28)").Evaluate(doc));
        Assert.Equal("FOAR0002", roundOv.FailureCode);
        XmlXPathException roundOv29Even = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('79228162514264337593543950335'), -29)").Evaluate(doc));
        Assert.Equal("FOAR0002", roundOv29Even.FailureCode);
        Assert.Equal(0m, XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('50000000000000000000000000000'), -29)").EvaluateDecimal(doc));
        XmlXPathException roundOv29Pos = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("round(xs:decimal('50000000000000000000000000000'), -29)").Evaluate(doc));
        Assert.Equal("FOAR0002", roundOv29Pos.FailureCode);
        Assert.Equal(79228162514264337593543950335m, XmlXPath2Expression.Compile("round(xs:decimal('79228162514264337593543950335'), 1)").EvaluateDecimal(doc));

        // Signed zero and NaN Equals/GetHashCode agreement.
        XdmItem posZero = XdmItem.FromDouble(0.0);
        XdmItem negZero = XdmItem.FromDouble(-0.0);
        Assert.Equal(posZero, negZero);
        Assert.Equal(posZero.GetHashCode(), negZero.GetHashCode());
        XdmItem nan1 = XdmItem.FromDouble(double.NaN);
        XdmItem nan2 = XdmItem.FromDouble(BitConverter.Int64BitsToDouble(unchecked((long)0x7FF8000000000001UL)));
        Assert.Equal(nan1, nan2);
        Assert.Equal(nan1.GetHashCode(), nan2.GetHashCode());

        // Cross-document << / >> strict weak ordering via monotonic doc IDs.
        var docRes = new DictionaryXmlXPath2DocumentResolver()
            .Add("urn:d1", "<d1/>")
            .Add("urn:d2", "<d2/>");
        var resCtx = new XmlXPath2Context { DocumentResolver = docRes };
        bool d1BeforeD2 = XmlXPath2Expression.Compile("doc('urn:d1') << doc('urn:d2')").EvaluateBoolean(doc, resCtx);
        bool d2BeforeD1 = XmlXPath2Expression.Compile("doc('urn:d2') << doc('urn:d1')").EvaluateBoolean(doc, resCtx);
        Assert.NotEqual(d1BeforeD2, d2BeforeD1);

        // Linear concat string budget charging (quadratic would be 10+20+30+40+50=150 > 60).
        var concatCtx = new XmlXPath2Context { Options = new XmlXPath2Options { MaxStringLength = 60, MaxTotalStringChars = 60 } };
        string joined = XmlXPath2Expression.Compile("concat('0123456789','0123456789','0123456789','0123456789','0123456789')").EvaluateString(doc, concatCtx);
        Assert.Equal(50, joined.Length);

        // namespace-uri-for-prefix requires element node.
        XmlXPathException nsEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("namespace-uri-for-prefix('xml', /)").Evaluate(doc));
        Assert.Equal("XPTY0004", nsEx.FailureCode);

        // Whitespace after ':' before '*' rejected.
        var ns = new XmlNamespaceContext().AddNamespace("p", "urn:p");
        Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile("/p: *", ns));

        // doc-available returns false on resolver IO/parse exception, while preserving LimitExceeded and null-resolver denial.
        var throwingCtx = new XmlXPath2Context { DocumentResolver = new ThrowingResolver() };
        Assert.False(XmlXPath2Expression.Compile("doc-available('urn:boom')").EvaluateBoolean(doc, throwingCtx));
        var limitCtx = new XmlXPath2Context { DocumentResolver = new LimitThrowingResolver() };
        XmlXPathException limitEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("doc-available('urn:quota')").Evaluate(doc, limitCtx));
        Assert.Equal("STX_TEST_LIMIT", limitEx.FailureCode);

        // Nested container deduplication for //a//b[1].
        using XmlDocument nested = XmlDocument.Parse("<r><a><a><b id='x'/><b id='y'/></a></a></r>");
        Assert.Single(XmlXPath2Expression.Compile("//a//b[1]").EvaluateNodes(nested));

        // Direct XPath 1.0 vs XPath 2.0 parity checks.
        using XmlDocument parityDoc = XmlDocument.Parse("<root><item id='1' v='10'>alpha</item><item id='2' v='20'>beta</item><item id='3' v='30'>gamma</item></root>");
        foreach (string expr in new[]
        {
            "count(/root/item)",
            "string(/root/item[2])",
            "string(/root/item[last()]/preceding-sibling::item[1]/@id)",
            "normalize-space('  a   b  ')",
            "substring('abcdef', 2, 3)",
            "string(sum(/root/item/@v))",
        })
        {
            string x1 = XmlXPathExpression.Compile(expr).EvaluateString(parityDoc);
            string x2 = XmlXPath2Expression.Compile(expr).EvaluateString(parityDoc);
            Assert.Equal(x1, x2);
        }
    }

    private sealed class ThrowingResolver : IXmlXPath2DocumentResolver
    {
        public XmlXPathDocument? ResolveDocument(string uri, string? baseUri) =>
            throw new IOException("simulated read failure");
    }

    private sealed class LimitThrowingResolver : IXmlXPath2DocumentResolver
    {
        public XmlXPathDocument? ResolveDocument(string uri, string? baseUri) =>
            throw new XmlXPathException(XmlXPathFailureKind.LimitExceeded, "STX_TEST_LIMIT", "simulated parse quota exceeded");
    }
}
