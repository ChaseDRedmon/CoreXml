using System.Text.Xml.Serialization;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;

namespace System.Text.Xml.Healthcare.Contracts.Tefca;

// NE2008 projections with profile-specific null omission. These have separate
// metadata from the historical span benchmarks, including their value objects.
public sealed class XcpdIdentifier
{
    [BclXmlAttribute("nullFlavor")]
    [XmlAttribute("nullFlavor")]
    public string? NullFlavor { get; set; }

    [BclXmlAttribute("root")]
    [XmlAttribute("root")]
    public string? Root { get; set; }

    [BclXmlAttribute("extension")]
    [XmlAttribute("extension")]
    public string? Extension { get; set; }

    [BclXmlAttribute("assigningAuthorityName")]
    [XmlAttribute("assigningAuthorityName")]
    public string? AssigningAuthorityName { get; set; }

    [BclXmlAttribute("displayable")]
    [XmlAttribute("displayable")]
    public string? Displayable { get; set; }
}

public sealed class XcpdValueElement
{
    [BclXmlAttribute("nullFlavor")]
    [XmlAttribute("nullFlavor")]
    public string? NullFlavor { get; set; }

    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string? Value { get; set; }
}

public sealed class XcpdCodeElement
{
    [BclXmlAttribute("nullFlavor")]
    [XmlAttribute("nullFlavor")]
    public string? NullFlavor { get; set; }

    [BclXmlAttribute("code")]
    [XmlAttribute("code")]
    public string? Code { get; set; }

    [BclXmlAttribute("codeSystem")]
    [XmlAttribute("codeSystem")]
    public string? CodeSystem { get; set; }

    [BclXmlAttribute("displayName")]
    [XmlAttribute("displayName")]
    public string? DisplayName { get; set; }

    [BclXmlAttribute("codeSystemName")]
    [XmlAttribute("codeSystemName")]
    public string? CodeSystemName { get; set; }

    [BclXmlAttribute("codeSystemVersion")]
    [XmlAttribute("codeSystemVersion")]
    public string? CodeSystemVersion { get; set; }

