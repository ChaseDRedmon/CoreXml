using System.Globalization;

namespace System.Text.Xml.Healthcare.Contracts.Fhir;

/// <summary>
/// Deterministic generator of 100% synthetic Sequoia Project Healthcare Directory FHIR R4 XML
/// resources (zero real directory/participant data; bogus OIDs under <c>2.16.840.1.113883.3.99997.*</c>
/// and <c>https://example.invalid/...</c> URLs).
/// </summary>
public static class FhirDirectoryFixtures
{
    public const string SyntheticOidPrefix = "urn:oid:2.16.840.1.113883.3.99997.";

    private static readonly string[] s_connectionTypes =
    [
        "ihe-xcpd",
        "ihe-xca-query",
        "ihe-xca-retrieve",
        "ihe-xcdr",
        "hl7-fhir-rest",
    ];

    private static readonly string[] s_domains = ["RCE", "CQ", "eHx"];

    public static FhirOrganization CreateOrganization(int index)
    {
        string id = string.Create(CultureInfo.InvariantCulture, $"org-{index + 1:D5}");
        string epId = string.Create(CultureInfo.InvariantCulture, $"ep-{index + 1:D5}");
        string domain = s_domains[index % s_domains.Length];
        return new FhirOrganization
        {
            Id = new FhirId { Value = id },
            Meta = new FhirMeta
            {
                LastUpdated = new FhirInstant { Value = "2026-04-01T12:00:00Z" },
                Profiles = [new FhirUri { Value = FhirNamespaces.SequoiaOrgProfile }],
            },
            Contained =
            [
                new FhirContainedResource
                {
                    Location = new FhirLocation
                    {
                        Id = new FhirId { Value = string.Create(CultureInfo.InvariantCulture, $"loc-{index + 1:D5}") },
                        Name = new FhirString { Value = string.Create(CultureInfo.InvariantCulture, $"Synthetic Campus #{index + 1}") },
                        Address = CreateAddress(index),
                        Position = new FhirPosition
                        {
                            Longitude = new FhirDecimal { Value = -95.0000m - ((index % 100) * 0.01m) },
                            Latitude = new FhirDecimal { Value = 35.0000m + ((index % 100) * 0.01m) },
                        },
                    },
                },
            ],
            Extensions =
            [
                new FhirExtension
                {
                    Url = FhirNamespaces.SequoiaDomainsExt,
                    Extensions =
                    [
                        new FhirSubExtension { Url = "domain", ValueCode = new FhirCode { Value = domain } },
                        new FhirSubExtension { Url = "active", ValueBoolean = new FhirBoolean { Value = true } },
                    ],
                },
            ],
            Identifiers =
            [
                new FhirIdentifier
                {
                    Use = new FhirCode { Value = "official" },
                    System = new FhirUri { Value = "urn:ietf:rfc:3986" },
                    Value = new FhirString { Value = string.Create(CultureInfo.InvariantCulture, $"{SyntheticOidPrefix}{index + 1}") },
                },
                new FhirIdentifier
                {
                    Use = new FhirCode { Value = "secondary" },
                    System = new FhirUri { Value = "http://hl7.org/fhir/sid/us-npi" },
                    Value = new FhirString { Value = string.Create(CultureInfo.InvariantCulture, $"{1000000000 + index:D10}") },
                },
            ],
            Active = new FhirBoolean { Value = true },
            Types =
            [
                new FhirCodeableConcept
                {
                    Codings =
                    [
                        new FhirCoding
                        {
                            System = new FhirUri { Value = "http://terminology.hl7.org/CodeSystem/organization-type" },
                            Code = new FhirCode { Value = "prov" },
                            Display = new FhirString { Value = "Healthcare Provider" },
                        },
                    ],
                },
            ],
            Name = new FhirString { Value = string.Create(CultureInfo.InvariantCulture, $"Synthetic Regional Clinic #{index + 1:D4}") },
            Aliases = [new FhirString { Value = string.Create(CultureInfo.InvariantCulture, $"SRC-{index + 1:D4}") }],
            Telecoms =
            [
                new FhirContactPoint
                {
                    System = new FhirCode { Value = "phone" },
                    Value = new FhirString { Value = string.Create(CultureInfo.InvariantCulture, $"+1-555-014-{index % 10000:D4}") },
                    Use = new FhirCode { Value = "work" },
                },
            ],
            Addresses = [CreateAddress(index)],
            PartOf = new FhirReference
            {
                Reference = new FhirString { Value = "Organization/org-parent-qhin" },
                Display = new FhirString { Value = "Synthetic Parent QHIN" },
            },
            Endpoints =
            [
                new FhirReference
                {
                    Reference = new FhirString { Value = $"Endpoint/{epId}" },
                    Display = new FhirString { Value = string.Create(CultureInfo.InvariantCulture, $"Synthetic Gateway Endpoint #{index + 1}") },
                },
            ],
        };
    }

