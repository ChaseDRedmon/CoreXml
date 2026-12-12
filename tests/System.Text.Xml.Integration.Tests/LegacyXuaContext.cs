using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Serialization;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;

namespace SystemTextXml.Integration.Tests;

// Test-only compatibility projection for the original single-statement, nested Value benchmark.
[XmlSourceGenerationOptions(DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull)]
[XmlSerializable(typeof(LegacyWsseSecurityHeader))]
public sealed partial class LegacyXuaContext : XmlSerializerContext;

[BclXmlRoot("Security", Namespace = CarequalityNamespaces.Wsse)]
[XmlRoot("Security", Namespace = CarequalityNamespaces.Wsse)]
public sealed class LegacyWsseSecurityHeader
{
    public static LegacyWsseSecurityHeader From(WsseSecurityHeader header)
    {
        var assertion = header.Assertion!;
        var attributes = assertion.AttributeStatements!.Single().Attributes!;
        return new()
        {
            Timestamp = header.Timestamp,
            Assertion = new()
            {
                Id = assertion.Id, IssueInstant = assertion.IssueInstant, Version = assertion.Version,
                Issuer = assertion.Issuer, Signature = assertion.Signature, Subject = assertion.Subject,
                Conditions = assertion.Conditions, AuthnStatement = assertion.AuthnStatement,
                AttributeStatement = new()
                {
                    Attributes = attributes.Select(a => new LegacySamlAttributeEntry
                    {
                        Name = a.Name, NameFormat = a.NameFormat,
                        AttributeValues = a.AttributeValues!.Select(v => new LegacySamlAttributeValue
                        {
                            StringValue = v.StringValue, Role = v.Role, PurposeOfUse = v.PurposeOfUse,
                        }).ToList(),
                    }).ToList(),
                },
            },
        };
    }

    [BclXmlElement("Timestamp", Namespace = CarequalityNamespaces.Wsu)]
    [XmlElement("Timestamp", Namespace = CarequalityNamespaces.Wsu)]
    public WsuTimestamp? Timestamp { get; set; }

    [BclXmlElement("Assertion", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("Assertion", Namespace = CarequalityNamespaces.Saml2)]
    public LegacySamlAssertion? Assertion { get; set; }
}

[BclXmlRoot("Assertion", Namespace = CarequalityNamespaces.Saml2)]
[XmlRoot("Assertion", Namespace = CarequalityNamespaces.Saml2)]
public sealed class LegacySamlAssertion
{
    [BclXmlAttribute("ID")]
    [XmlAttribute("ID")]
    public string Id { get; set; } = "";

    [BclXmlAttribute("IssueInstant")]
    [XmlAttribute("IssueInstant")]
    public string IssueInstant { get; set; } = "";

    [BclXmlAttribute("Version")]
    [XmlAttribute("Version")]
    public string Version { get; set; } = "2.0";

    [BclXmlElement("Issuer", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("Issuer", Namespace = CarequalityNamespaces.Saml2)]
    public SamlFormattedValue? Issuer { get; set; }

    [BclXmlElement("Signature", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("Signature", Namespace = CarequalityNamespaces.XmlDsig)]
    public XmlDsigSignature? Signature { get; set; }

    [BclXmlElement("Subject", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("Subject", Namespace = CarequalityNamespaces.Saml2)]
    public SamlSubject? Subject { get; set; }

    [BclXmlElement("Conditions", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("Conditions", Namespace = CarequalityNamespaces.Saml2)]
    public SamlConditions? Conditions { get; set; }

    [BclXmlElement("AuthnStatement", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("AuthnStatement", Namespace = CarequalityNamespaces.Saml2)]
    public SamlAuthnStatement? AuthnStatement { get; set; }

    [BclXmlElement("AttributeStatement", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("AttributeStatement", Namespace = CarequalityNamespaces.Saml2)]
    public LegacySamlAttributeStatement? AttributeStatement { get; set; }
}

public sealed class LegacySamlAttributeStatement
{
    [BclXmlElement("Attribute", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("Attribute", Namespace = CarequalityNamespaces.Saml2, IsUnwrapped = true)]
    public List<LegacySamlAttributeEntry>? Attributes { get; set; }
}

public sealed class LegacySamlAttributeEntry
{
    [BclXmlAttribute("Name")]
    [XmlAttribute("Name")]
    public string Name { get; set; } = "";

    [BclXmlAttribute("NameFormat")]
    [XmlAttribute("NameFormat")]
    public string? NameFormat { get; set; }

    [BclXmlElement("AttributeValue", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("AttributeValue", Namespace = CarequalityNamespaces.Saml2, IsUnwrapped = true)]
    public List<LegacySamlAttributeValue>? AttributeValues { get; set; }
}

public sealed class LegacySamlAttributeValue
{
    [BclXmlElement("Value", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("Value", Namespace = CarequalityNamespaces.Saml2)]
    public string? StringValue { get; set; }

    [BclXmlElement("Role", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("Role", Namespace = CarequalityNamespaces.Hl7V3)]
    public SamlHl7CodedElement? Role { get; set; }

    [BclXmlElement("PurposeOfUse", Namespace = CarequalityNamespaces.Hl7V3)]
    [XmlElement("PurposeOfUse", Namespace = CarequalityNamespaces.Hl7V3)]
    public SamlHl7CodedElement? PurposeOfUse { get; set; }
}
