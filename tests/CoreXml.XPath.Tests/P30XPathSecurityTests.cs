using System.Diagnostics;
using System.Text;
using CoreXml.Dom;
using CoreXml.XPath;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.XPath.Tests;

public sealed class P30XPathSecurityTests
{
    // =========================================================================
    // H-10 (#913): translate() O(|s| x |from|) CPU DoS, MaxSteps & Cancellation
    // =========================================================================

    [Test]
    public void H10_Translate_100KB_AsciiAndSurrogateRunes_CompletesLinearlyWithExactOutput()
    {
        // 1. 100 KB ASCII input: delete 'a'..'y', preserve 'z'
        string asciiB = string.Concat(Enumerable.Repeat("abcdz", 20_000)); // 100,000 chars -> 20,000 'z's
        string asciiA = new string('a', 50_000) + new string('b', 49_975) + "abcdefghijklmnopqrstuvwxy"; // 100,000 chars
        string asciiXml = $"<r><a>{asciiA}</a><b>{asciiB}</b></r>";

        using (XmlDocument doc = XmlDocument.Parse(asciiXml))
        {
            XmlXPathExpression expr = XmlXPathExpression.Compile("translate(/r/b, /r/a, '')");
            var sw = Stopwatch.StartNew();
            string result = expr.EvaluateString(doc);
            sw.Stop();

            result.Length.ShouldBe(20_000);
            result.ShouldBe(new string('z', 20_000));
            (sw.ElapsedMilliseconds < 1_000).ShouldBeTrue($"100 KB ASCII translate() took {sw.ElapsedMilliseconds} ms");
        }

        // 2. 100 KB supplementary Unicode (surrogate-pair Rune) input: delete U+1F600, keep U+1F680
        const string rocket = "\U0001F680";
        const string grin = "\U0001F600";
        string runeB = string.Concat(Enumerable.Repeat(grin + rocket, 25_000)); // 100,000 UTF-16 chars (50,000 runes)
        string runeA = string.Concat(Enumerable.Repeat(grin, 50_000)); // 100,000 UTF-16 chars
        string runeXml = $"<r><a>{runeA}</a><b>{runeB}</b></r>";

        using (XmlDocument runeDoc = XmlDocument.Parse(runeXml))
        {
            XmlXPathExpression expr = XmlXPathExpression.Compile("translate(/r/b, /r/a, '')");
            var sw = Stopwatch.StartNew();
            string result = expr.EvaluateString(runeDoc);
            sw.Stop();

            result.Length.ShouldBe(50_000);
            result.ShouldStartWith(rocket + rocket,Shouldly.Case.Sensitive);
            result.ShouldNotContain(grin,Shouldly.Case.Sensitive);
            (sw.ElapsedMilliseconds < 1_000).ShouldBeTrue($"100 KB surrogate translate() took {sw.ElapsedMilliseconds} ms");
        }
    }

