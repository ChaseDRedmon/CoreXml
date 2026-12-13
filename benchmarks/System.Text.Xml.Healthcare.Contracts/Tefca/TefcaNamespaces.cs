namespace System.Text.Xml.Healthcare.Contracts.Tefca;

/// <summary>
/// Standard XML namespace URIs for TEFCA / QHIN IHE ITI-55 (XCPD), ITI-38 (XCA Query),
/// ITI-39 (XCA Retrieve), and ITI-80 (XCDR Provide) transactions.
/// </summary>
public static class TefcaNamespaces
{
    public const string Hl7V3 = "urn:hl7-org:v3";
    public const string EbXmlQuery = "urn:oasis:names:tc:ebxml-regrep:xsd:query:3.0";
    public const string EbXmlRim = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0";
    public const string EbXmlRs = "urn:oasis:names:tc:ebxml-regrep:xsd:rs:3.0";
    public const string EbXmlLcm = "urn:oasis:names:tc:ebxml-regrep:xsd:lcm:3.0";
    public const string XdsB = "urn:ihe:iti:xds-b:2007";
    public const string Xdr = "urn:ihe:iti:xdr:2014";

    public const string Iti55Action = "urn:hl7-org:v3:PRPA_IN201305UV02:CrossGatewayPatientDiscovery";
    public const string Iti55ReplyAction = "urn:hl7-org:v3:PRPA_IN201306UV02:CrossGatewayPatientDiscovery";
    public const string Iti55DeferredRequest = "urn:hl7-org:v3:PRPA_IN201305UV02:Deferred:CrossGatewayPatientDiscovery";
    public const string Iti55DeferredResponse = "urn:hl7-org:v3:PRPA_IN201306UV02:Deferred:CrossGatewayPatientDiscovery";
    public const string Iti55Accept = "urn:hl7-org:v3:MCCI_IN000002UV01";
    public const string Iti38Action = "urn:ihe:iti:2007:CrossGatewayQuery";
    public const string Iti38ReplyAction = "urn:ihe:iti:2007:CrossGatewayQueryResponse";
    public const string Iti39Action = "urn:ihe:iti:2007:CrossGatewayRetrieve";
    public const string Iti39ReplyAction = "urn:ihe:iti:2007:CrossGatewayRetrieveResponse";
    public const string Iti80Action = "urn:ihe:iti:2015:CrossGatewayDocumentProvide";
    public const string Iti80ReplyAction = "urn:ihe:iti:2015:CrossGatewayDocumentProvideResponse";
}
