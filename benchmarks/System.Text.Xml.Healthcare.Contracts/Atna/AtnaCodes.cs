namespace System.Text.Xml.Healthcare.Contracts.Atna;

/// <summary>
/// Normative DICOM PS3.15 Annex A.5.1, RFC 3881, and IHE ITI-20 coded values and detail-type constants.
/// </summary>
public static class AtnaCodes
{
    // DICOM EventID codes (codeSystemName="DCM")
    public const string EventQuery = "110112";
    public const string EventExport = "110106";
    public const string EventImport = "110107";
    public const string EventSecurityAlert = "110113";
    public const string EventUserAuthentication = "110114";

    // IHE Transaction EventTypeCode values (codeSystemName="IHE Transactions")
    public const string Iti55 = "ITI-55";
    public const string Iti38 = "ITI-38";
    public const string Iti39 = "ITI-39";
    public const string Iti80 = "ITI-80";
    public const string Iti40 = "ITI-40";

    // ActiveParticipant RoleIDCode values (codeSystemName="DCM")
    public const string RoleApplication = "110150";
    public const string RoleApplicationLauncher = "110151";
    public const string RoleDestination = "110152";
    public const string RoleSource = "110153";

    // EventActionCode values
    public const string ActionCreate = "C";
    public const string ActionRead = "R";
    public const string ActionUpdate = "U";
    public const string ActionDelete = "D";
    public const string ActionExecute = "E";

    // EventOutcomeIndicator values
    public const string OutcomeSuccess = "0";
    public const string OutcomeMinorFailure = "4";
    public const string OutcomeSeriousFailure = "8";
    public const string OutcomeMajorFailure = "12";

    // NetworkAccessPointTypeCode values
    public const string NetworkMachineName = "1";
    public const string NetworkIpAddress = "2";
    public const string NetworkTelephoneNumber = "3";
    public const string NetworkUri = "5";

    // ParticipantObjectTypeCode values
    public const string ObjectTypePerson = "1";
    public const string ObjectTypeSystemObject = "2";
    public const string ObjectTypeOrganization = "3";
    public const string ObjectTypeOther = "4";

    // ParticipantObjectTypeCodeRole values
    public const string ObjectRolePatient = "1";
    public const string ObjectRoleReport = "3";
    public const string ObjectRoleJob = "20";
    public const string ObjectRoleQuery = "24";

    // ParticipantObjectIDTypeCode values
    public const string IdTypePatientNumber = "2";
    public const string IdTypeReportNumber = "9";
    public const string IdTypeUri = "12";
    public const string IdTypeSubmissionSet = "urn:uuid:a54d6aa5-d40d-43f9-88c5-b4633d873bdd";

    // ParticipantObjectDetail/@type constants
    public const string DetailHomeCommunityId = "ihe:homeCommunityID";
    public const string DetailQueryEncoding = "QueryEncoding";
    public const string DetailRepositoryUniqueId = "Repository Unique Id";
    public const string DetailTransferSyntax = "TransferSyntax";

    // AuditSourceTypeCode values (RFC-3881)
    public const string SourceTypeApplicationServer = "4";

    public static AtnaCodedValue Dcm(string code, string originalText) => new()
    {
        CsdCode = code,
        CodeSystemName = AtnaNamespaces.DicomCodeSystemName,
        OriginalText = originalText,
    };

    public static AtnaCodedValue IheTransaction(string code, string originalText) => new()
    {
        CsdCode = code,
        CodeSystemName = AtnaNamespaces.IheTransactionsCodeSystemName,
        OriginalText = originalText,
    };

    public static AtnaCodedValue Rfc3881(string code, string originalText) => new()
    {
        CsdCode = code,
        CodeSystemName = AtnaNamespaces.Rfc3881CodeSystemName,
        OriginalText = originalText,
    };

    public static AtnaCodedValue XdsMetadata(string code, string originalText) => new()
    {
        CsdCode = code,
        CodeSystemName = AtnaNamespaces.IheXdsMetadataCodeSystemName,
        OriginalText = originalText,
    };

    public static AtnaRfc3881CodedValue Legacy(string code, string codeSystemName, string displayName) => new()
    {
        Code = code,
        CodeSystemName = codeSystemName,
        DisplayName = displayName,
    };
}
