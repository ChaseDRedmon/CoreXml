using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Media.TimedText.Tests;

[TestFixture]
public sealed class TimedTextFailurePathTests
{
    [Test]
    public void TtmlAndSmpteTt_OversizedString_EnforcesMaxDocumentBytesBeforeRenting()
    {
        string big = "<tt xmlns=\"http://www.w3.org/ns/ttml\">" + new string('A', 200) + "</tt>";
        var opts = new TtmlOptions { MaxDocumentBytes = 64 };

        TtmlFormatException ex1 = ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() =>
            TtmlDocument.Parse(big, opts));
        ex1.ErrorCode.ShouldBe("TTML_DOC_TOO_LARGE");

        TtmlFormatException ex2 = ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() =>
            SmpteTtReader.Read(big, opts));
        ex2.ErrorCode.ShouldBe("TTML_DOC_TOO_LARGE");

        // Multi-byte UTF-8: char length <= 64, UTF-8 byte count > 64.
        string multiByte = "<tt>" + new string('\u4E2D', 30) + "</tt>";
        multiByte.Length.ShouldBeLessThanOrEqualTo(64);
        ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() =>
            TtmlDocument.Parse(multiByte, opts)).ErrorCode.ShouldBe("TTML_DOC_TOO_LARGE");
        ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() =>
            SmpteTtReader.Read(multiByte, opts)).ErrorCode.ShouldBe("TTML_DOC_TOO_LARGE");
    }

    [Test]
    public void TtmlDocument_MalformedXmlAndWireValues_WrapAndScrub()
    {
        TtmlFormatException ex = ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() =>
            TtmlDocument.Parse("<tt xmlns=\"http://www.w3.org/ns/ttml\"><broken>"));
        ex.ErrorCode.ShouldBe("TTML_MALFORMED_XML");
        ex.InnerException.ShouldBeNull();

        const string secretRoot = "SecretRoot999";
        TtmlFormatException rootEx = ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() =>
            TtmlDocument.Parse($"<{secretRoot}/>"));
        rootEx.ErrorCode.ShouldBe("TTML_INVALID_ROOT");
        rootEx.Message.ShouldNotContain(secretRoot, Shouldly.Case.Sensitive);

        const string secretTime = "SECRET_TIME_999s";
        TtmlFormatException timeEx = ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() =>
            TtmlDocument.Parse($"<tt xmlns=\"http://www.w3.org/ns/ttml\"><body><div begin=\"{secretTime}\"><p>hi</p></div></body></tt>"));
        timeEx.Message.ShouldNotContain(secretTime, Shouldly.Case.Sensitive);
    }

    [Test]
    public void TtmlDocument_TimecodeAdditionOverflow_WrapsInTtmlNumericOverflow()
    {
        // Parent begin + child begin overflows Int128 inside TtmlDocument.ParseInternal -> TTML_NUMERIC_OVERFLOW.
        const string hugeSeconds = "170141183460469231731687303715884105720s";
        string xml = $"<tt xmlns=\"http://www.w3.org/ns/ttml\"><body><div begin=\"{hugeSeconds}\"><p begin=\"100s\">hi</p></div></body></tt>";

        TtmlFormatException ex = ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() =>
            TtmlDocument.Parse(xml));
        ex.ErrorCode.ShouldBe("TTML_NUMERIC_OVERFLOW");
        ex.InnerException.ShouldBeNull();
    }
}
