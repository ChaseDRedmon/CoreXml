namespace System.Text.Xml.Cryptography.Legacy;

/// <summary>
/// Algorithm URIs hosted exclusively inside the quarantined <c>System.Text.Xml.Cryptography.Legacy</c> package
/// (never enabled by default in <c>System.Text.Xml.Cryptography</c> core).
/// </summary>
public static class XmlLegacyAlgorithmUris
{
    /// <summary>Legacy XMLDSig RSA with SHA-1 (<c>http://www.w3.org/2000/09/xmldsig#rsa-sha1</c>).</summary>
    public const string RsaSha1 = "http://www.w3.org/2000/09/xmldsig#rsa-sha1";

    /// <summary>Legacy XMLDSig SHA-1 digest (<c>http://www.w3.org/2000/09/xmldsig#sha1</c>).</summary>
    public const string Sha1 = "http://www.w3.org/2000/09/xmldsig#sha1";

    /// <summary>Legacy XML Encryption AES-256-CBC with ISO 10126 padding (<c>http://www.w3.org/2001/04/xmlenc#aes256-cbc</c>).</summary>
    public const string Aes256Cbc = "http://www.w3.org/2001/04/xmlenc#aes256-cbc";

    /// <summary>Legacy XML Encryption AES-128-CBC with ISO 10126 padding (<c>http://www.w3.org/2001/04/xmlenc#aes128-cbc</c>).</summary>
    public const string Aes128Cbc = "http://www.w3.org/2001/04/xmlenc#aes128-cbc";

    /// <summary>Legacy XML Encryption RSAES-PKCS1-v1_5 key transport (<c>http://www.w3.org/2001/04/xmlenc#rsa-1_5</c>).</summary>
    public const string Rsa15 = "http://www.w3.org/2001/04/xmlenc#rsa-1_5";

    /// <summary>Legacy XML Encryption RSA-OAEP-MGF1P with SHA-1 (<c>http://www.w3.org/2001/04/xmlenc#rsa-oaep-mgf1p</c>).</summary>
    public const string RsaOaepMgf1p = "http://www.w3.org/2001/04/xmlenc#rsa-oaep-mgf1p";

    /// <summary>Stage-2 classical mirror URI for RSA-SHA256 (<c>RSA &gt;= 2048</c>).</summary>
    public const string Stage2RsaSha256 = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256";

    /// <summary>Stage-2 classical mirror URI for ECDSA-SHA256 (NIST P-256).</summary>
    public const string Stage2EcdsaSha256 = "http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha256";

    /// <summary>Stage-2 classical mirror URI for AES-128-GCM.</summary>
    public const string Stage2Aes128Gcm = "http://www.w3.org/2009/xmlenc11#aes128-gcm";
}
