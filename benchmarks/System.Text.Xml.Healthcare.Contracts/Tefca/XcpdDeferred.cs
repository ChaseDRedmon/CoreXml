using System.Text.Xml.Serialization;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;

namespace System.Text.Xml.Healthcare.Contracts.Tefca;

[BclXmlRoot("MCCI_IN000002UV01", Namespace = TefcaNamespaces.Hl7V3)]
[XmlRoot("MCCI_IN000002UV01", Namespace = TefcaNamespaces.Hl7V3)]
public sealed class XcpdAccept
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
}

public sealed class XcpdRespondTo
{
    [BclXmlAttribute("typeCode")]
    [XmlAttribute("typeCode")]
    public string TypeCode { get; set; } = "RSP";

    [BclXmlElement("telecom", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("telecom", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdTelecom? Telecom { get; set; }

    [BclXmlElement("entityRsp", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("entityRsp", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdReplyEntity? Entity { get; set; }
}

public sealed class XcpdReplyEntity
{
    [BclXmlAttribute("classCode")]
    [XmlAttribute("classCode")]
    public string ClassCode { get; set; } = "ENT";

    [BclXmlAttribute("determinerCode")]
    [XmlAttribute("determinerCode")]
    public string DeterminerCode { get; set; } = "INSTANCE";

    [BclXmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    [XmlElement("id", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdIdentifier? Id { get; set; }
}

/// <summary>Synthetic ITI-55 transmissions. Correlation and transport belong to the test gateways.</summary>
public static class XcpdDeferred
{
    public static XcpdRequest Query(int seed, Uri callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        XcpdRequest query = XcpdFixtures.Request(seed);
        query.ControlActProcess!.QueryByParameter!.ResponsePriorityCode!.Code = "D";
        query.RespondTo = new()
        {
            Telecom = new() { Value = callback.AbsoluteUri },
            Entity = new() { Id = new() { Root = XcpdFixtures.Initiator + ".1" } },
        };
        return query;
    }

    public static XcpdAccept AcknowledgeQuery(XcpdIdentifier target, bool supported) =>
        Acknowledge(target, XcpdFixtures.Responder, XcpdFixtures.Initiator, supported ? "CA" : "AE",
            supported ? null : "NS250", supported ? null : "Unsupported processing mode");

    public static XcpdAccept AcknowledgeResult(XcpdIdentifier target, bool correlated) =>
        Acknowledge(target, XcpdFixtures.Initiator, XcpdFixtures.Responder, correlated ? "AA" : "AE",
            null, correlated ? null : "No matching pending request");

    private static XcpdAccept Acknowledge(XcpdIdentifier target, string from, string to, string code,
        string? error, string? text)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new()
        {
            Id = new() { Root = from + ".300", Extension = "ACK-" + Guid.NewGuid().ToString("N") },
            CreationTime = new() { Value = from is XcpdFixtures.Responder ? "20260401120001+0000" : "20260401120101+0000" },
            InteractionId = new() { Root = "2.16.840.1.113883.1.6", Extension = "MCCI_IN000002UV01" },
            ProcessingCode = new() { Code = "P" },
            ProcessingModeCode = new() { Code = "T" },
            AcceptAckCode = new() { Code = "NE" },
            Receivers = [XcpdFixtures.Endpoint("RCV", to, to)],
            Sender = XcpdFixtures.Endpoint("SND", from, from),
            Acknowledgement = new()
            {
                TypeCode = new() { Code = code },
                TargetMessage = new() { Id = target },
                Details = text is null ? null :
                [
                    new()
                    {
                        TypeCode = "E",
                        Code = error is null ? null : new() { Code = error, DisplayName = text },
                        Text = text,
                    },
                ],
            },
        };
    }
}
