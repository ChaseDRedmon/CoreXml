using CoreXml.Media.TimedText;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Media.TimedText.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [TestCase("+1s")]
    [TestCase("-1s")]
    [TestCase(".5s")]
    [TestCase("1.s")]
    [TestCase("00:00:01:1")]
    public void TtmlTimecode_RejectsSignedMalformedOffsetAndShortFrame(string expr)
    {
        TtmlTimecode.TryParse(expr, out _).ShouldBeFalse();
    }

    [Test]
    public void TtmlTimecode_RejectsHours24PlusOnlyForClockTimebase()
    {
        var clockCtx = new TtmlTimecodeContext { Timebase = TtmlTimebase.Clock };
        var mediaCtx = new TtmlTimecodeContext { Timebase = TtmlTimebase.Media };
        TtmlTimecode.TryParse("24:00:00", out _, clockCtx).ShouldBeFalse();
        TtmlTimecode.TryParse("24:00:00", out _, mediaCtx).ShouldBeTrue();
    }

    [Test]
    public void TtmlTimecode_Int128MinValue_SafeFormatting_CheckedNegation_AndClockOverflow()
    {
        TtmlTimecode min = TtmlTimecode.FromRational(Int128.MinValue, 1);
        min.FormatOffsetSeconds().ShouldStartWith("-",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => _=-min);
        ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => TtmlTimecode.FromRational(Int128.MinValue, Int128.MinValue));
        TtmlTimecode.FromRational(Int128.MinValue, 3).Denominator.ShouldBe((Int128)3);

        TtmlTimecode huge = TtmlTimecode.FromRational(Int128.MaxValue / 2, 1);
        ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() => huge.FormatClockTime(TtmlTimecodeContext.Default)).ErrorCode.ShouldBe("TTML_TIMECODE_OVERFLOW");
    }

    [Test]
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
        doc.Cues[0].End.ShouldBe(TtmlTimecode.FromSeconds(4));
        doc.Cues[1].End.ShouldBe(TtmlTimecode.FromSeconds(3));

        TtmlValidationResult ebu = EbuTtdValidator.Validate(doc);
        ebu.IsValid.ShouldBeFalse();
        ebu.Issues.Any(i => string.Equals(i.Code, "EBUTTD_CUE_DUR_FORBIDDEN", StringComparison.Ordinal) && string.Equals(i.Location, "c1", StringComparison.Ordinal)).ShouldBeTrue();
        ebu.Issues.Any(i => string.Equals(i.Code, "EBUTTD_CUE_TIMING_REQUIRED", StringComparison.Ordinal) && string.Equals(i.Location, "c2", StringComparison.Ordinal)).ShouldBeTrue();

        const string badSpan = """
            <tt xmlns="http://www.w3.org/ns/ttml" xml:lang="en">
              <body><div><p begin="0s" end="2s"><span dur="bad">hi</span></p></div></body>
            </tt>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() => TtmlDocument.Parse(badSpan));

        const string badBodyDur = """
            <tt xmlns="http://www.w3.org/ns/ttml" xml:lang="en">
              <body dur="+5s"><div><p begin="0s" end="2s">hi</p></div></body>
            </tt>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() => TtmlDocument.Parse(badBodyDur));
    }
}
