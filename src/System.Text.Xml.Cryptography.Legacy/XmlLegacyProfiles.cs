namespace System.Text.Xml.Cryptography.Legacy;

/// <summary>
/// Explicit, strictly per-profile opt-in legacy and healthcare interoperability presets.
/// Contains <b>zero</b> ambient/global registration so attaching a legacy provider to one route
/// can never downgrade any modern or post-quantum route in the same process.
/// </summary>
public static class XmlLegacyProfiles
{
    /// <summary>Creates a per-profile <see cref="XmlCryptoProviderSet"/> containing <c>RSA-SHA1</c> and <c>SHA-1</c>.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted RSA-SHA1/SHA-1 provider set quarantined for explicit partner interoperability.")]
    public static XmlCryptoProviderSet CreateRsaSha1ProviderSet(int minimumRsaKeySizeBits = 2048) =>
        XmlCryptoProviderSet.Empty
            .WithSignatureProvider(new XmlLegacyRsaSha1SignatureProvider(minimumRsaKeySizeBits))
            .WithDigestProvider(XmlLegacySha1DigestProvider.Instance);

    /// <summary>Creates a per-profile <see cref="XmlCryptoProviderSet"/> containing <c>AES-256/128-CBC</c> (ISO 10126) and <c>RSA-1.5</c> / <c>RSA-OAEP-MGF1P</c>.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted unauthenticated AES-CBC and RSA-1.5/OAEP-MGF1P provider set quarantined for explicit partner interoperability.")]
    public static XmlCryptoProviderSet CreateLegacyEncryptionProviderSet() =>
        XmlCryptoProviderSet.Empty
            .WithContentEncryptionProvider(XmlLegacyCbcEncryptionProvider.Default)
            .WithKeyManagementProvider(XmlLegacyKeyManagementProvider.Default);

    /// <summary>Carequality outbound SAML 2.0 assertion profile: <c>RSA-SHA1</c> + <c>SHA-1</c> digest.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted Carequality RSA-SHA1 outbound SAML profile quarantined for partner interoperability.")]
    public static XmlSignatureProfile CarequalitySamlOutbound { get; } =
        XmlSignatureProfile.Saml2EnvelopedRsaSha256V1.WithCryptoProviders(
            CreateRsaSha1ProviderSet(),
            allowedSignatureAlgorithmUris: [XmlLegacyAlgorithmUris.RsaSha1],
            allowedDigestAlgorithmUris: [XmlLegacyAlgorithmUris.Sha1],
            outboundSignatureAlgorithmUri: XmlLegacyAlgorithmUris.RsaSha1,
            outboundDigestAlgorithmUri: XmlLegacyAlgorithmUris.Sha1);

    /// <summary>Carequality inbound SAML 2.0 assertion profile: message-selected <c>RSA-SHA1 | RSA-SHA256</c>, <c>SHA-1 | SHA-256</c>.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted Carequality RSA-SHA1/RSA-SHA256 inbound SAML profile quarantined for partner interoperability.")]
    public static XmlSignatureProfile CarequalitySamlInbound { get; } =
        XmlSignatureProfile.Saml2EnvelopedRsaSha256V1.WithCryptoProviders(
            CreateRsaSha1ProviderSet(),
            allowedSignatureAlgorithmUris: [XmlLegacyAlgorithmUris.RsaSha1, XmlSecurityAlgorithmUris.RsaSha256],
            allowedDigestAlgorithmUris: [XmlLegacyAlgorithmUris.Sha1, XmlSecurityAlgorithmUris.Sha256],
            outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.RsaSha256,
            outboundDigestAlgorithmUri: XmlSecurityAlgorithmUris.Sha256);

