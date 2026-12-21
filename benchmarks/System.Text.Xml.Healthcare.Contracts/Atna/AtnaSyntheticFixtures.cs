using System.Globalization;
using System.Text;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;

namespace System.Text.Xml.Healthcare.Contracts.Atna;

/// <summary>Gateway direction for deterministic IHE ITI-20 (ATNA) audit message construction.</summary>
public enum AtnaGatewayRole
{
    InitiatingGateway = 0,
    RespondingGateway = 1,
}

/// <summary>
/// CoreWCF-free input record describing a SOAP/XUA/WS-Security validation failure so
/// <see cref="AtnaSyntheticFixtures.CreateSecurityAlertAudit"/> emits a privacy-safe
/// DICOM <c>110113</c> Security Alert without coupling <c>Healthcare.Contracts</c> to CoreWCF.
/// </summary>
public sealed record AtnaSecurityAlertInput(
    string Stage,
    string FailureKind,
    string? FailureCode,
    string EndpointPath,
    string? ReplayKeyHashSha256 = null,
    string? SignerThumbprintSha256 = null,
    DateTimeOffset? TimestampUtc = null);

/// <summary>
/// Deterministic builders for 100% synthetic IHE ITI-20 (ATNA) audit records covering
/// ITI-55, ITI-38, ITI-39, ITI-80, ITI-40 (XUA SAML 2.0), Security Alert (DCM 110113),
/// and legacy RFC 3881 wire compatibility. Zero real PHI/PII.
/// </summary>
public static class AtnaSyntheticFixtures
{
    public const string DefaultEventDateTime = "2026-04-01T12:00:00.000Z";
    public const string SyntheticPatientId = "SYNTH-PAT-0001^^^&2.16.840.1.113883.3.99999.10&ISO";
    public const string SyntheticInitiatingEndpoint = "https://init-gw.example.invalid/ihe";
    public const string SyntheticRespondingEndpoint = "https://resp-gw.example.invalid/ihe";
    public const string SyntheticAuditSourceId = "SYNTH-IHE-GW-01";
    public const string SyntheticEnterpriseSiteId = "SYNTH-SITE-01";

    public static AtnaAuditMessage CreateIti55Audit(
        AtnaGatewayRole role,
        SamlAssertion? xuaAssertion = null,
        byte[]? queryPayloadUtf8 = null,
        string eventDateTime = DefaultEventDateTime)
    {
        byte[] queryBytes = queryPayloadUtf8 ?? XmlSerializer.SerializeToUtf8Bytes(
            TefcaSyntheticFixtures.CreateIti55Request(),
            TefcaXmlContext.Default);

        (List<AtnaActiveParticipant> participants, List<AtnaCodedValue> purposes) =
            BuildGatewayParticipants(role, xuaAssertion, out string homeCommunityId);

        return new AtnaAuditMessage
        {
            EventIdentification = new AtnaEventIdentification
            {
                EventActionCode = AtnaCodes.ActionExecute,
                EventDateTime = eventDateTime,
                EventOutcomeIndicator = AtnaCodes.OutcomeSuccess,
                EventId = AtnaCodes.Dcm(AtnaCodes.EventQuery, "Query"),
                EventTypeCodes = [AtnaCodes.IheTransaction(AtnaCodes.Iti55, "Cross Gateway Patient Discovery")],
                PurposeOfUse = purposes.Count > 0 ? purposes : null,
            },
            ActiveParticipants = participants,
            AuditSourceIdentifications = [CreateDefaultAuditSource()],
            ParticipantObjectIdentifications =
            [
                CreatePatientParticipant(SyntheticPatientId),
                new AtnaParticipantObjectIdentification
                {
                    ParticipantObjectId = "QRY-ITI55-0001",
                    ParticipantObjectTypeCode = AtnaCodes.ObjectTypeSystemObject,
                    ParticipantObjectTypeCodeRole = AtnaCodes.ObjectRoleQuery,
                    ParticipantObjectIdTypeCode = AtnaCodes.IheTransaction(AtnaCodes.Iti55, "Cross Gateway Patient Discovery"),
                    ParticipantObjectQuery = queryBytes,
                    ParticipantObjectDetails =
                    [
                        AtnaParticipantObjectDetail.CreateFromUtf8(AtnaCodes.DetailHomeCommunityId, homeCommunityId),
                    ],
                },
            ],
        };
    }

