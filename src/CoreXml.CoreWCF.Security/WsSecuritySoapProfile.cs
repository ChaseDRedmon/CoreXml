using System.Collections.Immutable;
using System.Security.Claims;
using CoreXml.Cryptography;

namespace CoreXml.CoreWCF.Security;

/// <summary>
/// Explicit WS-Security SOAP 1.2 message protection mode and cryptographic operation order.
/// Only signed-only and sign-then-encrypt (verified after decrypt) are permitted; weaker routes or
/// alternate orders (such as encrypt-then-sign) are rejected fail-closed.
/// </summary>
public enum WsSecurityProtectionMode
{
    /// <summary>Signs <c>wsu:Timestamp</c>, <c>s:Body</c>, and required WS-Addressing 1.0 headers without body encryption.</summary>
    SignedOnly = 0,

    /// <summary>
    /// Signs <c>wsu:Timestamp</c>, plaintext <c>s:Body</c>, and required WS-Addressing 1.0 headers first,
    /// then encrypts <c>s:Body</c> content (<c>#Content</c>) with XML Encryption 1.1 AES-256-GCM + RSA-OAEP-SHA256.
    /// Receivers strictly decrypt and authenticate AES-GCM before parsing or verifying the signature over plaintext.
    /// </summary>
    SignThenEncrypt = 1,
}

/// <summary>
/// Supported SOAP envelope versions for WS-Security message protection and validation.
/// Default profiles permit <see cref="Soap12"/> only; <see cref="Soap11"/> is strictly opt-in.
/// </summary>
[Flags]
public enum SoapEnvelopeVersions
{
    /// <summary>SOAP 1.2 envelope (<c>http://www.w3.org/2003/05/soap-envelope</c>).</summary>
    Soap12 = 1,

    /// <summary>SOAP 1.1 envelope (<c>http://schemas.xmlsoap.org/soap/envelope/</c>).</summary>
    Soap11 = 2,

    /// <summary>Both SOAP 1.1 and SOAP 1.2 envelopes (explicit dual-mode opt-in).</summary>
    Soap11AndSoap12 = Soap12 | Soap11,
}

/// <summary>
/// Opt-in compliance checks from the OASIS WS-I Basic Security Profile 1.1
/// (Committee Specification approved October 22, 2014).
/// </summary>
[Flags]
public enum Bsp11ComplianceChecks
{
    /// <summary>No additional BSP 1.1 checks beyond standard WS-Security profile rules.</summary>
    None = 0,

    /// <summary>
    /// Enforces a single <c>wsu:Timestamp</c> per <c>wsse:Security</c> header (R3227) and strict UTC <c>Z</c>
    /// formatting with at most millisecond precision on <c>wsu:Created</c>/<c>wsu:Expires</c> (R3203/R3220/R3221/R3224).
    /// </summary>
    TimestampSingleAndUtc = 1,

    /// <summary>
    /// Enforces numeric <c>"1"</c> or <c>"0"</c> literals only for SOAP <c>mustUnderstand</c> attributes,
    /// rejecting <c>"true"</c> and <c>"false"</c> (R3209).
    /// </summary>
    MustUnderstandNumeric = 2,

    /// <summary>
    /// Enforces strict transform and canonicalization algorithm allowlisting on <c>ds:SignedInfo</c>,
    /// permitting only Exclusive C14N 1.0 without comments (R5404/R5411/R5423).
    /// </summary>
    TransformAndC14nAllowlist = 4,

    /// <summary>
    /// Enforces non-empty <c>ValueType</c> attributes on <c>wsse:SecurityTokenReference/wsse:Reference</c> and
    /// <c>wsse:KeyIdentifier</c> (R3063), and requires a <c>wsse:SecurityTokenReference</c> child inside
    /// <c>xenc:EncryptedKey/ds:KeyInfo</c> (R5426).
    /// </summary>
    /// <remarks>
    /// Because <see cref="XmlEncryption"/> emits <c>ds:X509Data</c>/<c>ds:KeyName</c> (not <c>wsse:SecurityTokenReference</c>)
    /// inside <c>xenc:EncryptedKey/ds:KeyInfo</c>, this flag is enabled on signed-only SOAP 1.1 presets and omitted by default
    /// on <see cref="WsSecurityProtectionMode.SignThenEncrypt"/> SOAP 1.1 presets so self-protected envelopes round-trip cleanly.
    /// Note that omitting this flag also omits R3063 <c>ValueType</c> checks on <c>ds:Signature/ds:KeyInfo/wsse:SecurityTokenReference</c>.
    /// Enabling it on encrypted messages strictly enforces both R3063 and R5426 on inbound <c>xenc:EncryptedKey</c> elements.
    /// </remarks>
    SecurityTokenReferenceValueType = 8,

    /// <summary>All BSP 1.1 compliance checks enabled.</summary>
    All = TimestampSingleAndUtc | MustUnderstandNumeric | TransformAndC14nAllowlist | SecurityTokenReferenceValueType,
}

/// <summary>
/// Immutable, versioned WS-Security 1.1.1 + WS-Addressing 1.0 protection profile defining
/// exact covered parts, cryptographic algorithms, header requirements, timestamp bounds,
/// permitted SOAP envelope versions, and optional OASIS WS-I Basic Security Profile 1.1 checks.
/// Existing presets default strictly to <see cref="SoapEnvelopeVersions.Soap12"/> and reject SOAP 1.1 fail-closed.
/// </summary>
public sealed class WsSecuritySoapProfile
{
    /// <summary>
    /// Multi-reference WS-Security XMLDSig profile using <c>wsu:Id</c>, RSA-SHA256 (>= 2048-bit),
    /// SHA-256 digests, and Exclusive C14N 1.0 without comments.
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(WsSecuritySignatureStrictClassicalV1), LegacyMirror = "CoreXml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorWsSecuritySignature", TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor; migrate to WsSecuritySignatureStrictClassicalV1.")]
    public static XmlSignatureProfile WsSecuritySignatureRsaSha256V1 { get; } = new(
        name: "stx-wssec-multiref-rsa-sha256-exc-c14n/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.WsuId,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: true,
        allowDetachedReferences: false);

