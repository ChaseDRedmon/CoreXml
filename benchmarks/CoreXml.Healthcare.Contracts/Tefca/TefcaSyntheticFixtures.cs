using System.Globalization;
using System.Text;

namespace CoreXml.Healthcare.Contracts.Tefca;

/// <summary>
/// Deterministic generator of 100% synthetic, bogus TEFCA / QHIN IHE transaction payloads
/// (zero PHI, strictly fictitious OIDs under <c>2.16.840.1.113883.3.99999.*</c>).
/// </summary>
public static class TefcaSyntheticFixtures
{
    public const string SyntheticHomeCommunityOid = "urn:oid:2.16.840.1.113883.3.99999.1";
    public const string SyntheticResponderCommunityOid = "urn:oid:2.16.840.1.113883.3.99999.2";
    public const string SyntheticAssigningAuthorityOid = "2.16.840.1.113883.3.99999.10";
    public const string SyntheticRepositoryOid = "2.16.840.1.113883.3.99999.20";

    public static Iti55PatientDiscoveryRequest CreateIti55Request(int seed = 1)
    {
        string suffix = seed.ToString("D4", CultureInfo.InvariantCulture);
        return new Iti55PatientDiscoveryRequest
        {
            ItsVersion = "XML_1.0",
            Id = new Hl7Identifier { Root = "2.16.840.1.113883.3.99999.1.100", Extension = $"MSG-ITI55-REQ-{suffix}" },
            CreationTime = new Hl7ValueElement { Value = "20260401120000" },
            InteractionId = new Hl7Identifier { Root = "2.16.840.1.113883.1.6", Extension = "PRPA_IN201305UV02" },
            ProcessingCode = new Hl7CodeElement { Code = "P" },
            ProcessingModeCode = new Hl7CodeElement { Code = "T" },
            AcceptAckCode = new Hl7CodeElement { Code = "AL" },
            Receiver = CreateEndpoint("RCV", "2.16.840.1.113883.3.99999.2.1", "2.16.840.1.113883.3.99999.2", "Synthetic Responder QHIN"),
            Sender = CreateEndpoint("SND", "2.16.840.1.113883.3.99999.1.1", "2.16.840.1.113883.3.99999.1", "Synthetic Initiating QHIN"),
            ControlActProcess = new Iti55RequestControlActProcess
            {
                Code = new Hl7CodeElement { Code = "PRPA_TE201305UV02", CodeSystem = "2.16.840.1.113883.1.6" },
                QueryByParameter = new Iti55QueryByParameter
                {
                    QueryId = new Hl7Identifier { Root = "2.16.840.1.113883.3.99999.1.200", Extension = $"QRY-{suffix}" },
                    StatusCode = new Hl7CodeElement { Code = "new" },
                    ResponseModalityCode = new Hl7CodeElement { Code = "R" },
                    ResponsePriorityCode = new Hl7CodeElement { Code = "I" },
                    ParameterList = new Iti55ParameterList
                    {
                        LivingSubjectAdministrativeGender = new Iti55GenderParam
                        {
                            Value = new Hl7CodeElement { Code = (seed % 2 == 0) ? "F" : "M", CodeSystem = "2.16.840.1.113883.5.1" },
                        },
                        LivingSubjectBirthTime = new Iti55BirthTimeParam
                        {
                            Value = new Hl7ValueElement { Value = string.Create(CultureInfo.InvariantCulture, $"{1960 + (seed % 40):D4}{(seed % 12) + 1:D2}{(seed % 28) + 1:D2}") },
                        },
                        LivingSubjectIds =
                        [
                            new Iti55SubjectIdParam
                            {
                                Value = new Hl7Identifier { Root = SyntheticAssigningAuthorityOid, Extension = $"SYNTH-MRN-{suffix}" },
                            },
                        ],
                        LivingSubjectName = new Iti55NameParam
                        {
                            Value = new Hl7PersonName { Use = "L", Family = $"TESTFAMILY{suffix}", Given = [$"TESTGIVEN{suffix}", "M"] },
                        },
                        PatientAddress = new Iti55AddressParam
                        {
                            Value = new Hl7PostalAddress
                            {
                                Use = "H",
                                StreetAddressLines = [string.Create(CultureInfo.InvariantCulture, $"{100 + seed} Synthetic Way")],
                                City = "Testville",
                                State = "XX",
                                PostalCode = "00001",
                                Country = "US",
                            },
                        },
                        PatientTelecom = new Iti55TelecomParam
                        {
                            Value = new Hl7Telecom { Use = "HP", Value = string.Create(CultureInfo.InvariantCulture, $"tel:+1-555-010-{seed % 10000:D4}") },
                        },
                    },
                },
            },
        };
    }

