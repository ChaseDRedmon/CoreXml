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
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.ClassicalStrong, Replacement = nameof(RsaPssSha384), TargetEvictionVersion = "2.0", Reason = "RSASSA-PKCS1-v1_5; prefer RSASSA-PSS or ECDSA P-384+.")]
    RsaSha256 = 1,

    /// <summary>RSA-SHA384 (<c>http://www.w3.org/2001/04/xmldsig-more#rsa-sha384</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.ClassicalStrong, Replacement = nameof(RsaPssSha384), TargetEvictionVersion = "2.0", Reason = "RSASSA-PKCS1-v1_5; prefer RSASSA-PSS or ECDSA P-384+.")]
    RsaSha384 = 2,

    /// <summary>RSA-SHA512 (<c>http://www.w3.org/2001/04/xmldsig-more#rsa-sha512</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.ClassicalStrong, Replacement = nameof(RsaPssSha512), TargetEvictionVersion = "2.0", Reason = "RSASSA-PKCS1-v1_5; prefer RSASSA-PSS or ECDSA P-384+.")]
    RsaSha512 = 3,

    /// <summary>ECDSA-SHA256 (<c>http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha256</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(EcdsaSha384), TargetEvictionVersion = "2.0", Reason = "ECDSA-SHA256 permits P-256; migrate to EcdsaSha384.")]
    EcdsaSha256 = 4,

    /// <summary>ECDSA-SHA384 (<c>http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha384</c>).</summary>
    EcdsaSha384 = 5,

    /// <summary>ECDSA-SHA512 (<c>http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha512</c>).</summary>
    EcdsaSha512 = 6,

    /// <summary>RSASSA-PSS with SHA-256 and MGF1-SHA256 (<c>http://www.w3.org/2007/05/xmldsig-more#sha256-rsa-MGF1</c>).</summary>
    RsaPssSha256 = 7,

    /// <summary>RSASSA-PSS with SHA-384 and MGF1-SHA384 (<c>http://www.w3.org/2007/05/xmldsig-more#sha384-rsa-MGF1</c>).</summary>
    RsaPssSha384 = 8,

    /// <summary>RSASSA-PSS with SHA-512 and MGF1-SHA512 (<c>http://www.w3.org/2007/05/xmldsig-more#sha512-rsa-MGF1</c>).</summary>
    RsaPssSha512 = 9,

    /// <summary>EdDSA with Ed25519 (<c>http://www.w3.org/2021/04/xmldsig-more#eddsa-ed25519</c>). Requires an opt-in <see cref="IXmlCustomSignatureProvider"/>; fails closed by default.</summary>
    Ed25519 = 10,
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

    /// <summary>Inclusive Canonical XML 1.0 with comments (<c>http://www.w3.org/TR/2001/REC-xml-c14n-20010315#WithComments</c>).</summary>
    InclusiveC14n10WithComments = 6,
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

    /// <summary>Inclusive Canonical XML 1.0 with comments (<c>http://www.w3.org/TR/2001/REC-xml-c14n-20010315#WithComments</c>).</summary>
    InclusiveC14n10WithComments = 9,
}

/// <summary>Allowlisted authenticated XML Encryption 1.1 content encryption algorithms.</summary>
public enum XmlContentEncryptionAlgorithm
{
    /// <summary>AES-256-GCM (<c>http://www.w3.org/2009/xmlenc11#aes256-gcm</c>).</summary>
    Aes256Gcm = 1,

    /// <summary>AES-128-GCM (<c>http://www.w3.org/2009/xmlenc11#aes128-gcm</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(Aes256Gcm), TargetEvictionVersion = "2.0", Reason = "Prefer AES-256-GCM for strict classical and post-quantum security margins.")]
    Aes128Gcm = 2,
}

/// <summary>Allowlisted XML Encryption 1.1 key management algorithms.</summary>
public enum XmlKeyManagementAlgorithm
{
    /// <summary>RSA-OAEP with explicit SHA-256 digest and MGF1-SHA256 (<c>http://www.w3.org/2009/xmlenc11#rsa-oaep</c>).</summary>
    RsaOaepSha256Mgf1Sha256 = 1,

