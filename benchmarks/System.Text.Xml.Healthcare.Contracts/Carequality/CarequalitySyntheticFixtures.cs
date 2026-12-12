using System.Globalization;
using System.Text.Xml.Healthcare.Contracts.Tefca;

namespace System.Text.Xml.Healthcare.Contracts.Carequality;

/// <summary>
/// Deterministic generator of 100% synthetic Carequality XUA / SAML 2.0 headers, QBDX messages,
/// and C-CDA R2.1 <c>ClinicalDocument</c> payloads (zero PHI, strictly fictitious OIDs under
/// <c>2.16.840.1.113883.3.99998.*</c> and fake NPI <c>0000000000</c>).
/// </summary>
public static class CarequalitySyntheticFixtures
{
    public const string SyntheticCommunityOid = "urn:oid:2.16.840.1.113883.3.99998.1";
    public const string SyntheticResponderOid = "urn:oid:2.16.840.1.113883.3.99998.2";
    public const string SyntheticRepositoryOid = "2.16.840.1.113883.3.99998.20";
    public const string SyntheticNpi = "0000000000";

    public static WsseSecurityHeader CreateXuaSecurityHeader(string purposeOfUseCode = "TREATMENT") => new()
    {
        Timestamp = new WsuTimestamp
        {
            Id = "TS-SYNTH-0001",
            Created = "2026-04-01T12:00:00Z",
            Expires = "2026-04-01T12:05:00Z",
        },
        Assertion = new SamlAssertion
        {
            Id = "_synthetic-saml-assertion-0001",
            IssueInstant = "2026-04-01T12:00:00Z",
            Version = "2.0",
            Issuer = new SamlFormattedValue
            {
                Format = "urn:oasis:names:tc:SAML:1.1:nameid-format:X509SubjectName",
                Value = "CN=Synthetic Carequality Gateway, O=Synthetic Health Network, C=US",
            },
            Signature = new XmlDsigSignature
            {
                SignedInfo = new XmlDsigSignedInfo
                {
                    CanonicalizationMethod = new XmlDsigAlgorithm { Algorithm = "http://www.w3.org/2001/10/xml-exc-c14n#" },
                    SignatureMethod = new XmlDsigAlgorithm { Algorithm = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256" },
                    Reference = new XmlDsigReference
                    {
                        Uri = "#_synthetic-saml-assertion-0001",
                        DigestMethod = new XmlDsigAlgorithm { Algorithm = "http://www.w3.org/2001/04/xmlenc#sha256" },
                        DigestValue = "47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU=",
                    },
                },
                SignatureValue = "U1lOVEhFVElDLUNBUkVRVUFMSVRZLVNBTUwtU0lHTkFUVVJFLVBMQUNFSE9MREVSLTAwMDE=",
                KeyInfo = new XmlDsigKeyInfo
                {
                    X509Data = new XmlDsigX509Data
                    {
                        X509SubjectName = "CN=Synthetic Carequality Gateway, O=Synthetic Health Network, C=US",
                        X509Certificate = "U1lOVEhFVElDLVg1MDktQ0VSVElGSUNBVEUtUExBQ0VIT0xERVI=",
                    },
                },
            },
            Subject = new SamlSubject
            {
                NameId = new SamlFormattedValue
                {
                    Format = "urn:oasis:names:tc:SAML:1.1:nameid-format:emailAddress",
                    Value = "synthetic.clinician@example.invalid",
                },
                SubjectConfirmation = new SamlSubjectConfirmation
                {
                    Method = "urn:oasis:names:tc:SAML:2.0:cm:holder-of-key",
                },
            },
            Conditions = new SamlConditions
            {
                NotBefore = "2026-04-01T11:55:00Z",
                NotOnOrAfter = "2026-04-01T12:15:00Z",
                AudienceRestriction = new SamlAudienceRestriction
                {
                    Audiences = ["https://responder.example.invalid/carequality/qbdx"],
                },
            },
            AuthnStatement = new SamlAuthnStatement
            {
                AuthnInstant = "2026-04-01T11:59:30Z",
                SessionIndex = "SYNTH-SESSION-0001",
                AuthnContext = new SamlAuthnContext
                {
                    AuthnContextClassRef = "urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport",
                },
            },
            AttributeStatements =
            [
                new SamlAttributeStatement
                {
                    Attributes =
                    [
                        CreateStringAttr("urn:oasis:names:tc:xspa:1.0:subject:subject-id", "Synthetic Clinician MD"),
                        CreateStringAttr("urn:oasis:names:tc:xspa:1.0:subject:organization", "Synthetic Carequality Clinic"),
                        CreateStringAttr("urn:oasis:names:tc:xspa:1.0:subject:organization-id", SyntheticCommunityOid),
                        CreateStringAttr("urn:nhin:names:saml:homeCommunityId", SyntheticCommunityOid),
                        CreateStringAttr("urn:oasis:names:tc:xspa:2.0:subject:npi", SyntheticNpi),
                        new SamlAttributeEntry
                        {
                            Name = "urn:oasis:names:tc:xacml:2.0:subject:role",
                            NameFormat = "urn:oasis:names:tc:SAML:2.0:attrname-format:uri",
                            AttributeValues =
                            [
                                new SamlAttributeValue
                                {
                                    Role = new SamlHl7CodedElement
                                    {
                                        ExplicitType = new("CE", CarequalityNamespaces.Hl7V3),
                                        Code = "307969004",
                                        CodeSystem = "2.16.840.1.113883.6.96",
                                        CodeSystemName = "SNOMED_CT",
                                        DisplayName = "Public health officer",
                                    },
                                },
                            ],
                        },
                        new SamlAttributeEntry
                        {
                            Name = "urn:oasis:names:tc:xspa:1.0:subject:purposeofuse",
                            NameFormat = "urn:oasis:names:tc:SAML:2.0:attrname-format:uri",
                            AttributeValues =
                            [
                                new SamlAttributeValue
                                {
                                    PurposeOfUse = new SamlHl7CodedElement
                                    {
                                        ExplicitType = new("CE", CarequalityNamespaces.Hl7V3),
                                        Code = purposeOfUseCode,
                                        CodeSystem = "2.16.840.1.113883.3.18.7.1",
                                        CodeSystemName = "nhin-purpose",
                                        DisplayName = purposeOfUseCode switch
                                        {
                                            "TREATMENT" => "Treatment",
                                            "PAYMENT" => "Payment",
                                            _ => null,
                                        },
                                    },
                                },
                            ],
                        },
                    ],
                },
            ],
        },
    };

    /// <summary>
    /// Creates a deterministic synthetic C-CDA R2.1 <c>ClinicalDocument</c> scaled by section entry count:
    /// <list type="bullet">
    ///   <item><c>entriesPerSection = 10</c> (~30 KB small CCD)</item>
    ///   <item><c>entriesPerSection = 92</c> (~250 KB medium CCD)</item>
    ///   <item><c>entriesPerSection = 580</c> (~1.5 MiB large clinical history CCD)</item>
    /// </list>
    /// </summary>
    public static CcdaClinicalDocument CreateCcdaDocument(int entriesPerSection)
    {
        var sections = new List<CcdaSectionComponent>(5)
        {
            CreateAllergiesSection(entriesPerSection),
            CreateMedicationsSection(entriesPerSection),
            CreateProblemsSection(entriesPerSection),
            CreateResultsSection(entriesPerSection),
            CreateEncountersSection(entriesPerSection),
        };

        return new CcdaClinicalDocument
        {
            RealmCode = new Hl7CodeElement { Code = "US" },
            TypeId = new Hl7Identifier { Root = "2.16.840.1.113883.1.3", Extension = "POCD_HD000040" },
            TemplateIds =
            [
                new Hl7Identifier { Root = "2.16.840.1.113883.10.20.22.1.1", Extension = "2015-08-01" },
                new Hl7Identifier { Root = "2.16.840.1.113883.10.20.22.1.2", Extension = "2015-08-01" },
            ],
            Id = new Hl7Identifier { Root = "2.16.840.1.113883.3.99998.30", Extension = string.Create(CultureInfo.InvariantCulture, $"CCDA-SYNTH-{entriesPerSection:D4}") },
            Code = new Hl7CodeElement { Code = "34133-9", CodeSystem = "2.16.840.1.113883.6.1", DisplayName = "Summarization of Episode Note" },
            Title = "Synthetic Carequality C-CDA R2.1 Continuity of Care Document (Zero PHI)",
            EffectiveTime = new Hl7ValueElement { Value = "20260401120000-0500" },
            ConfidentialityCode = new Hl7CodeElement { Code = "N", CodeSystem = "2.16.840.1.113883.5.25", DisplayName = "Normal" },
            LanguageCode = new Hl7CodeElement { Code = "en-US" },
            SetId = new Hl7Identifier { Root = "2.16.840.1.113883.3.99998.31", Extension = "SET-0001" },
            VersionNumber = new Hl7ValueElement { Value = "1" },
            RecordTarget = new CcdaRecordTarget
            {
                PatientRole = new CcdaPatientRole
                {
                    Ids = [new Hl7Identifier { Root = "2.16.840.1.113883.3.99998.10", Extension = "SYNTH-CQ-PAT-0001" }],
                    Address = new Hl7PostalAddress
                    {
                        Use = "HP",
                        StreetAddressLines = ["200 Synthetic Boulevard"],
                        City = "Testville",
                        State = "XX",
                        PostalCode = "00002",
                        Country = "US",
                    },
                    Telecoms = [new Hl7Telecom { Use = "HP", Value = "tel:+1-555-019-0001" }],
                    Patient = new CcdaPatient
                    {
                        Name = new Hl7PersonName { Use = "L", Family = "SYNTHETICPATIENT", Given = ["ALICE", "TEST"] },
                        AdministrativeGenderCode = new Hl7CodeElement { Code = "F", CodeSystem = "2.16.840.1.113883.5.1", DisplayName = "Female" },
                        BirthTime = new Hl7ValueElement { Value = "19820515" },
                        MaritalStatusCode = new Hl7CodeElement { Code = "M", CodeSystem = "2.16.840.1.113883.5.2", DisplayName = "Married" },
                        RaceCode = new Hl7CodeElement { Code = "2106-3", CodeSystem = "2.16.840.1.113883.6.238", DisplayName = "Synthetic Race Code" },
                        EthnicGroupCode = new Hl7CodeElement { Code = "2186-5", CodeSystem = "2.16.840.1.113883.6.238", DisplayName = "Synthetic Ethnicity Code" },
                    },
                },
            },
            Author = new CcdaAuthor
            {
                Time = new Hl7ValueElement { Value = "20260401120000-0500" },
                AssignedAuthor = new CcdaAssignedAuthor
                {
                    Id = new Hl7Identifier { Root = "2.16.840.1.113883.4.6", Extension = SyntheticNpi },
                    Code = new Hl7CodeElement { Code = "207Q00000X", CodeSystem = "2.16.840.1.113883.6.101", DisplayName = "Family Medicine" },
                    AssignedPerson = new CcdaAssignedPerson
                    {
                        Name = new Hl7PersonName { Family = "SYNTHETICDOC", Given = ["BOB"] },
                    },
                    RepresentedOrganization = new Hl7RepresentedOrganization
                    {
                        Id = new Hl7Identifier { Root = "2.16.840.1.113883.3.99998.1" },
                        Name = "Synthetic Carequality Clinic",
                    },
                },
            },
            Custodian = new CcdaCustodian
            {
                AssignedCustodian = new CcdaAssignedCustodian
                {
                    RepresentedCustodianOrganization = new Hl7RepresentedOrganization
                    {
                        Id = new Hl7Identifier { Root = "2.16.840.1.113883.3.99998.2" },
                        Name = "Synthetic Carequality Health Exchange",
                    },
                },
            },
            Component = new CcdaDocumentComponent
            {
                StructuredBody = new CcdaStructuredBody { Components = sections },
            },
        };
    }

    public static Iti39RetrieveDocumentSetResponse CreateQbdxIti39ResponseWithCcda(int entriesPerSection)
    {
        CcdaClinicalDocument ccda = CreateCcdaDocument(entriesPerSection);
        byte[] ccdaBytes = XmlSerializer.SerializeToUtf8Bytes(ccda, CarequalityXmlContext.Default);
        return new Iti39RetrieveDocumentSetResponse
        {
            RegistryResponse = new EbXmlRegistryResponse
            {
                Status = "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success",
            },
            DocumentResponses =
            [
                new Iti39DocumentResponse
                {
                    HomeCommunityId = SyntheticResponderOid,
                    RepositoryUniqueId = SyntheticRepositoryOid,
                    DocumentUniqueId = string.Create(CultureInfo.InvariantCulture, $"{SyntheticRepositoryOid}.ccda.{entriesPerSection}"),
                    MimeType = "text/xml",
                    Document = ccdaBytes,
                },
            ],
        };
    }

    private static SamlAttributeEntry CreateStringAttr(string name, string value) => new()
    {
        Name = name,
        NameFormat = "urn:oasis:names:tc:SAML:2.0:attrname-format:uri",
        AttributeValues = [new SamlAttributeValue { StringValue = value }],
    };

    private static CcdaSectionComponent CreateAllergiesSection(int count)
    {
        var entries = new List<CcdaEntry>(count);
        var paragraphs = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            paragraphs.Add(string.Create(CultureInfo.InvariantCulture, $"Synthetic Allergy #{i + 1}: Benign Test Substance {i + 1} (Mild)"));
            entries.Add(new CcdaEntry
            {
                Observation = new CcdaObservation
                {
                    TemplateIds = [new Hl7Identifier { Root = "2.16.840.1.113883.10.20.22.4.7", Extension = "2014-06-09" }],
                    Id = new Hl7Identifier { Root = "2.16.840.1.113883.3.99998.40", Extension = string.Create(CultureInfo.InvariantCulture, $"ALG-{i + 1:D5}") },
                    Code = new Hl7CodeElement { Code = "ASSERTION", CodeSystem = "2.16.840.1.113883.5.4" },
                    StatusCode = new Hl7CodeElement { Code = "completed" },
                    EffectiveTime = new Hl7ValueElement { Value = string.Create(CultureInfo.InvariantCulture, $"2025{(i % 12) + 1:D2}{(i % 28) + 1:D2}") },
                    Value = new CcdaObservationValue
                    {
                        Code = "419199007",
                        CodeSystem = "2.16.840.1.113883.6.96",
                        DisplayName = string.Create(CultureInfo.InvariantCulture, $"Synthetic Substance Allergy #{i + 1}"),
                    },
                },
            });
        }
        return WrapSection("2.16.840.1.113883.10.20.22.2.6.1", "48765-2", "Allergies and Adverse Reactions", paragraphs, entries);
    }