    /// <summary>
    /// Strict classical multi-reference WS-Security XMLDSig profile using <c>wsu:Id</c>,
    /// RSA-PSS-SHA384/512 or RSA-SHA384/512 (>= 3072-bit), ECDSA P-384/P-521 (rejecting P-256),
    /// SHA-384/512 digests, and Exclusive C14N 1.0 without comments.
    /// </summary>
    public static XmlSignatureProfile WsSecuritySignatureStrictClassicalV1 { get; } = new XmlSignatureProfile(
        name: "stx-wssec-multiref-strict-classical-exc-c14n/v1",
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha512,
            XmlSignatureAlgorithm.RsaSha384,
            XmlSignatureAlgorithm.RsaSha512,
        ],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.WsuId,
        minimumRsaKeySizeBits: 3072,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: true,
        allowDetachedReferences: false)
        .WithKeyConstraints(XmlKeyConstraintPolicy.StrictClassical);

    /// <summary>
    /// SOAP 1.2 request profile signing <c>wsu:Timestamp</c>, <c>s:Body</c>, <c>a:Action</c>, <c>a:To</c>,
    /// and <c>a:MessageID</c> (plus <c>a:RelatesTo</c> when present), without encryption.
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(Soap12SignedBodyAndTimestampStrictClassicalV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor; migrate to Soap12SignedBodyAndTimestampStrictClassicalV1.")]
    public static WsSecuritySoapProfile Soap12SignedBodyAndTimestampV1 { get; } = new(
        name: "stx-wssec-soap12-signed-body-ts/v1",
        protectionMode: WsSecurityProtectionMode.SignedOnly,
        requireActionHeader: true,
        requireToHeader: true,
        requireMessageIdHeader: true,
        requireRelatesToHeader: false,
        signRelatesToWhenPresent: true);

    /// <summary>
    /// SOAP 1.2 request profile using sign-then-encrypt over <c>wsu:Timestamp</c>, <c>s:Body</c> (<c>#Content</c> AES-256-GCM),
    /// <c>a:Action</c>, <c>a:To</c>, and <c>a:MessageID</c> (plus <c>a:RelatesTo</c> when present).
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(Soap12SignedAndEncryptedBodyStrictClassicalV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor; migrate to Soap12SignedAndEncryptedBodyStrictClassicalV1.")]
    public static WsSecuritySoapProfile Soap12SignedAndEncryptedBodyV1 { get; } = new(
        name: "stx-wssec-soap12-sign-then-encrypt-body-ts/v1",
        protectionMode: WsSecurityProtectionMode.SignThenEncrypt,
        requireActionHeader: true,
        requireToHeader: true,
        requireMessageIdHeader: true,
        requireRelatesToHeader: false,
        signRelatesToWhenPresent: true);

    /// <summary>
    /// SOAP 1.2 reply/fault profile signing <c>wsu:Timestamp</c>, <c>s:Body</c>, <c>a:Action</c>,
    /// and <c>a:RelatesTo</c> (plus <c>a:To</c> and <c>a:MessageID</c> when present), without encryption.
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(Soap12ReplySignedBodyAndTimestampStrictClassicalV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor; migrate to Soap12ReplySignedBodyAndTimestampStrictClassicalV1.")]
    public static WsSecuritySoapProfile Soap12ReplySignedBodyAndTimestampV1 { get; } = new(
        name: "stx-wssec-soap12-reply-signed-body-ts/v1",
        protectionMode: WsSecurityProtectionMode.SignedOnly,
        requireActionHeader: true,
        requireToHeader: false,
        requireMessageIdHeader: false,
        requireRelatesToHeader: true,
        signRelatesToWhenPresent: true);

    /// <summary>
    /// SOAP 1.2 reply/fault profile using sign-then-encrypt over <c>wsu:Timestamp</c>, <c>s:Body</c> (<c>#Content</c> AES-256-GCM),
    /// <c>a:Action</c>, and <c>a:RelatesTo</c> (plus <c>a:To</c> and <c>a:MessageID</c> when present).
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(Soap12ReplySignedAndEncryptedBodyStrictClassicalV1), TargetEvictionVersion = "2.0", Reason = "Uses RSA >= 2048-bit floor; migrate to Soap12ReplySignedAndEncryptedBodyStrictClassicalV1.")]
    public static WsSecuritySoapProfile Soap12ReplySignedAndEncryptedBodyV1 { get; } = new(
        name: "stx-wssec-soap12-reply-sign-then-encrypt-body-ts/v1",
        protectionMode: WsSecurityProtectionMode.SignThenEncrypt,
        requireActionHeader: true,
        requireToHeader: false,
        requireMessageIdHeader: false,
        requireRelatesToHeader: true,
        signRelatesToWhenPresent: true);

    /// <summary>Strict classical SOAP 1.2 signed-only request profile (RSA >= 3072, P-384/P-521, SHA-384/512).</summary>
    public static WsSecuritySoapProfile Soap12SignedBodyAndTimestampStrictClassicalV1 { get; } = new(
        name: "stx-wssec-soap12-signed-body-ts-strict-classical/v1",
        protectionMode: WsSecurityProtectionMode.SignedOnly,
        requireActionHeader: true,
        requireToHeader: true,
        requireMessageIdHeader: true,
        requireRelatesToHeader: false,
        signRelatesToWhenPresent: true,
        signatureProfile: WsSecuritySignatureStrictClassicalV1,
        encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1);

    /// <summary>Strict classical SOAP 1.2 sign-then-encrypt request profile (RSA >= 3072, P-384/P-521, SHA-384/512, AES-256-GCM).</summary>
    public static WsSecuritySoapProfile Soap12SignedAndEncryptedBodyStrictClassicalV1 { get; } = new(
        name: "stx-wssec-soap12-sign-then-encrypt-body-ts-strict-classical/v1",
        protectionMode: WsSecurityProtectionMode.SignThenEncrypt,
        requireActionHeader: true,
        requireToHeader: true,
        requireMessageIdHeader: true,
        requireRelatesToHeader: false,
        signRelatesToWhenPresent: true,
        signatureProfile: WsSecuritySignatureStrictClassicalV1,
        encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1);

    /// <summary>Strict classical SOAP 1.2 signed-only reply/fault profile (RSA >= 3072, P-384/P-521, SHA-384/512).</summary>
    public static WsSecuritySoapProfile Soap12ReplySignedBodyAndTimestampStrictClassicalV1 { get; } = new(
        name: "stx-wssec-soap12-reply-signed-body-ts-strict-classical/v1",
        protectionMode: WsSecurityProtectionMode.SignedOnly,
        requireActionHeader: true,
        requireToHeader: false,
        requireMessageIdHeader: false,
        requireRelatesToHeader: true,
        signRelatesToWhenPresent: true,
        signatureProfile: WsSecuritySignatureStrictClassicalV1,
        encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1);

    /// <summary>Strict classical SOAP 1.2 sign-then-encrypt reply/fault profile (RSA >= 3072, P-384/P-521, SHA-384/512, AES-256-GCM).</summary>
    public static WsSecuritySoapProfile Soap12ReplySignedAndEncryptedBodyStrictClassicalV1 { get; } = new(
        name: "stx-wssec-soap12-reply-sign-then-encrypt-body-ts-strict-classical/v1",
        protectionMode: WsSecurityProtectionMode.SignThenEncrypt,
        requireActionHeader: true,
        requireToHeader: false,
        requireMessageIdHeader: false,
        requireRelatesToHeader: true,
        signRelatesToWhenPresent: true,
        signatureProfile: WsSecuritySignatureStrictClassicalV1,
        encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1);

#pragma warning disable CXMLPQC001
    /// <summary>CNSA 2.0 multi-reference WS-Security XMLDSig profile (<c>ML-DSA-87</c>, <c>SHA-384/512</c>, <c>wsu:Id</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlSignatureProfile WsSecuritySignatureCnsa20V1 { get; } = WsSecuritySignatureStrictClassicalV1.WithCryptoProviders(
        XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.Cnsa20),
        allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.MlDsa87],
        outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa87);

    /// <summary>Post-quantum multi-reference WS-Security XMLDSig profile (<c>ML-DSA-65/87</c>, <c>SHA-384/512</c>, <c>wsu:Id</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlSignatureProfile WsSecuritySignaturePostQuantumV1 { get; } = WsSecuritySignatureStrictClassicalV1.WithCryptoProviders(
        XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.PostQuantumDefault),
        allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.MlDsa65, XmlSecurityAlgorithmUris.MlDsa87],
        outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.MlDsa65);

    /// <summary>CNSA 2.0 SOAP 1.2 signed-only request profile (<c>ML-DSA-87</c>, <c>SHA-384/512</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static WsSecuritySoapProfile Soap12SignedBodyAndTimestampCnsa20V1 { get; } = new(
        name: "stx-wssec-soap12-signed-body-ts-cnsa20/v1",
        protectionMode: WsSecurityProtectionMode.SignedOnly,
        requireActionHeader: true,
        requireToHeader: true,
        requireMessageIdHeader: true,
        requireRelatesToHeader: false,
        signRelatesToWhenPresent: true,
        signatureProfile: WsSecuritySignatureCnsa20V1,
        encryptionProfile: XmlEncryptionProfile.Cnsa20V1);

    /// <summary>CNSA 2.0 SOAP 1.2 sign-then-encrypt request profile (<c>ML-DSA-87</c>, <c>ML-KEM-1024</c>, <c>AES-256-GCM</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static WsSecuritySoapProfile Soap12SignedAndEncryptedBodyCnsa20V1 { get; } = new(
        name: "stx-wssec-soap12-sign-then-encrypt-body-ts-cnsa20/v1",
        protectionMode: WsSecurityProtectionMode.SignThenEncrypt,
        requireActionHeader: true,
        requireToHeader: true,
        requireMessageIdHeader: true,
        requireRelatesToHeader: false,
        signRelatesToWhenPresent: true,
        signatureProfile: WsSecuritySignatureCnsa20V1,
        encryptionProfile: XmlEncryptionProfile.Cnsa20V1);

    /// <summary>Post-quantum SOAP 1.2 signed-only request profile (<c>ML-DSA-65/87</c>, <c>SHA-384/512</c>).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static WsSecuritySoapProfile Soap12SignedBodyAndTimestampPostQuantumV1 { get; } = new(
        name: "stx-wssec-soap12-signed-body-ts-pq/v1",
        protectionMode: WsSecurityProtectionMode.SignedOnly,
        requireActionHeader: true,
        requireToHeader: true,
        requireMessageIdHeader: true,
        requireRelatesToHeader: false,
        signRelatesToWhenPresent: true,
        signatureProfile: WsSecuritySignaturePostQuantumV1,
        encryptionProfile: XmlEncryptionProfile.PostQuantumV1);