    public static Iti55PatientDiscoveryResponse CreateIti55Response(int matchCount = 1, int seed = 1)
    {
        string suffix = seed.ToString("D4", CultureInfo.InvariantCulture);
        var subjects = new List<Iti55ResponseSubject>(matchCount);
        for (int i = 0; i < matchCount; i++)
        {
            string idx = (seed + i).ToString("D4", CultureInfo.InvariantCulture);
            subjects.Add(new Iti55ResponseSubject
            {
                RegistrationEvent = new Iti55RegistrationEvent
                {
                    StatusCode = new Hl7CodeElement { Code = "active" },
                    Subject1 = new Iti55SubjectPatient
                    {
                        Patient = new Iti55MatchedPatient
                        {
                            Ids =
                            [
                                new Hl7Identifier
                                {
                                    Root = SyntheticAssigningAuthorityOid,
                                    Extension = $"SYNTH-MPI-{idx}",
                                    AssigningAuthorityName = "SYNTHETIC_QHIN_MPI",
                                },
                            ],
                            StatusCode = new Hl7CodeElement { Code = "active" },
                            PatientPerson = new Iti55PatientPerson
                            {
                                Name = new Hl7PersonName { Use = "L", Family = $"TESTFAMILY{idx}", Given = [$"TESTGIVEN{idx}", "M"] },
                                Telecoms = [new Hl7Telecom { Use = "HP", Value = string.Create(CultureInfo.InvariantCulture, $"tel:+1-555-010-{(seed + i) % 10000:D4}") }],
                                AdministrativeGenderCode = new Hl7CodeElement { Code = ((seed + i) % 2 == 0) ? "F" : "M", CodeSystem = "2.16.840.1.113883.5.1" },
                                BirthTime = new Hl7ValueElement { Value = string.Create(CultureInfo.InvariantCulture, $"{1960 + ((seed + i) % 40):D4}{((seed + i) % 12) + 1:D2}{((seed + i) % 28) + 1:D2}") },
                                Address = new Hl7PostalAddress
                                {
                                    Use = "H",
                                    StreetAddressLines = [string.Create(CultureInfo.InvariantCulture, $"{100 + seed + i} Synthetic Way")],
                                    City = "Testville",
                                    State = "XX",
                                    PostalCode = "00001",
                                    Country = "US",
                                },
                            },
                            ProviderOrganization = new Hl7RepresentedOrganization
                            {
                                Id = new Hl7Identifier { Root = "2.16.840.1.113883.3.99999.2" },
                                Name = "Synthetic Responder Health Network",
                            },
                            SubjectOf1 = new Iti55MatchObservationWrapper
                            {
                                QueryMatchObservation = new Iti55QueryMatchObservation
                                {
                                    Code = new Hl7CodeElement { Code = "IHE_PDQ", CodeSystem = "2.16.840.1.113883.3.99999.99" },
                                    Value = new Hl7ValueElement { Value = "98" },
                                },
                            },
                        },
                    },
                },
            });
        }

        string countStr = matchCount.ToString(CultureInfo.InvariantCulture);
        return new Iti55PatientDiscoveryResponse
        {
            ItsVersion = "XML_1.0",
            Id = new Hl7Identifier { Root = "2.16.840.1.113883.3.99999.2.100", Extension = $"MSG-ITI55-RESP-{suffix}" },
            CreationTime = new Hl7ValueElement { Value = "20260401120001" },
            InteractionId = new Hl7Identifier { Root = "2.16.840.1.113883.1.6", Extension = "PRPA_IN201306UV02" },
            ProcessingCode = new Hl7CodeElement { Code = "P" },
            ProcessingModeCode = new Hl7CodeElement { Code = "T" },
            AcceptAckCode = new Hl7CodeElement { Code = "NE" },
            Receiver = CreateEndpoint("RCV", "2.16.840.1.113883.3.99999.1.1", "2.16.840.1.113883.3.99999.1", "Synthetic Initiating QHIN"),
            Sender = CreateEndpoint("SND", "2.16.840.1.113883.3.99999.2.1", "2.16.840.1.113883.3.99999.2", "Synthetic Responder QHIN"),
            Acknowledgement = new Hl7Acknowledgement
            {
                TypeCode = new Hl7CodeElement { Code = "AA" },
                TargetMessage = new Hl7TargetMessage
                {
                    Id = new Hl7Identifier { Root = "2.16.840.1.113883.3.99999.1.100", Extension = $"MSG-ITI55-REQ-{suffix}" },
                },
            },
            ControlActProcess = new Iti55ResponseControlActProcess
            {
                Code = new Hl7CodeElement { Code = "PRPA_TE201306UV02", CodeSystem = "2.16.840.1.113883.1.6" },
                Subjects = subjects,
                QueryAck = new Iti55QueryAck
                {
                    QueryId = new Hl7Identifier { Root = "2.16.840.1.113883.3.99999.1.200", Extension = $"QRY-{suffix}" },
                    QueryResponseCode = new Hl7CodeElement { Code = "OK" },
                    ResultTotalQuantity = new Hl7ValueElement { Value = countStr },
                    ResultCurrentQuantity = new Hl7ValueElement { Value = countStr },
                    ResultRemainingQuantity = new Hl7ValueElement { Value = "0" },
                },
            },
        };
    }

