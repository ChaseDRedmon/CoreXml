// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using static System.Text.Xml.Healthcare.Contracts.Tefca.TefcaSyntheticFixtures;

namespace System.Text.Xml.Healthcare.Contracts.Tefca;

/// <summary>
/// Small, independent synthetic XCA and XCDR examples. Identifiers and local codes are
/// fictional. No directory lookup, consent, clinical validation or registration takes place.
/// </summary>
public static class XdsMetadataFixtures
{
    public const string Approved = "urn:oasis:names:tc:ebxml-regrep:StatusType:Approved";
    public const string Stable = "urn:uuid:7edca82f-054d-47f2-a032-9b2a5b5186c1";
    public const string OnDemand = "urn:uuid:34268e47-fdf5-41a6-ba33-82133c465248";
    public const string SubmissionNode = "urn:uuid:a54d6aa5-d40d-43f9-88c5-b4633d873bdd";
    public const string Warning = "urn:oasis:names:tc:ebxml-regrep:ErrorSeverityType:Warning";
    public const string Error = "urn:oasis:names:tc:ebxml-regrep:ErrorSeverityType:Error";
    private const string Classification = "urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:Classification";
    private const string ExternalIdentifier = "urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:ExternalIdentifier";
    private const string Patient = "SYNTH-MPI-0001^^^&" + SyntheticAssigningAuthorityOid + "&ISO";
    private const string LocalPatient = "SYNTH-MRN-0001^^^&2.16.840.1.113883.3.99999.1.9&ISO";
    private const string Submission = "SubmissionSet01";
    private const string LocalCodes = "2.16.840.1.113883.3.99999.42";
    private const string QueryId = "urn:uuid:10100000-0000-4000-8000-000000000001";
    private const string SubmitId = "urn:uuid:10100000-0000-4000-8000-000000000002";
    private const string OnDemandUid = SyntheticRepositoryOid + ".2000.1";

    public static Iti38AdhocQueryRequest FindDocuments(bool limitServiceDates = true)
    {
        List<EbXmlSlot> slots =
        [
            Slot("$XDSDocumentEntryPatientId", $"'{Patient}'"),
            Slot("$XDSDocumentEntryStatus", $"('{Approved}')"),
            Slot("$XDSDocumentEntryType", $"('{Stable}','{OnDemand}')"),
        ];
        if (limitServiceDates)
        {
            // HL7 DTM in UTC. ITI-18 sends these numeric parameters without quotes.
            slots.Add(Slot("$XDSDocumentEntryServiceStartTimeTo", "20261202000000"));
            slots.Add(Slot("$XDSDocumentEntryServiceStopTimeFrom", "20261201000000"));
        }
        return new()
        {
            Id = QueryId,
            ResponseOption = new() { ReturnType = "LeafClass", ReturnComposedObjects = true },
            AdhocQuery = new() { Home = SyntheticResponderCommunityOid, Slots = slots },
        };
    }

    public static Iti38AdhocQueryResponse QueryResult()
    {
        byte[] data = CreateSyntheticClinicalXmlBytes(8192);
        var stable = Document("urn:uuid:20000000-0000-4000-8000-000000000001", SyntheticOid(1, data), Stable, data);
        var live = Document("urn:uuid:20000000-0000-4000-8000-000000000002", OnDemandUid, OnDemand, null);
        foreach (var entry in new[] { stable, live })
        {
            entry.Home = SyntheticResponderCommunityOid;
            entry.Slots!.Add(Slot("repositoryUniqueId", SyntheticRepositoryOid));
        }
        return new()
        {
            RequestId = QueryId,
            StartIndex = "0",
            TotalResultCount = "2",
            RegistryObjectList = new() { ExtrinsicObjects = [stable, live] },
        };
    }

    public static Iti39RetrieveDocumentSetRequest Retrieve() => new()
    {
        DocumentRequests = [new()
        {
            HomeCommunityId = SyntheticResponderCommunityOid,
            RepositoryUniqueId = SyntheticRepositoryOid,
            DocumentUniqueId = OnDemandUid,
        }],
    };

    public static Iti39RetrieveDocumentSetResponse RetrievalResult() => new()
    {
        RegistryResponse = new(),
        DocumentResponses = [new()
        {
            HomeCommunityId = SyntheticResponderCommunityOid,
            RepositoryUniqueId = SyntheticRepositoryOid,
            DocumentUniqueId = OnDemandUid,
            NewRepositoryUniqueId = SyntheticRepositoryOid + ".1",
            NewDocumentUniqueId = SyntheticRepositoryOid + ".3000.1",
            Document = CreateSyntheticClinicalXmlBytes(8192),
        }],
    };

