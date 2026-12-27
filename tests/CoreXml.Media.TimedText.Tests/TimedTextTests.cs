using System.Buffers;
using System.Text;
using CoreXml.Media.TimedText;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Media.TimedText.Tests;

public sealed class TimedTextTests
{
    [Test]
    public void Timecode_23976_ExactRationalRoundTrip()
    {
        TtmlTimecodeContext ctx = TtmlTimecodeContext.Ntsc23976;
        TtmlTimecode tc = TtmlTimecode.FromFrames(24000, ctx);
        tc.Numerator.ShouldBe((Int128)1001);
        tc.Denominator.ShouldBe((Int128)1);
        tc.FormatClockTime(ctx).ShouldBe("00:16:40:00");
        TtmlTimecode.Parse("00:16:40:00", ctx).ShouldBe(tc);

        TtmlTimecode oneFrame = TtmlTimecode.FromFrames(1, ctx);
        oneFrame.Numerator.ShouldBe((Int128)1001);
        oneFrame.Denominator.ShouldBe((Int128)24000);

        TtmlTimecode acc = TtmlTimecode.Zero;
        for (int i = 0; i < 2400; i++)
            acc += oneFrame;
        acc.Numerator.ShouldBe((Int128)1001);
        acc.Denominator.ShouldBe((Int128)10);
    }
    [TestCase("00:00:00:00",0)]
    [TestCase("00:00:59:29",1799)]
    [TestCase("00:01:00:02",1800)]
    [TestCase("00:09:59:29",17981)]
    [TestCase("00:10:00:00",17982)]
    [TestCase("01:00:00:00",107892)]
    public void Timecode_2997_DropNtsc_ExactFramesAndFormat(string label, long expectedFrames)
    {
        TtmlTimecodeContext ctx = TtmlTimecodeContext.Ntsc2997Drop;
        TtmlTimecode parsed = TtmlTimecode.Parse(label, ctx);
        parsed.ToExactFrameNumber(ctx).ShouldBe(expectedFrames);
        parsed.FormatClockTime(ctx).ShouldBe(label);
        parsed.FormatClockTime(ctx, useSemicolonForDrop: true).ShouldBe(label.Remove(8, 1).Insert(8, ";"));
        TtmlTimecode.Parse(label.Remove(8, 1).Insert(8, ";"), ctx).ShouldBe(parsed);
    }

