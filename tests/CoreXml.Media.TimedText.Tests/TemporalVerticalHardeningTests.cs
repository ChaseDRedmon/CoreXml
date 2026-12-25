using CoreXml.Media.TimedText;
using Xunit;

namespace CoreXml.Media.TimedText.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [Theory]
    [InlineData("+1s")]
    [InlineData("-1s")]
    [InlineData(".5s")]
    [InlineData("1.s")]
    [InlineData("00:00:01:1")]
    public void TtmlTimecode_RejectsSignedMalformedOffsetAndShortFrame(string expr)
    {
        Assert.False(TtmlTimecode.TryParse(expr, out _));
    }

    [Fact]
    public void TtmlTimecode_RejectsHours24PlusOnlyForClockTimebase()
    {
        var clockCtx = new TtmlTimecodeContext { Timebase = TtmlTimebase.Clock };
        var mediaCtx = new TtmlTimecodeContext { Timebase = TtmlTimebase.Media };
        Assert.False(TtmlTimecode.TryParse("24:00:00", out _, clockCtx));
        Assert.True(TtmlTimecode.TryParse("24:00:00", out _, mediaCtx));
    }

    [Fact]
    public void TtmlTimecode_Int128MinValue_SafeFormatting_CheckedNegation_AndClockOverflow()
    {
        TtmlTimecode min = TtmlTimecode.FromRational(Int128.MinValue, 1);
        Assert.StartsWith("-", min.FormatOffsetSeconds(), StringComparison.Ordinal);
        Assert.Throws<OverflowException>(() => -min);
        Assert.Throws<OverflowException>(() => TtmlTimecode.FromRational(Int128.MinValue, Int128.MinValue));
        Assert.Equal((Int128)3, TtmlTimecode.FromRational(Int128.MinValue, 3).Denominator);

        TtmlTimecode huge = TtmlTimecode.FromRational(Int128.MaxValue / 2, 1);
        Assert.Equal("TTML_TIMECODE_OVERFLOW", Assert.Throws<TtmlFormatException>(() => huge.FormatClockTime(TtmlTimecodeContext.Default)).ErrorCode);
    }

    [Fact]
    public void TtmlDocument_AndEbuTtdValidator_HandleDurWithEnd_AndValidateContainerSpanTiming()
    {
        const string bothEndAndDur = """
            <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttp="http://www.w3.org/ns/ttml#parameter" ttp:timeBase="media" xml:lang="en">
              <body><div>
                <p xml:id="c1" begin="0s" end="10s" dur="4s">Shortened</p>
                <p xml:id="c2" begin="0s" dur="3s">DurOnly</p>
              </div></body>
            </tt>
            """;

        TtmlDocument doc = TtmlDocument.Parse(bothEndAndDur);
        Assert.Equal(TtmlTimecode.FromSeconds(4), doc.Cues[0].End);
        Assert.Equal(TtmlTimecode.FromSeconds(3), doc.Cues[1].End);

        TtmlValidationResult ebu = EbuTtdValidator.Validate(doc);
        Assert.False(ebu.IsValid);
        Assert.Contains(ebu.Issues, i => string.Equals(i.Code, "EBUTTD_CUE_DUR_FORBIDDEN", StringComparison.Ordinal) && string.Equals(i.Location, "c1", StringComparison.Ordinal));
        Assert.Contains(ebu.Issues, i => string.Equals(i.Code, "EBUTTD_CUE_TIMING_REQUIRED", StringComparison.Ordinal) && string.Equals(i.Location, "c2", StringComparison.Ordinal));

        const string badSpan = """
            <tt xmlns="http://www.w3.org/ns/ttml" xml:lang="en">
              <body><div><p begin="0s" end="2s"><span dur="bad">hi</span></p></div></body>
            </tt>
            """;
        Assert.Throws<TtmlFormatException>(() => TtmlDocument.Parse(badSpan));

        const string badBodyDur = """
            <tt xmlns="http://www.w3.org/ns/ttml" xml:lang="en">
              <body dur="+5s"><div><p begin="0s" end="2s">hi</p></div></body>
            </tt>
            """;
        Assert.Throws<TtmlFormatException>(() => TtmlDocument.Parse(badBodyDur));
    }
}
