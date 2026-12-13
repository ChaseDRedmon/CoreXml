using System.Globalization;
using static System.Text.Xml.Healthcare.Contracts.Fhir.FhirNamespaces;

namespace System.Text.Xml.Healthcare.Contracts.Fhir;

/// <summary>
/// Deterministic synthetic FHIR R4 Directory resources for serializer and transport tests.
/// Identifiers and endpoints are fictional. No participant data or profile claims.
/// </summary>
public static class FhirDirectoryFixtures
{
    private const string OidBase = "2.16.840.1.113883.3.99997.";
    public const string SyntheticOidPrefix = "urn:oid:" + OidBase;
    private const string HcidBranch = OidBase + "1.";
    private const string Snapshot = "2026-04-01T12:00:00Z";
    private const string Directory = "https://example.invalid/fhir";
    private const string Treatment = "T-TREAT";

    // XCA protocol and transaction are different concepts. XCDR is in the
    // Sequoia extension to the R4 value set, with a different code system.
    private static readonly (string System, string Code, string Transaction, string UseCase)[] s_bindings =
    [
        (ConnectionType, "ihe-xcpd", "XCPD ITI-55", "QueryBasedDocumentExchange"),
        (ConnectionType, "ihe-xca", "XCA ITI-38", "QueryBasedDocumentExchange"),
        (ConnectionType, "ihe-xca", "XCA ITI-39", "QueryBasedDocumentExchange"),
        (SequoiaConnectionType, "ihe-xcdr", "XCDR ITI-80", "PushBasedDocumentSubmission"),
        (ConnectionType, "hl7-fhir-rest", "FHIR REST", "FHIRBasedExchange"),
    ];

    public static FhirOrganization CreateOrganization(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        var binding = s_bindings[index % s_bindings.Length];
        string location = Key("loc", index);
        var address = CreateAddress(index);
        address.Extensions =
        [
            new()
            {
                Url = SequoiaLocationExt,
                ValueReference = new() { Reference = new() { Value = "#" + location } },
            },
        ];
        return new()
        {
            Id = new() { Value = OrganizationId(index) },
            Meta = new() { LastUpdated = new() { Value = Snapshot } },
            Contained =
            [
                new()
                {
                    Location = new()
                    {
                        Id = new() { Value = location },
                        Name = new() { Value = string.Create(CultureInfo.InvariantCulture, $"Synthetic Campus #{index + 1:D5}") },
                        Address = CreateAddress(index),
                        Position = new()
                        {
                            Longitude = new() { Value = -95.0000m - ((index % 100) * 0.01m) },
                            Latitude = new() { Value = 35.0000m + ((index % 100) * 0.01m) },
                        },
                    },
                },
            ],
            Extensions =
            [
                new() { Url = SequoiaDomainsExt, ValueCoding = Coding(SequoiaDomainCode, "RCE") },
                new()
                {
                    Url = SequoiaManagingOrgExt,
                    ValueReference = new() { Reference = new() { Value = "Organization/" + OrganizationId(index) } },
                },
                Concept(SequoiaUseCasesExt, SequoiaUseCaseCode, binding.UseCase),
                Concept(SequoiaTransactionExt, SequoiaTransactionCode, binding.Transaction),
                Concept(SequoiaPurposesOfUseExt, SequoiaPurposeCode, Treatment),
            ],
            Identifiers =
            [
                Identifier("HCID", 1, index),
                Identifier("TEFCAID", 2, index),
                new() { System = new() { Value = UsNpi }, Value = new() { Value = SyntheticNpi(index) } },
            ],
            Active = new() { Value = true },
            Types =
            [
                new() { Codings = [Coding("http://terminology.hl7.org/CodeSystem/organization-type", "prov")] },
                new() { Codings = [Coding(SequoiaOrgType, "Participant")] },
            ],
            Name = new() { Value = string.Create(CultureInfo.InvariantCulture, $"Synthetic Regional Clinic #{index + 1:D4}") },
            Aliases = [new() { Value = string.Create(CultureInfo.InvariantCulture, $"SRC-{index + 1:D4}") }],
            Telecoms =
            [
                new()
                {
                    System = new() { Value = "phone" },
                    Value = new() { Value = string.Create(CultureInfo.InvariantCulture, $"+1-555-014-{index % 10000:D4}") },
                    Use = new() { Value = "work" },
                },
            ],
            Addresses = [address],
            PartOf = new()
            {
                Reference = new() { Value = "Organization/org-parent-qhin" },
                Display = new() { Value = "Synthetic Parent QHIN" },
            },
            Endpoints = [new() { Reference = new() { Value = "Endpoint/" + Key("ep", index) } }],
        };
    }