    public static Iti38AdhocQueryRequest CreateIti38Request(int seed = 1)
    {
        string suffix = seed.ToString("D4", CultureInfo.InvariantCulture);
        return new Iti38AdhocQueryRequest
        {
            ResponseOption = new EbXmlResponseOption { ReturnComposedObjects = true, ReturnType = "LeafClass" },
            AdhocQuery = new EbXmlAdhocQuery
            {
                Id = "urn:uuid:14d4debf-8f97-4251-9a74-a90016b0af0d",
                Home = SyntheticResponderCommunityOid,
                Slots =
                [
                    CreateSlot("$XDSDocumentEntryPatientId", $"'SYNTH-MPI-{suffix}^^^&{SyntheticAssigningAuthorityOid}&ISO'"),
                    CreateSlot("$XDSDocumentEntryStatus", "('urn:oasis:names:tc:ebxml-regrep:StatusType:Approved')"),
                    CreateSlot("$XDSDocumentEntryType", "('urn:uuid:7edca82f-054d-47f2-a032-9b2a5b5186c1')", "('urn:uuid:34268e47-fdf5-41a6-ba33-82133c465248')"),
                    CreateSlot("$XDSDocumentEntryCreationTimeFrom", "20240101000000"),
                    CreateSlot("$XDSDocumentEntryCreationTimeTo", "20260401235959"),
                ],
            },
        };
    }

    public static Iti38AdhocQueryResponse CreateIti38Response(int entryCount)
    {
        var objects = new List<EbXmlExtrinsicObject>(entryCount);
        for (int i = 0; i < entryCount; i++)
            objects.Add(CreateBenchmarkExtrinsicObject(i));

        return new Iti38AdhocQueryResponse
        {
            Status = "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success",
            RegistryObjectList = new EbXmlRegistryObjectList { ExtrinsicObjects = objects },
        };
    }

