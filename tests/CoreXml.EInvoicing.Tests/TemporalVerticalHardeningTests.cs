using CoreXml.EInvoicing;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.EInvoicing.Tests;

public sealed class TemporalVerticalHardeningTests
{
    private static string BuildInvoiceWithIssueDate(string issueDate) =>
        $"""
        <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                 xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                 xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
          <cbc:CustomizationID>{EInvoicingConstants.PeppolBis3CustomizationId}</cbc:CustomizationID>
          <cbc:ProfileID>{EInvoicingConstants.PeppolBis3ProfileId}</cbc:ProfileID>
          <cbc:ID>INV-1</cbc:ID>
          <cbc:IssueDate>{issueDate}</cbc:IssueDate>
          <cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode>
          <cbc:DocumentCurrencyCode>EUR</cbc:DocumentCurrencyCode>
          <cac:AccountingSupplierParty><cac:Party><cac:PartyLegalEntity><cbc:RegistrationName>Seller</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingSupplierParty>
          <cac:AccountingCustomerParty><cac:Party><cac:PartyLegalEntity><cbc:RegistrationName>Buyer</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingCustomerParty>
          <cac:LegalMonetaryTotal>
            <cbc:LineExtensionAmount currencyID="EUR">100.00</cbc:LineExtensionAmount>
            <cbc:TaxExclusiveAmount currencyID="EUR">100.00</cbc:TaxExclusiveAmount>
            <cbc:TaxInclusiveAmount currencyID="EUR">100.00</cbc:TaxInclusiveAmount>
            <cbc:PayableAmount currencyID="EUR">100.00</cbc:PayableAmount>
          </cac:LegalMonetaryTotal>
          <cac:InvoiceLine>
            <cbc:ID>1</cbc:ID>
            <cbc:InvoicedQuantity unitCode="EA">1</cbc:InvoicedQuantity>
            <cbc:LineExtensionAmount currencyID="EUR">100.00</cbc:LineExtensionAmount>
          </cac:InvoiceLine>
        </Invoice>
        """;
    [TestCase("2025-02-29")]
    [TestCase("2026-02-30")]
    [TestCase("2026-13-01")]
    [TestCase("0000-01-01")]
    public void En16931_BR03_RejectsImpossibleIssueDate(string issueDate)
    {
        EInvoicingValidationResult res = En16931Validator.Validate(BuildInvoiceWithIssueDate(issueDate));
        res.IsValid.ShouldBeFalse();
        res.Findings.Any(i => string.Equals(i.RuleId, "BR-03", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void En16931_BR03_AcceptsLeapYearIssueDate()
    {
        EInvoicingValidationResult res = En16931Validator.Validate(BuildInvoiceWithIssueDate("2024-02-29"));
        res.Findings.Any(i => string.Equals(i.RuleId, "BR-03", StringComparison.Ordinal)).ShouldBeFalse();
    }
}