    public static FhirEndpoint CreateEndpoint(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        var binding = s_bindings[index % s_bindings.Length];
        string id = Key("ep", index);
        List<FhirExtension> extensions =
        [
            Concept(SequoiaTransactionExt, SequoiaTransactionCode, binding.Transaction),
            Concept(SequoiaPurposesOfUseExt, SequoiaPurposeCode, Treatment),
        ];
        if (binding.Code is "hl7-fhir-rest")
            extensions.Add(new() { Url = SequoiaVersionExt, ValueString = new() { Value = "4.0.1" } });
        return new()
        {
            Id = new() { Value = id },
            Meta = new() { LastUpdated = new() { Value = Snapshot } },
            Extensions = extensions,
            Identifiers = [Identifier("HCID", 1, index)],
            Status = new() { Value = "active" },
            ConnectionType = Coding(binding.System, binding.Code),
            Name = new() { Value = $"Synthetic {binding.Transaction} Endpoint {id}" },
            ManagingOrganization = new() { Reference = new() { Value = "Organization/" + OrganizationId(index) } },
            PayloadTypes =
            [
                new() { Codings = [Coding("http://terminology.hl7.org/CodeSystem/v3-NullFlavor", "NI")] },
            ],
            PayloadMimeTypes = [new() { Value = "application/xml" }, new() { Value = FhirXmlMediaType }],
            Address = new() { Value = $"{Directory}/gateway/{binding.Code}/{id}" },
        };
    }

    /// <summary>
    /// Exercise a contained endpoint. Include a previously assigned fictional TEFCAID
    /// for a published entity. Omit it on first submission for a new logical entity.
    /// </summary>
    public static FhirOrganization CreateDirectoryNode(int index, bool hasAssignedTefcaId)
    {
        var org = CreateOrganization(index);
        if (!hasAssignedTefcaId)
            org.Identifiers!.RemoveAll(id => id.Type?.Codings?[0].Code?.Value is "TEFCAID");
        var endpoint = CreateEndpoint(index);
        endpoint.Meta = null;
        endpoint.ManagingOrganization = new() { Reference = new() { Value = "#" } };
        endpoint.Contacts = [HelpDesk()];
        endpoint.Period = new()
        {
            Start = new() { Value = "2026-01-01" },
            End = new() { Value = "2027-01-01" },
        };
        endpoint.Headers = [new() { Value = "X-Example: synthetic" }];
        org.Contained!.Add(new() { Endpoint = endpoint });
        org.Endpoints = [new() { Reference = new() { Value = "#" + endpoint.Id!.Value } }];
        org.Contacts =
        [
            new()
            {
                Purpose = new()
                {
                    Codings = [Coding("http://terminology.hl7.org/CodeSystem/contactentity-type", "ADMIN")],
                },
                Name = new() { Use = new() { Value = "official" }, Text = new() { Value = "Example, Alex" } },
                Telecoms =
                [
                    new() { System = new() { Value = "phone" }, Value = new() { Value = "202-555-0101" } },
                    HelpDesk(),
                ],
            },
        ];
        org.Text = new() { Status = new() { Value = "generated" }, Div = org.Name!.Value };
        return org;
    }