    [Test]
    public void H10_Translate_MaxEvaluationStepsAndCancellationToken_AbortOversizedInputs()
    {
        string bigS = new string('x', 50_000);
        string bigFrom = new string('y', 50_000);
        using XmlDocument doc = XmlDocument.Parse($"<r><a>{bigFrom}</a><b>{bigS}</b></r>");
        XmlXPathExpression expr = XmlXPathExpression.Compile("translate(/r/b, /r/a, '')");

        // 1. MaxEvaluationSteps aborts oversized translate()
        var tightStepsCtx = new XmlXPathContext
        {
            Options = new XmlXPathOptions { MaxEvaluationSteps = 200 },
        };
        XmlXPathException stepEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => expr.EvaluateString(doc, tightStepsCtx));
        stepEx.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);

        // 2. Pre-canceled CancellationToken aborts translate()
        using var canceledCts = new CancellationTokenSource();
        canceledCts.Cancel();
        var canceledCtx = new XmlXPathContext { CancellationToken = canceledCts.Token };
        ShouldlyTestExtensions.ShouldThrowExact<OperationCanceledException>(() => expr.EvaluateString(doc, canceledCtx));

        // 3. Cancellation triggered mid-translation via a step-counting custom function before/during eval
        using var midCts = new CancellationTokenSource();
        var midCtx = new XmlXPathContext
        {
            CancellationToken = midCts.Token,
        };
        midCtx.SetFunction("cancel-now", (_, _) =>
        {
            midCts.Cancel();
            return XmlXPathValue.FromString(bigFrom);
        });
        XmlXPathExpression midExpr = XmlXPathExpression.Compile("translate(/r/b, cancel-now(), '')");
        ShouldlyTestExtensions.ShouldThrowExact<OperationCanceledException>(() => midExpr.EvaluateString(doc, midCtx));
    }

    [Test]
    public void H10_Translate_XPath10Semantics_FirstOccurrenceDeleteBeyondToEmptyFromAndSurrogates()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");

        // First-occurrence wins in 'from'
        XmlXPathExpression.Compile("translate('abca', 'aa', 'XY')").EvaluateString(doc).ShouldBe("XbcX");

        // Characters in 'from' beyond 'to' length are deleted
        XmlXPathExpression.Compile("translate('bar-foo', 'bfo', 'B')").EvaluateString(doc).ShouldBe("Bar-");

        // Empty 'from' returns 's' unchanged
        XmlXPathExpression.Compile("translate('unchanged', '', 'XYZ')").EvaluateString(doc).ShouldBe("unchanged");

        // Supplementary surrogate-pair mapping & deletion + BMP mix
        const string grin = "\U0001F600";
        const string rocket = "\U0001F680";
        const string star = "\U0001F31F";
        string expr = $"translate('{grin}a{rocket}{star}', '{grin}{rocket}{star}', '{star}Z')";
        XmlXPathExpression.Compile(expr).EvaluateString(doc).ShouldBe($"{star}aZ");
    }

    // =========================================================================
    // H-11 (#914): Unbounded concat() OOM bomb, MaxTotalStringChars & CompareValues
    // =========================================================================

    [Test]
    public void H11_Concat_1000ArgsOn100KBDoc_ThrowsStringLengthLimitWithBoundedAllocation()
    {
        string payload100K = new string('A', 100_000);
        using XmlDocument doc = XmlDocument.Parse($"<r>{payload100K}</r>");

        // Build concat(.,.,...,.) with 1,000 args (~2,008 chars <= MaxExpressionLength 8,192).
        var args = new StringBuilder(2_048);
        args.Append("concat(");
        for (int i = 0; i < 1_000; i++)
        {
            if (i > 0)
                args.Append(',');
            args.Append('.');
        }
        args.Append(')');

        XmlXPathExpression expr = XmlXPathExpression.Compile(args.ToString());

        long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => expr.EvaluateString(doc));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;

        ex.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("CXML_XPATH_LIMIT_STRING_LENGTH");
        (allocated < 5L * 1024 * 1024).ShouldBeTrue($"Expected bounded allocation < 5 MiB, actual {allocated:N0} bytes");
    }

    [Test]
    public void H11_MaxTotalStringChars_SharedBudgetAndSingleExpression_EnforcedAndAllowsNormalWorkloads()
    {
        string text1K = new string('Z', 1_000);
        using XmlDocument doc = XmlDocument.Parse($"<r>{text1K}</r>");

        var opts = new XmlXPathOptions
        {
            MaxStringLength = 5_000,
            MaxTotalStringChars = 3_500,
        };

        // Single-expression cumulative budget check across substring/normalize-space/concat
        XmlXPathExpression multiExpr = XmlXPathExpression.Compile(
            "concat(substring(., 1, 900), normalize-space(.), substring(., 1, 900))");
        // Within budget individually: note GetNodeStringValue charges 1000 per '.', then substring/normalize/concat exceed 3,500 cumulative chars.
        XmlXPathException singleEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            multiExpr.EvaluateString(doc, new XmlXPathContext { Options = opts }));
        singleEx.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        singleEx.FailureCode.ShouldBe("CXML_XPATH_LIMIT_STRING_LENGTH");

        // Shared XmlXPathExecutionBudget across sequential expressions
        var sharedBudget = new XmlXPathExecutionBudget(100_000);
        var sharedCtx = new XmlXPathContext
        {
            Options = new XmlXPathOptions { MaxStringLength = 5_000, MaxTotalStringChars = 2_500 },
            Budget = sharedBudget,
        };
        XmlXPathExpression subExpr = XmlXPathExpression.Compile("substring(., 1, 800)");
        subExpr.EvaluateString(doc, sharedCtx).Length.ShouldBe(800); // 1000 (node) + 800 (substring) = 1800 <= 2500
        XmlXPathException budgetEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => subExpr.EvaluateString(doc, sharedCtx));
        budgetEx.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        budgetEx.FailureCode.ShouldBe("CXML_XPATH_LIMIT_STRING_LENGTH");

        // Normal strings within budget succeed cleanly
        var normalCtx = new XmlXPathContext
        {
            Options = new XmlXPathOptions { MaxStringLength = 5_000, MaxTotalStringChars = 10_000 },
        };
        XmlXPathExpression.Compile("concat(substring(., 1, 900), substring(., 1, 900))").EvaluateString(doc, normalCtx).Length.ShouldBe(1_800);
    }

    [Test]
    public void H11_CompareValues_MultiNodeSet_ExactXPath10SemanticsAndLinearAllocation()
    {
        // Semantic correctness across =, !=, <, >
        using (XmlDocument semDoc = XmlDocument.Parse(
            "<r>" +
            "<a>10</a><a>20</a>" +
            "<b>20</b><b>30</b>" +
            "<c>5</c><c>10</c>" +
            "</r>"))
        {
            XmlXPathExpression.Compile("/r/a = /r/b").EvaluateBoolean(semDoc).ShouldBeTrue();   // 20 = 20
            XmlXPathExpression.Compile("/r/a != /r/b").EvaluateBoolean(semDoc).ShouldBeTrue();  // 10 != 20
            XmlXPathExpression.Compile("/r/a < /r/b").EvaluateBoolean(semDoc).ShouldBeTrue();   // 10 < 20
            XmlXPathExpression.Compile("/r/a > /r/b").EvaluateBoolean(semDoc).ShouldBeFalse();  // min(a)=10, max(b)=30 -> 20 > 20 false, 10 > 20 false
            XmlXPathExpression.Compile("/r/b > /r/c").EvaluateBoolean(semDoc).ShouldBeTrue();   // 20 > 5
            XmlXPathExpression.Compile("/r/c = /r/b").EvaluateBoolean(semDoc).ShouldBeFalse();  // {5,10} vs {20,30}
        }

        // O(N + M) string materialization & allocation test:
        // 300 left nodes x 300 right nodes, each with 4 KB text (no match on '=').
        // Naive O(N x M) inner-loop materialization would allocate 90,000 x 4 KB = ~360 MB!
        // With caching, only (300 + 300) x 4 KB = ~2.4 MB is materialized.
        const int n = 300;
        var sb = new StringBuilder(n * 2 * 4_200);
        sb.Append("<r>");
        string padL = new string('L', 4_000);
        string padR = new string('R', 4_000);
        for (int i = 0; i < n; i++)
            sb.Append("<l>").Append(padL).Append(i).Append("</l>");
        for (int i = 0; i < n; i++)
            sb.Append("<r>").Append(padR).Append(i).Append("</r>");
        sb.Append("</r>");

        using XmlDocument bigDoc = XmlDocument.Parse(sb.ToString());
        XmlXPathExpression eqExpr = XmlXPathExpression.Compile("/r/l = /r/r");

        // Warm up once
        _ = eqExpr.EvaluateBoolean(bigDoc);

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool matched = eqExpr.EvaluateBoolean(bigDoc);
        long alloc = GC.GetAllocatedBytesForCurrentThread() - before;

        matched.ShouldBeFalse();
        (alloc < 15L * 1024 * 1024).ShouldBeTrue($"CompareValues allocated {alloc:N0} bytes (expected O(N+M) < 15 MiB)");
    }

    // =========================================================================
    // L-06 (#934): MaxAstDepth enforcement on chained binary expressions
    // =========================================================================

    [Test]
    public void L06_ChainedBinaryOperators_RespectMaxAstDepth()
    {
        var opts = new XmlXPathOptions { MaxAstDepth = 64 };
        string[] chains =
        [
            string.Join(" + ", Enumerable.Repeat("1", 200)),
            string.Join(" * ", Enumerable.Repeat("1", 200)),
            string.Join(" | ", Enumerable.Repeat("a", 200)),
            string.Join(" or ", Enumerable.Repeat("a", 200)),
            string.Join(" and ", Enumerable.Repeat("a", 200)),
            string.Join(" = ", Enumerable.Repeat("1", 200)),
            string.Join(" < ", Enumerable.Repeat("1", 200)),
        ];

        foreach (string expr in chains)
        {
            XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPathExpression.Compile(expr, options: opts));
            ex.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
            ex.FailureCode.ShouldBe("CXML_XPATH_LIMIT_AST_DEPTH");
        }

        // Shorter chain well within MaxAstDepth still compiles cleanly.
        XmlXPathExpression.Compile(string.Join(" + ", Enumerable.Repeat("1", 10)), options: opts).ShouldNotBeNull();
    }
}