#pragma warning restore CXMLPQC001

    /// <summary>
    /// Opt-in SOAP 1.1 request profile with <see cref="Bsp11ComplianceChecks.All"/> enabled, signing
    /// <c>wsu:Timestamp</c>, <c>soap:Body</c>, <c>a:Action</c>, <c>a:To</c>, and <c>a:MessageID</c>
    /// (plus <c>a:RelatesTo</c> when present), without encryption.
    /// </summary>
    public static WsSecuritySoapProfile Soap11SignedBodyAndTimestampV1 { get; } = new WsSecuritySoapProfile(
        name: "stx-wssec-soap11-signed-body-ts/v1",
        protectionMode: WsSecurityProtectionMode.SignedOnly,
        requireActionHeader: true,
        requireToHeader: true,
        requireMessageIdHeader: true,
        requireRelatesToHeader: false,
        signRelatesToWhenPresent: true)
        .WithAllowedSoapVersions(SoapEnvelopeVersions.Soap11)
        .WithBsp11Compliance(Bsp11ComplianceChecks.All);

    /// <summary>
    /// Opt-in SOAP 1.1 request profile using sign-then-encrypt over <c>wsu:Timestamp</c>, <c>soap:Body</c>
    /// (<c>#Content</c> AES-256-GCM), <c>a:Action</c>, <c>a:To</c>, and <c>a:MessageID</c> (plus <c>a:RelatesTo</c> when present).
    /// Enables BSP 1.1 <see cref="Bsp11ComplianceChecks.TimestampSingleAndUtc"/>,
    /// <see cref="Bsp11ComplianceChecks.MustUnderstandNumeric"/>, and
    /// <see cref="Bsp11ComplianceChecks.TransformAndC14nAllowlist"/> so <see cref="XmlEncryption"/> output round-trips cleanly.
    /// Opt into <see cref="Bsp11ComplianceChecks.SecurityTokenReferenceValueType"/> explicitly to enforce R5426 on inbound external messages.
    /// </summary>
    public static WsSecuritySoapProfile Soap11SignedAndEncryptedBodyV1 { get; } = new WsSecuritySoapProfile(
        name: "stx-wssec-soap11-sign-then-encrypt-body-ts/v1",
        protectionMode: WsSecurityProtectionMode.SignThenEncrypt,
        requireActionHeader: true,
        requireToHeader: true,
        requireMessageIdHeader: true,
        requireRelatesToHeader: false,
        signRelatesToWhenPresent: true)
        .WithAllowedSoapVersions(SoapEnvelopeVersions.Soap11)
        .WithBsp11Compliance(
            Bsp11ComplianceChecks.TimestampSingleAndUtc |
            Bsp11ComplianceChecks.MustUnderstandNumeric |
            Bsp11ComplianceChecks.TransformAndC14nAllowlist);

    /// <summary>
    /// Opt-in SOAP 1.1 reply/fault profile with <see cref="Bsp11ComplianceChecks.All"/> enabled, signing
    /// <c>wsu:Timestamp</c>, <c>soap:Body</c>, <c>a:Action</c>, and <c>a:RelatesTo</c>
    /// (plus <c>a:To</c> and <c>a:MessageID</c> when present), without encryption.
    /// </summary>
    public static WsSecuritySoapProfile Soap11ReplySignedBodyAndTimestampV1 { get; } = new WsSecuritySoapProfile(
        name: "stx-wssec-soap11-reply-signed-body-ts/v1",
        protectionMode: WsSecurityProtectionMode.SignedOnly,
        requireActionHeader: true,
        requireToHeader: false,
        requireMessageIdHeader: false,
        requireRelatesToHeader: true,
        signRelatesToWhenPresent: true)
        .WithAllowedSoapVersions(SoapEnvelopeVersions.Soap11)
        .WithBsp11Compliance(Bsp11ComplianceChecks.All);

    /// <summary>
    /// Opt-in SOAP 1.1 reply/fault profile using sign-then-encrypt over <c>wsu:Timestamp</c>, <c>soap:Body</c>
    /// (<c>#Content</c> AES-256-GCM), <c>a:Action</c>, and <c>a:RelatesTo</c> (plus <c>a:To</c> and <c>a:MessageID</c> when present).
    /// Enables BSP 1.1 <see cref="Bsp11ComplianceChecks.TimestampSingleAndUtc"/>,
    /// <see cref="Bsp11ComplianceChecks.MustUnderstandNumeric"/>, and
    /// <see cref="Bsp11ComplianceChecks.TransformAndC14nAllowlist"/> so <see cref="XmlEncryption"/> output round-trips cleanly.
    /// Opt into <see cref="Bsp11ComplianceChecks.SecurityTokenReferenceValueType"/> explicitly to enforce R5426 on inbound external messages.
    /// </summary>
    public static WsSecuritySoapProfile Soap11ReplySignedAndEncryptedBodyV1 { get; } = new WsSecuritySoapProfile(
        name: "stx-wssec-soap11-reply-sign-then-encrypt-body-ts/v1",
        protectionMode: WsSecurityProtectionMode.SignThenEncrypt,
        requireActionHeader: true,
        requireToHeader: false,
        requireMessageIdHeader: false,
        requireRelatesToHeader: true,
        signRelatesToWhenPresent: true)
        .WithAllowedSoapVersions(SoapEnvelopeVersions.Soap11)
        .WithBsp11Compliance(
            Bsp11ComplianceChecks.TimestampSingleAndUtc |
            Bsp11ComplianceChecks.MustUnderstandNumeric |
            Bsp11ComplianceChecks.TransformAndC14nAllowlist);

    /// <summary>Gets the immutable versioned profile identifier.</summary>
    public string Name { get; }

    /// <summary>Gets the required cryptographic protection mode and order.</summary>
    public WsSecurityProtectionMode ProtectionMode { get; }

    /// <summary>Gets the underlying XMLDSig multi-reference profile.</summary>
    public XmlSignatureProfile SignatureProfile { get; }

    /// <summary>Gets the underlying XML Encryption 1.1 profile used when <see cref="ProtectionMode"/> is <see cref="WsSecurityProtectionMode.SignThenEncrypt"/>.</summary>
    public XmlEncryptionProfile EncryptionProfile { get; }

    /// <summary>Gets whether a signed <c>a:Action</c> WS-Addressing 1.0 header is mandatory.</summary>
    public bool RequireActionHeader { get; }

    /// <summary>Gets whether a signed <c>a:To</c> WS-Addressing 1.0 header is mandatory.</summary>
    public bool RequireToHeader { get; }

    /// <summary>Gets whether a signed <c>a:MessageID</c> WS-Addressing 1.0 header is mandatory.</summary>
    public bool RequireMessageIdHeader { get; }

    /// <summary>Gets whether a signed <c>a:RelatesTo</c> WS-Addressing 1.0 header is mandatory.</summary>
    public bool RequireRelatesToHeader { get; }

    /// <summary>Gets whether an optional <c>a:RelatesTo</c> header must be signed whenever present.</summary>
    public bool SignRelatesToWhenPresent { get; }

    /// <summary>Gets whether an optional <c>a:ReplyTo</c> header must be signed whenever present.</summary>
    public bool SignReplyToWhenPresent { get; }

    /// <summary>Gets whether an optional <c>a:FaultTo</c> header must be signed whenever present.</summary>
    public bool SignFaultToWhenPresent { get; }

    /// <summary>Gets whether an optional <c>a:From</c> header must be signed whenever present.</summary>
    public bool SignFromWhenPresent { get; }

    /// <summary>Gets whether SOAP headers marked with <c>wsa:IsReferenceParameter="true"</c> must be signed whenever present.</summary>
    public bool SignReferenceParametersWhenPresent { get; }

    /// <summary>Gets whether a direct <c>saml:Assertion</c> inside <c>wsse:Security</c> (without an enveloped signature, e.g. Sender-Vouches) must be signed by the SOAP message signature.</summary>
    public bool SignSamlAssertionWhenPresent { get; }

    /// <summary>Gets whether <c>wsse:Security</c> must declare <c>s:mustUnderstand="1"</c> or <c>"true"</c>.</summary>
    public bool RequireMustUnderstand { get; }

    /// <summary>Gets the required SOAP 1.2 <c>s:role</c> attribute on <c>wsse:Security</c> (<see langword="null"/> requires omitted role / ultimateReceiver).</summary>
    public string? ExpectedSecurityHeaderRole { get; }

    /// <summary>Gets the maximum permitted <c>wsu:Timestamp</c> lifetime (<c>Expires - Created</c>, default 10 minutes).</summary>
    public TimeSpan MaxTimestampLifetime { get; }

    /// <summary>Gets the permitted SOAP envelope versions (defaults strictly to <see cref="SoapEnvelopeVersions.Soap12"/>).</summary>
    public SoapEnvelopeVersions AllowedSoapVersions { get; } = SoapEnvelopeVersions.Soap12;

    /// <summary>Gets the enabled OASIS WS-I Basic Security Profile 1.1 checks (defaults to <see cref="Bsp11ComplianceChecks.None"/>).</summary>
    public Bsp11ComplianceChecks Bsp11Checks { get; } = Bsp11ComplianceChecks.None;

    /// <summary>Initializes an immutable WS-Security 1.1.1 SOAP 1.2 protection profile.</summary>
    public WsSecuritySoapProfile(
        string name,
        WsSecurityProtectionMode protectionMode,
        bool requireActionHeader = true,
        bool requireToHeader = true,
        bool requireMessageIdHeader = true,
        bool requireRelatesToHeader = false,
        bool signRelatesToWhenPresent = true,
        bool requireMustUnderstand = true,
        string? expectedSecurityHeaderRole = null,
        TimeSpan? maxTimestampLifetime = null,
        XmlSignatureProfile? signatureProfile = null,
        XmlEncryptionProfile? encryptionProfile = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Enum.IsDefined(protectionMode))
            throw new ArgumentOutOfRangeException(nameof(protectionMode));

        TimeSpan lifetime = maxTimestampLifetime ?? TimeSpan.FromMinutes(10);
        if (lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromHours(24))
            throw new ArgumentOutOfRangeException(nameof(maxTimestampLifetime), "MaxTimestampLifetime must be between 1 tick and 24 hours.");

        XmlSignatureProfile sigProfile = signatureProfile ?? WsSecuritySignatureRsaSha256V1;
        if (!sigProfile.IdAttributeRule.Equals(XmlIdAttributeRule.WsuId))
            throw new ArgumentException("WS-Security signature profile must use XmlIdAttributeRule.WsuId.", nameof(signatureProfile));
        if (!sigProfile.AllowMultipleReferences || !sigProfile.AllowSameDocumentIdReference)
            throw new ArgumentException("WS-Security signature profile must allow multi-reference same-document #wsu:Id targets.", nameof(signatureProfile));

        Name = name;
        ProtectionMode = protectionMode;
        SignatureProfile = sigProfile;
        EncryptionProfile = encryptionProfile ?? XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1;
        RequireActionHeader = requireActionHeader;
        RequireToHeader = requireToHeader;
        RequireMessageIdHeader = requireMessageIdHeader;
        RequireRelatesToHeader = requireRelatesToHeader;
        SignRelatesToWhenPresent = signRelatesToWhenPresent;
        RequireMustUnderstand = requireMustUnderstand;
        ExpectedSecurityHeaderRole = expectedSecurityHeaderRole;
        MaxTimestampLifetime = lifetime;
    }

    private WsSecuritySoapProfile(
        WsSecuritySoapProfile source,
        bool signReplyToWhenPresent,
        bool signFaultToWhenPresent,
        bool signFromWhenPresent,
        bool signReferenceParametersWhenPresent,
        bool signSamlAssertionWhenPresent,
        SoapEnvelopeVersions allowedSoapVersions,
        Bsp11ComplianceChecks bsp11Checks)
    {
        Name = source.Name;
        ProtectionMode = source.ProtectionMode;
        SignatureProfile = signSamlAssertionWhenPresent && !source.SignatureProfile.IsIdAttributeRuleAllowed(XmlIdAttributeRule.SamlId)
            ? source.SignatureProfile.WithAdditionalIdAttributeRules([XmlIdAttributeRule.SamlId])
            : source.SignatureProfile;
        EncryptionProfile = source.EncryptionProfile;
        RequireActionHeader = source.RequireActionHeader;
        RequireToHeader = source.RequireToHeader;
        RequireMessageIdHeader = source.RequireMessageIdHeader;
        RequireRelatesToHeader = source.RequireRelatesToHeader;
        SignRelatesToWhenPresent = source.SignRelatesToWhenPresent;
        SignReplyToWhenPresent = signReplyToWhenPresent;
        SignFaultToWhenPresent = signFaultToWhenPresent;
        SignFromWhenPresent = signFromWhenPresent;
        SignReferenceParametersWhenPresent = signReferenceParametersWhenPresent;
        SignSamlAssertionWhenPresent = signSamlAssertionWhenPresent;
        RequireMustUnderstand = source.RequireMustUnderstand;
        ExpectedSecurityHeaderRole = source.ExpectedSecurityHeaderRole;
        MaxTimestampLifetime = source.MaxTimestampLifetime;
        AllowedSoapVersions = allowedSoapVersions;
        Bsp11Checks = bsp11Checks;
    }

    /// <summary>
    /// Returns a new <see cref="WsSecuritySoapProfile"/> enabling optional signing and tamper detection for
    /// <c>a:ReplyTo</c>, <c>a:FaultTo</c>, <c>a:From</c>, <c>wsa:IsReferenceParameter="true"</c> headers,
    /// and/or direct <c>saml:Assertion</c> tokens (for SAML 2.0 Sender-Vouches).
    /// </summary>
    public WsSecuritySoapProfile WithExtendedHeaderProtection(
        bool signReplyToWhenPresent = false,
        bool signFaultToWhenPresent = false,
        bool signFromWhenPresent = false,
        bool signReferenceParametersWhenPresent = false,
        bool signSamlAssertionWhenPresent = false) =>
        new(
            this,
            signReplyToWhenPresent,
            signFaultToWhenPresent,
            signFromWhenPresent,
            signReferenceParametersWhenPresent,
            signSamlAssertionWhenPresent,
            AllowedSoapVersions,
            Bsp11Checks);

    /// <summary>
    /// Returns a new <see cref="WsSecuritySoapProfile"/> permitting the specified SOAP envelope versions.
    /// </summary>
    public WsSecuritySoapProfile WithAllowedSoapVersions(SoapEnvelopeVersions allowedSoapVersions)
    {
        if (allowedSoapVersions == default || (allowedSoapVersions & ~SoapEnvelopeVersions.Soap11AndSoap12) != default)
            throw new ArgumentOutOfRangeException(nameof(allowedSoapVersions), "At least one supported SOAP envelope version must be specified.");

        return new(
            this,
            SignReplyToWhenPresent,
            SignFaultToWhenPresent,
            SignFromWhenPresent,
            SignReferenceParametersWhenPresent,
            SignSamlAssertionWhenPresent,
            allowedSoapVersions,
            Bsp11Checks);
    }

    /// <summary>
    /// Returns a new <see cref="WsSecuritySoapProfile"/> with the specified OASIS WS-I Basic Security Profile 1.1 checks.
    /// </summary>
    public WsSecuritySoapProfile WithBsp11Compliance(Bsp11ComplianceChecks checks)
    {
        if ((checks & ~Bsp11ComplianceChecks.All) != Bsp11ComplianceChecks.None)
            throw new ArgumentOutOfRangeException(nameof(checks), "Unknown BSP 1.1 compliance check flags.");

        return new(
            this,
            SignReplyToWhenPresent,
            SignFaultToWhenPresent,
            SignFromWhenPresent,
            SignReferenceParametersWhenPresent,
            SignSamlAssertionWhenPresent,
            AllowedSoapVersions,
            checks);
    }
}

