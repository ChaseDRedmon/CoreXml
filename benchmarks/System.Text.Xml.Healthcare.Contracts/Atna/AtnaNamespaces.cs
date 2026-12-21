namespace System.Text.Xml.Healthcare.Contracts.Atna;

/// <summary>
/// Standard code system identifiers, transaction names, and RFC references for IHE ITI-20 (ATNA)
/// audit messages (DICOM PS3.15 Annex A.5.1 and legacy RFC 3881).
/// </summary>
public static class AtnaNamespaces
{
    public const string DicomCodeSystemName = "DCM";
    public const string IheTransactionsCodeSystemName = "IHE Transactions";
    public const string Rfc3881CodeSystemName = "RFC-3881";
    public const string IheXdsMetadataCodeSystemName = "IHE XDS Metadata";

    public const string SamlHomeCommunityIdUri = "urn:ihe:iti:xca:2010:homeCommunityId";
    public const string NhinHomeCommunityIdUri = "urn:nhin:names:saml:homeCommunityId";
    public const string XspaSubjectIdUri = "urn:oasis:names:tc:xspa:1.0:subject:subject-id";
    public const string XspaOrganizationUri = "urn:oasis:names:tc:xspa:1.0:subject:organization";
    public const string XspaOrganizationIdUri = "urn:oasis:names:tc:xspa:1.0:subject:organization-id";
    public const string XspaPurposeOfUseUri = "urn:oasis:names:tc:xspa:1.0:subject:purposeofuse";
    public const string XacmlSubjectRoleUri = "urn:oasis:names:tc:xacml:2.0:subject:role";
    public const string XacmlResourceIdUri = "urn:oasis:names:tc:xacml:2.0:resource:resource-id";

    public const string Rfc5424MsgId = "IHE+RFC-3881";
}
