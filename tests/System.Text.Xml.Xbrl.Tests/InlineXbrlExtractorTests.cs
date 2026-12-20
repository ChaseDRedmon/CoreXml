using System.Text.Xml.Xbrl;
using Xunit;

namespace SystemTextXml.Xbrl.Tests;

public sealed class InlineXbrlExtractorTests
{
    private const string ValidIxbrl = """
        <html xmlns="http://www.w3.org/1999/xhtml"
              xmlns:ix="http://www.xbrl.org/2013/inlineXBRL"
              xmlns:ixt="http://www.xbrl.org/inlineXBRL/transformation/2020-02-12"
              xmlns:xbrli="http://www.xbrl.org/2003/instance"
              xmlns:iso4217="http://www.xbrl.org/2003/iso4217"
              xmlns:eg="urn:stx:eg"
              xml:lang="en">
          <head><title>Filing</title></head>
          <body>
            <ix:header>
              <ix:hidden/>
              <ix:resources>
                <xbrli:context id="c1">
                  <xbrli:entity><xbrli:identifier scheme="urn:lei">549300</xbrli:identifier></xbrli:entity>
                  <xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period>
                </xbrli:context>
                <xbrli:unit id="u1"><xbrli:measure>iso4217:USD</xbrli:measure></xbrli:unit>
                <ix:footnote id="fn1" footnoteRole="http://www.xbrl.org/2003/role/footnote">See note 1.</ix:footnote>
                <ix:relationship fromRefs="f_rev" toRefs="fn1"/>
              </ix:resources>
            </ix:header>
            <p>Revenue: <ix:nonFraction id="f_rev" name="eg:Revenue" contextRef="c1" unitRef="u1" decimals="-3" scale="6" sign="-" format="ixt:numdotdecimal">1,234.56<ix:exclude> (est)</ix:exclude></ix:nonFraction></p>
            <p>Narrative: <ix:nonNumeric id="f_txt" name="eg:Summary" contextRef="c1" continuedAt="cont1">Part 1 </ix:nonNumeric></p>
            <p><ix:continuation id="cont1" continuedAt="cont2">Part 2 </ix:continuation><ix:continuation id="cont2">Part 3</ix:continuation></p>
            <div><ix:nonNumeric id="f_html" name="eg:Policy" contextRef="c1" escape="true"><b>Bold</b> text</ix:nonNumeric></div>
            <div><ix:nonNumeric id="f_date" name="eg:ReportDate" contextRef="c1" format="ixt:datedaymonthyear">31/12/2025</ix:nonNumeric></div>
          </body>
        </html>
        """;

    [Fact]
    public void Extract_ValidInlineXbrl_AppliesScaleSignFormatContinuationsEscapeAndFootnotes()
    {
        XbrlInstance inst = InlineXbrlExtractor.Extract(ValidIxbrl);
        Assert.Equal(4, inst.Facts.Count);

        XbrlFact rev = inst.Facts.Single(f => string.Equals(f.Id, "f_rev", StringComparison.Ordinal));
        Assert.Equal("-1234560000", rev.RawValue);
        Assert.Equal(-1234560000m, rev.DecimalValue);
        Assert.Equal(["fn1"], rev.FootnoteRefs);

        XbrlFact txt = inst.Facts.Single(f => string.Equals(f.Id, "f_txt", StringComparison.Ordinal));
        Assert.Equal("Part 1 Part 2 Part 3", txt.RawValue);
        Assert.Equal("en", txt.Language);

        XbrlFact html = inst.Facts.Single(f => string.Equals(f.Id, "f_html", StringComparison.Ordinal));
        Assert.True(html.IsEscaped);
        Assert.Equal("<b>Bold</b> text", html.RawValue);

        XbrlFact date = inst.Facts.Single(f => string.Equals(f.Id, "f_date", StringComparison.Ordinal));
        Assert.Equal("2025-12-31", date.RawValue);
    }

    [Fact]
    public void Extract_CyclicContinuation_ThrowsContinuationCycle()
    {
        const string cyclic = """
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:ix="http://www.xbrl.org/2013/inlineXBRL" xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:eg="urn:stx:eg" xml:lang="en">
              <body>
                <ix:header><ix:resources>
                  <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
                </ix:resources></ix:header>
                <ix:nonNumeric name="eg:A" contextRef="c1" continuedAt="k1">x</ix:nonNumeric>
                <ix:continuation id="k1" continuedAt="k2">y</ix:continuation>
                <ix:continuation id="k2" continuedAt="k1">z</ix:continuation>
              </body>
            </html>
            """;

        XbrlException ex = Assert.Throws<XbrlException>(() => InlineXbrlExtractor.Extract(cyclic));
        Assert.Equal(XbrlFailureKind.ContinuationCycle, ex.FailureKind);
    }

    [Fact]
    public void Extract_ContinuationDepthExceeded_Throws()
    {
        const string deep = """
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:ix="http://www.xbrl.org/2013/inlineXBRL" xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:eg="urn:stx:eg" xml:lang="en">
              <body>
                <ix:header><ix:resources>
                  <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
                </ix:resources></ix:header>
                <ix:nonNumeric name="eg:A" contextRef="c1" continuedAt="k1">0</ix:nonNumeric>
                <ix:continuation id="k1" continuedAt="k2">1</ix:continuation>
                <ix:continuation id="k2" continuedAt="k3">2</ix:continuation>
                <ix:continuation id="k3">3</ix:continuation>
              </body>
            </html>
            """;

        var limits = new XbrlLimits { MaxContinuationDepth = 2 };
        XbrlException ex = Assert.Throws<XbrlException>(() => InlineXbrlExtractor.Extract(deep, limits));
        Assert.Equal(XbrlFailureKind.ContinuationDepthExceeded, ex.FailureKind);
    }

    [Fact]
    public void Extract_MissingXmlLangOnNonNumeric_Throws()
    {
        const string noLang = """
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:ix="http://www.xbrl.org/2013/inlineXBRL" xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:eg="urn:stx:eg">
              <body>
                <ix:header><ix:resources>
                  <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
                </ix:resources></ix:header>
                <ix:nonNumeric name="eg:A" contextRef="c1">text</ix:nonNumeric>
              </body>
            </html>
            """;

        XbrlException ex = Assert.Throws<XbrlException>(() => InlineXbrlExtractor.Extract(noLang));
        Assert.Equal(XbrlFailureKind.MissingLanguage, ex.FailureKind);
    }

    [Fact]
    public void Extract_DtdPayload_Rejected()
    {
        const string dtd = """
            <!DOCTYPE html [ <!ENTITY e "boom"> ]>
            <html xmlns="http://www.w3.org/1999/xhtml"/>
            """;

        XbrlException ex = Assert.Throws<XbrlException>(() => InlineXbrlExtractor.Extract(dtd));
        Assert.Equal(XbrlFailureKind.DtdProhibited, ex.FailureKind);
    }
}