    private static CcdaSectionComponent CreateMedicationsSection(int count)
    {
        var entries = new List<CcdaEntry>(count);
        var paragraphs = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            paragraphs.Add(string.Create(CultureInfo.InvariantCulture, $"Synthetic Medication #{i + 1}: Test Compound {i + 1} 10 mg Oral Tablet"));
            entries.Add(new CcdaEntry
            {
                SubstanceAdministration = new CcdaSubstanceAdministration
                {
                    TemplateIds = [new Hl7Identifier { Root = "2.16.840.1.113883.10.20.22.4.16", Extension = "2014-06-09" }],
                    Id = new Hl7Identifier { Root = "2.16.840.1.113883.3.99998.41", Extension = string.Create(CultureInfo.InvariantCulture, $"MED-{i + 1:D5}") },
                    StatusCode = new Hl7CodeElement { Code = "active" },
                    EffectiveTime = new Hl7ValueElement { Value = string.Create(CultureInfo.InvariantCulture, $"2025{(i % 12) + 1:D2}{(i % 28) + 1:D2}") },
                    DoseQuantity = new CcdaQuantity { Value = "10", Unit = "mg" },
                    Consumable = new CcdaConsumable
                    {
                        ManufacturedProduct = new CcdaManufacturedProduct
                        {
                            ManufacturedMaterial = new CcdaManufacturedMaterial
                            {
                                Code = new Hl7CodeElement
                                {
                                    Code = string.Create(CultureInfo.InvariantCulture, $"{100000 + i}"),
                                    CodeSystem = "2.16.840.1.113883.6.88",
                                    DisplayName = string.Create(CultureInfo.InvariantCulture, $"Synthetic Oral Tablet #{i + 1}"),
                                },
                            },
                        },
                    },
                },
            });
        }
        return WrapSection("2.16.840.1.113883.10.20.22.2.1.1", "10160-0", "Medications", paragraphs, entries);
    }

    private static CcdaSectionComponent CreateProblemsSection(int count)
    {
        var entries = new List<CcdaEntry>(count);
        var paragraphs = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            paragraphs.Add(string.Create(CultureInfo.InvariantCulture, $"Synthetic Problem #{i + 1}: Synthetic Condition {i + 1} (Active)"));
            entries.Add(new CcdaEntry
            {
                Observation = new CcdaObservation
                {
                    TemplateIds = [new Hl7Identifier { Root = "2.16.840.1.113883.10.20.22.4.4", Extension = "2015-08-01" }],
                    Id = new Hl7Identifier { Root = "2.16.840.1.113883.3.99998.42", Extension = string.Create(CultureInfo.InvariantCulture, $"PRB-{i + 1:D5}") },
                    Code = new Hl7CodeElement { Code = "55607006", CodeSystem = "2.16.840.1.113883.6.96", DisplayName = "Problem" },
                    StatusCode = new Hl7CodeElement { Code = "completed" },
                    EffectiveTime = new Hl7ValueElement { Value = string.Create(CultureInfo.InvariantCulture, $"2024{(i % 12) + 1:D2}{(i % 28) + 1:D2}") },
                    Value = new CcdaObservationValue
                    {
                        Code = string.Create(CultureInfo.InvariantCulture, $"Z00.{i % 9}"),
                        CodeSystem = "2.16.840.1.113883.6.90",
                        DisplayName = string.Create(CultureInfo.InvariantCulture, $"Synthetic Finding #{i + 1}"),
                    },
                },
            });
        }
        return WrapSection("2.16.840.1.113883.10.20.22.2.5.1", "11450-4", "Problem List", paragraphs, entries);
    }

    private static CcdaSectionComponent CreateResultsSection(int count)
    {
        var entries = new List<CcdaEntry>(count);
        var paragraphs = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            string val = (70 + (i % 50)).ToString(CultureInfo.InvariantCulture);
            paragraphs.Add(string.Create(CultureInfo.InvariantCulture, $"Synthetic Lab Result #{i + 1}: Test Analyte {val} mg/dL"));
            entries.Add(new CcdaEntry
            {
                Observation = new CcdaObservation
                {
                    TemplateIds = [new Hl7Identifier { Root = "2.16.840.1.113883.10.20.22.4.2", Extension = "2015-08-01" }],
                    Id = new Hl7Identifier { Root = "2.16.840.1.113883.3.99998.43", Extension = string.Create(CultureInfo.InvariantCulture, $"LAB-{i + 1:D5}") },
                    Code = new Hl7CodeElement { Code = "2345-7", CodeSystem = "2.16.840.1.113883.6.1", DisplayName = "Synthetic Analyte" },
                    StatusCode = new Hl7CodeElement { Code = "completed" },
                    EffectiveTime = new Hl7ValueElement { Value = string.Create(CultureInfo.InvariantCulture, $"20260{(i % 3) + 1}{(i % 28) + 1:D2}090000") },
                    Value = new CcdaObservationValue { Value = val, Unit = "mg/dL" },
                },
            });
        }
        return WrapSection("2.16.840.1.113883.10.20.22.2.3.1", "30954-2", "Results", paragraphs, entries);
    }

    private static CcdaSectionComponent CreateEncountersSection(int count)
    {
        var entries = new List<CcdaEntry>(count);
        var paragraphs = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            paragraphs.Add(string.Create(CultureInfo.InvariantCulture, $"Synthetic Encounter #{i + 1}: Outpatient Benchmark Visit"));
            entries.Add(new CcdaEntry
            {
                Act = new CcdaAct
                {
                    TemplateIds = [new Hl7Identifier { Root = "2.16.840.1.113883.10.20.22.4.49", Extension = "2015-08-01" }],
                    Id = new Hl7Identifier { Root = "2.16.840.1.113883.3.99998.44", Extension = string.Create(CultureInfo.InvariantCulture, $"ENC-{i + 1:D5}") },
                    Code = new Hl7CodeElement { Code = "99213", CodeSystem = "2.16.840.1.113883.6.12", DisplayName = "Office or other outpatient visit" },
                    StatusCode = new Hl7CodeElement { Code = "completed" },
                    EffectiveTime = new Hl7ValueElement { Value = string.Create(CultureInfo.InvariantCulture, $"2025{(i % 12) + 1:D2}{(i % 28) + 1:D2}") },
                },
            });
        }
        return WrapSection("2.16.840.1.113883.10.20.22.2.22.1", "46240-8", "Encounters", paragraphs, entries);
    }

    private static CcdaSectionComponent WrapSection(string templateOid, string loincCode, string title, List<string> paragraphs, List<CcdaEntry> entries) => new()
    {
        Section = new CcdaSection
        {
            TemplateIds = [new Hl7Identifier { Root = templateOid, Extension = "2015-08-01" }],
            Id = new Hl7Identifier { Root = "2.16.840.1.113883.3.99998.50", Extension = loincCode },
            Code = new Hl7CodeElement { Code = loincCode, CodeSystem = "2.16.840.1.113883.6.1", DisplayName = title },
            Title = title,
            Text = new CcdaNarrativeText { Paragraphs = paragraphs },
            Entries = entries,
        },
    };
}
