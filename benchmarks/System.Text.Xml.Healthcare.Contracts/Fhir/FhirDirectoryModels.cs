using System.Text.Xml.Serialization;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlIgnore = System.Xml.Serialization.XmlIgnoreAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;

namespace System.Text.Xml.Healthcare.Contracts.Fhir;

// -------------------------------------------------------------------------
// Core FHIR R4 XML Value-in-Attribute Primitive Wrappers (<field value="..."/>)
// -------------------------------------------------------------------------

// Keep the primitive shape finite so generated reads and writes can handle the
// entire bundle. A primitive can omit value when an extension supplies the reason.
internal static class FhirLexical
{
    internal static string? Optional(string? value)
    {
        if (value is not null) ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return value;
    }
}

public sealed class FhirString
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set => field = FhirLexical.Optional(value); }

    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string? Value { get; set => field = FhirLexical.Optional(value); }

    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirPrimitiveExtension>? Extensions { get; set; }
}

public sealed class FhirId
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set => field = FhirLexical.Optional(value); }

    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string? Value { get; set => field = FhirLexical.Optional(value); }

    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirPrimitiveExtension>? Extensions { get; set; }
}

public sealed class FhirUri
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set => field = FhirLexical.Optional(value); }

    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string? Value { get; set => field = FhirLexical.Optional(value); }

    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirPrimitiveExtension>? Extensions { get; set; }
}

public sealed class FhirUrl
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set => field = FhirLexical.Optional(value); }

    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string? Value { get; set => field = FhirLexical.Optional(value); }

    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirPrimitiveExtension>? Extensions { get; set; }
}

public sealed class FhirCode
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set => field = FhirLexical.Optional(value); }

    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string? Value { get; set => field = FhirLexical.Optional(value); }

    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirPrimitiveExtension>? Extensions { get; set; }
}

public sealed class FhirInstant
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set => field = FhirLexical.Optional(value); }

    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string? Value { get; set => field = FhirLexical.Optional(value); }

    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirPrimitiveExtension>? Extensions { get; set; }
}

public sealed class FhirBoolean
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set => field = FhirLexical.Optional(value); }

    [BclXmlIgnore]
    [XmlAttribute("value")]
    public bool? Value { get; set; }

    // System.Xml.Serialization does not support nullable value types as attributes.
    [BclXmlAttribute("value")]
    [XmlIgnore]
    public string? AttributeValue
    {
        get => Value is { } v ? System.Xml.XmlConvert.ToString(v) : null;
        set => Value = value is null ? null : System.Xml.XmlConvert.ToBoolean(value);
    }

    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirPrimitiveExtension>? Extensions { get; set; }
}

public sealed class FhirDecimal
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set => field = FhirLexical.Optional(value); }

    [BclXmlIgnore]
    [XmlAttribute("value")]
    public decimal? Value { get; set; }

    // System.Xml.Serialization does not support nullable value types as attributes.
    [BclXmlAttribute("value")]
    [XmlIgnore]
    public string? AttributeValue
    {
        get => Value is { } v ? System.Xml.XmlConvert.ToString(v) : null;
        set => Value = value is null ? null : System.Xml.XmlConvert.ToDecimal(value);
    }

    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirPrimitiveExtension>? Extensions { get; set; }
}

public sealed class FhirUnsignedInt
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set => field = FhirLexical.Optional(value); }

    [BclXmlIgnore]
    [XmlAttribute("value")]
    public int? Value
    {
        get;
        set
        {
            if (value is < 0) throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    }

    // System.Xml.Serialization does not support nullable value types as attributes.
    [BclXmlAttribute("value")]
    [XmlIgnore]
    public string? AttributeValue
    {
        get => Value is { } v ? System.Xml.XmlConvert.ToString(v) : null;
        set => Value = value is null ? null : System.Xml.XmlConvert.ToInt32(value);
    }

    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirPrimitiveExtension>? Extensions { get; set; }
}

