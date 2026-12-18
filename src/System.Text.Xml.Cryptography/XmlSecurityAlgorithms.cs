namespace System.Text.Xml.Cryptography;

/// <summary>Allowlisted XML reference digest algorithms.</summary>
public enum XmlDigestAlgorithm
{
    /// <summary>SHA-256 (<c>http://www.w3.org/2001/04/xmlenc#sha256</c>).</summary>
    Sha256 = 1,

    /// <summary>SHA-384 (<c>http://www.w3.org/2001/04/xmldsig-more#sha384</c>).</summary>
    Sha384 = 2,

    /// <summary>SHA-512 (<c>http://www.w3.org/2001/04/xmlenc#sha512</c>).</summary>
    Sha512 = 3,
}

/// <summary>Allowlisted XML signature algorithms.</summary>
public enum XmlSignatureAlgorithm
{
    /// <summary>RSA-SHA256 (<c>http://www.w3.org/2001/04/xmldsig-more#rsa-sha256</c>).</summary>
    RsaSha256 = 1,

    /// <summary>RSA-SHA384 (<c>http://www.w3.org/2001/04/xmldsig-more#rsa-sha384</c>).</summary>
    RsaSha384 = 2,

    /// <summary>RSA-SHA512 (<c>http://www.w3.org/2001/04/xmldsig-more#rsa-sha512</c>).</summary>
    RsaSha512 = 3,

    /// <summary>ECDSA-SHA256 (<c>http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha256</c>).</summary>
    EcdsaSha256 = 4,

    /// <summary>ECDSA-SHA384 (<c>http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha384</c>).</summary>
    EcdsaSha384 = 5,

    /// <summary>ECDSA-SHA512 (<c>http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha512</c>).</summary>
    EcdsaSha512 = 6,
}

/// <summary>Allowlisted XML canonicalization algorithms for SignedInfo and reference transforms.</summary>
public enum XmlCanonicalizationAlgorithm
{
    /// <summary>Exclusive XML Canonicalization 1.0 without comments (<c>http://www.w3.org/2001/10/xml-exc-c14n#</c>).</summary>
    ExclusiveC14n10WithoutComments = 1,

    /// <summary>Exclusive XML Canonicalization 1.0 with comments (<c>http://www.w3.org/2001/10/xml-exc-c14n#WithComments</c>).</summary>
    ExclusiveC14n10WithComments = 2,

    /// <summary>Inclusive Canonical XML 1.0 without comments (<c>http://www.w3.org/TR/2001/REC-xml-c14n-20010315</c>).</summary>
    InclusiveC14n10WithoutComments = 3,

    /// <summary>Canonical XML 1.1 without comments (<c>http://www.w3.org/2006/12/xml-c14n11</c>).</summary>
    InclusiveC14n11WithoutComments = 4,

    /// <summary>Canonical XML 1.1 with comments (<c>http://www.w3.org/2006/12/xml-c14n11#WithComments</c>).</summary>
    InclusiveC14n11WithComments = 5,
}

/// <summary>Allowlisted XML signature reference transform algorithms.</summary>
public enum XmlTransformAlgorithm
{
    /// <summary>Enveloped signature transform (<c>http://www.w3.org/2000/09/xmldsig#enveloped-signature</c>).</summary>
    EnvelopedSignature = 1,

    /// <summary>Exclusive XML Canonicalization 1.0 without comments (<c>http://www.w3.org/2001/10/xml-exc-c14n#</c>).</summary>
    ExclusiveC14n10WithoutComments = 2,

    /// <summary>Exclusive XML Canonicalization 1.0 with comments (<c>http://www.w3.org/2001/10/xml-exc-c14n#WithComments</c>).</summary>
    ExclusiveC14n10WithComments = 3,

    /// <summary>Inclusive Canonical XML 1.0 without comments (<c>http://www.w3.org/TR/2001/REC-xml-c14n-20010315</c>).</summary>
    InclusiveC14n10WithoutComments = 4,

