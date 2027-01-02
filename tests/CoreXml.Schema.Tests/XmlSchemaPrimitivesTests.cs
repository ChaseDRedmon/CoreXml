using System.Text.RegularExpressions;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Schema.Tests;

public sealed class XmlSchemaPrimitivesTests
{
    [Test]
    public void XmlSchemaRegex_TranslateToDotNetPattern_NullThrows()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSchemaRegex.TranslateToDotNetPattern(null!));
    }

    [Test]
    public void XmlSchemaRegex_TranslateToDotNetPattern_EscapesAnchorsDotClassesAndUnicodeBlocks()
    {
        XmlSchemaRegex.TranslateToDotNetPattern("^.$").ShouldBe(@"\A(?:\^[^\r\n]\$)\z");
        XmlSchemaRegex.TranslateToDotNetPattern("[^a.z^$]").ShouldBe(@"\A(?:[^a.z^$])\z");
        XmlSchemaRegex.TranslateToDotNetPattern(@"\d\D").ShouldBe(@"\A(?:\p{Nd}\P{Nd})\z");
        XmlSchemaRegex.TranslateToDotNetPattern(@"\w\W").ShouldBe(@"\A(?:[^\p{P}\p{Z}\p{C}][\p{P}\p{Z}\p{C}])\z");
        XmlSchemaRegex.TranslateToDotNetPattern(@"[\w\W]").ShouldBe(@"\A(?:[\u0000-\uFFFF-[\p{P}\p{Z}\p{C}]\p{P}\p{Z}\p{C}])\z");

        XmlSchemaRegex.TranslateToDotNetPattern(@"\p{IsGreek}").ShouldBe(@"\A(?:\p{IsGreekandCoptic})\z");
        XmlSchemaRegex.TranslateToDotNetPattern(@"\P{IsCombiningMarksforSymbols}").ShouldBe(@"\A(?:\P{IsCombiningDiacriticalMarksforSymbols})\z");
        XmlSchemaRegex.TranslateToDotNetPattern(@"\p{IsPrivateUse}").ShouldBe(@"\A(?:\p{IsPrivateUseArea})\z");

        string nameTranslated = XmlSchemaRegex.TranslateToDotNetPattern(@"\i\c*\s\S\I\C");
        nameTranslated.ShouldStartWith(@"\A(?:",Shouldly.Case.Sensitive);
        nameTranslated.ShouldEndWith(@")\z",Shouldly.Case.Sensitive);
        nameTranslated.ShouldContain(@"\x20\x09\x0A\x0D",Shouldly.Case.Sensitive);
    }
    [TestCase(@"\p{IsGreek")]
    [TestCase(@"\P{Lu")]
    public void XmlSchemaRegex_TranslateToDotNetPattern_UnterminatedPropertyThrows(string pattern)
    {
        XmlSchemaException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => XmlSchemaRegex.TranslateToDotNetPattern(pattern));
        ex.ErrorCode.ShouldBe(XmlSchemaErrorCode.SchemaCompileError);
    }

    [Test]
    public void XmlSchemaRegex_Compile_ValidatesArguments()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSchemaRegex.Compile(null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlSchemaRegex.Compile("a", maxPatternLength: 0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlSchemaRegex.Compile("a", maxPatternLength: -5));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlSchemaRegex.Compile("a", matchTimeout: TimeSpan.Zero));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlSchemaRegex.Compile("a", matchTimeout: TimeSpan.FromMilliseconds(-2)));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlSchemaRegex.Compile("a+", matchTimeout: Regex.InfiniteMatchTimeout));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlSchemaRegex.Compile("a+", matchTimeout: TimeSpan.FromSeconds(11)));

        Regex bounded = XmlSchemaRegex.Compile("a+", matchTimeout: TimeSpan.FromSeconds(1));
        bounded.MatchTimeout.ShouldBe(TimeSpan.FromSeconds(1));
        bounded.Options.ShouldBe(RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

        Regex defaultTimeout = XmlSchemaRegex.Compile("a+");
        defaultTimeout.MatchTimeout.ShouldBe(TimeSpan.FromMilliseconds(250));
    }

    [Test]
    public void XmlSchemaRegex_Compile_EnforcesMaxLengthAndAnchoringAndUnicodeAliases()
    {
        XmlSchemaException limitEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => XmlSchemaRegex.Compile("abcd", maxPatternLength: 3));
        limitEx.ErrorCode.ShouldBe(XmlSchemaErrorCode.LimitExceeded);

        Regex literalAnchors = XmlSchemaRegex.Compile("^foo$");
        literalAnchors.IsMatch("^foo$").ShouldBeTrue();
        literalAnchors.IsMatch("foo").ShouldBeFalse();
        literalAnchors.IsMatch("x^foo$y").ShouldBeFalse();

        Regex dot = XmlSchemaRegex.Compile(".");
        dot.IsMatch("a").ShouldBeTrue();
        dot.IsMatch("\n").ShouldBeFalse();
        dot.IsMatch("\r").ShouldBeFalse();

        Regex greek = XmlSchemaRegex.Compile(@"\p{IsGreek}+");
        greek.IsMatch("αβγ").ShouldBeTrue();
        greek.IsMatch("abc").ShouldBeFalse();

        Regex name = XmlSchemaRegex.Compile(@"\i\c*");
        name.IsMatch("_item-1.0").ShouldBeTrue();
        name.IsMatch("1item").ShouldBeFalse();
    }
    [TestCase(@"(a)\1")]
    [TestCase("(?=a)a")]
    [TestCase("(?!a)b")]
    [TestCase("(?<=a)b")]
    [TestCase("(?<!a)b")]
    [TestCase("(?>a)")]
    [TestCase("(a{1000}){1000}")]
    [TestCase("(a{500}|b{500}|c{500}|d{500}|e{500}){20}")]
    [TestCase("[unclosed")]
    [TestCase(@"\p{IsBasicLatin")]
    public void XmlSchemaRegex_Compile_InvalidOrUnsupportedPatternThrowsSchemaCompileError(string pattern)
    {
        XmlSchemaException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => XmlSchemaRegex.Compile(pattern));
        ex.ErrorCode.ShouldBe(XmlSchemaErrorCode.SchemaCompileError);
    }
    [TestCase("a{10000000}")]
    [TestCase("a{1,10001}")]
    [TestCase("a{99999999999999999999}")]
    public void XmlSchemaRegex_Compile_ExcessiveQuantifierThrowsLimitExceeded(string pattern)
    {
        XmlSchemaException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => XmlSchemaRegex.Compile(pattern));
        ex.ErrorCode.ShouldBe(XmlSchemaErrorCode.LimitExceeded);
    }
    [TestCase(-1,true)]
    [TestCase(-2,false)]
    [TestCase(-5,true)]
    [TestCase(-101,false)]
    [TestCase(-401,true)]
    [TestCase(1900,false)]
    [TestCase(2000,true)]
    [TestCase(2023,false)]
    [TestCase(2024,true)]
    public void XmlSchemaTemporal_IsProlepticLeapYear_FollowsNoYearZeroConvention(int year, bool expected)
    {
        XmlSchemaTemporal.IsProlepticLeapYear(year).ShouldBe(expected);
    }

    [Test]
    public void XmlSchemaTemporal_YearZeroAndInvalidMonthThrow()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlSchemaTemporal.IsProlepticLeapYear(0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlSchemaTemporal.DaysInProlepticMonth(0, 1));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlSchemaTemporal.DaysInProlepticMonth(2024, 0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlSchemaTemporal.DaysInProlepticMonth(2024, 13));
    }
    [TestCase(-1,2,29)]
    [TestCase(-2,2,28)]
    [TestCase(1900,2,28)]
    [TestCase(2000,2,29)]
    [TestCase(2024,4,30)]
    [TestCase(2024,6,30)]
    [TestCase(2024,9,30)]
    [TestCase(2024,11,30)]
    [TestCase(2024,12,31)]
    public void XmlSchemaTemporal_DaysInProlepticMonth_ReturnsExpectedDays(int year, int month, int expected)
    {
        XmlSchemaTemporal.DaysInProlepticMonth(year, month).ShouldBe(expected);
    }
    [TestCase("",true,null)]
    [TestCase("Z",true,0)]
    [TestCase("+00:00",true,0)]
    [TestCase("-00:00",true,0)]
    [TestCase("+14:00",true,14 * 60)]
    [TestCase("-14:00",true,-14 * 60)]
    [TestCase("+05:30",true,5 * 60 + 30)]
    [TestCase("-08:15",true,-(8 * 60 + 15))]
    [TestCase("+14:01",false,null)]
    [TestCase("-14:01",false,null)]
    [TestCase("+15:00",false,null)]
    [TestCase("+00:60",false,null)]
    [TestCase("z",false,null)]
    [TestCase("+5:00",false,null)]
    [TestCase("+05:000",false,null)]
    [TestCase("+05-00",false,null)]
    [TestCase("Z ",false,null)]
    [TestCase("UTC",false,null)]
    [TestCase("+0a:00",false,null)]
    public void XmlSchemaTemporal_TryParseTimezone_ExactSlice(string text, bool expectedOk, int? expectedMinutes)
    {
        bool ok = XmlSchemaTemporal.TryParseTimezone(text, out TimeSpan? offset);
        ok.ShouldBe(expectedOk);
        TimeSpan? expected = expectedMinutes is { } m ? TimeSpan.FromMinutes(m) : null;
        offset.ShouldBe(expected);
    }
    [TestCase("2024-02-29",2024,2,29,10)]
    [TestCase("-0001-02-29",-1,2,29,11)]
    [TestCase("10000-01-01",10000,1,1,11)]
    [TestCase("-10000-12-31Z",-10000,12,31,12)]
    [TestCase("2024-02-29T12:00:00Z",2024,2,29,10)]
    public void XmlSchemaTemporal_TryParseDatePart_ValidInputs(string text, int expectedYear, int expectedMonth, int expectedDay, int expectedConsumed)
    {
        XmlSchemaTemporal.TryParseDatePart(text, out int year, out int month, out int day, out int consumed).ShouldBeTrue();
        year.ShouldBe(expectedYear);
        month.ShouldBe(expectedMonth);
        day.ShouldBe(expectedDay);
        consumed.ShouldBe(expectedConsumed);
    }
    [TestCase("")]
    [TestCase("0000-01-01")]
    [TestCase("-0000-01-01")]
    [TestCase("00001-01-01")]
    [TestCase("-00001-01-01")]
    [TestCase("999-01-01")]
    [TestCase("2023-02-29")]
    [TestCase("-0002-02-29")]
    [TestCase("2024-00-01")]
    [TestCase("2024-13-01")]
    [TestCase("2024-04-31")]
    [TestCase("2024-01-00")]
    [TestCase("2024/01/01")]
    [TestCase("2024-01-1")]
    public void XmlSchemaTemporal_TryParseDatePart_InvalidInputsReturnFalseAndZeroOutputs(string text)
    {
        XmlSchemaTemporal.TryParseDatePart(text, out int year, out int month, out int day, out int consumed).ShouldBeFalse();
        year.ShouldBe(0);
        month.ShouldBe(0);
        day.ShouldBe(0);
        consumed.ShouldBe(0);
    }
}
