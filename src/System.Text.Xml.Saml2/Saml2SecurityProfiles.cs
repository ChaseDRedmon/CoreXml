using System.Text.Xml.Cryptography;

namespace System.Text.Xml.Saml2;

/// <summary>Immutable XMLDSig security profiles tailored for OASIS SAML 2.0 enveloped signatures using <see cref="XmlIdAttributeRule.SamlId"/>.</summary>
public static class Saml2SignatureProfiles
{
    /// <summary>
    /// Strict RSA-SHA256 enveloped signature profile for SAML 2.0 (<c>ID</c>, <c>#ID</c> only, single reference,
    /// Exclusive C14N 1.0 without comments, minimum 2048-bit RSA).
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(StrictClassicalV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor; migrate to StrictClassicalV1.")]
    public static XmlSignatureProfile RsaSha256V1 { get; } = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1;

    /// <summary>
    /// Modern SAML 2.0 enveloped signature profile permitting RSA-SHA256/384/512, RSASSA-PSS-SHA256/384/512,
    /// and ECDSA-SHA256/384/512 (P-256/P-384/P-521) with SHA-256/384/512 digests, Exclusive C14N 1.0 without comments,
    /// exact <c>ID</c> attribute matching, same-document <c>#ID</c> reference only, and single reference.
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(StrictClassicalV1), TargetEvictionVersion = "2.0", Reason = "Allows RSA-2048 and P-256; migrate to StrictClassicalV1.")]
    public static XmlSignatureProfile ModernV1 { get; } = new(
        name: "stx-xmldsig-saml2-enveloped-modern/v1",
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.RsaSha256,
            XmlSignatureAlgorithm.RsaSha384,
            XmlSignatureAlgorithm.RsaSha512,
            XmlSignatureAlgorithm.RsaPssSha256,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
            XmlSignatureAlgorithm.EcdsaSha256,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha512,
        ],
        allowedDigestAlgorithms:
        [
            XmlDigestAlgorithm.Sha256,
            XmlDigestAlgorithm.Sha384,
            XmlDigestAlgorithm.Sha512,
        ],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.SamlId,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false);

    /// <summary>
    /// Strict classical SAML 2.0 enveloped signature profile enforcing RSA >= 3072, P-384/P-521 (rejecting P-256),
    /// SHA-384/512 digests, exact <c>ID</c> attribute matching, same-document <c>#ID</c> reference only, and single reference.
    /// </summary>
    public static XmlSignatureProfile StrictClassicalV1 { get; } = XmlSignatureProfile.Saml2EnvelopedStrictClassicalV1;
}

/// <summary>Immutable XML Encryption 1.1 security profiles supported for SAML 2.0 <c>EncryptedAssertion</c>.</summary>
public static class Saml2EncryptionProfiles
{
    /// <summary>AES-256-GCM with RSA-OAEP (SHA-256 + MGF1-SHA256).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(Aes256GcmRsaOaepStrictClassicalV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor; migrate to Aes256GcmRsaOaepStrictClassicalV1.")]
    public static XmlEncryptionProfile Aes256GcmRsaOaepSha256V1 { get; } = XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1;

    /// <summary>AES-256-GCM with ECDH-ES (P-256/P-384/P-521), HKDF-SHA256, and RFC 3394 AES-256 Key Wrap.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(Aes256GcmEcdhEsHkdfSha384V1), TargetEvictionVersion = "2.0", Reason = "Permits NIST P-256; migrate to Aes256GcmEcdhEsHkdfSha384V1.")]
    public static XmlEncryptionProfile Aes256GcmEcdhEsHkdfV1 { get; } = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1;

    /// <summary>AES-128-GCM with ECDH-ES (P-256/P-384/P-521), HKDF-SHA256, and RFC 3394 AES-128 Key Wrap.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(Aes256GcmEcdhEsHkdfSha384V1), TargetEvictionVersion = "2.0", Reason = "Uses AES-128-GCM and permits NIST P-256; migrate to Aes256GcmEcdhEsHkdfSha384V1.")]
    public static XmlEncryptionProfile Aes128GcmEcdhEsHkdfV1 { get; } = XmlEncryptionProfile.Aes128GcmEcdhEsHkdfV1;

    /// <summary>Strict classical SAML 2.0 encryption profile: AES-256-GCM with RSA-OAEP (SHA-256 + MGF1-SHA256), RSA >= 3072.</summary>
    public static XmlEncryptionProfile Aes256GcmRsaOaepStrictClassicalV1 { get; } = XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1;

    /// <summary>Strict classical SAML 2.0 encryption profile: AES-256-GCM with ECDH-ES (P-384/P-521 only), HKDF-SHA384/512, and RFC 3394 AES-256 Key Wrap.</summary>
    public static XmlEncryptionProfile Aes256GcmEcdhEsHkdfSha384V1 { get; } = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfSha384V1;
}
