using System.Text.Xml.Serialization;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlText = System.Xml.Serialization.XmlTextAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;

namespace System.Text.Xml.Healthcare.Contracts.Tefca;

/// <summary>
/// Clean-room dual-attributed DTO for IHE ITI-38 XCA Cross-Gateway Query Request
/// (<c>AdhocQueryRequest</c> in <c>urn:oasis:names:tc:ebxml-regrep:xsd:query:3.0</c>).
/// </summary>
[BclXmlRoot("AdhocQueryRequest", Namespace = TefcaNamespaces.EbXmlQuery)]
[XmlRoot("AdhocQueryRequest", Namespace = TefcaNamespaces.EbXmlQuery)]
public sealed class Iti38AdhocQueryRequest
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set; }

    // Preserve optional XML Schema integer lexemes without adding attributes when omitted.
    [BclXmlAttribute("startIndex")]
    [XmlAttribute("startIndex")]
    public string? StartIndex { get; set; }

    [BclXmlAttribute("maxResults")]
    [XmlAttribute("maxResults")]
    public string? MaxResults { get; set; }

    [BclXmlElement("RequestSlotList", Namespace = TefcaNamespaces.EbXmlRs)]
    [XmlElement("RequestSlotList", Namespace = TefcaNamespaces.EbXmlRs)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public EbXmlSlotList? RequestSlotList { get; set; }

    [BclXmlElement("ResponseOption", Namespace = TefcaNamespaces.EbXmlQuery)]
    [XmlElement("ResponseOption", Namespace = TefcaNamespaces.EbXmlQuery)]
    public EbXmlResponseOption? ResponseOption { get; set; }

    [BclXmlElement("AdhocQuery", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("AdhocQuery", Namespace = TefcaNamespaces.EbXmlRim)]
    public EbXmlAdhocQuery? AdhocQuery { get; set; }
}

/// <summary>
/// Clean-room dual-attributed DTO for IHE ITI-38 XCA Cross-Gateway Query Response
/// (<c>AdhocQueryResponse</c> in <c>urn:oasis:names:tc:ebxml-regrep:xsd:query:3.0</c>).
/// </summary>
[BclXmlRoot("AdhocQueryResponse", Namespace = TefcaNamespaces.EbXmlQuery)]
[XmlRoot("AdhocQueryResponse", Namespace = TefcaNamespaces.EbXmlQuery)]
public sealed class Iti38AdhocQueryResponse
{
    [BclXmlAttribute("requestId")]
    [XmlAttribute("requestId")]
    public string? RequestId { get; set; }

    [BclXmlAttribute("startIndex")]
    [XmlAttribute("startIndex")]
    public string? StartIndex { get; set; }

    [BclXmlAttribute("totalResultCount")]
    [XmlAttribute("totalResultCount")]
    public string? TotalResultCount { get; set; }

    [BclXmlAttribute("status")]
    [XmlAttribute("status")]
    public string Status { get; set; } = "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success";

    [BclXmlElement("ResponseSlotList", Namespace = TefcaNamespaces.EbXmlRs)]
    [XmlElement("ResponseSlotList", Namespace = TefcaNamespaces.EbXmlRs)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public EbXmlSlotList? ResponseSlotList { get; set; }

    [BclXmlElement("RegistryErrorList", Namespace = TefcaNamespaces.EbXmlRs)]
    [XmlElement("RegistryErrorList", Namespace = TefcaNamespaces.EbXmlRs)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public EbXmlRegistryErrorList? RegistryErrorList { get; set; }

    [BclXmlElement("RegistryObjectList", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("RegistryObjectList", Namespace = TefcaNamespaces.EbXmlRim)]
    public EbXmlRegistryObjectList? RegistryObjectList { get; set; }
}

public sealed class EbXmlResponseOption
{
    [BclXmlAttribute("returnComposedObjects")]
    [XmlAttribute("returnComposedObjects")]
    public bool ReturnComposedObjects { get; set; } = true;

    [BclXmlAttribute("returnType")]
    [XmlAttribute("returnType")]
    public string ReturnType { get; set; } = "LeafClass";
}

public sealed class EbXmlAdhocQuery
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string Id { get; set; } = "urn:uuid:14d4debf-8f97-4251-9a74-a90016b0af0d";

    [BclXmlAttribute("home")]
    [XmlAttribute("home")]
    public string? Home { get; set; }

    [BclXmlElement("Slot", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Slot", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlSlot>? Slots { get; set; }
}

public sealed class EbXmlSlotList
{
    [BclXmlElement("Slot", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Slot", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlSlot>? Slots { get; set; }
}

public sealed class EbXmlSlot
{
    [BclXmlAttribute("name")]
    [XmlAttribute("name")]
    public string Name { get; set; } = "";

    [BclXmlElement("ValueList", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("ValueList", Namespace = TefcaNamespaces.EbXmlRim)]
    public EbXmlValueList? ValueList { get; set; }
}

public sealed class EbXmlValueList
{
    [BclXmlElement("Value", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Value", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<string>? Values { get; set; }
}

public sealed class EbXmlRegistryObjectList
{
    [BclXmlElement("ObjectRef", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("ObjectRef", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlObjectRef>? ObjectRefs { get; set; }

    [BclXmlElement("ExtrinsicObject", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("ExtrinsicObject", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlExtrinsicObject>? ExtrinsicObjects { get; set; }

    [BclXmlElement("RegistryPackage", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("RegistryPackage", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlRegistryPackage>? RegistryPackages { get; set; }

    [BclXmlElement("Association", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Association", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlAssociation>? Associations { get; set; }

    [BclXmlElement("Classification", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Classification", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlClassification>? Classifications { get; set; }

    [BclXmlElement("ExternalIdentifier", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("ExternalIdentifier", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlExternalIdentifier>? ExternalIdentifiers { get; set; }
}

/// <summary>A registry object identity and its optional origin on the XML wire.</summary>
/// <remarks>ITI-38 gateway policy checks for a missing home after binding.</remarks>
public sealed class EbXmlObjectRef
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string Id { get; set; } = "";

    [BclXmlAttribute("home")]
    [XmlAttribute("home")]
    public string? Home { get; set; }
}

public sealed class EbXmlExtrinsicObject
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string Id { get; set; } = "";

    [BclXmlAttribute("home")]
    [XmlAttribute("home")]
    public string? Home { get; set; }

    [BclXmlAttribute("mimeType")]
    [XmlAttribute("mimeType")]
    public string MimeType { get; set; } = "text/xml";

    [BclXmlAttribute("objectType")]
    [XmlAttribute("objectType")]
    public string ObjectType { get; set; } = "urn:uuid:7edca82f-054d-47f2-a032-9b2a5b5186c1";

    [BclXmlAttribute("status")]
    [XmlAttribute("status")]
    public string Status { get; set; } = "urn:oasis:names:tc:ebxml-regrep:StatusType:Approved";

    [BclXmlElement("Slot", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Slot", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlSlot>? Slots { get; set; }

    [BclXmlElement("Name", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Name", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public EbXmlInternationalString? Name { get; set; }

    [BclXmlElement("Description", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Description", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public EbXmlInternationalString? Description { get; set; }

    [BclXmlElement("Classification", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Classification", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlClassification>? Classifications { get; set; }

    [BclXmlElement("ExternalIdentifier", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("ExternalIdentifier", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlExternalIdentifier>? ExternalIdentifiers { get; set; }
}

public sealed class EbXmlRegistryPackage
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string Id { get; set; } = "";

    [BclXmlAttribute("status")]
    [XmlAttribute("status")]
    public string? Status { get; set; }

    [BclXmlAttribute("objectType")]
    [XmlAttribute("objectType")]
    public string? ObjectType { get; set; }

    [BclXmlElement("Slot", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Slot", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlSlot>? Slots { get; set; }

    [BclXmlElement("Name", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Name", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public EbXmlInternationalString? Name { get; set; }

    [BclXmlElement("Description", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Description", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public EbXmlInternationalString? Description { get; set; }

    [BclXmlElement("Classification", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Classification", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlClassification>? Classifications { get; set; }

    [BclXmlElement("ExternalIdentifier", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("ExternalIdentifier", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlExternalIdentifier>? ExternalIdentifiers { get; set; }
}

public sealed class EbXmlAssociation
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string Id { get; set; } = "";

    [BclXmlAttribute("associationType")]
    [XmlAttribute("associationType")]
    public string AssociationType { get; set; } = "urn:oasis:names:tc:ebxml-regrep:AssociationType:HasMember";

    [BclXmlAttribute("sourceObject")]
    [XmlAttribute("sourceObject")]
    public string SourceObject { get; set; } = "";

    [BclXmlAttribute("targetObject")]
    [XmlAttribute("targetObject")]
    public string TargetObject { get; set; } = "";

    [BclXmlElement("Slot", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Slot", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlSlot>? Slots { get; set; }
}

public sealed class EbXmlInternationalString
{
    [BclXmlElement("LocalizedString", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("LocalizedString", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlLocalizedString>? LocalizedStrings { get; set; }
}

public sealed class EbXmlLocalizedString
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";

    [BclXmlAttribute("charset")]
    [XmlAttribute("charset")]
    public string? Charset { get; set; }

    [BclXmlAttribute("lang", Namespace = "http://www.w3.org/XML/1998/namespace")]
    [XmlAttribute("lang", Namespace = "http://www.w3.org/XML/1998/namespace")]
    public string? Language { get; set; }
}

public sealed class EbXmlClassification
{
    [BclXmlAttribute("objectType")]
    [XmlAttribute("objectType")]
    public string? ObjectType { get; set; }

    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string Id { get; set; } = "";

    [BclXmlAttribute("classificationScheme")]
    [XmlAttribute("classificationScheme")]
    public string? ClassificationScheme { get; set; }

    [BclXmlAttribute("classificationNode")]
    [XmlAttribute("classificationNode")]
    public string? ClassificationNode { get; set; }

    [BclXmlAttribute("classifiedObject")]
    [XmlAttribute("classifiedObject")]
    public string ClassifiedObject { get; set; } = "";

    [BclXmlAttribute("nodeRepresentation")]
    [XmlAttribute("nodeRepresentation")]
    public string? NodeRepresentation { get; set; }

    [BclXmlElement("Slot", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Slot", Namespace = TefcaNamespaces.EbXmlRim, IsUnwrapped = true)]
    public List<EbXmlSlot>? Slots { get; set; }

    [BclXmlElement("Name", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Name", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public EbXmlInternationalString? Name { get; set; }
}

public sealed class EbXmlExternalIdentifier
{
    [BclXmlAttribute("objectType")]
    [XmlAttribute("objectType")]
    public string? ObjectType { get; set; }

    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string Id { get; set; } = "";

    [BclXmlAttribute("identificationScheme")]
    [XmlAttribute("identificationScheme")]
    public string IdentificationScheme { get; set; } = "";

    [BclXmlAttribute("registryObject")]
    [XmlAttribute("registryObject")]
    public string RegistryObject { get; set; } = "";

    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";

    [BclXmlElement("Name", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("Name", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public EbXmlInternationalString? Name { get; set; }
}

public sealed class EbXmlRegistryErrorList
{
    [BclXmlAttribute("highestSeverity")]
    [XmlAttribute("highestSeverity")]
    public string? HighestSeverity { get; set; }

    [BclXmlElement("RegistryError", Namespace = TefcaNamespaces.EbXmlRs)]
    [XmlElement("RegistryError", Namespace = TefcaNamespaces.EbXmlRs, IsUnwrapped = true)]
    public List<EbXmlRegistryError>? Errors { get; set; }
}

public sealed class EbXmlRegistryError
{
    [BclXmlAttribute("errorCode")]
    [XmlAttribute("errorCode")]
    public string ErrorCode { get; set; } = "";

    [BclXmlAttribute("codeContext")]
    [XmlAttribute("codeContext")]
    [XmlRequired]
    public string CodeContext { get; set; } = null!;

    [BclXmlAttribute("severity")]
    [XmlAttribute("severity")]
    public string Severity { get; set; } = "urn:oasis:names:tc:ebxml-regrep:ErrorSeverityType:Error";

    [BclXmlAttribute("location")]
    [XmlAttribute("location")]
    public string? Location { get; set; }

    [BclXmlText]
    [XmlText]
    public string Text { get; set; } = "";
}