// Terminal primitive extension values avoid a recursive DTO graph. This subset
// includes data-absent-reason (valueCode), text and URI values.
public sealed class FhirPrimitiveExtension
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set => field = FhirLexical.Optional(value); }

    [BclXmlAttribute("url")]
    [XmlAttribute("url")]
    [XmlRequired]
    public string Url { get; set => field = FhirLexical.Optional(value) ?? throw new ArgumentNullException(nameof(value)); } = null!;

    [BclXmlElement("valueCode", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueCode", Namespace = FhirNamespaces.Fhir)]
    public FhirExtensionValue? ValueCode { get; set; }

    [BclXmlElement("valueString", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueString", Namespace = FhirNamespaces.Fhir)]
    public FhirExtensionValue? ValueString { get; set; }

    [BclXmlElement("valueUri", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueUri", Namespace = FhirNamespaces.Fhir)]
    public FhirExtensionValue? ValueUri { get; set; }
}

public sealed class FhirExtensionValue
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set => field = FhirLexical.Optional(value); }

    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string? Value { get; set => field = FhirLexical.Optional(value); }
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

    [BclXmlElement("type", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("type", Namespace = FhirNamespaces.Fhir)]
    public FhirCodeableConcept? Type { get; set; }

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
    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirExtension>? Extensions { get; set; }

    [BclXmlElement("use", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("use", Namespace = FhirNamespaces.Fhir)]
    public FhirCode? Use { get; set; }

    [BclXmlElement("text", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("text", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Text { get; set; }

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
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set => field = FhirLexical.Optional(value); }

    [BclXmlAttribute("url")]
    [XmlAttribute("url")]
    [XmlRequired]
    public string Url { get; set => field = FhirLexical.Optional(value) ?? throw new ArgumentNullException(nameof(value)); } = null!;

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

    [BclXmlElement("valueCoding", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueCoding", Namespace = FhirNamespaces.Fhir)]
    public FhirCoding? ValueCoding { get; set; }

    [BclXmlElement("valueReference", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueReference", Namespace = FhirNamespaces.Fhir)]
    public FhirReference? ValueReference { get; set; }
}

public sealed class FhirSubExtension
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set => field = FhirLexical.Optional(value); }

    [BclXmlAttribute("url")]
    [XmlAttribute("url")]
    [XmlRequired]
    public string Url { get; set => field = FhirLexical.Optional(value) ?? throw new ArgumentNullException(nameof(value)); } = null!;

    [BclXmlElement("extension", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("extension", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirPrimitiveExtension>? Extensions { get; set; }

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

    [BclXmlElement("valueCoding", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueCoding", Namespace = FhirNamespaces.Fhir)]
    public FhirCoding? ValueCoding { get; set; }

    [BclXmlElement("valueReference", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("valueReference", Namespace = FhirNamespaces.Fhir)]
    public FhirReference? ValueReference { get; set; }
}

// -------------------------------------------------------------------------
// Sequoia Project Healthcare Directory FHIR R4 Resources
// -------------------------------------------------------------------------

public sealed class FhirPeriod
{
    [BclXmlElement("start", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("start", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Start { get; set; }

    [BclXmlElement("end", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("end", Namespace = FhirNamespaces.Fhir)]
    public FhirString? End { get; set; }
}

public sealed class FhirHumanName
{
    [BclXmlElement("use", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("use", Namespace = FhirNamespaces.Fhir)]
    public FhirCode? Use { get; set; }

    [BclXmlElement("text", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("text", Namespace = FhirNamespaces.Fhir)]
    public FhirString? Text { get; set; }
}

public sealed class FhirOrganizationContact
{
    [BclXmlElement("purpose", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("purpose", Namespace = FhirNamespaces.Fhir)]
    public FhirCodeableConcept? Purpose { get; set; }

    [BclXmlElement("name", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("name", Namespace = FhirNamespaces.Fhir)]
    public FhirHumanName? Name { get; set; }

    [BclXmlElement("telecom", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("telecom", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirContactPoint>? Telecoms { get; set; }

    [BclXmlElement("address", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("address", Namespace = FhirNamespaces.Fhir)]
    public FhirAddress? Address { get; set; }
}

// Synthetic Directory narratives use a single XHTML div with plain text.
public sealed class FhirNarrative
{
    [BclXmlElement("status", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("status", Namespace = FhirNamespaces.Fhir)]
    public FhirCode? Status { get; set; }

    [BclXmlElement("div", Namespace = FhirNamespaces.Xhtml)]
    [XmlElement("div", Namespace = FhirNamespaces.Xhtml)]
    public string? Div { get; set; }
}

public sealed class FhirEntrySearch
{
    [BclXmlElement("mode", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("mode", Namespace = FhirNamespaces.Fhir)]
    public FhirCode? Mode { get; set; }

    [BclXmlElement("score", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("score", Namespace = FhirNamespaces.Fhir)]
    public FhirDecimal? Score { get; set; }
}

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

    [BclXmlElement("contact", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("contact", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirContactPoint>? Contacts { get; set; }

    [BclXmlElement("period", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("period", Namespace = FhirNamespaces.Fhir)]
    public FhirPeriod? Period { get; set; }

    [BclXmlElement("payloadType", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("payloadType", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirCodeableConcept>? PayloadTypes { get; set; }

    [BclXmlElement("payloadMimeType", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("payloadMimeType", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirCode>? PayloadMimeTypes { get; set; }

    [BclXmlElement("address", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("address", Namespace = FhirNamespaces.Fhir)]
    public FhirUrl? Address { get; set; }

    [BclXmlElement("header", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("header", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirString>? Headers { get; set; }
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

    [BclXmlElement("text", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("text", Namespace = FhirNamespaces.Fhir)]
    public FhirNarrative? Text { get; set; }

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

    [BclXmlElement("contact", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("contact", Namespace = FhirNamespaces.Fhir, IsUnwrapped = true)]
    public List<FhirOrganizationContact>? Contacts { get; set; }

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

    [BclXmlElement("timestamp", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("timestamp", Namespace = FhirNamespaces.Fhir)]
    public FhirInstant? Timestamp { get; set; }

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

    [BclXmlElement("search", Namespace = FhirNamespaces.Fhir)]
    [XmlElement("search", Namespace = FhirNamespaces.Fhir)]
    public FhirEntrySearch? Search { get; set; }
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
