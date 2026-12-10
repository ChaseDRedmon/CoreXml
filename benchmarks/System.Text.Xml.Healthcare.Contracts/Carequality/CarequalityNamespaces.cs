namespace System.Text.Xml.Healthcare.Contracts.Carequality;

/// <summary>
/// Standard XML namespace URIs for Carequality XUA / SAML 2.0 security headers,
/// WS-Security, XML Digital Signature, and C-CDA R2.1 ClinicalDocument XML.
/// </summary>
public static class CarequalityNamespaces
{
    public const string Wsse = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    public const string Wsu = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
    public const string Saml2 = "urn:oasis:names:tc:SAML:2.0:assertion";
    public const string XmlDsig = "http://www.w3.org/2000/09/xmldsig#";
    public const string Hl7V3 = "urn:hl7-org:v3";
}