    /// <summary>Canonical XML 1.1 without comments (<c>http://www.w3.org/2006/12/xml-c14n11</c>).</summary>
    InclusiveC14n11WithoutComments = 5,

    /// <summary>XMLDSig Base64 decoding transform (<c>http://www.w3.org/2000/09/xmldsig#base64</c>).</summary>
    Base64 = 6,

    /// <summary>Canonical XML 1.1 with comments (<c>http://www.w3.org/2006/12/xml-c14n11#WithComments</c>).</summary>
    InclusiveC14n11WithComments = 7,

    /// <summary>XML-Signature XPath Filter 2.0 transform (<c>http://www.w3.org/2002/06/xmldsig-filter2</c>).</summary>
    XPathFilter2 = 8,
}

/// <summary>Allowlisted authenticated XML Encryption 1.1 content encryption algorithms.</summary>
public enum XmlContentEncryptionAlgorithm
{
    /// <summary>AES-256-GCM (<c>http://www.w3.org/2009/xmlenc11#aes256-gcm</c>).</summary>
    Aes256Gcm = 1,

    /// <summary>AES-128-GCM (<c>http://www.w3.org/2009/xmlenc11#aes128-gcm</c>).</summary>
    Aes128Gcm = 2,
}

/// <summary>Allowlisted XML Encryption 1.1 key management algorithms.</summary>
public enum XmlKeyManagementAlgorithm
{
    /// <summary>RSA-OAEP with explicit SHA-256 digest and MGF1-SHA256 (<c>http://www.w3.org/2009/xmlenc11#rsa-oaep</c>).</summary>
    RsaOaepSha256Mgf1Sha256 = 1,
}

/// <summary>Fixed W3C algorithm URI mappings with zero dynamic type resolution.</summary>
public static class XmlSecurityAlgorithmUris
{
    /// <summary>XML Signature 1.0/1.1 namespace URI.</summary>
    public const string XmlDsigNamespace = "http://www.w3.org/2000/09/xmldsig#";

    /// <summary>XML Encryption 1.0 namespace URI.</summary>
    public const string XmlEncNamespace = "http://www.w3.org/2001/04/xmlenc#";

    /// <summary>XML Encryption 1.1 namespace URI.</summary>
    public const string XmlEnc11Namespace = "http://www.w3.org/2009/xmlenc11#";

    internal static ReadOnlySpan<byte> XmlDsigNamespaceUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;
    internal static ReadOnlySpan<byte> XmlEncNamespaceUtf8 => "http://www.w3.org/2001/04/xmlenc#"u8;
    internal static ReadOnlySpan<byte> XmlEnc11NamespaceUtf8 => "http://www.w3.org/2009/xmlenc11#"u8;

    /// <summary>SHA-256 digest URI.</summary>
    public const string Sha256 = "http://www.w3.org/2001/04/xmlenc#sha256";

    /// <summary>SHA-384 digest URI.</summary>
    public const string Sha384 = "http://www.w3.org/2001/04/xmldsig-more#sha384";

    /// <summary>SHA-512 digest URI.</summary>
    public const string Sha512 = "http://www.w3.org/2001/04/xmlenc#sha512";

    /// <summary>RSA-SHA256 signature URI.</summary>
    public const string RsaSha256 = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256";

    /// <summary>RSA-SHA384 signature URI.</summary>
    public const string RsaSha384 = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha384";

    /// <summary>RSA-SHA512 signature URI.</summary>
    public const string RsaSha512 = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha512";

    /// <summary>ECDSA-SHA256 signature URI.</summary>
    public const string EcdsaSha256 = "http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha256";

    /// <summary>ECDSA-SHA384 signature URI.</summary>
    public const string EcdsaSha384 = "http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha384";

    /// <summary>ECDSA-SHA512 signature URI.</summary>
    public const string EcdsaSha512 = "http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha512";

    /// <summary>Enveloped signature transform URI.</summary>
    public const string EnvelopedSignature = "http://www.w3.org/2000/09/xmldsig#enveloped-signature";