/// <summary>Options for protecting outbound SOAP 1.2 envelopes with WS-Security signatures and optional encryption.</summary>
public sealed class WsSecuritySoapProtectionOptions
{
    /// <summary>Gets or initializes the SOAP 1.2 protection profile (default: <see cref="WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1"/>).</summary>
    public WsSecuritySoapProfile Profile { get; init; } = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1;

    /// <summary>Gets or initializes the sender X.509 signing credentials.</summary>
    public required XmlSigningCredentials SigningCredentials { get; init; }

    /// <summary>Gets or initializes the recipient encryption key (required when <see cref="WsSecuritySoapProfile.ProtectionMode"/> is <see cref="WsSecurityProtectionMode.SignThenEncrypt"/>).</summary>
    public XmlEncryptionRecipient? EncryptionRecipient { get; init; }

    /// <summary>Gets or initializes bounded XML security resource limits.</summary>
    public XmlSecurityLimits Limits { get; init; } = XmlSecurityLimits.Default;

    /// <summary>Gets or initializes an optional concurrent admission gate.</summary>
    public XmlSecurityAdmissionGate? AdmissionGate { get; init; }

    /// <summary>Gets or initializes the UTC clock used to generate <c>wsu:Timestamp</c>.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Gets or initializes the generated <c>wsu:Timestamp</c> validity window (default: 5 minutes).</summary>
    public TimeSpan TimestampLifetime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Gets or initializes whether to embed the signer's X.509 certificate in <c>ds:KeyInfo</c> (default: <see langword="true"/>).</summary>
    public bool IncludeKeyInfoCertificate { get; init; } = true;

