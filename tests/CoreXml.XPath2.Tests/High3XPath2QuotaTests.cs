using CoreXml.Dom;
using CoreXml.Schematron;
using CoreXml.XPath;
using CoreXml.XPath2;
using Xunit;

namespace CoreXml.XPath2.Tests;

public sealed class High3XPath2QuotaTests
{
    [Fact]
    public void RepeatedNodeDataAndString_EnforceMaxTotalStringChars()
    {
        // 100 KiB text payload inside /*.
        string payload = new('A', 100_000);
        using XmlDocument doc = XmlDocument.Parse($"<root>{payload}</root>");

        var ctx = new XmlXPath2Context
        {
            Options = new XmlXPath2Options
            {
                MaxStringLength = 200_000,
                MaxTotalStringChars = 500_000,
            },
        };

        // 1000 * 100,000 = 100,000,000 chars >> 500,000 budget.
        XmlXPathException dataEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("for $i in 1 to 1000 return data(/*)").Evaluate(doc, ctx));
        Assert.Equal(XmlXPathFailureKind.LimitExceeded, dataEx.FailureKind);
        Assert.Equal("CXML_XPATH2_LIMIT_STRING_LENGTH", dataEx.FailureCode);

        XmlXPathException strEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("for $i in 1 to 1000 return string(/*)").Evaluate(doc, ctx));
        Assert.Equal(XmlXPathFailureKind.LimitExceeded, strEx.FailureKind);
        Assert.Equal("CXML_XPATH2_LIMIT_STRING_LENGTH", strEx.FailureCode);
    }

    [Fact]
    public void GeneralComparison_PreAtomizesRightOnce_AndRespectsStringBudget()
    {
        // Right operand is a 50,000-char node; left has 100 items.
        // Without pre-atomization of right, 100 * 50,000 = 5,000,000 chars would blow the 200,000 char budget.
        // With pre-atomization, right is atomized once (50,000 <= 200,000).
        string largeNumericText = new string('0', 49_998) + "42";
        using XmlDocument doc = XmlDocument.Parse($"<root>{largeNumericText}</root>");

        var enoughForOnceCtx = new XmlXPath2Context
        {
            Options = new XmlXPath2Options
            {
                MaxStringLength = 100_000,
                MaxTotalStringChars = 200_000,
            },
        };

        Assert.True(XmlXPath2Expression.Compile("(1 to 100) = /*").EvaluateBoolean(doc, enoughForOnceCtx));
        Assert.True(XmlXPath2Expression.Compile("/* = (1 to 100)").EvaluateBoolean(doc, enoughForOnceCtx));

        // When node string exceeds MaxTotalStringChars even once, both directions fail closed.
        var tooTightCtx = new XmlXPath2Context
        {
            Options = new XmlXPath2Options
            {
                MaxStringLength = 100_000,
                MaxTotalStringChars = 25_000,
            },
        };

        XmlXPathException leftEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("/* = (1 to 100)").EvaluateBoolean(doc, tooTightCtx));
        Assert.Equal(XmlXPathFailureKind.LimitExceeded, leftEx.FailureKind);
        Assert.Equal("CXML_XPATH2_LIMIT_STRING_LENGTH", leftEx.FailureCode);

        XmlXPathException rightEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("(1 to 100) = /*").EvaluateBoolean(doc, tooTightCtx));
        Assert.Equal(XmlXPathFailureKind.LimitExceeded, rightEx.FailureKind);
        Assert.Equal("CXML_XPATH2_LIMIT_STRING_LENGTH", rightEx.FailureCode);
    }

    [Fact]
    public void StringToCodepoints_ExceedingMaxSequenceLength_FailsBeforeAllocatingMassiveList()
    {
        string bigText = new('x', 50_000);
        using XmlDocument doc = XmlDocument.Parse($"<root>{bigText}</root>");

        var ctx = new XmlXPath2Context
        {
            Options = new XmlXPath2Options
            {
                MaxSequenceLength = 1_000,
                MaxStringLength = 100_000,
                MaxTotalStringChars = 200_000,
            },
        };

        XmlXPathException ex = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("string-to-codepoints(/*)").Evaluate(doc, ctx));
        Assert.Equal(XmlXPathFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("CXML_XPATH2_LIMIT_SEQUENCE_LENGTH", ex.FailureCode);

        // Exact lower-bound check must NOT false-reject valid surrogate-pair strings (200 UTF-16 chars = 100 runes <= 100).
        string surrogatePayload = string.Concat(Enumerable.Repeat("\U0001F600", 100));
        using XmlDocument surrogateDoc = XmlDocument.Parse($"<root>{surrogatePayload}</root>");
        var exactSurrogateCtx = new XmlXPath2Context
        {
            Options = new XmlXPath2Options
            {
                MaxSequenceLength = 100,
            },
        };

        XdmSequence cps = XmlXPath2Expression.Compile("string-to-codepoints(/*)").Evaluate(surrogateDoc, exactSurrogateCtx);
        Assert.Equal(100, cps.Count);
        Assert.Equal(0x1F600L, cps[0].AsInteger());
    }

    [Fact]
    public void AtomicStringCastLoop_AndTopLevelEvaluateString_EnforceStringBudgets()
    {
        string payload = new('a', 100_000);
        using XmlDocument doc = XmlDocument.Parse($"<root>{payload}</root>");

        var ctx = new XmlXPath2Context
        {
            Options = new XmlXPath2Options
            {
                MaxStringLength = 200_000,
                MaxTotalStringChars = 500_000,
            },
        };

        foreach (string castExpr in new[]
        {
            "let $s := string(/*) return for $i in 1 to 1000 return xs:anyURI($s)",
            "let $s := string(/*) return for $i in 1 to 1000 return xs:token($s)",
            "let $s := string(/*) return for $i in 1 to 1000 return xs:normalizedString($s)",
            "let $s := string(/*) return for $i in 1 to 1000 return xs:untypedAtomic($s)",
        })
        {
            XmlXPathException ex = Assert.Throws<XmlXPathException>(() =>
                XmlXPath2Expression.Compile(castExpr).Evaluate(doc, ctx));
            Assert.Equal(XmlXPathFailureKind.LimitExceeded, ex.FailureKind);
            Assert.Equal("CXML_XPATH2_LIMIT_STRING_LENGTH", ex.FailureCode);
        }

        // Top-level EvaluateString on a single node enforces MaxStringLength and MaxTotalStringChars.
        var tightLenCtx = new XmlXPath2Context
        {
            Options = new XmlXPath2Options
            {
                MaxStringLength = 50_000,
                MaxTotalStringChars = 200_000,
            },
        };
        XmlXPathException topLenEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("/*").EvaluateString(doc, tightLenCtx));
        Assert.Equal(XmlXPathFailureKind.LimitExceeded, topLenEx.FailureKind);
        Assert.Equal("CXML_XPATH2_LIMIT_STRING_LENGTH", topLenEx.FailureCode);

        var tightTotalCtx = new XmlXPath2Context
        {
            Options = new XmlXPath2Options
            {
                MaxStringLength = 200_000,
                MaxTotalStringChars = 50_000,
            },
        };
        XmlXPathException topTotalEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("/*").EvaluateString(doc, tightTotalCtx));
        Assert.Equal(XmlXPathFailureKind.LimitExceeded, topTotalEx.FailureKind);
        Assert.Equal("CXML_XPATH2_LIMIT_STRING_LENGTH", topTotalEx.FailureCode);

        // Schematron XPath 2.0 single-item <value-of select="/root"/> charges SharedStringBudget across repeated evaluations.
        const string sch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
              <pattern id="p">
                <rule context="item">
                  <assert id="a1" test="false()"><value-of select="/root"/></assert>
                </rule>
              </pattern>
            </schema>
            """;
        SchematronCompilationOptions schOpts = new SchematronCompilationOptions().UseXPath2(new XmlXPath2Options
        {
            MaxStringLength = 50_000,
            MaxTotalStringChars = 40_000,
        });
        SchematronSchema compiledSch = SchematronSchema.Compile(sch, schOpts);
        string schXml = $"<root>{new string('Z', 15_000)}<item/><item/><item/><item/></root>";
        XmlXPathException schEx = Assert.Throws<XmlXPathException>(() => compiledSch.Validate(schXml));
        Assert.Equal(XmlXPathFailureKind.LimitExceeded, schEx.FailureKind);
        Assert.Equal("CXML_XPATH2_LIMIT_STRING_LENGTH", schEx.FailureCode);
    }
}
