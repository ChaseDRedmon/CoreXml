using System.Text.Xml.Serialization;

namespace System.Text.Xml.Healthcare.Contracts.Atna;

/// <summary>
/// Source-generated <see cref="XmlSerializerContext"/> for all DICOM PS3.15 Annex A.5.1
/// and legacy RFC 3881 IHE ITI-20 (ATNA) audit message contracts.
/// </summary>
[XmlSourceGenerationOptions(DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull)]
[XmlSerializable(typeof(AtnaAuditMessage))]
[XmlSerializable(typeof(AtnaEventIdentification))]
[XmlSerializable(typeof(AtnaCodedValue))]
[XmlSerializable(typeof(AtnaActiveParticipant))]
[XmlSerializable(typeof(AtnaMediaIdentifier))]
[XmlSerializable(typeof(AtnaAuditSourceIdentification))]
[XmlSerializable(typeof(AtnaParticipantObjectIdentification))]
[XmlSerializable(typeof(AtnaParticipantObjectDetail))]
[XmlSerializable(typeof(AtnaParticipantObjectDescription))]
[XmlSerializable(typeof(AtnaUidRef))]
[XmlSerializable(typeof(AtnaNumberRef))]
[XmlSerializable(typeof(AtnaSopClassRef))]
[XmlSerializable(typeof(AtnaRfc3881AuditMessage))]
[XmlSerializable(typeof(AtnaRfc3881EventIdentification))]
[XmlSerializable(typeof(AtnaRfc3881CodedValue))]
[XmlSerializable(typeof(AtnaRfc3881ActiveParticipant))]
[XmlSerializable(typeof(AtnaRfc3881AuditSourceIdentification))]
[XmlSerializable(typeof(AtnaRfc3881ParticipantObjectIdentification))]
public sealed partial class AtnaXmlContext : XmlSerializerContext;