    [BclXmlElement("originalText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("originalText", Namespace = TefcaNamespaces.Hl7V3)]
    public string? OriginalText { get; set; }

    [BclXmlElement("translation", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("translation", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdTranslation>? Translations { get; set; }
}

public sealed class XcpdCommunicationFunction
{
    [BclXmlAttribute("typeCode")]
    [XmlAttribute("typeCode")]
    public string? TypeCode { get; set; }

    [BclXmlElement("device", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("device", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdDevice? Device { get; set; }
}

public sealed class XcpdDevice
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "DEV";

    [BclXmlAttribute("determinerCode")]
    [XmlAttribute("determinerCode")]
    public string DeterminerCode { get; set; } = "INSTANCE";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIdentifier? Id { get; set; }

    [BclXmlElement("asAgent", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("asAgent", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdAgent? AsAgent { get; set; }
}

public sealed class XcpdAgent
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "AGNT";

    [BclXmlElement("representedOrganization", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("representedOrganization", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdRepresentedOrganization? RepresentedOrganization { get; set; }
}

public sealed class XcpdRepresentedOrganization
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "ORG";

    [BclXmlAttribute("determinerCode")]
    [XmlAttribute("determinerCode")]
    public string DeterminerCode { get; set; } = "INSTANCE";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIdentifier? Id { get; set; }

    [BclXmlElement("name", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("name", Namespace = TefcaNamespaces.Hl7V3)]
    public string? Name { get; set; }
}

public sealed class XcpdAcknowledgement
{
    [BclXmlElement("typeCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("typeCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? TypeCode { get; set; }

    [BclXmlElement("targetMessage", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("targetMessage", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdTargetMessage? TargetMessage { get; set; }

    [BclXmlElement("acknowledgementDetail", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("acknowledgementDetail", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdAcknowledgementDetail>? Details { get; set; }
}

public sealed class XcpdTargetMessage
{
    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIdentifier? Id { get; set; }
}

public sealed class XcpdGenderParam
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? Value { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string SemanticsText { get; set; } = "LivingSubject.administrativeGender";
}

public sealed class XcpdBirthTimeParam
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdValueElement? Value { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string SemanticsText { get; set; } = "LivingSubject.birthTime";
}

public sealed class XcpdSubjectIdParam
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIdentifier? Value { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string SemanticsText { get; set; } = "LivingSubject.id";
}

public sealed class XcpdPostalAddress
{
    [BclXmlAttribute("nullFlavor")]
    [XmlAttribute("nullFlavor")]
    public string? NullFlavor { get; set; }

    [BclXmlAttribute("use")]
    [XmlAttribute("use")]
    public string? Use { get; set; }

    [BclXmlElement("streetAddressLine", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("streetAddressLine", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<string>? StreetAddressLines { get; set; }

    [BclXmlElement("houseNumber", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("houseNumber", Namespace = TefcaNamespaces.Hl7V3)]
    public string? HouseNumber { get; set; }

    [BclXmlElement("unitID", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("unitID", Namespace = TefcaNamespaces.Hl7V3)]
    public string? UnitId { get; set; }

    [BclXmlElement("city", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("city", Namespace = TefcaNamespaces.Hl7V3)]
    public string? City { get; set; }

    [BclXmlElement("county", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("county", Namespace = TefcaNamespaces.Hl7V3)]
    public string? County { get; set; }

    [BclXmlElement("state", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("state", Namespace = TefcaNamespaces.Hl7V3)]
    public string? State { get; set; }

    [BclXmlElement("postalCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("postalCode", Namespace = TefcaNamespaces.Hl7V3)]
    public string? PostalCode { get; set; }

    [BclXmlElement("country", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("country", Namespace = TefcaNamespaces.Hl7V3)]
    public string? Country { get; set; }
}

public sealed class XcpdTelecom
{
    [BclXmlAttribute("nullFlavor")]
    [XmlAttribute("nullFlavor")]
    public string? NullFlavor { get; set; }

    [BclXmlAttribute("use")]
    [XmlAttribute("use")]
    public string? Use { get; set; }

    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string? Value { get; set; }
}

public sealed class XcpdQueryAck
{
    [BclXmlElement("queryId", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("queryId", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIdentifier? QueryId { get; set; }

    [BclXmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? StatusCode { get; set; }

    [BclXmlElement("queryResponseCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("queryResponseCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? QueryResponseCode { get; set; }
}

public sealed class XcpdTranslation
{
    [BclXmlAttribute("nullFlavor")]
    [XmlAttribute("nullFlavor")]
    public string? NullFlavor { get; set; }

    [BclXmlAttribute("code")]
    [XmlAttribute("code")]
    public string? Code { get; set; }

    [BclXmlAttribute("codeSystem")]
    [XmlAttribute("codeSystem")]
    public string? CodeSystem { get; set; }

    [BclXmlAttribute("codeSystemName")]
    [XmlAttribute("codeSystemName")]
    public string? CodeSystemName { get; set; }

    [BclXmlAttribute("codeSystemVersion")]
    [XmlAttribute("codeSystemVersion")]
    public string? CodeSystemVersion { get; set; }

    [BclXmlAttribute("displayName")]
    [XmlAttribute("displayName")]
    public string? DisplayName { get; set; }

    [BclXmlElement("originalText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("originalText", Namespace = TefcaNamespaces.Hl7V3)]
    public string? OriginalText { get; set; }
}

public sealed class XcpdAcknowledgementDetail
{
    [BclXmlAttribute("typeCode")]
    [XmlAttribute("typeCode")]
    public string? TypeCode { get; set; }

    [BclXmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? Code { get; set; }

    [BclXmlElement("text", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("text", Namespace = TefcaNamespaces.Hl7V3)]
    public string? Text { get; set; }

    [BclXmlElement("location", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("location", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<string>? Locations { get; set; }
}