    public static AtnaAuditMessage CreateIti38Audit(
        AtnaGatewayRole role,
        SamlAssertion? xuaAssertion = null,
        byte[]? queryPayloadUtf8 = null,
        string eventDateTime = DefaultEventDateTime)
    {
        byte[] queryBytes = queryPayloadUtf8 ?? XmlSerializer.SerializeToUtf8Bytes(
            TefcaSyntheticFixtures.CreateIti38Request(),
            TefcaXmlContext.Default);

        (List<AtnaActiveParticipant> participants, List<AtnaCodedValue> purposes) =
            BuildGatewayParticipants(role, xuaAssertion, out string homeCommunityId);

        return new AtnaAuditMessage
        {
            EventIdentification = new AtnaEventIdentification
            {
                EventActionCode = AtnaCodes.ActionExecute,
                EventDateTime = eventDateTime,
                EventOutcomeIndicator = AtnaCodes.OutcomeSuccess,
                EventId = AtnaCodes.Dcm(AtnaCodes.EventQuery, "Query"),
                EventTypeCodes = [AtnaCodes.IheTransaction(AtnaCodes.Iti38, "Cross Gateway Query")],
                PurposeOfUse = purposes.Count > 0 ? purposes : null,
            },
            ActiveParticipants = participants,
            AuditSourceIdentifications = [CreateDefaultAuditSource()],
            ParticipantObjectIdentifications =
            [
                CreatePatientParticipant(SyntheticPatientId),
                new AtnaParticipantObjectIdentification
                {
                    ParticipantObjectId = "urn:uuid:14d4debf-8f97-4251-9a74-a90016b0af0d",
                    ParticipantObjectTypeCode = AtnaCodes.ObjectTypeSystemObject,
                    ParticipantObjectTypeCodeRole = AtnaCodes.ObjectRoleQuery,
                    ParticipantObjectIdTypeCode = AtnaCodes.IheTransaction(AtnaCodes.Iti38, "Cross Gateway Query"),
                    ParticipantObjectQuery = queryBytes,
                    ParticipantObjectDetails =
                    [
                        AtnaParticipantObjectDetail.CreateFromUtf8(AtnaCodes.DetailQueryEncoding, "UTF-8"),
                        AtnaParticipantObjectDetail.CreateFromUtf8(AtnaCodes.DetailHomeCommunityId, homeCommunityId),
                    ],
                },
            ],
        };
    }

    public static AtnaAuditMessage CreateIti39Audit(
        AtnaGatewayRole role,
        int documentCount = 1,
        SamlAssertion? xuaAssertion = null,
        string eventDateTime = DefaultEventDateTime)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(documentCount);

        bool initiating = role == AtnaGatewayRole.InitiatingGateway;
        (List<AtnaActiveParticipant> participants, List<AtnaCodedValue> purposes) =
            BuildGatewayParticipants(role, xuaAssertion, out string homeCommunityId);

        var objects = new List<AtnaParticipantObjectIdentification>(documentCount + 1)
        {
            CreatePatientParticipant(SyntheticPatientId),
        };

        for (int i = 1; i <= documentCount; i++)
        {
            string docId = string.Create(CultureInfo.InvariantCulture, $"2.16.840.1.113883.3.99999.20.100.{i}");
            objects.Add(new AtnaParticipantObjectIdentification
            {
                ParticipantObjectId = docId,
                ParticipantObjectTypeCode = AtnaCodes.ObjectTypeSystemObject,
                ParticipantObjectTypeCodeRole = AtnaCodes.ObjectRoleReport,
                ParticipantObjectIdTypeCode = AtnaCodes.Rfc3881(AtnaCodes.IdTypeReportNumber, "Report Number"),
                ParticipantObjectDetails =
                [
                    AtnaParticipantObjectDetail.CreateFromUtf8(AtnaCodes.DetailRepositoryUniqueId, TefcaSyntheticFixtures.SyntheticRepositoryOid),
                    AtnaParticipantObjectDetail.CreateFromUtf8(AtnaCodes.DetailHomeCommunityId, homeCommunityId),
                ],
            });
        }

