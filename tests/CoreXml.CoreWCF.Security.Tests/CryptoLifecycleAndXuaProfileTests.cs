using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.CoreWCF.Security;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Security.Tests;

public sealed class CryptoLifecycleAndXuaProfileTests
{
    private const string CustomSigUri = "urn:stx:xua:custom-sig";
    private const string CustomDigUri = "urn:stx:xua:custom-dig-sha384";

    private static X509Certificate2 CreateRsaCert(string subject, int bits)
    {
        using RSA rsa = RSA.Create(bits);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
    }

    private static X509Certificate2 CreateEcCert(string subject, ECCurve curve, HashAlgorithmName hash)
    {
        using ECDsa ec = ECDsa.Create(curve);
        var req = new CertificateRequest(subject, ec, hash);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
    }

    private static byte[] BuildSignedXuaSoapEnvelope(
        X509Certificate2 cert,
        XmlSignatureProfile profile,
        DateTimeOffset nowUtc,
        string assertionId = "_xua_1")
    {
        string nb = nowUtc.AddMinutes(-1).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        string na = nowUtc.AddMinutes(5).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        string assertion =
            $"<saml:Assertion xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\" ID=\"{assertionId}\" IssueInstant=\"{nb}\" Version=\"2.0\">" +
            "<saml:Issuer>https://issuer.example.invalid/xua</saml:Issuer>" +
            "<saml:Subject><saml:NameID>dr.jane@example.invalid</saml:NameID>" +
            "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"/></saml:Subject>" +
            $"<saml:Conditions NotBefore=\"{nb}\" NotOnOrAfter=\"{na}\"><saml:AudienceRestriction><saml:Audience>https://service.example.invalid/xua</saml:Audience></saml:AudienceRestriction></saml:Conditions>" +
            $"<saml:AuthnStatement AuthnInstant=\"{nb}\"><saml:AuthnContext><saml:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport</saml:AuthnContextClassRef></saml:AuthnContext></saml:AuthnStatement>" +
            "</saml:Assertion>";
        string envelope =
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\">" +
            "<s:Header><wsse:Security s:mustUnderstand=\"1\">" + assertion + "</wsse:Security></s:Header>" +
            "<s:Body><Ping/></s:Body></s:Envelope>";
        XmlTargetSelector target = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion"),
            XmlIdAttributeRule.SamlId,
            [
                new XmlExpandedName("Envelope", "http://www.w3.org/2003/05/soap-envelope"),
                new XmlExpandedName("Header", "http://www.w3.org/2003/05/soap-envelope"),
                new XmlExpandedName("Security", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"),
            ]);
        using ECDsa? ecPub = cert.GetECDsaPublicKey();
        XmlSigningOptions signOptions = ecPub is not null
            ? new XmlSigningOptions { Profile = profile, SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha384, DigestAlgorithm = XmlDigestAlgorithm.Sha384 }
            : new XmlSigningOptions { Profile = profile };
        return XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(envelope),
            target,
            XmlSigningCredentials.FromCertificate(cert),
            signOptions);
    }

    [Test]
    public async Task WsSecurity_and_Attachment_StrictClassical_roundtrip_with_KeyMaterialResolver()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 signer = CreateRsaCert("CN=wssec-strict-signer", 3072);
        using X509Certificate2 recipient = CreateRsaCert("CN=wssec-strict-recipient", 3072);
        using X509Certificate2 weakRsa2048 = CreateRsaCert("CN=wssec-weak-2048", 2048);

        byte[] soap = Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<s:Header><a:Action>urn:example:echo</a:Action><a:To>https://svc.example.invalid/echo</a:To><a:MessageID>urn:uuid:11111111-1111-1111-1111-111111111111</a:MessageID></s:Header>" +
            "<s:Body><Echo>strict</Echo></s:Body></s:Envelope>");

        byte[] protectedMsg = await WsSecuritySoapProtector.ProtectAsync(soap, new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyStrictClassicalV1,
            SigningCredentials = XmlSigningCredentials.FromCertificate(signer),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(recipient, "rec-strict"),
            TimeProvider = new FixedClock(now),
        });

        using (ValidatedSoapEnvelope validated = await WsSecuritySoapProtector.ValidateAsync(protectedMsg, new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyStrictClassicalV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([signer], new FixedClock(now)),
            KeyMaterialResolver = StaticKeyMaterialResolver.FromCertificate(recipient, "rec-strict"),
            TimeProvider = new FixedClock(now),
        }))
        {
            validated.Context.WasEncrypted.ShouldBeTrue();
            validated.Context.VerifiedAction.ShouldBe("urn:example:echo");
        }

        // Weak RSA-2048 rejected by StrictClassical WS-Security profile
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () => await WsSecuritySoapProtector.ProtectAsync(soap, new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampStrictClassicalV1,
            SigningCredentials = XmlSigningCredentials.FromCertificate(weakRsa2048),
            TimeProvider = new FixedClock(now),
        }));

        // Attachment strict classical sign-then-encrypt with KeyMaterialResolver
        byte[] attPayload = Encoding.UTF8.GetBytes("<Doc>attachment</Doc>");
        using var outStream = new MemoryStream();
        string contentType = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
            soap,
            [new SoapAttachmentInput { ContentId = "att-1@example.invalid", ContentType = "application/xml", PayloadBytes = attPayload }],
            outStream,
            new SoapAttachmentProtectionOptions
            {
                Profile = SoapAttachmentSecurityProfile.SwaContentOnlySignThenEncryptStrictClassicalV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(signer),
                EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(recipient, "att-rec"),
                TimeProvider = new FixedClock(now),
            });
        outStream.Position = 0;
        using ValidatedSoapAttachmentPackage pkg = await SoapAttachmentProcessor.ValidateMultipartAsync(
            outStream,
            contentType,
            new SoapAttachmentValidationOptions
            {
                Profile = SoapAttachmentSecurityProfile.SwaContentOnlySignThenEncryptStrictClassicalV1,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([signer], new FixedClock(now)),
                KeyMaterialResolver = StaticKeyMaterialResolver.FromCertificate(recipient, "att-rec"),
                TimeProvider = new FixedClock(now),
            });
        pkg.Attachments.ShouldHaveSingleItem();
        pkg.Attachments[0].ToArray().ShouldBe(attPayload);
        WsSecuritySoapProfile.WsSecuritySignatureStrictClassicalV1.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.ClassicalStrong);
        WsSecuritySoapProfile.WsSecuritySignatureStrictClassicalV1.LifecycleStage.ShouldBe(XmlCryptoLifecycleStage.Active);
        SoapAttachmentSecurityProfile.AttachmentSignatureStrictClassicalV1.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.ClassicalStrong);
        SoapAttachmentSecurityProfile.AttachmentSignatureStrictClassicalV1.LifecycleStage.ShouldBe(XmlCryptoLifecycleStage.Active);
    }

    [Test]
    public void XuaSamlAssertionValidator_enforces_SignatureProfile_custom_provider_and_DualVerify_fail_closed()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using X509Certificate2 rsa3072 = CreateRsaCert("CN=xua-3072", 3072);
        using X509Certificate2 p384 = CreateEcCert("CN=xua-p384", ECCurve.NamedCurves.nistP384, HashAlgorithmName.SHA384);
        using X509Certificate2 rsa2048 = CreateRsaCert("CN=xua-2048", 2048);

        // Invalid SignatureProfile (not SamlId) rejected
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([rsa3072], clock),
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            SignatureProfile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1,
            TimeProvider = clock,
        }));

        // StrictClassical RSA-3072 succeeds in SingleVerify
        byte[] signedStrictRsa = BuildSignedXuaSoapEnvelope(rsa3072, XmlSignatureProfile.Saml2EnvelopedStrictClassicalV1, now, "_xua_rsa3072");
        var strictValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([rsa3072, rsa2048], clock),
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            SignatureProfile = XmlSignatureProfile.Saml2EnvelopedStrictClassicalV1,
            VerificationMode = XuaVerificationMode.SingleVerify,
            TimeProvider = clock,
        });
        AuthenticatedXuaContext ctxRsa = strictValidator.Validate(signedStrictRsa);
        ctxRsa.AssertionId.ShouldBe("_xua_rsa3072");

        // StrictClassical P-384 succeeds in SingleVerify
        byte[] signedP384 = BuildSignedXuaSoapEnvelope(p384, XmlSignatureProfile.Saml2EnvelopedStrictClassicalV1, now, "_xua_p384");
        var ecValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([p384], clock),
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            SignatureProfile = XmlSignatureProfile.Saml2EnvelopedStrictClassicalV1,
            VerificationMode = XuaVerificationMode.SingleVerify,
            TimeProvider = clock,
        });
        ecValidator.Validate(signedP384).AssertionId.ShouldBe("_xua_p384");

        // Custom provider succeeds in SingleVerify and fails closed with CXML_XUA_DUAL_VERIFY_UNSUPPORTED_ALG in DualVerify
        XmlCryptoProviderSet customProviders = XmlCryptoProviderSet.Empty
            .WithSignatureProvider(new XuaAliasSigProvider())
            .WithDigestProvider(new XuaAliasDigestProvider());
        XmlSignatureProfile customSamlProfile = XmlSignatureProfile.Saml2EnvelopedStrictClassicalV1.WithCryptoProviders(
            customProviders,
            allowedSignatureAlgorithmUris: [CustomSigUri],
            allowedDigestAlgorithmUris: [CustomDigUri]);

        byte[] signedCustom = BuildSignedXuaSoapEnvelope(rsa3072, customSamlProfile, now, "_xua_custom");
        var customSingle = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([rsa3072], clock),
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            SignatureProfile = customSamlProfile,
            VerificationMode = XuaVerificationMode.SingleVerify,
            TimeProvider = clock,
        });
        customSingle.Validate(signedCustom).AssertionId.ShouldBe("_xua_custom");

        var customDual = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([rsa3072], clock),
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            SignatureProfile = customSamlProfile,
            VerificationMode = XuaVerificationMode.DualVerify,
            TimeProvider = clock,
        });
        XmlSecurityException dualEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => customDual.Validate(signedCustom));
        dualEx.FailureCode.ShouldBe("CXML_XUA_DUAL_VERIFY_UNSUPPORTED_ALG");
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class XuaAliasSigProvider : IXmlSignatureAlgorithmProvider
    {
        public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; } =
            [new XmlAlgorithmUri(CustomSigUri, XmlAlgorithmSecurityTier.PostQuantum, XmlCryptoLifecycleStage.Active)];
        public bool Supports(string algorithmUri) => string.Equals(algorithmUri, CustomSigUri, StringComparison.Ordinal);
        public bool IsSupportedOnCurrentPlatform(string algorithmUri) => Supports(algorithmUri);
        public bool IsSignatureLengthValid(string algorithmUri, int signatureByteLength, XmlKeyConstraintPolicy keyConstraints) => signatureByteLength >= 384;
        public void ValidateSigningKey(string algorithmUri, XmlSigningCredentials credentials, XmlKeyConstraintPolicy keyConstraints) { }
        public XmlTrustDecision ValidateVerificationKey(string algorithmUri, X509Certificate2 certificate, XmlKeyConstraintPolicy keyConstraints) =>
            XmlTrustDecision.Trusted(new XmlVerifiedSigner(certificate.Subject, certificate.GetCertHashString(HashAlgorithmName.SHA256), new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero), new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero)));
        public byte[] Sign(ReadOnlySpan<byte> canonicalSignedInfo, string algorithmUri, XmlSigningCredentials credentials, XmlSignatureMethodParameters? parameters = null)
        {
            RSA? rsa = credentials.RsaPrivateKey ?? credentials.Certificate?.GetRSAPrivateKey();
            bool dispose = credentials.RsaPrivateKey is null;
            rsa.ShouldNotBeNull();
            try { return rsa!.SignData(canonicalSignedInfo, HashAlgorithmName.SHA384, RSASignaturePadding.Pss); }
            finally { if (dispose) rsa!.Dispose(); }
        }
        public bool Verify(ReadOnlySpan<byte> canonicalSignedInfo, ReadOnlySpan<byte> signatureBytes, string algorithmUri, X509Certificate2 signerCertificate, XmlSignatureMethodParameters? parameters = null)
        {
            using RSA? rsa = signerCertificate.GetRSAPublicKey();
            return rsa is not null && rsa.VerifyData(canonicalSignedInfo, signatureBytes, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        }
    }

    private sealed class XuaAliasDigestProvider : IXmlDigestAlgorithmProvider
    {
        public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; } =
            [new XmlAlgorithmUri(CustomDigUri, XmlAlgorithmSecurityTier.PostQuantum, XmlCryptoLifecycleStage.Active)];
        public bool Supports(string algorithmUri) => string.Equals(algorithmUri, CustomDigUri, StringComparison.Ordinal);
        public int GetDigestByteLength(string algorithmUri) => 48;
        public IncrementalHash CreateIncrementalHash(string algorithmUri) => IncrementalHash.CreateHash(HashAlgorithmName.SHA384);
        public bool TryComputeHash(string algorithmUri, ReadOnlySpan<byte> data, Span<byte> destination, out int bytesWritten) =>
            SHA384.TryHashData(data, destination, out bytesWritten);
    }
}
