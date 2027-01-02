using System.Diagnostics;
using CoreXml.Dom;
using CoreXml.Schematron;
using CoreXml.XPath;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.XPath2.Tests;

public sealed class AdversarialBudgetTests
{
    [Test]
    public void HugeRange_FailsImmediatelyWithoutAllocating()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("1 to 1000000000000").Evaluate(doc));
        ex.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_SEQUENCE_LENGTH");
    }

    [Test]
    public void NestedForLoop_ExhaustsStepBudget()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        var ctx = new XmlXPath2Context { Options = new XmlXPath2Options { MaxEvaluationSteps = 500 } };
        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("for $a in 1 to 100, $b in 1 to 100 return $a + $b").Evaluate(doc, ctx));
        ex.FailureCode.ShouldBe("CXML_XPATH_LIMIT_STEPS");
    }
    [TestCase("matches('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa!', '(a+)+$')")]
    [TestCase("matches('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa!', '(a|aa)+$')")]
    [TestCase("matches('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', '(a*)*b')")]
    public void ReDoSPatterns_CompleteQuicklyUnderNonBacktracking(string expr)
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        var sw = Stopwatch.StartNew();
        bool result = XmlXPath2Expression.Compile(expr).EvaluateBoolean(doc);
        sw.Stop();
        result.ShouldBeFalse();
        (sw.Elapsed < TimeSpan.FromSeconds(2)).ShouldBeTrue($"Regex took too long: {sw.Elapsed}");
    }
    [TestCase("matches('aa', '(a)\\1')")]
    [TestCase("matches('aa', '(?<g>a)\\k<g>')")]
    [TestCase("matches('ab', 'a(?=b)')")]
    [TestCase("matches('ac', 'a(?!b)')")]
    [TestCase("matches('ab', '(?<=a)b')")]
    [TestCase("matches('cb', '(?<!a)b')")]
    [TestCase("matches('aa', '(?>a+)a')")]
    [TestCase("replace('ab', '(a)', '$1x')")]
    public void ForbiddenRegexConstructs_FailClosed(string expr)
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile(expr).Evaluate(doc));
        ex.FailureCode.ShouldBe("CXML_XPATH2_UNSUPPORTED_REGEX");
    }

    [Test]
    public void RegexPatternLengthLimit_Enforced()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        string longPat = new('a', 100);
        var ctx = new XmlXPath2Context { Options = new XmlXPath2Options { MaxRegexPatternLength = 32 } };
        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile($"matches('abc', '{longPat}')").Evaluate(doc, ctx));
        ex.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_REGEX_PATTERN");
    }

    [Test]
    public void StringAmplification_HitsMaxStringLengthAndTotalBudget()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        var opts = new XmlXPath2Options { MaxStringLength = 128, MaxTotalStringChars = 256 };
        var ctx = new XmlXPath2Context { Options = opts };

        XmlXPathException exJoin = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("string-join(for $i in 1 to 100 return 'abcd', '')").Evaluate(doc, ctx));
        exJoin.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_STRING_LENGTH");

        XmlXPathException exReplace = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("replace('aaaaaaaaaaaaaaaaaaaa', 'a', '1234567890')").Evaluate(doc, ctx));
        exReplace.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_STRING_LENGTH");
    }
    [TestCase("doc('file:///etc/passwd')")]
    [TestCase("doc('http://169.254.169.254/latest/meta-data/')")]
    [TestCase("doc-available('file:///etc/passwd')")]
    [TestCase("document('file:///etc/passwd')")]
    public void ExternalDocumentFunctions_FailClosedByDefault(string expr)
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile(expr).Evaluate(doc));
        ex.FailureCode.ShouldBe("CXML_XPATH2_EXTERNAL_DOCUMENT_DENIED");
    }

    [Test]
    public void AstDepthAndEvaluationDepthAndCancellation_Enforced()
    {
        string deep = new string('(', 40) + "1" + new string(')', 40);
        XmlXPathException astEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile(deep, options: new XmlXPath2Options { MaxAstDepth = 20 }));
        astEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_AST_DEPTH");

        using XmlDocument doc = XmlDocument.Parse("<r/>");
        string evalDeep = string.Concat(Enumerable.Repeat("not(", 12)) + "true()" + new string(')', 12);
        XmlXPath2Expression compiled = XmlXPath2Expression.Compile(evalDeep);
        XmlXPathException depthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            compiled.Evaluate(doc, new XmlXPath2Context { Options = new XmlXPath2Options { MaxEvaluationDepth = 4 } }));
        depthEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_DEPTH");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        ShouldlyTestExtensions.ShouldThrowExact<OperationCanceledException>(() =>
            XmlXPath2Expression.Compile("1 to 500").Evaluate(doc, new XmlXPath2Context { CancellationToken = cts.Token }));
    }

    [Test]
    public void GeneralComparison_DistinctValues_Translate_AndDeepEqual_AreBudgeted()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        var tightSteps = new XmlXPath2Context { Options = new XmlXPath2Options { MaxEvaluationSteps = 5_000 } };

        // Quadratic general comparison must trip step budget instead of running 1,000,000 pairs.
        XmlXPathException cmpEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("(1 to 1000) = (1001 to 2000)").Evaluate(doc, tightSteps));
        cmpEx.FailureCode.ShouldBe("CXML_XPATH_LIMIT_STEPS");

        // Hash-backed distinct-values handles 5,000 items quickly and respects step budget.
        var sw = Stopwatch.StartNew();
        long distinctCount = XmlXPath2Expression.Compile("count(distinct-values(1 to 5000))").Evaluate(doc)[0].AsInteger();
        sw.Stop();
        distinctCount.ShouldBe(5000L);
        (sw.Elapsed < TimeSpan.FromSeconds(2)).ShouldBeTrue($"distinct-values took too long: {sw.Elapsed}");

        // Mixed numeric/string distinct-values parity (including xs:float vs xs:decimal/xs:integer).
        XmlXPath2Expression.Compile("count(distinct-values((xs:decimal('0.1'), xs:float('0.1'))))").Evaluate(doc)[0].AsInteger().ShouldBe(1L);
        XmlXPath2Expression.Compile("count(distinct-values((xs:float('0.1'), xs:decimal('0.1'))))").Evaluate(doc)[0].AsInteger().ShouldBe(1L);
        XmlXPath2Expression.Compile("count(distinct-values((xs:integer(16777217), xs:float('16777216'))))").Evaluate(doc)[0].AsInteger().ShouldBe(1L);
        XmlXPath2Expression.Compile("count(distinct-values((xs:float('16777216'), xs:integer(16777217))))").Evaluate(doc)[0].AsInteger().ShouldBe(1L);
        XmlXPath2Expression.Compile("count(distinct-values((xs:integer(1), xs:decimal('1.0'), xs:double('1.0'))))").Evaluate(doc)[0].AsInteger().ShouldBe(1L);
        XmlXPath2Expression.Compile("count(distinct-values((xs:string('1'), xs:untypedAtomic('1'))))").Evaluate(doc)[0].AsInteger().ShouldBe(1L);

        // Dictionary-backed translate enforces MaxStringLength and stays linear.
        string bigMap = new string('a', 2000) + "b";
        string translated = XmlXPath2Expression.Compile($"translate('ab', '{bigMap}', '{new string('x', 2000)}y')").EvaluateString(doc);
        translated.ShouldBe("xy");
        XmlXPathException transLenEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("translate('abcdefghij', 'a', 'z')").Evaluate(doc, new XmlXPath2Context { Options = new XmlXPath2Options { MaxStringLength = 5 } }));
        transLenEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_STRING_LENGTH");

        // Hash-indexed deep-equal on elements with many attributes respects step budget and ImplicitTimezone.
        string attrs = string.Concat(Enumerable.Range(0, 60).Select(i => $" a{i}='{i}'"));
        using XmlDocument attrDoc = XmlDocument.Parse($"<r><x{attrs}/><y{attrs}/></r>");
        XmlXPath2Expression.Compile("deep-equal(/r/x, /r/x)").EvaluateBoolean(attrDoc).ShouldBeTrue();
        XmlXPathException deEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("deep-equal(/r/x, /r/x)").Evaluate(attrDoc, new XmlXPath2Context { Options = new XmlXPath2Options { MaxEvaluationSteps = 40 } }));
        deEx.FailureCode.ShouldBe("CXML_XPATH_LIMIT_STEPS");

        var plusTwo = new XmlXPath2Context { ImplicitTimezone = TimeSpan.FromHours(2) };
        XmlXPath2Expression.Compile("deep-equal(xs:dateTime('2025-01-01T12:00:00'), xs:dateTime('2025-01-01T10:00:00Z'))").EvaluateBoolean(doc, plusTwo).ShouldBeTrue();
        XmlXPath2Expression.Compile("deep-equal(xs:dateTime('2025-01-01T12:00:00'), xs:dateTime('2025-01-01T10:00:00Z'))").EvaluateBoolean(doc).ShouldBeFalse();
    }

    [Test]
    public void RoundExtremePrecision_SignedZeroNaNHash_CrossDocOrder_ConcatLinear_AndSpecFixes()
    {
        using XmlDocument doc = XmlDocument.Parse("<r><a/></r>");

        // Extreme precision in round / round-half-to-even must not throw OverflowException or produce NaN.
        XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('2.5'), 1000000000000)").EvaluateDecimal(doc).ShouldBe(2.5m);
        XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('2.5'), -1000000000000)").EvaluateDecimal(doc).ShouldBe(0m);
        XmlXPath2Expression.Compile("round-half-to-even(xs:double('1.5'), 400)").EvaluateDouble(doc).ShouldBe(1.5);
        XmlXPath2Expression.Compile("round-half-to-even(xs:double('1.5'), -400)").EvaluateDouble(doc).ShouldBe(0.0);
        double.IsNaN(XmlXPath2Expression.Compile("round(xs:double('1e300'), 20)").EvaluateDouble(doc)).ShouldBeFalse();
        XmlXPath2Expression.Compile("round(xs:decimal('2.5'), 1000000000000)").EvaluateDecimal(doc).ShouldBe(2.5m);
        XmlXPath2Expression.Compile("round(xs:decimal('2.5'), -1000000000000)").EvaluateDecimal(doc).ShouldBe(0m);
        XmlXPathException roundOv = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('79228162514264337593543950335'), -28)").Evaluate(doc));
        roundOv.FailureCode.ShouldBe("FOAR0002");
        XmlXPathException roundOv29Even = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('79228162514264337593543950335'), -29)").Evaluate(doc));
        roundOv29Even.FailureCode.ShouldBe("FOAR0002");
        XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('50000000000000000000000000000'), -29)").EvaluateDecimal(doc).ShouldBe(0m);
        XmlXPathException roundOv29Pos = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("round(xs:decimal('50000000000000000000000000000'), -29)").Evaluate(doc));
        roundOv29Pos.FailureCode.ShouldBe("FOAR0002");
        XmlXPath2Expression.Compile("round(xs:decimal('79228162514264337593543950335'), 1)").EvaluateDecimal(doc).ShouldBe(79228162514264337593543950335m);

        // Signed zero and NaN Equals/GetHashCode agreement.
        XdmItem posZero = XdmItem.FromDouble(0.0);
        XdmItem negZero = XdmItem.FromDouble(-0.0);
        negZero.ShouldBe(posZero);
        negZero.GetHashCode().ShouldBe(posZero.GetHashCode());
        XdmItem nan1 = XdmItem.FromDouble(double.NaN);
        XdmItem nan2 = XdmItem.FromDouble(BitConverter.Int64BitsToDouble(unchecked((long)0x7FF8000000000001UL)));
        nan2.ShouldBe(nan1);
        nan2.GetHashCode().ShouldBe(nan1.GetHashCode());

        // Cross-document << / >> strict weak ordering via monotonic doc IDs.
        var docRes = new DictionaryXmlXPath2DocumentResolver()
            .Add("urn:d1", "<d1/>")
            .Add("urn:d2", "<d2/>");
        var resCtx = new XmlXPath2Context { DocumentResolver = docRes };
        bool d1BeforeD2 = XmlXPath2Expression.Compile("doc('urn:d1') << doc('urn:d2')").EvaluateBoolean(doc, resCtx);
        bool d2BeforeD1 = XmlXPath2Expression.Compile("doc('urn:d2') << doc('urn:d1')").EvaluateBoolean(doc, resCtx);
        d2BeforeD1.ShouldNotBe(d1BeforeD2);

        // Linear concat string budget charging (quadratic would be 10+20+30+40+50=150 > 60).
        var concatCtx = new XmlXPath2Context { Options = new XmlXPath2Options { MaxStringLength = 60, MaxTotalStringChars = 60 } };
        string joined = XmlXPath2Expression.Compile("concat('0123456789','0123456789','0123456789','0123456789','0123456789')").EvaluateString(doc, concatCtx);
        joined.Length.ShouldBe(50);

        // namespace-uri-for-prefix requires element node.
        XmlXPathException nsEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("namespace-uri-for-prefix('xml', /)").Evaluate(doc));
        nsEx.FailureCode.ShouldBe("XPTY0004");

        // Whitespace after ':' before '*' rejected.
        var ns = new XmlNamespaceContext().AddNamespace("p", "urn:p");
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("/p: *", ns));

        // doc-available returns false on resolver IO/parse exception, while preserving LimitExceeded and null-resolver denial.
        var throwingCtx = new XmlXPath2Context { DocumentResolver = new ThrowingResolver() };
        XmlXPath2Expression.Compile("doc-available('urn:boom')").EvaluateBoolean(doc, throwingCtx).ShouldBeFalse();
        var limitCtx = new XmlXPath2Context { DocumentResolver = new LimitThrowingResolver() };
        XmlXPathException limitEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("doc-available('urn:quota')").Evaluate(doc, limitCtx));
        limitEx.FailureCode.ShouldBe("STX_TEST_LIMIT");

        // Nested container deduplication for //a//b[1].
        using XmlDocument nested = XmlDocument.Parse("<r><a><a><b id='x'/><b id='y'/></a></a></r>");
        XmlXPath2Expression.Compile("//a//b[1]").EvaluateNodes(nested).ShouldHaveSingleItem();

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
            x2.ShouldBe(x1);
        }
    }

    [Test]
    public void FastPathEdgeCases_ShadowingStreamingAttributesPathsPredicatesSumAndReentrancy()
    {
        // 1. Nested & multi-binding variable shadowing in quantified and for expressions
        using XmlDocument doc = XmlDocument.Parse(
            "<root xmlns:p='urn:p'>" +
            "<!-- comment --><group><item a='1' p:a='ns1' b='10'>t1</item><item a='2' b='20' opt='x'>t2</item><item a='3' b='30'>t3</item></group>" +
            "<empty/></root>");
        var ns = new XmlNamespaceContext().AddNamespace("p", "urn:p");

        XmlXPath2Expression.Compile(
            "every $x in (1, 2) satisfies (some $x in ($x, 10) satisfies $x eq 10) and $x le 2").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("for $x in (1, 2), $x in ($x, $x * 10) return $x").Evaluate(doc).Select(i => i.AsInteger()).ToArray().ShouldBe(            [1L, 10L, 2L, 20L]);
        XmlXPath2Expression.Compile("every $x in () satisfies false()").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("some $x in () satisfies true()").EvaluateBoolean(doc).ShouldBeFalse();
        XmlXPath2Expression.Compile("for $x in () return $x").Evaluate(doc).ShouldBeEmpty();
        XmlXPath2Expression.Compile("for $x in (42) return $x + 1").Evaluate(doc)[0].AsInteger().ShouldBe(43L);

        // Streaming child-axis quantified expressions (mixed trivia, nested shadowing, short-circuit, sequence limit)
        XmlXPathNode rootElem = XmlXPath2Expression.Compile("/root").EvaluateNodes(doc)[0];
        XmlXPathNode groupElem = XmlXPath2Expression.Compile("/root/group").EvaluateNodes(doc)[0];
        XmlXPath2Expression.Compile(
            "every $g in group satisfies some $i in $g/item satisfies $i/@a eq '2'", ns).EvaluateBoolean(rootElem).ShouldBeTrue();
        XmlXPath2Expression.Compile(
            "every $g in group satisfies every $g in $g/item satisfies exists($g/@a)").EvaluateBoolean(rootElem).ShouldBeTrue();
        XmlXPath2Expression.Compile(
            "every $x in item satisfies (every $x in ('z') satisfies $x eq 'z') and ($x/@a = ('1', '2', '3'))").EvaluateBoolean(groupElem).ShouldBeTrue();
        XmlXPath2Expression.Compile("every $g in missing satisfies false()").EvaluateBoolean(rootElem).ShouldBeTrue();

        var tightSeq = new XmlXPath2Context { Options = new XmlXPath2Options { MaxSequenceLength = 2 } };
        XmlXPathException seqEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("every $i in item satisfies true()").EvaluateBoolean(groupElem, tightSeq));
        seqEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_SEQUENCE_LENGTH");
        XmlXPath2Expression.Compile("every $i in item satisfies $i/@a eq '999'").EvaluateBoolean(groupElem, tightSeq).ShouldBeFalse();

        // 2. Single named attribute fast path vs wildcard namespace / predicate / non-element / atomic
        XmlXPath2Expression.Compile("string(/root/group/item[1]/@a)", ns).EvaluateString(doc).ShouldBe("1");
        XmlXPath2Expression.Compile("string(/root/group/item[1]/@p:a)", ns).EvaluateString(doc).ShouldBe("ns1");
        XmlXPath2Expression.Compile("/root/group/item[1]/@missing", ns).Evaluate(doc).ShouldBeEmpty();
        XmlXPath2Expression.Compile("count(/root/group/item[1]/@*:a)", ns).Evaluate(doc)[0].AsInteger().ShouldBe(2L);
        XmlXPath2Expression.Compile("string(/root/group/item[2]/@a[. eq '2'])", ns).EvaluateString(doc).ShouldBe("2");
        XmlXPath2Expression.Compile("/root/group/item[1]/text()/@a", ns).Evaluate(doc).ShouldBeEmpty();
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("(1)/@a").Evaluate(doc)).FailureCode.ShouldBe("XPTY0019");

        // 3. EvalPath atomicArr trim/spill/error and singleton fast paths
        XmlXPath2Expression.Compile("string(/root/group/item/@opt)").EvaluateString(doc).ShouldBe("x");
        XmlXPath2Expression.Compile("/root/group/item/(xs:integer(@a), xs:integer(@b))").Evaluate(doc).Select(i => i.AsInteger()).ToArray().ShouldBe(            [1L, 10L, 2L, 20L, 3L, 30L]);
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("/root/group/item/(if (@a eq '1') then . else xs:integer(@a))").Evaluate(doc)).FailureCode.ShouldBe("XPTY0018");
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("/root/group/item/xs:integer(@a)/child").Evaluate(doc)).FailureCode.ShouldBe("XPTY0019");
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("(1)/child").Evaluate(doc)).FailureCode.ShouldBe("XPTY0019");
        XmlXPath2Expression.Compile("()/child").Evaluate(doc).ShouldBeEmpty();

        // 4. In-place node predicates (forward + reverse axes, chained, empty survivor)
        XmlXPath2Expression.Compile("string(/root/group/item[position() > 1][last()]/@a)").EvaluateString(doc).ShouldBe("3");
        XmlXPath2Expression.Compile("string(/root/group/item[3]/preceding-sibling::item[1]/@a)").EvaluateString(doc).ShouldBe("2");
        XmlXPath2Expression.Compile("/root/group/item[@a eq 'nope'][1]").Evaluate(doc).ShouldBeEmpty();

        // 5. EvalSum primitive fast path (integer, integer overflow -> decimal, mixed int+decimal, decimal overflow, double fallback)
        XmlXPath2Expression.Compile("sum((1, 2, 3))").Evaluate(doc)[0].AsInteger().ShouldBe(6L);
        XmlXPath2Expression.Compile("sum((9223372036854775807, 1))").Evaluate(doc)[0].AtomicType.ShouldBe(XdmAtomicType.Decimal);
        XmlXPath2Expression.Compile("sum((9223372036854775807, 1))").EvaluateDecimal(doc).ShouldBe(9223372036854775808m);
        XmlXPath2Expression.Compile("sum((1, xs:decimal('2.5'), 3))").EvaluateDecimal(doc).ShouldBe(6.5m);
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("sum((xs:decimal('79228162514264337593543950335'), xs:decimal('1')))").Evaluate(doc)).FailureCode.ShouldBe("FOAR0002");
        XmlXPath2Expression.Compile("sum((xs:decimal('1.5'), xs:double('2.0')))").EvaluateDouble(doc).ShouldBe(3.5);
        XmlXPath2Expression.Compile("sum((), 99)").Evaluate(doc)[0].AsInteger().ShouldBe(99L);

        // 6. Pooled XPath2ExecutionState reentrancy + strict regex length check on cached pattern
        var extNs = new XmlNamespaceContext().AddNamespace("ext", "urn:ext");
        XmlXPath2Expression innerExpr = XmlXPath2Expression.Compile("string(current()/@a)");
        var reentrantCtx = new XmlXPath2Context();
        XmlXPathNode item1 = XmlXPath2Expression.Compile("/root/group/item[1]").EvaluateNodes(doc)[0];
        XmlXPathNode item2 = XmlXPath2Expression.Compile("/root/group/item[2]").EvaluateNodes(doc)[0];
        reentrantCtx.SetFunction("reenter", (_, _) =>
            XdmSequence.Singleton(XdmItem.FromString(innerExpr.EvaluateString(item1, new XmlXPath2Context { CurrentNode = item1 }))), "urn:ext");
        XmlXPath2Expression.Compile("concat(ext:reenter(), '|', string(current()/@a))", extNs).EvaluateString(item2, reentrantCtx).ShouldBe("1|2");

        XmlXPath2Expression.Compile("matches('abc', 'a+b+c+')").EvaluateBoolean(doc).ShouldBeTrue();
        var strictRx = new XmlXPath2Context { Options = new XmlXPath2Options { MaxRegexPatternLength = 3 } };
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("matches('abc', 'a+b+c+')").EvaluateBoolean(doc, strictRx)).FailureCode.ShouldBe("CXML_XPATH2_LIMIT_REGEX_PATTERN");

        // 7. Fused descendant-child with predicate (//step[pred]) must preserve document order even when current.Count == 1
        using XmlDocument nestedPosDoc = XmlDocument.Parse("<root><a><item id=\"1\"/><item id=\"2\"/></a><item id=\"3\"/></root>");
        XmlXPath2Expression.Compile("//item[1]").EvaluateNodes(nestedPosDoc).Select(n => n.EnumerateAttributes().First().StringValue).ToArray().ShouldBe(            ["1", "3"]);

        using XmlDocument nestedAttrDoc = XmlDocument.Parse("<root><item id=\"1\"><item id=\"2\"/></item><item id=\"3\"/></root>");
        XmlXPath2Expression.Compile("//item[@id]").EvaluateNodes(nestedAttrDoc).Select(n => n.EnumerateAttributes().First().StringValue).ToArray().ShouldBe(            ["1", "2", "3"]);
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
    [TestCase("+",false)]
    [TestCase("-",false)]
    [TestCase("*",false)]
    [TestCase("div",false)]
    [TestCase("idiv",false)]
    [TestCase("mod",false)]
    [TestCase("or",false)]
    [TestCase("and",false)]
    [TestCase("|",false)]
    [TestCase("union",false)]
    [TestCase("intersect",false)]
    [TestCase("except",false)]
    [TestCase("||",true)]
    [TestCase("!",true)]
    public void ChainedBinaryOperators_RespectMaxAstDepth(string op, bool xpath3)
    {
        string atom = op is "|" or "union" or "intersect" or "except" ? "/r" : "1";
        string expr = string.Join($" {op} ", Enumerable.Repeat(atom, 30));
        var opts = new XmlXPath2Options { MaxAstDepth = 16, EnableXPath3Subset = xpath3 };
        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile(expr, options: opts));
        ex.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_AST_DEPTH");
    }

    [Test]
    public void ChainedArrowOperators_RespectMaxAstDepth()
    {
        string expr = "'x'" + string.Concat(Enumerable.Repeat(" => string()", 30));
        var opts = new XmlXPath2Options { MaxAstDepth = 16, EnableXPath3Subset = true };
        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile(expr, options: opts));
        ex.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_AST_DEPTH");
    }

    [Test]
    public void MultiBindingForAndQuantified_RespectMaxAstDepthAndMaxEvaluationDepth()
    {
        using XmlDocument doc = XmlDocument.Parse("<r><x/></r>");

        // 1. Compile-time MaxAstDepth catches huge multi-binding chains before execution
        string manyForBindings = "for " + string.Join(", ", Enumerable.Range(0, 80).Select(i => $"$v{i} in 1")) + " return 1";
        XmlXPathException astForEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile(manyForBindings, options: new XmlXPath2Options { MaxAstDepth = 32 }));
        astForEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_AST_DEPTH");

        string manySomeBindings = "some " + string.Join(", ", Enumerable.Range(0, 80).Select(i => $"$v{i} in 1")) + " satisfies true()";
        XmlXPathException astSomeEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile(manySomeBindings, options: new XmlXPath2Options { MaxAstDepth = 32 }));
        astSomeEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_AST_DEPTH");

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
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => forSingle.Evaluate(doc, tightDepth)).FailureCode.ShouldBe("CXML_XPATH2_LIMIT_DEPTH");
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => forMulti.Evaluate(doc, tightDepth)).FailureCode.ShouldBe("CXML_XPATH2_LIMIT_DEPTH");
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => someExpr.Evaluate(doc, tightDepth)).FailureCode.ShouldBe("CXML_XPATH2_LIMIT_DEPTH");
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => everyExpr.Evaluate(doc, tightDepth)).FailureCode.ShouldBe("CXML_XPATH2_LIMIT_DEPTH");
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => streamChildSome.Evaluate(doc.RootElement, tightDepth)).FailureCode.ShouldBe("CXML_XPATH2_LIMIT_DEPTH");
    }

    [Test]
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
        XmlXPathException ex1 = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => loopExpr.Evaluate(doc, ctxTightLocal));
        ex1.FailureCode.ShouldBe("CXML_XPATH_LIMIT_STEPS");

        var smallSharedBudget = new XmlXPathExecutionBudget(150);
        var ctxTightShared = new XmlXPath2Context
        {
            Options = new XmlXPath2Options { MaxEvaluationSteps = 5_000_000 },
            Budget = smallSharedBudget,
        };
        XmlXPathException ex2 = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => loopExpr.Evaluate(doc, ctxTightShared));
        ex2.FailureCode.ShouldBe("CXML_XPATH_LIMIT_STEPS");
    }

    [Test]
    public void RegexQuantifierBound_And_CharClassSmuggling_FailClosed()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");

        // Quantifier > 10,000 rejected before Regex symbolic-NFA construction
        XmlXPathException minEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("matches('abc', 'a{10001}')").Evaluate(doc));
        minEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_REGEX_QUANTIFIER");

        XmlXPathException maxEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("matches('abc', 'a{1,10001}')").Evaluate(doc));
        maxEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_REGEX_QUANTIFIER");

        // Unescaped '[' inside '[a[b]' must NOT leave validator stuck in inCharClass
        XmlXPathException smuggledBackref = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("matches('axxx', '[a[b](x)\\1')").Evaluate(doc));
        smuggledBackref.FailureCode.ShouldBe("CXML_XPATH2_UNSUPPORTED_REGEX");

        XmlXPathException smuggledQuantifier = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("matches('axxx', '[a[b]x{10001}')").Evaluate(doc));
        smuggledQuantifier.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_REGEX_QUANTIFIER");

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
            XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
                XmlXPath2Expression.Compile(smuggledExpr).Evaluate(doc));
            ex.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
            ex.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_REGEX_QUANTIFIER");
        }

        // Valid character class subtraction, leading ']', and <= 9,999 quantifier (10,000 NFA states) continue to work
        XmlXPath2Expression.Compile("matches('abc', '[a-z-[m-p]]+')").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("matches('a', '[a-[m-p]]+')").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("matches(']a', '[]a]+')").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("matches('abc', 'a{9999}')").EvaluateBoolean(doc).ShouldBeFalse();
    }

    [TestCase("matches('a', '((a{100}){101})')")]
    [TestCase("matches('a', '(a{1000}){1000}')")]
    [TestCase("matches('a', '((a{100}){100}){100}')")]
    [TestCase("matches('a', '(?:a{100}){101}')")]
    [TestCase("matches('a', '(?<g>a{100}){101}')")]
    [TestCase("""matches('a', "(?'g'a{100}){101}")""")]
    [TestCase("matches('a', '([a-z]{100}){101}')")]
    [TestCase("matches('a', '(a{500}|b{500}|c{500}){10}')")]
    [TestCase("matches('a', '(a{100}){101,}')")]
    [TestCase("matches('a', '((a{100})+){101}')")]
    [TestCase("matches('a', '(?x)(a{100}) {101}')")]
    [TestCase("matches('a', '(a{100}) #comment\n{101}', 'x')")]
    [TestCase("matches('a', '(a{100})(?#c){101}')")]
    [TestCase("matches('a', '(a{100})(?i){101}')")]
    [TestCase("replace('a', '(a{100}){101}', 'b')")]
    [TestCase("tokenize('a', '(a{100}){101}')")]
    public void NestedRegexQuantifiers_FailClosedWithLimitExceeded(string expr)
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile(expr).Evaluate(doc));
        ex.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_REGEX_QUANTIFIER");
    }

    [Test]
    public void EscapedAndBoundedRegexQuantifiers_RemainAllowed()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");

        XmlXPath2Expression.Compile(@"matches('a', '\(a{100}\){101}')").EvaluateBoolean(doc).ShouldBeFalse();
        XmlXPath2Expression.Compile(@"matches('a{10001}', 'a\{10001\}')").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("matches('aaaa', '(a{2}){2}')").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("matches('a', '(a{20}){20}')").EvaluateBoolean(doc).ShouldBeFalse();
        XmlXPath2Expression.Compile("matches('a', 'a{9999}')").EvaluateBoolean(doc).ShouldBeFalse();
        XmlXPath2Expression.Compile("matches('a', '(a|b){5000}')").EvaluateBoolean(doc).ShouldBeFalse();
    }

    [TestCase("urn:example:normal")]
    [TestCase("urn:o'reilly")]
    [TestCase("urn:double\"quote")]
    [TestCase("urn:a'b\"c")]
    [TestCase("'\"'")]
    [TestCase("''\"'")]
    [TestCase("urn:a' or '1'='1")]
    [TestCase("urn:a' or \"1\"=\"1")]
    public void SchematronSvrlLocation_RoundTripsThroughXPath1AndXPath2(string namespaceUri)
    {
        const string sch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern>
                <rule context="*[local-name()='Item']">
                  <assert test="false()">Expected failure.</assert>
                </rule>
              </pattern>
            </schema>
            """;

        string escapedNs = namespaceUri
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
        string xml = $"<Root xmlns=\"urn:other\"><Secret>decoy</Secret><Item xmlns=\"{escapedNs}\">target-payload</Item></Root>";

        SchematronSchema schema = SchematronSchema.Compile(sch);
        using XmlDocument doc = XmlDocument.Parse(xml);
        SchematronReport report = schema.Validate(doc);
        report.IsValid.ShouldBeFalse();
        report.Findings.ShouldHaveSingleItem();

        string location = report.Findings[0].Location;

        IReadOnlyList<XmlXPathNode> xpath1Nodes = XmlXPathExpression.Compile(location).EvaluateNodeSet(doc);
        xpath1Nodes.ShouldHaveSingleItem();
        xpath1Nodes[0].LocalName.ShouldBe("Item");
        xpath1Nodes[0].NamespaceUri.ShouldBe(namespaceUri);
        xpath1Nodes[0].StringValue.ShouldBe("target-payload");

        IReadOnlyList<XmlXPathNode> xpath2Nodes = XmlXPath2Expression.Compile(location).EvaluateNodes(doc);
        xpath2Nodes.ShouldHaveSingleItem();
        xpath2Nodes[0].LocalName.ShouldBe("Item");
        xpath2Nodes[0].NamespaceUri.ShouldBe(namespaceUri);
        xpath2Nodes[0].StringValue.ShouldBe("target-payload");
    }
    [TestCase("collection('file:///etc')")]
    [TestCase("uri-collection('file:///etc')")]
    [TestCase("unparsed-text('file:///etc/passwd')")]
    [TestCase("unparsed-text-lines('file:///etc/passwd')")]
    [TestCase("unparsed-text-available('file:///etc/passwd')")]
    [TestCase("environment-variable('PATH')")]
    [TestCase("available-environment-variables()")]
    public void ExternalAndEnvironmentFunctions_AreAbsentAndFailClosed(string expr)
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile(expr).Evaluate(doc));
        ex.FailureKind.ShouldBe(XmlXPathFailureKind.UnknownFunction);
        ex.FailureCode.ShouldBe("XPST0017");
    }

    [Test]
    public void ParameterizedVariables_And_VariableResolver_NeutralizeXPathInjectionPayloads()
    {
        using XmlDocument doc = XmlDocument.Parse(
            "<users><user role='admin' id='alice'>secret</user><user role='guest' id='bob'>public</user></users>");

        const string injection = "' or '1'='1";
        XmlXPath2Expression query = XmlXPath2Expression.Compile("/users/user[@id eq $uid]/text()");

        var directCtx = new XmlXPath2Context().SetVariable("uid", XdmSequence.Singleton(XdmItem.FromString(injection)));
        query.Evaluate(doc, directCtx).ShouldBeEmpty();

        var resolverCtx = new XmlXPath2Context
        {
            VariableResolver = new MapVariableResolver(new Dictionary<(string, string), XdmSequence>
            {
                [("", "uid")] = XdmSequence.Singleton(XdmItem.FromString(injection)),
                [("urn:auth", "uid")] = XdmSequence.Singleton(XdmItem.FromString("bob")),
            }),
        };
        query.Evaluate(doc, resolverCtx).ShouldBeEmpty();

        var ns = new XmlNamespaceContext().AddNamespace("a", "urn:auth");
        XmlXPath2Expression nsQuery = XmlXPath2Expression.Compile("string(/users/user[@id eq $a:uid])", ns);
        nsQuery.EvaluateString(doc, resolverCtx).ShouldBe("public");
    }
}
