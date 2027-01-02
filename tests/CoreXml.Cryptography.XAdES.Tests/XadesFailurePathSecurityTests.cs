using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.XAdES.Tests;

public sealed class XadesFailurePathSecurityTests : IDisposable
{
    private static readonly byte[] SampleXml =
        "<Document xmlns=\"urn:example:doc\" Id=\"doc-1\"><Body><Title>Failure Path Test</Title></Body></Document>"u8.ToArray();

    private readonly SyntheticPki _pki = new();

    public void Dispose() => _pki.Dispose();

    [Test]
    public async Task CrlValidation_EnforcesEvaluateSigner_AndRejectsUntrustedIssuer()
    {
        byte[] signed = await SignBaselineLTAsync(includeCrl: true, includeOcsp: false);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var rejectingRevPolicy = new HintEchoingTrustPolicy([_pki.CaCert], "CXML_TEST_CRL_POLICY_REJECTED");

        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(
                signed,
                signerTrust,
                new XadesVerificationOptions
                {
                    MinimumLevel = XadesLevel.BaselineLT,
                    ExpectedPackaging = XadesPackaging.Enveloped,
                    TimestampTrustPolicy = tsaTrust,
                    RevocationTrustPolicy = rejectingRevPolicy,
                    RequireRevocationSignatures = true,
                    EvaluationTimeUtc = _pki.BaseTimeUtc,
                }));

