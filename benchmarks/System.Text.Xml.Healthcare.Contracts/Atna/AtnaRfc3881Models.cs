using System.Text.Xml.Serialization;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;

namespace System.Text.Xml.Healthcare.Contracts.Atna;

/// <summary>
/// Clean-room dual-attributed DTOs for legacy RFC 3881 ATNA <c>AuditMessage</c> wire compatibility
/// (<c>code</c>/<c>displayName</c> attributes on coded values).
/// </summary>
[BclXmlRoot("AuditMessage")]
[XmlRoot("AuditMessage")]
public sealed class AtnaRfc3881AuditMessage
{
    [BclXmlElement("EventIdentification")]
    [XmlElement("EventIdentification")]
    public AtnaRfc3881EventIdentification EventIdentification { get; set; } = new();

    [BclXmlElement("ActiveParticipant")]
    [XmlElement("ActiveParticipant", IsUnwrapped = true)]
    public List<AtnaRfc3881ActiveParticipant> ActiveParticipants { get; set; } = [];

    [BclXmlElement("AuditSourceIdentification")]
    [XmlElement("AuditSourceIdentification", IsUnwrapped = true)]
    public List<AtnaRfc3881AuditSourceIdentification> AuditSourceIdentifications { get; set; } = [];

    [BclXmlElement("ParticipantObjectIdentification")]
    [XmlElement("ParticipantObjectIdentification", IsUnwrapped = true)]
    public List<AtnaRfc3881ParticipantObjectIdentification>? ParticipantObjectIdentifications { get; set; }
}

public sealed class AtnaRfc3881EventIdentification
{
    [BclXmlAttribute("EventActionCode")]
    [XmlAttribute("EventActionCode")]
    public string? EventActionCode { get; set; }

    [BclXmlAttribute("EventDateTime")]
    [XmlAttribute("EventDateTime")]
    public string EventDateTime { get; set; } = "";

    [BclXmlAttribute("EventOutcomeIndicator")]
    [XmlAttribute("EventOutcomeIndicator")]
    public string EventOutcomeIndicator { get; set; } = AtnaCodes.OutcomeSuccess;

    [BclXmlElement("EventID")]
    [XmlElement("EventID")]
    public AtnaRfc3881CodedValue EventId { get; set; } = new();

    [BclXmlElement("EventTypeCode")]
    [XmlElement("EventTypeCode", IsUnwrapped = true)]
    public List<AtnaRfc3881CodedValue>? EventTypeCodes { get; set; }
}

public sealed class AtnaRfc3881CodedValue
{
    [BclXmlAttribute("code")]
    [XmlAttribute("code")]
    public string Code { get; set; } = "";

    [BclXmlAttribute("codeSystem")]
    [XmlAttribute("codeSystem")]
    public string? CodeSystem { get; set; }

    [BclXmlAttribute("codeSystemName")]
    [XmlAttribute("codeSystemName")]
    public string? CodeSystemName { get; set; }

    [BclXmlAttribute("displayName")]
    [XmlAttribute("displayName")]
    public string? DisplayName { get; set; }

    [BclXmlAttribute("originalText")]
    [XmlAttribute("originalText")]
    public string? OriginalText { get; set; }
}

public sealed class AtnaRfc3881ActiveParticipant
{
    [BclXmlAttribute("UserID")]
    [XmlAttribute("UserID")]
    public string UserId { get; set; } = "";

    [BclXmlAttribute("AlternativeUserID")]
    [XmlAttribute("AlternativeUserID")]
    public string? AlternativeUserId { get; set; }

    [BclXmlAttribute("UserName")]
    [XmlAttribute("UserName")]
    public string? UserName { get; set; }

    [BclXmlAttribute("UserIsRequestor")]
    [XmlAttribute("UserIsRequestor")]
    public bool UserIsRequestor { get; set; }

    [BclXmlAttribute("NetworkAccessPointID")]
    [XmlAttribute("NetworkAccessPointID")]
    public string? NetworkAccessPointId { get; set; }

    [BclXmlAttribute("NetworkAccessPointTypeCode")]
    [XmlAttribute("NetworkAccessPointTypeCode")]
    public string? NetworkAccessPointTypeCode { get; set; }

    [BclXmlElement("RoleIDCode")]
    [XmlElement("RoleIDCode", IsUnwrapped = true)]
    public List<AtnaRfc3881CodedValue>? RoleIdCodes { get; set; }
}

public sealed class AtnaRfc3881AuditSourceIdentification
{
    [BclXmlAttribute("AuditEnterpriseSiteID")]
    [XmlAttribute("AuditEnterpriseSiteID")]
    public string? AuditEnterpriseSiteId { get; set; }

    [BclXmlAttribute("AuditSourceID")]
    [XmlAttribute("AuditSourceID")]
    public string AuditSourceId { get; set; } = "";

    [BclXmlElement("AuditSourceTypeCode")]
    [XmlElement("AuditSourceTypeCode", IsUnwrapped = true)]
    public List<AtnaRfc3881CodedValue>? AuditSourceTypeCodes { get; set; }
}

public sealed class AtnaRfc3881ParticipantObjectIdentification
{
    [BclXmlAttribute("ParticipantObjectID")]
    [XmlAttribute("ParticipantObjectID")]
    public string ParticipantObjectId { get; set; } = "";

    [BclXmlAttribute("ParticipantObjectTypeCode")]
    [XmlAttribute("ParticipantObjectTypeCode")]
    public string? ParticipantObjectTypeCode { get; set; }

    [BclXmlAttribute("ParticipantObjectTypeCodeRole")]
    [XmlAttribute("ParticipantObjectTypeCodeRole")]
    public string? ParticipantObjectTypeCodeRole { get; set; }

    [BclXmlAttribute("ParticipantObjectDataLifeCycle")]
    [XmlAttribute("ParticipantObjectDataLifeCycle")]
    public string? ParticipantObjectDataLifeCycle { get; set; }

    [BclXmlAttribute("ParticipantObjectSensitivity")]
    [XmlAttribute("ParticipantObjectSensitivity")]
    public string? ParticipantObjectSensitivity { get; set; }

    [BclXmlElement("ParticipantObjectIDTypeCode")]
    [XmlElement("ParticipantObjectIDTypeCode")]
    public AtnaRfc3881CodedValue ParticipantObjectIdTypeCode { get; set; } = new();

    [BclXmlElement("ParticipantObjectName")]
    [XmlElement("ParticipantObjectName")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public string? ParticipantObjectName { get; set; }

    [BclXmlElement("ParticipantObjectQuery")]
    [XmlElement("ParticipantObjectQuery")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public byte[]? ParticipantObjectQuery { get; set; }

    [BclXmlElement("ParticipantObjectDetail")]
    [XmlElement("ParticipantObjectDetail", IsUnwrapped = true)]
    public List<AtnaParticipantObjectDetail>? ParticipantObjectDetails { get; set; }
}