    /// <summary>
    /// Use the caller's exact document octets. The fixture borrows the arrays and does not
    /// track subsequent modifications. Use distinct documents when testing attachment routing.
    /// </summary>
    public static Iti80ProvideAndRegisterDocumentSetRequest Provide(params byte[][] documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentOutOfRangeException.ThrowIfZero(documents.Length);
        var orderedIds = new StringBuilder();
        var entries = new List<EbXmlExtrinsicObject>(documents.Length);
        var links = new List<EbXmlAssociation>(documents.Length);
        var payloads = new List<Iti80DocumentPayload>(documents.Length);
        for (int i = 0; i < documents.Length; i++)
        {
            if (documents[i] is not { Length: > 0 } data)
                throw new ArgumentException("A nonempty XML payload is required for each entry.", nameof(documents));
            string number = (i + 1).ToString(CultureInfo.InvariantCulture);
            string id = "Document" + (i + 1).ToString("D3", CultureInfo.InvariantCulture);
            string uid = SyntheticOid(i + 1, data);
            orderedIds.Append(uid).Append('|');
            entries.Add(Document(id, uid, Stable, data));
            links.Add(new()
            {
                Id = "Link" + number, SourceObject = Submission, TargetObject = id,
                Slots = [Slot("SubmissionSetStatus", "Original")],
            });
            payloads.Add(new() { Id = id, Content = data });
        }
        string submissionUid = SyntheticOid(0, Encoding.ASCII.GetBytes(orderedIds.ToString()));
        return new()
        {
            SubmitObjectsRequest = new()
            {
                Id = SubmitId,
                RequestSlotList = new() { Slots = [Slot("homeCommunityId", SyntheticResponderCommunityOid)] },
                RegistryObjectList = new()
                {
                    ExtrinsicObjects = entries, RegistryPackages = [Package(submissionUid)], Associations = links,
                    Classifications = [new()
                    {
                        Id = "SubmissionIdentity", ObjectType = Classification,
                        ClassificationNode = SubmissionNode, ClassifiedObject = Submission,
                    }],
                },
            },
            Documents = payloads,
        };
    }

    /// <summary>XCDR metadata uses SHA-1 over the original octets for accidental corruption detection only.</summary>
    public static string DocumentHash(ReadOnlySpan<byte> bytes)
    {
        Span<byte> hash = stackalloc byte[SHA1.HashSizeInBytes];
#pragma warning disable CA5350 // IHE ITI TF-3 4.2.3.2.10 requires SHA-1 for this metadata field.
        SHA1.HashData(bytes, hash);
#pragma warning restore CA5350
        return Convert.ToHexStringLower(hash);
    }

    public static EbXmlRegistryResponse DeliveryResult(string? errorCode = null)
    {
        if (errorCode is null) return new() { RequestId = SubmitId };
        string context = errorCode switch
        {
            "XDSUnavailableCommunity" => "The destination community could not accept delivery.",
            "XDSRepositoryMetadataError" => "The document and metadata do not agree.",
            "DocumentQueued" => "The document was queued for later delivery.",
            _ => throw new ArgumentOutOfRangeException(nameof(errorCode)),
        };
        bool queued = errorCode is "DocumentQueued";
        string severity = queued ? Warning : Error;
        return new()
        {
            RequestId = SubmitId,
            Status = queued ? "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success"
                : "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Failure",
            RegistryErrorList = new()
            {
                HighestSeverity = severity,
                Errors = [new()
                {
                    Severity = severity, ErrorCode = errorCode, CodeContext = context,
                    Location = SyntheticResponderCommunityOid, Text = "Synthetic XCDR response",
                }],
            },
        };
    }

    // Deterministic test identifiers, local to this synthetic corpus. Zero denotes an
    // ordered submission, positive ordinals distinguish repeated content within it.
    // Encode the application-defined UUIDv8 as an X.667 decimal object identifier.
    private static string SyntheticOid(int ordinal, ReadOnlySpan<byte> data)
    {
        Span<byte> key = stackalloc byte[sizeof(int) + SHA256.HashSizeInBytes];
        BinaryPrimitives.WriteInt32BigEndian(key, ordinal);
        SHA256.HashData(data, key[sizeof(int)..]);
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(key, digest);
        digest[6] = (byte)((digest[6] & 0x0f) | 0x80);
        digest[8] = (byte)((digest[8] & 0x3f) | 0x80);
        return string.Create(CultureInfo.InvariantCulture, $"2.25.{BinaryPrimitives.ReadUInt128BigEndian(digest)}");
    }

