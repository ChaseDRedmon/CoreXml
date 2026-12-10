using System.Text.Xml.Serialization;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;

namespace System.Text.Xml.Healthcare.Contracts.Fhir;

// -------------------------------------------------------------------------
// Core FHIR R4 XML Value-in-Attribute Primitive Wrappers (<field value="..."/>)
// -------------------------------------------------------------------------

public sealed class FhirString
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";
}

public sealed class FhirId
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";
}

public sealed class FhirUri
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";
}

public sealed class FhirUrl
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";
}

public sealed class FhirCode
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";
}

public sealed class FhirInstant
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";
}

public sealed class FhirBoolean
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public bool Value { get; set; }
}

public sealed class FhirDecimal
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public decimal Value { get; set; }
}

public sealed class FhirUnsignedInt
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public int Value { get; set; }
}

// -------------------------------------------------------------------------
// Shared FHIR R4 Complex Data Types & Sequoia Extensions
// -------------------------------------------------------------------------

public sealed class FhirMeta
{
    [BclXmlElement("lastUpdated", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("lastUpdated", Namespace = FhirNamespaces.Fhir)]
    public FhirInstant? LastUpdated { get; set; }

    [BclXmlElement("profile", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("profile", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirUri>? Profiles { get; set; }
}

public sealed class FhirCoding
{
    [BclXmlElement("system", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("system", Namespace = FhirNamespaces.Fhir)]
    public FhirUri? System { get; set; }

    [BclXmlElement("code", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("code", Namespace = FhirNamespaces.Fhir)]
    public FhirCode? Code { get; set; }

    [BclXmlElement("display", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("display", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Display { get; set; }
}

public sealed class FhirCodeableConcept
{
    [BclXmlElement("coding", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("coding", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirCoding>? Codings { get; set; }

    [BclXmlElement("text", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("text", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Text { get; set; }
}

public sealed class FhirIdentifier
{
    [BclXmlElement("use", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("use", Namespace = FhirNamespaces.Fhir)]
    public FhirCode? Use { get; set; }

    [BclXmlElement("system", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("system", Namespace = FhirNamespaces.Fhir)]
    public FhirUri? System { get; set; }

    [BclXmlElement("value", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("value", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Value { get; set; }
}

public sealed class FhirContactPoint
{
    [BclXmlElement("system", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("system", Namespace = FhirNamespaces.Fhir)]
    public FhirCode? System { get; set; }

    [BclXmlElement("value", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("value", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Value { get; set; }

    [BclXmlElement("use", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("use", Namespace = FhirNamespaces.Fhir)]
    public FhirCode? Use { get; set; }
}

public sealed class FhirAddress
{
    [BclXmlElement("use", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("use", Namespace = FhirNamespaces.Fhir)]
    public FhirCode? Use { get; set; }

    [BclXmlElement("line", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("line", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirString>? Lines { get; set; }

    [BclXmlElement("city", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("city", Namespace = FhirNamespaces.Fhir)]
    public FhirString? City { get; set; }

    [BclXmlElement("state", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("state", Namespace = FhirNamespaces.Fhir)]
    public FhirString? State { get; set; }

    [BclXmlElement("postalCode", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("postalCode", Namespace = FhirNamespaces.Fhir)]
    public FhirString? PostalCode { get; set; }

    [BclXmlElement("country", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("country", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Country { get; set; }
}

public sealed class FhirReference
{
    [BclXmlElement("reference", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("reference", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Reference { get; set; }

    [BclXmlElement("display", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("display", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Display { get; set; }
}

public sealed class FhirPosition
{
    [BclXmlElement("longitude", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("longitude", Namespace = FhirNamespaces.Fhir)]
    public FhirDecimal? Longitude { get; set; }

    [BclXmlElement("latitude", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("latitude", Namespace = FhirNamespaces.Fhir)]
    public FhirDecimal? Latitude { get; set; }
}

public sealed class FhirExtension
{
    [BclXmlAttribute("url")]
    [XmlAttribute("url")]
    public string Url { get; set; } = "";

    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirSubExtension>? Extensions { get; set; }

    [BclXmlElement("valueString", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueString", Namespace = FhirNamespaces.Fhir)]
    public FhirString? ValueString { get; set; }

    [BclXmlElement("valueCode", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueCode", Namespace = FhirNamespaces.Fhir)]
    public FhirCode? ValueCode { get; set; }

    [BclXmlElement("valueUri", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueUri", Namespace = FhirNamespaces.Fhir)]
    public FhirUri? ValueUri { get; set; }

    [BclXmlElement("valueBoolean", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueBoolean", Namespace = FhirNamespaces.Fhir)]
    public FhirBoolean? ValueBoolean { get; set; }

    [BclXmlElement("valueCodeableConcept", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueCodeableConcept", Namespace = FhirNamespaces.Fhir)]
    public FhirCodeableConcept? ValueCodeableConcept { get; set; }
}

public sealed class FhirSubExtension
{
    [BclXmlAttribute("url")]
    [XmlAttribute("url")]
    public string Url { get; set; } = "";

    [BclXmlElement("valueString", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueString", Namespace = FhirNamespaces.Fhir)]
    public FhirString? ValueString { get; set; }

    [BclXmlElement("valueCode", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueCode", Namespace = FhirNamespaces.Fhir)]
    public FhirCode? ValueCode { get; set; }

    [BclXmlElement("valueUri", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueUri", Namespace = FhirNamespaces.Fhir)]
    public FhirUri? ValueUri { get; set; }

    [BclXmlElement("valueBoolean", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueBoolean", Namespace = FhirNamespaces.Fhir)]
    public FhirBoolean? ValueBoolean { get; set; }

    [BclXmlElement("valueCodeableConcept", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueCodeableConcept", Namespace = FhirNamespaces.Fhir)]
    public FhirCodeableConcept? ValueCodeableConcept { get; set; }
}

// -------------------------------------------------------------------------
// Sequoia Project Healthcare Directory FHIR R4 Resources
// -------------------------------------------------------------------------

[BclXmlRoot("Location", Namespace = FhirNamespaces.Fhir)]
[XmlRoot("Location", Namespace = FhirNamespaces.Fhir)]
public sealed class FhirLocation
{
    [BclXmlElement("id", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("id", Namespace = FhirNamespaces.Fhir)]
    public FhirId? Id { get; set; }

    [BclXmlElement("name", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("name", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Name { get; set; }

    [BclXmlElement("address", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("address", Namespace = FhirNamespaces.Fhir)]
    public FhirAddress? Address { get; set; }

    [BclXmlElement("position", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("position", Namespace = FhirNamespaces.Fhir)]
    public FhirPosition? Position { get; set; }
}

[BclXmlRoot("Endpoint", Namespace = FhirNamespaces.Fhir)]
[XmlRoot("Endpoint", Namespace = FhirNamespaces.Fhir)]
public sealed class FhirEndpoint
{
    [BclXmlElement("id", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("id", Namespace = FhirNamespaces.Fhir)]
    public FhirId? Id { get; set; }

    [BclXmlElement("meta", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("meta", Namespace = FhirNamespaces.Fhir)]
    public FhirMeta? Meta { get; set; }

    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirExtension>? Extensions { get; set; }

    [BclXmlElement("identifier", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("identifier", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirIdentifier>? Identifiers { get; set; }

    [BclXmlElement("status", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("status", Namespace = FhirNamespaces.Fhir)]
    public FhirCode? Status { get; set; }

    [BclXmlElement("connectionType", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("connectionType", Namespace = FhirNamespaces.Fhir)]
    public FhirCoding? ConnectionType { get; set; }

    [BclXmlElement("name", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("name", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Name { get; set; }

    [BclXmlElement("managingOrganization", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("managingOrganization", Namespace = FhirNamespaces.Fhir)]
    public FhirReference? ManagingOrganization { get; set; }

    [BclXmlElement("payloadType", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("payloadType", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirCodeableConcept>? PayloadTypes { get; set; }

    [BclXmlElement("payloadMimeType", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("payloadMimeType", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirCode>? PayloadMimeTypes { get; set; }

    [BclXmlElement("address", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("address", Namespace = FhirNamespaces.Fhir)]
    public FhirUrl? Address { get; set; }
}

public sealed class FhirContainedResource
{
    [BclXmlElement("Location", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("Location", Namespace = FhirNamespaces.Fhir)]
    public FhirLocation? Location { get; set; }

    [BclXmlElement("Endpoint", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("Endpoint", Namespace = FhirNamespaces.Fhir)]
    public FhirEndpoint? Endpoint { get; set; }
}

[BclXmlRoot("Organization", Namespace = FhirNamespaces.Fhir)]
[XmlRoot("Organization", Namespace = FhirNamespaces.Fhir)]
public sealed class FhirOrganization
{
    [BclXmlElement("id", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("id", Namespace = FhirNamespaces.Fhir)]
    public FhirId? Id { get; set; }

    [BclXmlElement("meta", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("meta", Namespace = FhirNamespaces.Fhir)]
    public FhirMeta? Meta { get; set; }

    [BclXmlElement("contained", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("contained", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirContainedResource>? Contained { get; set; }

    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirExtension>? Extensions { get; set; }

    [BclXmlElement("identifier", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("identifier", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirIdentifier>? Identifiers { get; set; }

    [BclXmlElement("active", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("active", Namespace = FhirNamespaces.Fhir)]
    public FhirBoolean? Active { get; set; }

    [BclXmlElement("type", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("type", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirCodeableConcept>? Types { get; set; }

    [BclXmlElement("name", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("name", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Name { get; set; }

    [BclXmlElement("alias", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("alias", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirString>? Aliases { get; set; }

    [BclXmlElement("telecom", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("telecom", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirContactPoint>? Telecoms { get; set; }

    [BclXmlElement("address", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("address", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirAddress>? Addresses { get; set; }

    [BclXmlElement("partOf", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("partOf", Namespace = FhirNamespaces.Fhir)]
    public FhirReference? PartOf { get; set; }

    [BclXmlElement("endpoint", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("endpoint", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirReference>? Endpoints { get; set; }
}

[BclXmlRoot("Bundle", Namespace = FhirNamespaces.Fhir)]
[XmlRoot("Bundle", Namespace = FhirNamespaces.Fhir)]
public sealed class FhirBundle
{
    [BclXmlElement("id", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("id", Namespace = FhirNamespaces.Fhir)]
    public FhirId? Id { get; set; }

    [BclXmlElement("meta", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("meta", Namespace = FhirNamespaces.Fhir)]
    public FhirMeta? Meta { get; set; }

    [BclXmlElement("type", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("type", Namespace = FhirNamespaces.Fhir)]
    public FhirCode? Type { get; set; }

    [BclXmlElement("total", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("total", Namespace = FhirNamespaces.Fhir)]
    public FhirUnsignedInt? Total { get; set; }

    [BclXmlElement("link", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("link", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirBundleLink>? Links { get; set; }

    [BclXmlElement("entry", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("entry", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirBundleEntry>? Entries { get; set; }
}

public sealed class FhirBundleLink
{
    [BclXmlElement("relation", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("relation", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Relation { get; set; }

    [BclXmlElement("url", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("url", Namespace = FhirNamespaces.Fhir)]
    public FhirUri? Url { get; set; }
}

public sealed class FhirBundleEntry
{
    [BclXmlElement("fullUrl", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("fullUrl", Namespace = FhirNamespaces.Fhir)]
    public FhirUri? FullUrl { get; set; }

    [BclXmlElement("resource", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("resource", Namespace = FhirNamespaces.Fhir)]
    public FhirBundleResource? Resource { get; set; }
}

public sealed class FhirBundleResource
{
    [BclXmlElement("Organization", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("Organization", Namespace = FhirNamespaces.Fhir)]
    public FhirOrganization? Organization { get; set; }

    [BclXmlElement("Endpoint", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("Endpoint", Namespace = FhirNamespaces.Fhir)]
    public FhirEndpoint? Endpoint { get; set; }
}
