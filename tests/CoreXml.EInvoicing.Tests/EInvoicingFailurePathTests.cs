using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using CoreXml.Packaging.Asic;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.EInvoicing.Tests;

public sealed class EInvoicingFailurePathTests
{
    private const string SentinelSecret = "SECRET-WIRE-999-88-7777";

    private static string BuildValidUblInvoice() => """
        <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                 xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                 xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
          <cbc:CustomizationID>urn:cen.eu:en16931:2017#compliant#urn:fdc:peppol.eu:2017:poacc:billing:3.0</cbc:CustomizationID>
          <cbc:ProfileID>urn:fdc:peppol.eu:2017:poacc:billing:01:1.0</cbc:ProfileID>
          <cbc:ID>INV-2026-001</cbc:ID>
          <cbc:IssueDate>2026-03-15</cbc:IssueDate>
          <cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode>
          <cbc:DocumentCurrencyCode>EUR</cbc:DocumentCurrencyCode>
          <cbc:BuyerReference>04011000-12345-03</cbc:BuyerReference>
          <cac:AccountingSupplierParty>
            <cac:Party>
              <cbc:EndpointID schemeID="9930">DE123456789</cbc:EndpointID>
              <cac:PartyLegalEntity><cbc:RegistrationName>Seller GmbH</cbc:RegistrationName></cac:PartyLegalEntity>
            </cac:Party>
          </cac:AccountingSupplierParty>
          <cac:AccountingCustomerParty>
            <cac:Party>
              <cbc:EndpointID schemeID="9930">DE987654321</cbc:EndpointID>
              <cac:PartyLegalEntity><cbc:RegistrationName>Buyer AG</cbc:RegistrationName></cac:PartyLegalEntity>
            </cac:Party>
          </cac:AccountingCustomerParty>
          <cac:TaxTotal>
            <cbc:TaxAmount currencyID="EUR">19.00</cbc:TaxAmount>
            <cac:TaxSubtotal>
              <cbc:TaxableAmount currencyID="EUR">100.00</cbc:TaxableAmount>
              <cbc:TaxAmount currencyID="EUR">19.00</cbc:TaxAmount>
              <cac:TaxCategory>
                <cbc:ID>S</cbc:ID>
                <cbc:Percent>19</cbc:Percent>
                <cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme>
              </cac:TaxCategory>
            </cac:TaxSubtotal>
          </cac:TaxTotal>
          <cac:LegalMonetaryTotal>
            <cbc:LineExtensionAmount currencyID="EUR">100.00</cbc:LineExtensionAmount>
            <cbc:TaxExclusiveAmount currencyID="EUR">100.00</cbc:TaxExclusiveAmount>
            <cbc:TaxInclusiveAmount currencyID="EUR">119.00</cbc:TaxInclusiveAmount>
            <cbc:PayableAmount currencyID="EUR">119.00</cbc:PayableAmount>
          </cac:LegalMonetaryTotal>
          <cac:InvoiceLine>
            <cbc:ID>1</cbc:ID>
            <cbc:InvoicedQuantity unitCode="EA">1</cbc:InvoicedQuantity>
            <cbc:LineExtensionAmount currencyID="EUR">100.00</cbc:LineExtensionAmount>
            <cac:Item>
              <cbc:Name>Item 1</cbc:Name>
              <cac:ClassifiedTaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>19</cbc:Percent><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:ClassifiedTaxCategory>
            </cac:Item>
          </cac:InvoiceLine>
        </Invoice>
        """;