    /// <summary>
    /// Carequality WCF <c>Basic256</c> WS-Security signature profile (<c>wsu:Id</c>, multi-ref): outbound <c>RSA-SHA1</c> + <c>SHA-1</c>; inbound <c>RSA-SHA1 | RSA-SHA256</c>.
    /// </summary>
    /// <remarks>
    /// Carequality responder replies rely solely on TLS 1.2 transport security; set <c>WsSecuritySoapValidationOptions.ResponseProtection = null</c> on WS-Security middleware.
    /// </remarks>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted Carequality Basic256 RSA-SHA1 WS-Security profile quarantined for partner interoperability.")]
    public static XmlSignatureProfile CarequalityWsSecurityBasic256 { get; } =
        new XmlSignatureProfile(
            name: "stx-legacy-carequality-basic256",
            allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            requiredTransforms: [],
            idAttributeRule: XmlIdAttributeRule.WsuId,
            minimumRsaKeySizeBits: 2048,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false)
        .WithCryptoProviders(
            CreateRsaSha1ProviderSet(),
            allowedSignatureAlgorithmUris: [XmlLegacyAlgorithmUris.RsaSha1, XmlSecurityAlgorithmUris.RsaSha256],
            allowedDigestAlgorithmUris: [XmlLegacyAlgorithmUris.Sha1, XmlSecurityAlgorithmUris.Sha256],
            outboundSignatureAlgorithmUri: XmlLegacyAlgorithmUris.RsaSha1,
            outboundDigestAlgorithmUri: XmlLegacyAlgorithmUris.Sha1);

    /// <summary>TEFCA outbound SAML 2.0 assertion profile: <c>RSA-SHA256</c> + <c>SHA-256</c> (rejects inbound/outbound SHA-1).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted TEFCA RSA-2048/SHA-256 outbound SAML profile quarantined for partner interoperability.")]
    public static XmlSignatureProfile TefcaSamlOutbound { get; } =
        XmlSignatureProfile.Saml2EnvelopedRsaSha256V1;