    /// <summary>Exclusive C14N 1.0 without comments URI.</summary>
    public const string ExclusiveC14n10WithoutComments = "http://www.w3.org/2001/10/xml-exc-c14n#";

    /// <summary>Exclusive C14N 1.0 with comments URI.</summary>
    public const string ExclusiveC14n10WithComments = "http://www.w3.org/2001/10/xml-exc-c14n#WithComments";

    /// <summary>Inclusive C14N 1.0 without comments URI.</summary>
    public const string InclusiveC14n10WithoutComments = "http://www.w3.org/TR/2001/REC-xml-c14n-20010315";

    /// <summary>Canonical XML 1.1 without comments URI.</summary>
    public const string InclusiveC14n11WithoutComments = "http://www.w3.org/2006/12/xml-c14n11";

    /// <summary>Canonical XML 1.1 with comments URI.</summary>
    public const string InclusiveC14n11WithComments = "http://www.w3.org/2006/12/xml-c14n11#WithComments";

    /// <summary>XMLDSig Base64 transform URI.</summary>
    public const string Base64Transform = "http://www.w3.org/2000/09/xmldsig#base64";

    /// <summary>XML-Signature XPath Filter 2.0 transform URI.</summary>
    public const string XPathFilter2 = "http://www.w3.org/2002/06/xmldsig-filter2";

    /// <summary>AES-256-GCM content encryption URI.</summary>
    public const string Aes256Gcm = "http://www.w3.org/2009/xmlenc11#aes256-gcm";

    /// <summary>AES-128-GCM content encryption URI.</summary>
    public const string Aes128Gcm = "http://www.w3.org/2009/xmlenc11#aes128-gcm";

    /// <summary>XML Encryption 1.1 RSA-OAEP URI (requires explicit SHA-256 digest and MGF1-SHA256 parameters).</summary>
    public const string RsaOaep11 = "http://www.w3.org/2009/xmlenc11#rsa-oaep";

    /// <summary>MGF1 with SHA-256 mask generation function URI.</summary>
    public const string Mgf1Sha256 = "http://www.w3.org/2009/xmlenc11#mgf1sha256";

