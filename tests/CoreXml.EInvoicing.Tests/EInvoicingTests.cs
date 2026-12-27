using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using CoreXml.EInvoicing;
using CoreXml.Packaging.Asic;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.EInvoicing.Tests;

public sealed class EInvoicingTests
{
    private static string BuildUblInvoice(
        string customizationId = EInvoicingConstants.PeppolBis3CustomizationId,
        string profileId = EInvoicingConstants.PeppolBis3ProfileId,
        string typeCode = "380",
        string line1Amt = "100.00",
        string line2Amt = "50.00",
        string taxable = "150.00",
        string vatPct = "19",
        string vatAmt = "28.50",
        string taxExcl = "150.00",
        string taxIncl = "178.50",
        string payable = "178.50",
        string? buyerRef = "04011000-12345-03",
        bool includeSellerContact = true,
        bool includePaymentMeans = true,
        string extraExtension = "")
    {
        string contactXml = includeSellerContact
            ? "<cac:Contact><cbc:Name>Max Mustermann</cbc:Name><cbc:Telephone>+49-30-123456</cbc:Telephone><cbc:ElectronicMail>billing@example.invalid</cbc:ElectronicMail></cac:Contact>"
            : string.Empty;
        string pmXml = includePaymentMeans
            ? "<cac:PaymentMeans><cbc:PaymentMeansCode>30</cbc:PaymentMeansCode></cac:PaymentMeans>"
            : string.Empty;
        string buyerRefXml = buyerRef is null ? string.Empty : $"<cbc:BuyerReference>{buyerRef}</cbc:BuyerReference>";
        return $"""
            <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                     xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                     xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
              {extraExtension}
              <cbc:CustomizationID>{customizationId}</cbc:CustomizationID>
              <cbc:ProfileID>{profileId}</cbc:ProfileID>
              <cbc:ID>INV-2026-001</cbc:ID>
              <cbc:IssueDate>2026-03-15</cbc:IssueDate>
              <cbc:InvoiceTypeCode>{typeCode}</cbc:InvoiceTypeCode>
              <cbc:DocumentCurrencyCode>EUR</cbc:DocumentCurrencyCode>
              {buyerRefXml}
              <cac:AccountingSupplierParty>
                <cac:Party>
                  <cbc:EndpointID schemeID="9930">DE123456789</cbc:EndpointID>
                  <cac:PartyLegalEntity><cbc:RegistrationName>Seller GmbH</cbc:RegistrationName></cac:PartyLegalEntity>
                  {contactXml}
                </cac:Party>
              </cac:AccountingSupplierParty>
              <cac:AccountingCustomerParty>
                <cac:Party>
                  <cbc:EndpointID schemeID="9930">DE987654321</cbc:EndpointID>
                  <cac:PartyLegalEntity><cbc:RegistrationName>Buyer AG</cbc:RegistrationName></cac:PartyLegalEntity>
                </cac:Party>
              </cac:AccountingCustomerParty>
              {pmXml}
              <cac:TaxTotal>
                <cbc:TaxAmount currencyID="EUR">{vatAmt}</cbc:TaxAmount>
                <cac:TaxSubtotal>
                  <cbc:TaxableAmount currencyID="EUR">{taxable}</cbc:TaxableAmount>
                  <cbc:TaxAmount currencyID="EUR">{vatAmt}</cbc:TaxAmount>
                  <cac:TaxCategory>
                    <cbc:ID>S</cbc:ID>
                    <cbc:Percent>{vatPct}</cbc:Percent>
                    <cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme>
                  </cac:TaxCategory>
                </cac:TaxSubtotal>
              </cac:TaxTotal>
              <cac:LegalMonetaryTotal>
                <cbc:LineExtensionAmount currencyID="EUR">{taxExcl}</cbc:LineExtensionAmount>
                <cbc:TaxExclusiveAmount currencyID="EUR">{taxExcl}</cbc:TaxExclusiveAmount>
                <cbc:TaxInclusiveAmount currencyID="EUR">{taxIncl}</cbc:TaxInclusiveAmount>
                <cbc:PayableAmount currencyID="EUR">{payable}</cbc:PayableAmount>
              </cac:LegalMonetaryTotal>
              <cac:InvoiceLine>
                <cbc:ID>1</cbc:ID>
                <cbc:InvoicedQuantity unitCode="EA">1</cbc:InvoicedQuantity>
                <cbc:LineExtensionAmount currencyID="EUR">{line1Amt}</cbc:LineExtensionAmount>
                <cac:Item>
                  <cbc:Name>Item 1</cbc:Name>
                  <cac:ClassifiedTaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>{vatPct}</cbc:Percent><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:ClassifiedTaxCategory>
                </cac:Item>
              </cac:InvoiceLine>
              <cac:InvoiceLine>
                <cbc:ID>2</cbc:ID>
                <cbc:InvoicedQuantity unitCode="EA">2</cbc:InvoicedQuantity>
                <cbc:LineExtensionAmount currencyID="EUR">{line2Amt}</cbc:LineExtensionAmount>
                <cac:Item>
                  <cbc:Name>Item 2</cbc:Name>
                  <cac:ClassifiedTaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>{vatPct}</cbc:Percent><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:ClassifiedTaxCategory>
                </cac:Item>
              </cac:InvoiceLine>
            </Invoice>
            """;
    }