    /// <summary>ECDH-ES (NIST P-256/P-384/P-521) with HKDF-SHA256 and RFC 3394 AES-128 Key Wrap.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(EcdhEsHkdfSha384Aes256KeyWrap), TargetEvictionVersion = "2.0", Reason = "Permits NIST P-256 and AES-128 Key Wrap; migrate to EcdhEsHkdfSha384Aes256KeyWrap.")]
    EcdhEsHkdfSha256Aes128KeyWrap = 2,

    /// <summary>ECDH-ES (NIST P-256/P-384/P-521) with HKDF-SHA256 and RFC 3394 AES-256 Key Wrap.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(EcdhEsHkdfSha384Aes256KeyWrap), TargetEvictionVersion = "2.0", Reason = "Permits NIST P-256 and HKDF-SHA256; migrate to EcdhEsHkdfSha384Aes256KeyWrap.")]
    EcdhEsHkdfSha256Aes256KeyWrap = 3,

    /// <summary>X25519 with HKDF-SHA256 and RFC 3394 AES-128 Key Wrap. Requires an opt-in <see cref="IXmlKeyAgreementProvider"/>; fails closed by default.</summary>
    X25519HkdfSha256Aes128KeyWrap = 4,

    /// <summary>ECDH-ES (NIST P-384/P-521 preferred) with HKDF-SHA384 and RFC 3394 AES-256 Key Wrap.</summary>
    EcdhEsHkdfSha384Aes256KeyWrap = 5,

    /// <summary>ECDH-ES (NIST P-384/P-521 preferred) with HKDF-SHA512 and RFC 3394 AES-256 Key Wrap.</summary>
    EcdhEsHkdfSha512Aes256KeyWrap = 6,
}

/// <summary>Allowlisted HMAC algorithms for Local Authentication (LAU).</summary>
public enum XmlHmacAlgorithm
{
    /// <summary>HMAC-SHA256 (<c>http://www.w3.org/2001/04/xmldsig-more#hmac-sha256</c>).</summary>
    HmacSha256 = 1,

    /// <summary>HMAC-SHA384 (<c>http://www.w3.org/2001/04/xmldsig-more#hmac-sha384</c>).</summary>
    HmacSha384 = 2,

    /// <summary>HMAC-SHA512 (<c>http://www.w3.org/2001/04/xmldsig-more#hmac-sha512</c>).</summary>
    HmacSha512 = 3,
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

    /// <summary>XML Signature 1.1 namespace URI.</summary>
    public const string XmlDsig11Namespace = "http://www.w3.org/2009/xmldsig11#";

    /// <summary>XMLDSig additional algorithms namespace URI (RFC 6931, 2007).</summary>
    public const string XmlDsigMoreNamespace = "http://www.w3.org/2007/05/xmldsig-more#";

    /// <summary>XMLDSig additional algorithms namespace URI (RFC 9231, 2021).</summary>
    public const string XmlDsigMore2021Namespace = "http://www.w3.org/2021/04/xmldsig-more#";

    /// <summary>Draft XMLDSig/XMLENC additional post-quantum algorithms namespace URI (<c>draft-eastlake-rfc9231bis</c>, 2026/08).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public const string XmlDsigMore2026Namespace = "http://www.w3.org/2026/08/xmldsig-more#";

    internal static ReadOnlySpan<byte> XmlDsigNamespaceUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;
    internal static ReadOnlySpan<byte> XmlDsig11NamespaceUtf8 => "http://www.w3.org/2009/xmldsig11#"u8;
    internal static ReadOnlySpan<byte> XmlEncNamespaceUtf8 => "http://www.w3.org/2001/04/xmlenc#"u8;
    internal static ReadOnlySpan<byte> XmlEnc11NamespaceUtf8 => "http://www.w3.org/2009/xmlenc11#"u8;
    internal static ReadOnlySpan<byte> XmlDsigMoreNamespaceUtf8 => "http://www.w3.org/2007/05/xmldsig-more#"u8;
    internal static ReadOnlySpan<byte> XmlDsigMore2021NamespaceUtf8 => "http://www.w3.org/2021/04/xmldsig-more#"u8;
    internal static ReadOnlySpan<byte> XmlDsigMore2026NamespaceUtf8 => "http://www.w3.org/2026/08/xmldsig-more#"u8;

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

    /// <summary>RSASSA-PSS with SHA-256 and MGF1-SHA256 signature URI (RFC 6931 §2.3.10).</summary>
    public const string RsaPssSha256 = "http://www.w3.org/2007/05/xmldsig-more#sha256-rsa-MGF1";