    public static Iti39RetrieveDocumentSetRequest CreateIti39Request(int documentCount = 1)
    {
        var reqs = new List<Iti39DocumentRequest>(documentCount);
        for (int i = 0; i < documentCount; i++)
        {
            reqs.Add(new Iti39DocumentRequest
            {
                HomeCommunityId = SyntheticResponderCommunityOid,
                RepositoryUniqueId = SyntheticRepositoryOid,
                DocumentUniqueId = string.Create(CultureInfo.InvariantCulture, $"{SyntheticRepositoryOid}.1000.{i + 1}"),
            });
        }
        return new Iti39RetrieveDocumentSetRequest { DocumentRequests = reqs };
    }

    public static Iti39RetrieveDocumentSetResponse CreateIti39Response(int payloadSizeBytes, int documentCount = 1)
    {
        byte[] syntheticDoc = CreateSyntheticClinicalXmlBytes(payloadSizeBytes);
        var responses = new List<Iti39DocumentResponse>(documentCount);
        for (int i = 0; i < documentCount; i++)
        {
            responses.Add(new Iti39DocumentResponse
            {
                HomeCommunityId = SyntheticResponderCommunityOid,
                RepositoryUniqueId = SyntheticRepositoryOid,
                DocumentUniqueId = string.Create(CultureInfo.InvariantCulture, $"{SyntheticRepositoryOid}.1000.{i + 1}"),
                MimeType = "text/xml",
                Document = syntheticDoc,
            });
        }

        return new Iti39RetrieveDocumentSetResponse
        {
            RegistryResponse = new EbXmlRegistryResponse
            {
                Status = "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success",
            },
            DocumentResponses = responses,
        };
    }

