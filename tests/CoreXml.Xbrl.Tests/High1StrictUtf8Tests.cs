using CoreXml.Xbrl;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Xbrl.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void XbrlStringEntryPoints_WithUnpairedSurrogates_ThrowXbrlException()
    {
        XbrlException jsonEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromJson("{\"documentInfo\":{\"x\":\"\uD800\"}}"));
        jsonEx.FailureKind.ShouldBe(XbrlFailureKind.OimError);
        jsonEx.Code.ShouldBe("CXML_OIM_BAD_JSON");

        XbrlException ixbrlEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => InlineXbrlExtractor.Extract("<html xmlns=\"http://www.w3.org/1999/xhtml\">bad\uDC00</html>"));
        ixbrlEx.FailureKind.ShouldBe(XbrlFailureKind.InvalidXml);
        ixbrlEx.Code.ShouldBe("CXML_XBRL_INVALID_XML");

        XbrlException instEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlInstanceReader.Parse("<xbrli:xbrl xmlns:xbrli=\"http://www.xbrl.org/2003/instance\">bad\uD800</xbrli:xbrl>"));
        instEx.FailureKind.ShouldBe(XbrlFailureKind.InvalidXml);
        instEx.Code.ShouldBe("CXML_XBRL_INVALID_XML");
    }
}