    public static FhirEndpoint CreateEndpoint(int index)
    {
        string id = string.Create(CultureInfo.InvariantCulture, $"ep-{index + 1:D5}");
        string orgId = string.Create(CultureInfo.InvariantCulture, $"org-{index + 1:D5}");
        string conn = s_connectionTypes[index % s_connectionTypes.Length];
        return new FhirEndpoint
        {
            Id = new FhirId { Value = id },
            Meta = new FhirMeta
            {
                LastUpdated = new FhirInstant { Value = "2026-04-01T12:00:00Z" },
                Profiles = [new FhirUri { Value = FhirNamespaces.SequoiaEndpointProfile }],
            },
            Extensions =
            [
                new FhirExtension
                {
                    Url = FhirNamespaces.SequoiaUseCasesExt,
                    Extensions =
                    [
                        new FhirSubExtension { Url = "purposeOfUse", ValueCode = new FhirCode { Value = "TREATMENT" } },
                        new FhirSubExtension { Url = "transaction", ValueCode = new FhirCode { Value = conn } },
                    ],
                },
                new FhirExtension
                {
                    Url = FhirNamespaces.SequoiaTransactionExt,
                    ValueCode = new FhirCode { Value = conn },
                },
            ],
            Identifiers =
            [
                new FhirIdentifier
                {
                    System = new FhirUri { Value = "urn:ietf:rfc:3986" },
                    Value = new FhirString { Value = string.Create(CultureInfo.InvariantCulture, $"{SyntheticOidPrefix}100.{index + 1}") },
                },
            ],
            Status = new FhirCode { Value = "active" },
            ConnectionType = new FhirCoding
            {
                System = new FhirUri { Value = "http://terminology.hl7.org/CodeSystem/endpoint-connection-type" },
                Code = new FhirCode { Value = conn },
                Display = new FhirString { Value = conn },
            },
            Name = new FhirString { Value = string.Create(CultureInfo.InvariantCulture, $"Synthetic {conn} Endpoint #{index + 1:D4}") },
            ManagingOrganization = new FhirReference
            {
                Reference = new FhirString { Value = $"Organization/{orgId}" },
            },
            PayloadTypes =
            [
                new FhirCodeableConcept
                {
                    Codings =
                    [
                        new FhirCoding
                        {
                            System = new FhirUri { Value = "http://ihe.net/fhir/ihe.formatcode.fhir/CodeSystem/formatcode" },
                            Code = new FhirCode { Value = "urn:hl7-org:sdwg:ccda-structuredBody:2.1" },
                        },
                    ],
                },
            ],
            PayloadMimeTypes = [new FhirCode { Value = "application/xml" }, new FhirCode { Value = FhirNamespaces.FhirXmlMediaType }],
            Address = new FhirUrl { Value = string.Create(CultureInfo.InvariantCulture, $"https://example.invalid/fhir/gateway/{conn}/{index + 1}") },
        };
    }

    /// <summary>
    /// Creates a synthetic Sequoia Healthcare Directory searchset <see cref="FhirBundle"/> alternating
    /// <see cref="FhirOrganization"/> and <see cref="FhirEndpoint"/> entries:
    /// <c>50</c> (~100 KB), <c>500</c> (~1 MiB), or <c>5,000</c> (~10 MiB).
    /// </summary>
    public static FhirBundle CreateDirectoryBundle(int entryCount)
    {
        var entries = new List<FhirBundleEntry>(entryCount);
        for (int i = 0; i < entryCount; i++)
        {
            bool isOrg = (i % 2) == 0;
            int resourceIdx = i / 2;
            if (isOrg)
            {
                FhirOrganization org = CreateOrganization(resourceIdx);
                entries.Add(new FhirBundleEntry
                {
                    FullUrl = new FhirUri { Value = $"https://example.invalid/fhir/Organization/{org.Id!.Value}" },
                    Resource = new FhirBundleResource { Organization = org },
                });
            }
            else
            {
                FhirEndpoint ep = CreateEndpoint(resourceIdx);
                entries.Add(new FhirBundleEntry
                {
                    FullUrl = new FhirUri { Value = $"https://example.invalid/fhir/Endpoint/{ep.Id!.Value}" },
                    Resource = new FhirBundleResource { Endpoint = ep },
                });
            }
        }

        return new FhirBundle
        {
            Id = new FhirId { Value = string.Create(CultureInfo.InvariantCulture, $"bundle-dir-{entryCount}") },
            Meta = new FhirMeta { LastUpdated = new FhirInstant { Value = "2026-04-01T12:00:00Z" } },
            Type = new FhirCode { Value = "searchset" },
            Total = new FhirUnsignedInt { Value = entryCount },
            Links =
            [
                new FhirBundleLink
                {
                    Relation = new FhirString { Value = "self" },
                    Url = new FhirUri { Value = string.Create(CultureInfo.InvariantCulture, $"https://example.invalid/fhir/Organization?_include=Organization:endpoint&_count={entryCount}") },
                },
            ],
            Entries = entries,
        };
    }

    private static FhirAddress CreateAddress(int index) => new()
    {
        Use = new FhirCode { Value = "work" },
        Lines =
        [
            new FhirString { Value = string.Create(CultureInfo.InvariantCulture, $"{100 + index} Synthetic Directory Pkwy") },
            new FhirString { Value = "Suite 100" },
        ],
        City = new FhirString { Value = "Testville" },
        State = new FhirString { Value = "XX" },
        PostalCode = new FhirString { Value = "00003" },
        Country = new FhirString { Value = "US" },
    };
}
