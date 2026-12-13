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
            Timestamp = new LegacyTimestamp
            {
                Id = header.Timestamp!.Id, Created = header.Timestamp.Created, Expires = header.Timestamp.Expires,
            },
            Assertion = new()
            {
                Id = assertion.Id, IssueInstant = assertion.IssueInstant, Version = assertion.Version,
                Issuer = assertion.Issuer,
                Signature = assertion.Signature is { } signature ? new()
                {
                    SignedInfo = signature.SignedInfo,
                    SignatureValue = signature.SignatureValue,
                    KeyInfo = signature.KeyInfo is { } key ? new() { X509Data = key.X509Data } : null,
                } : null,
                Subject = assertion.Subject is { } subject ? new()
                {
                    NameId = subject.NameId,
                    SubjectConfirmation = subject.SubjectConfirmation is { } confirmation
                        ? new() { Method = confirmation.Method } : null,
                } : null,
                Conditions = assertion.Conditions,
                AuthnStatement = assertion.AuthnStatement is { } authn ? new()
                {
                    AuthnInstant = authn.AuthnInstant,
                    SessionIndex = authn.SessionIndex,
                    AuthnContext = authn.AuthnContext,
                } : null,
                AttributeStatement = new()
                {
                    Attributes = attributes.Select(a => new LegacySamlAttributeEntry
                    {
                        Name = a.Name, NameFormat = a.NameFormat,
                        AttributeValues = a.AttributeValues!.Select(v => new LegacySamlAttributeValue
                        {
                            StringValue = v.StringValue, Role = LegacyCode(v.Role), PurposeOfUse = LegacyCode(v.PurposeOfUse),
                        }).ToList(),
                    }).ToList(),
                },
            },
        };
    }

    private static SamlHl7CodedElement? LegacyCode(SamlHl7CodedElement? value) => value is null ? null : new()
    {
        Code = value.Code, CodeSystem = value.CodeSystem, CodeSystemName = value.CodeSystemName,
        DisplayName = value.DisplayName,
    };

    [BclXmlElement("Timestamp", Namespace = CarequalityNamespaces.Wsu)]
    [XmlElement("Timestamp", Namespace = CarequalityNamespaces.Wsu)]
    public LegacyTimestamp? Timestamp { get; set; }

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
    public LegacyXmlDsigSignature? Signature { get; set; }

    [BclXmlElement("Subject", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("Subject", Namespace = CarequalityNamespaces.Saml2)]
    public LegacySamlSubject? Subject { get; set; }

    [BclXmlElement("Conditions", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("Conditions", Namespace = CarequalityNamespaces.Saml2)]
    public SamlConditions? Conditions { get; set; }

    [BclXmlElement("AuthnStatement", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("AuthnStatement", Namespace = CarequalityNamespaces.Saml2)]
    public LegacySamlAuthnStatement? AuthnStatement { get; set; }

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

// Keep the unqualified attribute solely for the old fast-path oracle.
public sealed class LegacyTimestamp
{
    [BclXmlAttribute("Id")]
    [XmlAttribute("Id")]
    public string Id { get; set; } = "";

    [BclXmlElement("Created", Namespace = CarequalityNamespaces.Wsu)]
    [XmlElement("Created", Namespace = CarequalityNamespaces.Wsu)]
    public string Created { get; set; } = "";

    [BclXmlElement("Expires", Namespace = CarequalityNamespaces.Wsu)]
    [XmlElement("Expires", Namespace = CarequalityNamespaces.Wsu)]
    public string Expires { get; set; } = "";
}

// Preserve the reachable pre-XUA shapes and the context-wide null handling.
public sealed class LegacySamlSubject
{
    [BclXmlElement("NameID", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("NameID", Namespace = CarequalityNamespaces.Saml2)]
    public SamlFormattedValue? NameId { get; set; }

    [BclXmlElement("SubjectConfirmation", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("SubjectConfirmation", Namespace = CarequalityNamespaces.Saml2)]
    public LegacySamlSubjectConfirmation? SubjectConfirmation { get; set; }
}

public sealed class LegacySamlSubjectConfirmation
{
    [BclXmlAttribute("Method")]
    [XmlAttribute("Method")]
    public string Method { get; set; } = "urn:oasis:names:tc:SAML:2.0:cm:holder-of-key";
}

public sealed class LegacySamlAuthnStatement
{
    [BclXmlAttribute("AuthnInstant")]
    [XmlAttribute("AuthnInstant")]
    public string AuthnInstant { get; set; } = "";

    [BclXmlAttribute("SessionIndex")]
    [XmlAttribute("SessionIndex")]
    public string? SessionIndex { get; set; }

    [BclXmlElement("AuthnContext", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("AuthnContext", Namespace = CarequalityNamespaces.Saml2)]
    public SamlAuthnContext? AuthnContext { get; set; }
}

public sealed class LegacyXmlDsigSignature
{
    [BclXmlElement("SignedInfo", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("SignedInfo", Namespace = CarequalityNamespaces.XmlDsig)]
    public XmlDsigSignedInfo? SignedInfo { get; set; }

    [BclXmlElement("SignatureValue", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("SignatureValue", Namespace = CarequalityNamespaces.XmlDsig)]
    public string SignatureValue { get; set; } = "";

    [BclXmlElement("KeyInfo", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("KeyInfo", Namespace = CarequalityNamespaces.XmlDsig)]
    public LegacyXmlDsigKeyInfo? KeyInfo { get; set; }
}

public sealed class LegacyXmlDsigKeyInfo
{
    [BclXmlElement("X509Data", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("X509Data", Namespace = CarequalityNamespaces.XmlDsig)]
    public XmlDsigX509Data? X509Data { get; set; }
}
