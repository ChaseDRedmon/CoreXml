using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Text.Xml.Serialization;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;

namespace System.Text.Xml.Healthcare.Contracts.Carequality;

/// <summary>
/// Clean-room dual-attributed DTO for HL7 C-CDA R2.1 <c>ClinicalDocument</c> (<c>urn:hl7-org:v3</c>)
/// covering CCD header metadata and structured clinical sections (Allergies, Medications, Problems,
/// Results/Labs, Encounters). 100% synthetic test/benchmark contract.
/// </summary>
[BclXmlRoot("ClinicalDocument", Namespace = CarequalityNamespaces.Hl7V3)]
[XmlRoot("ClinicalDocument", Namespace = CarequalityNamespaces.Hl7V3)]
public sealed class CcdaClinicalDocument
{
    [BclXmlElement("realmCode", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("realmCode", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? RealmCode { get; set; }

    [BclXmlElement("typeId", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("typeId", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7Identifier? TypeId { get; set; }

    [BclXmlElement("templateId", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("templateId", Namespace = CarequalityNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<Hl7Identifier>? TemplateIds { get; set; }

    [BclXmlElement("id", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7Identifier? Id { get; set; }

    [BclXmlElement("code", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("code", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? Code { get; set; }

    [BclXmlElement("title", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("title", Namespace = CarequalityNamespaces.Hl7V3)]
    public string Title { get; set; } = "";

    [BclXmlElement("effectiveTime", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("effectiveTime", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7ValueElement? EffectiveTime { get; set; }

    [BclXmlElement("confidentialityCode", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("confidentialityCode", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? ConfidentialityCode { get; set; }

    [BclXmlElement("languageCode", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("languageCode", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? LanguageCode { get; set; }

    [BclXmlElement("setId", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("setId", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7Identifier? SetId { get; set; }

    [BclXmlElement("versionNumber", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("versionNumber", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7ValueElement? VersionNumber { get; set; }

    [BclXmlElement("recordTarget", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("recordTarget", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaRecordTarget? RecordTarget { get; set; }

    [BclXmlElement("author", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("author", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaAuthor? Author { get; set; }

    [BclXmlElement("custodian", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("custodian", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaCustodian? Custodian { get; set; }

    [BclXmlElement("component", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("component", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaDocumentComponent? Component { get; set; }
}

public sealed class CcdaRecordTarget
{
    [BclXmlElement("patientRole", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("patientRole", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaPatientRole? PatientRole { get; set; }
}

public sealed class CcdaPatientRole
{
    [BclXmlElement("id", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = CarequalityNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<Hl7Identifier>? Ids { get; set; }

    [BclXmlElement("addr", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("addr", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7PostalAddress? Address { get; set; }

    [BclXmlElement("telecom", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("telecom", Namespace = CarequalityNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<Hl7Telecom>? Telecoms { get; set; }

    [BclXmlElement("patient", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("patient", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaPatient? Patient { get; set; }
}

public sealed class CcdaPatient
{
    [BclXmlElement("name", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("name", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7PersonName? Name { get; set; }

    [BclXmlElement("administrativeGenderCode", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("administrativeGenderCode", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? AdministrativeGenderCode { get; set; }

    [BclXmlElement("birthTime", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("birthTime", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7ValueElement? BirthTime { get; set; }

    [BclXmlElement("maritalStatusCode", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("maritalStatusCode", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? MaritalStatusCode { get; set; }

    [BclXmlElement("raceCode", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("raceCode", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? RaceCode { get; set; }

    [BclXmlElement("ethnicGroupCode", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("ethnicGroupCode", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? EthnicGroupCode { get; set; }
}

public sealed class CcdaAuthor
{
    [BclXmlElement("time", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("time", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7ValueElement? Time { get; set; }

    [BclXmlElement("assignedAuthor", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("assignedAuthor", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaAssignedAuthor? AssignedAuthor { get; set; }
}

public sealed class CcdaAssignedAuthor
{
    [BclXmlElement("id", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7Identifier? Id { get; set; }

    [BclXmlElement("code", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("code", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? Code { get; set; }

    [BclXmlElement("assignedPerson", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("assignedPerson", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaAssignedPerson? AssignedPerson { get; set; }

    [BclXmlElement("representedOrganization", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("representedOrganization", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7RepresentedOrganization? RepresentedOrganization { get; set; }
}

public sealed class CcdaAssignedPerson
{
    [BclXmlElement("name", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("name", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7PersonName? Name { get; set; }
}

public sealed class CcdaCustodian
{
    [BclXmlElement("assignedCustodian", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("assignedCustodian", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaAssignedCustodian? AssignedCustodian { get; set; }
}

public sealed class CcdaAssignedCustodian
{
    [BclXmlElement("representedCustodianOrganization", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("representedCustodianOrganization", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7RepresentedOrganization? RepresentedCustodianOrganization { get; set; }
}

public sealed class CcdaDocumentComponent
{
    [BclXmlElement("structuredBody", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("structuredBody", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaStructuredBody? StructuredBody { get; set; }
}

public sealed class CcdaStructuredBody
{
    [BclXmlElement("component", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("component", Namespace = CarequalityNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<CcdaSectionComponent>? Components { get; set; }
}

public sealed class CcdaSectionComponent
{
    [BclXmlElement("section", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("section", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaSection? Section { get; set; }
}

public sealed class CcdaSection
{
    [BclXmlElement("templateId", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("templateId", Namespace = CarequalityNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<Hl7Identifier>? TemplateIds { get; set; }

    [BclXmlElement("id", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7Identifier? Id { get; set; }

    [BclXmlElement("code", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("code", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? Code { get; set; }

    [BclXmlElement("title", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("title", Namespace = CarequalityNamespaces.Hl7V3)]
    public string Title { get; set; } = "";

    [BclXmlElement("text", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("text", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaNarrativeText? Text { get; set; }

    [BclXmlElement("entry", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("entry", Namespace = CarequalityNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<CcdaEntry>? Entries { get; set; }
}

public sealed class CcdaNarrativeText
{
    [BclXmlElement("paragraph", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("paragraph", Namespace = CarequalityNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<string>? Paragraphs { get; set; }
}

public sealed class CcdaEntry
{
    [BclXmlAttribute("typeCode")]
    [XmlAttribute("typeCode")]
    public string TypeCode { get; set; } = "DRIV";

    [BclXmlElement("observation", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("observation", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaObservation? Observation { get; set; }

    [BclXmlElement("substanceAdministration", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("substanceAdministration", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaSubstanceAdministration? SubstanceAdministration { get; set; }

    [BclXmlElement("act", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("act", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaAct? Act { get; set; }
}

public sealed class CcdaObservation
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "OBS";

    [BclXmlAttribute("moodCode")]
    [XmlAttribute("moodCode")]
    public string MoodCode { get; set; } = "EVN";

    [BclXmlElement("templateId", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("templateId", Namespace = CarequalityNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<Hl7Identifier>? TemplateIds { get; set; }

    [BclXmlElement("id", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7Identifier? Id { get; set; }

    [BclXmlElement("code", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("code", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? Code { get; set; }

    [BclXmlElement("statusCode", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("statusCode", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? StatusCode { get; set; }

    [BclXmlElement("effectiveTime", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("effectiveTime", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7ValueElement? EffectiveTime { get; set; }

    [BclXmlElement("value", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("value", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaObservationValue? Value { get; set; }
}

public sealed class CcdaObservationValue
{
    [BclXmlAttribute("code")]
    [XmlAttribute("code")]
    public string? Code { get; set; }

    [BclXmlAttribute("codeSystem")]
    [XmlAttribute("codeSystem")]
    public string? CodeSystem { get; set; }

    [BclXmlAttribute("displayName")]
    [XmlAttribute("displayName")]
    public string? DisplayName { get; set; }

    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string? Value { get; set; }

    [BclXmlAttribute("unit")]
    [XmlAttribute("unit")]
    public string? Unit { get; set; }
}

public sealed class CcdaSubstanceAdministration
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "SBADM";

    [BclXmlAttribute("moodCode")]
    [XmlAttribute("moodCode")]
    public string MoodCode { get; set; } = "EVN";

    [BclXmlElement("templateId", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("templateId", Namespace = CarequalityNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<Hl7Identifier>? TemplateIds { get; set; }

    [BclXmlElement("id", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7Identifier? Id { get; set; }

    [BclXmlElement("statusCode", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("statusCode", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? StatusCode { get; set; }

    [BclXmlElement("effectiveTime", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("effectiveTime", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7ValueElement? EffectiveTime { get; set; }

    [BclXmlElement("doseQuantity", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("doseQuantity", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaQuantity? DoseQuantity { get; set; }

    [BclXmlElement("consumable", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("consumable", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaConsumable? Consumable { get; set; }
}

public sealed class CcdaQuantity
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";

    [BclXmlAttribute("unit")]
    [XmlAttribute("unit")]
    public string? Unit { get; set; }
}

public sealed class CcdaConsumable
{
    [BclXmlElement("manufacturedProduct", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("manufacturedProduct", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaManufacturedProduct? ManufacturedProduct { get; set; }
}

public sealed class CcdaManufacturedProduct
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "MANU";

    [BclXmlElement("manufacturedMaterial", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("manufacturedMaterial", Namespace = CarequalityNamespaces.Hl7V3)]
    public CcdaManufacturedMaterial? ManufacturedMaterial { get; set; }
}

public sealed class CcdaManufacturedMaterial
{
    [BclXmlElement("code", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("code", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? Code { get; set; }
}

public sealed class CcdaAct
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "ACT";

    [BclXmlAttribute("moodCode")]
    [XmlAttribute("moodCode")]
    public string MoodCode { get; set; } = "EVN";

    [BclXmlElement("templateId", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("templateId", Namespace = CarequalityNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<Hl7Identifier>? TemplateIds { get; set; }

    [BclXmlElement("id", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7Identifier? Id { get; set; }

    [BclXmlElement("code", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("code", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? Code { get; set; }

    [BclXmlElement("statusCode", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("statusCode", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7CodeElement? StatusCode { get; set; }

    [BclXmlElement("effectiveTime", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("effectiveTime", Namespace = CarequalityNamespaces.Hl7V3)]
    public Hl7ValueElement? EffectiveTime { get; set; }
}
