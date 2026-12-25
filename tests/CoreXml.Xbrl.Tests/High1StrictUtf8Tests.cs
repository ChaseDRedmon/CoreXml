using CoreXml.Xbrl;
using Xunit;

namespace CoreXml.Xbrl.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void XbrlStringEntryPoints_WithUnpairedSurrogates_ThrowXbrlException()
    {
        XbrlException jsonEx = Assert.Throws<XbrlException>(() => OimConverter.FromJson("{\"documentInfo\":{\"x\":\"\uD800\"}}"));
        Assert.Equal(XbrlFailureKind.OimError, jsonEx.FailureKind);
        Assert.Equal("CXML_OIM_BAD_JSON", jsonEx.Code);

        XbrlException ixbrlEx = Assert.Throws<XbrlException>(() => InlineXbrlExtractor.Extract("<html xmlns=\"http://www.w3.org/1999/xhtml\">bad\uDC00</html>"));
        Assert.Equal(XbrlFailureKind.InvalidXml, ixbrlEx.FailureKind);
        Assert.Equal("CXML_XBRL_INVALID_XML", ixbrlEx.Code);

        XbrlException instEx = Assert.Throws<XbrlException>(() => XbrlInstanceReader.Parse("<xbrli:xbrl xmlns:xbrli=\"http://www.xbrl.org/2003/instance\">bad\uD800</xbrli:xbrl>"));
        Assert.Equal(XbrlFailureKind.InvalidXml, instEx.FailureKind);
        Assert.Equal("CXML_XBRL_INVALID_XML", instEx.Code);
    }
}
