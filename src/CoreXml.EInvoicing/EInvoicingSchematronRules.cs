using CoreXml.Schematron;
using CoreXml.XPath2;

namespace CoreXml.EInvoicing;

internal static class EInvoicingSchematronRules
{
    private const string UblCoreSchematronXml = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
          <ns prefix="inv" uri="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"/>
          <ns prefix="cn" uri="urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2"/>
          <ns prefix="cac" uri="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"/>
          <ns prefix="cbc" uri="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"/>
          <pattern id="br-core-ubl">
            <rule context="inv:Invoice | cn:CreditNote">
              <assert id="BR-01" test="string-length(normalize-space(cbc:CustomizationID[1])) gt 0">An Invoice shall have a Specification identifier (BT-24).</assert>
              <assert id="BR-02" test="string-length(normalize-space(cbc:ID[1])) gt 0">An Invoice shall have an Invoice number (BT-1).</assert>
              <assert id="BR-03" test="matches(normalize-space(cbc:IssueDate[1]), '^[0-9]{4}-[0-9]{2}-[0-9]{2}$') and normalize-space(cbc:IssueDate[1]) castable as xs:date">An Invoice shall have an Invoice issue date (BT-2) in YYYY-MM-DD format.</assert>
              <assert id="BR-05" test="matches(normalize-space(cbc:DocumentCurrencyCode[1]), '^[A-Z]{3}$')">An Invoice shall have an ISO 4217 currency code (BT-5).</assert>
              <assert id="BR-06" test="string-length(normalize-space(cac:AccountingSupplierParty[1]/cac:Party[1]/cac:PartyLegalEntity[1]/cbc:RegistrationName[1])) gt 0 or string-length(normalize-space(cac:AccountingSupplierParty[1]/cac:Party[1]/cac:PartyName[1]/cbc:Name[1])) gt 0">An Invoice shall contain the Seller name (BT-27).</assert>
              <assert id="BR-07" test="string-length(normalize-space(cac:AccountingCustomerParty[1]/cac:Party[1]/cac:PartyLegalEntity[1]/cbc:RegistrationName[1])) gt 0 or string-length(normalize-space(cac:AccountingCustomerParty[1]/cac:Party[1]/cac:PartyName[1]/cbc:Name[1])) gt 0">An Invoice shall contain the Buyer name (BT-44).</assert>
              <assert id="BR-12" test="cac:LegalMonetaryTotal[1]/cbc:LineExtensionAmount[1] castable as xs:decimal">Sum of Invoice line net amount (BT-106) must be a valid decimal.</assert>
              <assert id="BR-13" test="cac:LegalMonetaryTotal[1]/cbc:TaxExclusiveAmount[1] castable as xs:decimal">Invoice total amount without VAT (BT-109) must be a valid decimal.</assert>
              <assert id="BR-14" test="cac:LegalMonetaryTotal[1]/cbc:TaxInclusiveAmount[1] castable as xs:decimal">Invoice total amount with VAT (BT-112) must be a valid decimal.</assert>
              <assert id="BR-15" test="cac:LegalMonetaryTotal[1]/cbc:PayableAmount[1] castable as xs:decimal">Amount due for payment (BT-115) must be a valid decimal.</assert>
              <assert id="BR-16" test="count(cac:InvoiceLine | cac:CreditNoteLine) ge 1">An Invoice shall have at least one Invoice line (BG-25).</assert>
              <assert id="BR-CO-15-SCH" test="not(cac:LegalMonetaryTotal[1]/cbc:TaxInclusiveAmount[1] castable as xs:decimal and cac:LegalMonetaryTotal[1]/cbc:TaxExclusiveAmount[1] castable as xs:decimal and cac:TaxTotal[1]/cbc:TaxAmount[1] castable as xs:decimal) or (round-half-to-even(xs:decimal(cac:LegalMonetaryTotal[1]/cbc:TaxExclusiveAmount[1]) + xs:decimal(cac:TaxTotal[1]/cbc:TaxAmount[1]), 2) eq round-half-to-even(xs:decimal(cac:LegalMonetaryTotal[1]/cbc:TaxInclusiveAmount[1]), 2))">Invoice total amount with VAT (BT-112) must equal total without VAT (BT-109) plus total VAT (BT-110).</assert>
            </rule>
            <rule context="cac:InvoiceLine | cac:CreditNoteLine">
              <assert id="BR-21" test="string-length(normalize-space(cbc:ID[1])) gt 0">Each Invoice line shall have an identifier (BT-126).</assert>
              <assert id="BR-22" test="(cbc:InvoicedQuantity | cbc:CreditedQuantity)[1] castable as xs:decimal">Each Invoice line shall have a numeric invoiced quantity (BT-129).</assert>
              <assert id="BR-24" test="cbc:LineExtensionAmount[1] castable as xs:decimal">Each Invoice line shall have a numeric net amount (BT-131).</assert>
            </rule>
            <rule context="cac:TaxTotal/cac:TaxSubtotal">
              <assert id="BR-CO-17-SCH" test="not(cbc:TaxableAmount[1] castable as xs:decimal and cbc:TaxAmount[1] castable as xs:decimal and cac:TaxCategory[1]/cbc:Percent[1] castable as xs:decimal) or (round-half-to-even(xs:decimal(cbc:TaxableAmount[1]) * xs:decimal(cac:TaxCategory[1]/cbc:Percent[1]) div 100, 2) eq round-half-to-even(xs:decimal(cbc:TaxAmount[1]), 2))">VAT category tax amount (BT-117) must equal taxable amount times rate divided by 100 rounded half-to-even to 2 decimals.</assert>
              <assert id="BR-Z-09-SCH" test="not(normalize-space(cac:TaxCategory[1]/cbc:ID[1]) eq 'Z' or normalize-space(cac:TaxCategory[1]/cbc:ID[1]) eq 'E') or (cbc:TaxAmount[1] castable as xs:decimal and xs:decimal(cbc:TaxAmount[1]) eq 0)">Zero-rated (Z) and exempt (E) VAT categories must have zero tax amount.</assert>
            </rule>
          </pattern>
          <pattern id="br-core-ubl-type">
            <rule context="inv:Invoice">
              <assert id="BR-04" test="string-length(normalize-space(cbc:InvoiceTypeCode[1])) gt 0">An Invoice shall have an Invoice type code (BT-3).</assert>
            </rule>
            <rule context="cn:CreditNote">
              <assert id="BR-04" test="string-length(normalize-space(cbc:CreditNoteTypeCode[1])) gt 0">A CreditNote shall have a CreditNote type code (BT-3).</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private const string PeppolBis3SchematronXml = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
          <ns prefix="inv" uri="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"/>
          <ns prefix="cn" uri="urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2"/>
          <ns prefix="cac" uri="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"/>
          <ns prefix="cbc" uri="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"/>
          <pattern id="peppol-bis-3">
            <rule context="inv:Invoice | cn:CreditNote">
              <assert id="PEPPOL-EN16931-R001" test="string-length(normalize-space(cbc:ProfileID[1])) gt 0">Business process (BT-23) must be provided.</assert>
              <assert id="PEPPOL-EN16931-R004" test="normalize-space(cbc:CustomizationID[1]) eq 'urn:cen.eu:en16931:2017#compliant#urn:fdc:peppol.eu:2017:poacc:billing:3.0'">Specification identifier must match Peppol BIS Billing 3.0.</assert>
              <assert id="PEPPOL-EN16931-R010" test="string-length(normalize-space(cac:AccountingCustomerParty[1]/cac:Party[1]/cbc:EndpointID[1])) gt 0">Buyer electronic address (BT-49) must be provided.</assert>
              <assert id="PEPPOL-EN16931-R020" test="string-length(normalize-space(cac:AccountingSupplierParty[1]/cac:Party[1]/cbc:EndpointID[1])) gt 0">Seller electronic address (BT-34) must be provided.</assert>
              <assert id="PEPPOL-EN16931-R003" test="string-length(normalize-space(cbc:BuyerReference[1])) gt 0 or string-length(normalize-space(cac:OrderReference[1]/cbc:ID[1])) gt 0">A buyer reference or purchase order reference must be provided.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private const string XRechnungSchematronXml = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
          <ns prefix="inv" uri="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"/>
          <ns prefix="cn" uri="urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2"/>
          <ns prefix="cac" uri="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"/>
          <ns prefix="cbc" uri="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"/>
          <pattern id="br-de-xrechnung">
            <rule context="inv:Invoice | cn:CreditNote">
              <assert id="BR-DE-1" test="count(cac:PaymentMeans) ge 1">An Invoice shall contain payment instructions (BG-16).</assert>
              <assert id="BR-DE-2" test="count(cac:AccountingSupplierParty[1]/cac:Party[1]/cac:Contact) ge 1">Seller contact information (BG-6) must be provided.</assert>
              <assert id="BR-DE-5" test="string-length(normalize-space(cac:AccountingSupplierParty[1]/cac:Party[1]/cac:Contact[1]/cbc:Name[1])) gt 0">Seller contact point (BT-41) must be provided.</assert>
              <assert id="BR-DE-6" test="string-length(normalize-space(cac:AccountingSupplierParty[1]/cac:Party[1]/cac:Contact[1]/cbc:Telephone[1])) gt 0">Seller contact telephone number (BT-42) must be provided.</assert>
              <assert id="BR-DE-7" test="string-length(normalize-space(cac:AccountingSupplierParty[1]/cac:Party[1]/cac:Contact[1]/cbc:ElectronicMail[1])) gt 0">Seller contact email address (BT-43) must be provided.</assert>
              <assert id="BR-DE-15" test="string-length(normalize-space(cbc:BuyerReference[1])) gt 0">Buyer reference / Leitweg-ID (BT-10) must be provided.</assert>
              <assert id="BR-DE-21" test="normalize-space(cbc:CustomizationID[1]) eq 'urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0' or normalize-space(cbc:CustomizationID[1]) eq 'urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0.2'">CustomizationID must identify XRechnung 3.0 or 3.0.2.</assert>
            </rule>
          </pattern>
          <pattern id="br-de-xrechnung-type">
            <rule context="inv:Invoice">
              <assert id="BR-DE-17" test="matches(normalize-space(cbc:InvoiceTypeCode[1]), '^(326|380|381|384|389|875|876|877)$')">Invoice type code must be allowed under XRechnung 3.0.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private const string FacturXSchematronXml = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
          <ns prefix="rsm" uri="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100"/>
          <ns prefix="ram" uri="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100"/>
          <ns prefix="udt" uri="urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100"/>
          <pattern id="br-facturx-cii">
            <rule context="rsm:CrossIndustryInvoice">
              <assert id="BR-01" test="string-length(normalize-space(rsm:ExchangedDocumentContext[1]/ram:GuidelineSpecifiedDocumentContextParameter[1]/ram:ID[1])) gt 0">Guideline specified document context ID (BT-24) is required.</assert>
              <assert id="BR-02" test="string-length(normalize-space(rsm:ExchangedDocument[1]/ram:ID[1])) gt 0">Document ID (BT-1) is required.</assert>
              <assert id="BR-04" test="string-length(normalize-space(rsm:ExchangedDocument[1]/ram:TypeCode[1])) gt 0">Document TypeCode (BT-3) is required.</assert>
              <assert id="BR-05" test="matches(normalize-space(rsm:SupplyChainTradeTransaction[1]/ram:ApplicableHeaderTradeSettlement[1]/ram:InvoiceCurrencyCode[1]), '^[A-Z]{3}$')">Invoice currency code (BT-5) must be an ISO 4217 3-letter code.</assert>
              <assert id="BR-16" test="count(rsm:SupplyChainTradeTransaction[1]/ram:IncludedSupplyChainTradeLineItem) ge 1">At least one trade line item (BG-25) is required.</assert>
              <assert id="BR-12" test="rsm:SupplyChainTradeTransaction[1]/ram:ApplicableHeaderTradeSettlement[1]/ram:SpecifiedTradeSettlementHeaderMonetarySummation[1]/ram:LineTotalAmount[1] castable as xs:decimal">LineTotalAmount (BT-106) must be a valid decimal.</assert>
              <assert id="BR-13" test="rsm:SupplyChainTradeTransaction[1]/ram:ApplicableHeaderTradeSettlement[1]/ram:SpecifiedTradeSettlementHeaderMonetarySummation[1]/ram:TaxBasisTotalAmount[1] castable as xs:decimal">TaxBasisTotalAmount (BT-109) must be a valid decimal.</assert>
              <assert id="BR-14" test="rsm:SupplyChainTradeTransaction[1]/ram:ApplicableHeaderTradeSettlement[1]/ram:SpecifiedTradeSettlementHeaderMonetarySummation[1]/ram:GrandTotalAmount[1] castable as xs:decimal">GrandTotalAmount (BT-112) must be a valid decimal.</assert>
              <assert id="BR-15" test="rsm:SupplyChainTradeTransaction[1]/ram:ApplicableHeaderTradeSettlement[1]/ram:SpecifiedTradeSettlementHeaderMonetarySummation[1]/ram:DuePayableAmount[1] castable as xs:decimal">DuePayableAmount (BT-115) must be a valid decimal.</assert>
              <assert id="BR-CO-14-CII-DEC" test="rsm:SupplyChainTradeTransaction[1]/ram:ApplicableHeaderTradeSettlement[1]/ram:SpecifiedTradeSettlementHeaderMonetarySummation[1]/ram:TaxTotalAmount[1] castable as xs:decimal">TaxTotalAmount (BT-110) must be a valid decimal.</assert>
              <assert id="BR-CO-15-CII" test="not(rsm:SupplyChainTradeTransaction[1]/ram:ApplicableHeaderTradeSettlement[1]/ram:SpecifiedTradeSettlementHeaderMonetarySummation[1]/ram:TaxBasisTotalAmount[1] castable as xs:decimal and rsm:SupplyChainTradeTransaction[1]/ram:ApplicableHeaderTradeSettlement[1]/ram:SpecifiedTradeSettlementHeaderMonetarySummation[1]/ram:TaxTotalAmount[1] castable as xs:decimal and rsm:SupplyChainTradeTransaction[1]/ram:ApplicableHeaderTradeSettlement[1]/ram:SpecifiedTradeSettlementHeaderMonetarySummation[1]/ram:GrandTotalAmount[1] castable as xs:decimal) or (round-half-to-even(xs:decimal(rsm:SupplyChainTradeTransaction[1]/ram:ApplicableHeaderTradeSettlement[1]/ram:SpecifiedTradeSettlementHeaderMonetarySummation[1]/ram:TaxBasisTotalAmount[1]) + xs:decimal(rsm:SupplyChainTradeTransaction[1]/ram:ApplicableHeaderTradeSettlement[1]/ram:SpecifiedTradeSettlementHeaderMonetarySummation[1]/ram:TaxTotalAmount[1]), 2) eq round-half-to-even(xs:decimal(rsm:SupplyChainTradeTransaction[1]/ram:ApplicableHeaderTradeSettlement[1]/ram:SpecifiedTradeSettlementHeaderMonetarySummation[1]/ram:GrandTotalAmount[1]), 2))">GrandTotalAmount (BT-112) must equal TaxBasisTotalAmount (BT-109) plus TaxTotalAmount (BT-110).</assert>
            </rule>
            <rule context="ram:IncludedSupplyChainTradeLineItem">
              <assert id="BR-24" test="ram:SpecifiedLineTradeSettlement[1]/ram:SpecifiedTradeSettlementLineMonetarySummation[1]/ram:LineTotalAmount[1] castable as xs:decimal">LineTotalAmount (BT-131) must be a valid decimal.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private static readonly Lazy<SchematronSchema> s_ublCore = new(() => Compile(UblCoreSchematronXml));
    private static readonly Lazy<SchematronSchema> s_peppol = new(() => Compile(PeppolBis3SchematronXml));
    private static readonly Lazy<SchematronSchema> s_xrechnung = new(() => Compile(XRechnungSchematronXml));
    private static readonly Lazy<SchematronSchema> s_facturX = new(() => Compile(FacturXSchematronXml));

    internal static SchematronSchema UblCore => s_ublCore.Value;
    internal static SchematronSchema PeppolBis3 => s_peppol.Value;
    internal static SchematronSchema XRechnung => s_xrechnung.Value;
    internal static SchematronSchema FacturX => s_facturX.Value;

    internal static SchematronSchema GetUblCore(XmlXPath2Options? options) =>
        options is null ? s_ublCore.Value : Compile(UblCoreSchematronXml, options);

    internal static SchematronSchema GetPeppolBis3(XmlXPath2Options? options) =>
        options is null ? s_peppol.Value : Compile(PeppolBis3SchematronXml, options);

    internal static SchematronSchema GetXRechnung(XmlXPath2Options? options) =>
        options is null ? s_xrechnung.Value : Compile(XRechnungSchematronXml, options);

    internal static SchematronSchema GetFacturX(XmlXPath2Options? options) =>
        options is null ? s_facturX.Value : Compile(FacturXSchematronXml, options);

    internal static SchematronSchema Compile(string xml, XmlXPath2Options? xpath2Options = null) =>
        SchematronSchema.Compile(xml, new SchematronCompilationOptions().UseXPath2(xpath2Options));
}
