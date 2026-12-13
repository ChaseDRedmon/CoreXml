namespace System.Text.Xml.Healthcare.Contracts.Fhir;

/// <summary>
/// FHIR R4 and Sequoia Directory canonical URLs for synthetic data.
/// The Directory evidence records the precise guide versions and tested constraints.
/// </summary>
public static class FhirNamespaces
{
    public const string Fhir = "http://hl7.org/fhir";
    public const string Xhtml = "http://www.w3.org/1999/xhtml";
    public const string FhirXmlMediaType = "application/fhir+xml";
    public const string ConnectionType = "http://terminology.hl7.org/CodeSystem/endpoint-connection-type";
    public const string DataAbsentReason = Fhir + "/StructureDefinition/data-absent-reason";

    private const string Structure = "https://sequoiaproject.org/fhir/sphd/StructureDefinition/";
    private const string Codes = "https://sequoiaproject.org/fhir/sphd/CodeSystem/";
    public const string UsNpi = "http://hl7.org/fhir/sid/us-npi";
    public const string SequoiaOrgType = Codes + "OrganizationType";
    public const string SequoiaVersionExt = Structure + "Version";
    public const string SequoiaManagingOrgExt = Structure + "org-managing-org";
    public const string SequoiaDomainsExt = Structure + "Domains";
    public const string SequoiaUseCasesExt = Structure + "UseCases";
    public const string SequoiaTransactionExt = Structure + "Transaction";
    public const string SequoiaPurposesOfUseExt = Structure + "PurposesOfUse";
    public const string SequoiaLocationExt = Structure + "OrgLocation";
    public const string SequoiaOrgProfile = Structure + "SequoiaOrganization";
    public const string SequoiaEndpointProfile = Structure + "SequoiaEndpoint";
    public const string SequoiaIdentifierCode = Codes + "SequoiaIdentifierCodes";
    public const string SequoiaDomainCode = Codes + "Domains";
    public const string SequoiaTransactionCode = Codes + "TransactionCodes";
    public const string SequoiaConnectionType = Codes + "EndpointConnectionType";
    public const string SequoiaPurposeCode = Codes + "RCE-Purpose";
    public const string SequoiaUseCaseCode = Codes + "EndpointUseCaseCodes";
}
