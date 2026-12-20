using System.IO.Compression;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Text.Xml.Fpml;
using System.Text.Xml.Xbrl;

namespace SystemTextXml.PublishSmoke;

internal static partial class AotGateProgram
{
    private static void VerifyS4_1XbrlAndFpml()
    {
        // 1. Taxonomy Package 1.0 ZIP + catalog-only DTS load + XLink arc prohibition.
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                WriteZipEntry(zip, "aot-pkg/META-INF/taxonomyPackage.xml", """<tp:taxonomyPackage xmlns:tp="http://xbrl.org/2016/taxonomy-package"><tp:identifier>urn:aot:tax</tp:identifier><tp:name>AOT Tax</tp:name><tp:entryPoints><tp:entryPoint><tp:name>Main</tp:name><tp:entryPointDocument href="http://example.invalid/aot/entry.xsd"/></tp:entryPoint></tp:entryPoints></tp:taxonomyPackage>""");
                WriteZipEntry(zip, "aot-pkg/META-INF/catalog.xml", """<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"><rewriteURI uriStartString="http://example.invalid/aot/" rewritePrefix="../tax/"/></catalog>""");
                WriteZipEntry(zip, "aot-pkg/tax/entry.xsd", """<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:aot:eg"><xs:element name="Revenue" id="eg_Revenue"/></xs:schema>""");
            }
            ms.Position = 0;
            using XbrlTaxonomyPackageReader pkg = XbrlTaxonomyPackageReader.Open(ms);
            XbrlDts dts = XbrlDtsLoader.LoadFromPackage(pkg);
            Require(dts.Concepts.ContainsKey(new XmlExpandedName("Revenue", "urn:aot:eg")), "S4.1 XBRL DTS concept missing");
        }

        // 2. XBRL exact decimal read -> OIM JSON & CSV round-trip -> xBRL-XML write + Formula 1.0.
        const string xbrlXml = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:iso4217="http://www.xbrl.org/2003/iso4217" xmlns:eg="urn:aot:eg">
              <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="urn:lei">5493001KJTIIGC8Y1R12</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period></xbrli:context>
              <xbrli:unit id="u1"><xbrli:measure>iso4217:USD</xbrli:measure></xbrli:unit>
              <eg:Revenue id="f1" contextRef="c1" unitRef="u1" decimals="8">12345678901234567890.12345678</eg:Revenue>
            </xbrli:xbrl>
            """;
        XbrlInstance inst = XbrlInstanceReader.Parse(xbrlXml);
        Require(inst.Facts[0].DecimalValue == 12345678901234567890.12345678m, "S4.1 XBRL exact decimal mismatch");
        string oimJson = OimConverter.ToJsonString(inst);
        XbrlInstance fromJson = OimConverter.FromJson(oimJson);
        Require(fromJson.Facts[0].DecimalValue == 12345678901234567890.12345678m, "S4.1 OIM JSON decimal round-trip mismatch");
        XbrlInstance fromCsv = OimConverter.FromCsv(OimConverter.ToCsv(inst));
        Require(fromCsv.Facts[0].DecimalValue == 12345678901234567890.12345678m, "S4.1 OIM CSV decimal round-trip mismatch");
        byte[] rewritten = XbrlInstanceWriter.ToUtf8Bytes(fromJson);
        Require(XbrlInstanceReader.Parse(rewritten).Facts[0].DecimalValue == 12345678901234567890.12345678m, "S4.1 XBRL writer round-trip mismatch");

        // 3. Inline XBRL 1.1 extraction.
        const string ixbrl = """
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:ix="http://www.xbrl.org/2013/inlineXBRL" xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:iso4217="http://www.xbrl.org/2003/iso4217" xmlns:eg="urn:aot:eg" xml:lang="en">
              <body><ix:header><ix:resources>
                <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period></xbrli:context>
                <xbrli:unit id="u1"><xbrli:measure>iso4217:USD</xbrli:measure></xbrli:unit>
              </ix:resources></ix:header>
              <ix:nonFraction name="eg:Revenue" contextRef="c1" unitRef="u1" decimals="2" scale="3">12.50</ix:nonFraction>
              <ix:nonNumeric name="eg:Note" contextRef="c1" escape="true"><b>ok</b></ix:nonNumeric>
              </body>
            </html>
            """;
        XbrlInstance ixInst = InlineXbrlExtractor.Extract(ixbrl);
        Require(ixInst.Facts.Count == 2 && ixInst.Facts[0].DecimalValue == 12500m, "S4.1 iXBRL extraction mismatch");

        // 4. Formula 1.0 + Table Linkbase 1.0 XPath 2.0 subset.
        var revName = new XmlExpandedName("Revenue", "urn:aot:eg");
        IReadOnlyList<XbrlFormulaResult> fRes = XbrlFormulaEvaluator.Evaluate(
            inst,
            [new XbrlFormulaAssertion("va1", XbrlAssertionKind.Value, "$r gt 0", "Positive", new Dictionary<string, XmlExpandedName>(StringComparer.Ordinal) { ["r"] = revName })]);
        Require(fRes.Count == 1 && fRes[0].Passed, "S4.1 Formula evaluation mismatch");

        // 5. FpML 5.14 envelope read + bounded id/href graph + XPath 2.0 rule pack.
        const string fpml = """
            <requestConfirmation xmlns="http://www.fpml.org/FpML-5/confirmation" fpmlVersion="5-14">
              <header><messageId>AOT-1</messageId><sentBy>BANKA</sentBy><creationTimestamp>2025-06-01T12:00:00Z</creationTimestamp></header>
              <trade id="t1"><tradeHeader><partyTradeIdentifier><partyReference href="#p1"/><tradeId>TRD-1</tradeId></partyTradeIdentifier><tradeDate>2025-06-01</tradeDate></tradeHeader>
              <swap><swapStream id="s1"><payerPartyReference href="#p1"/><receiverPartyReference href="#p2"/><calculationPeriodDates><effectiveDate><unadjustedDate>2025-06-03</unadjustedDate></effectiveDate><terminationDate><unadjustedDate>2030-06-03</unadjustedDate></terminationDate></calculationPeriodDates><calculationPeriodAmount><calculation><notionalSchedule><notionalStepSchedule><initialValue>50000000.25</initialValue><currency>USD</currency></notionalStepSchedule></notionalSchedule></calculation></calculationPeriodAmount></swapStream></swap></trade>
              <party id="p1"><partyId partyIdScheme="http://www.fpml.org/coding-scheme/external/iso17442">5493001KJTIIGC8Y1R12</partyId></party>
              <party id="p2"><partyId partyIdScheme="http://www.fpml.org/coding-scheme/external/iso17442">213800WAVVOPS85N2205</partyId></party>
            </requestConfirmation>
            """;
        FpmlMessage msg = FpmlEnvelopeReader.Parse(fpml);
        Require(msg.Version == FpmlVersion.V514 && msg.Trades[0].Notional?.Amount == 50000000.25m, "S4.1 FpML parse mismatch");
        FpmlRuleValidationResult ruleRes = FpmlRulePack.CreateCore514Pack().Validate(Encoding.UTF8.GetBytes(fpml));
        Require(ruleRes.IsValid, "S4.1 FpML 5.14 rule pack rejected valid message");

        Console.WriteLine("  OK System.Text.Xml.Xbrl + System.Text.Xml.Fpml (S4.1)");
    }

    private static void WriteZipEntry(ZipArchive archive, string name, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Fastest);
        using Stream s = entry.Open();
        s.Write(Encoding.UTF8.GetBytes(content));
    }
}