    /// <summary>RSASSA-PSS with SHA-384 and MGF1-SHA384 signature URI (RFC 6931 §2.3.10).</summary>
    public const string RsaPssSha384 = "http://www.w3.org/2007/05/xmldsig-more#sha384-rsa-MGF1";

    /// <summary>RSASSA-PSS with SHA-512 and MGF1-SHA512 signature URI (RFC 6931 §2.3.10).</summary>
    public const string RsaPssSha512 = "http://www.w3.org/2007/05/xmldsig-more#sha512-rsa-MGF1";

    /// <summary>EdDSA Ed25519 signature URI (RFC 9231 §2.3.1).</summary>
    public const string Ed25519 = "http://www.w3.org/2021/04/xmldsig-more#eddsa-ed25519";

    /// <summary>ML-DSA-44 post-quantum signature URI (FIPS 204, <c>draft-eastlake-rfc9231bis</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public const string MlDsa44 = "http://www.w3.org/2026/08/xmldsig-more#ml-dsa-44";

    /// <summary>ML-DSA-65 post-quantum signature URI (FIPS 204, <c>draft-eastlake-rfc9231bis</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public const string MlDsa65 = "http://www.w3.org/2026/08/xmldsig-more#ml-dsa-65";

    /// <summary>ML-DSA-87 post-quantum signature URI (FIPS 204, <c>draft-eastlake-rfc9231bis</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public const string MlDsa87 = "http://www.w3.org/2026/08/xmldsig-more#ml-dsa-87";

    /// <summary>ML-KEM-512 post-quantum key encapsulation URI (FIPS 203, <c>draft-eastlake-rfc9231bis</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public const string MlKem512 = "http://www.w3.org/2026/08/xmldsig-more#ml-kem-512";

    /// <summary>ML-KEM-768 post-quantum key encapsulation URI (FIPS 203, <c>draft-eastlake-rfc9231bis</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public const string MlKem768 = "http://www.w3.org/2026/08/xmldsig-more#ml-kem-768";

    /// <summary>ML-KEM-1024 post-quantum key encapsulation URI (FIPS 203, <c>draft-eastlake-rfc9231bis</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("STXPQC001", UrlFormat = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md")]
    public const string MlKem1024 = "http://www.w3.org/2026/08/xmldsig-more#ml-kem-1024";

    /// <summary>ECDH-ES key agreement URI (XML Encryption 1.1 §5.6.2).</summary>
    public const string EcdhEs = "http://www.w3.org/2009/xmlenc11#ECDH-ES";

    /// <summary>X25519 key agreement URI (RFC 9231 / eDelivery AS4 2.0).</summary>
    public const string X25519 = "http://www.w3.org/2021/04/xmldsig-more#x25519";

    /// <summary>HKDF key derivation URI (RFC 9231 / eDelivery AS4 2.0).</summary>
    public const string Hkdf = "http://www.w3.org/2021/04/xmldsig-more#hkdf";

    /// <summary>RFC 3394 AES-128 Key Wrap URI.</summary>
    public const string Aes128KeyWrap = "http://www.w3.org/2001/04/xmlenc#kw-aes128";

    /// <summary>RFC 3394 AES-256 Key Wrap URI.</summary>
    public const string Aes256KeyWrap = "http://www.w3.org/2001/04/xmlenc#kw-aes256";

    /// <summary>HMAC-SHA256 authentication URI.</summary>
    public const string HmacSha256 = "http://www.w3.org/2001/04/xmldsig-more#hmac-sha256";

    /// <summary>HMAC-SHA384 authentication URI.</summary>
    public const string HmacSha384 = "http://www.w3.org/2001/04/xmldsig-more#hmac-sha384";

    /// <summary>HMAC-SHA512 authentication URI.</summary>
    public const string HmacSha512 = "http://www.w3.org/2001/04/xmldsig-more#hmac-sha512";

    /// <summary>Enveloped signature transform URI.</summary>
    public const string EnvelopedSignature = "http://www.w3.org/2000/09/xmldsig#enveloped-signature";

    /// <summary>Exclusive C14N 1.0 without comments URI.</summary>
    public const string ExclusiveC14n10WithoutComments = "http://www.w3.org/2001/10/xml-exc-c14n#";

    /// <summary>Exclusive C14N 1.0 with comments URI.</summary>
    public const string ExclusiveC14n10WithComments = "http://www.w3.org/2001/10/xml-exc-c14n#WithComments";