        ex.FailureCode.ShouldBe("CXML_XADES_CRL_SIGNATURE_INVALID");
        rejectingRevPolicy.EvaluateCalls.ShouldBeGreaterThan(0);
    }

    [Test]
    public async Task OcspValidation_EnforcesEvaluateSigner_OnEmbeddedSelfSignedResponderCert()
    {
        using RSA rogueKey = RSA.Create(2048);
        using X509Certificate2 rogueOcspCert = CreateSelfSignedOcspCert("CN=rogue-ocsp.example.invalid", rogueKey, _pki.BaseTimeUtc.AddDays(-1), _pki.BaseTimeUtc.AddDays(30));
        byte[] rogueOcspDer = CreateOcspResponseForIssuer(
            rogueKey,
            rogueOcspCert,
            _pki.SignerRsaCert,
            _pki.BaseTimeUtc);

        var revProvider = new FixedRevocationProvider([rogueOcspCert.RawData], [], [rogueOcspDer]);
        byte[] signed = await XadesSigner.SignAsync(
            SampleXml,
            XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert),
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineLT,
                Packaging = XadesPackaging.Enveloped,
                SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
                SigningTimeUtc = _pki.BaseTimeUtc,
                TimestampClient = _pki.CreateOfflineTsaClient(),
                RevocationProvider = revProvider,
            });

        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        using var rejectingRevPolicy = new HintEchoingTrustPolicy([], "CXML_TEST_OCSP_POLICY_REJECTED");

        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(
                signed,
                signerTrust,
                new XadesVerificationOptions
                {
                    MinimumLevel = XadesLevel.BaselineLT,
                    ExpectedPackaging = XadesPackaging.Enveloped,
                    TimestampTrustPolicy = tsaTrust,
                    RevocationTrustPolicy = rejectingRevPolicy,
                    RequireRevocationSignatures = true,
                    EvaluationTimeUtc = _pki.BaseTimeUtc,
                }));

        ex.FailureCode.ShouldBe("CXML_XADES_OCSP_SIGNATURE_INVALID");
        rejectingRevPolicy.EvaluateCalls.ShouldBeGreaterThan(0);
    }

    [Test]
    public void CrlValidation_VerifiesSignatureBeforeFreshnessRevocationAndCriticalExtensions()
    {
        using RSA untrustedCaKey = RSA.Create(2048);
        using X509Certificate2 untrustedCaCert = SyntheticPki.CreateSelfSignedRsa(
            _pki.CaCert.Subject,
            untrustedCaKey,
            _pki.BaseTimeUtc.AddDays(-30),
            _pki.BaseTimeUtc.AddDays(30),
            isCa: true,
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign);

        byte[] forgedExpiredRevokedCrl = SyntheticPki.CreateSyntheticCrlDer(
            untrustedCaKey,
            untrustedCaCert,
            _pki.BaseTimeUtc.AddDays(-20),
            _pki.BaseTimeUtc.AddDays(-5),
            revokedCert: _pki.SignerRsaCert,
            includeCriticalExtension: true);

        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);
        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateCrlDer(
                forgedExpiredRevokedCrl,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                caTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _));

        ex.FailureCode.ShouldBe("CXML_XADES_CRL_SIGNATURE_INVALID");
    }

    [Test]
    public void OcspValidation_VerifiesSignatureBeforeFutureProducedAtCheck()
    {
        using RSA rogueKey = RSA.Create(2048);
        using X509Certificate2 rogueCert = CreateSelfSignedOcspCert("CN=rogue-ocsp.example.invalid", rogueKey, _pki.BaseTimeUtc.AddDays(-1), _pki.BaseTimeUtc.AddDays(30));
        byte[] futureOcsp = CreateOcspResponseForIssuer(rogueKey, rogueCert, _pki.SignerRsaCert, _pki.BaseTimeUtc.AddHours(2));
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateOcspResponseDer(
                futureOcsp,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                caTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _));

        ex.FailureCode.ShouldBe("CXML_XADES_OCSP_SIGNATURE_INVALID");
    }

    [Test]
    public void TimestampValidation_EvaluatesTrustPolicyBeforeSignatureEkuAndExpiry()
    {
        using RSA untrustedTsaKey = RSA.Create(2048);
        // Missing critical id-kp-timeStamping EKU AND expired at evaluation time.
        using X509Certificate2 untrustedTsaCert = SyntheticPki.CreateSelfSignedRsa(
            "CN=untrusted-tsa.example.invalid",
            untrustedTsaKey,
            _pki.BaseTimeUtc.AddDays(-30),
            _pki.BaseTimeUtc.AddDays(-10),
            isCa: false,
            X509KeyUsageFlags.DigitalSignature,
            tsaEku: false);

        byte[] imprint = SHA256.HashData("timestamp-target"u8);
        byte[] token = XadesTimestampCodec.CreateSyntheticTimestampToken(
            imprint,
            XmlDigestAlgorithm.Sha256,
            XmlSigningCredentials.FromRsa(untrustedTsaKey, untrustedTsaCert),
            _pki.BaseTimeUtc,
            [0x01]);

        using var rejectingPolicy = new HintEchoingTrustPolicy([], "CXML_TEST_TSA_UNTRUSTED_FIRST");
        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesTimestampCodec.ParseAndValidateTimestampTokenCore(
                token,
                imprint,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                rejectingPolicy,
                trustValidator: null,
                minimumRsaKeySizeBits: 2048,
                evaluationTimeUtc: _pki.BaseTimeUtc,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384]));

        ex.FailureCode.ShouldBe("CXML_TEST_TSA_UNTRUSTED_FIRST");
        rejectingPolicy.EvaluateCalls.ShouldBe(1);
    }

    [Test]
    public void AllowedEcCurves_IsPropagatedToTimestampCrlAndOcspVerification()
    {
        using ECDsa p256Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 p256TsaCert = CreateSelfSignedEcdsa(
            "CN=p256-tsa.example.invalid",
            p256Key,
            _pki.BaseTimeUtc.AddDays(-1),
            _pki.BaseTimeUtc.AddDays(30),
            isCa: true,
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.CrlSign,
            tsaEku: true,
            ocspEku: true);

        byte[] imprint = SHA256.HashData("ec-curve-test"u8);
        byte[] tstDer = XadesTimestampCodec.CreateSyntheticTimestampToken(
            imprint,
            XmlDigestAlgorithm.Sha256,
            XmlSigningCredentials.FromEcdsa(p256Key, p256TsaCert),
            _pki.BaseTimeUtc,
            [0x02],
            tsaSignatureAlgorithm: XmlSignatureAlgorithm.EcdsaSha256);

        var tsaTrust = new PinnedCertificateTrustPolicy([p256TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        XmlSecurityException tsaEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesTimestampCodec.ParseAndValidateTimestampTokenCore(
                tstDer,
                imprint,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                tsaTrust,
                trustValidator: null,
                minimumRsaKeySizeBits: 2048,
                evaluationTimeUtc: _pki.BaseTimeUtc,
                allowedEcCurves: [XmlEcCurve.NistP384]));
        tsaEx.FailureCode.ShouldBe("CXML_TRUST_KEY_CURVE_MISMATCH");

        byte[] crlDer = CreateSyntheticEcdsaCrlDer(p256Key, p256TsaCert, _pki.BaseTimeUtc.AddHours(-1), _pki.BaseTimeUtc.AddDays(7));
        var revTrust = new PinnedCertificateTrustPolicy([p256TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);
        XmlSecurityException crlEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateCrlDer(
                crlDer,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                revTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _));
        crlEx.FailureCode.ShouldBe("CXML_XADES_CRL_SIGNATURE_INVALID");

        byte[] ocspDer = CreateSyntheticEcdsaOcspDer(p256Key, p256TsaCert, _pki.SignerRsaCert, _pki.BaseTimeUtc);
        XmlSecurityException ocspEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateOcspResponseDer(
                ocspDer,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                revTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _));
        ocspEx.FailureCode.ShouldBe("CXML_XADES_OCSP_SIGNATURE_INVALID");
    }

    [Test]
    public void RevocationAndTimestamp_EnforceMaxCandidateVerificationAttempts()
    {
        byte[] crlDer = SyntheticPki.CreateSyntheticCrlDer(_pki.CaRsa, _pki.CaCert, _pki.BaseTimeUtc.AddHours(-1), _pki.BaseTimeUtc.AddDays(7));
        var manyCerts = new List<X509Certificate2> { _pki.CaCert, _pki.CaCert, _pki.CaCert };
        using var policy = new HintEchoingTrustPolicy(manyCerts, "CXML_TEST_REJECT");
        var tightLimits = new XadesLimits { MaxCandidateVerificationAttempts = 1 };

        XmlSecurityException crlEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateCrlDer(
                crlDer,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                tightLimits,
                policy,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _));
        crlEx.FailureCode.ShouldBe("CXML_XADES_CANDIDATE_KEY_LIMIT");

        byte[] ocspDer = CreateOcspResponseForIssuer(_pki.CaRsa, _pki.CaCert, _pki.SignerRsaCert, _pki.BaseTimeUtc);
        XmlSecurityException ocspEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateOcspResponseDer(
                ocspDer,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                tightLimits,
                policy,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _));
        ocspEx.FailureCode.ShouldBe("CXML_XADES_CANDIDATE_KEY_LIMIT");

        byte[] imprint = SHA256.HashData("tsa-limit-test"u8);
        byte[] tstDer = XadesTimestampCodec.CreateSyntheticTimestampToken(
            imprint,
            XmlDigestAlgorithm.Sha256,
            XmlSigningCredentials.FromRsa(_pki.TsaRsa, _pki.TsaCert),
            _pki.BaseTimeUtc,
            [0x03]);
        using var tsaPolicy = new HintEchoingTrustPolicy([_pki.TsaCert, _pki.TsaCert], "CXML_TEST_REJECT");
        XmlSecurityException tsaEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesTimestampCodec.ParseAndValidateTimestampTokenCore(
                tstDer,
                imprint,
                [XmlDigestAlgorithm.Sha256],
                tightLimits,
                tsaPolicy,
                trustValidator: null,
                minimumRsaKeySizeBits: 2048,
                evaluationTimeUtc: _pki.BaseTimeUtc,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384]));
        tsaEx.FailureCode.ShouldBe("CXML_XADES_CANDIDATE_KEY_LIMIT");
    }

    [Test]
    public void RequiredKeyUsage_None_IsRejected()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            _ = new XmlSignerEvaluationContext(
                _pki.SignerRsaCert,
                XmlSecurityAlgorithmUris.RsaSha256,
                XmlSignatureAlgorithm.RsaSha256,
                XmlKeyConstraintPolicy.Default,
                XmlCryptoProviderSet.Empty)
            {
                RequiredKeyUsage = X509KeyUsageFlags.None,
            });
    }

    [Test]
    public void CrlValidation_AcceptsCrlSignOnlyCa_AndRejectsKeyEnciphermentOnlyCert()
    {
        using RSA caOnlyKey = RSA.Create(2048);
        using X509Certificate2 crlOnlyCaCert = SyntheticPki.CreateSelfSignedRsa(
            _pki.CaCert.Subject,
            caOnlyKey,
            _pki.BaseTimeUtc.AddDays(-10),
            _pki.BaseTimeUtc.AddDays(30),
            isCa: true,
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign);
        byte[] crlDer = SyntheticPki.CreateSyntheticCrlDer(caOnlyKey, crlOnlyCaCert, _pki.BaseTimeUtc.AddHours(-1), _pki.BaseTimeUtc.AddDays(7));
        var crlTrust = new PinnedCertificateTrustPolicy([crlOnlyCaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        bool covers = XadesRevocationCodec.ValidateCrlDer(
            crlDer,
            _pki.SignerRsaCert,
            [XmlDigestAlgorithm.Sha256],
            XadesLimits.Default,
            crlTrust,
            requireSignature: true,
            minimumRsaKeySizeBits: 2048,
            allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
            _pki.BaseTimeUtc,
            out bool sigVerified);
        covers.ShouldBeTrue();
        sigVerified.ShouldBeTrue();

        // Same CRL-only CA cert must still be rejected for ordinary XML signature evaluation (default DigitalSignature RequiredKeyUsage).
        XmlTrustDecision xmlSigDecision = crlTrust.EvaluateSigner(new XmlSignerEvaluationContext(
            crlOnlyCaCert,
            XmlSecurityAlgorithmUris.RsaSha256,
            XmlSignatureAlgorithm.RsaSha256,
            XmlKeyConstraintPolicy.Default,
            XmlCryptoProviderSet.Empty));
        xmlSigDecision.IsTrusted.ShouldBeFalse();
        xmlSigDecision.DiagnosticCode.ShouldBe("CXML_TRUST_KEY_USAGE_INVALID");

        using RSA encKey = RSA.Create(2048);
        using X509Certificate2 encOnlyCert = SyntheticPki.CreateSelfSignedRsa(
            _pki.CaCert.Subject,
            encKey,
            _pki.BaseTimeUtc.AddDays(-10),
            _pki.BaseTimeUtc.AddDays(30),
            isCa: true,
            X509KeyUsageFlags.KeyEncipherment);
        byte[] encCrlDer = SyntheticPki.CreateSyntheticCrlDer(encKey, encOnlyCert, _pki.BaseTimeUtc.AddHours(-1), _pki.BaseTimeUtc.AddDays(7));
        var encTrust = new PinnedCertificateTrustPolicy([encOnlyCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        XmlSecurityException encEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateCrlDer(
                encCrlDer,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                encTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _));
        encEx.FailureCode.ShouldBe("CXML_XADES_CRL_SIGNATURE_INVALID");
    }

    [Test]
    public async Task AuditCallbackThrowingXmlSecurityException_IsNotDoubleInvoked_OnVerifyOrVerifyDetachedAsync()
    {
        byte[] signed = await XadesSigner.SignAsync(
            SampleXml,
            XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert),
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineB,
                Packaging = XadesPackaging.Enveloped,
                SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
                SigningTimeUtc = _pki.BaseTimeUtc,
            });

        var trust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        int callbackCount = 0;
        var opts = new XadesVerificationOptions
        {
            MinimumLevel = XadesLevel.BaselineB,
            ExpectedPackaging = XadesPackaging.Enveloped,
            EvaluationTimeUtc = _pki.BaseTimeUtc,
            AuditCallback = _ =>
            {
                callbackCount++;
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_TEST_AUDIT_THROW", "audit boom");
            },
        };

        XmlSecurityException ex1 = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(signed, trust, opts));
        ex1.FailureCode.ShouldBe("CXML_TEST_AUDIT_THROW");
        callbackCount.ShouldBe(1);

        byte[] payload = "detached-audit-payload"u8.ToArray();
        byte[] detachedSig = await XadesSigner.SignDetachedAsync(
            "urn:example:audit",
            payload,
            XmlDetachedContentKind.BinaryOctets,
            XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert),
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineB,
                Packaging = XadesPackaging.Detached,
                SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
                SigningTimeUtc = _pki.BaseTimeUtc,
            });

        callbackCount = 0;
        var detachedOpts = new XadesVerificationOptions
        {
            MinimumLevel = XadesLevel.BaselineB,
            ExpectedPackaging = XadesPackaging.Detached,
            EvaluationTimeUtc = _pki.BaseTimeUtc,
            AuditCallback = _ =>
            {
                callbackCount++;
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_TEST_AUDIT_THROW_ASYNC", "audit boom async");
            },
        };

        XmlSecurityException ex2 = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XadesVerifier.VerifyDetachedAsync(
                detachedSig,
                [XmlDetachedResource.FromBinary("urn:example:audit", payload)],
                trust,
                detachedOpts));
        ex2.FailureCode.ShouldBe("CXML_TEST_AUDIT_THROW_ASYNC");
        callbackCount.ShouldBe(1);
    }

    [Test]
    public void MalformedInputs_StripInnerExceptions_AndDoNotEchoUntrustedWireValues()
    {
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        XmlSecurityException crlEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateCrlDer(
                [0x30, 0x01, 0xFF],
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                caTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256],
                _pki.BaseTimeUtc,
                out _));
        crlEx.InnerException.ShouldBeNull();

        XmlSecurityException ocspEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateOcspResponseDer(
                [0x30, 0x01, 0xFF],
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                caTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256],
                _pki.BaseTimeUtc,
                out _));
        ocspEx.InnerException.ShouldBeNull();

        XmlSecurityException tstEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesTimestampCodec.ParseTimestampToken([0x30, 0x01, 0xFF], XadesLimits.Default));
        tstEx.InnerException.ShouldBeNull();

        XmlSecurityException certEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesTimestampCodec.LoadCertificateBounded([0x30, 0x01, 0xFF], 4096));
        certEx.InnerException.ShouldBeNull();

        XmlSecurityException xmlEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesXmlHelpers.ParseDocumentBounded("<unclosed"u8, XadesLimits.Default));
        xmlEx.InnerException.ShouldBeNull();

        const string secretToken = "SECRET_WIRE_URI_12345";
        string dupRefXml = $"""
            <ds:Signature xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
              <ds:SignedInfo>
                <ds:CanonicalizationMethod Algorithm="http://www.w3.org/2001/10/xml-exc-c14n#"/>
                <ds:SignatureMethod Algorithm="http://www.w3.org/2001/04/xmldsig-more#rsa-sha256"/>
                <ds:Reference URI="urn:example:doc">
                  <ds:Transforms>
                    <ds:Transform Algorithm="http://www.w3.org/2001/10/xml-exc-c14n#">
                      <ec:InclusiveNamespaces xmlns:ec="http://www.w3.org/2001/10/xml-exc-c14n#" PrefixList="{secretToken}!bad"/>
                    </ds:Transform>
                  </ds:Transforms>
                  <ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>
                  <ds:DigestValue>{Convert.ToBase64String(new byte[32])}</ds:DigestValue>
                </ds:Reference>
              </ds:SignedInfo>
            </ds:Signature>
            """;
        XmlSecurityException prefixEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.InspectDetachedBinarySignature(Encoding.UTF8.GetBytes(dupRefXml)));
        prefixEx.FailureCode.ShouldBe("CXML_XADES_INVALID_PREFIX_LIST");
        prefixEx.Message.ShouldNotContain(secretToken);

        string dupUriXml = $"""
            <ds:Signature xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
              <ds:SignedInfo>
                <ds:CanonicalizationMethod Algorithm="http://www.w3.org/2001/10/xml-exc-c14n#"/>
                <ds:SignatureMethod Algorithm="http://www.w3.org/2001/04/xmldsig-more#rsa-sha256"/>
                <ds:Reference URI="{secretToken}">
                  <ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>
                  <ds:DigestValue>{Convert.ToBase64String(new byte[32])}</ds:DigestValue>
                </ds:Reference>
                <ds:Reference URI="{secretToken}">
                  <ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>
                  <ds:DigestValue>{Convert.ToBase64String(new byte[32])}</ds:DigestValue>
                </ds:Reference>
              </ds:SignedInfo>
            </ds:Signature>
            """;
        XmlSecurityException dupEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.InspectDetachedBinarySignature(Encoding.UTF8.GetBytes(dupUriXml)));
        dupEx.FailureCode.ShouldBe("CXML_XADES_DUPLICATE_REFERENCE");
        dupEx.Message.ShouldNotContain(secretToken);
    }

    private async Task<byte[]> SignBaselineLTAsync(bool includeCrl, bool includeOcsp)
    {
        return await XadesSigner.SignAsync(
            SampleXml,
            XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert),
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineLT,
                Packaging = XadesPackaging.Enveloped,
                SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
                SigningTimeUtc = _pki.BaseTimeUtc,
                TimestampClient = _pki.CreateOfflineTsaClient(),
                RevocationProvider = _pki.CreateOfflineRevocationProvider(includeCrl, includeOcsp),
            });
    }

    private static X509Certificate2 CreateSelfSignedOcspCert(string subject, RSA key, DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        var req = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new(XadesConstants.OcspSigningEkuOid) }, critical: false));
        return req.CreateSelfSigned(notBefore, notAfter);
    }

    private static X509Certificate2 CreateSelfSignedEcdsa(
        string subject,
        ECDsa key,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter,
        bool isCa,
        X509KeyUsageFlags keyUsage,
        bool tsaEku,
        bool ocspEku)
    {
        var req = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(isCa, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(keyUsage, true));
        var oids = new OidCollection();
        if (tsaEku)
            oids.Add(new Oid(XadesConstants.TimeStampingEkuOid));
        if (ocspEku)
            oids.Add(new Oid(XadesConstants.OcspSigningEkuOid));
        if (oids.Count > 0)
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(oids, critical: tsaEku));
        return req.CreateSelfSigned(notBefore, notAfter);
    }

    private static byte[] CreateOcspResponseForIssuer(
        RSA responderKey,
        X509Certificate2 responderCert,
        X509Certificate2 targetCert,
        DateTimeOffset producedAtUtc)
    {
        var ctx0Constructed = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        var ctx0Primitive = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: false);
        var ctx1Constructed = new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true);

        byte[] issuerNameHash = SHA256.HashData(targetCert.IssuerName.RawData);
        byte[] issuerKeyHash = SHA256.HashData(responderCert.PublicKey.ExportSubjectPublicKeyInfo());
        BigInteger serial = new(targetCert.SerialNumberBytes.Span, isUnsigned: true, isBigEndian: true);

        var tbsWriter = new AsnWriter(AsnEncodingRules.DER);
        using (tbsWriter.PushSequence())
        {
            using (tbsWriter.PushSequence(ctx1Constructed))
            {
                tbsWriter.WriteEncodedValue(responderCert.SubjectName.RawData);
            }
            tbsWriter.WriteGeneralizedTime(producedAtUtc.ToUniversalTime(), omitFractionalSeconds: true);
            using (tbsWriter.PushSequence())
            {
                using (tbsWriter.PushSequence())
                {
                    using (tbsWriter.PushSequence())
                    {
                        XadesTimestampCodec.WriteAlgorithmIdentifier(tbsWriter, XmlDigestAlgorithm.Sha256);
                        tbsWriter.WriteOctetString(issuerNameHash);
                        tbsWriter.WriteOctetString(issuerKeyHash);
                        tbsWriter.WriteInteger(serial);
                    }
                    tbsWriter.WriteNull(ctx0Primitive);
                    tbsWriter.WriteGeneralizedTime(producedAtUtc.ToUniversalTime(), omitFractionalSeconds: true);
                }
            }
        }
        byte[] tbsDer = tbsWriter.Encode();
        byte[] sig = responderKey.SignData(tbsDer, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        return WrapOcspDer(tbsDer, sig, XmlSignatureAlgorithm.RsaSha256, responderCert);
    }

    private static byte[] CreateSyntheticEcdsaCrlDer(ECDsa caKey, X509Certificate2 caCert, DateTimeOffset thisUpdateUtc, DateTimeOffset nextUpdateUtc)
    {
        var tbsWriter = new AsnWriter(AsnEncodingRules.DER);
        using (tbsWriter.PushSequence())
        {
            tbsWriter.WriteInteger(1);
            XadesTimestampCodec.WriteSignatureAlgorithmIdentifier(tbsWriter, XmlSignatureAlgorithm.EcdsaSha256);
            tbsWriter.WriteEncodedValue(caCert.SubjectName.RawData);
            tbsWriter.WriteGeneralizedTime(thisUpdateUtc.ToUniversalTime(), omitFractionalSeconds: true);
            tbsWriter.WriteGeneralizedTime(nextUpdateUtc.ToUniversalTime(), omitFractionalSeconds: true);
        }
        byte[] tbsDer = tbsWriter.Encode();
        byte[] sig = caKey.SignData(tbsDer, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        var crlWriter = new AsnWriter(AsnEncodingRules.DER);
        using (crlWriter.PushSequence())
        {
            crlWriter.WriteEncodedValue(tbsDer);
            XadesTimestampCodec.WriteSignatureAlgorithmIdentifier(crlWriter, XmlSignatureAlgorithm.EcdsaSha256);
            crlWriter.WriteBitString(sig);
        }
        return crlWriter.Encode();
    }

    private static byte[] CreateSyntheticEcdsaOcspDer(ECDsa responderKey, X509Certificate2 responderCert, X509Certificate2 targetCert, DateTimeOffset producedAtUtc)
    {
        var ctx0Primitive = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: false);
        var ctx1Constructed = new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true);

        byte[] issuerNameHash = SHA256.HashData(targetCert.IssuerName.RawData);
        byte[] issuerKeyHash = SHA256.HashData(responderCert.PublicKey.ExportSubjectPublicKeyInfo());
        BigInteger serial = new(targetCert.SerialNumberBytes.Span, isUnsigned: true, isBigEndian: true);

        var tbsWriter = new AsnWriter(AsnEncodingRules.DER);
        using (tbsWriter.PushSequence())
        {
            using (tbsWriter.PushSequence(ctx1Constructed))
            {
                tbsWriter.WriteEncodedValue(responderCert.SubjectName.RawData);
            }
            tbsWriter.WriteGeneralizedTime(producedAtUtc.ToUniversalTime(), omitFractionalSeconds: true);
            using (tbsWriter.PushSequence())
            {
                using (tbsWriter.PushSequence())
                {
                    using (tbsWriter.PushSequence())
                    {
                        XadesTimestampCodec.WriteAlgorithmIdentifier(tbsWriter, XmlDigestAlgorithm.Sha256);
                        tbsWriter.WriteOctetString(issuerNameHash);
                        tbsWriter.WriteOctetString(issuerKeyHash);
                        tbsWriter.WriteInteger(serial);
                    }
                    tbsWriter.WriteNull(ctx0Primitive);
                    tbsWriter.WriteGeneralizedTime(producedAtUtc.ToUniversalTime(), omitFractionalSeconds: true);
                }
            }
        }
        byte[] tbsDer = tbsWriter.Encode();
        byte[] sig = responderKey.SignData(tbsDer, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        return WrapOcspDer(tbsDer, sig, XmlSignatureAlgorithm.EcdsaSha256, responderCert);
    }

    private static byte[] WrapOcspDer(byte[] tbsDer, byte[] sig, XmlSignatureAlgorithm sigAlg, X509Certificate2 responderCert)
    {
        var ctx0Constructed = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        var basicWriter = new AsnWriter(AsnEncodingRules.DER);
        using (basicWriter.PushSequence())
        {
            basicWriter.WriteEncodedValue(tbsDer);
            XadesTimestampCodec.WriteSignatureAlgorithmIdentifier(basicWriter, sigAlg);
            basicWriter.WriteBitString(sig);
            using (basicWriter.PushSequence(ctx0Constructed))
            {
                using (basicWriter.PushSequence())
                {
                    basicWriter.WriteEncodedValue(responderCert.RawData);
                }
            }
        }
        byte[] basicDer = basicWriter.Encode();

        var ocspWriter = new AsnWriter(AsnEncodingRules.DER);
        using (ocspWriter.PushSequence())
        {
            ocspWriter.WriteEnumeratedValue(OcspStatus.Successful);
            using (ocspWriter.PushSequence(ctx0Constructed))
            {
                using (ocspWriter.PushSequence())
                {
                    ocspWriter.WriteObjectIdentifier(XadesConstants.BasicOcspResponseOid);
                    ocspWriter.WriteOctetString(basicDer);
                }
            }
        }
        return ocspWriter.Encode();
    }

    private sealed class HintEchoingTrustPolicy(IReadOnlyList<X509Certificate2> candidates, string rejectCode) : IXmlSignerTrustPolicy, IDisposable
    {
        private readonly List<X509Certificate2> _owned = [];
        public int EvaluateCalls { get; private set; }

        public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint hint)
        {
            if (candidates.Count > 0)
                return candidates;
            if (!hint.RawCertificateDer.IsEmpty)
            {
                X509Certificate2 loaded = X509CertificateLoader.LoadCertificate(hint.RawCertificateDer.Span);
                _owned.Add(loaded);
                return [loaded];
            }
            return [];
        }

        public XmlTrustDecision EvaluateSigner(XmlSignerEvaluationContext context)
        {
            EvaluateCalls++;
            return XmlTrustDecision.Untrusted(rejectCode);
        }

        public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits)
        {
            EvaluateCalls++;
            return XmlTrustDecision.Untrusted(rejectCode);
        }

        public void Dispose()
        {
            for (int i = 0; i < _owned.Count; i++)
                _owned[i].Dispose();
            _owned.Clear();
        }
    }

    private sealed class FixedRevocationProvider(
        IReadOnlyList<ReadOnlyMemory<byte>> certs,
        IReadOnlyList<ReadOnlyMemory<byte>> crls,
        IReadOnlyList<ReadOnlyMemory<byte>> ocsps) : IXadesRevocationProvider
    {
        public ValueTask<XadesRevocationMaterial> GetRevocationMaterialAsync(
            X509Certificate2 signerCertificate,
            IReadOnlyList<X509Certificate2> additionalCertificates,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new XadesRevocationMaterial(certs, crls, ocsps));
    }

    [Test]
    public void Issue1571_CrlHardening_MissingNextUpdate_CriticalEntryExtensions_AlgMismatch_AndAntiOracle()
    {
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        // 1. Signed CRL missing nextUpdate fails closed with CXML_XADES_CRL_MISSING_NEXT_UPDATE.
        byte[] noNextUpdateCrl = SyntheticPki.CreateSyntheticCrlDer(
            _pki.CaRsa,
            _pki.CaCert,
            _pki.BaseTimeUtc.AddHours(-1),
            _pki.BaseTimeUtc.AddDays(7),
            omitNextUpdate: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateCrlDer(
                noNextUpdateCrl,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                caTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _)).FailureCode.ShouldBe("CXML_XADES_CRL_MISSING_NEXT_UPDATE");

        // 2. Forged CRL missing nextUpdate AND having critical crlEntryExtension fails FIRST with CXML_XADES_CRL_SIGNATURE_INVALID.
        using RSA rogueCaKey = RSA.Create(2048);
        using X509Certificate2 rogueCaCert = SyntheticPki.CreateSelfSignedRsa(
            _pki.CaCert.Subject,
            rogueCaKey,
            _pki.BaseTimeUtc.AddDays(-10),
            _pki.BaseTimeUtc.AddDays(30),
            isCa: true,
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign);
        byte[] forgedNoNuAndCritEntry = SyntheticPki.CreateSyntheticCrlDer(
            rogueCaKey,
            rogueCaCert,
            _pki.BaseTimeUtc.AddHours(-1),
            _pki.BaseTimeUtc.AddDays(7),
            omitNextUpdate: true,
            includeCriticalEntryExtension: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateCrlDer(
                forgedNoNuAndCritEntry,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                caTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _)).FailureCode.ShouldBe("CXML_XADES_CRL_SIGNATURE_INVALID");

        // 3. Signed CRL with critical crlEntryExtension fails closed with CXML_XADES_CRL_UNHANDLED_CRITICAL_EXT.
        byte[] critEntryCrl = SyntheticPki.CreateSyntheticCrlDer(
            _pki.CaRsa,
            _pki.CaCert,
            _pki.BaseTimeUtc.AddHours(-1),
            _pki.BaseTimeUtc.AddDays(7),
            includeCriticalEntryExtension: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateCrlDer(
                critEntryCrl,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                caTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _)).FailureCode.ShouldBe("CXML_XADES_CRL_UNHANDLED_CRITICAL_EXT");

        // 4. Signed CRL with non-critical crlEntryExtension (reasonCode on unrelated serial) succeeds.
        byte[] nonCritEntryCrl = SyntheticPki.CreateSyntheticCrlDer(
            _pki.CaRsa,
            _pki.CaCert,
            _pki.BaseTimeUtc.AddHours(-1),
            _pki.BaseTimeUtc.AddDays(7),
            includeNonCriticalEntryExtension: true);
        XadesRevocationCodec.ValidateCrlDer(
            nonCritEntryCrl,
            _pki.SignerRsaCert,
            [XmlDigestAlgorithm.Sha256],
            XadesLimits.Default,
            caTrust,
            requireSignature: true,
            minimumRsaKeySizeBits: 2048,
            allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
            _pki.BaseTimeUtc,
            out bool nonCritSigOk).ShouldBeTrue();
        nonCritSigOk.ShouldBeTrue();

        // 5. Mismatched inner/outer AlgorithmIdentifier DER bytes (with vs without NULL) fails with CXML_XADES_CRL_ALG_MISMATCH.
        byte[] algDerMismatchCrl = SyntheticPki.CreateSyntheticCrlDer(
            _pki.CaRsa,
            _pki.CaCert,
            _pki.BaseTimeUtc.AddHours(-1),
            _pki.BaseTimeUtc.AddDays(7),
            mismatchOuterAlgDer: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateCrlDer(
                algDerMismatchCrl,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                caTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _)).FailureCode.ShouldBe("CXML_XADES_CRL_ALG_MISMATCH");
    }

    [Test]
    public void Issue1571_OcspHardening_MissingNextUpdateMaxAge_CriticalExtensions_AndAntiOracle()
    {
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        // 1. OCSP without nextUpdate within 24h max-age succeeds; older than 24h fails closed with CXML_XADES_OCSP_EXPIRED.
        byte[] freshNoNuOcsp = SyntheticPki.CreateSyntheticOcspResponseDer(
            _pki.CaRsa,
            _pki.CaCert,
            _pki.SignerRsaCert,
            _pki.BaseTimeUtc.AddHours(-23).AddMinutes(-59),
            nextUpdateUtc: null);
        XadesRevocationCodec.ValidateOcspResponseDer(
            freshNoNuOcsp,
            _pki.SignerRsaCert,
            [XmlDigestAlgorithm.Sha256],
            XadesLimits.Default,
            caTrust,
            requireSignature: true,
            minimumRsaKeySizeBits: 2048,
            allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
            _pki.BaseTimeUtc,
            out bool freshSigOk).ShouldBeTrue();
        freshSigOk.ShouldBeTrue();

        byte[] staleNoNuOcsp = SyntheticPki.CreateSyntheticOcspResponseDer(
            _pki.CaRsa,
            _pki.CaCert,
            _pki.SignerRsaCert,
            _pki.BaseTimeUtc.AddHours(-24).AddMinutes(-1),
            nextUpdateUtc: null);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateOcspResponseDer(
                staleNoNuOcsp,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                caTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _)).FailureCode.ShouldBe("CXML_XADES_OCSP_EXPIRED");

        // 2. Signed OCSP with critical singleExtension / responseExtension fails closed; non-critical extensions succeed.
        byte[] critSingleOcsp = SyntheticPki.CreateSyntheticOcspResponseDer(
            _pki.CaRsa,
            _pki.CaCert,
            _pki.SignerRsaCert,
            _pki.BaseTimeUtc,
            includeCriticalSingleExtension: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateOcspResponseDer(
                critSingleOcsp,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                caTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _)).FailureCode.ShouldBe("CXML_XADES_OCSP_UNHANDLED_CRITICAL_EXT");

        byte[] critRespOcsp = SyntheticPki.CreateSyntheticOcspResponseDer(
            _pki.CaRsa,
            _pki.CaCert,
            _pki.SignerRsaCert,
            _pki.BaseTimeUtc,
            includeCriticalResponseExtension: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateOcspResponseDer(
                critRespOcsp,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                caTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _)).FailureCode.ShouldBe("CXML_XADES_OCSP_UNHANDLED_CRITICAL_EXT");

        byte[] nonCritExtsOcsp = SyntheticPki.CreateSyntheticOcspResponseDer(
            _pki.CaRsa,
            _pki.CaCert,
            _pki.SignerRsaCert,
            _pki.BaseTimeUtc,
            includeNonCriticalSingleExtension: true,
            includeNonCriticalResponseExtension: true);
        XadesRevocationCodec.ValidateOcspResponseDer(
            nonCritExtsOcsp,
            _pki.SignerRsaCert,
            [XmlDigestAlgorithm.Sha256],
            XadesLimits.Default,
            caTrust,
            requireSignature: true,
            minimumRsaKeySizeBits: 2048,
            allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
            _pki.BaseTimeUtc,
            out bool nonCritOcspSigOk).ShouldBeTrue();
        nonCritOcspSigOk.ShouldBeTrue();

        // 3. Anti-oracle: forged OCSP older than 24h AND containing critical single/response extensions fails FIRST with CXML_XADES_OCSP_SIGNATURE_INVALID.
        using RSA rogueKey = RSA.Create(2048);
        using X509Certificate2 rogueCert = CreateSelfSignedOcspCert("CN=rogue-ocsp-1571.example.invalid", rogueKey, _pki.BaseTimeUtc.AddDays(-5), _pki.BaseTimeUtc.AddDays(30));
        byte[] forgedStaleCritOcsp = SyntheticPki.CreateSyntheticOcspResponseDer(
            rogueKey,
            rogueCert,
            _pki.SignerRsaCert,
            _pki.BaseTimeUtc.AddDays(-3),
            includeCriticalSingleExtension: true,
            includeCriticalResponseExtension: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesRevocationCodec.ValidateOcspResponseDer(
                forgedStaleCritOcsp,
                _pki.SignerRsaCert,
                [XmlDigestAlgorithm.Sha256],
                XadesLimits.Default,
                caTrust,
                requireSignature: true,
                minimumRsaKeySizeBits: 2048,
                allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384],
                _pki.BaseTimeUtc,
                out _)).FailureCode.ShouldBe("CXML_XADES_OCSP_SIGNATURE_INVALID");
    }

    [Test]
    public async Task Issue1571_XadesVerifier_And_TimestampCodec_EnforceRsaPssSpkiSeparation()
    {
        using RSA key = RSA.Create(2048);
        using X509Certificate2 pssSpkiCert = SyntheticPki.CreateRsaPssSpkiCert(
            "CN=xades-pss-spki.example.invalid",
            key,
            _pki.BaseTimeUtc.AddDays(-1),
            _pki.BaseTimeUtc.AddDays(30),
            includeSha256PssParams: true);
        pssSpkiCert.PublicKey.Oid.Value.ShouldBe("1.2.840.113549.1.1.10");

        // XadesTimestampCodec.VerifyRawSignature rejects PKCS#1 v1.5 and accepts RSASSA-PSS.
        byte[] rawData = "xades-raw-sig-1571"u8.ToArray();
        byte[] pkcs1Sig = key.SignData(rawData, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        byte[] pssSig = key.SignData(rawData, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

        XadesTimestampCodec.VerifyRawSignature(rawData, pkcs1Sig, XmlSignatureAlgorithm.RsaSha256, pssSpkiCert, 2048).ShouldBeFalse();
        XadesTimestampCodec.VerifyRawSignature(rawData, pssSig, XmlSignatureAlgorithm.RsaPssSha256, pssSpkiCert, 2048).ShouldBeTrue();

        // XadesVerifier.Verify rejects PKCS#1 v1.5 and accepts RSASSA-PSS with id-RSASSA-PSS SPKI cert.
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(key, pssSpkiCert);
        var pssTrust = new PinnedCertificateTrustPolicy([pssSpkiCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);

        byte[] pkcs1Signed = await XadesSigner.SignAsync(
            SampleXml,
            creds,
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineB,
                Packaging = XadesPackaging.Enveloped,
                SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
                SigningTimeUtc = _pki.BaseTimeUtc,
            });
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(pkcs1Signed, pssTrust, new XadesVerificationOptions { EvaluationTimeUtc = _pki.BaseTimeUtc }))
            .FailureCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");

        byte[] pssSigned = await XadesSigner.SignAsync(
            SampleXml,
            creds,
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineB,
                Packaging = XadesPackaging.Enveloped,
                SignatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha256,
                SigningTimeUtc = _pki.BaseTimeUtc,
            });
        XmlAlgorithmSecurityTier? auditedTier = null;
        XadesVerificationResult pssResult = XadesVerifier.Verify(
            pssSigned,
            pssTrust,
            new XadesVerificationOptions
            {
                EvaluationTimeUtc = _pki.BaseTimeUtc,
                AuditCallback = e => auditedTier = e.SecurityTier,
            });
        pssResult.IsValid.ShouldBeTrue();
        pssResult.SignatureAlgorithm.ShouldBe(XmlSignatureAlgorithm.RsaPssSha256);
        auditedTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
    }

    [Test]
    public async Task Issue1571_XadesVerifier_And_Signer_CustomProviderHardening()
    {
        const string customUri = "urn:example:test-custom-sig#1571";
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);

        // 1. IsSignatureLengthValid returning false rejects BEFORE Verify is ever called.
        var lengthRejectingProvider = new TestCustomSignatureProvider(customUri);
        XmlCryptoProviderSet lengthProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(lengthRejectingProvider);

        byte[] signed = await XadesSigner.SignAsync(
            SampleXml,
            creds,
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineB,
                Packaging = XadesPackaging.Enveloped,
                SignatureAlgorithmUri = customUri,
                CryptoProviders = lengthProviders,
                SigningTimeUtc = _pki.BaseTimeUtc,
            });

        lengthRejectingProvider.ForceInvalidVerifyLength = true;
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        XmlSecurityException lenEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(
                signed,
                signerTrust,
                new XadesVerificationOptions
                {
                    AllowedSignatureAlgorithmUris = [customUri],
                    CryptoProviders = lengthProviders,
                    EvaluationTimeUtc = _pki.BaseTimeUtc,
                }));
        lenEx.FailureCode.ShouldBe("CXML_XADES_SIGNATURE_INVALID");
        lengthRejectingProvider.VerifyCallCount.ShouldBe(0);

        // 2. CryptographicException on candidate 1 is caught safely and candidate 2 succeeds (or fails closed with CXML_XADES_SIGNATURE_INVALID if none match).
        var throwingOnFirstProvider = new TestCustomSignatureProvider(customUri) { ThrowCryptoOnCert = _pki.OtherRsaCert };
        XmlCryptoProviderSet throwProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(throwingOnFirstProvider);
        var twoCandidateTrust = new PinnedCertificateTrustPolicy([_pki.OtherRsaCert, _pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);

        // Remove KeyInfo so both pinned candidates are tried in order: OtherRsaCert (throws CryptographicException) -> SignerRsaCert (succeeds).
        string signedXmlText = Encoding.UTF8.GetString(signed);
        int kiStart = signedXmlText.IndexOf("<KeyInfo>", StringComparison.Ordinal);
        int kiEnd = signedXmlText.IndexOf("</KeyInfo>", StringComparison.Ordinal) + "</KeyInfo>".Length;
        byte[] signedWithoutKeyInfo = Encoding.UTF8.GetBytes(signedXmlText.Remove(kiStart, kiEnd - kiStart));

        XadesVerificationResult recovered = XadesVerifier.Verify(
            signedWithoutKeyInfo,
            twoCandidateTrust,
            new XadesVerificationOptions
            {
                AllowedSignatureAlgorithmUris = [customUri],
                CryptoProviders = throwProviders,
                EvaluationTimeUtc = _pki.BaseTimeUtc,
            });
        recovered.IsValid.ShouldBeTrue();
        throwingOnFirstProvider.VerifyCallCount.ShouldBe(2);

        // Only throwing candidate -> fails closed with CXML_XADES_SIGNATURE_INVALID (never leaks CryptographicException).
        var onlyThrowingTrust = new PinnedCertificateTrustPolicy([_pki.OtherRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(
                signedWithoutKeyInfo,
                onlyThrowingTrust,
                new XadesVerificationOptions
                {
                    AllowedSignatureAlgorithmUris = [customUri],
                    CryptoProviders = throwProviders,
                    EvaluationTimeUtc = _pki.BaseTimeUtc,
                })).FailureCode.ShouldBe("CXML_XADES_SIGNATURE_INVALID");

        // 3. SignatureMethod child parameters gated by AllowsSignatureMethodParameters.
        byte[] ctxBytes = "xades-context-1571"u8.ToArray();
        string sigMethodTag = $"<SignatureMethod Algorithm=\"{customUri}\"/>";
        signedXmlText.ShouldContain(sigMethodTag, Shouldly.Case.Sensitive);
        string sigMethodWithCtx =
            $"<SignatureMethod Algorithm=\"{customUri}\">" +
            $"<dsig-more:SignatureContext xmlns:dsig-more=\"http://www.w3.org/2026/08/xmldsig-more#\">{Convert.ToBase64String(ctxBytes)}</dsig-more:SignatureContext>" +
            "</SignatureMethod>";
        byte[] xmlWithCtx = Encoding.UTF8.GetBytes(signedXmlText.Replace(sigMethodTag, sigMethodWithCtx, StringComparison.Ordinal));

        var disallowParamsProvider = new TestCustomSignatureProvider(customUri) { AllowParams = false };
        XmlCryptoProviderSet disallowProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(disallowParamsProvider);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(
                xmlWithCtx,
                signerTrust,
                new XadesVerificationOptions
                {
                    AllowedSignatureAlgorithmUris = [customUri],
                    CryptoProviders = disallowProviders,
                    EvaluationTimeUtc = _pki.BaseTimeUtc,
                })).FailureCode.ShouldBe("CXML_XADES_UNEXPECTED_SIG_PARAMS");

        var allowParamsProvider = new TestCustomSignatureProvider(customUri) { AllowParams = true };
        XmlCryptoProviderSet allowProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(allowParamsProvider);
        // Verify fails signature check only because SignedInfo changed, AFTER forwarding decoded SignatureContext!
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(
                xmlWithCtx,
                signerTrust,
                new XadesVerificationOptions
                {
                    AllowedSignatureAlgorithmUris = [customUri],
                    CryptoProviders = allowProviders,
                    EvaluationTimeUtc = _pki.BaseTimeUtc,
                })).FailureCode.ShouldBe("CXML_XADES_SIGNATURE_INVALID");
        allowParamsProvider.LastReceivedParams.ShouldNotBeNull();
        allowParamsProvider.LastReceivedParams!.ContextBytes.ToArray().ShouldBe(ctxBytes);

        // Unknown child element under SignatureMethod rejected even when AllowsSignatureMethodParameters == true.
        string sigMethodWithUnknown = $"<SignatureMethod Algorithm=\"{customUri}\"><UnknownParam xmlns=\"urn:evil\"/></SignatureMethod>";
        byte[] xmlWithUnknown = Encoding.UTF8.GetBytes(signedXmlText.Replace(sigMethodTag, sigMethodWithUnknown, StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(
                xmlWithUnknown,
                signerTrust,
                new XadesVerificationOptions
                {
                    AllowedSignatureAlgorithmUris = [customUri],
                    CryptoProviders = allowProviders,
                    EvaluationTimeUtc = _pki.BaseTimeUtc,
                })).FailureCode.ShouldBe("CXML_XADES_UNEXPECTED_SIG_PARAMS");

        // Built-in RSA-SHA256 rejects any child element under ds:SignatureMethod.
        byte[] builtInSigned = await XadesSigner.SignAsync(
            SampleXml,
            creds,
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineB,
                Packaging = XadesPackaging.Enveloped,
                SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
                SigningTimeUtc = _pki.BaseTimeUtc,
            });
        string builtInXml = Encoding.UTF8.GetString(builtInSigned);
        string builtInSigTag = $"<SignatureMethod Algorithm=\"{XmlSecurityAlgorithmUris.RsaSha256}\"/>";
        builtInXml.ShouldContain(builtInSigTag, Shouldly.Case.Sensitive);
        byte[] builtInWithParam = Encoding.UTF8.GetBytes(builtInXml.Replace(
            builtInSigTag,
            $"<SignatureMethod Algorithm=\"{XmlSecurityAlgorithmUris.RsaSha256}\"><HMACOutputLength>128</HMACOutputLength></SignatureMethod>",
            StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(builtInWithParam, signerTrust, new XadesVerificationOptions { EvaluationTimeUtc = _pki.BaseTimeUtc }))
            .FailureCode.ShouldBe("CXML_XADES_UNEXPECTED_SIG_PARAMS");

        // 4. XadesSigner wraps CryptographicException from custom provider and rejects invalid returned signature length.
        var signThrowingProvider = new TestCustomSignatureProvider(customUri) { ThrowCryptoOnSign = true };
        XmlCryptoProviderSet signThrowProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(signThrowingProvider);
        XmlSecurityException signThrowEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XadesSigner.SignAsync(
                SampleXml,
                creds,
                new XadesSigningOptions
                {
                    Level = XadesLevel.BaselineB,
                    Packaging = XadesPackaging.Enveloped,
                    SignatureAlgorithmUri = customUri,
                    CryptoProviders = signThrowProviders,
                    SigningTimeUtc = _pki.BaseTimeUtc,
                }));
        signThrowEx.FailureCode.ShouldBe("CXML_XADES_SIGN_FAILED");

        var badSignLenProvider = new TestCustomSignatureProvider(customUri) { ReturnShortSignature = true };
        XmlCryptoProviderSet badSignLenProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(badSignLenProvider);
        XmlSecurityException badLenEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XadesSigner.SignAsync(
                SampleXml,
                creds,
                new XadesSigningOptions
                {
                    Level = XadesLevel.BaselineB,
                    Packaging = XadesPackaging.Enveloped,
                    SignatureAlgorithmUri = customUri,
                    CryptoProviders = badSignLenProviders,
                    SigningTimeUtc = _pki.BaseTimeUtc,
                }));
        badLenEx.FailureCode.ShouldBe("CXML_XADES_SIGN_FAILED");
    }

    private sealed class TestCustomSignatureProvider(string algorithmUri) : IXmlSignatureAlgorithmProvider
    {
        private readonly XmlAlgorithmUri[] _supported = [new(algorithmUri, XmlAlgorithmSecurityTier.ClassicalStrong, XmlCryptoLifecycleStage.Active)];

        public bool ForceInvalidVerifyLength { get; set; }
        public X509Certificate2? ThrowCryptoOnCert { get; init; }
        public bool AllowParams { get; init; }
        public bool ThrowCryptoOnSign { get; init; }
        public bool ReturnShortSignature { get; init; }
        public int VerifyCallCount { get; private set; }
        public XmlSignatureMethodParameters? LastReceivedParams { get; private set; }

        public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms => _supported;
        public bool Supports(string uri) => string.Equals(uri, algorithmUri, StringComparison.Ordinal);
        public bool IsSupportedOnCurrentPlatform(string uri) => Supports(uri);
        public bool AllowsSignatureMethodParameters(string uri) => Supports(uri) && AllowParams;

        public bool IsSignatureLengthValid(string uri, int signatureByteLength, XmlKeyConstraintPolicy keyConstraints) =>
            Supports(uri) && !ForceInvalidVerifyLength && signatureByteLength == 256;

        public void ValidateSigningKey(string uri, XmlSigningCredentials credentials, XmlKeyConstraintPolicy keyConstraints)
        {
            _ = uri;
            _ = credentials;
            _ = keyConstraints;
        }

        public XmlTrustDecision ValidateVerificationKey(string uri, X509Certificate2 certificate, XmlKeyConstraintPolicy keyConstraints)
        {
            _ = uri;
            _ = keyConstraints;
            return XmlTrustDecision.Trusted(new XmlVerifiedSigner(
                certificate.Subject,
                certificate.GetCertHashString(HashAlgorithmName.SHA256),
                new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero),
                new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero)));
        }

        public byte[] Sign(ReadOnlySpan<byte> canonicalSignedInfo, string uri, XmlSigningCredentials credentials, XmlSignatureMethodParameters? parameters = null)
        {
            _ = uri;
            _ = parameters;
            if (ThrowCryptoOnSign)
                throw new CryptographicException("Simulated custom sign failure.");
            if (ReturnShortSignature)
                return [0x01, 0x02, 0x03];
            return credentials.RsaPrivateKey!.SignData(canonicalSignedInfo, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }

        public bool Verify(ReadOnlySpan<byte> canonicalSignedInfo, ReadOnlySpan<byte> signatureBytes, string uri, X509Certificate2 signerCertificate, XmlSignatureMethodParameters? parameters = null)
        {
            _ = uri;
            VerifyCallCount++;
            LastReceivedParams = parameters;
            if (ThrowCryptoOnCert is not null && signerCertificate.RawDataMemory.Span.SequenceEqual(ThrowCryptoOnCert.RawDataMemory.Span))
                throw new CryptographicException("Simulated candidate crypto failure.");
            using RSA? rsa = signerCertificate.GetRSAPublicKey();
            return rsa is not null && rsa.VerifyData(canonicalSignedInfo, signatureBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
    }

    private enum OcspStatus
    {
        Successful = 0,
    }
}