    /// <summary>Gets or initializes an optional <c>ds:KeyName</c> hint emitted in <c>ds:KeyInfo</c>.</summary>
    public string? KeyName { get; init; }

    /// <summary>Gets or initializes an optional outbound signature algorithm URI override (must be allowed by <see cref="Profile"/>).</summary>
    public string? SignatureAlgorithmUri { get; init; }

    /// <summary>Gets or initializes an optional outbound digest algorithm URI override (must be allowed by <see cref="Profile"/>).</summary>
    public string? DigestAlgorithmUri { get; init; }

    /// <summary>Gets or initializes an optional outbound content encryption algorithm URI override (must be allowed by <see cref="Profile"/>).</summary>
    public string? ContentEncryptionAlgorithmUri { get; init; }

    /// <summary>Gets or initializes an optional outbound key management algorithm URI override (must be allowed by <see cref="Profile"/>).</summary>
    public string? KeyManagementAlgorithmUri { get; init; }
}

/// <summary>Options for validating (and decrypting when configured) inbound SOAP 1.2 envelopes before CoreWCF dispatch.</summary>
public sealed class WsSecuritySoapValidationOptions
{
    private ImmutableArray<string> _allowedActions = [];
    private ImmutableArray<string> _allowedRecipients = [];
    private ImmutableArray<string> _protectedPathPrefixes = [];

