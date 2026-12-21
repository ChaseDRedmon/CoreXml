using System.Text;
using System.Text.Xml.Serialization;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;

namespace System.Text.Xml.Healthcare.Contracts.Atna;

/// <summary>
/// Clean-room dual-attributed DTO for a normative DICOM PS3.15 Annex A.5.1 / IHE ITI-20 (ATNA)
/// <c>AuditMessage</c>. Uses <see cref="string"/> for optional/base64 attributes so both BCL
/// <c>XmlSerializer</c> and <c>System.Text.Xml.SourceGeneration</c> fast paths stay enabled.
/// </summary>
[BclXmlRoot("AuditMessage")]
[XmlRoot("AuditMessage")]
public sealed class AtnaAuditMessage
{
    [BclXmlElement("EventIdentification")]
    [XmlElement("EventIdentification")]
    public AtnaEventIdentification EventIdentification { get; set; } = new();

    [BclXmlElement("ActiveParticipant")]
    [XmlElement("ActiveParticipant", IsUnwrapped = true)]
    public List<AtnaActiveParticipant> ActiveParticipants { get; set; } = [];

    [BclXmlElement("AuditSourceIdentification")]
    [XmlElement("AuditSourceIdentification", IsUnwrapped = true)]
    public List<AtnaAuditSourceIdentification> AuditSourceIdentifications { get; set; } = [];

    [BclXmlElement("ParticipantObjectIdentification")]
    [XmlElement("ParticipantObjectIdentification", IsUnwrapped = true)]
    public List<AtnaParticipantObjectIdentification>? ParticipantObjectIdentifications { get; set; }
}

public sealed class AtnaEventIdentification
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
    public AtnaCodedValue EventId { get; set; } = new();

    [BclXmlElement("EventTypeCode")]
    [XmlElement("EventTypeCode", IsUnwrapped = true)]
    public List<AtnaCodedValue>? EventTypeCodes { get; set; }

    [BclXmlElement("EventOutcomeDescription")]
    [XmlElement("EventOutcomeDescription")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public string? EventOutcomeDescription { get; set; }

    /// <summary>
    /// Per normative DICOM PS3.15 Annex A.5.1, <c>PurposeOfUse</c> is a child of <c>EventIdentification</c>
    /// immediately following <c>EventOutcomeDescription</c>.
    /// </summary>
    [BclXmlElement("PurposeOfUse")]
    [XmlElement("PurposeOfUse", IsUnwrapped = true)]
    public List<AtnaCodedValue>? PurposeOfUse { get; set; }
}

public sealed class AtnaCodedValue
{
    [BclXmlAttribute("csd-code")]
    [XmlAttribute("csd-code")]
    public string CsdCode { get; set; } = "";

    [BclXmlAttribute("codeSystemName")]
    [XmlAttribute("codeSystemName")]
    public string? CodeSystemName { get; set; }

    [BclXmlAttribute("originalText")]
    [XmlAttribute("originalText")]
    public string? OriginalText { get; set; }

    [BclXmlAttribute("codeSystem")]
    [XmlAttribute("codeSystem")]
    public string? CodeSystem { get; set; }

    [BclXmlAttribute("displayName")]
    [XmlAttribute("displayName")]
    public string? DisplayName { get; set; }
}

public sealed class AtnaActiveParticipant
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
    public List<AtnaCodedValue>? RoleIdCodes { get; set; }

    [BclXmlElement("MediaIdentifier")]
    [XmlElement("MediaIdentifier")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public AtnaMediaIdentifier? MediaIdentifier { get; set; }
}

public sealed class AtnaMediaIdentifier
{
    [BclXmlElement("MediaType")]
    [XmlElement("MediaType")]
    public AtnaCodedValue MediaType { get; set; } = new();
}

public sealed class AtnaAuditSourceIdentification
{
    [BclXmlAttribute("AuditEnterpriseSiteID")]
    [XmlAttribute("AuditEnterpriseSiteID")]
    public string? AuditEnterpriseSiteId { get; set; }

