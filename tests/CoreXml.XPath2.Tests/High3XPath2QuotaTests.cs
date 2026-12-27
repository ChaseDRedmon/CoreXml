using CoreXml.Dom;
using CoreXml.Schematron;
using CoreXml.XPath;
using CoreXml.XPath2;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.XPath2.Tests;

public sealed class High3XPath2QuotaTests
{
    [Test]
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
        XmlXPathException dataEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("for $i in 1 to 1000 return data(/*)").Evaluate(doc, ctx));
        dataEx.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        dataEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_STRING_LENGTH");

        XmlXPathException strEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("for $i in 1 to 1000 return string(/*)").Evaluate(doc, ctx));
        strEx.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        strEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_STRING_LENGTH");
    }

    [Test]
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

        XmlXPath2Expression.Compile("(1 to 100) = /*").EvaluateBoolean(doc, enoughForOnceCtx).ShouldBeTrue();
        XmlXPath2Expression.Compile("/* = (1 to 100)").EvaluateBoolean(doc, enoughForOnceCtx).ShouldBeTrue();

        // When node string exceeds MaxTotalStringChars even once, both directions fail closed.
        var tooTightCtx = new XmlXPath2Context
        {
            Options = new XmlXPath2Options
            {
                MaxStringLength = 100_000,
                MaxTotalStringChars = 25_000,
            },
        };

        XmlXPathException leftEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("/* = (1 to 100)").EvaluateBoolean(doc, tooTightCtx));
        leftEx.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        leftEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_STRING_LENGTH");

        XmlXPathException rightEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("(1 to 100) = /*").EvaluateBoolean(doc, tooTightCtx));
        rightEx.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        rightEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_STRING_LENGTH");
    }

    [Test]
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

        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("string-to-codepoints(/*)").Evaluate(doc, ctx));
        ex.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_SEQUENCE_LENGTH");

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
        cps.Count.ShouldBe(100);
        cps[0].AsInteger().ShouldBe(0x1F600L);
    }

    [Test]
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
            XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
                XmlXPath2Expression.Compile(castExpr).Evaluate(doc, ctx));
            ex.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
            ex.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_STRING_LENGTH");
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
        XmlXPathException topLenEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("/*").EvaluateString(doc, tightLenCtx));
        topLenEx.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        topLenEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_STRING_LENGTH");

        var tightTotalCtx = new XmlXPath2Context
        {
            Options = new XmlXPath2Options
            {
                MaxStringLength = 200_000,
                MaxTotalStringChars = 50_000,
            },
        };
        XmlXPathException topTotalEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("/*").EvaluateString(doc, tightTotalCtx));
        topTotalEx.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        topTotalEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_STRING_LENGTH");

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
        XmlXPathException schEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => compiledSch.Validate(schXml));
        schEx.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        schEx.FailureCode.ShouldBe("CXML_XPATH2_LIMIT_STRING_LENGTH");
    }
}