    /// <summary>Gets or initializes the required SOAP 1.2 protection profile.</summary>
    public WsSecuritySoapProfile Profile { get; init; } = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1;

    /// <summary>Gets or initializes the explicit caller-supplied signer trust policy.</summary>
    public required IXmlSignerTrustPolicy SignerTrustPolicy { get; init; }

    /// <summary>Gets or initializes the recipient decryption key resolver (required when <see cref="WsSecuritySoapProfile.ProtectionMode"/> is <see cref="WsSecurityProtectionMode.SignThenEncrypt"/> and <see cref="KeyMaterialResolver"/> is not set).</summary>
    public IXmlDecryptionKeyResolver? DecryptionKeyResolver { get; init; }

    /// <summary>Gets or initializes an optional algorithm-agnostic key material resolver for provider-backed decryption.</summary>
    public IXmlKeyMaterialResolver? KeyMaterialResolver { get; init; }

    /// <summary>Gets or initializes the atomic replay cache used for <c>a:MessageID</c> / timestamp replay detection.</summary>
    public IXmlReplayCache ReplayCache { get; init; } = new BoundedMemoryReplayCache();

    /// <summary>Gets or initializes the UTC time provider used for <c>wsu:Timestamp</c> and replay expiry checks.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Gets or initializes the allowed clock skew for <c>wsu:Timestamp</c> validation (default: 2 minutes, max 15 minutes).</summary>
    public TimeSpan ClockSkew { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Gets or initializes optional exact allowed <c>a:Action</c> URIs (empty allows any signed non-empty action).</summary>
    public IReadOnlyList<string> AllowedActions
    {
        get => _allowedActions;
        init => _allowedActions = ValidateOptionalNonEmptyStrings(value, nameof(value));
    }

    /// <summary>Gets or initializes optional exact allowed <c>a:To</c> recipient URIs (empty allows any signed non-empty recipient).</summary>
    public IReadOnlyList<string> AllowedRecipients
    {
        get => _allowedRecipients;
        init => _allowedRecipients = ValidateOptionalNonEmptyStrings(value, nameof(value));
    }

    /// <summary>
    /// Gets or initializes whether the HTTP <c>Content-Type</c> <c>action="..."</c> parameter (when present on SOAP 1.2 requests)
    /// must match the signed <c>a:Action</c> header ordinally (default: <see langword="true"/>).
    /// </summary>
    public bool RequireHttpContentTypeActionMatch { get; init; } = true;

    /// <summary>Gets or initializes an optional <see cref="XuaSamlAssertionValidator"/> for combined XUA SAML 2.0 + WS-Security body protection.</summary>
    public XuaSamlAssertionValidator? XuaValidator { get; init; }

    /// <summary>Gets or initializes whether a valid signed SAML 2.0 XUA assertion is mandatory alongside the WS-Security message signature (default: <see langword="false"/>).</summary>
    public bool RequireXuaAssertion { get; init; }

    /// <summary>
    /// Gets or initializes whether the middleware removes the already-verified <c>wsse:Security</c> header before forwarding
    /// the verified/decrypted SOAP 1.2 envelope to CoreWCF (default: <see langword="true"/> so standard CoreWCF contracts
    /// do not fault on <c>s:mustUnderstand="1"</c>).
    /// </summary>
    public bool StripVerifiedSecurityHeader { get; init; } = true;

    /// <summary>Gets or initializes the authentication type for the X.509 signer principal when no XUA assertion is present (default: <c>"WsSecurityX509"</c>).</summary>
    public string AuthenticationType { get; init; } = "WsSecurityX509";

    /// <summary>Gets or initializes bounded XML security resource limits.</summary>
    public XmlSecurityLimits Limits { get; init; } = XmlSecurityLimits.Default;

    /// <summary>Gets or initializes an optional concurrent admission gate.</summary>
    public XmlSecurityAdmissionGate? AdmissionGate { get; init; }

    /// <summary>Gets or initializes optional case-insensitive request path prefixes protected by the middleware (empty protects all POST paths).</summary>
    public IReadOnlyList<string> ProtectedPathPrefixes
    {
        get => _protectedPathPrefixes;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var builder = ImmutableArray.CreateBuilder<string>(value.Count);
            foreach (string p in value)
            {
                if (string.IsNullOrWhiteSpace(p) || p[0] != '/')
                    throw new ArgumentException("Protected path prefixes must start with '/'.", nameof(value));
                string normalized = p.Length > 1 ? p.TrimEnd('/') : p;
                if (normalized.Length == 0)
                    normalized = "/";
                builder.Add(normalized);
            }
            _protectedPathPrefixes = builder.ToImmutable();
        }
    }