    /// <summary>
    /// A single complete search page. The size counts both matches and included endpoints.
    /// Total counts matching organizations. The self link preserves the requested page limit.
    /// </summary>
    public static FhirBundle CreateDirectoryBundle(int entryCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(entryCount);
        var entries = new List<FhirBundleEntry>(entryCount);
        int matches = 0;
        for (int i = 0; i < entryCount; i++)
        {
            int resourceIndex = i / 2;
            if ((i & 1) == 0)
            {
                var org = CreateOrganization(resourceIndex);
                entries.Add(new()
                {
                    FullUrl = new() { Value = $"{Directory}/Organization/{org.Id!.Value}" },
                    Resource = new() { Organization = org },
                    Search = new() { Mode = new() { Value = "match" } },
                });
                matches++;
            }
            else
            {
                var endpoint = CreateEndpoint(resourceIndex);
                entries.Add(new()
                {
                    FullUrl = new() { Value = $"{Directory}/Endpoint/{endpoint.Id!.Value}" },
                    Resource = new() { Endpoint = endpoint },
                    Search = new() { Mode = new() { Value = "include" } },
                });
            }
        }

        return new()
        {
            Id = new() { Value = string.Create(CultureInfo.InvariantCulture, $"bundle-dir-{entryCount}") },
            Meta = new() { LastUpdated = new() { Value = Snapshot } },
            Type = new() { Value = "searchset" },
            Timestamp = new() { Value = Snapshot },
            Total = new() { Value = matches },
            Links =
            [
                new()
                {
                    Relation = new() { Value = "self" },
                    Url = new() { Value = string.Create(CultureInfo.InvariantCulture,
                        $"{Directory}/Organization?_include=Organization:endpoint&_count={entryCount}") },
                },
            ],
            Entries = entries,
        };
    }

    private static string OrganizationId(int index) =>
        string.Create(CultureInfo.InvariantCulture, $"{HcidBranch}{index + 1}");

    // Fictional example values only. The CMS Luhn check includes a fixed 80840 prefix.
    private static string SyntheticNpi(int index)
    {
        int stem = 100_000_000 + (23_456_789 + (index % 100_000_000)) % 100_000_000;
        int sum = 24;
        bool twice = true;
        for (int n = stem; n > 0; n /= 10)
        {
            int digit = (n % 10) * (twice ? 2 : 1);
            sum += digit > 9 ? digit - 9 : digit;
            twice = !twice;
        }
        return string.Create(CultureInfo.InvariantCulture, $"{stem}{(10 - sum % 10) % 10}");
    }

    private static string Key(string prefix, int index) =>
        string.Create(CultureInfo.InvariantCulture, $"{prefix}-{index + 1:D5}");

    private static FhirCoding Coding(string system, string code) =>
        new() { System = new() { Value = system }, Code = new() { Value = code } };

    private static FhirExtension Concept(string url, string system, string code) =>
        new() { Url = url, ValueCodeableConcept = new() { Codings = [Coding(system, code)] } };

    private static FhirIdentifier Identifier(string type, int branch, int index) => new()
    {
        Type = new() { Codings = [Coding(SequoiaIdentifierCode, type)] },
        System = new() { Value = "urn:ietf:rfc:3986" },
        Value = new() { Value = string.Create(CultureInfo.InvariantCulture, $"{SyntheticOidPrefix}{branch}.{index + 1}") },
    };

    private static FhirContactPoint HelpDesk() =>
        new() { System = new() { Value = "email" }, Value = new() { Value = "service@example.invalid" } };

    private static FhirAddress CreateAddress(int index) => new()
    {
        Use = new() { Value = "work" },
        Text = new() { Value = string.Create(CultureInfo.InvariantCulture,
            $"{100 + index} Synthetic Directory Pkwy, Suite 100, Testville, WA 00003, US") },
        Lines = [new() { Value = string.Create(CultureInfo.InvariantCulture, $"{100 + index} Synthetic Directory Pkwy, Suite 100") }],
        City = new() { Value = "Testville" },
        State = new() { Value = "WA" },
        PostalCode = new() { Value = "00003" },
        Country = new() { Value = "US" },
    };
}
