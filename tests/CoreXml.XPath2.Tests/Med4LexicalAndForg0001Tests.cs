using CoreXml.Dom;
using CoreXml.XPath;
using CoreXml.XPath2;
using Xunit;

namespace CoreXml.XPath2.Tests;

public sealed class Med4LexicalAndForg0001Tests
{
    [Theory]
    [InlineData("PT.S")]
    [InlineData("PT.5S")]
    [InlineData("-PT.5S")]
    [InlineData("PT5.S")]
    [InlineData("PT1.S")]
    [InlineData("P1D2M3Y")]
    [InlineData("PT1S2M")]
    [InlineData("P1Y1Y")]
    [InlineData("P1.5D")]
    public void Issue1317_XdmDuration_RejectsNonConformantLexicalForms(string lexical)
    {
        Assert.False(XdmDuration.TryParse(lexical, out _));
        Assert.Throws<FormatException>(() => XdmDuration.Parse(lexical));

        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile($"'{lexical}' cast as xs:duration").Evaluate(doc));
        Assert.Equal("FORG0001", ex.FailureCode);
    }

    [Theory]
    [InlineData("PT0.5S")]
    [InlineData("-PT0.5S")]
    [InlineData("PT5S")]
    [InlineData("P1Y2M3DT4H5M6.7S")]
    public void Issue1317_XdmDuration_AcceptsConformantLexicalForms(string lexical)
    {
        Assert.True(XdmDuration.TryParse(lexical, out _));
    }

    [Theory]
    [InlineData("24:00:00.1")]
    [InlineData("24:00:00.00000001")]
    [InlineData("24:00:00.00000000000000000000000000001")]
    [InlineData("24:00:00.000000000000000000000000000001")]
    [InlineData("24:00:00.00000000000000000000000000001Z")]
    public void Issue1317_XdmTimeAndDateTime_Reject24HourWithAnyNonZeroFraction(string timeLexical)
    {
        Assert.False(XdmTime.TryParse(timeLexical, out _));
        Assert.False(XdmDateTime.TryParse("2025-05-01T" + timeLexical, out _));
    }

    [Fact]
    public void Issue1317_XdmTimeAndDateTime_Accept24HourAllZeroFraction_AndRejectOverflowRollover()
    {
        Assert.True(XdmTime.TryParse("24:00:00.000000000000000000000000000000", out XdmTime t));
        Assert.Equal(0, t.Hour);
        Assert.Equal(0m, t.Second);

        Assert.True(XdmDateTime.TryParse("2025-05-01T24:00:00.000000000000000000000000000000Z", out XdmDateTime dt));
        Assert.Equal(2, dt.Day);
        Assert.Equal(0, dt.Hour);

        Assert.False(XdmDateTime.TryParse("9999-12-31T24:00:00Z", out _));
    }

    [Theory]
    [InlineData("xs:integer")]
    [InlineData("xs:decimal")]
    [InlineData("xs:double")]
    [InlineData("xs:float")]
    [InlineData("xs:boolean")]
    [InlineData("xs:date")]
    [InlineData("xs:dateTime")]
    [InlineData("xs:time")]
    [InlineData("xs:duration")]
    [InlineData("xs:yearMonthDuration")]
    [InlineData("xs:dayTimeDuration")]
    [InlineData("xs:QName")]
    [InlineData("xs:NCName")]
    public void Issue1317_Forg0001CastFailure_NeverEchoesRawUntrustedValue(string targetType)
    {
        const string secret = "SECRET-PHI-99887766!";
        using XmlDocument doc = XmlDocument.Parse($"<r>{secret}</r>");

        XmlXPathException ex = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile($"string(/r) cast as {targetType}").Evaluate(doc));

        Assert.Equal("FORG0001", ex.FailureCode);
        Assert.DoesNotContain(secret, ex.Message, StringComparison.Ordinal);
        if (ex.InnerException is not null)
            Assert.DoesNotContain(secret, ex.InnerException.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("xs:date('2025-01-01')")]
    [InlineData("xs:dateTime('2025-01-01T00:00:00Z')")]
    [InlineData("xs:time('12:00:00Z')")]
    [InlineData("xs:duration('P1D')")]
    [InlineData("xs:integer(1)")]
    [InlineData("xs:decimal(1)")]
    [InlineData("xs:double(1)")]
    [InlineData("xs:float(1)")]
    [InlineData("xs:boolean(true())")]
    public void Issue1317_UntypedAtomicComparisonCoercion_Forg0001NeverEchoesRawInput(string rhsExpr)
    {
        const string secret = "SECRET-COERCE-VALUE-7744";
        using XmlDocument doc = XmlDocument.Parse($"<r>{secret}</r>");

        XmlXPathException ex = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile($"/r = {rhsExpr}").Evaluate(doc));

        Assert.Equal("FORG0001", ex.FailureCode);
        Assert.DoesNotContain(secret, ex.Message, StringComparison.Ordinal);
        if (ex.InnerException is not null)
            Assert.DoesNotContain(secret, ex.InnerException.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Issue1317_OutOfRangeIntegerCastAndXdmParse_NeverEchoRawValue()
    {
        const string secretNum = "987654321098";
        using XmlDocument doc = XmlDocument.Parse($"<r>{secretNum}</r>");

        XmlXPathException rangeEx = Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("string(/r) cast as xs:short").Evaluate(doc));
        Assert.Equal("FORG0001", rangeEx.FailureCode);
        Assert.DoesNotContain(secretNum, rangeEx.Message, StringComparison.Ordinal);

        const string secretLiteral = "SECRET-LITERAL-42";
        Assert.DoesNotContain(secretLiteral, Assert.Throws<FormatException>(() => XdmDuration.Parse(secretLiteral)).Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secretLiteral, Assert.Throws<FormatException>(() => XdmDate.Parse(secretLiteral)).Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secretLiteral, Assert.Throws<FormatException>(() => XdmTime.Parse(secretLiteral)).Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secretLiteral, Assert.Throws<FormatException>(() => XdmDateTime.Parse(secretLiteral)).Message, StringComparison.Ordinal);
    }
}
