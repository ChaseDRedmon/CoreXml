using CoreXml.Xbrl;
using Xunit;

namespace CoreXml.Xbrl.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [Theory]
    [InlineData("0000-01-01")]
    [InlineData("2025-02-29")]
    [InlineData("2026-01-01T24:00:01Z")]
    [InlineData("2026-01-01T24:00:00.1Z")]
    [InlineData("2026-01-01T12:00:00z")]
    [InlineData("2026-01-01T12:00:00+14:01")]
    public void XbrlInstanceReader_RejectsInvalidInstant(string instant)
    {
        string xml = $"""
            <xbrli:xbrl xmlns:xbrli="{XbrlNamespaces.Xbrli}" xmlns:eg="http://example.invalid/x">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="http://example.invalid">1</xbrli:identifier></xbrli:entity>
                <xbrli:period><xbrli:instant>{instant}</xbrli:instant></xbrli:period>
              </xbrli:context>
            </xbrli:xbrl>
            """;

        XbrlException ex = Assert.Throws<XbrlException>(() => XbrlInstanceReader.Parse(xml));
        Assert.Equal("CXML_XBRL_BAD_PERIOD", ex.Code);
    }

    [Fact]
    public void XbrlInstanceReader_ValidatesDurationOrderAndAccepts24HourMidnightZero()
    {
        string badOrder = $"""
            <xbrli:xbrl xmlns:xbrli="{XbrlNamespaces.Xbrli}">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="http://example.invalid">1</xbrli:identifier></xbrli:entity>
                <xbrli:period>
                  <xbrli:startDate>2026-06-02</xbrli:startDate>
                  <xbrli:endDate>2026-06-01</xbrli:endDate>
                </xbrli:period>
              </xbrli:context>
            </xbrli:xbrl>
            """;
        Assert.Equal("CXML_XBRL_BAD_PERIOD", Assert.Throws<XbrlException>(() => XbrlInstanceReader.Parse(badOrder)).Code);

        string valid = $"""
            <xbrli:xbrl xmlns:xbrli="{XbrlNamespaces.Xbrli}">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="http://example.invalid">1</xbrli:identifier></xbrli:entity>
                <xbrli:period>
                  <xbrli:startDate>2026-01-01T00:00:00Z</xbrli:startDate>
                  <xbrli:endDate>2026-01-01T24:00:00.000Z</xbrli:endDate>
                </xbrli:period>
              </xbrli:context>
            </xbrli:xbrl>
            """;
        XbrlInstance inst = XbrlInstanceReader.Parse(valid);
        Assert.Equal(XbrlPeriodKind.Duration, inst.Contexts["c1"].Period.Kind);
    }

    [Theory]
    [InlineData("9999-12-31T24:00:00Z", "2020-01-01T00:00:00Z")]
    [InlineData("2026-01-01T00:00:00Z", "0001-01-01T00:00:00+14:00")]
    [InlineData("9999-12-31T23:00:00-14:00", "2026-01-01T00:00:00Z")]
    [InlineData("2026-06-02T00:00:00", "2026-06-01T00:00:00Z")]
    public void XbrlInstanceReader_RejectsReversedBoundaryAndDefinitelyReversedMixedTzPeriods(string startDate, string endDate)
    {
        string xml = $"""
            <xbrli:xbrl xmlns:xbrli="{XbrlNamespaces.Xbrli}">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="http://example.invalid">1</xbrli:identifier></xbrli:entity>
                <xbrli:period>
                  <xbrli:startDate>{startDate}</xbrli:startDate>
                  <xbrli:endDate>{endDate}</xbrli:endDate>
                </xbrli:period>
              </xbrli:context>
            </xbrli:xbrl>
            """;
        Assert.Equal("CXML_XBRL_BAD_PERIOD", Assert.Throws<XbrlException>(() => XbrlInstanceReader.Parse(xml)).Code);
    }

    [Theory]
    [InlineData("0001-01-01T00:00:00+14:00", "0001-01-01T00:00:00Z")]
    [InlineData("2026-06-01T12:00:00", "2026-06-01T00:00:00Z")]
    public void XbrlInstanceReader_AcceptsValidBoundaryAndIndeterminateMixedTzPeriods(string startDate, string endDate)
    {
        string xml = $"""
            <xbrli:xbrl xmlns:xbrli="{XbrlNamespaces.Xbrli}">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="http://example.invalid">1</xbrli:identifier></xbrli:entity>
                <xbrli:period>
                  <xbrli:startDate>{startDate}</xbrli:startDate>
                  <xbrli:endDate>{endDate}</xbrli:endDate>
                </xbrli:period>
              </xbrli:context>
            </xbrli:xbrl>
            """;
        XbrlInstance inst = XbrlInstanceReader.Parse(xml);
        Assert.Equal(XbrlPeriodKind.Duration, inst.Contexts["c1"].Period.Kind);
    }

    [Fact]
    public void InlineXbrl_AcceptsNewDateFormatsAndRejectsBadContextPeriod()
    {
        const string validXhtml = """
            <html xmlns="http://www.w3.org/1999/xhtml"
                  xmlns:ix="http://www.xbrl.org/2013/inlineXBRL"
                  xmlns:ixt="http://www.xbrl.org/inlineXBRL/transformation/2020-02-12"
                  xmlns:xbrli="http://www.xbrl.org/2003/instance"
                  xmlns:eg="http://example.invalid/x">
              <head><title>t</title></head>
              <body>
                <ix:header><ix:resources>
                  <xbrli:context id="c1">
                    <xbrli:entity><xbrli:identifier scheme="http://example.invalid">1</xbrli:identifier></xbrli:entity>
                    <xbrli:period><xbrli:instant>2026-03-05</xbrli:instant></xbrli:period>
                  </xbrli:context>
                </ix:resources></ix:header>
                <ix:nonNumeric name="eg:D1" contextRef="c1" xml:lang="en" format="ixt:datemonthdayyear">03.05.2026</ix:nonNumeric>
                <ix:nonNumeric name="eg:D2" contextRef="c1" xml:lang="en" format="ixt:datemonthdayyear">3.5.2026</ix:nonNumeric>
                <ix:nonNumeric name="eg:D3" contextRef="c1" xml:lang="en" format="ixt:dateyearmonthday">2026-3-5</ix:nonNumeric>
                <ix:nonNumeric name="eg:D4" contextRef="c1" xml:lang="en" format="ixt:dateyearmonthday">2026/3/5</ix:nonNumeric>
                <ix:nonNumeric name="eg:D5" contextRef="c1" xml:lang="en" format="ixt:dateyearmonthday">2026.3.5</ix:nonNumeric>
              </body>
            </html>
            """;

        XbrlInstance inst = InlineXbrlExtractor.Extract(validXhtml);
        Assert.Equal(5, inst.Facts.Count);
        Assert.All(inst.Facts, f => Assert.Equal("2026-03-05", f.RawValue));

        string badCtx = validXhtml.Replace("2026-03-05", "2025-02-29", StringComparison.Ordinal);
        Assert.Equal("CXML_XBRL_BAD_PERIOD", Assert.Throws<XbrlException>(() => InlineXbrlExtractor.Extract(badCtx)).Code);
    }

    [Fact]
    public void OimJson_OmittedPeriodIsForever_EmptyAndMultiSlashAndInvalidDatesRejected()
    {
        const string omittedPeriod = """
            {
              "documentInfo": {
                "documentType": "https://xbrl.org/2021/xbrl-json",
                "namespaces": { "eg": "http://example.invalid/x" }
              },
              "facts": {
                "f1": {
                  "value": "ok",
                  "dimensions": { "concept": "eg:Note", "entity": "http://example.invalid|1" }
                }
              }
            }
            """;
        XbrlInstance foreverInst = OimConverter.FromJson(omittedPeriod);
        Assert.Equal(XbrlPeriodKind.Forever, foreverInst.Contexts["c1"].Period.Kind);

        foreach (string badPeriod in new[] { "", "2025-01-01/2025-06-01/2025-12-31", "2025-02-29", "2026-02-01/2026-01-01" })
        {
            string badJson = $$"""
                {
                  "documentInfo": {
                    "documentType": "https://xbrl.org/2021/xbrl-json",
                    "namespaces": { "eg": "http://example.invalid/x" }
                  },
                  "facts": {
                    "f1": {
                      "value": "ok",
                      "dimensions": { "concept": "eg:Note", "entity": "http://example.invalid|1", "period": "{{badPeriod}}" }
                    }
                  }
                }
                """;
            XbrlException ex = Assert.Throws<XbrlException>(() => OimConverter.FromJson(badJson));
            Assert.Equal("CXML_OIM_BAD_PERIOD", ex.Code);
        }
    }

    [Fact]
    public void OimCsv_RejectsInvalidAndReversedPeriods()
    {
        const string validXml = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:eg="http://example.invalid/x">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="http://example.invalid">1</xbrli:identifier></xbrli:entity>
                <xbrli:period><xbrli:startDate>2026-05-01</xbrli:startDate><xbrli:endDate>2026-05-02</xbrli:endDate></xbrli:period>
              </xbrli:context>
              <eg:Note id="f1" contextRef="c1">x</eg:Note>
            </xbrli:xbrl>
            """;
        XbrlCsvPackage basePkg = OimConverter.ToCsv(XbrlInstanceReader.Parse(validXml));
        string reversedCsv = System.Text.Encoding.UTF8.GetString(basePkg.Tables["facts.csv"])
            .Replace("2026-05-01,2026-05-02", "2026-05-02,2026-05-01", StringComparison.Ordinal);
        var pkg = new XbrlCsvPackage(
            basePkg.MetadataJson,
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = System.Text.Encoding.UTF8.GetBytes(reversedCsv) });
        XbrlException ex = Assert.Throws<XbrlException>(() => OimConverter.FromCsv(pkg));
        Assert.Equal("CXML_OIM_BAD_PERIOD", ex.Code);
    }
}
