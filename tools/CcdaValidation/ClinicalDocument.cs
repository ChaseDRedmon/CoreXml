using System.Text.Xml;
using System.Text.Xml.Serialization;
using static CcdaValidation.CdaNamespaces;

namespace CcdaValidation;

internal static class CdaNamespaces
{
    internal const string Cda = "urn:hl7-org:v3";
    internal const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
}

// This profile has a namespaced xsi:type attribute. Exercise the generated
// metadata contract directly, including the nested DTOs reached from the root.
[XmlSourceGenerationOptions(
    GenerationMode = XmlSourceGenerationMode.Metadata,
    DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow)]
[XmlSerializable(typeof(ClinicalDocument))]
public sealed partial class CcdContext : XmlSerializerContext;

[XmlRoot("ClinicalDocument", Namespace = Cda)]
public sealed class ClinicalDocument
{
    [XmlElement("realmCode", Namespace = Cda)]
    public CodedValue? RealmCode { get; set; }

    [XmlElement("typeId", Namespace = Cda)]
    public Identifier? TypeId { get; set; }

    [XmlElement("templateId", Namespace = Cda, IsUnwrapped = true)]
    public List<Identifier> TemplateIds { get; set; } = [];

    [XmlElement("id", Namespace = Cda)]
    public Identifier? Id { get; set; }

    [XmlElement("code", Namespace = Cda)]
    public CodedValue? Code { get; set; }

    [XmlElement("title", Namespace = Cda)]
    public string? Title { get; set; }

    [XmlElement("effectiveTime", Namespace = Cda)]
    public Timestamp? EffectiveTime { get; set; }

    [XmlElement("confidentialityCode", Namespace = Cda)]
    public CodedValue? ConfidentialityCode { get; set; }

    [XmlElement("languageCode", Namespace = Cda)]
    public CodedValue? LanguageCode { get; set; }

    [XmlElement("recordTarget", Namespace = Cda)]
    public RecordTarget? RecordTarget { get; set; }

    [XmlElement("author", Namespace = Cda)]
    public Author? Author { get; set; }

    [XmlElement("custodian", Namespace = Cda)]
    public Custodian? Custodian { get; set; }

    [XmlElement("documentationOf", Namespace = Cda)]
    public Documentation? DocumentationOf { get; set; }

    [XmlElement("component", Namespace = Cda)]
    public DocumentComponent? Component { get; set; }
}

public sealed class Identifier
{
    [XmlAttribute("root")]
    public string? Root { get; set; }

    [XmlAttribute("extension")]
    public string? Extension { get; set; }
}

public sealed class CodedValue
{
    [XmlAttribute("code")]
    public string? Code { get; set; }

    [XmlAttribute("codeSystem")]
    public string? CodeSystem { get; set; }

    [XmlAttribute("nullFlavor")]
    public string? NullFlavor { get; set; }
}

public sealed class Timestamp
{
    // Keep CDA precision and the original offset. Calendar dates and instants
    // can have different lexical precision even within one document.
    [XmlAttribute("value")]
    public string? Value { get; set; }
}

public sealed class Contact
{
    [XmlAttribute("use")]
    public string? Use { get; set; }

    [XmlAttribute("nullFlavor")]
    public string? NullFlavor { get; set; }
}

public sealed class RecordTarget
{
    [XmlElement("patientRole", Namespace = Cda)]
    public PatientRole? PatientRole { get; set; }
}

public sealed class PatientRole
{
    [XmlElement("id", Namespace = Cda)]
    public Identifier? Id { get; set; }

    [XmlElement("addr", Namespace = Cda)]
    public Contact? Address { get; set; }

    [XmlElement("telecom", Namespace = Cda)]
    public Contact? Telecom { get; set; }

    [XmlElement("patient", Namespace = Cda)]
    public Patient? Patient { get; set; }
}

public sealed class Patient
{
    [XmlElement("name", Namespace = Cda)]
    public PersonName? Name { get; set; }

    [XmlElement("administrativeGenderCode", Namespace = Cda)]
    public CodedValue? AdministrativeGenderCode { get; set; }

    [XmlElement("birthTime", Namespace = Cda)]
    public Timestamp? BirthTime { get; set; }

    [XmlElement("maritalStatusCode", Namespace = Cda)]
    public CodedValue? MaritalStatusCode { get; set; }

    [XmlElement("raceCode", Namespace = Cda)]
    public CodedValue? RaceCode { get; set; }

    [XmlElement("ethnicGroupCode", Namespace = Cda)]
    public CodedValue? EthnicGroupCode { get; set; }
}

public sealed class PersonName
{
    [XmlElement("given", Namespace = Cda)]
    public string? Given { get; set; }

    [XmlElement("family", Namespace = Cda)]
    public string? Family { get; set; }
}

public sealed class Author
{
    [XmlElement("templateId", Namespace = Cda)]
    public Identifier? TemplateId { get; set; }

    [XmlElement("time", Namespace = Cda)]
    public Timestamp? Time { get; set; }

    [XmlElement("assignedAuthor", Namespace = Cda)]
    public AssignedAuthor? AssignedAuthor { get; set; }
}

public sealed class AssignedAuthor
{
    [XmlElement("id", Namespace = Cda)]
    public Identifier? Id { get; set; }

    [XmlElement("addr", Namespace = Cda)]
    public Contact? Address { get; set; }

    [XmlElement("telecom", Namespace = Cda)]
    public Contact? Telecom { get; set; }

    [XmlElement("assignedPerson", Namespace = Cda)]
    public AssignedPerson? AssignedPerson { get; set; }
}

public sealed class AssignedPerson
{
    [XmlElement("name", Namespace = Cda)]
    public PersonName? Name { get; set; }
}

public sealed class Custodian
{
    [XmlElement("assignedCustodian", Namespace = Cda)]
    public AssignedCustodian? AssignedCustodian { get; set; }
}

public sealed class AssignedCustodian
{
    [XmlElement("representedCustodianOrganization", Namespace = Cda)]
    public Organization? Organization { get; set; }
}

public sealed class Organization
{
    [XmlElement("id", Namespace = Cda)]
    public Identifier? Id { get; set; }

    [XmlElement("name", Namespace = Cda)]
    public string? Name { get; set; }

    [XmlElement("telecom", Namespace = Cda)]
    public Contact? Telecom { get; set; }

    [XmlElement("addr", Namespace = Cda)]
    public Contact? Address { get; set; }
}

public sealed class Documentation
{
    [XmlElement("serviceEvent", Namespace = Cda)]
    public ServiceEvent? ServiceEvent { get; set; }
}

public sealed class ServiceEvent
{
    [XmlAttribute("classCode")]
    public string? ClassCode { get; set; }

    [XmlElement("effectiveTime", Namespace = Cda)]
    public TimeInterval? EffectiveTime { get; set; }
}

public sealed class TimeInterval
{
    [XmlElement("low", Namespace = Cda)]
    public Timestamp? Low { get; set; }

    [XmlElement("high", Namespace = Cda)]
    public Timestamp? High { get; set; }
}
