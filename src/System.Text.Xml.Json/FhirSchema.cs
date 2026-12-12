using System.Buffers.Text;
using System.Text.Json;

namespace System.Text.Xml.Json;

internal enum FhirKind
{
    String, Boolean, Decimal, Unsigned, Integer,
    Attribute, Resource, Bundle, Organization, Endpoint, Location, Entry, Link, Meta,
    Narrative, Xhtml, Identifier, Contact, Address, Reference, Concept, Coding, Position, Extension, PrimitiveInfo,
    Search, OrganizationContact, HumanName, Period,
}

internal sealed class FhirField(string name, FhirKind kind = FhirKind.String, bool repeats = false)
{
    internal string Name { get; } = name;
    internal XmlEncodedText XmlName { get; } = XmlEncodedText.EncodeName(name);
    internal JsonEncodedText Key { get; } = JsonEncodedText.Encode(name);
    internal JsonEncodedText InfoKey { get; } = JsonEncodedText.Encode("_" + name);
    internal FhirKind Kind { get; } = kind;
    internal bool Repeats { get; } = repeats;
    internal bool Primitive => Kind <= FhirKind.Integer;
}

// Ordered XML members for the supported R4 directory profile. Cardinality,
// primitive type and attribute placement depend on the parent (not just the name).
internal static class FhirSchema
{
    internal const string Namespace = "http://hl7.org/fhir";
    internal const string Xhtml = "http://www.w3.org/1999/xhtml";
    private static readonly FhirField s_id = new("id", FhirKind.Attribute);
    private static readonly FhirField s_extension = new("extension", FhirKind.Extension, true);
    private static readonly FhirField[] s_domain =
    [
        new("id"), new("meta", FhirKind.Meta), new("implicitRules"), new("language"),
        new("text", FhirKind.Narrative), new("contained", FhirKind.Resource, true), s_extension,
    ];
    private static readonly Dictionary<FhirKind, FhirField[]> s_members = new()
    {
        [FhirKind.Bundle] =
        [
            new("id"), new("meta", FhirKind.Meta), new("implicitRules"), new("language"),
            new("identifier", FhirKind.Identifier), new("type"), new("timestamp"), new("total", FhirKind.Unsigned),
            new("link", FhirKind.Link, true), new("entry", FhirKind.Entry, true),
        ],
        [FhirKind.Entry] =
        [
            s_id, s_extension, new("link", FhirKind.Link, true), new("fullUrl"),
            new("resource", FhirKind.Resource), new("search", FhirKind.Search),
        ],
        [FhirKind.Search] = [s_id, s_extension, new("mode"), new("score", FhirKind.Decimal)],
        [FhirKind.Link] = [s_id, s_extension, new("relation"), new("url")],
        [FhirKind.Organization] =
        [
            ..s_domain, new("identifier", FhirKind.Identifier, true), new("active", FhirKind.Boolean),
            new("type", FhirKind.Concept, true), new("name"), new("alias", repeats: true),
            new("telecom", FhirKind.Contact, true), new("address", FhirKind.Address, true),
            new("partOf", FhirKind.Reference), new("contact", FhirKind.OrganizationContact, true),
            new("endpoint", FhirKind.Reference, true),
        ],
        [FhirKind.OrganizationContact] =
        [
            s_id, s_extension, new("purpose", FhirKind.Concept), new("name", FhirKind.HumanName),
            new("telecom", FhirKind.Contact, true), new("address", FhirKind.Address),
        ],
        [FhirKind.Endpoint] =
        [
            ..s_domain, new("identifier", FhirKind.Identifier, true), new("status"), new("connectionType", FhirKind.Coding),
            new("name"), new("managingOrganization", FhirKind.Reference), new("contact", FhirKind.Contact, true),
            new("period", FhirKind.Period), new("payloadType", FhirKind.Concept, true),
            new("payloadMimeType", repeats: true),
            new("address"), new("header", repeats: true),
        ],
        [FhirKind.Location] =
        [
            ..s_domain, new("identifier", FhirKind.Identifier, true), new("status"), new("operationalStatus", FhirKind.Coding),
            new("name"), new("alias", repeats: true), new("description"), new("mode"), new("type", FhirKind.Concept, true),
            new("telecom", FhirKind.Contact, true), new("address", FhirKind.Address), new("physicalType", FhirKind.Concept),
            new("position", FhirKind.Position), new("managingOrganization", FhirKind.Reference),
            new("partOf", FhirKind.Reference), new("availabilityExceptions"), new("endpoint", FhirKind.Reference, true),
        ],
        [FhirKind.Meta] =
        [
            s_id, s_extension, new("versionId"), new("lastUpdated"), new("source"), new("profile", repeats: true),
            new("security", FhirKind.Coding, true), new("tag", FhirKind.Coding, true),
        ],
        [FhirKind.Narrative] = [s_id, s_extension, new("status"), new("div", FhirKind.Xhtml)],
        [FhirKind.Identifier] =
        [
            s_id, s_extension, new("use"), new("type", FhirKind.Concept), new("system"), new("value"), new("assigner", FhirKind.Reference),
        ],
        [FhirKind.Period] = [s_id, s_extension, new("start"), new("end")],
        [FhirKind.HumanName] =
        [
            s_id, s_extension, new("use"), new("text"), new("family"), new("given", repeats: true),
            new("prefix", repeats: true), new("suffix", repeats: true), new("period", FhirKind.Period),
        ],
        [FhirKind.Contact] = [s_id, s_extension, new("system"), new("value"), new("use"), new("rank", FhirKind.Unsigned)],
        [FhirKind.Address] =
        [
            s_id, s_extension, new("use"), new("type"), new("text"), new("line", repeats: true),
            new("city"), new("district"), new("state"), new("postalCode"), new("country"),
        ],
        [FhirKind.Reference] =
        [
            s_id, s_extension, new("reference"), new("type"), new("identifier", FhirKind.Identifier), new("display"),
        ],
        [FhirKind.Concept] = [s_id, s_extension, new("coding", FhirKind.Coding, true), new("text")],
        [FhirKind.Coding] =
        [
            s_id, s_extension, new("system"), new("version"), new("code"), new("display"), new("userSelected", FhirKind.Boolean),
        ],
        [FhirKind.Position] =
        [
            s_id, s_extension, new("longitude", FhirKind.Decimal), new("latitude", FhirKind.Decimal), new("altitude", FhirKind.Decimal),
        ],
        [FhirKind.Extension] =
        [
            s_id, new("url", FhirKind.Attribute), s_extension, new("valueString"), new("valueCode"),
            new("valueUri"), new("valueUrl"), new("valueBoolean", FhirKind.Boolean), new("valueId"), new("valueDate"),
            new("valueDateTime"), new("valueDecimal", FhirKind.Decimal), new("valueInteger", FhirKind.Integer),
            new("valueUnsignedInt", FhirKind.Unsigned), new("valueCodeableConcept", FhirKind.Concept),
            new("valueCoding", FhirKind.Coding), new("valueReference", FhirKind.Reference),
        ],
        [FhirKind.PrimitiveInfo] = [s_id, s_extension],
    };

