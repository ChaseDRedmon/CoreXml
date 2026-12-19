using System.Text.Xml.Cryptography;

namespace System.Text.Xml.Saml2;

/// <summary>OASIS SAML 2.0 (2005-03-15) namespace, element, binding, status, and algorithm URI constants.</summary>
public static class Saml2Constants
{
    /// <summary>SAML 2.0 Assertion namespace URI.</summary>
    public const string AssertionNamespace = "urn:oasis:names:tc:SAML:2.0:assertion";

    /// <summary>SAML 2.0 Protocol namespace URI.</summary>
    public const string ProtocolNamespace = "urn:oasis:names:tc:SAML:2.0:protocol";

    /// <summary>SAML 2.0 Metadata namespace URI.</summary>
    public const string MetadataNamespace = "urn:oasis:names:tc:SAML:2.0:metadata";

    /// <summary>SAML 2.0 HTTP-Redirect binding URI.</summary>
    public const string HttpRedirectBinding = "urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect";

    /// <summary>SAML 2.0 HTTP-POST binding URI.</summary>
    public const string HttpPostBinding = "urn:oasis:names:tc:SAML:2.0:bindings:HTTP-POST";

    /// <summary>SAML 2.0 unspecified NameID format URI.</summary>
    public const string NameIdFormatUnspecified = "urn:oasis:names:tc:SAML:1.1:nameid-format:unspecified";

    /// <summary>SAML 2.0 emailAddress NameID format URI.</summary>
    public const string NameIdFormatEmailAddress = "urn:oasis:names:tc:SAML:1.1:nameid-format:emailAddress";

    /// <summary>SAML 2.0 persistent NameID format URI.</summary>
    public const string NameIdFormatPersistent = "urn:oasis:names:tc:SAML:2.0:nameid-format:persistent";

    /// <summary>SAML 2.0 transient NameID format URI.</summary>
    public const string NameIdFormatTransient = "urn:oasis:names:tc:SAML:2.0:nameid-format:transient";

    /// <summary>SAML 2.0 entity NameID format URI.</summary>
    public const string NameIdFormatEntity = "urn:oasis:names:tc:SAML:2.0:nameid-format:entity";

    /// <summary>SAML 2.0 Bearer subject confirmation method URI.</summary>
    public const string SubjectConfirmationMethodBearer = "urn:oasis:names:tc:SAML:2.0:cm:bearer";

    /// <summary>SAML 2.0 Success status code URI.</summary>
    public const string StatusSuccess = "urn:oasis:names:tc:SAML:2.0:status:Success";

    /// <summary>SAML 2.0 Requester status code URI.</summary>
    public const string StatusRequester = "urn:oasis:names:tc:SAML:2.0:status:Requester";

    /// <summary>SAML 2.0 Responder status code URI.</summary>
    public const string StatusResponder = "urn:oasis:names:tc:SAML:2.0:status:Responder";

    /// <summary>SAML 2.0 PasswordProtectedTransport authentication context class URI.</summary>
    public const string AuthnContextPasswordProtectedTransport = "urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport";

    /// <summary>SAML 2.0 <c>saml:Assertion</c> expanded element name.</summary>
    public static XmlExpandedName AssertionElement { get; } = new("Assertion", AssertionNamespace);

    /// <summary>SAML 2.0 <c>saml:EncryptedAssertion</c> expanded element name.</summary>
    public static XmlExpandedName EncryptedAssertionElement { get; } = new("EncryptedAssertion", AssertionNamespace);

    /// <summary>SAML 2.0 <c>samlp:Response</c> expanded element name.</summary>
    public static XmlExpandedName ResponseElement { get; } = new("Response", ProtocolNamespace);

    /// <summary>SAML 2.0 <c>samlp:AuthnRequest</c> expanded element name.</summary>
    public static XmlExpandedName AuthnRequestElement { get; } = new("AuthnRequest", ProtocolNamespace);

    /// <summary>SAML 2.0 <c>samlp:LogoutRequest</c> expanded element name.</summary>
    public static XmlExpandedName LogoutRequestElement { get; } = new("LogoutRequest", ProtocolNamespace);

    /// <summary>SAML 2.0 <c>samlp:LogoutResponse</c> expanded element name.</summary>
    public static XmlExpandedName LogoutResponseElement { get; } = new("LogoutResponse", ProtocolNamespace);

    /// <summary>SAML 2.0 <c>md:EntityDescriptor</c> expanded element name.</summary>
    public static XmlExpandedName EntityDescriptorElement { get; } = new("EntityDescriptor", MetadataNamespace);

    /// <summary>SAML 2.0 <c>md:EntitiesDescriptor</c> expanded element name.</summary>
    public static XmlExpandedName EntitiesDescriptorElement { get; } = new("EntitiesDescriptor", MetadataNamespace);

    /// <summary>XML Encryption <c>xenc:EncryptedData</c> expanded element name.</summary>
    public static XmlExpandedName EncryptedDataElement { get; } = new("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace);
}