    [Test]
    public void Timecode_2997_NonDrop_And_5994_Drop_And_NonDrop()
    {
        TtmlTimecodeContext nd2997 = TtmlTimecodeContext.Ntsc2997NonDrop;
        TtmlTimecode t1 = TtmlTimecode.Parse("00:01:00:00", nd2997);
        t1.ToExactFrameNumber(nd2997).ShouldBe(1800);
        t1.FormatClockTime(nd2997).ShouldBe("00:01:00:00");

        TtmlTimecodeContext nd5994 = TtmlTimecodeContext.Ntsc5994NonDrop;
        TtmlTimecode.Parse("00:01:00:00", nd5994).ToExactFrameNumber(nd5994).ShouldBe(3600);

        TtmlTimecodeContext d5994 = TtmlTimecodeContext.Ntsc5994Drop;
        TtmlTimecode.Parse("00:00:59:59", d5994).ToExactFrameNumber(d5994).ShouldBe(3599);
        TtmlTimecode.Parse("00:01:00:04", d5994).ToExactFrameNumber(d5994).ShouldBe(3600);
        TtmlTimecode.FromFrames(3600, d5994).FormatClockTime(d5994).ShouldBe("00:01:00:04");
        TtmlTimecode.Parse("00:10:00:00", d5994).ToExactFrameNumber(d5994).ShouldBe(35964);
        ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() => TtmlTimecode.Parse("00:01:00:03", d5994));
        ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() => TtmlTimecode.Parse("00:01:00:00", TtmlTimecodeContext.Ntsc2997Drop));
    }

    [Test]
    public void Timecode_DropPal_W3cRule_And_TickRate()
    {
        TtmlTimecodeContext palDrop = TtmlTimecodeContext.Pal25Drop;
        TtmlTimecode.Parse("00:01:59:24", palDrop).ToExactFrameNumber(palDrop).ShouldBe(2999);
        TtmlTimecode.Parse("00:02:00:04", palDrop).ToExactFrameNumber(palDrop).ShouldBe(3000);
        TtmlTimecode.FromFrames(3000, palDrop).FormatClockTime(palDrop).ShouldBe("00:02:00:04");
        TtmlTimecode.FromFrames(29964, palDrop).FormatClockTime(palDrop).ShouldBe("00:20:00:00");
        ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() => TtmlTimecode.Parse("00:02:00:02", palDrop));

        var tickCtx = new TtmlTimecodeContext { TickRate = 10_000_000 };
        TtmlTimecode tick = TtmlTimecode.Parse("123456789t", tickCtx);
        tick.TryToExactTicks(10_000_000, out long ticks).ShouldBeTrue();
        ticks.ShouldBe(123456789);
        tick.FormatTicks(10_000_000).ShouldBe("123456789t");
    }

    [Test]
    public void TtmlDocument_PreservesXmlSpace_AndCascadesStyles()
    {
        const string xml = """
            <tt xmlns="http://www.w3.org/ns/ttml"
                xmlns:tts="http://www.w3.org/ns/ttml#styling"
                xmlns:ttp="http://www.w3.org/ns/ttml#parameter"
                xml:lang="en"
                ttp:timeBase="media">
              <head>
                <styling>
                  <style xml:id="base" tts:fontFamily="sansSerif" tts:color="white" tts:fontSize="100%"/>
                  <style xml:id="emph" style="base" tts:color="yellow" tts:fontWeight="bold"/>
                </styling>
                <layout>
                  <region xml:id="r1" style="base" tts:extent="80% 20%"/>
                </layout>
              </head>
              <body style="base">
                <div tts:textAlign="center">
                  <p xml:id="p1" region="r1" style="emph" begin="00:00:01.000" end="00:00:03.500" xml:space="preserve">  Keep   spaces  <span tts:fontStyle="italic">here</span>!</p>
                  <p xml:id="p2" region="r1" begin="4s" dur="2.5s">  Collapse
                    whitespace   now  </p>
                </div>
              </body>
            </tt>
            """;

        TtmlDocument doc = TtmlDocument.Parse(xml);
        doc.Cues.Count.ShouldBe(2);

        TtmlCue p1 = doc.Cues[0];
        p1.PreserveSpace.ShouldBeTrue();
        p1.Text.ShouldBe("  Keep   spaces  here!");
        p1.ComputedStyles["color"].ShouldBe("yellow");
        p1.ComputedStyles["fontWeight"].ShouldBe("bold");
        p1.ComputedStyles["textAlign"].ShouldBe("center");
        p1.ComputedStyles["extent"].ShouldBe("80% 20%");
        p1.Spans.Any(s => string.Equals(s.Text, "here", StringComparison.Ordinal) && string.Equals(s.ComputedStyles["fontStyle"], "italic", StringComparison.Ordinal) && string.Equals(s.ComputedStyles["color"], "yellow", StringComparison.Ordinal)).ShouldBeTrue();

        TtmlCue p2 = doc.Cues[1];
        p2.PreserveSpace.ShouldBeFalse();
        p2.Text.ShouldBe("Collapse whitespace now");
        p2.Begin.ShouldBe(TtmlTimecode.FromSeconds(4));
        p2.End.ShouldBe(TtmlTimecode.FromMilliseconds(6500));

        var writerBuf = new ArrayBufferWriter<byte>();
        doc.WriteUtf8(writerBuf);
        TtmlDocument roundTripped = TtmlDocument.Parse(writerBuf.WrittenSpan);
        roundTripped.Cues.Count.ShouldBe(2);
        roundTripped.Cues[0].Text.ShouldBe("  Keep   spaces  here!");
    }

    [Test]
    public void TtmlDocument_DetectsStyleCycles()
    {
        const string xml = """
            <tt xmlns="http://www.w3.org/ns/ttml" ttp:timeBase="media" xmlns:ttp="http://www.w3.org/ns/ttml#parameter">
              <head>
                <styling>
                  <style xml:id="a" style="b"/>
                  <style xml:id="b" style="a"/>
                </styling>
              </head>
              <body><div><p begin="0s" end="1s">x</p></div></body>
            </tt>
            """;

        TtmlFormatException ex = ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() => TtmlDocument.Parse(xml));
        ex.ErrorCode.ShouldBe("TTML_STYLE_CYCLE");
    }

    [Test]
    public void ImscValidator_EnforcesZeroExternalFontFetches_AndProfileRules()
    {
        const string fontAttack = """
            <tt xmlns="http://www.w3.org/ns/ttml"
                xmlns:tts="http://www.w3.org/ns/ttml#styling"
                xmlns:ttp="http://www.w3.org/ns/ttml#parameter"
                xml:lang="en"
                ttp:timeBase="media"
                ttp:profile="http://www.w3.org/ns/ttml/profile/imsc1.1/text">
              <head>
                <styling>
                  <style xml:id="s1" tts:fontFamily="url(https://attacker.invalid/font.woff2)"/>
                </styling>
              </head>
              <body><div><p style="s1" begin="0s" end="1s">hi</p></div></body>
            </tt>
            """;

        TtmlValidationResult res = ImscProfileValidator.Validate(Encoding.UTF8.GetBytes(fontAttack), ImscProfile.Imsc11Text);
        res.IsValid.ShouldBeFalse();
        res.Issues.Any(i => string.Equals(i.Code, "IMSC_EXTERNAL_FONT_FORBIDDEN", StringComparison.Ordinal)).ShouldBeTrue();

        const string validImsc12 = """
            <tt xmlns="http://www.w3.org/ns/ttml"
                xmlns:tts="http://www.w3.org/ns/ttml#styling"
                xmlns:ttp="http://www.w3.org/ns/ttml#parameter"
                xml:lang="ja"
                ttp:timeBase="media"
                ttp:profile="http://www.w3.org/ns/ttml/profile/imsc1.2/text">
              <body><div><p tts:ruby="container" begin="0s" end="2s">hello</p></div></body>
            </tt>
            """;
        ImscProfileValidator.Validate(Encoding.UTF8.GetBytes(validImsc12), ImscProfile.Imsc12Text).IsValid.ShouldBeTrue();
        TtmlValidationResult wrongProfile = ImscProfileValidator.Validate(Encoding.UTF8.GetBytes(validImsc12), ImscProfile.Imsc11Text);
        wrongProfile.IsValid.ShouldBeFalse();
        wrongProfile.Issues.Any(i => string.Equals(i.Code, "IMSC11_UNSUPPORTED_FEATURE", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void EbuTtdValidator_AcceptsValidAndRejectsViolations()
    {
        const string valid = """
            <tt xmlns="http://www.w3.org/ns/ttml"
                xmlns:ttp="http://www.w3.org/ns/ttml#parameter"
                xml:lang="en"
                ttp:timeBase="media"
                ttp:cellResolution="32 15">
              <body><div><p xml:id="c1" begin="00:00:00.000" end="00:00:02.000">Subtitle</p></div></body>
            </tt>
            """;
        EbuTtdValidator.Validate(Encoding.UTF8.GetBytes(valid)).IsValid.ShouldBeTrue();

        const string invalid = """
            <tt xmlns="http://www.w3.org/ns/ttml"
                xmlns:ttp="http://www.w3.org/ns/ttml#parameter"
                ttp:timeBase="smpte"
                ttp:dropMode="dropNTSC"
                ttp:tickRate="1000"
                ttp:cellResolution="bad">
              <body><div><div><p begin="00:00:00:00">Missing end</p></div></div></body>
            </tt>
            """;
        TtmlValidationResult res = EbuTtdValidator.Validate(Encoding.UTF8.GetBytes(invalid));
        res.IsValid.ShouldBeFalse();
        res.Issues.Any(i => string.Equals(i.Code, "EBUTTD_TIMEBASE_MEDIA_REQUIRED", StringComparison.Ordinal)).ShouldBeTrue();
        res.Issues.Any(i => string.Equals(i.Code, "EBUTTD_LANG_REQUIRED", StringComparison.Ordinal)).ShouldBeTrue();
        res.Issues.Any(i => string.Equals(i.Code, "EBUTTD_DROPMODE_FORBIDDEN", StringComparison.Ordinal)).ShouldBeTrue();
        res.Issues.Any(i => string.Equals(i.Code, "EBUTTD_TICKRATE_FORBIDDEN", StringComparison.Ordinal)).ShouldBeTrue();
        res.Issues.Any(i => string.Equals(i.Code, "EBUTTD_NESTED_DIV_FORBIDDEN", StringComparison.Ordinal)).ShouldBeTrue();
        res.Issues.Any(i => string.Equals(i.Code, "EBUTTD_INVALID_CELL_RESOLUTION", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void SmpteTtReader_DecodesBoundedBase64Images_AndRejectsOversized()
    {
        byte[] payload = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
        string b64 = Convert.ToBase64String(payload);
        string xml = $"""
            <tt xmlns="http://www.w3.org/ns/ttml"
                xmlns:smpte="http://www.smpte-ra.org/schemas/2052-1/2010/smpte-tt"
                xmlns:ttp="http://www.w3.org/ns/ttml#parameter"
                xml:lang="en"
                ttp:timeBase="media">
              <head>
                <metadata>
                  <smpte:image xml:id="img1" imagetype="PNG" encoding="Base64">{b64}</smpte:image>
                </metadata>
              </head>
              <body><div><p smpte:backgroundImage="#img1" begin="0s" end="1s"/></div></body>
            </tt>
            """;

        SmpteTtDocument doc = SmpteTtReader.Read(xml, new TtmlOptions { MaxBase64Bytes = 64 });
        doc.Images.ShouldHaveSingleItem();
        doc.Images[0].Id.ShouldBe("img1");
        doc.Images[0].DecodedBytes.Span.SequenceEqual(payload).ShouldBeTrue();
        ImscProfileValidator.Validate(doc.Ttml, ImscProfile.Imsc11Image).IsValid.ShouldBeTrue();
        ImscProfileValidator.Validate(doc.Ttml, ImscProfile.Imsc11Text).IsValid.ShouldBeFalse();

        TtmlFormatException ex = ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() =>
            SmpteTtReader.Read(xml, new TtmlOptions { MaxBase64Bytes = 4 }));
        ex.ErrorCode.ShouldBe("SMPTE_IMAGE_TOO_LARGE");
    }

    [Test]
    public void Regression_ResourcesFont_Overflow_SpanLeak_LongHours_AndDtd()
    {
        // #1: <head><resources><font><source src="..."/></font></resources></head>
        const string resourcesFontXml = """
            <tt xmlns="http://www.w3.org/ns/ttml"
                xmlns:ttp="http://www.w3.org/ns/ttml#parameter"
                xml:lang="en"
                ttp:timeBase="media">
              <head>
                <resources>
                  <font familyName="Custom"><source src="https://attacker.invalid/font.woff2"/></font>
                </resources>
              </head>
              <body><div><p begin="0s" end="1s">hi</p></div></body>
            </tt>
            """;
        TtmlValidationResult imscRes = ImscProfileValidator.Validate(Encoding.UTF8.GetBytes(resourcesFontXml), ImscProfile.Imsc12Text);
        imscRes.IsValid.ShouldBeFalse();
        imscRes.Issues.Any(i => string.Equals(i.Code, "IMSC_FONT_ELEMENT_FORBIDDEN", StringComparison.Ordinal)).ShouldBeTrue();
        imscRes.Issues.Any(i => string.Equals(i.Code, "IMSC_EXTERNAL_FONT_FORBIDDEN", StringComparison.Ordinal)).ShouldBeTrue();
        EbuTtdValidator.Validate(Encoding.UTF8.GetBytes(resourcesFontXml)).IsValid.ShouldBeFalse();

        // #4: Overflow returns false from TryParse, throws TtmlFormatException from Parse, and CompareTo never wraps.
        string huge = new string('9', 45) + "s";
        TtmlTimecode.TryParse(huge, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() => TtmlTimecode.Parse(huge)).ErrorCode.ShouldBe("TTML_TIMECODE_OVERFLOW");
        TtmlTimecode bigA = TtmlTimecode.FromRational(Int128.MaxValue, 3);
        TtmlTimecode bigB = TtmlTimecode.FromRational(Int128.MaxValue, 2);
        (bigA < bigB).ShouldBeTrue();
        (-bigB < -bigA).ShouldBeTrue();

        // #5: Nested unknown element around <span> must not leak style/xml:space to following siblings.
        const string nestedSpanXml = """
            <tt xmlns="http://www.w3.org/ns/ttml"
                xmlns:tts="http://www.w3.org/ns/ttml#styling"
                xmlns:ttp="http://www.w3.org/ns/ttml#parameter"
                xml:lang="en"
                ttp:timeBase="media">
              <body><div><p begin="0s" end="1s"><note><span tts:color="red" xml:space="preserve">hi</span></note>after</p></div></body>
            </tt>
            """;
        TtmlDocument nestedDoc = TtmlDocument.Parse(nestedSpanXml);
        TtmlSpan afterSpan = nestedDoc.Cues[0].Spans[^1];
        afterSpan.Text.ShouldBe("after");
        afterSpan.PreserveSpace.ShouldBeFalse();
        afterSpan.ComputedStyles.ContainsKey("color").ShouldBeFalse();

        // #9: 3+ digit hours parse consistently.
        TtmlTimecode h100 = TtmlTimecode.Parse("100:00:00", TtmlTimecodeContext.Pal25);
        ((double)h100.Numerator / (double)h100.Denominator).ShouldBe(TimeSpan.FromHours(100).TotalSeconds);
        TtmlTimecode h1234 = TtmlTimecode.Parse("1234:59:59:24", TtmlTimecodeContext.Pal25);
        h1234.FormatClockTime(TtmlTimecodeContext.Pal25).ShouldBe("1234:59:59:24");

        // #10: DTD/XXE refused fail-closed.
        const string dtdXml = "<!DOCTYPE tt [<!ENTITY x \"boom\">]><tt xmlns=\"http://www.w3.org/ns/ttml\"><body/></tt>";
        ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() => TtmlDocument.Parse(dtdXml));
    }
}
