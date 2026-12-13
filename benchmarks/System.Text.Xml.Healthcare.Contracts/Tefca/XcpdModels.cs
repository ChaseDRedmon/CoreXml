using System.Text.Xml.Serialization;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;

namespace System.Text.Xml.Healthcare.Contracts.Tefca;

// Qualified ITI-55 profile. Keep the original benchmark shapes independent
// so its span fast-path and byte comparisons remain reproducible.
[BclXmlRoot("PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
[XmlRoot("PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
public sealed class XcpdRequest
{
    [BclXmlAttribute("ITSVersion")]
    [XmlAttribute("ITSVersion")]
    public string ItsVersion { get; set; } = "XML_1.0";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIdentifier? Id { get; set; }

    [BclXmlElement("creationTime", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("creationTime", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdValueElement? CreationTime { get; set; }

    [BclXmlElement("interactionId", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("interactionId", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIdentifier? InteractionId { get; set; }

    [BclXmlElement("processingCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("processingCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? ProcessingCode { get; set; }

    [BclXmlElement("processingModeCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("processingModeCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? ProcessingModeCode { get; set; }

    [BclXmlElement("acceptAckCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("acceptAckCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? AcceptAckCode { get; set; }

    [BclXmlElement("receiver", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("receiver", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdCommunicationFunction>? Receivers { get; set; }

    [BclXmlElement("respondTo", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("respondTo", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdRespondTo? RespondTo { get; set; }

    [BclXmlElement("sender", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("sender", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCommunicationFunction? Sender { get; set; }

    [BclXmlElement("controlActProcess", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("controlActProcess", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdRequestControlActProcess? ControlActProcess { get; set; }
}

[BclXmlRoot("PRPA_IN201306UV02", Namespace = TefcaNamespaces.Hl7V3)]
[XmlRoot("PRPA_IN201306UV02", Namespace = TefcaNamespaces.Hl7V3)]
public sealed class XcpdResponse
{
    [BclXmlAttribute("ITSVersion")]
    [XmlAttribute("ITSVersion")]
    public string ItsVersion { get; set; } = "XML_1.0";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIdentifier? Id { get; set; }

    [BclXmlElement("creationTime", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("creationTime", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdValueElement? CreationTime { get; set; }

    [BclXmlElement("interactionId", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("interactionId", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIdentifier? InteractionId { get; set; }

    [BclXmlElement("processingCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("processingCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? ProcessingCode { get; set; }

    [BclXmlElement("processingModeCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("processingModeCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? ProcessingModeCode { get; set; }

    [BclXmlElement("acceptAckCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("acceptAckCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? AcceptAckCode { get; set; }

    [BclXmlElement("receiver", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("receiver", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdCommunicationFunction>? Receivers { get; set; }

    [BclXmlElement("sender", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("sender", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCommunicationFunction? Sender { get; set; }

    [BclXmlElement("acknowledgement", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("acknowledgement", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdAcknowledgement? Acknowledgement { get; set; }

    [BclXmlElement("controlActProcess", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("controlActProcess", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdResponseControlActProcess? ControlActProcess { get; set; }
}

public sealed class XcpdRequestControlActProcess
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "CACT";

    [BclXmlAttribute("moodCode")]
    [XmlAttribute("moodCode")]
    public string MoodCode { get; set; } = "EVN";

    [BclXmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? Code { get; set; }

    [BclXmlElement("authorOrPerformer", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("authorOrPerformer", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdAuthor>? Authors { get; set; }

    [BclXmlElement("queryByParameter", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("queryByParameter", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdQueryByParameter? QueryByParameter { get; set; }
}

public sealed class XcpdQueryByParameter
{
    [BclXmlElement("queryId", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("queryId", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIdentifier? QueryId { get; set; }

    [BclXmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? StatusCode { get; set; }

    [BclXmlElement("responseModalityCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("responseModalityCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? ResponseModalityCode { get; set; }

    [BclXmlElement("responsePriorityCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("responsePriorityCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? ResponsePriorityCode { get; set; }

    [BclXmlElement("matchCriterionList", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("matchCriterionList", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdMatchCriterionList? MatchCriterionList { get; set; }

    [BclXmlElement("parameterList", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("parameterList", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdParameterList? ParameterList { get; set; }
}

public sealed class XcpdParameterList
{
    [BclXmlElement("livingSubjectAdministrativeGender", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("livingSubjectAdministrativeGender", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdGenderParam? LivingSubjectAdministrativeGender { get; set; }

    [BclXmlElement("livingSubjectBirthTime", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("livingSubjectBirthTime", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdBirthTimeParam? LivingSubjectBirthTime { get; set; }

    [BclXmlElement("livingSubjectId", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("livingSubjectId", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdSubjectIdParam>? LivingSubjectIds { get; set; }

    [BclXmlElement("livingSubjectName", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("livingSubjectName", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdNameParam>? LivingSubjectNames { get; set; }

    [BclXmlElement("mothersMaidenName", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("mothersMaidenName", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdNameParam>? MothersMaidenNames { get; set; }

    [BclXmlElement("patientAddress", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("patientAddress", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdAddressParam? PatientAddress { get; set; }

    [BclXmlElement("patientTelecom", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("patientTelecom", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdTelecomParam? PatientTelecom { get; set; }

    [BclXmlElement("principalCareProviderId", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("principalCareProviderId", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdProviderId>? PrincipalCareProviderIds { get; set; }
}

public sealed class XcpdNameParam
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdPersonName? Value { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string SemanticsText { get; set; } = "LivingSubject.name";
}

public sealed class XcpdResponseControlActProcess
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "CACT";

    [BclXmlAttribute("moodCode")]
    [XmlAttribute("moodCode")]
    public string MoodCode { get; set; } = "EVN";

    [BclXmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? Code { get; set; }

    [BclXmlElement("subject", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("subject", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdResponseSubject>? Subjects { get; set; }

    [BclXmlElement("reasonOf", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("reasonOf", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdReason>? Reasons { get; set; }

    [BclXmlElement("queryAck", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("queryAck", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdQueryAck? QueryAck { get; set; }

    [BclXmlElement("queryByParameter", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("queryByParameter", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdQueryByParameter? QueryByParameter { get; set; }
}

public sealed class XcpdResponseSubject
{
    [BclXmlAttribute("typeCode")]
    [XmlAttribute("typeCode")]
    public string TypeCode { get; set; } = "SUBJ";

    [BclXmlElement("registrationEvent", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("registrationEvent", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdRegistrationEvent? RegistrationEvent { get; set; }
}

public sealed class XcpdRegistrationEvent
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "REG";

    [BclXmlAttribute("moodCode")]
    [XmlAttribute("moodCode")]
    public string MoodCode { get; set; } = "EVN";

    [BclXmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? StatusCode { get; set; }

    [BclXmlElement("subject1", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("subject1", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdSubjectPatient? Subject1 { get; set; }

    [BclXmlElement("custodian", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("custodian", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCustodian? Custodian { get; set; }
}

public sealed class XcpdSubjectPatient
{
    [BclXmlAttribute("typeCode")]
    [XmlAttribute("typeCode")]
    public string TypeCode { get; set; } = "SBJ";

    [BclXmlElement("patient", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("patient", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdMatchedPatient? Patient { get; set; }
}

public sealed class XcpdMatchedPatient
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "PAT";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdIdentifier>? Ids { get; set; }

    [BclXmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? StatusCode { get; set; }

    [BclXmlElement("patientPerson", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("patientPerson", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdPatientPerson? PatientPerson { get; set; }

    [BclXmlElement("subjectOf1", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("subjectOf1", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdMatchObservationWrapper? SubjectOf1 { get; set; }
}

public sealed class XcpdPatientPerson
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "PSN";

    [BclXmlAttribute("determinerCode")]
    [XmlAttribute("determinerCode")]
    public string DeterminerCode { get; set; } = "INSTANCE";

    [BclXmlElement("name", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("name", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdPersonName>? Names { get; set; }

    [BclXmlElement("telecom", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("telecom", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdTelecom>? Telecoms { get; set; }

    [BclXmlElement("administrativeGenderCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("administrativeGenderCode", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? AdministrativeGenderCode { get; set; }

    [BclXmlElement("birthTime", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("birthTime", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdValueElement? BirthTime { get; set; }

    [BclXmlElement("addr", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("addr", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdPostalAddress>? Addresses { get; set; }

    [BclXmlElement("asOtherIDs", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("asOtherIDs", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdOtherIds>? OtherIds { get; set; }
}

public sealed class XcpdMatchObservationWrapper
{
    [BclXmlElement("queryMatchObservation", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("queryMatchObservation", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdQueryMatchObservation? QueryMatchObservation { get; set; }
}

public sealed class XcpdQueryMatchObservation
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "OBS";

    [BclXmlAttribute("moodCode")]
    [XmlAttribute("moodCode")]
    public string MoodCode { get; set; } = "EVN";

    [BclXmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? Code { get; set; }

    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdInteger? Value { get; set; }
}

public sealed class XcpdAuthor
{
    [BclXmlAttribute("typeCode")]
    [XmlAttribute("typeCode")]
    public string TypeCode { get; set; } = "AUT";

    [BclXmlElement("assignedDevice", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("assignedDevice", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdAssignedDevice? AssignedDevice { get; set; }
}

public sealed class XcpdAssignedDevice
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "ASSIGNED";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdIdentifier>? Ids { get; set; }
}

public sealed class XcpdOtherIds
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "PAT";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdIdentifier>? Ids { get; set; }

    [BclXmlElement("scopingOrganization", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("scopingOrganization", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdRepresentedOrganization? ScopingOrganization { get; set; }
}

public sealed class XcpdMatchCriterionList
{
    [BclXmlElement("minimumDegreeMatch", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("minimumDegreeMatch", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdMatchCriterion? MinimumDegreeMatch { get; set; }
}

public sealed class XcpdMatchCriterion
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdInteger? Value { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string? SemanticsText { get; set; }
}

public sealed class XcpdCustodian
{
    [BclXmlAttribute("typeCode")]
    [XmlAttribute("typeCode")]
    public string TypeCode { get; set; } = "CST";

    [BclXmlElement("assignedEntity", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("assignedEntity", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdAssignedEntity? AssignedEntity { get; set; }
}

public sealed class XcpdAssignedEntity
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "ASSIGNED";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdIdentifier>? Ids { get; set; }

    [BclXmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? Code { get; set; }
}

public sealed class XcpdReason
{
    [BclXmlAttribute("typeCode")]
    [XmlAttribute("typeCode")]
    public string TypeCode { get; set; } = "RSON";

    [BclXmlElement("detectedIssueEvent", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("detectedIssueEvent", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIssue? DetectedIssueEvent { get; set; }
}

public sealed class XcpdIssue
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "ALRT";

    [BclXmlAttribute("moodCode")]
    [XmlAttribute("moodCode")]
    public string MoodCode { get; set; } = "EVN";

    [BclXmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? Code { get; set; }

    [BclXmlElement("mitigatedBy", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("mitigatedBy", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdMitigation>? Mitigations { get; set; }
}

public sealed class XcpdMitigation
{
    [BclXmlAttribute("typeCode")]
    [XmlAttribute("typeCode")]
    public string TypeCode { get; set; } = "MITGT";

    [BclXmlElement("detectedIssueManagement", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("detectedIssueManagement", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIssueManagement? DetectedIssueManagement { get; set; }
}

public sealed class XcpdIssueManagement
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "ACT";

    [BclXmlAttribute("moodCode")]
    [XmlAttribute("moodCode")]
    public string MoodCode { get; set; } = "EVN";

    [BclXmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdCodeElement? Code { get; set; }
}

public sealed class XcpdProviderId
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIdentifier? Value { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string SemanticsText { get; set; } = "AssignedProvider.id";
}

public sealed class XcpdAddressParam
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdPostalAddress>? Values { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string SemanticsText { get; set; } = "Patient.addr";
}

public sealed class XcpdTelecomParam
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<XcpdTelecom>? Values { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string SemanticsText { get; set; } = "Patient.telecom";
}
