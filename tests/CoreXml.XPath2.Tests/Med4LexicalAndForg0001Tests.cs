using CoreXml.Dom;
using CoreXml.XPath;
using CoreXml.XPath2;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.XPath2.Tests;

public sealed class Med4LexicalAndForg0001Tests
{
    [TestCase("PT.S")]
    [TestCase("PT.5S")]
    [TestCase("-PT.5S")]
    [TestCase("PT5.S")]
    [TestCase("PT1.S")]
    [TestCase("P1D2M3Y")]
    [TestCase("PT1S2M")]
    [TestCase("P1Y1Y")]
    [TestCase("P1.5D")]
    public void Issue1317_XdmDuration_RejectsNonConformantLexicalForms(string lexical)
    {
        XdmDuration.TryParse(lexical, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XdmDuration.Parse(lexical));

        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile($"'{lexical}' cast as xs:duration").Evaluate(doc));
        ex.FailureCode.ShouldBe("FORG0001");
    }
    [TestCase("PT0.5S")]
    [TestCase("-PT0.5S")]
    [TestCase("PT5S")]
    [TestCase("P1Y2M3DT4H5M6.7S")]
    public void Issue1317_XdmDuration_AcceptsConformantLexicalForms(string lexical)
    {
        XdmDuration.TryParse(lexical, out _).ShouldBeTrue();
    }
    [TestCase("24:00:00.1")]
    [TestCase("24:00:00.00000001")]
    [TestCase("24:00:00.00000000000000000000000000001")]
    [TestCase("24:00:00.000000000000000000000000000001")]
    [TestCase("24:00:00.00000000000000000000000000001Z")]
    public void Issue1317_XdmTimeAndDateTime_Reject24HourWithAnyNonZeroFraction(string timeLexical)
    {
        XdmTime.TryParse(timeLexical, out _).ShouldBeFalse();
        XdmDateTime.TryParse("2025-05-01T" + timeLexical, out _).ShouldBeFalse();
    }

    [Test]
    public void Issue1317_XdmTimeAndDateTime_Accept24HourAllZeroFraction_AndRejectOverflowRollover()
    {
        XdmTime.TryParse("24:00:00.000000000000000000000000000000", out XdmTime t).ShouldBeTrue();
        t.Hour.ShouldBe(0);
        t.Second.ShouldBe(0m);

        XdmDateTime.TryParse("2025-05-01T24:00:00.000000000000000000000000000000Z", out XdmDateTime dt).ShouldBeTrue();
        dt.Day.ShouldBe(2);
        dt.Hour.ShouldBe(0);

        XdmDateTime.TryParse("9999-12-31T24:00:00Z", out _).ShouldBeFalse();
    }
    [TestCase("xs:integer")]
    [TestCase("xs:decimal")]
    [TestCase("xs:double")]
    [TestCase("xs:float")]
    [TestCase("xs:boolean")]
    [TestCase("xs:date")]
    [TestCase("xs:dateTime")]
    [TestCase("xs:time")]
    [TestCase("xs:duration")]
    [TestCase("xs:yearMonthDuration")]
    [TestCase("xs:dayTimeDuration")]
    [TestCase("xs:QName")]
    [TestCase("xs:NCName")]
    public void Issue1317_Forg0001CastFailure_NeverEchoesRawUntrustedValue(string targetType)
    {
        const string secret = "SECRET-PHI-99887766!";
        using XmlDocument doc = XmlDocument.Parse($"<r>{secret}</r>");

        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile($"string(/r) cast as {targetType}").Evaluate(doc));

        ex.FailureCode.ShouldBe("FORG0001");
        ex.Message.ShouldNotContain(secret,Shouldly.Case.Sensitive);
        if (ex.InnerException is not null)
            ex.InnerException.Message.ShouldNotContain(secret,Shouldly.Case.Sensitive);
    }
    [TestCase("xs:date('2025-01-01')")]
    [TestCase("xs:dateTime('2025-01-01T00:00:00Z')")]
    [TestCase("xs:time('12:00:00Z')")]
    [TestCase("xs:duration('P1D')")]
    [TestCase("xs:integer(1)")]
    [TestCase("xs:decimal(1)")]
    [TestCase("xs:double(1)")]
    [TestCase("xs:float(1)")]
    [TestCase("xs:boolean(true())")]
    public void Issue1317_UntypedAtomicComparisonCoercion_Forg0001NeverEchoesRawInput(string rhsExpr)
    {
        const string secret = "SECRET-COERCE-VALUE-7744";
        using XmlDocument doc = XmlDocument.Parse($"<r>{secret}</r>");

        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile($"/r = {rhsExpr}").Evaluate(doc));

        ex.FailureCode.ShouldBe("FORG0001");
        ex.Message.ShouldNotContain(secret,Shouldly.Case.Sensitive);
        if (ex.InnerException is not null)
            ex.InnerException.Message.ShouldNotContain(secret,Shouldly.Case.Sensitive);
    }

    [Test]
    public void Issue1317_OutOfRangeIntegerCastAndXdmParse_NeverEchoRawValue()
    {
        const string secretNum = "987654321098";
        using XmlDocument doc = XmlDocument.Parse($"<r>{secretNum}</r>");

        XmlXPathException rangeEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("string(/r) cast as xs:short").Evaluate(doc));
        rangeEx.FailureCode.ShouldBe("FORG0001");
        rangeEx.Message.ShouldNotContain(secretNum,Shouldly.Case.Sensitive);

        const string secretLiteral = "SECRET-LITERAL-42";
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XdmDuration.Parse(secretLiteral)).Message.ShouldNotContain(secretLiteral,Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XdmDate.Parse(secretLiteral)).Message.ShouldNotContain(secretLiteral,Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XdmTime.Parse(secretLiteral)).Message.ShouldNotContain(secretLiteral,Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XdmDateTime.Parse(secretLiteral)).Message.ShouldNotContain(secretLiteral,Shouldly.Case.Sensitive);
    }
}
