using System.Text.Xml.Serialization;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;

namespace System.Text.Xml.Healthcare.Contracts.Tefca;

/// <summary>
/// Clean-room dual-attributed DTO for IHE ITI-39 XCA Cross-Gateway Retrieve Request
/// (<c>RetrieveDocumentSetRequest</c> in <c>urn:ihe:iti:xds-b:2007</c>).
/// </summary>
[BclXmlRoot("RetrieveDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
[XmlRoot("RetrieveDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
public sealed class Iti39RetrieveDocumentSetRequest
{
    [BclXmlElement("DocumentRequest", Namespace = TefcaNamespaces.XdsB)]
    [XmlElement("DocumentRequest", Namespace = TefcaNamespaces.XdsB, IsUnwrapped = true)]
    public List<Iti39DocumentRequest>? DocumentRequests { get; set; }
}

public sealed class Iti39DocumentRequest
{
    [BclXmlElement("HomeCommunityId", Namespace = TefcaNamespaces.XdsB)]
    [XmlElement("HomeCommunityId", Namespace = TefcaNamespaces.XdsB)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public string? HomeCommunityId { get; set; }

    [BclXmlElement("RepositoryUniqueId", Namespace = TefcaNamespaces.XdsB)]
    [XmlElement("RepositoryUniqueId", Namespace = TefcaNamespaces.XdsB)]
    public string RepositoryUniqueId { get; set; } = "";

    [BclXmlElement("DocumentUniqueId", Namespace = TefcaNamespaces.XdsB)]
    [XmlElement("DocumentUniqueId", Namespace = TefcaNamespaces.XdsB)]
    public string DocumentUniqueId { get; set; } = "";
}

/// <summary>
/// Clean-room dual-attributed DTO for IHE ITI-39 XCA Cross-Gateway Retrieve Response
/// (<c>RetrieveDocumentSetResponse</c> in <c>urn:ihe:iti:xds-b:2007</c>).
/// </summary>
[BclXmlRoot("RetrieveDocumentSetResponse", Namespace = TefcaNamespaces.XdsB)]
[XmlRoot("RetrieveDocumentSetResponse", Namespace = TefcaNamespaces.XdsB)]
public sealed class Iti39RetrieveDocumentSetResponse
{
    [BclXmlElement("RegistryResponse", Namespace = TefcaNamespaces.EbXmlRs)]
    [XmlElement("RegistryResponse", Namespace = TefcaNamespaces.EbXmlRs)]
    public EbXmlRegistryResponse? RegistryResponse { get; set; }

    [BclXmlElement("DocumentResponse", Namespace = TefcaNamespaces.XdsB)]
    [XmlElement("DocumentResponse", Namespace = TefcaNamespaces.XdsB, IsUnwrapped = true)]
    public List<Iti39DocumentResponse>? DocumentResponses { get; set; }
}

public sealed class Iti39DocumentResponse
{
    [BclXmlElement("HomeCommunityId", Namespace = TefcaNamespaces.XdsB)]
    [XmlElement("HomeCommunityId", Namespace = TefcaNamespaces.XdsB)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public string? HomeCommunityId { get; set; }

    [BclXmlElement("RepositoryUniqueId", Namespace = TefcaNamespaces.XdsB)]
    [XmlElement("RepositoryUniqueId", Namespace = TefcaNamespaces.XdsB)]
    public string RepositoryUniqueId { get; set; } = "";

    [BclXmlElement("DocumentUniqueId", Namespace = TefcaNamespaces.XdsB)]
    [XmlElement("DocumentUniqueId", Namespace = TefcaNamespaces.XdsB)]
    public string DocumentUniqueId { get; set; } = "";

    [BclXmlElement("NewRepositoryUniqueId", Namespace = TefcaNamespaces.XdsB)]
    [XmlElement("NewRepositoryUniqueId", Namespace = TefcaNamespaces.XdsB)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public string? NewRepositoryUniqueId { get; set; }

    [BclXmlElement("NewDocumentUniqueId", Namespace = TefcaNamespaces.XdsB)]
    [XmlElement("NewDocumentUniqueId", Namespace = TefcaNamespaces.XdsB)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public string? NewDocumentUniqueId { get; set; }

    [BclXmlElement("mimeType", Namespace = TefcaNamespaces.XdsB)]
    [XmlElement("mimeType", Namespace = TefcaNamespaces.XdsB)]
    public string MimeType { get; set; } = "text/xml";

    [BclXmlElement("Document", Namespace = TefcaNamespaces.XdsB)]
    [XmlElement("Document", Namespace = TefcaNamespaces.XdsB)]
    public byte[]? Document { get; set; }
}
