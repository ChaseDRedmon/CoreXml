using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Cryptography.XAdES;
using System.Text.Xml.EInvoicing;
using System.Text.Xml.Packaging.Asic;
using Xunit;

namespace SystemTextXml.EInvoicing.Tests;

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

    [Fact]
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
        Assert.True(res.IsValid, string.Join("; ", res.Findings));
        Assert.Equal(2, res.LineCount);
        Assert.Equal(1, res.TaxSubtotalCount);
        Assert.Equal("EUR", res.CurrencyCode);
        Assert.Equal(0.12m, res.TaxAmount);
        Assert.Equal(1.12m, res.PayableAmount);
    }

    [Fact]
    public void PeppolBis3_BadVatRoundingAndNonDecimalInputs_ReportFindingsWithoutThrowing()
    {
        string badVat = BuildUblInvoice(vatAmt: "28.51", taxIncl: "178.51", payable: "178.51");
        EInvoicingValidationResult badVatRes = PeppolBis3Profile.Validate(badVat);
        Assert.False(badVatRes.IsValid);
        Assert.Contains(badVatRes.Findings, f => f.RuleId.StartsWith("BR-CO-17", StringComparison.Ordinal));

        string nonDecimal = BuildUblInvoice(line1Amt: "NOT-A-NUM", vatAmt: "1e5", payable: "99999999999999999999999999999999999999");
        EInvoicingValidationResult nonDecRes = PeppolBis3Profile.Validate(nonDecimal);
        Assert.False(nonDecRes.IsValid);
        Assert.Contains(nonDecRes.Findings, f => f.RuleId is "BR-24" or "BR-CO-14" or "BR-15");
    }

    [Fact]
    public void XRechnung_Valid30And302_AndBrDeFailures()
    {
        string xr30 = BuildUblInvoice(customizationId: EInvoicingConstants.XRechnung30CustomizationId);
        Assert.True(XRechnungProfile.Validate(xr30, require302: false).IsValid);
        EInvoicingValidationResult mismatch302 = XRechnungProfile.Validate(xr30, require302: true);
        Assert.False(mismatch302.IsValid);
        Assert.Contains(mismatch302.Findings, f => string.Equals(f.RuleId, "BR-DE-21", StringComparison.Ordinal));

        string xr302 = BuildUblInvoice(customizationId: EInvoicingConstants.XRechnung302CustomizationId);
        Assert.True(XRechnungProfile.Validate(xr302, require302: true).IsValid);

        string missingDe = BuildUblInvoice(
            customizationId: EInvoicingConstants.XRechnung30CustomizationId,
            typeCode: "999",
            buyerRef: null,
            includeSellerContact: false,
            includePaymentMeans: false);
        EInvoicingValidationResult deRes = XRechnungProfile.Validate(missingDe);
        Assert.False(deRes.IsValid);
        Assert.Contains(deRes.Findings, f => string.Equals(f.RuleId, "BR-DE-1", StringComparison.Ordinal));
        Assert.Contains(deRes.Findings, f => string.Equals(f.RuleId, "BR-DE-2", StringComparison.Ordinal));
        Assert.Contains(deRes.Findings, f => string.Equals(f.RuleId, "BR-DE-15", StringComparison.Ordinal));
        Assert.Contains(deRes.Findings, f => string.Equals(f.RuleId, "BR-DE-17", StringComparison.Ordinal));
    }

    [Fact]
    public void Ubl_DuplicateHeaderRejected_AndUnknownExtensionDoesNotTruncateSiblings()
    {
        string dup = BuildUblInvoice(extraExtension: "<cbc:ID>DUP</cbc:ID>");
        EInvoicingValidationResult dupRes = En16931Validator.Validate(dup);
        Assert.False(dupRes.IsValid);
        Assert.Contains(dupRes.Findings, f => string.Equals(f.RuleId, "UBL-DUP-HEADER", StringComparison.Ordinal));

        string ext = BuildUblInvoice(extraExtension: "<ext:Custom xmlns:ext=\"urn:example:ext\"><ext:Data>ok</ext:Data></ext:Custom>");
        EInvoicingValidationResult extRes = En16931Validator.Validate(ext);
        Assert.True(extRes.IsValid, string.Join("; ", extRes.Findings));
        Assert.Equal(2, extRes.LineCount);
    }

    [Fact]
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
        Assert.True(ok.IsValid, string.Join("; ", ok.Findings));
        Assert.Equal(238.00m, ok.PayableAmount);

        string bad = validCii.Replace("<ram:CalculatedAmount>38.00</ram:CalculatedAmount>", "<ram:CalculatedAmount>39.00</ram:CalculatedAmount>", StringComparison.Ordinal);
        EInvoicingValidationResult badRes = FacturXXmlProfile.Validate(bad);
        Assert.False(badRes.IsValid);
        Assert.Contains(badRes.Findings, f => string.Equals(f.RuleId, "BR-CO-17", StringComparison.Ordinal));
    }

    [Fact]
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
        Assert.True(ok.IsValid, string.Join("; ", ok.Findings));

        string badVat = validFpa.Replace("<Imposta>22.00</Imposta>", "<Imposta>21.00</Imposta>", StringComparison.Ordinal);
        EInvoicingValidationResult badRes = FatturaPa122Validator.Validate(badVat);
        Assert.False(badRes.IsValid);
        Assert.Contains(badRes.Findings, f => string.Equals(f.RuleId, "FPA-VAT-01", StringComparison.Ordinal));
    }

    [Fact]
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
        Assert.True(xadesRes.IsValid, string.Join("; ", xadesRes.Findings));
        Assert.NotNull(xadesRes.XadesResult);

        byte[] tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(signed).Replace("INV-2026-001", "INV-TAMPERED", StringComparison.Ordinal));
        EInvoicingValidationResult tamperRes = En16931Validator.ValidateSignedXml(tampered, trust);
        Assert.False(tamperRes.IsValid);
        Assert.Contains(tamperRes.Findings, f => string.Equals(f.RuleId, "SIG-VERIFY", StringComparison.Ordinal));

        using var asicStream = new MemoryStream();
        await AsicContainerWriter.CreateAndSignAsync(
            asicStream,
            [new AsicEntryInput("invoice.xml", invoiceUtf8, "application/xml")],
            creds,
            new AsicSigningOptions { Kind = AsicContainerKind.AsicE, XadesLevel = XadesLevel.BaselineB },
            leaveOpen: true);
        asicStream.Position = 0;

        EInvoicingValidationResult asicRes = En16931Validator.ValidateAsicContainer(asicStream, trust);
        Assert.True(asicRes.IsValid, string.Join("; ", asicRes.Findings));
        Assert.NotNull(asicRes.AsicResult);
    }

    [Fact]
    public void EInvoicing_RejectsDtdAndXxe()
    {
        const string xxe = "<!DOCTYPE Invoice [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><Invoice>&xxe;</Invoice>";
        EInvoicingValidationResult res = En16931Validator.Validate(xxe);
        Assert.False(res.IsValid);
        Assert.Contains(res.Findings, f => string.Equals(f.RuleId, "XML-DTD-PROHIBITED", StringComparison.Ordinal));
    }

    [Fact]
    public void EInvoicing_RejectsScale29SilentRounding_AndInvalidCiiAndFpaTotals()
    {
        // Scale-29 decimal below decimal.MaxValue must not silently round to 0m.
        string scale29 = BuildUblInvoice(line1Amt: "0.00000000000000000000000000009", line2Amt: "150.00");
        EInvoicingValidationResult s29Res = PeppolBis3Profile.Validate(scale29);
        Assert.False(s29Res.IsValid);
        Assert.Contains(s29Res.Findings, f => string.Equals(f.RuleId, "BR-24", StringComparison.Ordinal));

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
        Assert.False(ciiRes.IsValid);
        Assert.Contains(ciiRes.Findings, f => string.Equals(f.RuleId, "BR-12", StringComparison.Ordinal));
        Assert.Contains(ciiRes.Findings, f => string.Equals(f.RuleId, "BR-13", StringComparison.Ordinal));
        Assert.Contains(ciiRes.Findings, f => string.Equals(f.RuleId, "BR-14", StringComparison.Ordinal));
        Assert.Contains(ciiRes.Findings, f => string.Equals(f.RuleId, "BR-15", StringComparison.Ordinal));
        Assert.Contains(ciiRes.Findings, f => string.Equals(f.RuleId, "BR-CO-14", StringComparison.Ordinal));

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
        Assert.True(mbOk.IsValid, string.Join("; ", mbOk.Findings));
        Assert.Equal(150.00m, mbOk.TaxExclusiveAmount);
        Assert.Equal(33.00m, mbOk.TaxAmount);
        Assert.Equal(183.00m, mbOk.PayableAmount);

        string badDocTotal = multiBodyFpa.Replace("<ImportoTotaleDocumento>61.00</ImportoTotaleDocumento>", "<ImportoTotaleDocumento>NOTNUM</ImportoTotaleDocumento>", StringComparison.Ordinal);
        EInvoicingValidationResult mbBad = FatturaPa122Validator.Validate(badDocTotal);
        Assert.False(mbBad.IsValid);
        Assert.Contains(mbBad.Findings, f => string.Equals(f.RuleId, "FPA-DOC-TOTAL", StringComparison.Ordinal));

        string leapFpa = multiBodyFpa.Replace("<Data>2026-04-01</Data>", "<Data>2024-02-29</Data>", StringComparison.Ordinal);
        Assert.True(FatturaPa122Validator.Validate(leapFpa).IsValid);

        foreach (string badDate in new[] { "2026-02-29", "2026-04-01Z", "2026/04/01", "2026-04-01+02:00" })
        {
            string badDateFpa = multiBodyFpa.Replace("<Data>2026-04-01</Data>", $"<Data>{badDate}</Data>", StringComparison.Ordinal);
            EInvoicingValidationResult badDateRes = FatturaPa122Validator.Validate(badDateFpa);
            Assert.False(badDateRes.IsValid, $"Expected reject for date '{badDate}'");
        }
    }
}
