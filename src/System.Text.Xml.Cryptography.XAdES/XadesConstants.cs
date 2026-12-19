using System.Security.Cryptography;

namespace System.Text.Xml.Cryptography.XAdES;

/// <summary>
/// Well-known ETSI EN 319 132-1 V1.3.1, XMLDSig, and RFC 3161/5652/6960 URI and OID constants used by XAdES.
/// </summary>
public static class XadesConstants
{
    /// <summary>W3C XMLDSig namespace URI.</summary>
    public const string XmlDsigNamespace = "http://www.w3.org/2000/09/xmldsig#";

    /// <summary>W3C Exclusive XML Canonicalization 1.0 namespace URI (used for <c>ec:InclusiveNamespaces</c>).</summary>
    internal const string ExcC14nNamespace = "http://www.w3.org/2001/10/xml-exc-c14n#";

    /// <summary>ETSI XAdES v1.3.2 namespace URI.</summary>
    public const string Xades132Namespace = "http://uri.etsi.org/01903/v1.3.2#";

    /// <summary>ETSI XAdES v1.4.1 namespace URI (used for <c>ArchiveTimeStamp</c>).</summary>
    public const string Xades141Namespace = "http://uri.etsi.org/01903/v1.4.1#";

    /// <summary>Required <c>ds:Reference/@Type</c> URI for <c>xades:SignedProperties</c>.</summary>
    public const string SignedPropertiesReferenceType = "http://uri.etsi.org/01903#SignedProperties";

    /// <summary>CMS <c>id-signedData</c> content type OID.</summary>
    public const string SignedDataOid = "1.2.840.113549.1.7.2";

    /// <summary>RFC 3161 <c>id-smime-ct-TSTInfo</c> encapsulated content type OID.</summary>
    public const string TstInfoContentTypeOid = "1.2.840.113549.1.9.16.1.4";

    /// <summary>RFC 6960 <c>id-pkix-ocsp-basic</c> response type OID.</summary>
    public const string BasicOcspResponseOid = "1.3.6.1.5.5.7.48.1.1";

    /// <summary>RFC 5280 <c>id-kp-timeStamping</c> extended key usage OID.</summary>
    public const string TimeStampingEkuOid = "1.3.6.1.5.5.7.3.8";

    /// <summary>RFC 6960 <c>id-kp-OCSPSigning</c> extended key usage OID.</summary>
    public const string OcspSigningEkuOid = "1.3.6.1.5.5.7.3.9";

    /// <summary>SHA-256 digest algorithm OID.</summary>
    public const string Sha256Oid = "2.16.840.1.101.3.4.2.1";

    /// <summary>SHA-384 digest algorithm OID.</summary>
    public const string Sha384Oid = "2.16.840.1.101.3.4.2.2";

    /// <summary>SHA-512 digest algorithm OID.</summary>
    public const string Sha512Oid = "2.16.840.1.101.3.4.2.3";

    /// <summary>RSAES/RSASSA PKCS#1 v1.5 <c>rsaEncryption</c> OID.</summary>
    internal const string RsaEncryptionOid = "1.2.840.113549.1.1.1";

    /// <summary>RSASSA-PSS OID.</summary>
    internal const string RsaPssOid = "1.2.840.113549.1.1.10";

    /// <summary>MGF1 OID.</summary>
    internal const string Mgf1Oid = "1.2.840.113549.1.1.8";

    /// <summary>RSASSA PKCS#1 v1.5 with SHA-256 OID.</summary>
    internal const string Sha256WithRsaOid = "1.2.840.113549.1.1.11";

    /// <summary>RSASSA PKCS#1 v1.5 with SHA-384 OID.</summary>
    internal const string Sha384WithRsaOid = "1.2.840.113549.1.1.12";

    /// <summary>RSASSA PKCS#1 v1.5 with SHA-512 OID.</summary>
    internal const string Sha512WithRsaOid = "1.2.840.113549.1.1.13";

    /// <summary>ECDSA with SHA-256 OID.</summary>
    internal const string EcdsaWithSha256Oid = "1.2.840.10045.4.3.2";

    /// <summary>ECDSA with SHA-384 OID.</summary>
    internal const string EcdsaWithSha384Oid = "1.2.840.10045.4.3.3";

    /// <summary>ECDSA with SHA-512 OID.</summary>
    internal const string EcdsaWithSha512Oid = "1.2.840.10045.4.3.4";

    /// <summary>Default synthetic TSA policy OID used by <see cref="XadesTimestampCodec"/>.</summary>
    public const string DefaultSyntheticTsaPolicyOid = "1.3.6.1.4.1.55555.1.1";

    internal static string GetDigestOid(XmlDigestAlgorithm algorithm) => algorithm switch
    {
        XmlDigestAlgorithm.Sha256 => Sha256Oid,
        XmlDigestAlgorithm.Sha384 => Sha384Oid,
        XmlDigestAlgorithm.Sha512 => Sha512Oid,
        _ => throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_DIGEST", "Unsupported or disallowed digest algorithm."),
    };

    internal static bool TryParseDigestOid(string oid, out XmlDigestAlgorithm algorithm)
    {
        switch (oid)
        {
            case Sha256Oid:
                algorithm = XmlDigestAlgorithm.Sha256;
                return true;
            case Sha384Oid:
                algorithm = XmlDigestAlgorithm.Sha384;
                return true;
            case Sha512Oid:
                algorithm = XmlDigestAlgorithm.Sha512;
                return true;
            default:
                algorithm = default;
                return false;
        }
    }

