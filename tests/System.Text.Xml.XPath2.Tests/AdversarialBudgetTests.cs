using System.Diagnostics;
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
}
