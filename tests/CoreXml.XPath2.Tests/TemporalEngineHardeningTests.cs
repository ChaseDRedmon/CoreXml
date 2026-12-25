using CoreXml.Dom;
using CoreXml.Schematron;
using CoreXml.XPath;
using CoreXml.XPath2;
using Xunit;

namespace CoreXml.XPath2.Tests;

public sealed class TemporalEngineHardeningTests
{
    [Fact]
    public void TryParseTimePart_29Nines_NeverRoundsToSecond60OrThrows()
    {
        const string time29 = "12:34:59.99999999999999999999999999999";
        const string dt29 = "2026-01-01T12:34:59.99999999999999999999999999999Z";

        Assert.True(XdmTime.TryParse(time29, out XdmTime t));
        Assert.InRange(t.Second, 59m, 59.999999999999999999999999999m);
        Assert.True(XdmDateTime.TryParse(dt29, out XdmDateTime dt));
        Assert.InRange(dt.Second, 59m, 59.999999999999999999999999999m);

        using XmlDocument doc = XmlDocument.Parse("<r/>");
        Assert.True(XmlXPath2Expression.Compile($"'{time29}' castable as xs:time").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile($"'{dt29}' castable as xs:dateTime").EvaluateBoolean(doc));
    }

    [Fact]
    public void Add_TinyNegativeDuration_HandlesDecimalUnderflowWithoutRoundingErrorOrThrow()
    {
        XdmDuration tinyNeg = XdmDuration.FromSeconds(-0.000000000000000000000001m);

        // XdmDate.Add checks r < 0m directly, so -1e-24s steps back to the previous calendar day.
        XdmDate d = XdmDate.Parse("2026-01-02") + tinyNeg;
        Assert.Equal("2026-01-01", d.ToString());

        // In XdmTime.Add and XdmDateTime.Add, (-1e-24m + 86400m) rounds in System.Decimal to 86400m,
        // so XdmTime wraps cleanly to 00:00:00 and XdmDateTime carries dayDelta + 1 back to 2026-01-02T00:00:00Z.
        XdmTime t = XdmTime.Parse("00:00:00") + tinyNeg;
        Assert.Equal("00:00:00", t.ToString());

        XdmDateTime dt = XdmDateTime.Parse("2026-01-02T00:00:00Z") + tinyNeg;
        Assert.Equal("2026-01-02T00:00:00Z", dt.ToString());
    }

    [Fact]
    public void DecimalDivisionRoundingRollover_59Point999s_NeverThrowsOrFormatsNegativeSeconds()
    {
        const string timeStr = "00:00:59.99999999999999999999999999999";
        const string timeZStr = "00:00:59.99999999999999999999999999999Z";
        const string dtStr = "2026-01-01T00:00:59.99999999999999999999999999999Z";

        XdmTime added = XdmTime.Parse(timeStr) + XdmDuration.FromSeconds(0m);
        Assert.Equal("00:00:59.999999999999999999999999999", added.ToString());

        using XmlDocument doc = XmlDocument.Parse("<r/>");
        Assert.Equal("00:00:59.999999999999999999999999999",
            XmlXPath2Expression.Compile($"xs:time('{timeStr}') + xs:dayTimeDuration('PT0S')").EvaluateString(doc));
        Assert.Equal("2026-01-01T00:00:59.999999999999999999999999999Z",
            XmlXPath2Expression.Compile($"xs:dateTime('{dtStr}') + xs:dayTimeDuration('PT0S')").EvaluateString(doc));
        Assert.Equal("00:00:59.999999999999999999999999999Z",
            XmlXPath2Expression.Compile($"adjust-time-to-timezone(xs:time('{timeZStr}'), xs:dayTimeDuration('PT0S'))").EvaluateString(doc));

        XdmDuration nearMinute = XdmDuration.FromSeconds(59.999999999999999999999999999m);
        Assert.Equal("PT59.999999999999999999999999999S", nearMinute.ToString());
        Assert.Equal(0, nearMinute.Minutes);
        Assert.Equal(59.999999999999999999999999999m, nearMinute.Seconds);
    }