    /// <summary>Gets or initializes optional outbound protection options applied to CoreWCF SOAP 1.2 responses and faults.</summary>
    public WsSecuritySoapProtectionOptions? ResponseProtection { get; init; }

    /// <summary>Gets or initializes an optional privacy-safe audit callback invoked for every accepted or rejected message.</summary>
    public Action<SoapSecurityAuditEvent>? AuditCallback { get; init; }

    private static ImmutableArray<string> ValidateOptionalNonEmptyStrings(IReadOnlyList<string> items, string paramName)
    {
        ArgumentNullException.ThrowIfNull(items);
        var builder = ImmutableArray.CreateBuilder<string>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(items[i]))
                throw new ArgumentException("Collection cannot contain null or whitespace entries.", paramName);
            builder.Add(items[i]);
        }
        return builder.ToImmutable();
    }
}

/// <summary>
/// Immutable authenticated WS-Security SOAP 1.2 message context produced by <see cref="WsSecuritySoapProtector"/>
/// and attached to <c>HttpContext.Features</c> and <c>HttpContext.User</c> prior to CoreWCF dispatch.
/// </summary>
public sealed class AuthenticatedWsSecurityContext
{
    /// <summary>Gets the versioned WS-Security profile identifier verified for this message.</summary>
    public string ProfileName { get; }

