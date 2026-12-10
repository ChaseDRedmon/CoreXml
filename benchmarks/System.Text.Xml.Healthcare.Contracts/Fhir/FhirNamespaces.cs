namespace System.Text.Xml.Healthcare.Contracts.Fhir;

/// <summary>
/// Standard FHIR R4 XML namespace, media type, and Sequoia Project Healthcare Directory
/// profile/extension URLs (clean-room benchmark constants).
/// </summary>
public static class FhirNamespaces
{
    public const string Fhir = "http://hl7.org/fhir";
    public const string FhirXmlMediaType = "application/fhir+xml";
    public const string SequoiaDomainsExt = "https://sequoiaproject.org/fhir/sphd/StructureDefinition/Domains";
    public const string SequoiaUseCasesExt = "https://sequoiaproject.org/fhir/sphd/StructureDefinition/UseCases";
    public const string SequoiaTransactionExt = "https://sequoiaproject.org/fhir/sphd/StructureDefinition/Transaction";
    public const string SequoiaOrgProfile = "https://sequoiaproject.org/fhir/sphd/StructureDefinition/SequoiaOrganization";
    public const string SequoiaEndpointProfile = "https://sequoiaproject.org/fhir/sphd/StructureDefinition/SequoiaEndpoint";
}