    internal static HashAlgorithmName GetHashAlgorithmName(XmlDigestAlgorithm algorithm) => algorithm switch
    {
        XmlDigestAlgorithm.Sha256 => HashAlgorithmName.SHA256,
        XmlDigestAlgorithm.Sha384 => HashAlgorithmName.SHA384,
        XmlDigestAlgorithm.Sha512 => HashAlgorithmName.SHA512,
        _ => throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_DIGEST", "Unsupported or disallowed digest algorithm."),
    };

    internal static int GetDigestLength(XmlDigestAlgorithm algorithm) => algorithm switch
    {
        XmlDigestAlgorithm.Sha256 => 32,
        XmlDigestAlgorithm.Sha384 => 48,
        XmlDigestAlgorithm.Sha512 => 64,
        _ => throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_DIGEST", "Unsupported or disallowed digest algorithm."),
    };

    internal static byte[] ComputeHash(XmlDigestAlgorithm algorithm, ReadOnlySpan<byte> data) => algorithm switch
    {
        XmlDigestAlgorithm.Sha256 => SHA256.HashData(data),
        XmlDigestAlgorithm.Sha384 => SHA384.HashData(data),
        XmlDigestAlgorithm.Sha512 => SHA512.HashData(data),
        _ => throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_DIGEST", "Unsupported or disallowed digest algorithm."),
    };

    internal static HashAlgorithmName GetHashAlgorithmName(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.EcdsaSha256 => HashAlgorithmName.SHA256,
        XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.EcdsaSha384 => HashAlgorithmName.SHA384,
        XmlSignatureAlgorithm.RsaSha512 or XmlSignatureAlgorithm.RsaPssSha512 or XmlSignatureAlgorithm.EcdsaSha512 => HashAlgorithmName.SHA512,
        _ => throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_SIG_ALG", "Unsupported or disallowed signature algorithm."),
    };

    internal static XmlDigestAlgorithm GetDigestAlgorithmForSignature(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.EcdsaSha256 => XmlDigestAlgorithm.Sha256,
        XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.EcdsaSha384 => XmlDigestAlgorithm.Sha384,
        XmlSignatureAlgorithm.RsaSha512 or XmlSignatureAlgorithm.RsaPssSha512 or XmlSignatureAlgorithm.EcdsaSha512 => XmlDigestAlgorithm.Sha512,
        _ => throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_SIG_ALG", "Unsupported or disallowed signature algorithm."),
    };

    internal static bool IsAllowedSignatureAlgorithm(XmlSignatureAlgorithm algorithm) =>
        algorithm is XmlSignatureAlgorithm.RsaSha256
            or XmlSignatureAlgorithm.RsaSha384
            or XmlSignatureAlgorithm.RsaSha512
            or XmlSignatureAlgorithm.RsaPssSha256
            or XmlSignatureAlgorithm.RsaPssSha384
            or XmlSignatureAlgorithm.RsaPssSha512
            or XmlSignatureAlgorithm.EcdsaSha256
            or XmlSignatureAlgorithm.EcdsaSha384
            or XmlSignatureAlgorithm.EcdsaSha512;

    internal static bool IsAllowedDigestAlgorithm(XmlDigestAlgorithm algorithm) =>
        algorithm is XmlDigestAlgorithm.Sha256
            or XmlDigestAlgorithm.Sha384
            or XmlDigestAlgorithm.Sha512;

    internal static bool IsAllowedCanonicalizationAlgorithm(XmlCanonicalizationAlgorithm algorithm) =>
        algorithm is XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments
            or XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments
            or XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments;

    internal static XmlTransformAlgorithm MapCanonicalizationToTransform(XmlCanonicalizationAlgorithm algorithm) => algorithm switch
    {
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments => XmlTransformAlgorithm.InclusiveC14n11WithoutComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments => XmlTransformAlgorithm.InclusiveC14n10WithoutComments,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments => XmlTransformAlgorithm.ExclusiveC14n10WithoutComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments => XmlTransformAlgorithm.InclusiveC14n11WithComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments => XmlTransformAlgorithm.InclusiveC14n10WithComments,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments => XmlTransformAlgorithm.ExclusiveC14n10WithComments,
        _ => throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_C14N", "Unsupported canonicalization algorithm."),
    };

    internal static bool TryMapTransformToCanonicalization(XmlTransformAlgorithm transform, out XmlCanonicalizationAlgorithm algorithm)
    {
        switch (transform)
        {
            case XmlTransformAlgorithm.InclusiveC14n11WithoutComments:
                algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments;
                return true;
            case XmlTransformAlgorithm.InclusiveC14n10WithoutComments:
                algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments;
                return true;
            case XmlTransformAlgorithm.ExclusiveC14n10WithoutComments:
                algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments;
                return true;
            case XmlTransformAlgorithm.InclusiveC14n11WithComments:
                algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments;
                return true;
            case XmlTransformAlgorithm.InclusiveC14n10WithComments:
                algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments;
                return true;
            case XmlTransformAlgorithm.ExclusiveC14n10WithComments:
                algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments;
                return true;
            default:
                algorithm = default;
                return false;
        }
    }
}