    /// <summary>Inclusive C14N 1.0 without comments URI.</summary>
    public const string InclusiveC14n10WithoutComments = "http://www.w3.org/TR/2001/REC-xml-c14n-20010315";

    /// <summary>Inclusive C14N 1.0 with comments URI.</summary>
    public const string InclusiveC14n10WithComments = "http://www.w3.org/TR/2001/REC-xml-c14n-20010315#WithComments";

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
        XmlSignatureAlgorithm.RsaPssSha256 => RsaPssSha256,
        XmlSignatureAlgorithm.RsaPssSha384 => RsaPssSha384,
        XmlSignatureAlgorithm.RsaPssSha512 => RsaPssSha512,
        XmlSignatureAlgorithm.Ed25519 => Ed25519,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    /// <summary>Returns the canonical W3C URI for a canonicalization algorithm.</summary>
    public static string GetUri(XmlCanonicalizationAlgorithm algorithm) => algorithm switch
    {
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments => ExclusiveC14n10WithoutComments,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments => ExclusiveC14n10WithComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments => InclusiveC14n10WithoutComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments => InclusiveC14n10WithComments,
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
        XmlTransformAlgorithm.InclusiveC14n10WithComments => InclusiveC14n10WithComments,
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
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap => EcdhEs,
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap => EcdhEs,
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap => EcdhEs,
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap => EcdhEs,
        XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap => X25519,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    /// <summary>Returns the canonical W3C URI for an HMAC algorithm.</summary>
    public static string GetUri(XmlHmacAlgorithm algorithm) => algorithm switch
    {
        XmlHmacAlgorithm.HmacSha256 => HmacSha256,
        XmlHmacAlgorithm.HmacSha384 => HmacSha384,
        XmlHmacAlgorithm.HmacSha512 => HmacSha512,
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
            case RsaPssSha256: algorithm = XmlSignatureAlgorithm.RsaPssSha256; return true;
            case RsaPssSha384: algorithm = XmlSignatureAlgorithm.RsaPssSha384; return true;
            case RsaPssSha512: algorithm = XmlSignatureAlgorithm.RsaPssSha512; return true;
            case Ed25519: algorithm = XmlSignatureAlgorithm.Ed25519; return true;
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
            case InclusiveC14n10WithComments: algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments; return true;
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
            case InclusiveC14n10WithComments: algorithm = XmlTransformAlgorithm.InclusiveC14n10WithComments; return true;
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

    /// <summary>Attempts to resolve a fixed allowlisted HMAC URI (rejects SHA-1 and MD5).</summary>
    public static bool TryParseHmacAlgorithm(string? uri, out XmlHmacAlgorithm algorithm)
    {
        switch (uri)
        {
            case HmacSha256: algorithm = XmlHmacAlgorithm.HmacSha256; return true;
            case HmacSha384: algorithm = XmlHmacAlgorithm.HmacSha384; return true;
            case HmacSha512: algorithm = XmlHmacAlgorithm.HmacSha512; return true;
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

    /// <summary>Attempts to resolve a fixed allowlisted key agreement tuple (agreement URI, HKDF KDF URI, SHA-256/384/512 digest URI, and AES Key Wrap URI).</summary>
    public static bool TryParseKeyAgreementAlgorithm(
        string? agreementUri,
        string? keyDerivationUri,
        string? digestMethodUri,
        string? keyWrapUri,
        out XmlKeyManagementAlgorithm algorithm)
    {
        if (!string.Equals(keyDerivationUri, Hkdf, StringComparison.Ordinal))
        {
            algorithm = default;
            return false;
        }

        if (string.Equals(agreementUri, EcdhEs, StringComparison.Ordinal))
        {
            if (string.Equals(digestMethodUri, Sha256, StringComparison.Ordinal))
            {
                if (string.Equals(keyWrapUri, Aes128KeyWrap, StringComparison.Ordinal))
                {
                    algorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap;
                    return true;
                }
                if (string.Equals(keyWrapUri, Aes256KeyWrap, StringComparison.Ordinal))
                {
                    algorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap;
                    return true;
                }
            }
            else if (string.Equals(keyWrapUri, Aes256KeyWrap, StringComparison.Ordinal))
            {
                if (string.Equals(digestMethodUri, Sha384, StringComparison.Ordinal))
                {
                    algorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap;
                    return true;
                }
                if (string.Equals(digestMethodUri, Sha512, StringComparison.Ordinal))
                {
                    algorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap;
                    return true;
                }
            }
        }
        else if (string.Equals(agreementUri, X25519, StringComparison.Ordinal) &&
                 string.Equals(digestMethodUri, Sha256, StringComparison.Ordinal) &&
                 string.Equals(keyWrapUri, Aes128KeyWrap, StringComparison.Ordinal))
        {
            algorithm = XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap;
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
        if (uriUtf8.SequenceEqual("http://www.w3.org/2007/05/xmldsig-more#sha256-rsa-MGF1"u8))
        {
            algorithm = XmlSignatureAlgorithm.RsaPssSha256;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2007/05/xmldsig-more#sha384-rsa-MGF1"u8))
        {
            algorithm = XmlSignatureAlgorithm.RsaPssSha384;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2007/05/xmldsig-more#sha512-rsa-MGF1"u8))
        {
            algorithm = XmlSignatureAlgorithm.RsaPssSha512;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2021/04/xmldsig-more#eddsa-ed25519"u8))
        {
            algorithm = XmlSignatureAlgorithm.Ed25519;
            return true;
        }
        algorithm = default;
        return false;
    }

    internal static bool TryParseHmacAlgorithm(ReadOnlySpan<byte> uriUtf8, out XmlHmacAlgorithm algorithm)
    {
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmldsig-more#hmac-sha256"u8))
        {
            algorithm = XmlHmacAlgorithm.HmacSha256;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmldsig-more#hmac-sha384"u8))
        {
            algorithm = XmlHmacAlgorithm.HmacSha384;
            return true;
        }
        if (uriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmldsig-more#hmac-sha512"u8))
        {
            algorithm = XmlHmacAlgorithm.HmacSha512;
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
        if (uriUtf8.SequenceEqual("http://www.w3.org/TR/2001/REC-xml-c14n-20010315#WithComments"u8))
        {
            algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments;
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
        if (uriUtf8.SequenceEqual("http://www.w3.org/TR/2001/REC-xml-c14n-20010315#WithComments"u8))
        {
            algorithm = XmlTransformAlgorithm.InclusiveC14n10WithComments;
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

    internal static bool TryParseKeyAgreementAlgorithm(
        ReadOnlySpan<byte> agreementUriUtf8,
        ReadOnlySpan<byte> keyDerivationUriUtf8,
        ReadOnlySpan<byte> digestMethodUriUtf8,
        ReadOnlySpan<byte> keyWrapUriUtf8,
        out XmlKeyManagementAlgorithm algorithm)
    {
        if (!keyDerivationUriUtf8.SequenceEqual("http://www.w3.org/2021/04/xmldsig-more#hkdf"u8))
        {
            algorithm = default;
            return false;
        }

        if (agreementUriUtf8.SequenceEqual("http://www.w3.org/2009/xmlenc11#ECDH-ES"u8))
        {
            if (digestMethodUriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmlenc#sha256"u8))
            {
                if (keyWrapUriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmlenc#kw-aes128"u8))
                {
                    algorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap;
                    return true;
                }
                if (keyWrapUriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmlenc#kw-aes256"u8))
                {
                    algorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap;
                    return true;
                }
            }
            else if (keyWrapUriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmlenc#kw-aes256"u8))
            {
                if (digestMethodUriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmldsig-more#sha384"u8))
                {
                    algorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap;
                    return true;
                }
                if (digestMethodUriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmlenc#sha512"u8))
                {
                    algorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap;
                    return true;
                }
            }
        }
        else if (agreementUriUtf8.SequenceEqual("http://www.w3.org/2021/04/xmldsig-more#x25519"u8) &&
                 digestMethodUriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmlenc#sha256"u8) &&
                 keyWrapUriUtf8.SequenceEqual("http://www.w3.org/2001/04/xmlenc#kw-aes128"u8))
        {
            algorithm = XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap;
            return true;
        }

        algorithm = default;
        return false;
    }

    internal static bool IsKeyAgreement(XmlKeyManagementAlgorithm algorithm) =>
        algorithm is XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap
            or XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap
            or XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap
            or XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap
            or XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap;

    internal static string GetKeyWrapUri(XmlKeyManagementAlgorithm algorithm) => algorithm switch
    {
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap => Aes128KeyWrap,
        XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap => Aes128KeyWrap,
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap => Aes256KeyWrap,
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap => Aes256KeyWrap,
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap => Aes256KeyWrap,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    internal static int GetKeyWrapKekBytes(XmlKeyManagementAlgorithm algorithm) => algorithm switch
    {
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap => 16,
        XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap => 16,
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap => 32,
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap => 32,
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap => 32,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    internal static System.Security.Cryptography.HashAlgorithmName GetKeyAgreementHkdfHashAlgorithmName(XmlKeyManagementAlgorithm algorithm) => algorithm switch
    {
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap
            or XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap
            or XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap => System.Security.Cryptography.HashAlgorithmName.SHA256,
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap => System.Security.Cryptography.HashAlgorithmName.SHA384,
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap => System.Security.Cryptography.HashAlgorithmName.SHA512,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    internal static string GetKeyAgreementHkdfDigestUri(XmlKeyManagementAlgorithm algorithm) => algorithm switch
    {
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap
            or XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap
            or XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap => Sha256,
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap => Sha384,
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap => Sha512,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    /// <summary>Classifies a built-in or provider algorithm URI into an <see cref="XmlAlgorithmSecurityTier"/> for migration telemetry.</summary>
    public static XmlAlgorithmSecurityTier GetSecurityTier(string? algorithmUri, int? rsaKeySizeBits = null)
    {
        if (string.IsNullOrEmpty(algorithmUri))
            return XmlAlgorithmSecurityTier.LegacyCompat;

        if (algorithmUri.Contains("ml-dsa", StringComparison.OrdinalIgnoreCase) ||
            algorithmUri.Contains("ml-kem", StringComparison.OrdinalIgnoreCase) ||
            algorithmUri.Contains("slh-dsa", StringComparison.OrdinalIgnoreCase))
        {
            return algorithmUri.Contains("hybrid", StringComparison.OrdinalIgnoreCase) ||
                   algorithmUri.Contains("composite", StringComparison.OrdinalIgnoreCase)
                ? XmlAlgorithmSecurityTier.Hybrid
                : XmlAlgorithmSecurityTier.PostQuantum;
        }

        if (algorithmUri.Contains("sha1", StringComparison.OrdinalIgnoreCase) ||
            algorithmUri.Contains("sha-1", StringComparison.OrdinalIgnoreCase) ||
            algorithmUri.Contains("md5", StringComparison.OrdinalIgnoreCase) ||
            algorithmUri.Contains("cbc", StringComparison.OrdinalIgnoreCase) ||
            algorithmUri.Contains("rsa-1_5", StringComparison.OrdinalIgnoreCase) ||
            algorithmUri.Contains("rsa-oaep-mgf1p", StringComparison.OrdinalIgnoreCase))
        {
            return XmlAlgorithmSecurityTier.LegacyCompat;
        }

        return algorithmUri switch
        {
            Aes128Gcm or Aes128KeyWrap or EcdsaSha256 => XmlAlgorithmSecurityTier.LegacyCompat,
            RsaSha256 or RsaSha384 or RsaSha512 or RsaPssSha256 or RsaPssSha384 or RsaPssSha512 or RsaOaep11
                when rsaKeySizeBits is < 3072 => XmlAlgorithmSecurityTier.LegacyCompat,
            Sha256 or Sha384 or Sha512
                or RsaSha256 or RsaSha384 or RsaSha512
                or RsaPssSha256 or RsaPssSha384 or RsaPssSha512
                or EcdsaSha384 or EcdsaSha512
                or Aes256Gcm or Aes256KeyWrap
                or RsaOaep11 or EcdhEs or Hkdf
                or HmacSha256 or HmacSha384 or HmacSha512 => XmlAlgorithmSecurityTier.ClassicalStrong,
            _ => XmlAlgorithmSecurityTier.LegacyCompat,
        };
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
            case XmlTransformAlgorithm.InclusiveC14n10WithComments:
                algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments;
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
        XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments => XmlTransformAlgorithm.InclusiveC14n10WithComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments => XmlTransformAlgorithm.InclusiveC14n11WithoutComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments => XmlTransformAlgorithm.InclusiveC14n11WithComments,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };
}