    [Test]
    public async Task ValidateSignedXml_ValidatesVerifiedCanonicalSliceOnly_AndRejectsEnvelopingSignatures()
    {
        byte[] invoiceUtf8 = Encoding.UTF8.GetBytes(BuildValidUblInvoice());
        using RSA rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=einvoice-xsw-test.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        var creds = XmlSigningCredentials.FromCertificate(cert);
        var trust = new PinnedCertificateTrustPolicy([cert]);

        // 1. Enveloped signature with an unsigned <xades:UnsignedProperties>/<xades:UnsignedDataObjectProperties>
        //    carrying a rogue <cac:InvoiceLine> that would trip Schematron BR-21/BR-22/BR-24 if ValidateCore ran
        //    on raw signedUtf8Xml instead of VerifiedTargetXmlUtf8 (which strips <Signature>).
        byte[] signed = await XadesSigner.SignAsync(invoiceUtf8, creds, new XadesSigningOptions { Level = XadesLevel.BaselineB });
        string signedXml = Encoding.UTF8.GetString(signed);
        const string unsignedProp =
            "<xades:UnsignedProperties xmlns:xades=\"http://uri.etsi.org/01903/v1.3.2#\">" +
            "<xades:UnsignedDataObjectProperties><xades:UnsignedDataObjectProperty>" +
            "<cac:InvoiceLine xmlns:cac=\"urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2\" " +
            "xmlns:cbc=\"urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2\">" +
            "<cbc:ID/><cbc:InvoicedQuantity>BAD</cbc:InvoicedQuantity><cbc:LineExtensionAmount>BAD</cbc:LineExtensionAmount>" +
            "</cac:InvoiceLine></xades:UnsignedDataObjectProperty></xades:UnsignedDataObjectProperties></xades:UnsignedProperties>";
        int qpEnd = signedXml.LastIndexOf("</QualifyingProperties>", StringComparison.Ordinal);
        if (qpEnd < 0)
            qpEnd = signedXml.LastIndexOf("</xades:QualifyingProperties>", StringComparison.Ordinal);
        qpEnd.ShouldBeGreaterThan(0);
        byte[] withUnsignedObject = Encoding.UTF8.GetBytes(signedXml.Insert(qpEnd, unsignedProp));

        // Raw Validate on the unstripped document fails Schematron on the unsigned <cac:InvoiceLine> inside <UnsignedProperties>.
        EInvoicingValidationResult rawRes = En16931Validator.Validate(withUnsignedObject);
        rawRes.IsValid.ShouldBeFalse();
        rawRes.Findings.Any(f => f.RuleId is "BR-21" or "BR-22" or "BR-24").ShouldBeTrue();

        // ValidateSignedXml validates strictly VerifiedTargetXmlUtf8 (with <Signature> stripped) and succeeds cleanly.
        EInvoicingValidationResult res = En16931Validator.ValidateSignedXml(withUnsignedObject, trust);
        res.IsValid.ShouldBeTrue(string.Join("; ", res.Findings));
        res.LineCount.ShouldBe(1);

        // 2. Enveloping signature must fail closed (ValidateSignedXml enforces XadesPackaging.Enveloped).
        byte[] enveloping = await XadesSigner.SignAsync(
            invoiceUtf8,
            creds,
            new XadesSigningOptions { Level = XadesLevel.BaselineB, Packaging = XadesPackaging.Enveloping });
        EInvoicingValidationResult envRes = En16931Validator.ValidateSignedXml(enveloping, trust);
        envRes.IsValid.ShouldBeFalse();
        envRes.Findings.ShouldContain(f => string.Equals(f.RuleId, "SIG-VERIFY", StringComparison.Ordinal));
    }

    [Test]
    public void ValidateAsicContainer_DisposesStreamOnOpenFailureWhenLeaveOpenFalse_AndPreservesWhenLeaveOpenTrue()
    {
        using RSA rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=einvoice-asic-test.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        var trust = new PinnedCertificateTrustPolicy([cert]);

        byte[] corruptAsic = Encoding.UTF8.GetBytes($"NOT-A-ZIP-{SentinelSecret}");

        // leaveOpen: false -> stream MUST be disposed even though AsicException is caught and returned as a result.
        using (var closeOnFailure = new TrackingMemoryStream(corruptAsic))
        {
            EInvoicingValidationResult res = En16931Validator.ValidateAsicContainer(closeOnFailure, trust, leaveOpen: false);
            res.IsValid.ShouldBeFalse();
            closeOnFailure.IsDisposed.ShouldBeTrue();
            EInvoicingFinding f = res.Findings.ShouldHaveSingleItem();
            f.RuleId.ShouldBe("ASIC-VERIFY");
            f.Location.ShouldBe("/");
            f.Message.ShouldBe("ASiC container verification failed.");
            f.Message.ShouldNotContain(SentinelSecret);
        }

        // leaveOpen: true -> stream MUST stay open.
        using (var keepOpen = new TrackingMemoryStream(corruptAsic))
        {
            EInvoicingValidationResult res = En16931Validator.ValidateAsicContainer(keepOpen, trust, leaveOpen: true);
            res.IsValid.ShouldBeFalse();
            keepOpen.IsDisposed.ShouldBeFalse();
            keepOpen.CanRead.ShouldBeTrue();
        }
    }

