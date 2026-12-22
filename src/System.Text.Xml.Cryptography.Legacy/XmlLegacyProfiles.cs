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

    /// <summary>Pre-mirrored Stage-2 classical enveloped signature profile (<c>RSA-2048</c> <c>RSA-SHA256</c> + <c>P-256</c> <c>ECDSA-SHA256</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Active LegacyCompat mirror of core Stage-2 RSA-2048/P-256 enveloped signature profile for partner-locked routes.")]
    public static XmlSignatureProfile Stage2ClassicalMirrorSignature { get; } =
        XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1.WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlStage2ClassicalSignatureProvider.Instance),
            allowedSignatureAlgorithmUris: [XmlLegacyAlgorithmUris.Stage2RsaSha256, XmlLegacyAlgorithmUris.Stage2EcdsaSha256],
            outboundSignatureAlgorithmUri: XmlLegacyAlgorithmUris.Stage2RsaSha256);

    /// <summary>Pre-mirrored Stage-2 classical encryption profile (<c>AES-128-GCM</c> + <c>RSA-OAEP-SHA256</c> <c>&gt;= 2048</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Active LegacyCompat mirror of core Stage-2 AES-128-GCM/RSA-2048 encryption profile for partner-locked routes.")]
    public static XmlEncryptionProfile Stage2ClassicalMirrorEncryption { get; } =
        XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1.WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithContentEncryptionProvider(XmlStage2Aes128GcmEncryptionProvider.Instance),
            allowedContentEncryptionAlgorithmUris: [XmlLegacyAlgorithmUris.Stage2Aes128Gcm],
            outboundContentEncryptionAlgorithmUri: XmlLegacyAlgorithmUris.Stage2Aes128Gcm);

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