    /// <summary>Returns the canonical W3C URI for a digest algorithm.</summary>
    public static string GetUri(XmlDigestAlgorithm algorithm) => algorithm switch
    {
        XmlDigestAlgorithm.Sha256 => Sha256,
        XmlDigestAlgorithm.Sha384 => Sha384,
        XmlDigestAlgorithm.Sha512 => Sha512,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    /// <summary>Returns the canonical W3C URI for a signature algorithm.</summary>
    public static string GetUri(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.RsaSha256 => RsaSha256,
        XmlSignatureAlgorithm.RsaSha384 => RsaSha384,
        XmlSignatureAlgorithm.RsaSha512 => RsaSha512,
        XmlSignatureAlgorithm.EcdsaSha256 => EcdsaSha256,
        XmlSignatureAlgorithm.EcdsaSha384 => EcdsaSha384,
        XmlSignatureAlgorithm.EcdsaSha512 => EcdsaSha512,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    /// <summary>Returns the canonical W3C URI for a canonicalization algorithm.</summary>
    public static string GetUri(XmlCanonicalizationAlgorithm algorithm) => algorithm switch
    {
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments => ExclusiveC14n10WithoutComments,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments => ExclusiveC14n10WithComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments => InclusiveC14n10WithoutComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments => InclusiveC14n11WithoutComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments => InclusiveC14n11WithComments,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    /// <summary>Returns the canonical W3C URI for a transform algorithm.</summary>
    public static string GetUri(XmlTransformAlgorithm algorithm) => algorithm switch
    {
        XmlTransformAlgorithm.EnvelopedSignature => EnvelopedSignature,
        XmlTransformAlgorithm.ExclusiveC14n10WithoutComments => ExclusiveC14n10WithoutComments,
        XmlTransformAlgorithm.ExclusiveC14n10WithComments => ExclusiveC14n10WithComments,
        XmlTransformAlgorithm.InclusiveC14n10WithoutComments => InclusiveC14n10WithoutComments,
        XmlTransformAlgorithm.InclusiveC14n11WithoutComments => InclusiveC14n11WithoutComments,
        XmlTransformAlgorithm.InclusiveC14n11WithComments => InclusiveC14n11WithComments,
        XmlTransformAlgorithm.Base64 => Base64Transform,
        XmlTransformAlgorithm.XPathFilter2 => XPathFilter2,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    /// <summary>Returns the canonical W3C URI for a content encryption algorithm.</summary>
    public static string GetUri(XmlContentEncryptionAlgorithm algorithm) => algorithm switch
    {
        XmlContentEncryptionAlgorithm.Aes256Gcm => Aes256Gcm,
        XmlContentEncryptionAlgorithm.Aes128Gcm => Aes128Gcm,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    /// <summary>Returns the canonical W3C URI for a key management algorithm.</summary>
    public static string GetUri(XmlKeyManagementAlgorithm algorithm) => algorithm switch
    {
        XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256 => RsaOaep11,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    /// <summary>Attempts to resolve a fixed allowlisted digest URI.</summary>
    public static bool TryParseDigestAlgorithm(string? uri, out XmlDigestAlgorithm algorithm)
    {
        switch (uri)
        {
            case Sha256: algorithm = XmlDigestAlgorithm.Sha256; return true;
            case Sha384: algorithm = XmlDigestAlgorithm.Sha384; return true;
            case Sha512: algorithm = XmlDigestAlgorithm.Sha512; return true;
            default: algorithm = default; return false;
        }
    }

    /// <summary>Attempts to resolve a fixed allowlisted signature URI.</summary>
    public static bool TryParseSignatureAlgorithm(string? uri, out XmlSignatureAlgorithm algorithm)
    {
        switch (uri)
        {
            case RsaSha256: algorithm = XmlSignatureAlgorithm.RsaSha256; return true;
            case RsaSha384: algorithm = XmlSignatureAlgorithm.RsaSha384; return true;
            case RsaSha512: algorithm = XmlSignatureAlgorithm.RsaSha512; return true;
            case EcdsaSha256: algorithm = XmlSignatureAlgorithm.EcdsaSha256; return true;
            case EcdsaSha384: algorithm = XmlSignatureAlgorithm.EcdsaSha384; return true;
            case EcdsaSha512: algorithm = XmlSignatureAlgorithm.EcdsaSha512; return true;
            default: algorithm = default; return false;
        }
    }

    /// <summary>Attempts to resolve a fixed allowlisted canonicalization URI.</summary>
    public static bool TryParseCanonicalizationAlgorithm(string? uri, out XmlCanonicalizationAlgorithm algorithm)
    {
        switch (uri)
        {
            case ExclusiveC14n10WithoutComments: algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments; return true;
            case ExclusiveC14n10WithComments: algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments; return true;
            case InclusiveC14n10WithoutComments: algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments; return true;
            case InclusiveC14n11WithoutComments: algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments; return true;
            case InclusiveC14n11WithComments: algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments; return true;
            default: algorithm = default; return false;
        }
    }

    /// <summary>Attempts to resolve a fixed allowlisted transform URI.</summary>
    public static bool TryParseTransformAlgorithm(string? uri, out XmlTransformAlgorithm algorithm)
    {
        switch (uri)
        {
            case EnvelopedSignature: algorithm = XmlTransformAlgorithm.EnvelopedSignature; return true;
            case ExclusiveC14n10WithoutComments: algorithm = XmlTransformAlgorithm.ExclusiveC14n10WithoutComments; return true;
            case ExclusiveC14n10WithComments: algorithm = XmlTransformAlgorithm.ExclusiveC14n10WithComments; return true;
            case InclusiveC14n10WithoutComments: algorithm = XmlTransformAlgorithm.InclusiveC14n10WithoutComments; return true;
            case InclusiveC14n11WithoutComments: algorithm = XmlTransformAlgorithm.InclusiveC14n11WithoutComments; return true;
            case InclusiveC14n11WithComments: algorithm = XmlTransformAlgorithm.InclusiveC14n11WithComments; return true;
            case Base64Transform: algorithm = XmlTransformAlgorithm.Base64; return true;
            case XPathFilter2: algorithm = XmlTransformAlgorithm.XPathFilter2; return true;
            default: algorithm = default; return false;
        }
    }

    /// <summary>Attempts to resolve a fixed allowlisted content encryption URI.</summary>
    public static bool TryParseContentEncryptionAlgorithm(string? uri, out XmlContentEncryptionAlgorithm algorithm)
    {
        switch (uri)
        {
            case Aes256Gcm: algorithm = XmlContentEncryptionAlgorithm.Aes256Gcm; return true;
            case Aes128Gcm: algorithm = XmlContentEncryptionAlgorithm.Aes128Gcm; return true;
            default: algorithm = default; return false;
        }
    }

    /// <summary>Attempts to resolve a fixed allowlisted key management URI (requiring explicit OAEP parameters when applicable).</summary>
    public static bool TryParseKeyManagementAlgorithm(string? uri, string? digestMethodUri, string? mgfUri, out XmlKeyManagementAlgorithm algorithm)
    {
        if (string.Equals(uri, RsaOaep11, StringComparison.Ordinal) &&
            string.Equals(digestMethodUri, Sha256, StringComparison.Ordinal) &&
            string.Equals(mgfUri, Mgf1Sha256, StringComparison.Ordinal))
        {
            algorithm = XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256;
            return true;
        }
        algorithm = default;
        return false;
    }

    internal static bool TryParseDigestAlgorithm(ReadOnlySpan<byte> uriUtf8, out XmlDigestAlgorithm algorithm)
    {
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmlenc#sha256"u8))
        {
            algorithm = XmlDigestAlgorithm.Sha256;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmldsig-more#sha384"u8))
        {
            algorithm = XmlDigestAlgorithm.Sha384;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmlenc#sha512"u8))
        {
            algorithm = XmlDigestAlgorithm.Sha512;
            return true;
        }
        algorithm = default;
        return false;
    }

    internal static bool TryParseSignatureAlgorithm(ReadOnlySpan<byte> uriUtf8, out XmlSignatureAlgorithm algorithm)
    {
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmldsig-more#rsa-sha256"u8))
        {
            algorithm = XmlSignatureAlgorithm.RsaSha256;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmldsig-more#rsa-sha384"u8))
        {
            algorithm = XmlSignatureAlgorithm.RsaSha384;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmldsig-more#rsa-sha512"u8))
        {
            algorithm = XmlSignatureAlgorithm.RsaSha512;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha256"u8))
        {
            algorithm = XmlSignatureAlgorithm.EcdsaSha256;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha384"u8))
        {
            algorithm = XmlSignatureAlgorithm.EcdsaSha384;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha512"u8))
        {
            algorithm = XmlSignatureAlgorithm.EcdsaSha512;
            return true;
        }
        algorithm = default;
        return false;
    }

    internal static bool TryParseCanonicalizationAlgorithm(ReadOnlySpan<byte> uriUtf8, out XmlCanonicalizationAlgorithm algorithm)
    {
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/10/xml-exc-c14n#"u8))
        {
            algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/10/xml-exc-c14n#WithComments"u8))
        {
            algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/TR/2001/REC-xml-c14n-20010315"u8))
        {
            algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2006/12/xml-c14n11"u8))
        {
            algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2006/12/xml-c14n11#WithComments"u8))
        {
            algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments;
            return true;
        }
        algorithm = default;
        return false;
    }

    internal static bool TryParseTransformAlgorithm(ReadOnlySpan<byte> uriUtf8, out XmlTransformAlgorithm algorithm)
    {
        if (uriUtf8.SequenceEqual("http://www.w3.org/2000/09/xmldsig#enveloped-signature"u8))
        {
            algorithm = XmlTransformAlgorithm.EnvelopedSignature;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/10/xml-exc-c14n#"u8))
        {
            algorithm = XmlTransformAlgorithm.ExclusiveC14n10WithoutComments;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/10/xml-exc-c14n#WithComments"u8))
        {
            algorithm = XmlTransformAlgorithm.ExclusiveC14n10WithComments;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/TR/2001/REC-xml-c14n-20010315"u8))
        {
            algorithm = XmlTransformAlgorithm.InclusiveC14n10WithoutComments;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2006/12/xml-c14n11"u8))
        {
            algorithm = XmlTransformAlgorithm.InclusiveC14n11WithoutComments;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2006/12/xml-c14n11#WithComments"u8))
        {
            algorithm = XmlTransformAlgorithm.InclusiveC14n11WithComments;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2000/09/xmldsig#base64"u8))
        {
            algorithm = XmlTransformAlgorithm.Base64;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2002/06/xmldsig-filter2"u8))
        {
            algorithm = XmlTransformAlgorithm.XPathFilter2;
            return true;
        }
        algorithm = default;
        return false;
    }

    internal static bool TryParseContentEncryptionAlgorithm(ReadOnlySpan<byte> uriUtf8, out XmlContentEncryptionAlgorithm algorithm)
    {
        if (uriUtf8.SequenceEqual("http://www.w3.org/2009/xmlenc11#aes256-gcm"u8))
        {
            algorithm = XmlContentEncryptionAlgorithm.Aes256Gcm;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2009/xmlenc11#aes128-gcm"u8))
        {
            algorithm = XmlContentEncryptionAlgorithm.Aes128Gcm;
            return true;
        }
        algorithm = default;
        return false;
    }

    internal static bool TryParseKeyManagementAlgorithm(
        ReadOnlySpan<byte> uriUtf8,
        ReadOnlySpan<byte> digestMethodUriUtf8,
        ReadOnlySpan<byte> mgfUriUtf8,
        out XmlKeyManagementAlgorithm algorithm)
    {
        if (uriUtf8.SequenceEqual("http://www.w3.org/2009/xmlenc11#rsa-oaep"u8) &&
            digestMethodUriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmlenc#sha256"u8) &&
            mgfUriUtf8.SequenceEqual("http://www.w3.org/2009/xmlenc11#mgf1sha256"u8))
        {
            algorithm = XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256;
            return true;
        }
        algorithm = default;
        return false;
    }

    internal static bool IsExclusive(XmlCanonicalizationAlgorithm algorithm) =>
        algorithm is XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments or XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments;

    internal static bool IsExclusiveTransform(XmlTransformAlgorithm algorithm) =>
        algorithm is XmlTransformAlgorithm.ExclusiveC14n10WithoutComments or XmlTransformAlgorithm.ExclusiveC14n10WithComments;

    internal static bool TryMapTransformToCanonicalization(XmlTransformAlgorithm transform, out XmlCanonicalizationAlgorithm algorithm)
    {
        switch (transform)
        {
            case XmlTransformAlgorithm.ExclusiveC14n10WithoutComments:
                algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments;
                return true;
            case XmlTransformAlgorithm.ExclusiveC14n10WithComments:
                algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments;
                return true;
            case XmlTransformAlgorithm.InclusiveC14n10WithoutComments:
                algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments;
                return true;
            case XmlTransformAlgorithm.InclusiveC14n11WithoutComments:
                algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments;
                return true;
            case XmlTransformAlgorithm.InclusiveC14n11WithComments:
                algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments;
                return true;
            default:
                algorithm = default;
                return false;
        }
    }

    internal static XmlTransformAlgorithm MapCanonicalizationToTransform(XmlCanonicalizationAlgorithm algorithm) => algorithm switch
    {
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments => XmlTransformAlgorithm.ExclusiveC14n10WithoutComments,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments => XmlTransformAlgorithm.ExclusiveC14n10WithComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments => XmlTransformAlgorithm.InclusiveC14n10WithoutComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments => XmlTransformAlgorithm.InclusiveC14n11WithoutComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments => XmlTransformAlgorithm.InclusiveC14n11WithComments,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };
}