    [Fact]
    public void DurationToString_DateCtors_And_TimezoneValidation_AreOverflowSafe()
    {
        // long.MinValue months and decimal.MaxValue seconds format cleanly without OverflowException
        Assert.Equal("-P768614336404564650Y8M", XdmDuration.FromMonths(long.MinValue).ToString());
        Assert.Equal("P916992621692874277703054DT23H32M15S", XdmDuration.FromSeconds(decimal.MaxValue).ToString());

        // Constructors enforce -9999..9999 and non-zero year
        Assert.Throws<ArgumentOutOfRangeException>(() => new XdmDate(0, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XdmDate(10000, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XdmDate(-10000, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XdmDateTime(10000, 1, 1, 0, 0, 0m));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XdmDateTime(-10000, 1, 1, 0, 0, 0m));

        // Sub-minute ticks and out-of-range offsets rejected
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlXPath2Context { ImplicitTimezone = TimeSpan.FromTicks(1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlXPath2Context { ImplicitTimezone = TimeSpan.FromSeconds(1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlXPath2Context { ImplicitTimezone = TimeSpan.FromMinutes(14 * 60 + 1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XdmDate(2026, 1, 1, TimeSpan.FromTicks(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XdmTime(0, 0, 0m, TimeSpan.FromTicks(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XdmDateTime(2026, 1, 1, 0, 0, 0m, TimeSpan.FromTicks(1)));
    }

    [Theory]
    [InlineData("'P1D' cast as xs:yearMonthDuration")]
    [InlineData("'P0D' cast as xs:yearMonthDuration")]
    [InlineData("'PT1S' cast as xs:yearMonthDuration")]
    [InlineData("'PT0M' cast as xs:yearMonthDuration")]
    [InlineData("'P1Y2M3D' cast as xs:yearMonthDuration")]
    [InlineData("'P1Y' cast as xs:dayTimeDuration")]
    [InlineData("'P1M' cast as xs:dayTimeDuration")]
    [InlineData("'P0M' cast as xs:dayTimeDuration")]
    [InlineData("'P1YT5M' cast as xs:dayTimeDuration")]
    public void DurationSubtypeCasts_RejectDisallowedDesignators_WithForg0001(string expr)
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile(expr).Evaluate(doc));
        Assert.Equal("FORG0001", ex.FailureCode);
    }

    [Fact]
    public void UntypedAtomicComparison_EnforcesDurationSubtypeLexicalRules()
    {
        using XmlDocument doc = XmlDocument.Parse("<r><ym>P1D</ym><dt>P1M</dt><ok>PT5M</ok></r>");

        Assert.Equal("FORG0001", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("/r/ym = xs:yearMonthDuration('P1M')").Evaluate(doc)).FailureCode);
        Assert.Equal("FORG0001", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("/r/dt = xs:dayTimeDuration('PT1S')").Evaluate(doc)).FailureCode);
        Assert.True(XmlXPath2Expression.Compile("/r/ok = xs:dayTimeDuration('PT300S')").EvaluateBoolean(doc));
    }

    [Fact]
    public void DurationOrdering_And_TemporalArithmetic_EmitNormativeFoErrorCodes()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>");

        // Ordering restricted to matching subtypes
        Assert.Equal("XPTY0004", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:duration('P1M') lt xs:duration('P2M')").Evaluate(doc)).FailureCode);
        Assert.Equal("XPTY0004", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:yearMonthDuration('P1M') lt xs:dayTimeDuration('P35D')").Evaluate(doc)).FailureCode);
        Assert.Equal("FORG0006", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("min((xs:duration('P1M'), xs:duration('P2M')))").Evaluate(doc)).FailureCode);
        Assert.Equal("FORG0006", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("max((xs:yearMonthDuration('P1M'), xs:dayTimeDuration('P35D')))").Evaluate(doc)).FailureCode);

        // Plain xs:duration rejected in date/dateTime/time/duration arithmetic
        Assert.Equal("XPTY0004", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:date('2026-01-01') + xs:duration('P1D')").Evaluate(doc)).FailureCode);
        Assert.Equal("XPTY0004", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:dateTime('2026-01-01T00:00:00Z') - xs:duration('P1D')").Evaluate(doc)).FailureCode);
        Assert.Equal("XPTY0004", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:duration('P1D') + xs:duration('P2D')").Evaluate(doc)).FailureCode);
        Assert.Equal("XPTY0004", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:duration('P1D') * 2").Evaluate(doc)).FailureCode);

        // NaN -> FOCA0005, * ±INF / div ±0 / overflow -> FODT0002, div ±INF -> zero duration
        Assert.Equal("FOCA0005", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:dayTimeDuration('PT1H') * xs:double('NaN')").Evaluate(doc)).FailureCode);
        Assert.Equal("FOCA0005", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:yearMonthDuration('P1Y') div xs:float('NaN')").Evaluate(doc)).FailureCode);
        Assert.Equal("FODT0002", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:dayTimeDuration('PT1H') * xs:double('INF')").Evaluate(doc)).FailureCode);
        Assert.Equal("FODT0002", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:yearMonthDuration('P1Y') * xs:float('-INF')").Evaluate(doc)).FailureCode);
        Assert.Equal("FODT0002", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:dayTimeDuration('PT1H') div 0").Evaluate(doc)).FailureCode);
        Assert.Equal("FODT0002", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:dayTimeDuration('PT1H') div xs:double('-0.0')").Evaluate(doc)).FailureCode);
        Assert.Equal("PT0S", XmlXPath2Expression.Compile("xs:dayTimeDuration('PT1H') div xs:double('INF')").EvaluateString(doc));
        Assert.Equal("P0M", XmlXPath2Expression.Compile("xs:yearMonthDuration('P1Y') div xs:float('-INF')").EvaluateString(doc));

        // Date/dateTime overflow -> FODT0001
        Assert.Equal("FODT0001", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:date('9999-12-31') + xs:dayTimeDuration('P1D')").Evaluate(doc)).FailureCode);
        Assert.Equal("FODT0001", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("xs:dateTime('-9999-01-01T00:00:00Z') - xs:dayTimeDuration('P1D')").Evaluate(doc)).FailureCode);

        // adjust-*-to-timezone checks
        Assert.Equal("XPTY0004", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("adjust-date-to-timezone(xs:date('2026-01-01Z'), xs:yearMonthDuration('P1M'))").Evaluate(doc)).FailureCode);
        Assert.Equal("XPTY0004", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("adjust-time-to-timezone(xs:time('12:00:00Z'), xs:duration('PT1H'))").Evaluate(doc)).FailureCode);
        Assert.Equal("FODT0003", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("adjust-dateTime-to-timezone(xs:dateTime('2026-01-01T00:00:00Z'), xs:dayTimeDuration('P99999999D'))").Evaluate(doc)).FailureCode);
        Assert.Equal("FODT0003", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("adjust-dateTime-to-timezone(xs:dateTime('2026-01-01T00:00:00Z'), xs:dayTimeDuration('PT14H1M'))").Evaluate(doc)).FailureCode);
        Assert.Equal("FODT0003", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("adjust-dateTime-to-timezone(xs:dateTime('2026-01-01T00:00:00Z'), xs:dayTimeDuration('PT30S'))").Evaluate(doc)).FailureCode);
        Assert.Equal("FODT0001", Assert.Throws<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("adjust-dateTime-to-timezone(xs:dateTime('9999-12-31T23:00:00Z'), xs:dayTimeDuration('PT2H'))").Evaluate(doc)).FailureCode);
    }

    [Fact]
    public void SchematronXPath2_TemporalAssertions_WorkEndToEnd()
    {
        const string sch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
              <pattern>
                <rule context="event">
                  <assert id="T-PARSE" test="@at castable as xs:dateTime">Invalid timestamp.</assert>
                  <assert id="T-SPAN" test="xs:dayTimeDuration(@span) ge xs:dayTimeDuration('PT0S')">Duration must be non-negative.</assert>
                  <assert id="T-ZERO" test="(xs:dayTimeDuration(@span) div xs:double('INF')) eq xs:dayTimeDuration('PT0S')">Div INF must be PT0S.</assert>
                </rule>
              </pattern>
            </schema>
            """;

        SchematronSchema schema = SchematronSchema.Compile(sch, new SchematronCompilationOptions().UseXPath2());
        SchematronReport ok = schema.Validate("""<event at="2026-01-01T12:34:59.99999999999999999999999999999Z" span="PT5M"/>""");
        Assert.True(ok.IsValid);
    }
}
