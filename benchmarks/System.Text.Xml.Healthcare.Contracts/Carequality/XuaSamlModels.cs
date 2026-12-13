using System.Text.Xml.Serialization;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;
using BclXmlText = System.Xml.Serialization.XmlTextAttribute;

namespace System.Text.Xml.Healthcare.Contracts.Carequality;

/// <summary>
/// Clean-room dual-attributed DTO for a Carequality / IHE XUA WS-Security SOAP 1.2 header
/// (<c>wsse:Security</c>) carrying <c>wsu:Timestamp</c> and a <c>saml2:Assertion</c>.
/// </summary>
[BclXmlRoot("Security", Namespace = CarequalityNamespaces.Wsse)]
[XmlRoot("Security", Namespace = CarequalityNamespaces.Wsse)]
public sealed class WsseSecurityHeader
{
    [BclXmlElement("Timestamp", Namespace = CarequalityNamespaces.Wsu)]
    [XmlElement("Timestamp", Namespace = CarequalityNamespaces.Wsu)]
    public WsuTimestamp? Timestamp { get; set; }

    [BclXmlElement("Assertion", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("Assertion", Namespace = CarequalityNamespaces.Saml2)]
    public SamlAssertion? Assertion { get; set; }
}

public sealed class WsuTimestamp
{
    [BclXmlAttribute("Id", Namespace = CarequalityNamespaces.Wsu, Form = System.Xml.Schema.XmlSchemaForm.Qualified)]
    [XmlAttribute("Id", Namespace = CarequalityNamespaces.Wsu)]
    public string Id { get; set; } = "";

    [BclXmlElement("Created", Namespace = CarequalityNamespaces.Wsu)]
    [XmlElement("Created", Namespace = CarequalityNamespaces.Wsu)]
    public string Created { get; set; } = "";

    [BclXmlElement("Expires", Namespace = CarequalityNamespaces.Wsu)]
    [XmlElement("Expires", Namespace = CarequalityNamespaces.Wsu)]
    public string Expires { get; set; } = "";
}

[BclXmlRoot("Assertion", Namespace = CarequalityNamespaces.Saml2)]
[XmlRoot("Assertion", Namespace = CarequalityNamespaces.Saml2)]
public sealed class SamlAssertion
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
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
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
    [XmlElement("AttributeStatement", Namespace = CarequalityNamespaces.Saml2, IsUnwrapped = true)]
    public List<SamlAttributeStatement>? AttributeStatements { get; set; }
}

public sealed class SamlFormattedValue
{
    [BclXmlAttribute("Format")]
    [XmlAttribute("Format")]
    public string? Format { get; set; }

    [BclXmlText]
    [XmlText]
    public string Value { get; set; } = "";
}