    [Test]
    public void PeppolBis3_ValidInvoice_PassesWithExactDecimalTotals()
    {
        string xml = BuildUblInvoice(
            line1Amt: "1.00",
            line2Amt: "0.00",
            taxable: "1.00",
            vatPct: "12.50",
            vatAmt: "0.12", // round-half-to-even(0.125, 2) == 0.12
            taxExcl: "1.00",
            taxIncl: "1.12",
            payable: "1.12");
        EInvoicingValidationResult res = PeppolBis3Profile.Validate(xml);
        res.IsValid.ShouldBeTrue(string.Join("; ", res.Findings));
        res.LineCount.ShouldBe(2);
        res.TaxSubtotalCount.ShouldBe(1);
        res.CurrencyCode.ShouldBe("EUR");
        res.TaxAmount.ShouldBe(0.12m);
        res.PayableAmount.ShouldBe(1.12m);
    }

    [Test]
    public void PeppolBis3_BadVatRoundingAndNonDecimalInputs_ReportFindingsWithoutThrowing()
    {
        string badVat = BuildUblInvoice(vatAmt: "28.51", taxIncl: "178.51", payable: "178.51");
        EInvoicingValidationResult badVatRes = PeppolBis3Profile.Validate(badVat);
        badVatRes.IsValid.ShouldBeFalse();
        badVatRes.Findings.Any(f => f.RuleId.StartsWith("BR-CO-17", StringComparison.Ordinal)).ShouldBeTrue();

        string nonDecimal = BuildUblInvoice(line1Amt: "NOT-A-NUM", vatAmt: "1e5", payable: "99999999999999999999999999999999999999");
        EInvoicingValidationResult nonDecRes = PeppolBis3Profile.Validate(nonDecimal);
        nonDecRes.IsValid.ShouldBeFalse();
        nonDecRes.Findings.Any(f => f.RuleId is "BR-24" or "BR-CO-14" or "BR-15").ShouldBeTrue();
    }

