using System.Text.Xml.Serialization;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;

namespace System.Text.Xml.Healthcare.Contracts.Tefca;

/// <summary>
/// Clean-room dual-attributed DTO for IHE ITI-55 XCPD Cross-Gateway Patient Discovery Request
/// (<c>PRPA_IN201305UV02</c> in <c>urn:hl7-org:v3</c>). 100% synthetic test/benchmark contract.
/// </summary>
[BclXmlRoot("PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
[XmlRoot("PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
public sealed class Iti55PatientDiscoveryRequest
{
    [BclXmlAttribute("ITSVersion")]
    [XmlAttribute("ITSVersion")]
    public string ItsVersion { get; set; } = "XML_1.0";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Identifier? Id { get; set; }

    [BclXmlElement("creationTime", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("creationTime", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7ValueElement? CreationTime { get; set; }

    [BclXmlElement("interactionId", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("interactionId", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Identifier? InteractionId { get; set; }

    [BclXmlElement("processingCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("processingCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? ProcessingCode { get; set; }

    [BclXmlElement("processingModeCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("processingModeCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? ProcessingModeCode { get; set; }

    [BclXmlElement("acceptAckCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("acceptAckCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? AcceptAckCode { get; set; }

    [BclXmlElement("receiver", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("receiver", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CommunicationFunction? Receiver { get; set; }

    [BclXmlElement("sender", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("sender", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CommunicationFunction? Sender { get; set; }

    [BclXmlElement("controlActProcess", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("controlActProcess", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55RequestControlActProcess? ControlActProcess { get; set; }
}

/// <summary>
/// Clean-room dual-attributed DTO for IHE ITI-55 XCPD Cross-Gateway Patient Discovery Response
/// (<c>PRPA_IN201306UV02</c> in <c>urn:hl7-org:v3</c>). 100% synthetic test/benchmark contract.
/// </summary>
[BclXmlRoot("PRPA_IN201306UV02", Namespace = TefcaNamespaces.Hl7V3)]
[XmlRoot("PRPA_IN201306UV02", Namespace = TefcaNamespaces.Hl7V3)]
public sealed class Iti55PatientDiscoveryResponse
{
    [BclXmlAttribute("ITSVersion")]
    [XmlAttribute("ITSVersion")]
    public string ItsVersion { get; set; } = "XML_1.0";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Identifier? Id { get; set; }

    [BclXmlElement("creationTime", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("creationTime", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7ValueElement? CreationTime { get; set; }

    [BclXmlElement("interactionId", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("interactionId", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Identifier? InteractionId { get; set; }

    [BclXmlElement("processingCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("processingCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? ProcessingCode { get; set; }

    [BclXmlElement("processingModeCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("processingModeCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? ProcessingModeCode { get; set; }

    [BclXmlElement("acceptAckCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("acceptAckCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? AcceptAckCode { get; set; }

    [BclXmlElement("receiver", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("receiver", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CommunicationFunction? Receiver { get; set; }

    [BclXmlElement("sender", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("sender", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CommunicationFunction? Sender { get; set; }

    [BclXmlElement("acknowledgement", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("acknowledgement", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Acknowledgement? Acknowledgement { get; set; }

    [BclXmlElement("controlActProcess", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("controlActProcess", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55ResponseControlActProcess? ControlActProcess { get; set; }
}

public sealed class Hl7Identifier
{
    [BclXmlAttribute("root")]
    [XmlAttribute("root")]
    public string Root { get; set; } = "";

    [BclXmlAttribute("extension")]
    [XmlAttribute("extension")]
    public string? Extension { get; set; }

    [BclXmlAttribute("assigningAuthorityName")]
    [XmlAttribute("assigningAuthorityName")]
    public string? AssigningAuthorityName { get; set; }
}

public sealed class Hl7ValueElement
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";
}

public sealed class Hl7CodeElement
{
    [BclXmlAttribute("code")]
    [XmlAttribute("code")]
    public string Code { get; set; } = "";

    [BclXmlAttribute("codeSystem")]
    [XmlAttribute("codeSystem")]
    public string? CodeSystem { get; set; }

    [BclXmlAttribute("displayName")]
    [XmlAttribute("displayName")]
    public string? DisplayName { get; set; }
}

public sealed class Hl7CommunicationFunction
{
    [BclXmlAttribute("typeCode")]
    [XmlAttribute("typeCode")]
    public string TypeCode { get; set; } = "RCV";

    [BclXmlElement("device", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("device", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Device? Device { get; set; }
}

public sealed class Hl7Device
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "DEV";

    [BclXmlAttribute("determinerCode")]
    [XmlAttribute("determinerCode")]
    public string DeterminerCode { get; set; } = "INSTANCE";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Identifier? Id { get; set; }

    [BclXmlElement("asAgent", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("asAgent", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Agent? AsAgent { get; set; }
}

public sealed class Hl7Agent
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "AGNT";

    [BclXmlElement("representedOrganization", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("representedOrganization", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7RepresentedOrganization? RepresentedOrganization { get; set; }
}

public sealed class Hl7RepresentedOrganization
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "ORG";

    [BclXmlAttribute("determinerCode")]
    [XmlAttribute("determinerCode")]
    public string DeterminerCode { get; set; } = "INSTANCE";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Identifier? Id { get; set; }

    [BclXmlElement("name", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("name", Namespace = TefcaNamespaces.Hl7V3)]
    public string? Name { get; set; }
}

public sealed class Hl7Acknowledgement
{
    [BclXmlElement("typeCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("typeCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? TypeCode { get; set; }

    [BclXmlElement("targetMessage", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("targetMessage", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7TargetMessage? TargetMessage { get; set; }
}

public sealed class Hl7TargetMessage
{
    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Identifier? Id { get; set; }
}

public sealed class Iti55RequestControlActProcess
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "CACT";

    [BclXmlAttribute("moodCode")]
    [XmlAttribute("moodCode")]
    public string MoodCode { get; set; } = "EVN";

    [BclXmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? Code { get; set; }

    [BclXmlElement("queryByParameter", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("queryByParameter", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55QueryByParameter? QueryByParameter { get; set; }
}

public sealed class Iti55QueryByParameter
{
    [BclXmlElement("queryId", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("queryId", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Identifier? QueryId { get; set; }

    [BclXmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? StatusCode { get; set; }

    [BclXmlElement("responseModalityCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("responseModalityCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? ResponseModalityCode { get; set; }

    [BclXmlElement("responsePriorityCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("responsePriorityCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? ResponsePriorityCode { get; set; }

    [BclXmlElement("parameterList", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("parameterList", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55ParameterList? ParameterList { get; set; }
}

public sealed class Iti55ParameterList
{
    [BclXmlElement("livingSubjectAdministrativeGender", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("livingSubjectAdministrativeGender", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55GenderParam? LivingSubjectAdministrativeGender { get; set; }

    [BclXmlElement("livingSubjectBirthTime", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("livingSubjectBirthTime", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55BirthTimeParam? LivingSubjectBirthTime { get; set; }

    [BclXmlElement("livingSubjectId", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("livingSubjectId", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<Iti55SubjectIdParam>? LivingSubjectIds { get; set; }

    [BclXmlElement("livingSubjectName", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("livingSubjectName", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55NameParam? LivingSubjectName { get; set; }

    [BclXmlElement("patientAddress", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("patientAddress", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55AddressParam? PatientAddress { get; set; }

    [BclXmlElement("patientTelecom", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("patientTelecom", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55TelecomParam? PatientTelecom { get; set; }
}

public sealed class Iti55GenderParam
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? Value { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string SemanticsText { get; set; } = "LivingSubject.administrativeGender";
}

public sealed class Iti55BirthTimeParam
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7ValueElement? Value { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string SemanticsText { get; set; } = "LivingSubject.birthTime";
}

public sealed class Iti55SubjectIdParam
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Identifier? Value { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string SemanticsText { get; set; } = "LivingSubject.id";
}

public sealed class Iti55NameParam
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7PersonName? Value { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string SemanticsText { get; set; } = "LivingSubject.name";
}

public sealed class Iti55AddressParam
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7PostalAddress? Value { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string SemanticsText { get; set; } = "Patient.addr";
}

public sealed class Iti55TelecomParam
{
    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Telecom? Value { get; set; }

    [BclXmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("semanticsText", Namespace = TefcaNamespaces.Hl7V3)]
    public string SemanticsText { get; set; } = "Patient.telecom";
}

public sealed class Hl7PersonName
{
    [BclXmlAttribute("use")]
    [XmlAttribute("use")]
    public string? Use { get; set; }

    [BclXmlElement("family", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("family", Namespace = TefcaNamespaces.Hl7V3)]
    public string? Family { get; set; }

    [BclXmlElement("given", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("given", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<string>? Given { get; set; }
}

public sealed class Hl7PostalAddress
{
    [BclXmlAttribute("use")]
    [XmlAttribute("use")]
    public string? Use { get; set; }

    [BclXmlElement("streetAddressLine", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("streetAddressLine", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<string>? StreetAddressLines { get; set; }

    [BclXmlElement("city", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("city", Namespace = TefcaNamespaces.Hl7V3)]
    public string? City { get; set; }

    [BclXmlElement("state", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("state", Namespace = TefcaNamespaces.Hl7V3)]
    public string? State { get; set; }

    [BclXmlElement("postalCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("postalCode", Namespace = TefcaNamespaces.Hl7V3)]
    public string? PostalCode { get; set; }

    [BclXmlElement("country", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("country", Namespace = TefcaNamespaces.Hl7V3)]
    public string? Country { get; set; }
}

public sealed class Hl7Telecom
{
    [BclXmlAttribute("use")]
    [XmlAttribute("use")]
    public string? Use { get; set; }

    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";
}

public sealed class Iti55ResponseControlActProcess
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "CACT";

    [BclXmlAttribute("moodCode")]
    [XmlAttribute("moodCode")]
    public string MoodCode { get; set; } = "EVN";

    [BclXmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? Code { get; set; }

    [BclXmlElement("subject", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("subject", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<Iti55ResponseSubject>? Subjects { get; set; }

    [BclXmlElement("queryAck", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("queryAck", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55QueryAck? QueryAck { get; set; }
}

public sealed class Iti55ResponseSubject
{
    [BclXmlAttribute("typeCode")]
    [XmlAttribute("typeCode")]
    public string TypeCode { get; set; } = "SUBJ";

    [BclXmlElement("registrationEvent", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("registrationEvent", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55RegistrationEvent? RegistrationEvent { get; set; }
}

public sealed class Iti55RegistrationEvent
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "REG";

    [BclXmlAttribute("moodCode")]
    [XmlAttribute("moodCode")]
    public string MoodCode { get; set; } = "EVN";

    [BclXmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? StatusCode { get; set; }

    [BclXmlElement("subject1", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("subject1", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55SubjectPatient? Subject1 { get; set; }
}

public sealed class Iti55SubjectPatient
{
    [BclXmlAttribute("typeCode")]
    [XmlAttribute("typeCode")]
    public string TypeCode { get; set; } = "SBJ";

    [BclXmlElement("patient", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("patient", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55MatchedPatient? Patient { get; set; }
}

public sealed class Iti55MatchedPatient
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "PAT";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<Hl7Identifier>? Ids { get; set; }

    [BclXmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("statusCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? StatusCode { get; set; }

    [BclXmlElement("patientPerson", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("patientPerson", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55PatientPerson? PatientPerson { get; set; }

    [BclXmlElement("providerOrganization", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("providerOrganization", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7RepresentedOrganization? ProviderOrganization { get; set; }

    [BclXmlElement("subjectOf1", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("subjectOf1", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55MatchObservationWrapper? SubjectOf1 { get; set; }
}

public sealed class Iti55PatientPerson
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "PSN";

    [BclXmlAttribute("determinerCode")]
    [XmlAttribute("determinerCode")]
    public string DeterminerCode { get; set; } = "INSTANCE";

    [BclXmlElement("name", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("name", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7PersonName? Name { get; set; }

    [BclXmlElement("telecom", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("telecom", Namespace = TefcaNamespaces.Hl7V3, IsUnwrapped = true)]
    public List<Hl7Telecom>? Telecoms { get; set; }

    [BclXmlElement("administrativeGenderCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("administrativeGenderCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? AdministrativeGenderCode { get; set; }

    [BclXmlElement("birthTime", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("birthTime", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7ValueElement? BirthTime { get; set; }

    [BclXmlElement("addr", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("addr", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7PostalAddress? Address { get; set; }
}

public sealed class Iti55MatchObservationWrapper
{
    [BclXmlElement("queryMatchObservation", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("queryMatchObservation", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55QueryMatchObservation? QueryMatchObservation { get; set; }
}

public sealed class Iti55QueryMatchObservation
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "COND";

    [BclXmlAttribute("moodCode")]
    [XmlAttribute("moodCode")]
    public string MoodCode { get; set; } = "EVN";

    [BclXmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("code", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? Code { get; set; }

    [BclXmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("value", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7ValueElement? Value { get; set; }
}

public sealed class Iti55QueryAck
{
    [BclXmlElement("queryId", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("queryId", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7Identifier? QueryId { get; set; }

    [BclXmlElement("queryResponseCode", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("queryResponseCode", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7CodeElement? QueryResponseCode { get; set; }

    [BclXmlElement("resultTotalQuantity", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("resultTotalQuantity", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7ValueElement? ResultTotalQuantity { get; set; }

    [BclXmlElement("resultCurrentQuantity", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("resultCurrentQuantity", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7ValueElement? ResultCurrentQuantity { get; set; }

    [BclXmlElement("resultRemainingQuantity", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("resultRemainingQuantity", Namespace = TefcaNamespaces.Hl7V3)]
    public Hl7ValueElement? ResultRemainingQuantity { get; set; }
}
