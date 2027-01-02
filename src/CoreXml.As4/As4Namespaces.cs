using System.Text;

namespace CoreXml.As4;

/// <summary>Canonical XML namespace, property, and URI constants for OASIS ebMS 3.0 Core, AS4 1.0, and EU eDelivery AS4.</summary>
public static class As4Namespaces
{
    internal const string ExcC14n = "http://www.w3.org/2001/10/xml-exc-c14n#";
    internal const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";

    /// <summary>SOAP 1.2 Envelope namespace URI.</summary>
    public const string Soap12 = "http://www.w3.org/2003/05/soap-envelope";

    /// <summary>OASIS ebMS 3.0 Core messaging namespace URI (<c>eb</c>).</summary>
    public const string EbMs3 = "http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/";

    /// <summary>OASIS ebBP Signals 2.0 namespace URI (<c>ebbp</c>).</summary>
    public const string EbbpSignals20 = "http://docs.oasis-open.org/ebxml-bp/ebbp-signals-2.0";

    /// <summary>WS-Security 1.0 secext namespace URI (<c>wsse</c>).</summary>
    public const string Wsse = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";

    /// <summary>WS-Security Utility 1.0 namespace URI (<c>wsu</c>).</summary>
    public const string Wsu = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";

    /// <summary>XML Signature namespace URI (<c>ds</c>).</summary>
    public const string XmlDsig = "http://www.w3.org/2000/09/xmldsig#";

    /// <summary>XML Encryption 1.0 namespace URI (<c>xenc</c>).</summary>
    public const string XmlEnc = "http://www.w3.org/2001/04/xmlenc#";

    /// <summary>XML Encryption 1.1 namespace URI (<c>xenc11</c>).</summary>
    public const string XmlEnc11 = "http://www.w3.org/2009/xmlenc11#";

    /// <summary>WS-Security SwA Profile 1.1 Attachment-Content-Only encryption type URI.</summary>
    public const string SwA11AttachmentContentOnly = "http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Content-Only";

    /// <summary>AS4 §3.1 <c>CompressionType</c> part property name.</summary>
    public const string CompressionTypeProperty = "CompressionType";

    /// <summary>AS4 §3.1 <c>MimeType</c> part property name.</summary>
    public const string MimeTypeProperty = "MimeType";

    /// <summary>AS4 §3.1 GZip compression media type value.</summary>
    public const string ApplicationGzip = "application/gzip";

    /// <summary>Default ebMS 3.0 Message Partition Channel (MPC) URI.</summary>
    public const string DefaultMpc = "http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/defaultMPC";

    /// <summary>Default ebMS 3.0 test service URI.</summary>
    public const string TestService = "http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/service";

    /// <summary>Default ebMS 3.0 test action URI.</summary>
    public const string TestAction = "http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/test";

    /// <summary>Default ebMS 3.0 role URI.</summary>
    public const string DefaultRole = "http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/defaultRole";

    internal static string DecodeKnownNamespace(ReadOnlySpan<byte> nsUtf8)
    {
        if (nsUtf8.IsEmpty) return string.Empty;
        if (nsUtf8.SequenceEqual("http://www.w3.org/2003/05/soap-envelope"u8)) return Soap12;
        if (nsUtf8.SequenceEqual("http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/"u8)) return EbMs3;
        if (nsUtf8.SequenceEqual("http://docs.oasis-open.org/ebxml-bp/ebbp-signals-2.0"u8)) return EbbpSignals20;
        if (nsUtf8.SequenceEqual("http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"u8)) return Wsse;
        if (nsUtf8.SequenceEqual("http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8)) return Wsu;
        if (nsUtf8.SequenceEqual("http://www.w3.org/2000/09/xmldsig#"u8)) return XmlDsig;
        if (nsUtf8.SequenceEqual("http://www.w3.org/2001/04/xmlenc#"u8)) return XmlEnc;
        if (nsUtf8.SequenceEqual("http://www.w3.org/2001/10/xml-exc-c14n#"u8)) return ExcC14n;
        if (nsUtf8.SequenceEqual("http://www.w3.org/XML/1998/namespace"u8)) return XmlNamespace;
        return Encoding.UTF8.GetString(nsUtf8);
    }
}