    internal static FhirField[] Members(FhirKind kind) => s_members[kind];

    internal static FhirKind Resource(string name) => name switch
    {
        "Bundle" => FhirKind.Bundle,
        "Organization" => FhirKind.Organization,
        "Endpoint" => FhirKind.Endpoint,
        "Location" => FhirKind.Location,
        _ => throw new InvalidDataException("Unsupported FHIR R4 directory resource."),
    };

    internal static void CheckObject(FhirKind kind, ulong seen)
    {
        if (seen == 0) throw new InvalidDataException("Empty FHIR element.");
        if (kind == FhirKind.Extension)
        {
            // Index 1 is url. Exactly one of the remaining fields represents
            // nested extensions or a single choice of value[x].
            if ((seen & 2) == 0 || !Numerics.BitOperations.IsPow2(seen >> 2))
                throw new InvalidDataException("An extension requires a URL and either nested extensions or one value.");
        }
        if (kind == FhirKind.Narrative && (seen & 12) != 12)
            throw new InvalidDataException("Narrative requires status and an XHTML div.");
    }

    internal static bool HasContent(ReadOnlySpan<byte> value) => !value.Trim(" \t\r\n"u8).IsEmpty;

    internal static void CheckValue(FhirKind kind, ReadOnlySpan<byte> bytes)
    {
        if (!HasContent(bytes)) throw new InvalidDataException("Empty FHIR primitive.");
        if (kind == FhirKind.String) return;
        if (kind == FhirKind.Boolean)
        {
            if (bytes.SequenceEqual("true"u8) || bytes.SequenceEqual("false"u8)) return;
            throw new InvalidDataException("Invalid FHIR boolean.");
        }

        var number = new Utf8JsonReader(bytes);
        if (!number.Read() || number.TokenType != JsonTokenType.Number || number.ValueSpan.Length != bytes.Length)
            throw new InvalidDataException("Invalid FHIR numeric literal.");
        if (kind == FhirKind.Decimal) return;
        if (!Utf8Parser.TryParse(bytes, out int n, out int length) || length != bytes.Length ||
            (kind == FhirKind.Unsigned && (n < 0 || bytes[0] == '-')))
            throw new InvalidDataException("Invalid FHIR integer.");
    }
}