    /// <summary>Build an ITI-80 example with metadata computed from the attached octets.</summary>
    public static Iti80ProvideAndRegisterDocumentSetRequest CreateIti80Request(int payloadSizeBytes, int documentCount = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(payloadSizeBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(documentCount);
        byte[] sample = CreateSyntheticClinicalXmlBytes(payloadSizeBytes);
        var documents = new byte[documentCount][];
        Array.Fill(documents, sample);
        return XdsMetadataFixtures.Provide(documents);
    }

    /// <summary>
    /// Frozen throughput input only. Includes historical placeholder slots that do not describe
    /// its bytes. Use <see cref="CreateIti80Request"/> for the metadata and attachment checks.
    /// </summary>
    public static Iti80ProvideAndRegisterDocumentSetRequest CreateBenchmarkIti80Request(int payloadSizeBytes, int documentCount = 1)
    {
        byte[] syntheticDoc = CreateSyntheticClinicalXmlBytes(payloadSizeBytes);
        var extrinsics = new List<EbXmlExtrinsicObject>(documentCount);
        var associations = new List<EbXmlAssociation>(documentCount);
        var docs = new List<Iti80DocumentPayload>(documentCount);

        const string submissionSetId = "SubmissionSet01";
        for (int i = 0; i < documentCount; i++)
        {
            string docId = string.Create(CultureInfo.InvariantCulture, $"Document{i + 1:D3}");
            extrinsics.Add(CreateBenchmarkExtrinsicObject(i, explicitId: docId));
            associations.Add(new EbXmlAssociation
            {
                Id = string.Create(CultureInfo.InvariantCulture, $"Assoc{i + 1:D3}"),
                SourceObject = submissionSetId,
                TargetObject = docId,
                Slots = [CreateSlot("SubmissionSetStatus", "Original")],
            });
            docs.Add(new Iti80DocumentPayload { Id = docId, Content = syntheticDoc });
        }

        var submissionPackage = new EbXmlRegistryPackage
        {
            Id = submissionSetId,
            Slots = [CreateSlot("submissionTime", "20260401120500")],
            Name = CreateLocalized("Synthetic TEFCA XDR Submission Set"),
            Classifications =
            [
                new EbXmlClassification
                {
                    Id = "cl-ss-content",
                    ClassificationScheme = "urn:uuid:aa543740-bdda-424e-8c96-df4873be8500",
                    ClassifiedObject = submissionSetId,
                    NodeRepresentation = "34133-9",
                    Slots = [CreateSlot("codingScheme", "2.16.840.1.113883.6.1")],
                    Name = CreateLocalized("Summarization of Episode Note"),
                },
            ],
            ExternalIdentifiers =
            [
                new EbXmlExternalIdentifier
                {
                    Id = "ei-ss-uid",
                    IdentificationScheme = "urn:uuid:96fdda7c-d067-4183-912e-bf5ee74998a8",
                    RegistryObject = submissionSetId,
                    Value = $"{SyntheticRepositoryOid}.5000.1",
                    Name = CreateLocalized("XDSSubmissionSet.uniqueId"),
                },
                new EbXmlExternalIdentifier
                {
                    Id = "ei-ss-src",
                    IdentificationScheme = "urn:uuid:554ac39e-e3fe-47fe-b233-965d2a147832",
                    RegistryObject = submissionSetId,
                    Value = "2.16.840.1.113883.3.99999.1",
                    Name = CreateLocalized("XDSSubmissionSet.sourceId"),
                },
            ],
        };

        return new Iti80ProvideAndRegisterDocumentSetRequest
        {
            SubmitObjectsRequest = new EbXmlSubmitObjectsRequest
            {
                RegistryObjectList = new EbXmlRegistryObjectList
                {
                    ExtrinsicObjects = extrinsics,
                    RegistryPackages = [submissionPackage],
                    Associations = associations,
                },
            },
            Documents = docs,
        };
    }

    public static EbXmlRegistryResponse CreateSuccessRegistryResponse() => new()
    {
        Status = "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success",
    };

    public static XdrHomeCommunityBlock CreateHomeCommunityBlock() => new()
    {
        HomeCommunityId = SyntheticResponderCommunityOid,
    };

    /// <summary>Generates deterministic, well-formed synthetic clinical XML bytes of approximately <paramref name="targetBytes"/>.</summary>
    public static byte[] CreateSyntheticClinicalXmlBytes(int targetBytes)
    {
        var sb = new StringBuilder(targetBytes + 512);
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.Append("<ClinicalDocument xmlns=\"urn:hl7-org:v3\">");
        sb.Append("<id root=\"2.16.840.1.113883.3.99999.30\" extension=\"SYNTH-DOC-0001\"/>");
        sb.Append("<title>Synthetic Benchmark Clinical Summary (No PHI)</title>");
        sb.Append("<component><structuredBody>");
        int entry = 0;
        while (sb.Length + 240 < targetBytes)
        {
            entry++;
            sb.Append("<component><section><code code=\"11450-4\" codeSystem=\"2.16.840.1.113883.6.1\" displayName=\"Synthetic Section\"/>");
            sb.Append("<title>Synthetic Clinical Observation #").Append(entry.ToString("D5", CultureInfo.InvariantCulture)).Append("</title>");
            sb.Append("<text><paragraph>Bogus deterministic entry ").Append(entry.ToString(CultureInfo.InvariantCulture))
              .Append(" for throughput benchmarking across ASP.NET Core and CoreWCF XML pipelines.</paragraph></text>");
            sb.Append("</section></component>");
        }
        sb.Append("</structuredBody></component></ClinicalDocument>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static Hl7CommunicationFunction CreateEndpoint(string typeCode, string deviceOid, string orgOid, string orgName) => new()
    {
        TypeCode = typeCode,
        Device = new Hl7Device
        {
            Id = new Hl7Identifier { Root = deviceOid },
            AsAgent = new Hl7Agent
            {
                RepresentedOrganization = new Hl7RepresentedOrganization
                {
                    Id = new Hl7Identifier { Root = orgOid },
                    Name = orgName,
                },
            },
        },
    };

    private static EbXmlSlot CreateSlot(string name, params string[] values) => new()
    {
        Name = name,
        ValueList = new EbXmlValueList { Values = [.. values] },
    };

    private static EbXmlInternationalString CreateLocalized(string value) => new()
    {
        LocalizedStrings = [new EbXmlLocalizedString { Value = value, Charset = "UTF-8" }],
    };

    private static EbXmlExtrinsicObject CreateBenchmarkExtrinsicObject(int index, string? explicitId = null)
    {
        string id = explicitId ?? string.Create(CultureInfo.InvariantCulture, $"urn:uuid:00000000-0000-4000-8000-{index + 1:D12}");
        string docUid = string.Create(CultureInfo.InvariantCulture, $"{SyntheticRepositoryOid}.1000.{index + 1}");
        return new EbXmlExtrinsicObject
        {
            Id = id,
            Home = SyntheticResponderCommunityOid,
            MimeType = "text/xml",
            Slots =
            [
                CreateSlot("creationTime", string.Create(CultureInfo.InvariantCulture, $"20260{(index % 9) + 1}{(index % 28) + 1:D2}120000")),
                CreateSlot("languageCode", "en-US"),
                CreateSlot("repositoryUniqueId", SyntheticRepositoryOid),
                CreateSlot("size", string.Create(CultureInfo.InvariantCulture, $"{30_000 + (index * 137)}")),
                CreateSlot("hash", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"),
                CreateSlot("sourcePatientId", string.Create(CultureInfo.InvariantCulture, $"SYNTH-MRN-{index + 1:D4}^^^&{SyntheticAssigningAuthorityOid}&ISO")),
            ],
            Name = CreateLocalized(string.Create(CultureInfo.InvariantCulture, $"Synthetic Continuity of Care Document #{index + 1}")),
            Description = CreateLocalized("100% synthetic benchmark document metadata entry"),
            Classifications =
            [
                new EbXmlClassification
                {
                    Id = string.Create(CultureInfo.InvariantCulture, $"cl-class-{index + 1}"),
                    ClassificationScheme = "urn:uuid:41a5887f-8865-4c09-adf7-e362475b143a",
                    ClassifiedObject = id,
                    NodeRepresentation = "34133-9",
                    Slots = [CreateSlot("codingScheme", "2.16.840.1.113883.6.1")],
                    Name = CreateLocalized("Summarization of Episode Note"),
                },
                new EbXmlClassification
                {
                    Id = string.Create(CultureInfo.InvariantCulture, $"cl-format-{index + 1}"),
                    ClassificationScheme = "urn:uuid:a09d5840-386c-46f2-b5ad-9c3699a4309d",
                    ClassifiedObject = id,
                    NodeRepresentation = "urn:hl7-org:sdwg:ccda-structuredBody:2.1",
                    Slots = [CreateSlot("codingScheme", "1.3.6.1.4.1.19376.1.2.3")],
                    Name = CreateLocalized("C-CDA R2.1 Structured Body"),
                },
            ],
            ExternalIdentifiers =
            [
                new EbXmlExternalIdentifier
                {
                    Id = string.Create(CultureInfo.InvariantCulture, $"ei-pat-{index + 1}"),
                    IdentificationScheme = "urn:uuid:58a6f841-87b3-4a3e-92fd-a8ffeff98427",
                    RegistryObject = id,
                    Value = $"SYNTH-MPI-0001^^^&{SyntheticAssigningAuthorityOid}&ISO",
                    Name = CreateLocalized("XDSDocumentEntry.patientId"),
                },
                new EbXmlExternalIdentifier
                {
                    Id = string.Create(CultureInfo.InvariantCulture, $"ei-uid-{index + 1}"),
                    IdentificationScheme = "urn:uuid:2e82c1f6-a085-4c72-9da3-8640a32e42ab",
                    RegistryObject = id,
                    Value = docUid,
                    Name = CreateLocalized("XDSDocumentEntry.uniqueId"),
                },
            ],
        };
    }
}