    /// <summary>Gets whether the SOAP <c>s:Body</c> was cryptographically authenticated (always <see langword="true"/> for this context).</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Public API instance property preserved for contract compatibility.")]
    public bool SoapBodyIsProtected => true;

    /// <summary>Gets whether the SOAP <c>s:Body</c> was encrypted with XML Encryption 1.1 and decrypted prior to verification.</summary>
    public bool WasEncrypted { get; }

    /// <summary>Gets the verified cryptographic signer of the WS-Security message signature.</summary>
    public XmlVerifiedSigner Signer { get; }

    /// <summary>Gets the authenticated <see cref="ClaimsPrincipal"/> (the XUA principal when <see cref="XuaContext"/> is present, otherwise the verified X.509 signer principal).</summary>
    public ClaimsPrincipal Principal { get; }

    /// <summary>Gets the verified signed <c>a:Action</c> value, if covered by the profile.</summary>
    public string? VerifiedAction { get; }

    /// <summary>Gets the verified signed <c>a:To</c> recipient URI, if covered by the profile.</summary>
    public string? VerifiedTo { get; }

    /// <summary>Gets the verified signed <c>a:MessageID</c> URI, if covered by the profile.</summary>
    public string? VerifiedMessageId { get; }

    /// <summary>Gets the verified signed <c>a:RelatesTo</c> correlation URI, if present and covered by the profile.</summary>
    public string? VerifiedRelatesTo { get; }

    /// <summary>Gets the verified signed <c>a:ReplyTo/a:Address</c> URI, if present and covered by the profile.</summary>
    public string? VerifiedReplyToAddress { get; }

    /// <summary>Gets the verified signed <c>a:FaultTo/a:Address</c> URI, if present and covered by the profile.</summary>
    public string? VerifiedFaultToAddress { get; }

    /// <summary>Gets the verified signed <c>a:From/a:Address</c> URI, if present and covered by the profile.</summary>
    public string? VerifiedFromAddress { get; }

    /// <summary>Gets the verified <c>wsu:Timestamp/wsu:Created</c> UTC timestamp.</summary>
    public DateTimeOffset TimestampCreatedUtc { get; }

    /// <summary>Gets the verified <c>wsu:Timestamp/wsu:Expires</c> UTC timestamp.</summary>
    public DateTimeOffset TimestampExpiresUtc { get; }

    /// <summary>Gets the privacy-safe SHA-256 hex digest of the atomic replay key.</summary>
    public string ReplayKeyHashSha256 { get; }

    /// <summary>Gets the optional verified IHE XUA SAML 2.0 assertion context when combined XUA + WS-Security protection was verified.</summary>
    public AuthenticatedXuaContext? XuaContext { get; }

    /// <summary>Gets the SOAP envelope version verified for this message.</summary>
    public SoapEnvelopeVersions DetectedSoapVersion { get; }

    internal string? VerifiedSignatureAlgorithmUri { get; }

    internal XmlAlgorithmSecurityTier? VerifiedSecurityTier { get; }

    internal AuthenticatedWsSecurityContext(
        string profileName,
        bool wasEncrypted,
        XmlVerifiedSigner signer,
        ClaimsPrincipal principal,
        string? verifiedAction,
        string? verifiedTo,
        string? verifiedMessageId,
        string? verifiedRelatesTo,
        DateTimeOffset timestampCreatedUtc,
        DateTimeOffset timestampExpiresUtc,
        string replayKeyHashSha256,
        AuthenticatedXuaContext? xuaContext,
        string? verifiedReplyToAddress = null,
        string? verifiedFaultToAddress = null,
        string? verifiedFromAddress = null,
        SoapEnvelopeVersions detectedSoapVersion = SoapEnvelopeVersions.Soap12,
        string? verifiedSignatureAlgorithmUri = null,
        XmlAlgorithmSecurityTier? verifiedSecurityTier = null)
    {
        ProfileName = profileName;
        WasEncrypted = wasEncrypted;
        Signer = signer;
        Principal = principal;
        VerifiedAction = verifiedAction;
        VerifiedTo = verifiedTo;
        VerifiedMessageId = verifiedMessageId;
        VerifiedRelatesTo = verifiedRelatesTo;
        VerifiedReplyToAddress = verifiedReplyToAddress;
        VerifiedFaultToAddress = verifiedFaultToAddress;
        VerifiedFromAddress = verifiedFromAddress;
        TimestampCreatedUtc = timestampCreatedUtc;
        TimestampExpiresUtc = timestampExpiresUtc;
        ReplayKeyHashSha256 = replayKeyHashSha256;
        XuaContext = xuaContext;
        DetectedSoapVersion = detectedSoapVersion;
        VerifiedSignatureAlgorithmUri = verifiedSignatureAlgorithmUri;
        VerifiedSecurityTier = verifiedSecurityTier;
    }
}