    [Test]
    public void CancellationToken_HonoredInValidateSignedXml_ValidateAsicContainer_AndFatturaPa()
    {
        using RSA rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=einvoice-cancel-test.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        var trust = new PinnedCertificateTrustPolicy([cert]);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Should.Throw<OperationCanceledException>(() =>
            En16931Validator.ValidateSignedXml("<Invoice/>"u8, trust, cancellationToken: cts.Token));

        using var ms = new MemoryStream([1, 2, 3]);
        Should.Throw<OperationCanceledException>(() =>
            En16931Validator.ValidateAsicContainer(ms, trust, leaveOpen: true, cancellationToken: cts.Token));

        Should.Throw<OperationCanceledException>(() =>
            FatturaPa122Validator.Validate("<FatturaElettronica/>", new EInvoicingValidationOptions { CancellationToken = cts.Token }));
    }

    [Test]
    public void Findings_NeverEchoRawWireAmountsQuantitiesRootsVersionsOrSignatureOracleDetails()
    {
        // 1. UBL malformed decimals, quantities, and root element.
        string badUbl = BuildValidUblInvoice()
            .Replace("<cbc:InvoicedQuantity unitCode=\"EA\">1</cbc:InvoicedQuantity>", $"<cbc:InvoicedQuantity unitCode=\"EA\">{SentinelSecret}</cbc:InvoicedQuantity>", StringComparison.Ordinal)
            .Replace("<cbc:LineExtensionAmount currencyID=\"EUR\">100.00</cbc:LineExtensionAmount>", $"<cbc:LineExtensionAmount currencyID=\"EUR\">{SentinelSecret}</cbc:LineExtensionAmount>", StringComparison.Ordinal);
        EInvoicingValidationResult ublRes = En16931Validator.Validate(badUbl);
        ublRes.IsValid.ShouldBeFalse();
        foreach (EInvoicingFinding finding in ublRes.Findings)
        {
            finding.Message.ShouldNotContain(SentinelSecret);
            finding.Location.ShouldNotContain(SentinelSecret);
        }

        // 2. Unsupported root element.
        EInvoicingValidationResult rootRes = En16931Validator.Validate($"<{SentinelSecret} xmlns=\"urn:{SentinelSecret}\"/>");
        rootRes.IsValid.ShouldBeFalse();
        foreach (EInvoicingFinding finding in rootRes.Findings)
        {
            finding.Message.ShouldNotContain(SentinelSecret);
            finding.Location.ShouldNotContain(SentinelSecret);
        }

        // 3. FatturaPA bad version and bad decimal.
        string badFpa = $"""
            <p:FatturaElettronica xmlns:p="http://ivaservizi.agenziaentrate.gov.it/docs/xsd/fatture/v1.2" versione="{SentinelSecret}">
              <FatturaElettronicaHeader/>
              <FatturaElettronicaBody>
                <DatiGenerali><DatiGeneraliDocumento><Divisa>EUR</Divisa><Data>2026-04-01</Data><ImportoTotaleDocumento>{SentinelSecret}</ImportoTotaleDocumento></DatiGeneraliDocumento></DatiGenerali>
                <DatiBeniServizi><DettaglioLinee><Quantita>{SentinelSecret}</Quantita><PrezzoUnitario>10.00</PrezzoUnitario><PrezzoTotale>10.00</PrezzoTotale></DettaglioLinee></DatiBeniServizi>
              </FatturaElettronicaBody>
            </p:FatturaElettronica>
            """;
        EInvoicingValidationResult fpaRes = FatturaPa122Validator.Validate(badFpa);
        fpaRes.IsValid.ShouldBeFalse();
        foreach (EInvoicingFinding finding in fpaRes.Findings)
        {
            finding.Message.ShouldNotContain(SentinelSecret);
            finding.Location.ShouldNotContain(SentinelSecret);
        }

        // 4. Malformed XML syntax finding never echoes raw wire tokens.
        EInvoicingValidationResult syntaxRes = En16931Validator.Validate($"<{SentinelSecret}><broken");
        syntaxRes.IsValid.ShouldBeFalse();
        foreach (EInvoicingFinding finding in syntaxRes.Findings)
        {
            finding.Message.ShouldNotContain(SentinelSecret);
            finding.Location.ShouldNotContain(SentinelSecret);
        }
    }

    private sealed class TrackingMemoryStream(byte[] data) : MemoryStream(data, writable: false)
    {
        internal bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }
}