public sealed class SamlSubject
{
    [BclXmlElement("NameID", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("NameID", Namespace = CarequalityNamespaces.Saml2)]
    public SamlFormattedValue? NameId { get; set; }

    [BclXmlElement("SubjectConfirmation", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("SubjectConfirmation", Namespace = CarequalityNamespaces.Saml2)]
    public SamlSubjectConfirmation? SubjectConfirmation { get; set; }
}

public sealed class SamlSubjectConfirmation
{
    [BclXmlAttribute("Method")]
    [XmlAttribute("Method")]
    public string Method { get; set; } = "urn:oasis:names:tc:SAML:2.0:cm:holder-of-key";

    [BclXmlElement("SubjectConfirmationData", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("SubjectConfirmationData", Namespace = CarequalityNamespaces.Saml2)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public SamlSubjectConfirmationData? SubjectConfirmationData { get; set; }
}

public sealed class SamlSubjectConfirmationData
{
    [BclXmlAttribute("Recipient")]
    [XmlAttribute("Recipient")]
    public string? Recipient { get; set; }

    [BclXmlAttribute("NotOnOrAfter")]
    [XmlAttribute("NotOnOrAfter")]
    public string? NotOnOrAfter { get; set; }

    [BclXmlElement("KeyInfo", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("KeyInfo", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public XmlDsigKeyInfo? KeyInfo { get; set; }
}

public sealed class SamlConditions
{
    [BclXmlAttribute("NotBefore")]
    [XmlAttribute("NotBefore")]
    public string NotBefore { get; set; } = "";

    [BclXmlAttribute("NotOnOrAfter")]
    [XmlAttribute("NotOnOrAfter")]
    public string NotOnOrAfter { get; set; } = "";

    [BclXmlElement("AudienceRestriction", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("AudienceRestriction", Namespace = CarequalityNamespaces.Saml2)]
    public SamlAudienceRestriction? AudienceRestriction { get; set; }
}

public sealed class SamlAudienceRestriction
{
    [BclXmlElement("Audience", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("Audience", Namespace = CarequalityNamespaces.Saml2, IsUnwrapped = true)]
    public List<string>? Audiences { get; set; }
}

public sealed class SamlAuthnStatement
{
    [BclXmlAttribute("AuthnInstant")]
    [XmlAttribute("AuthnInstant")]
    public string AuthnInstant { get; set; } = "";

    [BclXmlAttribute("SessionIndex")]
    [XmlAttribute("SessionIndex")]
    public string? SessionIndex { get; set; }

    [BclXmlElement("SubjectLocality", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("SubjectLocality", Namespace = CarequalityNamespaces.Saml2)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public SamlSubjectLocality? SubjectLocality { get; set; }

    [BclXmlElement("AuthnContext", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("AuthnContext", Namespace = CarequalityNamespaces.Saml2)]
    public SamlAuthnContext? AuthnContext { get; set; }
}

public sealed class SamlSubjectLocality
{
    [BclXmlAttribute("Address")]
    [XmlAttribute("Address")]
    public string? Address { get; set; }

    [BclXmlAttribute("DNSName")]
    [XmlAttribute("DNSName")]
    public string? DnsName { get; set; }
}

public sealed class SamlAuthnContext
{
    [BclXmlElement("AuthnContextClassRef", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("AuthnContextClassRef", Namespace = CarequalityNamespaces.Saml2)]
    public string AuthnContextClassRef { get; set; } = "urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport";
}

public sealed class SamlAttributeStatement
{
    [BclXmlElement("Attribute", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("Attribute", Namespace = CarequalityNamespaces.Saml2, IsUnwrapped = true)]
    public List<SamlAttributeEntry>? Attributes { get; set; }
}

public sealed class SamlAttributeEntry
{
    [BclXmlAttribute("Name")]
    [XmlAttribute("Name")]
    public string Name { get; set; } = "";

    [BclXmlAttribute("NameFormat")]
    [XmlAttribute("NameFormat")]
    public string? NameFormat { get; set; }

    [BclXmlElement("AttributeValue", Namespace = CarequalityNamespaces.Saml2)]
    [XmlElement("AttributeValue", Namespace = CarequalityNamespaces.Saml2, IsUnwrapped = true)]
    public List<SamlAttributeValue>? AttributeValues { get; set; }
}

/// <summary>One display string or one known HL7 code. No authorization semantics.</summary>
[XmlConverter(typeof(SamlAttributeValueConverter))]
public sealed class SamlAttributeValue
{
    [BclXmlText]
    public string? StringValue { get; set; }

    [BclXmlElement("Role", Namespace = CarequalityNamespaces.Hl7V3)]
    public SamlHl7CodedElement? Role { get; set; }

    [BclXmlElement("PurposeOfUse", Namespace = CarequalityNamespaces.Hl7V3)]
    public SamlHl7CodedElement? PurposeOfUse { get; set; }
}

[System.Xml.Serialization.XmlType("CE", Namespace = CarequalityNamespaces.Hl7V3)]
public sealed class SamlHl7CodedElement
{
    // The stock XmlSerializer resolves the type name while in namespace scope.
    [BclXmlAttribute("type", Namespace = SamlAttributeValueConverter.Xsi)]
    [XmlIgnore]
    public System.Xml.XmlQualifiedName? ExplicitType { get; set; }

    [BclXmlAttribute("code")]
    [XmlAttribute("code")]
    public string Code { get; set; } = "";

    [BclXmlAttribute("codeSystem")]
    [XmlAttribute("codeSystem")]
    public string CodeSystem { get; set; } = "";

    [BclXmlAttribute("codeSystemName")]
    [XmlAttribute("codeSystemName")]
    public string? CodeSystemName { get; set; }

    [BclXmlAttribute("displayName")]
    [XmlAttribute("displayName")]
    public string? DisplayName { get; set; }
}

public sealed class XmlDsigSignature
{
    [BclXmlElement("SignedInfo", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("SignedInfo", Namespace = CarequalityNamespaces.XmlDsig)]
    public XmlDsigSignedInfo? SignedInfo { get; set; }

    [BclXmlElement("SignatureValue", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("SignatureValue", Namespace = CarequalityNamespaces.XmlDsig)]
    public string SignatureValue { get; set; } = "";

    [BclXmlElement("KeyInfo", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("KeyInfo", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public XmlDsigKeyInfo? KeyInfo { get; set; }
}

public sealed class XmlDsigSignedInfo
{
    [BclXmlElement("CanonicalizationMethod", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("CanonicalizationMethod", Namespace = CarequalityNamespaces.XmlDsig)]
    public XmlDsigAlgorithm? CanonicalizationMethod { get; set; }

    [BclXmlElement("SignatureMethod", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("SignatureMethod", Namespace = CarequalityNamespaces.XmlDsig)]
    public XmlDsigAlgorithm? SignatureMethod { get; set; }

    [BclXmlElement("Reference", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("Reference", Namespace = CarequalityNamespaces.XmlDsig)]
    public XmlDsigReference? Reference { get; set; }
}

public sealed class XmlDsigAlgorithm
{
    [BclXmlAttribute("Algorithm")]
    [XmlAttribute("Algorithm")]
    public string Algorithm { get; set; } = "";
}

public sealed class XmlDsigReference
{
    [BclXmlAttribute("URI")]
    [XmlAttribute("URI")]
    public string Uri { get; set; } = "";

    [BclXmlElement("DigestMethod", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("DigestMethod", Namespace = CarequalityNamespaces.XmlDsig)]
    public XmlDsigAlgorithm? DigestMethod { get; set; }

    [BclXmlElement("DigestValue", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("DigestValue", Namespace = CarequalityNamespaces.XmlDsig)]
    public string DigestValue { get; set; } = "";
}

public sealed class XmlDsigKeyInfo
{
    [BclXmlElement("KeyName", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("KeyName", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public string? KeyName { get; set; }

    [BclXmlElement("X509Data", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("X509Data", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public XmlDsigX509Data? X509Data { get; set; }
}

public sealed class XmlDsigX509Data
{
    [BclXmlElement("X509SubjectName", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("X509SubjectName", Namespace = CarequalityNamespaces.XmlDsig)]
    public string X509SubjectName { get; set; } = "";

    [BclXmlElement("X509Certificate", Namespace = CarequalityNamespaces.XmlDsig)]
    [XmlElement("X509Certificate", Namespace = CarequalityNamespaces.XmlDsig)]
    public string X509Certificate { get; set; } = "";
}