    [Test]
    public void XRechnung_Valid30And302_AndBrDeFailures()
    {
        string xr30 = BuildUblInvoice(customizationId: EInvoicingConstants.XRechnung30CustomizationId);
        XRechnungProfile.Validate(xr30, require302: false).IsValid.ShouldBeTrue();
        EInvoicingValidationResult mismatch302 = XRechnungProfile.Validate(xr30, require302: true);
        mismatch302.IsValid.ShouldBeFalse();
        mismatch302.Findings.Any(f => string.Equals(f.RuleId, "BR-DE-21", StringComparison.Ordinal)).ShouldBeTrue();

        string xr302 = BuildUblInvoice(customizationId: EInvoicingConstants.XRechnung302CustomizationId);
        XRechnungProfile.Validate(xr302, require302: true).IsValid.ShouldBeTrue();

        string missingDe = BuildUblInvoice(
            customizationId: EInvoicingConstants.XRechnung30CustomizationId,
            typeCode: "999",
            buyerRef: null,
            includeSellerContact: false,
            includePaymentMeans: false);
        EInvoicingValidationResult deRes = XRechnungProfile.Validate(missingDe);
        deRes.IsValid.ShouldBeFalse();
        deRes.Findings.Any(f => string.Equals(f.RuleId, "BR-DE-1", StringComparison.Ordinal)).ShouldBeTrue();
        deRes.Findings.Any(f => string.Equals(f.RuleId, "BR-DE-2", StringComparison.Ordinal)).ShouldBeTrue();
        deRes.Findings.Any(f => string.Equals(f.RuleId, "BR-DE-15", StringComparison.Ordinal)).ShouldBeTrue();
        deRes.Findings.Any(f => string.Equals(f.RuleId, "BR-DE-17", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void Ubl_DuplicateHeaderRejected_AndUnknownExtensionDoesNotTruncateSiblings()
    {
        string dup = BuildUblInvoice(extraExtension: "<cbc:ID>DUP</cbc:ID>");
        EInvoicingValidationResult dupRes = En16931Validator.Validate(dup);
        dupRes.IsValid.ShouldBeFalse();
        dupRes.Findings.Any(f => string.Equals(f.RuleId, "UBL-DUP-HEADER", StringComparison.Ordinal)).ShouldBeTrue();

        string ext = BuildUblInvoice(extraExtension: "<ext:Custom xmlns:ext=\"urn:example:ext\"><ext:Data>ok</ext:Data></ext:Custom>");
        EInvoicingValidationResult extRes = En16931Validator.Validate(ext);
        extRes.IsValid.ShouldBeTrue(string.Join("; ", extRes.Findings));
        extRes.LineCount.ShouldBe(2);
    }

    [Test]
    public void FacturXCiiD22B_ValidAndInvalidVat()
    {
        const string validCii = """
            <rsm:CrossIndustryInvoice
              xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100"
              xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100">
              <rsm:ExchangedDocumentContext>
                <ram:GuidelineSpecifiedDocumentContextParameter>
                  <ram:ID>urn:cen.eu:en16931:2017</ram:ID>
                </ram:GuidelineSpecifiedDocumentContextParameter>
              </rsm:ExchangedDocumentContext>
              <rsm:ExchangedDocument>
                <ram:ID>FX-1</ram:ID>
                <ram:TypeCode>380</ram:TypeCode>
              </rsm:ExchangedDocument>
              <rsm:SupplyChainTradeTransaction>
                <ram:IncludedSupplyChainTradeLineItem>
                  <ram:SpecifiedLineTradeSettlement>
                    <ram:SpecifiedTradeSettlementLineMonetarySummation>
                      <ram:LineTotalAmount>200.00</ram:LineTotalAmount>
                    </ram:SpecifiedTradeSettlementLineMonetarySummation>
                  </ram:SpecifiedLineTradeSettlement>
                </ram:IncludedSupplyChainTradeLineItem>
                <ram:ApplicableHeaderTradeSettlement>
                  <ram:InvoiceCurrencyCode>EUR</ram:InvoiceCurrencyCode>
                  <ram:ApplicableTradeTax>
                    <ram:CalculatedAmount>38.00</ram:CalculatedAmount>
                    <ram:BasisAmount>200.00</ram:BasisAmount>
                    <ram:RateApplicablePercent>19</ram:RateApplicablePercent>
                  </ram:ApplicableTradeTax>
                  <ram:SpecifiedTradeSettlementHeaderMonetarySummation>
                    <ram:LineTotalAmount>200.00</ram:LineTotalAmount>
                    <ram:TaxBasisTotalAmount>200.00</ram:TaxBasisTotalAmount>
                    <ram:TaxTotalAmount>38.00</ram:TaxTotalAmount>
                    <ram:GrandTotalAmount>238.00</ram:GrandTotalAmount>
                    <ram:DuePayableAmount>238.00</ram:DuePayableAmount>
                  </ram:SpecifiedTradeSettlementHeaderMonetarySummation>
                </ram:ApplicableHeaderTradeSettlement>
              </rsm:SupplyChainTradeTransaction>
            </rsm:CrossIndustryInvoice>
            """;

        EInvoicingValidationResult ok = FacturXXmlProfile.Validate(validCii);
        ok.IsValid.ShouldBeTrue(string.Join("; ", ok.Findings));
        ok.PayableAmount.ShouldBe(238.00m);

        string bad = validCii.Replace("<ram:CalculatedAmount>38.00</ram:CalculatedAmount>", "<ram:CalculatedAmount>39.00</ram:CalculatedAmount>", StringComparison.Ordinal);
        EInvoicingValidationResult badRes = FacturXXmlProfile.Validate(bad);
        badRes.IsValid.ShouldBeFalse();
        badRes.Findings.Any(f => string.Equals(f.RuleId, "BR-CO-17", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void FatturaPa122_ValidAndInvalidLineAndVat()
    {
        const string validFpa = """
            <p:FatturaElettronica xmlns:p="http://ivaservizi.agenziaentrate.gov.it/docs/xsd/fatture/v1.2" versione="FPR12">
              <FatturaElettronicaHeader/>
              <FatturaElettronicaBody>
                <DatiGenerali>
                  <DatiGeneraliDocumento>
                    <Divisa>EUR</Divisa>
                    <Data>2026-04-01</Data>
                    <ImportoTotaleDocumento>122.00</ImportoTotaleDocumento>
                  </DatiGeneraliDocumento>
                </DatiGenerali>
                <DatiBeniServizi>
                  <DettaglioLinee>
                    <Quantita>2.00</Quantita>
                    <PrezzoUnitario>50.00</PrezzoUnitario>
                    <PrezzoTotale>100.00</PrezzoTotale>
                  </DettaglioLinee>
                  <DatiRiepilogo>
                    <AliquotaIVA>22.00</AliquotaIVA>
                    <ImponibileImporto>100.00</ImponibileImporto>
                    <Imposta>22.00</Imposta>
                  </DatiRiepilogo>
                </DatiBeniServizi>
              </FatturaElettronicaBody>
            </p:FatturaElettronica>
            """;

        EInvoicingValidationResult ok = FatturaPa122Validator.Validate(validFpa);
        ok.IsValid.ShouldBeTrue(string.Join("; ", ok.Findings));

        string badVat = validFpa.Replace("<Imposta>22.00</Imposta>", "<Imposta>21.00</Imposta>", StringComparison.Ordinal);
        EInvoicingValidationResult badRes = FatturaPa122Validator.Validate(badVat);
        badRes.IsValid.ShouldBeFalse();
        badRes.Findings.Any(f => string.Equals(f.RuleId, "FPA-VAT-01", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public async Task En16931_OptionalXadesAndAsicVerification_SucceedsAndRejectsTamper()
    {
        byte[] invoiceUtf8 = Encoding.UTF8.GetBytes(BuildUblInvoice());
        using RSA rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=einvoice-test.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        var creds = XmlSigningCredentials.FromCertificate(cert);
        var trust = new PinnedCertificateTrustPolicy([cert]);

        byte[] signed = await XadesSigner.SignAsync(invoiceUtf8, creds, new XadesSigningOptions { Level = XadesLevel.BaselineB });
        EInvoicingValidationResult xadesRes = En16931Validator.ValidateSignedXml(signed, trust);
        xadesRes.IsValid.ShouldBeTrue(string.Join("; ", xadesRes.Findings));
        xadesRes.XadesResult.ShouldNotBeNull();

        byte[] tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(signed).Replace("INV-2026-001", "INV-TAMPERED", StringComparison.Ordinal));
        EInvoicingValidationResult tamperRes = En16931Validator.ValidateSignedXml(tampered, trust);
        tamperRes.IsValid.ShouldBeFalse();
        tamperRes.Findings.Any(f => string.Equals(f.RuleId, "SIG-VERIFY", StringComparison.Ordinal)).ShouldBeTrue();

        using var asicStream = new MemoryStream();
        await AsicContainerWriter.CreateAndSignAsync(
            asicStream,
            [new AsicEntryInput("invoice.xml", invoiceUtf8, "application/xml")],
            creds,
            new AsicSigningOptions { Kind = AsicContainerKind.AsicE, XadesLevel = XadesLevel.BaselineB },
            leaveOpen: true);
        asicStream.Position = 0;

        EInvoicingValidationResult asicRes = En16931Validator.ValidateAsicContainer(asicStream, trust);
        asicRes.IsValid.ShouldBeTrue(string.Join("; ", asicRes.Findings));
        asicRes.AsicResult.ShouldNotBeNull();
    }

    [Test]
    public void EInvoicing_RejectsDtdAndXxe()
    {
        const string xxe = "<!DOCTYPE Invoice [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><Invoice>&xxe;</Invoice>";
        EInvoicingValidationResult res = En16931Validator.Validate(xxe);
        res.IsValid.ShouldBeFalse();
        res.Findings.Any(f => string.Equals(f.RuleId, "XML-DTD-PROHIBITED", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void EInvoicing_RejectsScale29SilentRounding_AndInvalidCiiAndFpaTotals()
    {
        // Scale-29 decimal below decimal.MaxValue must not silently round to 0m.
        string scale29 = BuildUblInvoice(line1Amt: "0.00000000000000000000000000009", line2Amt: "150.00");
        EInvoicingValidationResult s29Res = PeppolBis3Profile.Validate(scale29);
        s29Res.IsValid.ShouldBeFalse();
        s29Res.Findings.Any(f => string.Equals(f.RuleId, "BR-24", StringComparison.Ordinal)).ShouldBeTrue();

        // CII missing/non-decimal header totals must report findings cleanly.
        const string badCii = """
            <rsm:CrossIndustryInvoice
              xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100"
              xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100">
              <rsm:ExchangedDocumentContext><ram:GuidelineSpecifiedDocumentContextParameter><ram:ID>urn:cen.eu:en16931:2017</ram:ID></ram:GuidelineSpecifiedDocumentContextParameter></rsm:ExchangedDocumentContext>
              <rsm:ExchangedDocument><ram:ID>FX-BAD</ram:ID><ram:TypeCode>380</ram:TypeCode></rsm:ExchangedDocument>
              <rsm:SupplyChainTradeTransaction>
                <ram:IncludedSupplyChainTradeLineItem><ram:SpecifiedLineTradeSettlement><ram:SpecifiedTradeSettlementLineMonetarySummation><ram:LineTotalAmount>10.00</ram:LineTotalAmount></ram:SpecifiedTradeSettlementLineMonetarySummation></ram:SpecifiedLineTradeSettlement></ram:IncludedSupplyChainTradeLineItem>
                <ram:ApplicableHeaderTradeSettlement>
                  <ram:InvoiceCurrencyCode>EUR</ram:InvoiceCurrencyCode>
                  <ram:SpecifiedTradeSettlementHeaderMonetarySummation>
                    <ram:LineTotalAmount>abc</ram:LineTotalAmount>
                    <ram:TaxBasisTotalAmount>1e5</ram:TaxBasisTotalAmount>
                    <ram:TaxTotalAmount>0.00000000000000000000000000009</ram:TaxTotalAmount>
                    <ram:GrandTotalAmount>bad</ram:GrandTotalAmount>
                  </ram:SpecifiedTradeSettlementHeaderMonetarySummation>
                </ram:ApplicableHeaderTradeSettlement>
              </rsm:SupplyChainTradeTransaction>
            </rsm:CrossIndustryInvoice>
            """;
        EInvoicingValidationResult ciiRes = FacturXXmlProfile.Validate(badCii);
        ciiRes.IsValid.ShouldBeFalse();
        ciiRes.Findings.Any(f => string.Equals(f.RuleId, "BR-12", StringComparison.Ordinal)).ShouldBeTrue();
        ciiRes.Findings.Any(f => string.Equals(f.RuleId, "BR-13", StringComparison.Ordinal)).ShouldBeTrue();
        ciiRes.Findings.Any(f => string.Equals(f.RuleId, "BR-14", StringComparison.Ordinal)).ShouldBeTrue();
        ciiRes.Findings.Any(f => string.Equals(f.RuleId, "BR-15", StringComparison.Ordinal)).ShouldBeTrue();
        ciiRes.Findings.Any(f => string.Equals(f.RuleId, "BR-CO-14", StringComparison.Ordinal)).ShouldBeTrue();

        // FatturaPA multi-body accumulation and invalid ImportoTotaleDocumento.
        const string multiBodyFpa = """
            <p:FatturaElettronica xmlns:p="http://ivaservizi.agenziaentrate.gov.it/docs/xsd/fatture/v1.2" versione="FPR12">
              <FatturaElettronicaHeader/>
              <FatturaElettronicaBody>
                <DatiGenerali><DatiGeneraliDocumento><Divisa>EUR</Divisa><Data>2026-04-01</Data><ImportoTotaleDocumento>122.00</ImportoTotaleDocumento></DatiGeneraliDocumento></DatiGenerali>
                <DatiBeniServizi>
                  <DettaglioLinee><PrezzoUnitario>100.00</PrezzoUnitario><PrezzoTotale>100.00</PrezzoTotale></DettaglioLinee>
                  <DatiRiepilogo><AliquotaIVA>22.00</AliquotaIVA><ImponibileImporto>100.00</ImponibileImporto><Imposta>22.00</Imposta></DatiRiepilogo>
                </DatiBeniServizi>
              </FatturaElettronicaBody>
              <FatturaElettronicaBody>
                <DatiGenerali><DatiGeneraliDocumento><Divisa>EUR</Divisa><Data>2026-04-02</Data><ImportoTotaleDocumento>61.00</ImportoTotaleDocumento></DatiGeneraliDocumento></DatiGenerali>
                <DatiBeniServizi>
                  <DettaglioLinee><PrezzoUnitario>50.00</PrezzoUnitario><PrezzoTotale>50.00</PrezzoTotale></DettaglioLinee>
                  <DatiRiepilogo><AliquotaIVA>22.00</AliquotaIVA><ImponibileImporto>50.00</ImponibileImporto><Imposta>11.00</Imposta></DatiRiepilogo>
                </DatiBeniServizi>
              </FatturaElettronicaBody>
            </p:FatturaElettronica>
            """;
        EInvoicingValidationResult mbOk = FatturaPa122Validator.Validate(multiBodyFpa);
        mbOk.IsValid.ShouldBeTrue(string.Join("; ", mbOk.Findings));
        mbOk.TaxExclusiveAmount.ShouldBe(150.00m);
        mbOk.TaxAmount.ShouldBe(33.00m);
        mbOk.PayableAmount.ShouldBe(183.00m);

        string badDocTotal = multiBodyFpa.Replace("<ImportoTotaleDocumento>61.00</ImportoTotaleDocumento>", "<ImportoTotaleDocumento>NOTNUM</ImportoTotaleDocumento>", StringComparison.Ordinal);
        EInvoicingValidationResult mbBad = FatturaPa122Validator.Validate(badDocTotal);
        mbBad.IsValid.ShouldBeFalse();
        mbBad.Findings.Any(f => string.Equals(f.RuleId, "FPA-DOC-TOTAL", StringComparison.Ordinal)).ShouldBeTrue();

        string leapFpa = multiBodyFpa.Replace("<Data>2026-04-01</Data>", "<Data>2024-02-29</Data>", StringComparison.Ordinal);
        FatturaPa122Validator.Validate(leapFpa).IsValid.ShouldBeTrue();

        foreach (string badDate in new[] { "2026-02-29", "2026-04-01Z", "2026/04/01", "2026-04-01+02:00" })
        {
            string badDateFpa = multiBodyFpa.Replace("<Data>2026-04-01</Data>", $"<Data>{badDate}</Data>", StringComparison.Ordinal);
            EInvoicingValidationResult badDateRes = FatturaPa122Validator.Validate(badDateFpa);
            badDateRes.IsValid.ShouldBeFalse($"Expected reject for date '{badDate}'");
        }
    }
}
