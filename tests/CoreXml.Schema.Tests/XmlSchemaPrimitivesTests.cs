using System.Text.RegularExpressions;
using CoreXml.Schema;
using Xunit;

namespace CoreXml.Schema.Tests;

public sealed class XmlSchemaPrimitivesTests
{
    [Fact]
    public void XmlSchemaRegex_TranslateToDotNetPattern_NullThrows()
    {
        Assert.Throws<ArgumentNullException>(() => XmlSchemaRegex.TranslateToDotNetPattern(null!));
    }

    [Fact]
    public void XmlSchemaRegex_TranslateToDotNetPattern_EscapesAnchorsDotClassesAndUnicodeBlocks()
    {
        Assert.Equal(@"\A(?:\^[^\r\n]\$)\z", XmlSchemaRegex.TranslateToDotNetPattern("^.$"));
        Assert.Equal(@"\A(?:[^a.z^$])\z", XmlSchemaRegex.TranslateToDotNetPattern("[^a.z^$]"));
        Assert.Equal(@"\A(?:\p{Nd}\P{Nd})\z", XmlSchemaRegex.TranslateToDotNetPattern(@"\d\D"));
        Assert.Equal(@"\A(?:[^\p{P}\p{Z}\p{C}][\p{P}\p{Z}\p{C}])\z", XmlSchemaRegex.TranslateToDotNetPattern(@"\w\W"));
        Assert.Equal(@"\A(?:[\u0000-\uFFFF-[\p{P}\p{Z}\p{C}]\p{P}\p{Z}\p{C}])\z", XmlSchemaRegex.TranslateToDotNetPattern(@"[\w\W]"));

        Assert.Equal(@"\A(?:\p{IsGreekandCoptic})\z", XmlSchemaRegex.TranslateToDotNetPattern(@"\p{IsGreek}"));
        Assert.Equal(@"\A(?:\P{IsCombiningDiacriticalMarksforSymbols})\z", XmlSchemaRegex.TranslateToDotNetPattern(@"\P{IsCombiningMarksforSymbols}"));
        Assert.Equal(@"\A(?:\p{IsPrivateUseArea})\z", XmlSchemaRegex.TranslateToDotNetPattern(@"\p{IsPrivateUse}"));

        string nameTranslated = XmlSchemaRegex.TranslateToDotNetPattern(@"\i\c*\s\S\I\C");
        Assert.StartsWith(@"\A(?:", nameTranslated, StringComparison.Ordinal);
        Assert.EndsWith(@")\z", nameTranslated, StringComparison.Ordinal);
        Assert.Contains(@"\x20\x09\x0A\x0D", nameTranslated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"\p{IsGreek")]
    [InlineData(@"\P{Lu")]
    public void XmlSchemaRegex_TranslateToDotNetPattern_UnterminatedPropertyThrows(string pattern)
    {
        XmlSchemaException ex = Assert.Throws<XmlSchemaException>(() => XmlSchemaRegex.TranslateToDotNetPattern(pattern));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, ex.ErrorCode);
    }

    [Fact]
    public void XmlSchemaRegex_Compile_ValidatesArguments()
    {
        Assert.Throws<ArgumentNullException>(() => XmlSchemaRegex.Compile(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlSchemaRegex.Compile("a", maxPatternLength: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlSchemaRegex.Compile("a", maxPatternLength: -5));
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlSchemaRegex.Compile("a", matchTimeout: TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlSchemaRegex.Compile("a", matchTimeout: TimeSpan.FromMilliseconds(-2)));
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlSchemaRegex.Compile("a+", matchTimeout: Regex.InfiniteMatchTimeout));
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlSchemaRegex.Compile("a+", matchTimeout: TimeSpan.FromSeconds(11)));

        Regex bounded = XmlSchemaRegex.Compile("a+", matchTimeout: TimeSpan.FromSeconds(1));
        Assert.Equal(TimeSpan.FromSeconds(1), bounded.MatchTimeout);
        Assert.Equal(RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, bounded.Options);

        Regex defaultTimeout = XmlSchemaRegex.Compile("a+");
        Assert.Equal(TimeSpan.FromMilliseconds(250), defaultTimeout.MatchTimeout);
    }

    [Fact]
    public void XmlSchemaRegex_Compile_EnforcesMaxLengthAndAnchoringAndUnicodeAliases()
    {
        XmlSchemaException limitEx = Assert.Throws<XmlSchemaException>(() => XmlSchemaRegex.Compile("abcd", maxPatternLength: 3));
        Assert.Equal(XmlSchemaErrorCode.LimitExceeded, limitEx.ErrorCode);

        Regex literalAnchors = XmlSchemaRegex.Compile("^foo$");
        Assert.Matches(literalAnchors, "^foo$");
        Assert.DoesNotMatch(literalAnchors, "foo");
        Assert.DoesNotMatch(literalAnchors, "x^foo$y");

        Regex dot = XmlSchemaRegex.Compile(".");
        Assert.Matches(dot, "a");
        Assert.DoesNotMatch(dot, "\n");
        Assert.DoesNotMatch(dot, "\r");

        Regex greek = XmlSchemaRegex.Compile(@"\p{IsGreek}+");
        Assert.Matches(greek, "αβγ");
        Assert.DoesNotMatch(greek, "abc");

        Regex name = XmlSchemaRegex.Compile(@"\i\c*");
        Assert.Matches(name, "_item-1.0");
        Assert.DoesNotMatch(name, "1item");
    }

    [Theory]
    [InlineData(@"(a)\1")]
    [InlineData("(?=a)a")]
    [InlineData("(?!a)b")]
    [InlineData("(?<=a)b")]
    [InlineData("(?<!a)b")]
    [InlineData("(?>a)")]
    [InlineData("(a{1000}){1000}")]
    [InlineData("[unclosed")]
    [InlineData(@"\p{IsBasicLatin")]
    public void XmlSchemaRegex_Compile_InvalidOrUnsupportedPatternThrowsSchemaCompileError(string pattern)
    {
        XmlSchemaException ex = Assert.Throws<XmlSchemaException>(() => XmlSchemaRegex.Compile(pattern));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, ex.ErrorCode);
    }

    [Theory]
    [InlineData("a{10000000}")]
    [InlineData("a{1,10001}")]
    [InlineData("a{99999999999999999999}")]
    public void XmlSchemaRegex_Compile_ExcessiveQuantifierThrowsLimitExceeded(string pattern)
    {
        XmlSchemaException ex = Assert.Throws<XmlSchemaException>(() => XmlSchemaRegex.Compile(pattern));
        Assert.Equal(XmlSchemaErrorCode.LimitExceeded, ex.ErrorCode);
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(-2, false)]
    [InlineData(-5, true)]
    [InlineData(-101, false)]
    [InlineData(-401, true)]
    [InlineData(1900, false)]
    [InlineData(2000, true)]
    [InlineData(2023, false)]
    [InlineData(2024, true)]
    public void XmlSchemaTemporal_IsProlepticLeapYear_FollowsNoYearZeroConvention(int year, bool expected)
    {
        Assert.Equal(expected, XmlSchemaTemporal.IsProlepticLeapYear(year));
    }

    [Fact]
    public void XmlSchemaTemporal_YearZeroAndInvalidMonthThrow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlSchemaTemporal.IsProlepticLeapYear(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlSchemaTemporal.DaysInProlepticMonth(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlSchemaTemporal.DaysInProlepticMonth(2024, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlSchemaTemporal.DaysInProlepticMonth(2024, 13));
    }

    [Theory]
    [InlineData(-1, 2, 29)]
    [InlineData(-2, 2, 28)]
    [InlineData(1900, 2, 28)]
    [InlineData(2000, 2, 29)]
    [InlineData(2024, 4, 30)]
    [InlineData(2024, 6, 30)]
    [InlineData(2024, 9, 30)]
    [InlineData(2024, 11, 30)]
    [InlineData(2024, 12, 31)]
    public void XmlSchemaTemporal_DaysInProlepticMonth_ReturnsExpectedDays(int year, int month, int expected)
    {
        Assert.Equal(expected, XmlSchemaTemporal.DaysInProlepticMonth(year, month));
    }

    [Theory]
    [InlineData("", true, null)]
    [InlineData("Z", true, 0)]
    [InlineData("+00:00", true, 0)]
    [InlineData("-00:00", true, 0)]
    [InlineData("+14:00", true, 14 * 60)]
    [InlineData("-14:00", true, -14 * 60)]
    [InlineData("+05:30", true, 5 * 60 + 30)]
    [InlineData("-08:15", true, -(8 * 60 + 15))]
    [InlineData("+14:01", false, null)]
    [InlineData("-14:01", false, null)]
    [InlineData("+15:00", false, null)]
    [InlineData("+00:60", false, null)]
    [InlineData("z", false, null)]
    [InlineData("+5:00", false, null)]
    [InlineData("+05:000", false, null)]
    [InlineData("+05-00", false, null)]
    [InlineData("Z ", false, null)]
    [InlineData("UTC", false, null)]
    [InlineData("+0a:00", false, null)]
    public void XmlSchemaTemporal_TryParseTimezone_ExactSlice(string text, bool expectedOk, int? expectedMinutes)
    {
        bool ok = XmlSchemaTemporal.TryParseTimezone(text, out TimeSpan? offset);
        Assert.Equal(expectedOk, ok);
        TimeSpan? expected = expectedMinutes is { } m ? TimeSpan.FromMinutes(m) : null;
        Assert.Equal(expected, offset);
    }

    [Theory]
    [InlineData("2024-02-29", 2024, 2, 29, 10)]
    [InlineData("-0001-02-29", -1, 2, 29, 11)]
    [InlineData("10000-01-01", 10000, 1, 1, 11)]
    [InlineData("-10000-12-31Z", -10000, 12, 31, 12)]
    [InlineData("2024-02-29T12:00:00Z", 2024, 2, 29, 10)]
    public void XmlSchemaTemporal_TryParseDatePart_ValidInputs(string text, int expectedYear, int expectedMonth, int expectedDay, int expectedConsumed)
    {
        Assert.True(XmlSchemaTemporal.TryParseDatePart(text, out int year, out int month, out int day, out int consumed));
        Assert.Equal(expectedYear, year);
        Assert.Equal(expectedMonth, month);
        Assert.Equal(expectedDay, day);
        Assert.Equal(expectedConsumed, consumed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0000-01-01")]
    [InlineData("-0000-01-01")]
    [InlineData("00001-01-01")]
    [InlineData("-00001-01-01")]
    [InlineData("999-01-01")]
    [InlineData("2023-02-29")]
    [InlineData("-0002-02-29")]
    [InlineData("2024-00-01")]
    [InlineData("2024-13-01")]
    [InlineData("2024-04-31")]
    [InlineData("2024-01-00")]
    [InlineData("2024/01/01")]
    [InlineData("2024-01-1")]
    public void XmlSchemaTemporal_TryParseDatePart_InvalidInputsReturnFalseAndZeroOutputs(string text)
    {
        Assert.False(XmlSchemaTemporal.TryParseDatePart(text, out int year, out int month, out int day, out int consumed));
        Assert.Equal(0, year);
        Assert.Equal(0, month);
        Assert.Equal(0, day);
        Assert.Equal(0, consumed);
    }
}
