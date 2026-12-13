using System.Text.Xml.Serialization;
using static CcdaValidation.CdaNamespaces;

namespace CcdaValidation;

public sealed class DocumentComponent
{
    [XmlElement("structuredBody", Namespace = Cda)]
    public StructuredBody? StructuredBody { get; set; }
}

public sealed class StructuredBody
{
    [XmlElement("component", Namespace = Cda, IsUnwrapped = true)]
    public List<SectionComponent> Components { get; set; } = [];
}

public sealed class SectionComponent
{
    [XmlElement("section", Namespace = Cda)]
    public Section? Section { get; set; }
}

public sealed class Section
{
    [XmlAttribute("nullFlavor")]
    public string? NullFlavor { get; set; }

    [XmlElement("templateId", Namespace = Cda)]
    public Identifier? TemplateId { get; set; }

    [XmlElement("code", Namespace = Cda)]
    public CodedValue? Code { get; set; }

    [XmlElement("title", Namespace = Cda)]
    public string? Title { get; set; }

    [XmlElement("text", Namespace = Cda)]
    public string? Text { get; set; }

    [XmlElement("entry", Namespace = Cda)]
    public VitalSignsEntry? Entry { get; set; }
}

public sealed class VitalSignsEntry
{
    [XmlElement("organizer", Namespace = Cda)]
    public VitalSignsOrganizer? Organizer { get; set; }
}

public sealed class VitalSignsOrganizer
{
    [XmlAttribute("classCode")]
    public string? ClassCode { get; set; }

    [XmlAttribute("moodCode")]
    public string? MoodCode { get; set; }

    [XmlElement("templateId", Namespace = Cda)]
    public Identifier? TemplateId { get; set; }

    [XmlElement("id", Namespace = Cda)]
    public Identifier? Id { get; set; }

    [XmlElement("code", Namespace = Cda)]
    public CodedValue? Code { get; set; }

    [XmlElement("statusCode", Namespace = Cda)]
    public CodedValue? StatusCode { get; set; }

    [XmlElement("effectiveTime", Namespace = Cda)]
    public Timestamp? EffectiveTime { get; set; }

    [XmlElement("author", Namespace = Cda)]
    public Author? Author { get; set; }

    [XmlElement("component", Namespace = Cda, IsUnwrapped = true)]
    public List<ObservationComponent> Components { get; set; } = [];
}

public sealed class ObservationComponent
{
    [XmlElement("observation", Namespace = Cda)]
    public VitalSign? Observation { get; set; }
}

public sealed class VitalSign
{
    [XmlAttribute("classCode")]
    public string? ClassCode { get; set; }

    [XmlAttribute("moodCode")]
    public string? MoodCode { get; set; }

    [XmlElement("templateId", Namespace = Cda)]
    public Identifier? TemplateId { get; set; }

    [XmlElement("id", Namespace = Cda)]
    public Identifier? Id { get; set; }

    [XmlElement("code", Namespace = Cda)]
    public CodedValue? Code { get; set; }

    [XmlElement("statusCode", Namespace = Cda)]
    public CodedValue? StatusCode { get; set; }

    [XmlElement("effectiveTime", Namespace = Cda)]
    public Timestamp? EffectiveTime { get; set; }

    [XmlElement("value", Namespace = Cda)]
    public PhysicalQuantity? Value { get; set; }
}

public sealed class PhysicalQuantity
{
    [XmlAttribute("type", Namespace = Xsi)]
    public string? TypeName { get; set; }

    [XmlAttribute("value")]
    public decimal Value { get; set; }

    [XmlAttribute("unit")]
    public string? Unit { get; set; }
}
