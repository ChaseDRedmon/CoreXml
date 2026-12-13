using System.Text.Xml.Healthcare.Contracts.Carequality;

namespace System.Text.Xml.Healthcare.Contracts.Tefca;

/// <summary>
/// Synthetic, unsigned XUA headers for the XCPD test messages. These values
/// illustrate the XML only. They carry no identity, trust or authorization.
/// </summary>
public static class TefcaXuaFixtures
{
    public const string ExchangePurposeOid = "2.16.840.1.113883.3.7204.1.5.2.1";
    private const string Instant = "2026-12-01T12:00:00Z";
    private const string Expires = "2026-12-01T12:05:00Z";
    private const string Audience = "https://responder.example.invalid/tefca/iti55";
    private const string Xspa = "urn:oasis:names:tc:xspa:1.0:subject:";
    private const string Format = "urn:oasis:names:tc:SAML:2.0:attrname-format:uri";

    /// <summary>Use the single synthetic local identifier in the initiating gateway's query.</summary>
    public static WsseSecurityHeader Create(XcpdRequest query, string exchangePurpose = "T-TREAT", bool holderOfKey = false)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.ControlActProcess?.QueryByParameter?.ParameterList?.LivingSubjectIds is not
            [{ Value: { Extension: { Length: > 0 } id, Root: { Length: > 0 } authority } }])
            throw new ArgumentException("Expected one synthetic XCPD patient identifier.", nameof(query));

        string display = exchangePurpose switch
        {
            "T-TREAT" or "T-TRTMNT" => "Treatment",
            "T-PYMNT" => "Payment",
            "T-HCO" => "Health Care Operations",
            "T-PH" => "Public Health",
            "T-IAS" => "Individual Access Services",
            "T-GOVDTRM" => "Government Benefits Determination",
            _ => throw new ArgumentOutOfRangeException(nameof(exchangePurpose)),
        };
        bool individual = string.Equals(exchangePurpose, "T-IAS", StringComparison.Ordinal);
        List<SamlAttributeEntry> claims =
        [
            Text(Xspa + "subject-id", individual ? "Alex Example" : "Synthetic Clinician"),
            Text(Xspa + "organization", "Synthetic Initiating Clinic"),
            Text(Xspa + "organization-id", "Organization/clinic-0001"),
            Text("urn:ihe:iti:xca:2010:homeCommunityId", "urn:oid:" + XcpdFixtures.Initiator),
            Text("urn:oasis:names:tc:xacml:2.0:resource:resource-id", $"{id}^^^&{authority}&ISO"),
            new()
            {
                Name = "urn:oasis:names:tc:xacml:2.0:subject:role",
                NameFormat = Format,
                AttributeValues = [new()
                {
                    Role = new()
                    {
                        ExplicitType = new("CE", CarequalityNamespaces.Hl7V3),
                        Code = individual ? "PATIENT" : "CLINICIAN",
                        CodeSystem = XcpdFixtures.Initiator + ".41",
                        CodeSystemName = "Synthetic roles",
                        DisplayName = individual ? "Patient" : "Clinician",
                    },
                }],
            },
            new()
            {
                Name = Xspa + "purposeofuse",
                NameFormat = Format,
                AttributeValues = [new()
                {
                    PurposeOfUse = new()
                    {
                        ExplicitType = new("CE", CarequalityNamespaces.Hl7V3),
                        Code = exchangePurpose,
                        CodeSystem = ExchangePurposeOid,
                        CodeSystemName = "TEFCA Exchange Purposes",
                        DisplayName = display,
                    },
                }],
            },
        ];
        if (!individual) claims.Add(Text(Xspa + "npi", CarequalitySyntheticFixtures.SyntheticNpi));

        return new()
        {
            Timestamp = new() { Id = "TS-TEFCA-0001", Created = Instant, Expires = Expires },
            Assertion = new()
            {
                Id = "_tefca-synthetic-assertion-0001",
                IssueInstant = Instant,
                Issuer = new() { Value = "https://issuer.example.invalid/saml" },
                Subject = new()
                {
                    NameId = new()
                    {
                        Format = "urn:oasis:names:tc:SAML:1.1:nameid-format:emailAddress",
                        Value = individual ? "alex@example.invalid" : "clinician@example.invalid",
                    },
                    SubjectConfirmation = new()
                    {
                        Method = holderOfKey
                            ? "urn:oasis:names:tc:SAML:2.0:cm:holder-of-key"
                            : "urn:oasis:names:tc:SAML:2.0:cm:bearer",
                        SubjectConfirmationData = new()
                        {
                            Recipient = Audience,
                            NotOnOrAfter = Expires,
                            KeyInfo = holderOfKey ? new() { KeyName = "synthetic-holder-01" } : null,
                        },
                    },
                },
                Conditions = new()
                {
                    NotBefore = Instant,
                    NotOnOrAfter = Expires,
                    AudienceRestriction = new() { Audiences = [Audience] },
                },
                AuthnStatement = new()
                {
                    AuthnInstant = "2026-12-01T11:59:30Z",
                    SubjectLocality = new() { Address = "192.0.2.10", DnsName = "client.example.invalid" },
                    AuthnContext = new(),
                },
                AttributeStatements = [new() { Attributes = claims }],
            },
        };
    }

    private static SamlAttributeEntry Text(string name, string value) => new()
    {
        Name = name,
        NameFormat = Format,
        AttributeValues = [new() { StringValue = value }],
    };
}
