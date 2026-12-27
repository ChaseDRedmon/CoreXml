using CoreXml.Xbrl;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Xbrl.Tests;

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

    [Test]
    public void Extract_ValidInlineXbrl_AppliesScaleSignFormatContinuationsEscapeAndFootnotes()
    {
        XbrlInstance inst = InlineXbrlExtractor.Extract(ValidIxbrl);
        inst.Facts.Count.ShouldBe(4);

        XbrlFact rev = inst.Facts.Single(f => string.Equals(f.Id, "f_rev", StringComparison.Ordinal));
        rev.RawValue.ShouldBe("-1234560000");
        rev.DecimalValue.ShouldBe(-1234560000m);
        rev.FootnoteRefs.ShouldBe(["fn1"]);

        XbrlFact txt = inst.Facts.Single(f => string.Equals(f.Id, "f_txt", StringComparison.Ordinal));
        txt.RawValue.ShouldBe("Part 1 Part 2 Part 3");
        txt.Language.ShouldBe("en");

        XbrlFact html = inst.Facts.Single(f => string.Equals(f.Id, "f_html", StringComparison.Ordinal));
        html.IsEscaped.ShouldBeTrue();
        html.RawValue.ShouldBe("<b>Bold</b> text");

        XbrlFact date = inst.Facts.Single(f => string.Equals(f.Id, "f_date", StringComparison.Ordinal));
        date.RawValue.ShouldBe("2025-12-31");
    }

    [Test]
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

        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => InlineXbrlExtractor.Extract(cyclic));
        ex.FailureKind.ShouldBe(XbrlFailureKind.ContinuationCycle);
    }

    [Test]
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
        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => InlineXbrlExtractor.Extract(deep, limits));
        ex.FailureKind.ShouldBe(XbrlFailureKind.ContinuationDepthExceeded);
    }

    [Test]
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

        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => InlineXbrlExtractor.Extract(noLang));
        ex.FailureKind.ShouldBe(XbrlFailureKind.MissingLanguage);
    }

    [Test]
    public void Extract_DtdPayload_Rejected()
    {
        const string dtd = """
            <!DOCTYPE html [ <!ENTITY e "boom"> ]>
            <html xmlns="http://www.w3.org/1999/xhtml"/>
            """;

        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => InlineXbrlExtractor.Extract(dtd));
        ex.FailureKind.ShouldBe(XbrlFailureKind.DtdProhibited);
    }

    [Test]
    public void Extract_EmptyScale_DoubleNegative_NestedExclude_BadIxtNs_And_MixedPeriod()
    {
        const string header = """
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:ix="http://www.xbrl.org/2013/inlineXBRL" xmlns:ixt="http://www.xbrl.org/inlineXBRL/transformation/2020-02-12" xmlns:bad="urn:not-ixt" xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:iso4217="http://www.xbrl.org/2003/iso4217" xmlns:eg="urn:stx:eg" xml:lang="en">
              <body><ix:header><ix:resources>
                <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
                <xbrli:unit id="u1"><xbrli:measure>iso4217:USD</xbrli:measure></xbrli:unit>
              </ix:resources></ix:header>
            """;

        // Empty scaled nonFraction must fail instead of extracting 0m.
        string emptyScale = header + """<ix:nonFraction name="eg:A" contextRef="c1" unitRef="u1" decimals="0" scale="3"/></body></html>""";
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => InlineXbrlExtractor.Extract(emptyScale)).FailureKind.ShouldBe(XbrlFailureKind.InvalidFormat);

        // sign="-" combined with already-negative value must fail.
        string doubleNeg = header + """<ix:nonFraction name="eg:A" contextRef="c1" unitRef="u1" decimals="0" sign="-">-123</ix:nonFraction></body></html>""";
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => InlineXbrlExtractor.Extract(doubleNeg)).FailureKind.ShouldBe(XbrlFailureKind.InvalidFormat);

        // Unknown ixt namespace must fail.
        string badNs = header + """<ix:nonFraction name="eg:A" contextRef="c1" unitRef="u1" decimals="0" format="bad:numdotdecimal">10</ix:nonFraction></body></html>""";
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => InlineXbrlExtractor.Extract(badNs)).FailureKind.ShouldBe(XbrlFailureKind.InvalidFormat);

        // Nested ix:exclude inside child element under escape="true" must be stripped.
        string nestedExclude = header + """<ix:nonNumeric name="eg:P" contextRef="c1" escape="true"><div>keep <ix:exclude>drop</ix:exclude>end</div></ix:nonNumeric></body></html>""";
        XbrlInstance inst = InlineXbrlExtractor.Extract(nestedExclude);
        inst.Facts[0].RawValue.ShouldBe("<div>keep end</div>");

        // Mixed forever + instant period in iXBRL context must fail.
        const string mixedPeriod = """
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:ix="http://www.xbrl.org/2013/inlineXBRL" xmlns:xbrli="http://www.xbrl.org/2003/instance" xml:lang="en">
              <body><ix:header><ix:resources>
                <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:forever/><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
              </ix:resources></ix:header></body>
            </html>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => InlineXbrlExtractor.Extract(mixedPeriod)).FailureKind.ShouldBe(XbrlFailureKind.InvalidInstance);
    }

    [Test]
    public void Extract_EscapedInnerMarkup_PreservesEscapingNamespacesSelfClosingAndNestedExclude()
    {
        const string ixbrl = """
            <html xmlns="http://www.w3.org/1999/xhtml"
                  xmlns:ix="http://www.xbrl.org/2013/inlineXBRL"
                  xmlns:xbrli="http://www.xbrl.org/2003/instance"
                  xmlns:eg="urn:stx:eg"
                  xml:lang="en">
              <body>
                <ix:header><ix:resources>
                  <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
                </ix:resources></ix:header>
                <ix:nonNumeric id="f1" name="eg:Rich" contextRef="c1" escape="true"><div class="a&amp;&quot;b&quot;" xmlns:custom="urn:custom"><custom:tag>hi &lt;world&gt; &amp; <![CDATA[<raw>]]></custom:tag><ix:exclude>secret</ix:exclude><br/></div><span xmlns="">plain</span></ix:nonNumeric>
              </body>
            </html>
            """;

        XbrlInstance inst = InlineXbrlExtractor.Extract(ixbrl);
        XbrlFact fact = inst.Facts.ShouldHaveSingleItem();
        fact.IsEscaped.ShouldBeTrue();
        fact.RawValue.ShouldBe(            """<div xmlns:custom="urn:custom" class="a&amp;&quot;b&quot;"><custom:tag>hi &lt;world&gt; &amp; &lt;raw&gt;</custom:tag><br/></div><span xmlns="">plain</span>""");
    }

    [Test]
    public void Extract_EscapedDenseAngleBracketsNearMaxDocumentBytes_ThrowsLimitExceeded()
    {
        string denseAngleBrackets = new string('<', 200) + new string('>', 200);
        string ixbrl = $$"""
            <html xmlns="http://www.w3.org/1999/xhtml"
                  xmlns:ix="http://www.xbrl.org/2013/inlineXBRL"
                  xmlns:xbrli="http://www.xbrl.org/2003/instance"
                  xmlns:eg="urn:stx:eg"
                  xml:lang="en">
              <body>
                <ix:header><ix:resources>
                  <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
                </ix:resources></ix:header>
                <ix:nonNumeric id="f_dense" name="eg:Dense" contextRef="c1" escape="true"><![CDATA[{{denseAngleBrackets}}]]></ix:nonNumeric>
              </body>
            </html>
            """;

        int rawBytes = System.Text.Encoding.UTF8.GetByteCount(ixbrl);
        // Raw input fits comfortably under MaxDocumentBytes, while 4x &lt;/&gt; escaping expands beyond it.
        var tightLimits = new XbrlLimits { MaxDocumentBytes = rawBytes + 64 };
        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => InlineXbrlExtractor.Extract(ixbrl, tightLimits));
        ex.FailureKind.ShouldBe(XbrlFailureKind.LimitExceeded);

        // With sufficient budget for the escaped fragment, extraction succeeds cleanly.
        var generousLimits = new XbrlLimits { MaxDocumentBytes = rawBytes + 2048 };
        XbrlInstance ok = InlineXbrlExtractor.Extract(ixbrl, generousLimits);
        XbrlFact fact = ok.Facts.ShouldHaveSingleItem();
        fact.IsEscaped.ShouldBeTrue();
        fact.RawValue.Length.ShouldBe(400 * 4);
        fact.RawValue.ShouldStartWith("&lt;&lt;",Shouldly.Case.Sensitive);
        fact.RawValue.ShouldEndWith("&gt;&gt;",Shouldly.Case.Sensitive);
    }
}