        return new AtnaAuditMessage
        {
            EventIdentification = new AtnaEventIdentification
            {
                EventActionCode = initiating ? AtnaCodes.ActionCreate : AtnaCodes.ActionRead,
                EventDateTime = eventDateTime,
                EventOutcomeIndicator = AtnaCodes.OutcomeSuccess,
                EventId = initiating
                    ? AtnaCodes.Dcm(AtnaCodes.EventImport, "Import")
                    : AtnaCodes.Dcm(AtnaCodes.EventExport, "Export"),
                EventTypeCodes = [AtnaCodes.IheTransaction(AtnaCodes.Iti39, "Cross Gateway Retrieve")],
                PurposeOfUse = purposes.Count > 0 ? purposes : null,
            },
            ActiveParticipants = participants,
            AuditSourceIdentifications = [CreateDefaultAuditSource()],
            ParticipantObjectIdentifications = objects,
        };
    }

    public static AtnaAuditMessage CreateIti80Audit(
        AtnaGatewayRole role,
        SamlAssertion? xuaAssertion = null,
        string submissionSetId = "2.16.840.1.113883.3.99999.30.1",
        string eventDateTime = DefaultEventDateTime)
    {
        bool initiating = role == AtnaGatewayRole.InitiatingGateway;
        (List<AtnaActiveParticipant> participants, List<AtnaCodedValue> purposes) =
            BuildGatewayParticipants(role, xuaAssertion, out string homeCommunityId);

        return new AtnaAuditMessage
        {
            EventIdentification = new AtnaEventIdentification
            {
                EventActionCode = initiating ? AtnaCodes.ActionRead : AtnaCodes.ActionCreate,
                EventDateTime = eventDateTime,
                EventOutcomeIndicator = AtnaCodes.OutcomeSuccess,
                EventId = initiating
                    ? AtnaCodes.Dcm(AtnaCodes.EventExport, "Export")
                    : AtnaCodes.Dcm(AtnaCodes.EventImport, "Import"),
                EventTypeCodes = [AtnaCodes.IheTransaction(AtnaCodes.Iti80, "Cross-Gateway Document Provide")],
                PurposeOfUse = purposes.Count > 0 ? purposes : null,
            },
            ActiveParticipants = participants,
            AuditSourceIdentifications = [CreateDefaultAuditSource()],
            ParticipantObjectIdentifications =
            [
                CreatePatientParticipant(SyntheticPatientId),
                new AtnaParticipantObjectIdentification
                {
                    ParticipantObjectId = submissionSetId,
                    ParticipantObjectTypeCode = AtnaCodes.ObjectTypeSystemObject,
                    ParticipantObjectTypeCodeRole = AtnaCodes.ObjectRoleJob,
                    ParticipantObjectIdTypeCode = AtnaCodes.XdsMetadata(AtnaCodes.IdTypeSubmissionSet, "submission set classificationNode"),
                    ParticipantObjectDetails =
                    [
                        AtnaParticipantObjectDetail.CreateFromUtf8(AtnaCodes.DetailHomeCommunityId, homeCommunityId),
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// Maps IHE ITI-40 (XUA SAML 2.0) assertion claims onto an ATNA human requestor
    /// <see cref="AtnaActiveParticipant"/> and extracted <c>PurposeOfUse</c> codes.
    /// </summary>
    public static AtnaActiveParticipant MapXuaParticipant(
        SamlAssertion assertion,
        out List<AtnaCodedValue> purposesOfUse,
        out string? homeCommunityId)
    {
        ArgumentNullException.ThrowIfNull(assertion);

        purposesOfUse = [];
        homeCommunityId = null;

        string? subjectDisplay = null;
        string? organizationId = null;
        var roles = new List<AtnaCodedValue>();

        if (assertion.AttributeStatements is not null)
        {
            foreach (SamlAttributeStatement statement in assertion.AttributeStatements)
            {
                if (statement.Attributes is null)
                    continue;

                foreach (SamlAttributeEntry attr in statement.Attributes)
                {
                    if (attr.AttributeValues is null)
                        continue;

                    foreach (SamlAttributeValue val in attr.AttributeValues)
                    {
                        if (string.Equals(attr.Name, AtnaNamespaces.XspaSubjectIdUri, StringComparison.Ordinal) &&
                            !string.IsNullOrWhiteSpace(val.StringValue))
                        {
                            subjectDisplay ??= val.StringValue;
                        }
                        else if (string.Equals(attr.Name, AtnaNamespaces.XspaOrganizationIdUri, StringComparison.Ordinal) &&
                            !string.IsNullOrWhiteSpace(val.StringValue))
                        {
                            organizationId ??= val.StringValue;
                        }
                        else if ((string.Equals(attr.Name, AtnaNamespaces.SamlHomeCommunityIdUri, StringComparison.Ordinal) ||
                                  string.Equals(attr.Name, AtnaNamespaces.NhinHomeCommunityIdUri, StringComparison.Ordinal)) &&
                            !string.IsNullOrWhiteSpace(val.StringValue))
                        {
                            homeCommunityId ??= val.StringValue;
                        }
                        else if (string.Equals(attr.Name, AtnaNamespaces.XacmlSubjectRoleUri, StringComparison.Ordinal) &&
                            val.Role is { } role)
                        {
                            roles.Add(new AtnaCodedValue
                            {
                                CsdCode = role.Code,
                                CodeSystem = role.CodeSystem,
                                CodeSystemName = role.CodeSystemName,
                                OriginalText = role.DisplayName,
                            });
                        }
                        else if (string.Equals(attr.Name, AtnaNamespaces.XspaPurposeOfUseUri, StringComparison.Ordinal) &&
                            val.PurposeOfUse is { } pou)
                        {
                            purposesOfUse.Add(new AtnaCodedValue
                            {
                                CsdCode = pou.Code,
                                CodeSystem = pou.CodeSystem,
                                CodeSystemName = pou.CodeSystemName,
                                OriginalText = pou.DisplayName,
                            });
                        }
                    }
                }
            }
        }

        string nameId = assertion.Subject?.NameId?.Value ?? "synthetic-unknown";
        string issuer = assertion.Issuer?.Value ?? "urn:example:issuer";
        string display = subjectDisplay ?? nameId;
        string userId = string.Create(CultureInfo.InvariantCulture, $"{display}<{nameId}@{issuer}>");

        return new AtnaActiveParticipant
        {
            UserId = userId,
            AlternativeUserId = organizationId ?? homeCommunityId,
            UserName = subjectDisplay,
            UserIsRequestor = true,
            RoleIdCodes = roles.Count > 0 ? roles : null,
        };
    }

    /// <summary>
    /// Creates a privacy-safe DICOM <c>110113</c> Security Alert record from a SOAP/XUA/WS-Security
    /// validation failure. Emits only constant stage/code descriptions and optional SHA-256 hashes —
    /// never raw assertions, tokens, headers, or PHI.
    /// </summary>
    public static AtnaAuditMessage CreateSecurityAlertAudit(AtnaSecurityAlertInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        string safeStage = SanitizeCodeToken(input.Stage, "validation");
        string safeKind = SanitizeCodeToken(input.FailureKind, "AuthenticationFailed");
        string safeCode = SanitizeCodeToken(input.FailureCode, "STX_SEC_REJECTED");

        string outcome = safeKind switch
        {
            "InvalidInput" or "LimitExceeded" or "ConcurrencyLimitExceeded" => AtnaCodes.OutcomeMinorFailure,
            "UntrustedSigner" or "AuthenticationFailed" => AtnaCodes.OutcomeSeriousFailure,
            "ProfileMismatch" or "AmbiguousTarget" or "TargetNotFound" or "UnsupportedAlgorithm" or "UnsupportedProvider" => AtnaCodes.OutcomeMajorFailure,
            _ => AtnaCodes.OutcomeSeriousFailure,
        };

        string ts = (input.TimestampUtc ?? DateTimeOffset.Parse(DefaultEventDateTime, CultureInfo.InvariantCulture))
            .ToUniversalTime()
            .ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        var details = new List<AtnaParticipantObjectDetail>();
        if (!string.IsNullOrWhiteSpace(input.ReplayKeyHashSha256))
            details.Add(AtnaParticipantObjectDetail.CreateFromUtf8("ReplayKeyHashSha256", SanitizeCodeToken(input.ReplayKeyHashSha256, "redacted")));
        if (!string.IsNullOrWhiteSpace(input.SignerThumbprintSha256))
            details.Add(AtnaParticipantObjectDetail.CreateFromUtf8("SignerThumbprintSha256", SanitizeCodeToken(input.SignerThumbprintSha256, "redacted")));

        return new AtnaAuditMessage
        {
            EventIdentification = new AtnaEventIdentification
            {
                EventActionCode = AtnaCodes.ActionExecute,
                EventDateTime = ts,
                EventOutcomeIndicator = outcome,
                EventId = AtnaCodes.Dcm(AtnaCodes.EventSecurityAlert, "Security Alert"),
                EventTypeCodes = [AtnaCodes.IheTransaction(AtnaCodes.Iti40, "Provide X-User Assertion")],
                EventOutcomeDescription = $"SOAP security validation rejected ({safeStage}/{safeKind}/{safeCode})",
            },
            ActiveParticipants =
            [
                new AtnaActiveParticipant
                {
                    UserId = SyntheticAuditSourceId,
                    UserIsRequestor = false,
                    NetworkAccessPointId = "gateway.example.invalid",
                    NetworkAccessPointTypeCode = AtnaCodes.NetworkMachineName,
                    RoleIdCodes = [AtnaCodes.Dcm(AtnaCodes.RoleApplication, "Application")],
                },
            ],
            AuditSourceIdentifications = [CreateDefaultAuditSource()],
            ParticipantObjectIdentifications =
            [
                new AtnaParticipantObjectIdentification
                {
                    ParticipantObjectId = SanitizeEndpointPath(input.EndpointPath),
                    ParticipantObjectTypeCode = AtnaCodes.ObjectTypeSystemObject,
                    ParticipantObjectIdTypeCode = AtnaCodes.Rfc3881(AtnaCodes.IdTypeUri, "URI"),
                    ParticipantObjectDetails = details.Count > 0 ? details : null,
                },
            ],
        };
    }

    public static AtnaRfc3881AuditMessage CreateRfc3881Iti38Audit(
        byte[]? queryPayloadUtf8 = null,
        string eventDateTime = DefaultEventDateTime)
    {
        byte[] queryBytes = queryPayloadUtf8 ?? Encoding.UTF8.GetBytes("<AdhocQueryRequest id=\"QRY-RFC3881-0001\"/>");
        return new AtnaRfc3881AuditMessage
        {
            EventIdentification = new AtnaRfc3881EventIdentification
            {
                EventActionCode = AtnaCodes.ActionExecute,
                EventDateTime = eventDateTime,
                EventOutcomeIndicator = AtnaCodes.OutcomeSuccess,
                EventId = AtnaCodes.Legacy(AtnaCodes.EventQuery, AtnaNamespaces.DicomCodeSystemName, "Query"),
                EventTypeCodes = [AtnaCodes.Legacy(AtnaCodes.Iti38, AtnaNamespaces.IheTransactionsCodeSystemName, "Cross Gateway Query")],
            },
            ActiveParticipants =
            [
                new AtnaRfc3881ActiveParticipant
                {
                    UserId = SyntheticInitiatingEndpoint,
                    UserIsRequestor = true,
                    NetworkAccessPointId = "192.0.2.10",
                    NetworkAccessPointTypeCode = AtnaCodes.NetworkIpAddress,
                    RoleIdCodes = [AtnaCodes.Legacy(AtnaCodes.RoleSource, AtnaNamespaces.DicomCodeSystemName, "Source Role ID")],
                },
                new AtnaRfc3881ActiveParticipant
                {
                    UserId = SyntheticRespondingEndpoint,
                    UserIsRequestor = false,
                    NetworkAccessPointId = "192.0.2.20",
                    NetworkAccessPointTypeCode = AtnaCodes.NetworkIpAddress,
                    RoleIdCodes = [AtnaCodes.Legacy(AtnaCodes.RoleDestination, AtnaNamespaces.DicomCodeSystemName, "Destination Role ID")],
                },
            ],
            AuditSourceIdentifications =
            [
                new AtnaRfc3881AuditSourceIdentification
                {
                    AuditEnterpriseSiteId = SyntheticEnterpriseSiteId,
                    AuditSourceId = SyntheticAuditSourceId,
                    AuditSourceTypeCodes = [AtnaCodes.Legacy(AtnaCodes.SourceTypeApplicationServer, AtnaNamespaces.Rfc3881CodeSystemName, "Application Server Process")],
                },
            ],
            ParticipantObjectIdentifications =
            [
                new AtnaRfc3881ParticipantObjectIdentification
                {
                    ParticipantObjectId = "urn:uuid:14d4debf-8f97-4251-9a74-a90016b0af0d",
                    ParticipantObjectTypeCode = AtnaCodes.ObjectTypeSystemObject,
                    ParticipantObjectTypeCodeRole = AtnaCodes.ObjectRoleQuery,
                    ParticipantObjectIdTypeCode = AtnaCodes.Legacy(AtnaCodes.Iti38, AtnaNamespaces.IheTransactionsCodeSystemName, "Cross Gateway Query"),
                    ParticipantObjectQuery = queryBytes,
                    ParticipantObjectDetails =
                    [
                        AtnaParticipantObjectDetail.CreateFromUtf8(AtnaCodes.DetailQueryEncoding, "UTF-8"),
                        AtnaParticipantObjectDetail.CreateFromUtf8(AtnaCodes.DetailHomeCommunityId, TefcaSyntheticFixtures.SyntheticResponderCommunityOid),
                    ],
                },
            ],
        };
    }

    private static (List<AtnaActiveParticipant> Participants, List<AtnaCodedValue> Purposes) BuildGatewayParticipants(
        AtnaGatewayRole role,
        SamlAssertion? xuaAssertion,
        out string homeCommunityId)
    {
        bool initiating = role == AtnaGatewayRole.InitiatingGateway;
        var list = new List<AtnaActiveParticipant>(3)
        {
            new AtnaActiveParticipant
            {
                UserId = SyntheticInitiatingEndpoint,
                AlternativeUserId = "1001",
                UserIsRequestor = initiating,
                NetworkAccessPointId = "192.0.2.10",
                NetworkAccessPointTypeCode = AtnaCodes.NetworkIpAddress,
                RoleIdCodes = [AtnaCodes.Dcm(AtnaCodes.RoleSource, "Source Role ID")],
            },
            new AtnaActiveParticipant
            {
                UserId = SyntheticRespondingEndpoint,
                AlternativeUserId = "2002",
                UserIsRequestor = !initiating,
                NetworkAccessPointId = "192.0.2.20",
                NetworkAccessPointTypeCode = AtnaCodes.NetworkIpAddress,
                RoleIdCodes = [AtnaCodes.Dcm(AtnaCodes.RoleDestination, "Destination Role ID")],
            },
        };

        List<AtnaCodedValue> purposes;
        if (xuaAssertion is not null)
        {
            AtnaActiveParticipant human = MapXuaParticipant(xuaAssertion, out purposes, out string? mappedHcid);
            list.Add(human);
            homeCommunityId = mappedHcid ?? TefcaSyntheticFixtures.SyntheticResponderCommunityOid;
        }
        else
        {
            purposes = [];
            list.Add(new AtnaActiveParticipant
            {
                UserId = "synth-clinician@example.invalid",
                UserName = "Dr. Synthetic Test",
                UserIsRequestor = true,
            });
            homeCommunityId = TefcaSyntheticFixtures.SyntheticResponderCommunityOid;
        }

        return (list, purposes);
    }

    private static AtnaAuditSourceIdentification CreateDefaultAuditSource() => new()
    {
        AuditEnterpriseSiteId = SyntheticEnterpriseSiteId,
        AuditSourceId = SyntheticAuditSourceId,
        AuditSourceTypeCodes = [AtnaCodes.Rfc3881(AtnaCodes.SourceTypeApplicationServer, "Application Server Process")],
    };

    private static AtnaParticipantObjectIdentification CreatePatientParticipant(string patientId) => new()
    {
        ParticipantObjectId = patientId,
        ParticipantObjectTypeCode = AtnaCodes.ObjectTypePerson,
        ParticipantObjectTypeCodeRole = AtnaCodes.ObjectRolePatient,
        ParticipantObjectIdTypeCode = AtnaCodes.Rfc3881(AtnaCodes.IdTypePatientNumber, "Patient Number"),
    };

    private static string SanitizeCodeToken(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        Span<char> buf = value.Length <= 64 ? stackalloc char[value.Length] : new char[64];
        int w = 0;
        for (int i = 0; i < value.Length && w < buf.Length; i++)
        {
            char c = value[i];
            if (char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')
                buf[w++] = c;
        }
        return w > 0 ? new string(buf[..w]) : fallback;
    }

    private static string SanitizeEndpointPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "/";
        int q = path.IndexOfAny(['?', '#']);
        string trimmed = q >= 0 ? path[..q] : path;
        Span<char> clean = trimmed.Length <= 256 ? stackalloc char[trimmed.Length] : new char[trimmed.Length];
        int w = 0;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c >= 0x20 && c != 0x7F)
                clean[w++] = c;
        }
        string result = w > 0 ? new string(clean[..w]) : "/";
        return result.StartsWith('/') ? result : "/" + result;
    }
}
