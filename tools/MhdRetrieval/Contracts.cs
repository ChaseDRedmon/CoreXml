using System.Text.Xml;
using System.Text.Xml.Serialization;
using static MhdRetrieval.Profile;

namespace MhdRetrieval;

internal static class Profile
{
    internal const string Fhir = "http://hl7.org/fhir";
    internal const string Minimal = "https://profiles.ihe.net/ITI/MHD/StructureDefinition/IHE.MHD.Minimal.DocumentReference";
    internal const string Type = "https://profiles.ihe.net/ITI/MHD/CodeSystem/IHE.MHD.MHDIdentifierType";
    internal const string Media = "application/fhir+xml";
    internal const string Patient = "Patient/example";
    internal const string Query = "/fhir/DocumentReference?patient=" + Patient + "&status=current";
}

[XmlSourceGenerationOptions(
    DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow)]
[XmlSerializable(typeof(SearchResult))]
public sealed partial class MhdContext : XmlSerializerContext;

[XmlRoot("Bundle", Namespace = Fhir)]
public sealed class SearchResult
{
    [XmlElement("id", Namespace = Fhir)]
    public Primitive? Id { get; set; }

    [XmlElement("type", Namespace = Fhir)]
    public Primitive? Kind { get; set; }

    [XmlElement("total", Namespace = Fhir)]
    public Primitive? Total { get; set; }

    [XmlElement("link", Namespace = Fhir)]
    public SearchLink? Link { get; set; }

    [XmlElement("entry", Namespace = Fhir, IsUnwrapped = true)]
    public List<Entry> Entries { get; set; } = [];
}

public sealed class Primitive
{
    [XmlAttribute("value")]
    public string? Value { get; set; }
}

public sealed class SearchLink
{
    [XmlElement("relation", Namespace = Fhir)]
    public Primitive? Relation { get; set; }

    [XmlElement("url", Namespace = Fhir)]
    public Primitive? Url { get; set; }
}

public sealed class Entry
{
    [XmlElement("fullUrl", Namespace = Fhir)]
    public Primitive? FullUrl { get; set; }

    [XmlElement("resource", Namespace = Fhir)]
    public Resource? Resource { get; set; }

    [XmlElement("search", Namespace = Fhir)]
    public Search? Search { get; set; }
}

public sealed class Search
{
    [XmlElement("mode", Namespace = Fhir)]
    public Primitive? Mode { get; set; }
}

public sealed class Resource
{
    [XmlElement("DocumentReference", Namespace = Fhir)]
    public Reference? Document { get; set; }
}

public sealed class Reference
{
    [XmlElement("id", Namespace = Fhir)]
    public Primitive? Id { get; set; }

    [XmlElement("meta", Namespace = Fhir)]
    public ResourceMeta? Meta { get; set; }

    [XmlElement("masterIdentifier", Namespace = Fhir)]
    public Identifier? MasterIdentifier { get; set; }

    [XmlElement("status", Namespace = Fhir)]
    public Primitive? Status { get; set; }

    [XmlElement("subject", Namespace = Fhir)]
    public Subject? Subject { get; set; }

    [XmlElement("content", Namespace = Fhir, IsUnwrapped = true)]
    public List<Content> Content { get; set; } = [];
}

public sealed class ResourceMeta
{
    [XmlElement("profile", Namespace = Fhir)]
    public Primitive? Profile { get; set; }
}

public sealed class Identifier
{
    [XmlElement("type", Namespace = Fhir)]
    public Concept? Type { get; set; }

    [XmlElement("system", Namespace = Fhir)]
    public Primitive? System { get; set; }

    [XmlElement("value", Namespace = Fhir)]
    public Primitive? Value { get; set; }
}

public sealed class Concept
{
    [XmlElement("coding", Namespace = Fhir)]
    public Coding? Coding { get; set; }
}

public sealed class Coding
{
    [XmlElement("system", Namespace = Fhir)]
    public Primitive? System { get; set; }

    [XmlElement("code", Namespace = Fhir)]
    public Primitive? Code { get; set; }
}

public sealed class Subject
{
    [XmlElement("reference", Namespace = Fhir)]
    public Primitive? Reference { get; set; }
}

public sealed class Content
{
    [XmlElement("attachment", Namespace = Fhir)]
    public Attachment? Attachment { get; set; }
}

public sealed class Attachment
{
    [XmlElement("contentType", Namespace = Fhir)]
    public Primitive? MediaType { get; set; }

    [XmlElement("url", Namespace = Fhir)]
    public Primitive? Url { get; set; }
}