    /// <summary>TEFCA inbound SAML 2.0 assertion profile: outbound <c>RSA-SHA256</c>; inbound fallback <c>RSA-SHA1 | RSA-SHA256</c>.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted TEFCA RSA-SHA1 fallback inbound SAML profile quarantined for partner interoperability.")]
    public static XmlSignatureProfile TefcaSamlInbound { get; } =
        XmlSignatureProfile.Saml2EnvelopedRsaSha256V1.WithCryptoProviders(
            CreateRsaSha1ProviderSet(),
            allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.RsaSha256, XmlLegacyAlgorithmUris.RsaSha1],
            allowedDigestAlgorithmUris: [XmlSecurityAlgorithmUris.Sha256, XmlLegacyAlgorithmUris.Sha1],
            outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.RsaSha256,
            outboundDigestAlgorithmUri: XmlSecurityAlgorithmUris.Sha256);

    /// <summary>TEFCA WCF <c>Basic256Sha256</c> WS-Security signature profile (<c>wsu:Id</c>, multi-ref): <c>RSA-SHA256</c> + <c>SHA-256</c>.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted TEFCA Basic256Sha256 RSA-2048 WS-Security profile quarantined for partner interoperability.")]
    public static XmlSignatureProfile TefcaWsSecurityBasic256Sha256 { get; } =
        new XmlSignatureProfile(
            name: "stx-legacy-tefca-basic256sha256",
            allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            requiredTransforms: [],
            idAttributeRule: XmlIdAttributeRule.WsuId,
            minimumRsaKeySizeBits: 2048,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false);

    /// <summary>Carequality / TEFCA legacy encryption profile: unauthenticated <c>AES-256-CBC</c> (ISO 10126) + <c>RSA-1.5</c> (inbound also accepts <c>RSA-OAEP-MGF1P</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted unauthenticated AES-256-CBC + RSA-1.5 profile quarantined for partner interoperability.")]
    public static XmlEncryptionProfile LegacyAes256CbcRsa15Encryption { get; } =
        XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1.WithCryptoProviders(
            CreateLegacyEncryptionProviderSet(),
            allowedContentEncryptionAlgorithmUris: [XmlLegacyAlgorithmUris.Aes256Cbc],
            allowedKeyManagementAlgorithmUris: [XmlLegacyAlgorithmUris.Rsa15, XmlLegacyAlgorithmUris.RsaOaepMgf1p],
            outboundContentEncryptionAlgorithmUri: XmlLegacyAlgorithmUris.Aes256Cbc,
            outboundKeyManagementAlgorithmUri: XmlLegacyAlgorithmUris.Rsa15);

    /// <summary>Carequality alias for <see cref="LegacyAes256CbcRsa15Encryption"/>.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted unauthenticated AES-256-CBC + RSA-1.5 profile quarantined for partner interoperability.")]
    public static XmlEncryptionProfile CarequalityAes256CbcRsa15Encryption => LegacyAes256CbcRsa15Encryption;

    /// <summary>Pre-mirrored Stage-2 classical enveloped signature profile (<c>RSA-2048</c> <c>RSA-SHA256</c>, <c>RSA-PSS-SHA256</c>, and <c>P-256</c> <c>ECDSA-SHA256</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Active LegacyCompat mirror of core Stage-2 RSA-2048/P-256 enveloped signature profiles for partner-locked routes.")]
    public static XmlSignatureProfile Stage2ClassicalMirrorSignature { get; } =
        new XmlSignatureProfile(
            name: XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1.Name,
            allowedSignatureAlgorithms:
            [
                XmlSignatureAlgorithm.RsaSha256,
                XmlSignatureAlgorithm.EcdsaSha256,
                XmlSignatureAlgorithm.RsaPssSha256,
            ],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: 2048,
            allowWholeDocumentReference: true,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: false)
        .WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlStage2ClassicalSignatureProvider.Instance),
            allowedSignatureAlgorithmUris:
            [
                XmlLegacyAlgorithmUris.Stage2RsaSha256,
                XmlLegacyAlgorithmUris.Stage2EcdsaSha256,
                XmlSecurityAlgorithmUris.RsaPssSha256,
            ],
            outboundSignatureAlgorithmUri: XmlLegacyAlgorithmUris.Stage2RsaSha256);

    /// <summary>Pre-mirrored Stage-2 classical C14N 1.1 enveloped signature profile (<c>RSA-2048</c> <c>RSA-SHA256</c> and <c>P-256</c> <c>ECDSA-SHA256</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Active LegacyCompat mirror of core Stage-2 C14N 1.1 enveloped signature profile for partner-locked routes.")]
    public static XmlSignatureProfile Stage2ClassicalMirrorSignatureC14n11 { get; } =
        new XmlSignatureProfile(
            name: XmlSignatureProfile.EnvelopedRsaSha256C14n11V1.Name,
            allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256, XmlSignatureAlgorithm.EcdsaSha256],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments],
            requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.InclusiveC14n11WithoutComments],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: 2048,
            allowWholeDocumentReference: true,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: false)
        .WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlStage2ClassicalSignatureProvider.Instance),
            allowedSignatureAlgorithmUris: [XmlLegacyAlgorithmUris.Stage2RsaSha256, XmlLegacyAlgorithmUris.Stage2EcdsaSha256],
            outboundSignatureAlgorithmUri: XmlLegacyAlgorithmUris.Stage2RsaSha256);

    /// <summary>Pre-mirrored Stage-2 classical encryption profile (<c>AES-128-GCM</c> outbound, <c>AES-256-GCM</c> inbound, and <c>RSA-OAEP-SHA256</c> <c>&gt;= 2048</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Active LegacyCompat mirror of core Stage-2 AES-GCM/RSA-2048 encryption profiles for partner-locked routes.")]
    public static XmlEncryptionProfile Stage2ClassicalMirrorEncryption { get; } =
        XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1.WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithContentEncryptionProvider(XmlStage2Aes128GcmEncryptionProvider.Instance),
            allowedContentEncryptionAlgorithmUris: [XmlSecurityAlgorithmUris.Aes256Gcm, XmlLegacyAlgorithmUris.Stage2Aes128Gcm],
            outboundContentEncryptionAlgorithmUri: XmlLegacyAlgorithmUris.Stage2Aes128Gcm);

    /// <summary>Pre-mirrored Stage-2 classical SAML 2.0 enveloped signature profile (<c>ID</c>, <c>RSA-2048</c>, <c>P-256</c>, <c>RSA-PSS</c>, <c>SHA-256/384/512</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Active LegacyCompat mirror of core Stage-2 SAML 2.0 enveloped signature profiles for partner-locked routes.")]
    public static XmlSignatureProfile Stage2ClassicalMirrorSaml2Signature { get; } =
        new XmlSignatureProfile(
            name: XmlSignatureProfile.Saml2EnvelopedRsaSha256V1.Name,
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
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256, XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
            idAttributeRule: XmlIdAttributeRule.SamlId,
            minimumRsaKeySizeBits: 2048,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: false)
        .WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlStage2ClassicalSignatureProvider.Instance),
            allowedSignatureAlgorithmUris:
            [
                XmlLegacyAlgorithmUris.Stage2RsaSha256,
                XmlLegacyAlgorithmUris.Stage2EcdsaSha256,
                XmlSecurityAlgorithmUris.RsaPssSha256,
                XmlSecurityAlgorithmUris.RsaSha384,
                XmlSecurityAlgorithmUris.RsaSha512,
                XmlSecurityAlgorithmUris.RsaPssSha384,
                XmlSecurityAlgorithmUris.RsaPssSha512,
                XmlSecurityAlgorithmUris.EcdsaSha384,
                XmlSecurityAlgorithmUris.EcdsaSha512,
            ],
            outboundSignatureAlgorithmUri: XmlLegacyAlgorithmUris.Stage2RsaSha256);

    /// <summary>Pre-mirrored Stage-2 classical WS-Security multi-reference signature profile (<c>wsu:Id</c>, required Exc-C14N transform, <c>RSA-2048</c> <c>RSA-SHA256</c> + <c>P-256</c> <c>ECDSA-SHA256</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Active LegacyCompat mirror of core Stage-2 WS-Security multi-reference signature profile for partner-locked routes.")]
    public static XmlSignatureProfile Stage2ClassicalMirrorWsSecuritySignature { get; } =
        new XmlSignatureProfile(
            name: "stx-legacy-stage2-wssecurity-signature",
            allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256, XmlSignatureAlgorithm.EcdsaSha256],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            requiredTransforms: [XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
            idAttributeRule: XmlIdAttributeRule.WsuId,
            minimumRsaKeySizeBits: 2048,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false,
            allowContentIdReferences: false)
        .WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlStage2ClassicalSignatureProvider.Instance),
            allowedSignatureAlgorithmUris: [XmlLegacyAlgorithmUris.Stage2RsaSha256, XmlLegacyAlgorithmUris.Stage2EcdsaSha256],
            outboundSignatureAlgorithmUri: XmlLegacyAlgorithmUris.Stage2RsaSha256);

    /// <summary>
    /// Pre-mirrored Stage-2 classical multi-reference signature profile supporting both <c>MultiReferenceModernExcC14nV1</c>
    /// (<c>Id</c>, modern BCL algorithms, SHA-256/384/512, detached) and <c>AttachmentSignatureRsaSha256V1</c> (<c>wsu:Id</c>, <c>cid:</c>).
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Active LegacyCompat mirror of core Stage-2 multi-reference and attachment signature profiles for partner-locked routes.")]
    public static XmlSignatureProfile Stage2ClassicalMirrorMultiReferenceSignature { get; } =
        new XmlSignatureProfile(
            name: "stx-legacy-stage2-multiref-signature",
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
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256, XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            requiredTransforms: [],
            idAttributeRule: XmlIdAttributeRule.WsuId,
            minimumRsaKeySizeBits: 2048,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: true,
            allowContentIdReferences: true)
        .WithAdditionalIdAttributeRules([XmlIdAttributeRule.Id])
        .WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlStage2ClassicalSignatureProvider.Instance),
            allowedSignatureAlgorithmUris:
            [
                XmlLegacyAlgorithmUris.Stage2RsaSha256,
                XmlLegacyAlgorithmUris.Stage2EcdsaSha256,
                XmlSecurityAlgorithmUris.RsaPssSha256,
                XmlSecurityAlgorithmUris.RsaSha384,
                XmlSecurityAlgorithmUris.RsaSha512,
                XmlSecurityAlgorithmUris.RsaPssSha384,
                XmlSecurityAlgorithmUris.RsaPssSha512,
                XmlSecurityAlgorithmUris.EcdsaSha384,
                XmlSecurityAlgorithmUris.EcdsaSha512,
            ],
            outboundSignatureAlgorithmUri: XmlLegacyAlgorithmUris.Stage2RsaSha256);

    /// <summary>Pre-mirrored Stage-2 classical ECDH-ES P-256 encryption profile (<c>AES-256-GCM</c> / <c>AES-128-GCM</c> with <c>ECDH-ES HKDF-SHA256</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Active LegacyCompat mirror of core Stage-2 ECDH-ES P-256 encryption profiles for partner-locked routes.")]
    public static XmlEncryptionProfile Stage2ClassicalMirrorEcdhP256Encryption { get; } =
        new XmlEncryptionProfile(
            name: "stx-legacy-stage2-ecdh-p256-encryption",
            allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm, XmlContentEncryptionAlgorithm.Aes128Gcm],
            allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap, XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap],
            minimumRsaKeySizeBits: 2048,
            allowElementReplacement: true,
            allowContentReplacement: true,
            allowDetachedCipherReference: false)
        .WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithContentEncryptionProvider(XmlStage2Aes128GcmEncryptionProvider.Instance),
            allowedContentEncryptionAlgorithmUris: [XmlSecurityAlgorithmUris.Aes256Gcm, XmlLegacyAlgorithmUris.Stage2Aes128Gcm],
            outboundContentEncryptionAlgorithmUri: XmlSecurityAlgorithmUris.Aes256Gcm);

    /// <summary>Pre-mirrored Stage-2 classical detached binary encryption profile (<c>AES-256-GCM</c> / <c>AES-128-GCM</c> with <c>RSA-OAEP-SHA256 &gt;= 2048</c> or <c>ECDH-ES P-256</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Active LegacyCompat mirror of core Stage-2 detached binary encryption profiles for partner-locked routes.")]
    public static XmlEncryptionProfile Stage2ClassicalMirrorDetachedEncryption { get; } =
        new XmlEncryptionProfile(
            name: "stx-legacy-stage2-detached-encryption",
            allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm, XmlContentEncryptionAlgorithm.Aes128Gcm],
            allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256, XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap],
            minimumRsaKeySizeBits: 2048,
            allowElementReplacement: false,
            allowContentReplacement: false,
            allowDetachedCipherReference: true)
        .WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithContentEncryptionProvider(XmlStage2Aes128GcmEncryptionProvider.Instance),
            allowedContentEncryptionAlgorithmUris: [XmlSecurityAlgorithmUris.Aes256Gcm, XmlLegacyAlgorithmUris.Stage2Aes128Gcm],
            outboundContentEncryptionAlgorithmUri: XmlSecurityAlgorithmUris.Aes256Gcm);

    /// <summary>Attaches <c>RSA-SHA1</c> and <c>SHA-1</c> exclusively to the returned <see cref="XmlSignatureProfile"/> copy.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted RSA-SHA1/SHA-1 extension helper quarantined for explicit partner interoperability.")]
    public static XmlSignatureProfile WithLegacyRsaSha1(this XmlSignatureProfile profile, int minimumRsaKeySizeBits = 2048)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.WithCryptoProviders(
            CreateRsaSha1ProviderSet(minimumRsaKeySizeBits),
            allowedSignatureAlgorithmUris: [.. profile.AllowedSignatureAlgorithmUris, XmlLegacyAlgorithmUris.RsaSha1],
            allowedDigestAlgorithmUris: [.. profile.AllowedDigestAlgorithmUris, XmlLegacyAlgorithmUris.Sha1],
            outboundSignatureAlgorithmUri: profile.OutboundSignatureAlgorithmUri,
            outboundDigestAlgorithmUri: profile.OutboundDigestAlgorithmUri);
    }

    /// <summary>Attaches <c>AES-256/128-CBC</c> (ISO 10126) and <c>RSA-1.5</c> / <c>RSA-OAEP-MGF1P</c> exclusively to the returned <see cref="XmlEncryptionProfile"/> copy.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted unauthenticated AES-CBC and RSA-1.5/OAEP-MGF1P extension helper quarantined for explicit partner interoperability.")]
    public static XmlEncryptionProfile WithLegacyAesCbcRsa15(this XmlEncryptionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.WithCryptoProviders(
            CreateLegacyEncryptionProviderSet(),
            allowedContentEncryptionAlgorithmUris: [.. profile.AllowedContentEncryptionAlgorithmUris, XmlLegacyAlgorithmUris.Aes256Cbc, XmlLegacyAlgorithmUris.Aes128Cbc],
            allowedKeyManagementAlgorithmUris: [.. profile.AllowedKeyManagementAlgorithmUris, XmlLegacyAlgorithmUris.Rsa15, XmlLegacyAlgorithmUris.RsaOaepMgf1p],
            outboundContentEncryptionAlgorithmUri: profile.OutboundContentEncryptionAlgorithmUri,
            outboundKeyManagementAlgorithmUri: profile.OutboundKeyManagementAlgorithmUri);
    }
}