    [BclXmlAttribute("AuditSourceID")]
    [XmlAttribute("AuditSourceID")]
    public string AuditSourceId { get; set; } = "";

    [BclXmlAttribute("code")]
    [XmlAttribute("code")]
    public string? Code { get; set; }

    [BclXmlAttribute("codeSystem")]
    [XmlAttribute("codeSystem")]
    public string? CodeSystem { get; set; }

    [BclXmlAttribute("codeSystemName")]
    [XmlAttribute("codeSystemName")]
    public string? CodeSystemName { get; set; }

    [BclXmlAttribute("originalText")]
    [XmlAttribute("originalText")]
    public string? OriginalText { get; set; }

    [BclXmlElement("AuditSourceTypeCode")]
    [XmlElement("AuditSourceTypeCode", IsUnwrapped = true)]
    public List<AtnaCodedValue>? AuditSourceTypeCodes { get; set; }
}

public sealed class AtnaParticipantObjectIdentification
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
    public AtnaCodedValue ParticipantObjectIdTypeCode { get; set; } = new();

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

    [BclXmlElement("ParticipantObjectDescription")]
    [XmlElement("ParticipantObjectDescription", IsUnwrapped = true)]
    public List<AtnaParticipantObjectDescription>? ParticipantObjectDescriptions { get; set; }
}

/// <summary>
/// Represents <c>ParticipantObjectDetail</c> with Base64-encoded <c>value</c> stored as <see cref="string"/>
/// so <c>System.Text.Xml.SourceGeneration</c> attribute fast paths remain active.
/// </summary>
public sealed class AtnaParticipantObjectDetail
{
    [BclXmlAttribute("type")]
    [XmlAttribute("type")]
    public string Type { get; set; } = "";

    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";

    public static AtnaParticipantObjectDetail CreateFromUtf8(string type, string utf8Value)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        ArgumentNullException.ThrowIfNull(utf8Value);
        return new AtnaParticipantObjectDetail
        {
            Type = type,
            Value = Convert.ToBase64String(Encoding.UTF8.GetBytes(utf8Value)),
        };
    }

    public static AtnaParticipantObjectDetail CreateFromBytes(string type, ReadOnlySpan<byte> bytes)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        return new AtnaParticipantObjectDetail
        {
            Type = type,
            Value = Convert.ToBase64String(bytes),
        };
    }

    public byte[] DecodeBytes() => Convert.FromBase64String(Value);

    public string DecodeUtf8() => Encoding.UTF8.GetString(DecodeBytes());
}

public sealed class AtnaParticipantObjectDescription
{
    [BclXmlElement("MPPS")]
    [XmlElement("MPPS", IsUnwrapped = true)]
    public List<AtnaUidRef>? Mpps { get; set; }

    [BclXmlElement("Accession")]
    [XmlElement("Accession", IsUnwrapped = true)]
    public List<AtnaNumberRef>? Accessions { get; set; }

    [BclXmlElement("SOPClass")]
    [XmlElement("SOPClass", IsUnwrapped = true)]
    public List<AtnaSopClassRef>? SopClasses { get; set; }
}

public sealed class AtnaUidRef
{
    [BclXmlAttribute("UID")]
    [XmlAttribute("UID")]
    public string Uid { get; set; } = "";
}

public sealed class AtnaNumberRef
{
    [BclXmlAttribute("Number")]
    [XmlAttribute("Number")]
    public string Number { get; set; } = "";
}

public sealed class AtnaSopClassRef
{
    [BclXmlAttribute("UID")]
    [XmlAttribute("UID")]
    public string Uid { get; set; } = "";

    [BclXmlAttribute("NumberOfInstances")]
    [XmlAttribute("NumberOfInstances")]
    public string? NumberOfInstances { get; set; }
}