    private static EbXmlExtrinsicObject Document(string id, string uid, string type, byte[]? data)
    {
        List<EbXmlSlot> slots =
        [
            Slot("languageCode", "en-US"),
            Slot("serviceStartTime", "20261201093000"),
            Slot("serviceStopTime", "20261201094500"),
            Slot("sourcePatientId", LocalPatient),
            Slot("sourcePatientInfo", "PID-3|" + LocalPatient, "PID-5|Example^Alex", "PID-7|19800101", "PID-8|U"),
        ];
        if (data is not null)
        {
            slots.Add(Slot("creationTime", "20261201100000"));
            slots.Add(Slot("size", data.Length.ToString(CultureInfo.InvariantCulture)));
            slots.Add(Slot("hash", DocumentHash(data)));
        }
        return new()
        {
            Id = id, ObjectType = type, Slots = slots,
            Name = Name("Synthetic clinical summary"), Description = Name("Fictional XML document"),
            Classifications =
            [
                Author(id, submission: false),
                Code(id, Key(2, id), "41a5887f-8865-4c09-adf7-e362475b143a", "SUMMARY", LocalCodes, "Summary"),
                Code(id, Key(3, id), "f4f85eac-e6cb-4883-b524-f2705394840f", "N", "2.16.840.1.113883.5.25", "Normal"),
                Code(id, Key(4, id), "a09d5840-386c-46f2-b5ad-9c3699a4309d",
                    "urn:ihe:iti:xds:2017:mimeTypeSufficient", "1.3.6.1.4.1.19376.1.2.3", "MIME type sufficient"),
                Code(id, Key(5, id), "f33fb8ac-18af-42cc-ae0e-ed0b0bdb91e1", "CLINIC", LocalCodes, "Clinic"),
                Code(id, Key(6, id), "cccf5598-8b07-4b77-a05e-ae952c785ead", "GENERAL", LocalCodes, "General practice"),
                Code(id, Key(7, id), "f0306f51-975f-434e-a61c-c59651d33983", "SYNTHETIC", LocalCodes, "Example"),
            ],
            ExternalIdentifiers =
            [
                Identifier(id, Key(8, id), "58a6f841-87b3-4a3e-92fd-a8ffeff98427", Patient, "XDSDocumentEntry.patientId"),
                Identifier(id, Key(9, id), "2e82c1f6-a085-4c72-9da3-8640a32e42ab", uid, "XDSDocumentEntry.uniqueId"),
            ],
        };
    }

    private static EbXmlRegistryPackage Package(string uid) => new()
    {
        Id = Submission, ObjectType = "urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:RegistryPackage",
        Status = Approved,
        Name = Name("Synthetic submission"), Description = Name("Synthetic clinic transfer"),
        Slots =
        [
            Slot("submissionTime", "20261201100500"),
            Slot("intendedRecipient", "Example Clinic^^^^^^^^^2.16.840.1.113883.3.99999.2|^Example^Morgan"),
        ],
        Classifications =
        [
            Author(Submission, submission: true),
            Code(Submission, "SubmissionType", "aa543740-bdda-424e-8c96-df4873be8500", "TRANSFER", LocalCodes, "Transfer"),
        ],
        ExternalIdentifiers =
        [
            Identifier(Submission, "SubmissionPatient", "6b5aea1a-874d-4603-a4bc-96a0a7b38446",
                Patient, "XDSSubmissionSet.patientId"),
            Identifier(Submission, "SubmissionSource", "554ac39e-e3fe-47fe-b233-965d2a147832",
                "2.16.840.1.113883.3.99999.1", "XDSSubmissionSet.sourceId"),
            Identifier(Submission, "SubmissionUid", "96fdda7c-d067-4183-912e-bf5ee74998a8",
                uid, "XDSSubmissionSet.uniqueId"),
        ],
    };

    // A returned object has a UUID with a synthetic sequence number. Submission
    // owners use symbolic IDs that are local to the request.
    private static string Key(int kind, string owner) =>
        owner.StartsWith("urn:uuid:", StringComparison.Ordinal)
            ? string.Create(CultureInfo.InvariantCulture, $"urn:uuid:3000000{kind}-0000-4000-8000-{owner.AsSpan(^12)}")
            : string.Create(CultureInfo.InvariantCulture, $"{owner}-{kind}");

    private static EbXmlClassification Author(string owner, bool submission) => new()
    {
        Id = Key(1, owner), ObjectType = Classification, ClassifiedObject = owner, NodeRepresentation = "",
        ClassificationScheme = submission ? "urn:uuid:a7058bb9-b4e4-4307-ba5b-e3f0ab85e12d"
            : "urn:uuid:93606bcf-9494-43ec-9b4e-a7748d1a838d",
        Slots =
        [
            Slot("authorPerson", "SYNTH-01^Example^Rowan^^^^^^&2.16.840.1.113883.3.99999.1&ISO"),
            Slot("authorInstitution", "Synthetic clinic^^^^^^^^^2.16.840.1.113883.3.99999.1"),
        ],
    };

    private static EbXmlClassification Code(string owner, string id, string scheme, string value, string system, string display) =>
        new()
        {
            Id = id, ObjectType = Classification, ClassifiedObject = owner, ClassificationScheme = "urn:uuid:" + scheme,
            NodeRepresentation = value, Name = Name(display), Slots = [Slot("codingScheme", system)],
        };

    private static EbXmlExternalIdentifier Identifier(string owner, string id, string scheme, string value, string name) =>
        new()
        {
            Id = id, ObjectType = ExternalIdentifier, RegistryObject = owner,
            IdentificationScheme = "urn:uuid:" + scheme, Value = value, Name = Name(name),
        };

    private static EbXmlSlot Slot(string name, params string[] values) =>
        new() { Name = name, ValueList = new() { Values = [.. values] } };

    private static EbXmlInternationalString Name(string text) =>
        new() { LocalizedStrings = [new() { Language = "en-US", Charset = "UTF-8", Value = text }] };
}
