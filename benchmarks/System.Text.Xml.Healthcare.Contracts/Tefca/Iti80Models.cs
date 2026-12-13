using System.Text.Xml.Serialization;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;
using BclXmlText = System.Xml.Serialization.XmlTextAttribute;

namespace System.Text.Xml.Healthcare.Contracts.Tefca;

/// <summary>
/// Clean-room dual-attributed DTO for IHE ITI-80 XCDR Cross-Gateway Document Provide Request
/// (<c>ProvideAndRegisterDocumentSetRequest</c> in <c>urn:ihe:iti:xds-b:2007</c>).
/// </summary>
[BclXmlRoot("ProvideAndRegisterDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
[XmlRoot("ProvideAndRegisterDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
public sealed class Iti80ProvideAndRegisterDocumentSetRequest
{
    [BclXmlElement("SubmitObjectsRequest", Namespace = TefcaNamespaces.EbXmlLcm)]
    [XmlElement("SubmitObjectsRequest", Namespace = TefcaNamespaces.EbXmlLcm)]
    public EbXmlSubmitObjectsRequest? SubmitObjectsRequest { get; set; }

    [BclXmlElement("Document", Namespace = TefcaNamespaces.XdsB)]
    [XmlElement("Document", Namespace = TefcaNamespaces.XdsB, IsUnwrapped = true)]
    public List<Iti80DocumentPayload>? Documents { get; set; }
}

public sealed class EbXmlSubmitObjectsRequest
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string? Id { get; set; }

    [BclXmlElement("RequestSlotList", Namespace = TefcaNamespaces.EbXmlRs)]
    [XmlElement("RequestSlotList", Namespace = TefcaNamespaces.EbXmlRs)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public EbXmlSlotList? RequestSlotList { get; set; }

    [BclXmlElement("RegistryObjectList", Namespace = TefcaNamespaces.EbXmlRim)]
    [XmlElement("RegistryObjectList", Namespace = TefcaNamespaces.EbXmlRim)]
    public EbXmlRegistryObjectList? RegistryObjectList { get; set; }
}

public sealed class Iti80DocumentPayload
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string Id { get; set; } = "";

    [BclXmlText(DataType = "base64Binary")]
    [XmlText]
    public byte[]? Content { get; set; }
}

/// <summary>
/// Clean-room dual-attributed DTO for ebXML <c>RegistryResponse</c> (<c>urn:oasis:names:tc:ebxml-regrep:xsd:rs:3.0</c>),
/// returned by ITI-80 (XCDR) and embedded in ITI-39 (XCA Retrieve).
/// </summary>
[BclXmlRoot("RegistryResponse", Namespace = TefcaNamespaces.EbXmlRs)]
[XmlRoot("RegistryResponse", Namespace = TefcaNamespaces.EbXmlRs)]
public sealed class EbXmlRegistryResponse
{
    [BclXmlAttribute("requestId")]
    [XmlAttribute("requestId")]
    public string? RequestId { get; set; }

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
}

/// <summary>
/// Clean-room dual-attributed DTO for the TEFCA / IHE XDR SOAP 1.2 routing header
/// <c>homeCommunityBlock</c> in <c>urn:ihe:iti:xdr:2014</c>.
/// </summary>
[BclXmlRoot("homeCommunityBlock", Namespace = TefcaNamespaces.Xdr)]
[XmlRoot("homeCommunityBlock", Namespace = TefcaNamespaces.Xdr)]
public sealed class XdrHomeCommunityBlock
{
    [BclXmlElement("homeCommunityId", Namespace = TefcaNamespaces.Xdr)]
    [XmlElement("homeCommunityId", Namespace = TefcaNamespaces.Xdr)]
    public string HomeCommunityId { get; set; } = "";
}
