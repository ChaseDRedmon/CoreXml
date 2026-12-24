using System.Diagnostics;
using System.IO;
using System.Linq;
using CoreXml.Dom;
using CoreXml.XPath;
using CoreXml.XPath2;
using Xunit;

namespace CoreXml.XPath2.Tests;

public sealed class AdversarialBudgetTests
{
    [Fact]
    public void HugeRange_FailsImmediatelyWithoutAllocating()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("1 to 1000000000000").Evaluate(doc));
        Assert.Equal("CXML_XPATH2_LIMIT_SEQUENCE_LENGTH", ex.FailureCode);
    }

    [Fact]
    public void NestedForLoop_ExhaustsStepBudget()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        var ctx = new XmlXPath2Context { Options = new XmlXPath2Options { MaxEvaluationSteps = 500 } };
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("for $a in 1 to 100, $b in 1 to 100 return $a + $b").Evaluate(doc, ctx));
        Assert.Equal("CXML_XPATH_LIMIT_STEPS", ex.FailureCode);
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
        Assert.Equal("CXML_XPATH2_UNSUPPORTED_REGEX", ex.FailureCode);
    }

    [Fact]
    public void RegexPatternLengthLimit_Enforced()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        string longPat = new('a', 100);
        var ctx = new XmlXPath2Context { Options = new XmlXPath2Options { MaxRegexPatternLength = 32 } };
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile($"matches('abc', '{longPat}')").Evaluate(doc, ctx));
        Assert.Equal("CXML_XPATH2_LIMIT_REGEX_PATTERN", ex.FailureCode);
    }

    [Fact]
    public void StringAmplification_HitsMaxStringLengthAndTotalBudget()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        var opts = new XmlXPath2Options { MaxStringLength = 128, MaxTotalStringChars = 256 };
        var ctx = new XmlXPath2Context { Options = opts };

        XmlXPathException exJoin = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("string-join(for $i in 1 to 100 return 'abcd', '')").Evaluate(doc, ctx));
        Assert.Equal("CXML_XPATH2_LIMIT_STRING_LENGTH", exJoin.FailureCode);

        XmlXPathException exReplace = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("replace('aaaaaaaaaaaaaaaaaaaa', 'a', '1234567890')").Evaluate(doc, ctx));
        Assert.Equal("CXML_XPATH2_LIMIT_STRING_LENGTH", exReplace.FailureCode);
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
        Assert.Equal("CXML_XPATH2_EXTERNAL_DOCUMENT_DENIED", ex.FailureCode);
    }

    [Fact]
    public void AstDepthAndEvaluationDepthAndCancellation_Enforced()
    {
        string deep = new string('(', 40) + "1" + new string(')', 40);
        XmlXPathException astEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile(deep, options: new XmlXPath2Options { MaxAstDepth = 20 }));
        Assert.Equal("CXML_XPATH2_LIMIT_AST_DEPTH", astEx.FailureCode);

        using XmlDocument doc = XmlDocument.Parse("<r/>");
        string evalDeep = string.Concat(Enumerable.Repeat("not(", 12)) + "true()" + new string(')', 12);
        XmlXPath2Expression compiled = XmlXPath2Expression.Compile(evalDeep);
        XmlXPathException depthEx = Assert.Throws<XmlXPathException>(() =>
            compiled.Evaluate(doc, new XmlXPath2Context { Options = new XmlXPath2Options { MaxEvaluationDepth = 4 } }));
        Assert.Equal("CXML_XPATH2_LIMIT_DEPTH", depthEx.FailureCode);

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
        Assert.Equal("CXML_XPATH_LIMIT_STEPS", cmpEx.FailureCode);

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
        Assert.Equal("CXML_XPATH2_LIMIT_STRING_LENGTH", transLenEx.FailureCode);

        // Hash-indexed deep-equal on elements with many attributes respects step budget and ImplicitTimezone.
        string attrs = string.Concat(Enumerable.Range(0, 60).Select(i => $" a{i}='{i}'"));
        using XmlDocument attrDoc = XmlDocument.Parse($"<r><x{attrs}/><y{attrs}/></r>");
        Assert.True(XmlXPath2Expression.Compile("deep-equal(/r/x, /r/x)").EvaluateBoolean(attrDoc));
        XmlXPathException deEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("deep-equal(/r/x, /r/x)").Evaluate(attrDoc, new XmlXPath2Context { Options = new XmlXPath2Options { MaxEvaluationSteps = 40 } }));
        Assert.Equal("CXML_XPATH_LIMIT_STEPS", deEx.FailureCode);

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

    [Fact]
    public void FastPathEdgeCases_ShadowingStreamingAttributesPathsPredicatesSumAndReentrancy()
    {
        // 1. Nested & multi-binding variable shadowing in quantified and for expressions
        using XmlDocument doc = XmlDocument.Parse(
            "<root xmlns:p='urn:p'>" +
            "<!-- comment --><group><item a='1' p:a='ns1' b='10'>t1</item><item a='2' b='20' opt='x'>t2</item><item a='3' b='30'>t3</item></group>" +
            "<empty/></root>");
        var ns = new XmlNamespaceContext().AddNamespace("p", "urn:p");

        Assert.True(XmlXPath2Expression.Compile(
            "every $x in (1, 2) satisfies (some $x in ($x, 10) satisfies $x eq 10) and $x le 2").EvaluateBoolean(doc));
        Assert.Equal(
            [1L, 10L, 2L, 20L],
            XmlXPath2Expression.Compile("for $x in (1, 2), $x in ($x, $x * 10) return $x").Evaluate(doc).Select(i => i.AsInteger()).ToArray());
        Assert.True(XmlXPath2Expression.Compile("every $x in () satisfies false()").EvaluateBoolean(doc));
        Assert.False(XmlXPath2Expression.Compile("some $x in () satisfies true()").EvaluateBoolean(doc));
        Assert.Empty(XmlXPath2Expression.Compile("for $x in () return $x").Evaluate(doc));
        Assert.Equal(43L, XmlXPath2Expression.Compile("for $x in (42) return $x + 1").Evaluate(doc)[0].AsInteger());

        // Streaming child-axis quantified expressions (mixed trivia, nested shadowing, short-circuit, sequence limit)
        XmlXPathNode rootElem = XmlXPath2Expression.Compile("/root").EvaluateNodes(doc)[0];
        XmlXPathNode groupElem = XmlXPath2Expression.Compile("/root/group").EvaluateNodes(doc)[0];
        Assert.True(XmlXPath2Expression.Compile(
            "every $g in group satisfies some $i in $g/item satisfies $i/@a eq '2'", ns).EvaluateBoolean(rootElem));
        Assert.True(XmlXPath2Expression.Compile(
            "every $g in group satisfies every $g in $g/item satisfies exists($g/@a)").EvaluateBoolean(rootElem));
        Assert.True(XmlXPath2Expression.Compile(
            "every $x in item satisfies (every $x in ('z') satisfies $x eq 'z') and ($x/@a = ('1', '2', '3'))").EvaluateBoolean(groupElem));
        Assert.True(XmlXPath2Expression.Compile("every $g in missing satisfies false()").EvaluateBoolean(rootElem));

        var tightSeq = new XmlXPath2Context { Options = new XmlXPath2Options { MaxSequenceLength = 2 } };
        XmlXPathException seqEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("every $i in item satisfies true()").EvaluateBoolean(groupElem, tightSeq));
        Assert.Equal("CXML_XPATH2_LIMIT_SEQUENCE_LENGTH", seqEx.FailureCode);
        Assert.False(XmlXPath2Expression.Compile("every $i in item satisfies $i/@a eq '999'").EvaluateBoolean(groupElem, tightSeq));

        // 2. Single named attribute fast path vs wildcard namespace / predicate / non-element / atomic
        Assert.Equal("1", XmlXPath2Expression.Compile("string(/root/group/item[1]/@a)", ns).EvaluateString(doc));
        Assert.Equal("ns1", XmlXPath2Expression.Compile("string(/root/group/item[1]/@p:a)", ns).EvaluateString(doc));
        Assert.Empty(XmlXPath2Expression.Compile("/root/group/item[1]/@missing", ns).Evaluate(doc));
        Assert.Equal(2L, XmlXPath2Expression.Compile("count(/root/group/item[1]/@*:a)", ns).Evaluate(doc)[0].AsInteger());
        Assert.Equal("2", XmlXPath2Expression.Compile("string(/root/group/item[2]/@a[. eq '2'])", ns).EvaluateString(doc));
        Assert.Empty(XmlXPath2Expression.Compile("/root/group/item[1]/text()/@a", ns).Evaluate(doc));
        Assert.Equal("XPTY0019", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("(1)/@a").Evaluate(doc)).FailureCode);

        // 3. EvalPath atomicArr trim/spill/error and singleton fast paths
        Assert.Equal("x", XmlXPath2Expression.Compile("string(/root/group/item/@opt)").EvaluateString(doc));
        Assert.Equal(
            [1L, 10L, 2L, 20L, 3L, 30L],
            XmlXPath2Expression.Compile("/root/group/item/(xs:integer(@a), xs:integer(@b))").Evaluate(doc).Select(i => i.AsInteger()).ToArray());
        Assert.Equal("XPTY0018", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("/root/group/item/(if (@a eq '1') then . else xs:integer(@a))").Evaluate(doc)).FailureCode);
        Assert.Equal("XPTY0019", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("/root/group/item/xs:integer(@a)/child").Evaluate(doc)).FailureCode);
        Assert.Equal("XPTY0019", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("(1)/child").Evaluate(doc)).FailureCode);
        Assert.Empty(XmlXPath2Expression.Compile("()/child").Evaluate(doc));

        // 4. In-place node predicates (forward + reverse axes, chained, empty survivor)
        Assert.Equal("3", XmlXPath2Expression.Compile("string(/root/group/item[position() > 1][last()]/@a)").EvaluateString(doc));
        Assert.Equal("2", XmlXPath2Expression.Compile("string(/root/group/item[3]/preceding-sibling::item[1]/@a)").EvaluateString(doc));
        Assert.Empty(XmlXPath2Expression.Compile("/root/group/item[@a eq 'nope'][1]").Evaluate(doc));

        // 5. EvalSum primitive fast path (integer, integer overflow -> decimal, mixed int+decimal, decimal overflow, double fallback)
        Assert.Equal(6L, XmlXPath2Expression.Compile("sum((1, 2, 3))").Evaluate(doc)[0].AsInteger());
        Assert.Equal(XdmAtomicType.Decimal, XmlXPath2Expression.Compile("sum((9223372036854775807, 1))").Evaluate(doc)[0].AtomicType);
        Assert.Equal(9223372036854775808m, XmlXPath2Expression.Compile("sum((9223372036854775807, 1))").EvaluateDecimal(doc));
        Assert.Equal(6.5m, XmlXPath2Expression.Compile("sum((1, xs:decimal('2.5'), 3))").EvaluateDecimal(doc));
        Assert.Equal("FOAR0002", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("sum((xs:decimal('79228162514264337593543950335'), xs:decimal('1')))").Evaluate(doc)).FailureCode);
        Assert.Equal(3.5, XmlXPath2Expression.Compile("sum((xs:decimal('1.5'), xs:double('2.0')))").EvaluateDouble(doc));
        Assert.Equal(99L, XmlXPath2Expression.Compile("sum((), 99)").Evaluate(doc)[0].AsInteger());

        // 6. Pooled XPath2ExecutionState reentrancy + strict regex length check on cached pattern
        var extNs = new XmlNamespaceContext().AddNamespace("ext", "urn:ext");
        XmlXPath2Expression innerExpr = XmlXPath2Expression.Compile("string(current()/@a)");
        var reentrantCtx = new XmlXPath2Context();
        XmlXPathNode item1 = XmlXPath2Expression.Compile("/root/group/item[1]").EvaluateNodes(doc)[0];
        XmlXPathNode item2 = XmlXPath2Expression.Compile("/root/group/item[2]").EvaluateNodes(doc)[0];
        reentrantCtx.SetFunction("reenter", (_, _) =>
            XdmSequence.Singleton(XdmItem.FromString(innerExpr.EvaluateString(item1, new XmlXPath2Context { CurrentNode = item1 }))), "urn:ext");
        Assert.Equal("1|2", XmlXPath2Expression.Compile("concat(ext:reenter(), '|', string(current()/@a))", extNs).EvaluateString(item2, reentrantCtx));

        Assert.True(XmlXPath2Expression.Compile("matches('abc', 'a+b+c+')").EvaluateBoolean(doc));
        var strictRx = new XmlXPath2Context { Options = new XmlXPath2Options { MaxRegexPatternLength = 3 } };
        Assert.Equal("CXML_XPATH2_LIMIT_REGEX_PATTERN", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("matches('abc', 'a+b+c+')").EvaluateBoolean(doc, strictRx)).FailureCode);

        // 7. Fused descendant-child with predicate (//step[pred]) must preserve document order even when current.Count == 1
        using XmlDocument nestedPosDoc = XmlDocument.Parse("<root><a><item id=\"1\"/><item id=\"2\"/></a><item id=\"3\"/></root>");
        Assert.Equal(
            ["1", "3"],
            XmlXPath2Expression.Compile("//item[1]").EvaluateNodes(nestedPosDoc).Select(n => n.EnumerateAttributes().First().StringValue).ToArray());

        using XmlDocument nestedAttrDoc = XmlDocument.Parse("<root><item id=\"1\"><item id=\"2\"/></item><item id=\"3\"/></root>");
        Assert.Equal(
            ["1", "2", "3"],
            XmlXPath2Expression.Compile("//item[@id]").EvaluateNodes(nestedAttrDoc).Select(n => n.EnumerateAttributes().First().StringValue).ToArray());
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

    private sealed class MapVariableResolver(IReadOnlyDictionary<(string Ns, string Local), XdmSequence> vars) : IXmlXPath2VariableResolver
    {
        public bool TryResolveVariable(string namespaceUri, string localName, out XdmSequence value) =>
            vars.TryGetValue((namespaceUri, localName), out value);
    }

    [Theory]
    [InlineData("+", false)]
    [InlineData("-", false)]
    [InlineData("*", false)]
    [InlineData("div", false)]
    [InlineData("idiv", false)]
    [InlineData("mod", false)]
    [InlineData("or", false)]
    [InlineData("and", false)]
    [InlineData("|", false)]
    [InlineData("union", false)]
    [InlineData("intersect", false)]
    [InlineData("except", false)]
    [InlineData("||", true)]
    [InlineData("!", true)]
    public void ChainedBinaryOperators_RespectMaxAstDepth(string op, bool xpath3)
    {
        string atom = op is "|" or "union" or "intersect" or "except" ? "/r" : "1";
        string expr = string.Join($" {op} ", Enumerable.Repeat(atom, 30));
        var opts = new XmlXPath2Options { MaxAstDepth = 16, EnableXPath3Subset = xpath3 };
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile(expr, options: opts));
        Assert.Equal(XmlXPathFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("CXML_XPATH2_LIMIT_AST_DEPTH", ex.FailureCode);
    }

    [Fact]
    public void ChainedArrowOperators_RespectMaxAstDepth()
    {
        string expr = "'x'" + string.Concat(Enumerable.Repeat(" => string()", 30));
        var opts = new XmlXPath2Options { MaxAstDepth = 16, EnableXPath3Subset = true };
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile(expr, options: opts));
        Assert.Equal("CXML_XPATH2_LIMIT_AST_DEPTH", ex.FailureCode);
    }

    [Fact]
    public void MultiBindingForAndQuantified_RespectMaxAstDepthAndMaxEvaluationDepth()
    {
        using XmlDocument doc = XmlDocument.Parse("<r><x/></r>");

        // 1. Compile-time MaxAstDepth catches huge multi-binding chains before execution
        string manyForBindings = "for " + string.Join(", ", Enumerable.Range(0, 80).Select(i => $"$v{i} in 1")) + " return 1";
        XmlXPathException astForEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile(manyForBindings, options: new XmlXPath2Options { MaxAstDepth = 32 }));
        Assert.Equal("CXML_XPATH2_LIMIT_AST_DEPTH", astForEx.FailureCode);

        string manySomeBindings = "some " + string.Join(", ", Enumerable.Range(0, 80).Select(i => $"$v{i} in 1")) + " satisfies true()";
        XmlXPathException astSomeEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile(manySomeBindings, options: new XmlXPath2Options { MaxAstDepth = 32 }));
        Assert.Equal("CXML_XPATH2_LIMIT_AST_DEPTH", astSomeEx.FailureCode);

        // 2. Runtime MaxEvaluationDepth catches compiled multi-binding recursion (singleton, multi-item, and child-axis streaming domains)
        XmlXPath2Expression forSingle = XmlXPath2Expression.Compile(
            "for $a in 1, $b in 1, $c in 1, $d in 1, $e in 1, $f in 1 return $f");
        XmlXPath2Expression forMulti = XmlXPath2Expression.Compile(
            "for $a in (1, 2), $b in (1, 2), $c in (1, 2), $d in (1, 2), $e in (1, 2), $f in (1, 2) return $f");
        XmlXPath2Expression someExpr = XmlXPath2Expression.Compile(
            "some $a in (1), $b in (1), $c in (1), $d in (1), $e in (1), $f in (1) satisfies false()");
        XmlXPath2Expression everyExpr = XmlXPath2Expression.Compile(
            "every $a in (1, 2), $b in (1, 2), $c in (1, 2), $d in (1, 2), $e in (1, 2), $f in (1, 2) satisfies true()");
        XmlXPath2Expression streamChildSome = XmlXPath2Expression.Compile(
            "some $a in x, $b in x, $c in x, $d in x, $e in x, $f in x satisfies false()");

        var tightDepth = new XmlXPath2Context { Options = new XmlXPath2Options { MaxEvaluationDepth = 4 } };
        Assert.Equal("CXML_XPATH2_LIMIT_DEPTH", Assert.Throws<XmlXPathException>(() => forSingle.Evaluate(doc, tightDepth)).FailureCode);
        Assert.Equal("CXML_XPATH2_LIMIT_DEPTH", Assert.Throws<XmlXPathException>(() => forMulti.Evaluate(doc, tightDepth)).FailureCode);
        Assert.Equal("CXML_XPATH2_LIMIT_DEPTH", Assert.Throws<XmlXPathException>(() => someExpr.Evaluate(doc, tightDepth)).FailureCode);
        Assert.Equal("CXML_XPATH2_LIMIT_DEPTH", Assert.Throws<XmlXPathException>(() => everyExpr.Evaluate(doc, tightDepth)).FailureCode);
        Assert.Equal("CXML_XPATH2_LIMIT_DEPTH", Assert.Throws<XmlXPathException>(() => streamChildSome.Evaluate(doc.RootElement, tightDepth)).FailureCode);
    }

    [Fact]
    public void PerExpressionMaxEvaluationSteps_EnforcedEvenWhenSharedBudgetIsLarger()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPath2Expression loopExpr = XmlXPath2Expression.Compile("for $a in 1 to 100, $b in 1 to 100 return $a + $b");

        var largeSharedBudget = new XmlXPathExecutionBudget(5_000_000);
        var ctxTightLocal = new XmlXPath2Context
        {
            Options = new XmlXPath2Options { MaxEvaluationSteps = 200 },
            Budget = largeSharedBudget,
        };
        XmlXPathException ex1 = Assert.Throws<XmlXPathException>(() => loopExpr.Evaluate(doc, ctxTightLocal));
        Assert.Equal("CXML_XPATH_LIMIT_STEPS", ex1.FailureCode);

        var smallSharedBudget = new XmlXPathExecutionBudget(150);
        var ctxTightShared = new XmlXPath2Context
        {
            Options = new XmlXPath2Options { MaxEvaluationSteps = 5_000_000 },
            Budget = smallSharedBudget,
        };
        XmlXPathException ex2 = Assert.Throws<XmlXPathException>(() => loopExpr.Evaluate(doc, ctxTightShared));
        Assert.Equal("CXML_XPATH_LIMIT_STEPS", ex2.FailureCode);
    }

    [Fact]
    public void RegexQuantifierBound_And_CharClassSmuggling_FailClosed()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");

        // Quantifier > 10,000 rejected before Regex symbolic-NFA construction
        XmlXPathException minEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("matches('abc', 'a{10001}')").Evaluate(doc));
        Assert.Equal("CXML_XPATH2_LIMIT_REGEX_QUANTIFIER", minEx.FailureCode);

        XmlXPathException maxEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("matches('abc', 'a{1,10001}')").Evaluate(doc));
        Assert.Equal("CXML_XPATH2_LIMIT_REGEX_QUANTIFIER", maxEx.FailureCode);

        // Unescaped '[' inside '[a[b]' must NOT leave validator stuck in inCharClass
        XmlXPathException smuggledBackref = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("matches('axxx', '[a[b](x)\\1')").Evaluate(doc));
        Assert.Equal("CXML_XPATH2_UNSUPPORTED_REGEX", smuggledBackref.FailureCode);

        XmlXPathException smuggledQuantifier = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("matches('axxx', '[a[b]x{10001}')").Evaluate(doc));
        Assert.Equal("CXML_XPATH2_LIMIT_REGEX_QUANTIFIER", smuggledQuantifier.FailureCode);

        // Control escapes (\c[, \c]), leading/range '-', inline (?#...), and x-mode # comments must NOT desync char-class tracking
        string[] smuggledQuantifierExprs =
        [
            "matches('abc', '\\c[a{10001}')",
            "matches('abc', '\\c[(){100000}')",
            "matches('abc', '[\\c][]a{10001}')",
            "matches('abc', '[-[]a{10001}')",
            "matches('abc', '[^-[]a{10001}')",
            "matches('abc', '[a-z-[-[]]a{10001}')",
            "matches('abc', '[!--[]a{10001}')",
            "matches('abc', '(?#[)a{10001}')",
            "matches('abc', '#[\na{10001}', 'x')",
            "matches('abc', '(?x)#[\na{10001}')",
            "matches('abc', '(?x:#[\n)a{10001}')",
        ];

        foreach (string smuggledExpr in smuggledQuantifierExprs)
        {
            XmlXPathException ex = Assert.Throws<XmlXPathException>(() =>
                XmlXPath2Expression.Compile(smuggledExpr).Evaluate(doc));
            Assert.Equal(XmlXPathFailureKind.LimitExceeded, ex.FailureKind);
            Assert.Equal("CXML_XPATH2_LIMIT_REGEX_QUANTIFIER", ex.FailureCode);
        }

        // Valid character class subtraction, leading ']', and <= 9,999 quantifier (10,000 NFA states) continue to work
        Assert.True(XmlXPath2Expression.Compile("matches('abc', '[a-z-[m-p]]+')").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("matches('a', '[a-[m-p]]+')").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("matches(']a', '[]a]+')").EvaluateBoolean(doc));
        Assert.False(XmlXPath2Expression.Compile("matches('abc', 'a{9999}')").EvaluateBoolean(doc));
    }

    [Theory]
    [InlineData("collection('file:///etc')")]
    [InlineData("uri-collection('file:///etc')")]
    [InlineData("unparsed-text('file:///etc/passwd')")]
    [InlineData("unparsed-text-lines('file:///etc/passwd')")]
    [InlineData("unparsed-text-available('file:///etc/passwd')")]
    [InlineData("environment-variable('PATH')")]
    [InlineData("available-environment-variables()")]
    public void ExternalAndEnvironmentFunctions_AreAbsentAndFailClosed(string expr)
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile(expr).Evaluate(doc));
        Assert.Equal(XmlXPathFailureKind.UnknownFunction, ex.FailureKind);
        Assert.Equal("XPST0017", ex.FailureCode);
    }

    [Fact]
    public void ParameterizedVariables_And_VariableResolver_NeutralizeXPathInjectionPayloads()
    {
        using XmlDocument doc = XmlDocument.Parse(
            "<users><user role='admin' id='alice'>secret</user><user role='guest' id='bob'>public</user></users>");

        const string injection = "' or '1'='1";
        XmlXPath2Expression query = XmlXPath2Expression.Compile("/users/user[@id eq $uid]/text()");

        var directCtx = new XmlXPath2Context().SetVariable("uid", XdmSequence.Singleton(XdmItem.FromString(injection)));
        Assert.Empty(query.Evaluate(doc, directCtx));

        var resolverCtx = new XmlXPath2Context
        {
            VariableResolver = new MapVariableResolver(new Dictionary<(string, string), XdmSequence>
            {
                [("", "uid")] = XdmSequence.Singleton(XdmItem.FromString(injection)),
                [("urn:auth", "uid")] = XdmSequence.Singleton(XdmItem.FromString("bob")),
            }),
        };
        Assert.Empty(query.Evaluate(doc, resolverCtx));

        var ns = new XmlNamespaceContext().AddNamespace("a", "urn:auth");
        XmlXPath2Expression nsQuery = XmlXPath2Expression.Compile("string(/users/user[@id eq $a:uid])", ns);
        Assert.Equal("public", nsQuery.EvaluateString(doc, resolverCtx));
    }
}
