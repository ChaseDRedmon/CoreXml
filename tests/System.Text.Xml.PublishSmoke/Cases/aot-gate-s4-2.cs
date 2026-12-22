using System.Text;
using System.Text.Xml.EInvoicing;
using System.Text.Xml.LegalDocML;
using System.Text.Xml.Niem;
using System.Text.Xml.Packaging.Zip;
using System.Text.Xml.TaxFiling;

namespace SystemTextXml.PublishSmoke;

internal static partial class AotGateProgram
{
    private static void VerifyS4_2GovLegalTax()
    {
        // 1. System.Text.Xml.EInvoicing (Peppol BIS 3.0 + XRechnung 3.0.2 + Schematron xpath2)
        string peppolXml = $"""
            <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                     xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                     xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
              <cbc:CustomizationID>{EInvoicingConstants.PeppolBis3CustomizationId}</cbc:CustomizationID>
              <cbc:ProfileID>{EInvoicingConstants.PeppolBis3ProfileId}</cbc:ProfileID>
              <cbc:ID>AOT-INV-1</cbc:ID>
              <cbc:IssueDate>2026-03-15</cbc:IssueDate>
              <cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode>
              <cbc:DocumentCurrencyCode>EUR</cbc:DocumentCurrencyCode>
              <cbc:BuyerReference>04011000-12345-03</cbc:BuyerReference>
              <cac:AccountingSupplierParty><cac:Party><cbc:EndpointID schemeID="9930">DE1</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>Seller</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingSupplierParty>
              <cac:AccountingCustomerParty><cac:Party><cbc:EndpointID schemeID="9930">DE2</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>Buyer</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingCustomerParty>
              <cac:TaxTotal><cbc:TaxAmount currencyID="EUR">19.00</cbc:TaxAmount><cac:TaxSubtotal><cbc:TaxableAmount currencyID="EUR">100.00</cbc:TaxableAmount><cbc:TaxAmount currencyID="EUR">19.00</cbc:TaxAmount><cac:TaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>19</cbc:Percent><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:TaxCategory></cac:TaxSubtotal></cac:TaxTotal>
              <cac:LegalMonetaryTotal><cbc:LineExtensionAmount currencyID="EUR">100.00</cbc:LineExtensionAmount><cbc:TaxExclusiveAmount currencyID="EUR">100.00</cbc:TaxExclusiveAmount><cbc:TaxInclusiveAmount currencyID="EUR">119.00</cbc:TaxInclusiveAmount><cbc:PayableAmount currencyID="EUR">119.00</cbc:PayableAmount></cac:LegalMonetaryTotal>
              <cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:InvoicedQuantity unitCode="EA">1</cbc:InvoicedQuantity><cbc:LineExtensionAmount currencyID="EUR">100.00</cbc:LineExtensionAmount><cac:Item><cbc:Name>Svc</cbc:Name><cac:ClassifiedTaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>19</cbc:Percent><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:ClassifiedTaxCategory></cac:Item></cac:InvoiceLine>
            </Invoice>
            """;
        EInvoicingValidationResult invOk = PeppolBis3Profile.Validate(peppolXml);
        Require(invOk.IsValid && !invOk.Truncated && invOk.PayableAmount == 119.00m, "EInvoicing Peppol BIS 3.0 AOT validation failed");

        // 2. System.Text.Xml.TaxFiling (CRS v3.0 valid + v2.0 rejected + SAF-T 2.0 streaming)
        const string crsV3 = "<CRS_OECD xmlns=\"urn:oecd:ties:crs:v3\" version=\"3.0\"><MessageSpec><TransmittingCountry>DE</TransmittingCountry><ReceivingCountry>FR</ReceivingCountry><MessageType>CRS</MessageType><MessageRefId>R1</MessageRefId><MessageTypeIndic>CRS701</MessageTypeIndic><ReportingPeriod>2025-12-31</ReportingPeriod></MessageSpec><CrsBody><ReportingGroup><AccountReport><DocSpec><DocTypeIndic>OECD1</DocTypeIndic><DocRefId>D1</DocRefId></DocSpec><AccountBalance currCode=\"EUR\">25.50</AccountBalance></AccountReport></ReportingGroup></CrsBody></CRS_OECD>";
        TaxFilingValidationResult crsOk = CrsV3Validator.Validate(crsV3);
        Require(crsOk.IsValid && !crsOk.Truncated && crsOk.ControlTotal == 25.50m, "TaxFiling CRS v3.0 AOT validation failed");
        Require(!CrsV3Validator.Validate("<CRS_OECD xmlns=\"urn:oecd:ties:crs:v2\" version=\"2.0\"/>").IsValid, "TaxFiling CRS v2.0 rejection failed");

        // 3. System.Text.Xml.LegalDocML (FRBR URI + Akoma Ntoso + minimal-diff redlining)
        FrbrUri uri = FrbrUri.Parse("/akn/us/act/2025-01-01/1/eng@2026-01-01.xml");
        Require(uri.Level == FrbrLevel.Manifestation && string.Equals(uri.ToWorkUri().FormatUri(), "/akn/us/act/2025-01-01/1", StringComparison.Ordinal), "LegalDocML FrbrUri AOT check failed");
        const string akn = "<akomaNtoso xmlns=\"http://docs.oasis-open.org/legaldocml/ns/akn/3.0\"><act><meta><identification><FRBRWork><FRBRuri value=\"/akn/us/act/2025-01-01/1\"/></FRBRWork></identification></meta><body><section eId=\"sec_1\"><content><p eId=\"p_1\">Old</p></content></section></body></act></akomaNtoso>";
        Require(AkomaNtosoDocument.Parse(akn).IsValid, "LegalDocML parse failed under AOT");
        string redlined = AkomaNtosoRedliner.ApplyAmendmentsToString(akn, [new AkomaNtosoAmendmentEdit("p_1", "c1", TemporalAmendmentKind.Substitution, "Old", "New")]);
        Require(redlined.Contains("<ins eId=\"c1_ins\">New</ins>", StringComparison.Ordinal), "LegalDocML redline failed under AOT");

        // 4. System.Text.Xml.Niem (offline IEPD ZIP + CTAS 6.0)
        const string catXml = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><uri name=\"http://example.invalid/t.xsd\" uri=\"xsd/t.xsd\"/></catalog>";
        const string tXsd = "<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" xmlns:ct=\"https://docs.oasis-open.org/niemopen/ns/specification/conformanceTargets/6.0/\" targetNamespace=\"http://example.invalid/t/\" ct:conformanceTargets=\"https://docs.oasis-open.org/niemopen/ns/specification/NDR/6.0/#ExtensionSchemaDocument\" elementFormDefault=\"qualified\"><xs:complexType name=\"ItemType\"><xs:sequence><xs:element name=\"Id\" type=\"xs:string\"/></xs:sequence></xs:complexType></xs:schema>";
        const string eXsd = "<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" xmlns:ct=\"https://docs.oasis-open.org/niemopen/ns/specification/conformanceTargets/6.0/\" xmlns:t=\"http://example.invalid/t/\" targetNamespace=\"http://example.invalid/e/\" ct:conformanceTargets=\"https://docs.oasis-open.org/niemopen/ns/specification/NDR/6.0/#ExtensionSchemaDocument\" elementFormDefault=\"qualified\"><xs:import namespace=\"http://example.invalid/t/\" schemaLocation=\"http://example.invalid/t.xsd\"/><xs:element name=\"Item\" type=\"t:ItemType\"/></xs:schema>";
        using var zipMs = new MemoryStream();
        using (XmlZipPackageWriter zw = XmlZipPackageWriter.Create(zipMs, leaveOpen: true))
        {
            zw.AddEntry("xml-catalog.xml", Encoding.UTF8.GetBytes(catXml));
            zw.AddEntry("xsd/t.xsd", Encoding.UTF8.GetBytes(tXsd));
            zw.AddEntry("xsd/e.xsd", Encoding.UTF8.GetBytes(eXsd));
            zw.Finish();
        }

        zipMs.Position = 0;
        NiemIepdPackage pkg = NiemIepdReader.ReadFromZip(zipMs);
        Require(pkg.ValidateAllSchemas(NiemVersion.Niem60).IsValid, "NIEM CTAS 6.0 AOT validation failed");
        Require(pkg.ValidateInstance("xsd/e.xsd", "<Item xmlns=\"http://example.invalid/e/\"><Id xmlns=\"http://example.invalid/t/\">1</Id></Item>"u8).IsValid, "NIEM offline XSD instance validation failed under AOT");

        Console.WriteLine("  OK S4.2 (EInvoicing + TaxFiling + LegalDocML + Niem)");
    }
}
