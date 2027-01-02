using System.Formats.Asn1;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using CoreXml.CoreWCF.Security;
using StxXmlEnc = CoreXml.Cryptography.XmlEncryption;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Legacy.Tests;

public sealed class LegacyCryptographyTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

    private static X509Certificate2 CreateRsaCert(string subject, int bits = 2048)
    {
        using RSA rsa = RSA.Create(bits);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        return req.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(30));
    }

    private static X509Certificate2 CreateP256Cert(string subject)
    {
        using ECDsa ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(subject, ec, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        return req.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(30));
    }

    private static byte[] BuildXuaEnvelope(X509Certificate2 cert, XmlSignatureProfile profile, string assertionId, XmlDigestAlgorithm? digest = null, string? sigUri = null, string? digUri = null)
    {
        string nb = BaseTime.AddMinutes(-1).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        string na = BaseTime.AddMinutes(5).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        string assertion =
            $"<saml:Assertion xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\" ID=\"{assertionId}\" IssueInstant=\"{nb}\" Version=\"2.0\">" +
            "<saml:Issuer>https://issuer.example.invalid/xua</saml:Issuer>" +
            "<saml:Subject><saml:NameID>dr.legacy@example.invalid</saml:NameID>" +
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
        XmlSigningOptions opts = new()
        {
            Profile = profile,
            SignatureAlgorithmUri = sigUri,
            DigestAlgorithmUri = digUri,
        };
        if (digest is { } d && digUri is null)
        {
            opts = new XmlSigningOptions
            {
                Profile = profile,
                SignatureAlgorithmUri = sigUri,
                DigestAlgorithm = d,
            };
        }
        return XmlEnvelopedSignature.Sign(Encoding.UTF8.GetBytes(envelope), target, XmlSigningCredentials.FromCertificate(cert), opts);
    }

    [Test]
    public void ArchitectureGuard_CoreAndCoreWcf_HaveZeroLegacyOrSignedXmlReferences_And_FailClosed()
    {
        Assembly coreAsm = typeof(XmlEnvelopedSignature).Assembly;
        Assembly coreWcfSecAsm = typeof(XuaSamlAssertionValidator).Assembly;
        Assembly legacyAsm = typeof(XmlLegacyProfiles).Assembly;

        coreAsm.GetReferencedAssemblies().Any(r => string.Equals(r.Name, "CoreXml.Cryptography.Legacy", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        coreWcfSecAsm.GetReferencedAssemblies().Any(r => string.Equals(r.Name, "CoreXml.Cryptography.Legacy", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        legacyAsm.GetReferencedAssemblies().Any(r => string.Equals(r.Name, "System.Security.Cryptography.Xml", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();

        // Even with Legacy loaded in-process, core profiles MUST fail closed on every legacy URI.
        XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1.IsSignatureAlgorithmUriAllowed(XmlLegacyAlgorithmUris.RsaSha1).ShouldBeFalse();
        XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1.IsDigestAlgorithmUriAllowed(XmlLegacyAlgorithmUris.Sha1).ShouldBeFalse();
        XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1.IsContentEncryptionAlgorithmUriAllowed(XmlLegacyAlgorithmUris.Aes256Cbc).ShouldBeFalse();
        XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1.IsKeyManagementAlgorithmUriAllowed(XmlLegacyAlgorithmUris.Rsa15).ShouldBeFalse();
        XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1.IsKeyManagementAlgorithmUriAllowed(XmlLegacyAlgorithmUris.RsaOaepMgf1p).ShouldBeFalse();
    }

    [Test]
    public void Carequality_And_Tefca_Directional_Rules_Xua_And_Xsw_Defense()
    {
        using X509Certificate2 cert = CreateRsaCert("CN=cq-tefca.example.invalid", 2048);
        var clock = new FixedClock(BaseTime);
        var trust = new PinnedCertificateTrustPolicy([cert], clock);

        // Carequality outbound emits RSA-SHA1 + SHA-1
        byte[] sha1Xua = BuildXuaEnvelope(cert, XmlLegacyProfiles.CarequalitySamlOutbound, "_cq_sha1");
        string sha1Text = Encoding.UTF8.GetString(sha1Xua);
        sha1Text.ShouldContain(XmlLegacyAlgorithmUris.RsaSha1,Shouldly.Case.Sensitive);
        sha1Text.ShouldContain(XmlLegacyAlgorithmUris.Sha1,Shouldly.Case.Sensitive);

        // TEFCA outbound emits RSA-SHA256 + SHA-256
        byte[] sha256Xua = BuildXuaEnvelope(cert, XmlLegacyProfiles.TefcaSamlOutbound, "_tf_sha256");
        Encoding.UTF8.GetString(sha256Xua).ShouldContain(XmlSecurityAlgorithmUris.RsaSha256,Shouldly.Case.Sensitive);

        // Carequality inbound accepts BOTH SHA-1 and SHA-256 message-selected
        var cqValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = trust,
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            SignatureProfile = XmlLegacyProfiles.CarequalitySamlInbound,
            VerificationMode = XuaVerificationMode.SingleVerify,
            TimeProvider = clock,
        });
        cqValidator.Validate(sha1Xua).AssertionId.ShouldBe("_cq_sha1");
        cqValidator.Validate(sha256Xua).AssertionId.ShouldBe("_tf_sha256");

        // TEFCA inbound accepts BOTH SHA-1 and SHA-256; TEFCA outbound rejects SHA-1
        var tefcaInValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = trust,
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            SignatureProfile = XmlLegacyProfiles.TefcaSamlInbound,
            VerificationMode = XuaVerificationMode.SingleVerify,
            TimeProvider = clock,
        });
        tefcaInValidator.Validate(sha1Xua).AssertionId.ShouldBe("_cq_sha1");

        var tefcaOutValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = trust,
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            SignatureProfile = XmlLegacyProfiles.TefcaSamlOutbound,
            VerificationMode = XuaVerificationMode.SingleVerify,
            TimeProvider = clock,
        });
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => tefcaOutValidator.Validate(sha1Xua));

        // Verify SecurityTier == LegacyCompat on verified SHA-1 selection
        var selTarget = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion"),
            XmlIdAttributeRule.SamlId,
            [
                new XmlExpandedName("Envelope", "http://www.w3.org/2003/05/soap-envelope"),
                new XmlExpandedName("Header", "http://www.w3.org/2003/05/soap-envelope"),
                new XmlExpandedName("Security", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"),
            ]);
        using (VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(
            sha1Xua, selTarget, trust, new XmlVerificationOptions { Profile = XmlLegacyProfiles.CarequalitySamlInbound }))
        {
            ver.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
            ver.AlgorithmUri.ShouldBe(XmlLegacyAlgorithmUris.RsaSha1);
        }

        // XSW attack (duplicate assertion with same ID) MUST still fail under legacy profile
        string xswText = sha1Text.Replace("</wsse:Security>", "<saml:Assertion xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\" ID=\"_cq_sha1\"><saml:Issuer>evil</saml:Issuer></saml:Assertion></wsse:Security>", StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => cqValidator.Validate(Encoding.UTF8.GetBytes(xswText)));

        // Carequality WS-Security Basic256 & TEFCA Basic256Sha256 profile invariants
        XmlLegacyProfiles.CarequalityWsSecurityBasic256.OutboundSignatureAlgorithmUri.ShouldBe(XmlLegacyAlgorithmUris.RsaSha1);
        XmlLegacyProfiles.TefcaWsSecurityBasic256Sha256.OutboundSignatureAlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaSha256);
    }

    [Test]
    public void LegacyCbc_Iso10126_And_Rsa15_OaepMgf1p_Padding_Tamper_And_UniformErrors()
    {
        byte[] key = new byte[32];
        RandomNumberGenerator.Fill(key);
        byte[] plaintext = Encoding.UTF8.GetBytes("Carequality PHI payload exact length check!");

        byte[] ct = XmlLegacyCbcEncryptionProvider.Aes256Only.Encrypt(plaintext, key, XmlLegacyAlgorithmUris.Aes256Cbc);
        ct.Length.ShouldBe(16 + ((plaintext.Length / 16) + 1) * 16);
        byte[] outBuf = new byte[ct.Length];
        int decLen = XmlLegacyCbcEncryptionProvider.Aes256Only.Decrypt(ct, key, XmlLegacyAlgorithmUris.Aes256Cbc, outBuf);
        outBuf[..decLen].ShouldBe(plaintext);

        // Truncated ciphertext -> uniform CXML_SEC_DECRYPTION_FAILED
        XmlSecurityException truncEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlLegacyCbcEncryptionProvider.Aes256Only.Decrypt(ct.AsSpan(0, 16), key, XmlLegacyAlgorithmUris.Aes256Cbc, outBuf));
        truncEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");

        // Malformed ISO 10126 pad byte (0 and 17) encrypted directly via BCL Aes -> uniform CXML_SEC_DECRYPTION_FAILED
        foreach (byte badPad in new byte[] { 0, 17, 255 })
        {
            byte[] forged = new byte[32];
            byte[] plainBlock = new byte[16];
            plainBlock[15] = badPad;
            using var aes = Aes.Create();
            aes.Key = key;
            aes.EncryptCbc(plainBlock, forged.AsSpan(0, 16), forged.AsSpan(16, 16), PaddingMode.None);
            XmlSecurityException padEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlLegacyCbcEncryptionProvider.Aes256Only.Decrypt(forged, key, XmlLegacyAlgorithmUris.Aes256Cbc, outBuf));
            padEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
        }

        // Outer signature policy helper
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlLegacyEncryptionPolicy.EnsureOuterSignatureIfUnauthenticated(XmlLegacyAlgorithmUris.Aes256Cbc, hasVerifiedOuterSignature: false));
        XmlLegacyEncryptionPolicy.EnsureOuterSignatureIfUnauthenticated(XmlLegacyAlgorithmUris.Aes256Cbc, hasVerifiedOuterSignature: true);

        // XML Encryption 1.0 roundtrip (RSA-1.5 and RSA-OAEP-MGF1P) + wrong key uniform failure
        using X509Certificate2 recCert = CreateRsaCert("CN=rec-leg.example.invalid", 2048);
        using X509Certificate2 wrongCert = CreateRsaCert("CN=wrong-leg.example.invalid", 2048);
        byte[] xml = "<Doc xmlns=\"urn:leg\"><Secret>sensitive-phi</Secret></Doc>"u8.ToArray();
        var secretSel = XmlTargetSelector.ForElement(new XmlExpandedName("Secret", "urn:leg"), [new XmlExpandedName("Doc", "urn:leg")]);
        var encDataSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace), [new XmlExpandedName("Doc", "urn:leg")]);

        foreach (string kmUri in new[] { XmlLegacyAlgorithmUris.Rsa15, XmlLegacyAlgorithmUris.RsaOaepMgf1p })
        {
            byte[] encrypted = StxXmlEnc.Encrypt(
                xml,
                secretSel,
                XmlEncryptionMode.Element,
                XmlEncryptionRecipient.FromCertificate(recCert, "leg-k1"),
                new XmlEncryptionOptions
                {
                    Profile = XmlLegacyProfiles.CarequalityAes256CbcRsa15Encryption,
                    KeyManagementAlgorithmUri = kmUri,
                });

            using (DecryptedXmlResult dec = StxXmlEnc.Decrypt(
                encrypted,
                encDataSel,
                StaticKeyMaterialResolver.FromCertificate(recCert, "leg-k1"),
                new XmlDecryptionOptions { Profile = XmlLegacyProfiles.CarequalityAes256CbcRsa15Encryption }))
            {
                dec.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
                Encoding.UTF8.GetString(dec.ToDecryptedUtf8Bytes()).ShouldContain("sensitive-phi",Shouldly.Case.Sensitive);
            }

            XmlSecurityException wrongKeyEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => StxXmlEnc.Decrypt(
                encrypted,
                encDataSel,
                StaticKeyMaterialResolver.FromCertificate(wrongCert, "leg-k1"),
                new XmlDecryptionOptions { Profile = XmlLegacyProfiles.CarequalityAes256CbcRsa15Encryption }));
            wrongKeyEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
        }
    }

    [Test]
    public void Stage2_Classical_Mirrors_RoundTrip()
    {
        var clock = new FixedClock(BaseTime);
        using X509Certificate2 rsa2048 = CreateRsaCert("CN=s2-rsa2048.example.invalid", 2048);
        using X509Certificate2 p256 = CreateP256Cert("CN=s2-p256.example.invalid");
        byte[] xml = "<Doc xmlns=\"urn:s2\" Id=\"m1\"><Secret>stage2</Secret></Doc>"u8.ToArray();
        var docTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:s2"), XmlIdAttributeRule.Id);

        byte[] signedRsa = XmlEnvelopedSignature.Sign(
            xml, docTarget, XmlSigningCredentials.FromCertificate(rsa2048),
            new XmlSigningOptions { Profile = XmlLegacyProfiles.Stage2ClassicalMirrorSignature, SignatureAlgorithmUri = XmlLegacyAlgorithmUris.Stage2RsaSha256 });
        using (VerifiedXmlSelection v1 = XmlEnvelopedSignature.Verify(
            signedRsa, docTarget, new PinnedCertificateTrustPolicy([rsa2048], clock),
            new XmlVerificationOptions { Profile = XmlLegacyProfiles.Stage2ClassicalMirrorSignature }))
        {
            v1.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
        }

        byte[] signedEc = XmlEnvelopedSignature.Sign(
            xml, docTarget, XmlSigningCredentials.FromCertificate(p256),
            new XmlSigningOptions { Profile = XmlLegacyProfiles.Stage2ClassicalMirrorSignature, SignatureAlgorithmUri = XmlLegacyAlgorithmUris.Stage2EcdsaSha256 });
        using (VerifiedXmlSelection v2 = XmlEnvelopedSignature.Verify(
            signedEc, docTarget, new PinnedCertificateTrustPolicy([p256], clock),
            new XmlVerificationOptions { Profile = XmlLegacyProfiles.Stage2ClassicalMirrorSignature }))
        {
            v2.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
        }

        var secretSel = XmlTargetSelector.ForElement(new XmlExpandedName("Secret", "urn:s2"), [new XmlExpandedName("Doc", "urn:s2")]);
        var encDataSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace), [new XmlExpandedName("Doc", "urn:s2")]);
        byte[] enc = StxXmlEnc.Encrypt(
            xml, secretSel, XmlEncryptionMode.Element, XmlEncryptionRecipient.FromCertificate(rsa2048, "s2-k1"),
            new XmlEncryptionOptions { Profile = XmlLegacyProfiles.Stage2ClassicalMirrorEncryption });
        using DecryptedXmlResult dec = StxXmlEnc.Decrypt(
            enc, encDataSel, StaticKeyMaterialResolver.FromCertificate(rsa2048, "s2-k1"),
            new XmlDecryptionOptions { Profile = XmlLegacyProfiles.Stage2ClassicalMirrorEncryption });
        dec.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
        Encoding.UTF8.GetString(dec.ToDecryptedUtf8Bytes()).ShouldContain("stage2",Shouldly.Case.Sensitive);

        // Enforce StrictClassical keyConstraints (RSA >= 3072, P-256 disallowed) and key-type mismatch code
        var provider = XmlStage2ClassicalSignatureProvider.Instance;
        provider.IsSignatureLengthValid(XmlLegacyAlgorithmUris.Stage2RsaSha256, 256, XmlKeyConstraintPolicy.StrictClassical).ShouldBeFalse();
        provider.IsSignatureLengthValid(XmlLegacyAlgorithmUris.Stage2RsaSha256, 384, XmlKeyConstraintPolicy.StrictClassical).ShouldBeTrue();
        provider.IsSignatureLengthValid(XmlLegacyAlgorithmUris.Stage2EcdsaSha256, 64, XmlKeyConstraintPolicy.StrictClassical).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            provider.ValidateSigningKey(XmlLegacyAlgorithmUris.Stage2RsaSha256, XmlSigningCredentials.FromCertificate(rsa2048), XmlKeyConstraintPolicy.StrictClassical));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            provider.ValidateSigningKey(XmlLegacyAlgorithmUris.Stage2EcdsaSha256, XmlSigningCredentials.FromCertificate(p256), XmlKeyConstraintPolicy.StrictClassical));
        provider.ValidateVerificationKey(XmlLegacyAlgorithmUris.Stage2RsaSha256, rsa2048, XmlKeyConstraintPolicy.StrictClassical).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_SIZE_TOO_SMALL");
        provider.ValidateVerificationKey(XmlLegacyAlgorithmUris.Stage2RsaSha256, p256, XmlKeyConstraintPolicy.Default).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");
        provider.ValidateVerificationKey(XmlLegacyAlgorithmUris.Stage2EcdsaSha256, p256, XmlKeyConstraintPolicy.StrictClassical).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_CURVE_MISMATCH");

        // Reject non-NIST 256-bit ECDSA curve (e.g. secp256k1 / brainpoolP256r1)
        ECDsa? nonNist = TryCreateNonNist256Curve();
        if (nonNist is not null)
        {
            using (nonNist)
            {
                var req = new CertificateRequest("CN=non-nist.example.invalid", nonNist, HashAlgorithmName.SHA256);
                using X509Certificate2 nonNistCert = req.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(30));
                XmlSigningCredentials creds = XmlSigningCredentials.FromCertificate(nonNistCert);
                ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => provider.ValidateSigningKey(XmlLegacyAlgorithmUris.Stage2EcdsaSha256, creds, XmlKeyConstraintPolicy.Default));
                provider.ValidateVerificationKey(XmlLegacyAlgorithmUris.Stage2EcdsaSha256, nonNistCert, XmlKeyConstraintPolicy.Default).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_CURVE_MISMATCH");
                ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => provider.Sign("abc"u8, XmlLegacyAlgorithmUris.Stage2EcdsaSha256, creds));
                provider.Verify("abc"u8, new byte[64], XmlLegacyAlgorithmUris.Stage2EcdsaSha256, nonNistCert).ShouldBeFalse();
            }
        }
    }

    [Test]
    public void Legacy_KeyManagement_Disposal_Bounds_ParameterValidation_And_PaddingEdgeCases()
    {
        // 1. Owned RSA private key disposed on both normal return and fault path
        byte[] cek = new byte[32];
        RandomNumberGenerator.Fill(cek);
        var ctx = new XmlKeyManagementContext(XmlKeyConstraintPolicy.Default, 32, XmlLegacyAlgorithmUris.Aes256Cbc);
        RSA ownedRsaOk = RSA.Create(2048);
        byte[] wrappedOk = ownedRsaOk.Encrypt(cek, RSAEncryptionPadding.Pkcs1);
        byte[] dest = new byte[32];
        string keyId = XmlLegacyKeyManagementProvider.Default.UnwrapKey(
            new XmlEncryptedKeyWireData(XmlLegacyAlgorithmUris.Rsa15) { WrappedKeyBytes = wrappedOk },
            XmlEncryptedKeyHint.Empty,
            new FixedKeyResolver("owned-rsa-ok", ownedRsaOk, ownsKey: true),
            dest,
            ctx);
        keyId.ShouldBe("owned-rsa-ok");
        dest.ShouldBe(cek);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => ownedRsaOk.ExportParameters(includePrivateParameters: false));

        RSA ownedRsaFail = RSA.Create(2048);
        XmlSecurityException failEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlLegacyKeyManagementProvider.Default.UnwrapKey(
            new XmlEncryptedKeyWireData(XmlLegacyAlgorithmUris.Rsa15) { WrappedKeyBytes = new byte[256] },
            XmlEncryptedKeyHint.Empty,
            new FixedKeyResolver("owned-rsa-fail", ownedRsaFail, ownsKey: true),
            dest,
            ctx));
        failEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => ownedRsaFail.ExportParameters(includePrivateParameters: false));

        // 2. Owned X509Certificate2 disposed on both normal and fault (no private key) paths
        X509Certificate2 ownedCertOk = CreateRsaCert("CN=owned-cert-ok.example.invalid", 2048);
        using (RSA pub = ownedCertOk.GetRSAPublicKey()!)
        {
            byte[] wrappedCert = pub.Encrypt(cek, RSAEncryptionPadding.OaepSHA1);
            XmlLegacyKeyManagementProvider.Default.UnwrapKey(
                new XmlEncryptedKeyWireData(XmlLegacyAlgorithmUris.RsaOaepMgf1p)
                {
                    WrappedKeyBytes = wrappedCert,
                    OaepDigestMethodUri = XmlLegacyAlgorithmUris.Sha1,
                },
                XmlEncryptedKeyHint.Empty,
                new FixedKeyResolver("owned-cert-ok", ownedCertOk, ownsKey: true),
                dest,
                ctx);
        }
        ownedCertOk.Handle.ShouldBe(nint.Zero);

        using (X509Certificate2 withPriv = CreateRsaCert("CN=owned-cert-pubonly.example.invalid", 2048))
        {
            X509Certificate2 pubOnlyOwned = X509CertificateLoader.LoadCertificate(withPriv.RawData);
            XmlSecurityException pubOnlyEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlLegacyKeyManagementProvider.Default.UnwrapKey(
                new XmlEncryptedKeyWireData(XmlLegacyAlgorithmUris.Rsa15) { WrappedKeyBytes = new byte[256] },
                XmlEncryptedKeyHint.Empty,
                new FixedKeyResolver("owned-pubonly", pubOnlyOwned, ownsKey: true),
                dest,
                ctx));
            pubOnlyEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
            pubOnlyOwned.Handle.ShouldBe(nint.Zero);
        }

        // 3. Undersized cekDestination returns uniform CXML_SEC_DECRYPTION_FAILED (no ArgumentOutOfRangeException)
        using RSA borrowed = RSA.Create(2048);
        XmlSecurityException shortDestEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlLegacyKeyManagementProvider.Default.UnwrapKey(
            new XmlEncryptedKeyWireData(XmlLegacyAlgorithmUris.Rsa15) { WrappedKeyBytes = new byte[256] },
            XmlEncryptedKeyHint.Empty,
            new FixedKeyResolver("borrowed", borrowed, ownsKey: false),
            new byte[16],
            ctx));
        shortDestEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");

        // 4. Reject stray OaepDigestMethodUri / MgfAlgorithmUri on #rsa-1_5 and #rsa-oaep-mgf1p
        XmlEncryptedKeyWireData[] badWire =
        [
            new(XmlLegacyAlgorithmUris.Rsa15) { WrappedKeyBytes = new byte[256], OaepDigestMethodUri = XmlLegacyAlgorithmUris.Sha1 },
            new(XmlLegacyAlgorithmUris.Rsa15) { WrappedKeyBytes = new byte[256], MgfAlgorithmUri = "http://www.w3.org/2009/xmlenc11#mgf1sha1" },
            new(XmlLegacyAlgorithmUris.RsaOaepMgf1p) { WrappedKeyBytes = new byte[256], OaepDigestMethodUri = XmlSecurityAlgorithmUris.Sha256 },
            new(XmlLegacyAlgorithmUris.RsaOaepMgf1p) { WrappedKeyBytes = new byte[256], MgfAlgorithmUri = "http://www.w3.org/2009/xmlenc11#mgf1sha256" },
        ];
        foreach (XmlEncryptedKeyWireData wire in badWire)
        {
            XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlLegacyKeyManagementProvider.Default.UnwrapKey(
                wire, XmlEncryptedKeyHint.Empty, new FixedKeyResolver("borrowed", borrowed, ownsKey: false), dest, ctx));
            ex.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
        }

        // 5. ISO 10126 bodyLen == 16, padLen == 16 (plainLen == 0 with dest.Length == 0) + dest.Length < plainLen
        byte[] emptyCt = XmlLegacyCbcEncryptionProvider.Aes256Only.Encrypt([], cek, XmlLegacyAlgorithmUris.Aes256Cbc);
        emptyCt.Length.ShouldBe(32);
        XmlLegacyCbcEncryptionProvider.Aes256Only.Decrypt(emptyCt, cek, XmlLegacyAlgorithmUris.Aes256Cbc, []).ShouldBe(0);

        byte[] oneByteCt = XmlLegacyCbcEncryptionProvider.Aes256Only.Encrypt([0x42], cek, XmlLegacyAlgorithmUris.Aes256Cbc);
        XmlSecurityException smallBufEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlLegacyCbcEncryptionProvider.Aes256Only.Decrypt(oneByteCt, cek, XmlLegacyAlgorithmUris.Aes256Cbc, []));
        smallBufEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");

        // 6. WithLegacyRsaSha1 / WithLegacyAesCbcRsa15 preserve non-first outbound URIs
        XmlSignatureProfile customSigBase = new XmlSignatureProfile(
            name: "custom-nonfirst-sig",
            allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256, XmlSignatureAlgorithm.RsaSha384],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256, XmlDigestAlgorithm.Sha384],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            requiredTransforms: [],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: 2048,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: false,
            allowDetachedReferences: false)
            .WithCryptoProviders(
                XmlCryptoProviderSet.Empty,
                allowedSignatureAlgorithmUris: [XmlSecurityAlgorithmUris.RsaSha256, XmlSecurityAlgorithmUris.RsaSha384],
                allowedDigestAlgorithmUris: [XmlSecurityAlgorithmUris.Sha256, XmlSecurityAlgorithmUris.Sha384],
                outboundSignatureAlgorithmUri: XmlSecurityAlgorithmUris.RsaSha384,
                outboundDigestAlgorithmUri: XmlSecurityAlgorithmUris.Sha384);
        XmlSignatureProfile extendedSig = customSigBase.WithLegacyRsaSha1();
        extendedSig.OutboundSignatureAlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaSha384);
        extendedSig.OutboundDigestAlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.Sha384);
        extendedSig.IsSignatureAlgorithmUriAllowed(XmlLegacyAlgorithmUris.RsaSha1).ShouldBeTrue();

        string nonFirstKmUri = XmlSecurityAlgorithmUris.GetUri(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap);
        XmlEncryptionProfile customEncBase = new XmlEncryptionProfile(
            name: "custom-nonfirst-enc",
            allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes128Gcm, XmlContentEncryptionAlgorithm.Aes256Gcm],
            allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256, XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap])
            .WithCryptoProviders(
                XmlCryptoProviderSet.Empty,
                allowedContentEncryptionAlgorithmUris: [XmlSecurityAlgorithmUris.Aes128Gcm, XmlSecurityAlgorithmUris.Aes256Gcm],
                allowedKeyManagementAlgorithmUris: [XmlSecurityAlgorithmUris.GetUri(XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256), nonFirstKmUri],
                outboundContentEncryptionAlgorithmUri: XmlSecurityAlgorithmUris.Aes256Gcm,
                outboundKeyManagementAlgorithmUri: nonFirstKmUri);
        XmlEncryptionProfile extendedEnc = customEncBase.WithLegacyAesCbcRsa15();
        extendedEnc.OutboundContentEncryptionAlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.Aes256Gcm);
        extendedEnc.OutboundKeyManagementAlgorithmUri.ShouldBe(nonFirstKmUri);
        extendedEnc.IsContentEncryptionAlgorithmUriAllowed(XmlLegacyAlgorithmUris.Aes256Cbc).ShouldBeTrue();
        extendedEnc.IsKeyManagementAlgorithmUriAllowed(XmlLegacyAlgorithmUris.Rsa15).ShouldBeTrue();
    }

    private static ECDsa? TryCreateNonNist256Curve()
    {
        foreach (string oid in new[] { "1.3.132.0.10", "1.3.36.3.3.2.8.1.1.7" }) // secp256k1, brainpoolP256r1
        {
            try
            {
                return ECDsa.Create(ECCurve.CreateFromValue(oid));
            }
            catch (CryptographicException)
            {
            }
            catch (PlatformNotSupportedException)
            {
            }
        }
        return null;
    }

    private sealed class FixedKeyResolver(string keyId, object keyHandle, bool ownsKey) : IXmlKeyMaterialResolver
    {
        public bool TryResolveKey(XmlEncryptedKeyHint hint, string algorithmUri, out XmlResolvedKeyMaterial resolvedKey)
        {
            resolvedKey = new XmlResolvedKeyMaterial(keyId, keyHandle, algorithmUri, ownsKey);
            return true;
        }
    }

    [Test]
    public void Bcl_SignedXml_RsaSha1_And_EncryptedXml_Aes256Cbc_CrossInterop()
    {
        var clock = new FixedClock(BaseTime);
        using X509Certificate2 cert = CreateRsaCert("CN=bcl-interop.example.invalid", 2048);
        using RSA rsaPriv = cert.GetRSAPrivateKey()!;

        // 1. BCL SignedXml (RSA-SHA1 + SHA-1) -> CoreXml.Cryptography.Legacy verifies
        var xmlDoc = new System.Xml.XmlDocument { PreserveWhitespace = true };
        xmlDoc.LoadXml("<saml:Assertion xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\" ID=\"_bcl1\">hello-bcl</saml:Assertion>");
        var signedXml = new SignedXml(xmlDoc) { SigningKey = rsaPriv };
        signedXml.SignedInfo!.SignatureMethod = SignedXml.XmlDsigRSASHA1Url;
        signedXml.SignedInfo.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
        var reference = new Reference("#_bcl1") { DigestMethod = SignedXml.XmlDsigSHA1Url };
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigExcC14NTransform());
        signedXml.AddReference(reference);
        signedXml.ComputeSignature();
        xmlDoc.DocumentElement!.AppendChild(xmlDoc.ImportNode(signedXml.GetXml(), deep: true));

        var samlTarget = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion"), XmlIdAttributeRule.SamlId);
        using (VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(
            Encoding.UTF8.GetBytes(xmlDoc.OuterXml),
            samlTarget,
            new PinnedCertificateTrustPolicy([cert], clock),
            new XmlVerificationOptions { Profile = XmlLegacyProfiles.CarequalitySamlInbound }))
        {
            ver.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
            ver.AlgorithmUri.ShouldBe(XmlLegacyAlgorithmUris.RsaSha1);
        }

        // 2. Legacy EncryptedXml (AES-256-CBC ISO 10126 + RSA-1.5 / RSA-OAEP-MGF1P) -> BCL EncryptedXml decrypts
        byte[] plainDoc = "<Doc xmlns=\"urn:interop\"><Secret>bcl-enc-interop</Secret></Doc>"u8.ToArray();
        var secretSel = XmlTargetSelector.ForElement(new XmlExpandedName("Secret", "urn:interop"), [new XmlExpandedName("Doc", "urn:interop")]);
        foreach (string kmUri in new[] { XmlLegacyAlgorithmUris.Rsa15, XmlLegacyAlgorithmUris.RsaOaepMgf1p })
        {
            byte[] stxEnc = StxXmlEnc.Encrypt(
                plainDoc,
                secretSel,
                XmlEncryptionMode.Element,
                XmlEncryptionRecipient.FromCertificate(cert, "interop-k1"),
                new XmlEncryptionOptions
                {
                    Profile = XmlLegacyProfiles.CarequalityAes256CbcRsa15Encryption,
                    KeyManagementAlgorithmUri = kmUri,
                });

            var decDoc = new System.Xml.XmlDocument { PreserveWhitespace = true };
            decDoc.LoadXml(Encoding.UTF8.GetString(stxEnc));
            var exml = new EncryptedXml(decDoc);
            exml.AddKeyNameMapping("interop-k1", rsaPriv);
            exml.DecryptDocument();
            decDoc.OuterXml.ShouldContain("bcl-enc-interop",Shouldly.Case.Sensitive);
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Test]
    public void Issue1252_LegacyAes256Cbc_All256PenultimateBlockMutations_And_AllFailureModes_CollapseToIdenticalUniformError()
    {
        using X509Certificate2 recCert = CreateRsaCert("CN=rec-1252.example.invalid", 2048);
        using X509Certificate2 wrongCert = CreateRsaCert("CN=wrong-1252.example.invalid", 2048);
        using RSA recRsa = recCert.GetRSAPrivateKey()!;

        byte[] xml = "<Doc xmlns=\"urn:leg1252\"><Secret>sensitive-carequality-phi-payload-block-aligned-test</Secret></Doc>"u8.ToArray();
        var secretSel = XmlTargetSelector.ForElement(new XmlExpandedName("Secret", "urn:leg1252"), [new XmlExpandedName("Doc", "urn:leg1252")]);
        var encDataSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace), [new XmlExpandedName("Doc", "urn:leg1252")]);
        var decOpts = new XmlDecryptionOptions
        {
            Profile = XmlLegacyProfiles.CarequalityAes256CbcRsa15Encryption,
            Limits = new XmlSecurityLimits { MaxDepth = 10 },
        };
        IXmlKeyMaterialResolver validResolver = StaticKeyMaterialResolver.FromCertificate(recCert, "leg-1252");

        byte[] encrypted = StxXmlEnc.Encrypt(
            xml,
            secretSel,
            XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromCertificate(recCert, "leg-1252"),
            new XmlEncryptionOptions
            {
                Profile = XmlLegacyProfiles.CarequalityAes256CbcRsa15Encryption,
                KeyManagementAlgorithmUri = XmlLegacyAlgorithmUris.Rsa15,
            });

        string encXml = Encoding.UTF8.GetString(encrypted);
        int firstCv = encXml.IndexOf("<xenc:CipherValue>", StringComparison.Ordinal);
        int secondCvStart = encXml.IndexOf("<xenc:CipherValue>", firstCv + 18, StringComparison.Ordinal) + 18;
        int secondCvEnd = encXml.IndexOf("</xenc:CipherValue>", secondCvStart, StringComparison.Ordinal);
        byte[] wireCipher = Convert.FromBase64String(encXml[secondCvStart..secondCvEnd]);
        (wireCipher.Length >= 48).ShouldBeTrue(); // 16B IV + >= 2 ciphertext blocks

        const string expectedCode = "CXML_SEC_DECRYPTION_FAILED";
        const string expectedMessage = "XML cryptographic authentication failed.";

        // Sweep all 256 byte values (0x00..0xFF) in the last byte of the penultimate block (bijectively sweeping
        // decrypted padLen across 0x00..0xFF so 16 mutations pass ISO 10126 padding and hit post-decrypt XML checks,
        // while IV[0] ^= 0xFF guarantees even the original penultimate byte produces invalid UTF-8/malformed XML).
        int penultimateLastByteIdx = wireCipher.Length - 17;
        for (int b = 0; b < 256; b++)
        {
            byte[] mutatedCipher = (byte[])wireCipher.Clone();
            mutatedCipher[0] ^= 0xFF;
            mutatedCipher[penultimateLastByteIdx] = (byte)b;

            byte[] mutatedDoc = Encoding.UTF8.GetBytes(string.Concat(
                encXml.AsSpan(0, secondCvStart),
                Convert.ToBase64String(mutatedCipher),
                encXml.AsSpan(secondCvEnd)));

            XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                StxXmlEnc.Decrypt(mutatedDoc, encDataSel, validResolver, decOpts));
            ex.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
            ex.FailureCode.ShouldBe(expectedCode);
            ex.Message.ShouldBe(expectedMessage);
            ex.InnerException.ShouldBeNull();
        }

        // Also craft validly padded unauthenticated AES-256-CBC ciphertexts carrying invalid UTF-8, NUL, DTD, malformed XML, and > MaxDepth
        // and verify 100% identical FailureKind, FailureCode, and Message across key-not-found, RSA-1.5/OAEP unwrap failure, and CBC padding failure.
        byte[][] craftedPostPadPayloads =
        [
            [0x3C, 0x41, 0x3E, 0xFF, 0xFE, 0x80, 0x3C, 0x2F, 0x41, 0x3E], // invalid UTF-8
            "<Secret>nul\0byte</Secret>"u8.ToArray(),                      // NUL byte
            "<!DOCTYPE evil><Secret/>"u8.ToArray(),                       // prohibited DTD
            "<Secret><Unclosed></Secret>"u8.ToArray(),                    // malformed XML
            "<a><b><c><d><e><f><g><h><i><j><k/></j></i></h></g></f></e></d></c></b></a>"u8.ToArray(), // > MaxDepth (10)
            [0xEF, 0xBB, 0xBF, .. "<Secret/>"u8],                         // mid-document BOM
            "<?xml version=\"1.0\"?><Secret/>"u8.ToArray(),               // mid-document XML declaration
        ];

        byte[] cek = RandomNumberGenerator.GetBytes(32);
        byte[] wrappedRsa15 = recRsa.Encrypt(cek, RSAEncryptionPadding.Pkcs1);
        foreach (byte[] badPlaintext in craftedPostPadPayloads)
        {
            byte[] cbcWire = XmlLegacyCbcEncryptionProvider.Aes256Only.Encrypt(badPlaintext, cek, XmlLegacyAlgorithmUris.Aes256Cbc);
            byte[] forgedDoc = Encoding.UTF8.GetBytes(
                "<Doc xmlns=\"urn:leg1252\">" +
                "<xenc:EncryptedData xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\" Type=\"http://www.w3.org/2001/04/xmlenc#Element\">" +
                $"<xenc:EncryptionMethod Algorithm=\"{XmlLegacyAlgorithmUris.Aes256Cbc}\"/>" +
                "<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><xenc:EncryptedKey>" +
                $"<xenc:EncryptionMethod Algorithm=\"{XmlLegacyAlgorithmUris.Rsa15}\"/>" +
                "<ds:KeyInfo><ds:KeyName>leg-1252</ds:KeyName></ds:KeyInfo>" +
                $"<xenc:CipherData><xenc:CipherValue>{Convert.ToBase64String(wrappedRsa15)}</xenc:CipherValue></xenc:CipherData>" +
                "</xenc:EncryptedKey></ds:KeyInfo>" +
                $"<xenc:CipherData><xenc:CipherValue>{Convert.ToBase64String(cbcWire)}</xenc:CipherValue></xenc:CipherData>" +
                "</xenc:EncryptedData></Doc>");

            XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                StxXmlEnc.Decrypt(forgedDoc, encDataSel, validResolver, decOpts));
            ex.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
            ex.FailureCode.ShouldBe(expectedCode);
            ex.Message.ShouldBe(expectedMessage);
            ex.InnerException.ShouldBeNull();
        }

        // Compare directly against key-not-found, RSA-1.5 unwrap failure, RSA-OAEP-MGF1P unwrap failure, and direct CBC padding failure.
        byte[] encryptedOaep10 = StxXmlEnc.Encrypt(
            xml,
            secretSel,
            XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromCertificate(recCert, "leg-1252"),
            new XmlEncryptionOptions
            {
                Profile = XmlLegacyProfiles.CarequalityAes256CbcRsa15Encryption,
                KeyManagementAlgorithmUri = XmlLegacyAlgorithmUris.RsaOaepMgf1p,
            });

        IXmlKeyMaterialResolver missingKeyResolver = new EmptyKeyResolver();
        IXmlKeyMaterialResolver wrongKeyResolver = StaticKeyMaterialResolver.FromCertificate(wrongCert, "leg-1252");

        XmlSecurityException[] referenceFailures =
        [
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => StxXmlEnc.Decrypt(encrypted, encDataSel, missingKeyResolver, decOpts)),
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => StxXmlEnc.Decrypt(encrypted, encDataSel, wrongKeyResolver, decOpts)),
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => StxXmlEnc.Decrypt(encryptedOaep10, encDataSel, wrongKeyResolver, decOpts)),
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlLegacyCbcEncryptionProvider.Aes256Only.Decrypt(new byte[16], cek, XmlLegacyAlgorithmUris.Aes256Cbc, new byte[16])),
        ];

        foreach (XmlSecurityException ex in referenceFailures)
        {
            ex.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
            ex.FailureCode.ShouldBe(expectedCode);
            ex.Message.ShouldBe(expectedMessage);
            ex.InnerException.ShouldBeNull();
        }
    }

    private sealed class EmptyKeyResolver : IXmlKeyMaterialResolver
    {
        public bool TryResolveKey(XmlEncryptedKeyHint hint, string algorithmUri, out XmlResolvedKeyMaterial resolvedKey)
        {
            resolvedKey = default;
            return false;
        }
    }

    [Test]
    public void Legacy_evicted_and_stage2_mirror_apis_carry_lifecycle_metadata()
    {
        string[] evictedProps =
        [
            nameof(XmlLegacyProfiles.CarequalitySamlOutbound),
            nameof(XmlLegacyProfiles.CarequalitySamlInbound),
            nameof(XmlLegacyProfiles.CarequalityWsSecurityBasic256),
            nameof(XmlLegacyProfiles.TefcaSamlOutbound),
            nameof(XmlLegacyProfiles.TefcaSamlInbound),
            nameof(XmlLegacyProfiles.TefcaWsSecurityBasic256Sha256),
            nameof(XmlLegacyProfiles.LegacyAes256CbcRsa15Encryption),
            nameof(XmlLegacyProfiles.CarequalityAes256CbcRsa15Encryption),
        ];

        foreach (string name in evictedProps)
        {
            PropertyInfo? prop = typeof(XmlLegacyProfiles).GetProperty(name);
            prop.ShouldNotBeNull();
            var attr = prop!.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>(inherit: false);
            attr.ShouldNotBeNull();
            attr!.Stage.ShouldBe(XmlCryptoLifecycleStage.Evicted);
            attr.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
        }

        string[] evictedMethods =
        [
            nameof(XmlLegacyProfiles.CreateRsaSha1ProviderSet),
            nameof(XmlLegacyProfiles.CreateLegacyEncryptionProviderSet),
            nameof(XmlLegacyProfiles.WithLegacyRsaSha1),
            nameof(XmlLegacyProfiles.WithLegacyAesCbcRsa15),
        ];

        foreach (string name in evictedMethods)
        {
            MethodInfo? method = typeof(XmlLegacyProfiles).GetMethod(name);
            method.ShouldNotBeNull();
            var attr = method!.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>(inherit: false);
            attr.ShouldNotBeNull();
            attr!.Stage.ShouldBe(XmlCryptoLifecycleStage.Evicted);
            attr.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
        }

        Type[] evictedTypes =
        [
            typeof(XmlLegacyRsaSha1SignatureProvider),
            typeof(XmlLegacySha1DigestProvider),
            typeof(XmlLegacyCbcEncryptionProvider),
            typeof(XmlLegacyKeyManagementProvider),
        ];

        foreach (Type type in evictedTypes)
        {
            var attr = type.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>(inherit: false);
            attr.ShouldNotBeNull();
            attr!.Stage.ShouldBe(XmlCryptoLifecycleStage.Evicted);
            attr.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
        }

        string[] stage2Mirrors =
        [
            nameof(XmlLegacyProfiles.Stage2ClassicalMirrorSignature),
            nameof(XmlLegacyProfiles.Stage2ClassicalMirrorEncryption),
            nameof(XmlLegacyProfiles.Stage2ClassicalMirrorSaml2Signature),
            nameof(XmlLegacyProfiles.Stage2ClassicalMirrorWsSecuritySignature),
            nameof(XmlLegacyProfiles.Stage2ClassicalMirrorMultiReferenceSignature),
            nameof(XmlLegacyProfiles.Stage2ClassicalMirrorEcdhP256Encryption),
            nameof(XmlLegacyProfiles.Stage2ClassicalMirrorDetachedEncryption),
        ];

        foreach (string name in stage2Mirrors)
        {
            PropertyInfo? prop = typeof(XmlLegacyProfiles).GetProperty(name);
            prop.ShouldNotBeNull();
            var attr = prop!.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>(inherit: false);
            attr.ShouldNotBeNull();
            attr!.Stage.ShouldBe(XmlCryptoLifecycleStage.Active);
            attr.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
        }

        foreach (Type type in new[] { typeof(XmlStage2ClassicalSignatureProvider), typeof(XmlStage2Aes128GcmEncryptionProvider) })
        {
            var attr = type.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>(inherit: false);
            attr.ShouldNotBeNull();
            attr!.Stage.ShouldBe(XmlCryptoLifecycleStage.Active);
            attr.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
        }
    }

    [Test]
    public void Issue1571_LegacyRsaSha1_And_Stage2ClassicalProviders_RejectRsaPssSpkiCertificate()
    {
        using RSA key = RSA.Create(2048);
        using X509Certificate2 pssSpkiCert = CreateRsaPssSpkiCert("CN=legacy-pss-spki.example.invalid", key);
        pssSpkiCert.PublicKey.Oid.Value.ShouldBe("1.2.840.113549.1.1.10");

        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(key, pssSpkiCert);
        byte[] payload = "legacy-rfc4055-payload"u8.ToArray();
#pragma warning disable CA5350 // Deliberate negative test verifying SHA-1 provider rejects PSS-only SPKI cert.
        byte[] sha1Pkcs1Sig = key.SignData(payload, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
#pragma warning restore CA5350
        byte[] sha256Pkcs1Sig = key.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        // XmlLegacyRsaSha1SignatureProvider (PKCS#1 v1.5 RSA-SHA1)
        XmlLegacyRsaSha1SignatureProvider legacyProvider = XmlLegacyRsaSha1SignatureProvider.Default;
        XmlTrustDecision legacyVerifyDecision = legacyProvider.ValidateVerificationKey(XmlLegacyAlgorithmUris.RsaSha1, pssSpkiCert, XmlKeyConstraintPolicy.Default);
        legacyVerifyDecision.IsTrusted.ShouldBeFalse();
        legacyVerifyDecision.DiagnosticCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");
        legacyProvider.Verify(payload, sha1Pkcs1Sig, XmlLegacyAlgorithmUris.RsaSha1, pssSpkiCert).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            legacyProvider.ValidateSigningKey(XmlLegacyAlgorithmUris.RsaSha1, creds, XmlKeyConstraintPolicy.Default))
            .FailureCode.ShouldBe("CXML_SEC_KEY_TYPE_MISMATCH");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            legacyProvider.Sign(payload, XmlLegacyAlgorithmUris.RsaSha1, creds))
            .FailureCode.ShouldBe("CXML_SEC_KEY_TYPE_MISMATCH");

        // XmlStage2ClassicalSignatureProvider (PKCS#1 v1.5 Stage2RsaSha256 and Stage2EcdsaSha256)
        XmlStage2ClassicalSignatureProvider stage2Provider = XmlStage2ClassicalSignatureProvider.Instance;
        XmlTrustDecision stage2RsaDecision = stage2Provider.ValidateVerificationKey(XmlLegacyAlgorithmUris.Stage2RsaSha256, pssSpkiCert, XmlKeyConstraintPolicy.Default);
        stage2RsaDecision.IsTrusted.ShouldBeFalse();
        stage2RsaDecision.DiagnosticCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");
        stage2Provider.Verify(payload, sha256Pkcs1Sig, XmlLegacyAlgorithmUris.Stage2RsaSha256, pssSpkiCert).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            stage2Provider.ValidateSigningKey(XmlLegacyAlgorithmUris.Stage2RsaSha256, creds, XmlKeyConstraintPolicy.Default))
            .FailureCode.ShouldBe("CXML_SEC_KEY_TYPE_MISMATCH");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            stage2Provider.Sign(payload, XmlLegacyAlgorithmUris.Stage2RsaSha256, creds))
            .FailureCode.ShouldBe("CXML_SEC_KEY_TYPE_MISMATCH");

        stage2Provider.ValidateVerificationKey(XmlLegacyAlgorithmUris.Stage2EcdsaSha256, pssSpkiCert, XmlKeyConstraintPolicy.Default)
            .DiagnosticCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");
        stage2Provider.Verify(payload, new byte[64], XmlLegacyAlgorithmUris.Stage2EcdsaSha256, pssSpkiCert).ShouldBeFalse();
    }

    private static X509Certificate2 CreateRsaPssSpkiCert(string subject, RSA key)
    {
        var ctx0 = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        var ctx3 = new Asn1Tag(TagClass.ContextSpecific, 3, isConstructed: true);
        X500DistinguishedName dn = new(subject);
        byte[] rsaPubKeyDer = key.ExportRSAPublicKey();

        var tbsWriter = new AsnWriter(AsnEncodingRules.DER);
        using (tbsWriter.PushSequence())
        {
            using (tbsWriter.PushSequence(ctx0))
                tbsWriter.WriteInteger(2);
            tbsWriter.WriteInteger(new BigInteger([0x15, 0x71, 0x20], isUnsigned: true, isBigEndian: true));
            WriteRsaPssSha256AlgId(tbsWriter);
            tbsWriter.WriteEncodedValue(dn.RawData);
            using (tbsWriter.PushSequence())
            {
                tbsWriter.WriteUtcTime(BaseTime.AddDays(-1).ToUniversalTime());
                tbsWriter.WriteUtcTime(BaseTime.AddDays(30).ToUniversalTime());
            }
            tbsWriter.WriteEncodedValue(dn.RawData);
            using (tbsWriter.PushSequence())
            {
                using (tbsWriter.PushSequence())
                    tbsWriter.WriteObjectIdentifier("1.2.840.113549.1.1.10");
                tbsWriter.WriteBitString(rsaPubKeyDer, unusedBitCount: 0);
            }
            using (tbsWriter.PushSequence(ctx3))
            using (tbsWriter.PushSequence())
            {
                var kuExt = new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true);
                using (tbsWriter.PushSequence())
                {
                    tbsWriter.WriteObjectIdentifier(kuExt.Oid!.Value!);
                    tbsWriter.WriteBoolean(true);
                    tbsWriter.WriteOctetString(kuExt.RawData);
                }
            }
        }

        byte[] tbsDer = tbsWriter.Encode();
        byte[] sig = key.SignData(tbsDer, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

        var certWriter = new AsnWriter(AsnEncodingRules.DER);
        using (certWriter.PushSequence())
        {
            certWriter.WriteEncodedValue(tbsDer);
            WriteRsaPssSha256AlgId(certWriter);
            certWriter.WriteBitString(sig, unusedBitCount: 0);
        }
        return X509CertificateLoader.LoadCertificate(certWriter.Encode());
    }

    private static void WriteRsaPssSha256AlgId(AsnWriter writer)
    {
        var c0 = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        var c1 = new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true);
        var c2 = new Asn1Tag(TagClass.ContextSpecific, 2, isConstructed: true);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.1.10");
            using (writer.PushSequence())
            {
                using (writer.PushSequence(c0))
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                    writer.WriteNull();
                }
                using (writer.PushSequence(c1))
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("1.2.840.113549.1.1.8");
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                        writer.WriteNull();
                    }
                }
                using (writer.PushSequence(c2))
                    writer.WriteInteger(32);
            }
        }
    }
}
