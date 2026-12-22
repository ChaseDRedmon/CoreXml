using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.CoreWCF.Security;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Cryptography.Legacy;
using System.Text.Xml.Saml2;
using Xunit;
using StxXmlEnc = System.Text.Xml.Cryptography.XmlEncryption;

namespace SystemTextXml.Cryptography.Legacy.Tests;

public sealed class Stage2ClassicalMirrorParityTests
{
    private const string MirrorPrefix = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.";
    private static readonly DateTimeOffset BaseTime = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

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

    private static ECDiffieHellman CreateEcdhP256Key() =>
        ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    private static byte[] BuildSoap12Envelope(string action = "urn:example:echo", string messageId = "urn:uuid:11111111-1111-1111-1111-111111111111") =>
        Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            $"<s:Header><a:Action s:mustUnderstand=\"1\">{action}</a:Action><a:To s:mustUnderstand=\"1\">https://service.example.invalid/ep</a:To><a:MessageID>{messageId}</a:MessageID></s:Header>" +
            "<s:Body><Echo xmlns=\"urn:example\">mirror-parity</Echo></s:Body></s:Envelope>");

    private static byte[] BuildSamlXuaEnvelope(string assertionId)
    {
        string nb = BaseTime.AddMinutes(-1).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        string na = BaseTime.AddMinutes(5).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        string assertion =
            $"<saml:Assertion xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\" ID=\"{assertionId}\" IssueInstant=\"{nb}\" Version=\"2.0\">" +
            "<saml:Issuer>https://issuer.example.invalid/xua</saml:Issuer>" +
            "<saml:Subject><saml:NameID>dr.mirror@example.invalid</saml:NameID>" +
            "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"/></saml:Subject>" +
            $"<saml:Conditions NotBefore=\"{nb}\" NotOnOrAfter=\"{na}\"><saml:AudienceRestriction><saml:Audience>https://service.example.invalid/xua</saml:Audience></saml:AudienceRestriction></saml:Conditions>" +
            $"<saml:AuthnStatement AuthnInstant=\"{nb}\"><saml:AuthnContext><saml:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport</saml:AuthnContextClassRef></saml:AuthnContext></saml:AuthnStatement>" +
            "</saml:Assertion>";
        return Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\">" +
            "<s:Header><wsse:Security s:mustUnderstand=\"1\">" + assertion + "</wsse:Security></s:Header>" +
            "<s:Body><Ping/></s:Body></s:Envelope>");
    }

    [Fact]
    public void All_LegacyMirror_Attributes_Resolve_To_Active_LegacyCompat_Mirrors_With_Matching_Types()
    {
        var expected = new (Type DeclaringType, string PropertyName, string MirrorName)[]
        {
            (typeof(XmlSignatureProfile), nameof(XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorSignature)),
            (typeof(XmlSignatureProfile), nameof(XmlSignatureProfile.EnvelopedRsaSha256C14n11V1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorSignatureC14n11)),
            (typeof(XmlSignatureProfile), nameof(XmlSignatureProfile.EnvelopedEcdsaSha256ExcC14nV1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorSignature)),
            (typeof(XmlSignatureProfile), nameof(XmlSignatureProfile.EnvelopedRsaPssSha256ExcC14nV1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorSignature)),
            (typeof(XmlSignatureProfile), nameof(XmlSignatureProfile.Saml2EnvelopedRsaSha256V1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorSaml2Signature)),
            (typeof(XmlSignatureProfile), nameof(XmlSignatureProfile.MultiReferenceModernExcC14nV1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorMultiReferenceSignature)),
            (typeof(XmlEncryptionProfile), nameof(XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorEncryption)),
            (typeof(XmlEncryptionProfile), nameof(XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorEcdhP256Encryption)),
            (typeof(XmlEncryptionProfile), nameof(XmlEncryptionProfile.Aes128GcmEcdhEsHkdfV1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorEcdhP256Encryption)),
            (typeof(XmlEncryptionProfile), nameof(XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorDetachedEncryption)),
            (typeof(XmlEncryptionProfile), nameof(XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorDetachedEncryption)),
            (typeof(Saml2SignatureProfiles), nameof(Saml2SignatureProfiles.RsaSha256V1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorSaml2Signature)),
            (typeof(Saml2SignatureProfiles), nameof(Saml2SignatureProfiles.ModernV1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorSaml2Signature)),
            (typeof(Saml2EncryptionProfiles), nameof(Saml2EncryptionProfiles.Aes256GcmRsaOaepSha256V1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorEncryption)),
            (typeof(Saml2EncryptionProfiles), nameof(Saml2EncryptionProfiles.Aes256GcmEcdhEsHkdfV1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorEcdhP256Encryption)),
            (typeof(Saml2EncryptionProfiles), nameof(Saml2EncryptionProfiles.Aes128GcmEcdhEsHkdfV1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorEcdhP256Encryption)),
            (typeof(WsSecuritySoapProfile), nameof(WsSecuritySoapProfile.WsSecuritySignatureRsaSha256V1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorWsSecuritySignature)),
            (typeof(SoapAttachmentSecurityProfile), nameof(SoapAttachmentSecurityProfile.AttachmentSignatureRsaSha256V1), nameof(XmlLegacyProfiles.Stage2ClassicalMirrorMultiReferenceSignature)),
        };

        var expectedSet = expected.Select(e => (e.DeclaringType, e.PropertyName)).ToHashSet();
        foreach ((Type declaringType, string propertyName, string mirrorName) in expected)
        {
            PropertyInfo? srcProp = declaringType.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(srcProp);
            var srcAttr = srcProp!.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>(inherit: false);
            Assert.NotNull(srcAttr);
            Assert.Equal(XmlCryptoLifecycleStage.Deprecated, srcAttr!.Stage);
            Assert.Equal(MirrorPrefix + mirrorName, srcAttr.LegacyMirror);

            PropertyInfo? mirrorProp = typeof(XmlLegacyProfiles).GetProperty(mirrorName, BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(mirrorProp);
            Assert.Equal(srcProp.PropertyType, mirrorProp!.PropertyType);
            Assert.True(mirrorProp.PropertyType == typeof(XmlSignatureProfile) || mirrorProp.PropertyType == typeof(XmlEncryptionProfile));

            var mirrorAttr = mirrorProp.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>(inherit: false);
            Assert.NotNull(mirrorAttr);
            Assert.Equal(XmlCryptoLifecycleStage.Active, mirrorAttr!.Stage);
            Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, mirrorAttr.SecurityTier);
        }

        // Verify no WsSecuritySoapProfile- or SoapAttachmentSecurityProfile-typed property carries LegacyMirror.
        Type[] inspectedTypes =
        [
            typeof(XmlSignatureProfile),
            typeof(XmlEncryptionProfile),
            typeof(Saml2SignatureProfiles),
            typeof(Saml2EncryptionProfiles),
            typeof(WsSecuritySoapProfile),
            typeof(SoapAttachmentSecurityProfile),
        ];

        int totalMirrored = 0;
        foreach (Type type in inspectedTypes)
        {
            foreach (PropertyInfo prop in type.GetProperties(BindingFlags.Public | BindingFlags.Static))
            {
                var attr = prop.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>(inherit: false);
                if (attr?.LegacyMirror is not null)
                {
                    totalMirrored++;
                    Assert.Contains((type, prop.Name), expectedSet);
                    Assert.True(
                        prop.PropertyType == typeof(XmlSignatureProfile) || prop.PropertyType == typeof(XmlEncryptionProfile),
                        $"{type.Name}.{prop.Name} has unsupported LegacyMirror return type {prop.PropertyType.Name}.");
                }
            }
        }
        Assert.Equal(expected.Length, totalMirrored);
    }

    [Fact]
    public void Stage2ClassicalMirrorSignature_Matches_Core_Enveloped_Profiles()
    {
        var clock = new FixedClock(BaseTime);
        XmlSignatureProfile mirror = XmlLegacyProfiles.Stage2ClassicalMirrorSignature;

        Assert.Equal(XmlIdAttributeRule.Id, mirror.IdAttributeRule);
        Assert.Equal([XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments], mirror.RequiredTransforms);
        Assert.True(mirror.AllowWholeDocumentReference);
        Assert.True(mirror.AllowSameDocumentIdReference);
        Assert.False(mirror.AllowMultipleReferences);
        Assert.True(mirror.IsSignatureAlgorithmUriAllowed(XmlSecurityAlgorithmUris.RsaSha256));
        Assert.True(mirror.IsSignatureAlgorithmUriAllowed(XmlSecurityAlgorithmUris.EcdsaSha256));
        Assert.True(mirror.IsSignatureAlgorithmUriAllowed(XmlSecurityAlgorithmUris.RsaPssSha256));
        Assert.True(mirror.IsDigestAlgorithmUriAllowed(XmlSecurityAlgorithmUris.Sha256));

        using X509Certificate2 rsa2048 = CreateRsaCert("CN=m-env-rsa.example.invalid", 2048);
        using X509Certificate2 p256 = CreateP256Cert("CN=m-env-p256.example.invalid");
        byte[] xml = "<Doc xmlns=\"urn:mirror\" Id=\"d1\"><Body>hello</Body></Doc>"u8.ToArray();
        var target = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:mirror"), XmlIdAttributeRule.Id);

        (XmlSignatureProfile Core, X509Certificate2 Cert, string AlgUri)[] cases =
        [
            (XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1, rsa2048, XmlSecurityAlgorithmUris.RsaSha256),
            (XmlSignatureProfile.EnvelopedEcdsaSha256ExcC14nV1, p256, XmlSecurityAlgorithmUris.EcdsaSha256),
            (XmlSignatureProfile.EnvelopedRsaPssSha256ExcC14nV1, rsa2048, XmlSecurityAlgorithmUris.RsaPssSha256),
        ];

        foreach ((XmlSignatureProfile core, X509Certificate2 cert, string algUri) in cases)
        {
            var trust = new PinnedCertificateTrustPolicy([cert], clock);
            byte[] signedByCore = XmlEnvelopedSignature.Sign(xml, target, XmlSigningCredentials.FromCertificate(cert), new XmlSigningOptions { Profile = core });
            using (VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(signedByCore, target, trust, new XmlVerificationOptions { Profile = mirror }))
            {
                Assert.Equal(algUri, ver.AlgorithmUri);
                Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, ver.SecurityTier);
            }

            byte[] signedByMirror = XmlEnvelopedSignature.Sign(
                xml, target, XmlSigningCredentials.FromCertificate(cert),
                new XmlSigningOptions { Profile = mirror, SignatureAlgorithmUri = algUri });
            using (VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(signedByMirror, target, trust, new XmlVerificationOptions { Profile = core }))
            {
                Assert.Equal(algUri, ver.AlgorithmUri);
            }
        }

        // Dedicated C14N 1.1 mirror achieves full bidirectional round-trip parity.
        XmlSignatureProfile c14n11Mirror = XmlLegacyProfiles.Stage2ClassicalMirrorSignatureC14n11;
        Assert.Equal([XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.InclusiveC14n11WithoutComments], c14n11Mirror.RequiredTransforms);
        byte[] c14n11Signed = XmlEnvelopedSignature.Sign(
            xml, target, XmlSigningCredentials.FromCertificate(rsa2048),
            new XmlSigningOptions
            {
                Profile = XmlSignatureProfile.EnvelopedRsaSha256C14n11V1,
                CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
            });
        using (VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(
            c14n11Signed, target, new PinnedCertificateTrustPolicy([rsa2048], clock),
            new XmlVerificationOptions { Profile = c14n11Mirror }))
        {
            Assert.Equal(XmlSecurityAlgorithmUris.RsaSha256, ver.AlgorithmUri);
            Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, ver.SecurityTier);
        }
        byte[] c14n11SignedByMirror = XmlEnvelopedSignature.Sign(
            xml, target, XmlSigningCredentials.FromCertificate(rsa2048),
            new XmlSigningOptions
            {
                Profile = c14n11Mirror,
                CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
            });
        using (VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(
            c14n11SignedByMirror, target, new PinnedCertificateTrustPolicy([rsa2048], clock),
            new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedRsaSha256C14n11V1 }))
        {
            Assert.Equal(XmlSecurityAlgorithmUris.RsaSha256, ver.AlgorithmUri);
        }
    }

    [Fact]
    public void Stage2ClassicalMirrorSaml2Signature_Matches_Saml2_Profiles()
    {
        var clock = new FixedClock(BaseTime);
        XmlSignatureProfile mirror = XmlLegacyProfiles.Stage2ClassicalMirrorSaml2Signature;

        Assert.Equal(XmlIdAttributeRule.SamlId, mirror.IdAttributeRule);
        Assert.Equal([XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments], mirror.RequiredTransforms);
        Assert.False(mirror.AllowWholeDocumentReference);
        Assert.True(mirror.AllowSameDocumentIdReference);
        Assert.False(mirror.AllowMultipleReferences);
        foreach (string sigUri in new[]
        {
            XmlSecurityAlgorithmUris.RsaSha256,
            XmlSecurityAlgorithmUris.RsaSha384,
            XmlSecurityAlgorithmUris.RsaSha512,
            XmlSecurityAlgorithmUris.RsaPssSha256,
            XmlSecurityAlgorithmUris.RsaPssSha384,
            XmlSecurityAlgorithmUris.RsaPssSha512,
            XmlSecurityAlgorithmUris.EcdsaSha256,
            XmlSecurityAlgorithmUris.EcdsaSha384,
            XmlSecurityAlgorithmUris.EcdsaSha512,
        })
        {
            Assert.True(mirror.IsSignatureAlgorithmUriAllowed(sigUri), $"Expected SAML2 mirror to allow {sigUri}");
        }
        foreach (string digUri in new[] { XmlSecurityAlgorithmUris.Sha256, XmlSecurityAlgorithmUris.Sha384, XmlSecurityAlgorithmUris.Sha512 })
        {
            Assert.True(mirror.IsDigestAlgorithmUriAllowed(digUri), $"Expected SAML2 mirror to allow {digUri}");
        }

        using X509Certificate2 rsa2048 = CreateRsaCert("CN=m-saml-rsa.example.invalid", 2048);
        using X509Certificate2 p256 = CreateP256Cert("CN=m-saml-p256.example.invalid");
        var selTarget = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion"),
            XmlIdAttributeRule.SamlId,
            [
                new XmlExpandedName("Envelope", "http://www.w3.org/2003/05/soap-envelope"),
                new XmlExpandedName("Header", "http://www.w3.org/2003/05/soap-envelope"),
                new XmlExpandedName("Security", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"),
            ]);

        (XmlSignatureProfile Core, X509Certificate2 Cert, string AlgUri, string DigUri, string Id)[] cases =
        [
            (XmlSignatureProfile.Saml2EnvelopedRsaSha256V1, rsa2048, XmlSecurityAlgorithmUris.RsaSha256, XmlSecurityAlgorithmUris.Sha256, "_m_saml_rsa"),
            (Saml2SignatureProfiles.RsaSha256V1, rsa2048, XmlSecurityAlgorithmUris.RsaSha256, XmlSecurityAlgorithmUris.Sha256, "_m_saml2_rsa"),
            (Saml2SignatureProfiles.ModernV1, p256, XmlSecurityAlgorithmUris.EcdsaSha256, XmlSecurityAlgorithmUris.Sha256, "_m_saml2_ec"),
            (Saml2SignatureProfiles.ModernV1, rsa2048, XmlSecurityAlgorithmUris.RsaPssSha256, XmlSecurityAlgorithmUris.Sha384, "_m_saml2_pss"),
        ];

        foreach ((XmlSignatureProfile core, X509Certificate2 cert, string algUri, string digUri, string id) in cases)
        {
            var trust = new PinnedCertificateTrustPolicy([cert], clock);
            byte[] envelope = BuildSamlXuaEnvelope(id);
            byte[] signedByCore = XmlEnvelopedSignature.Sign(
                envelope, selTarget, XmlSigningCredentials.FromCertificate(cert),
                new XmlSigningOptions { Profile = core, SignatureAlgorithmUri = algUri, DigestAlgorithmUri = digUri });
            var mirrorValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
            {
                SignerTrustPolicy = trust,
                ValidIssuers = ["https://issuer.example.invalid/xua"],
                ValidAudiences = ["https://service.example.invalid/xua"],
                SignatureProfile = mirror,
                VerificationMode = XuaVerificationMode.SingleVerify,
                TimeProvider = clock,
            });
            Assert.Equal(id, mirrorValidator.Validate(signedByCore).AssertionId);

            byte[] signedByMirror = XmlEnvelopedSignature.Sign(
                envelope, selTarget, XmlSigningCredentials.FromCertificate(cert),
                new XmlSigningOptions { Profile = mirror, SignatureAlgorithmUri = algUri, DigestAlgorithmUri = digUri });
            var coreValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
            {
                SignerTrustPolicy = trust,
                ValidIssuers = ["https://issuer.example.invalid/xua"],
                ValidAudiences = ["https://service.example.invalid/xua"],
                SignatureProfile = core,
                VerificationMode = XuaVerificationMode.SingleVerify,
                TimeProvider = clock,
            });
            Assert.Equal(id, coreValidator.Validate(signedByMirror).AssertionId);
        }
    }

    [Fact]
    public async Task Stage2ClassicalMirrorWsSecuritySignature_Matches_WsSecurity_Profile()
    {
        var clock = new FixedClock(BaseTime);
        XmlSignatureProfile mirror = XmlLegacyProfiles.Stage2ClassicalMirrorWsSecuritySignature;

        Assert.Equal(XmlIdAttributeRule.WsuId, mirror.IdAttributeRule);
        Assert.Equal([XmlTransformAlgorithm.ExclusiveC14n10WithoutComments], mirror.RequiredTransforms);
        Assert.False(mirror.AllowWholeDocumentReference);
        Assert.True(mirror.AllowSameDocumentIdReference);
        Assert.True(mirror.AllowMultipleReferences);
        Assert.False(mirror.AllowDetachedReferences);
        Assert.False(mirror.AllowContentIdReferences);
        Assert.True(mirror.IsSignatureAlgorithmUriAllowed(XmlSecurityAlgorithmUris.RsaSha256));
        Assert.True(mirror.IsSignatureAlgorithmUriAllowed(XmlSecurityAlgorithmUris.EcdsaSha256));

        using X509Certificate2 rsa2048 = CreateRsaCert("CN=m-wssec-rsa.example.invalid", 2048);
        using X509Certificate2 p256 = CreateP256Cert("CN=m-wssec-p256.example.invalid");

        var mirrorSoapProfile = new WsSecuritySoapProfile(
            name: "stx-test-mirror-wssec/v1",
            protectionMode: WsSecurityProtectionMode.SignedOnly,
            signatureProfile: mirror);

        byte[] rsaProtectedByCore = await WsSecuritySoapProtector.ProtectAsync(
            BuildSoap12Envelope(messageId: "urn:uuid:11111111-1111-1111-1111-111111111112"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(rsa2048),
                TimeProvider = clock,
            });
        using (ValidatedSoapEnvelope val = await WsSecuritySoapProtector.ValidateAsync(
            rsaProtectedByCore,
            new WsSecuritySoapValidationOptions
            {
                Profile = mirrorSoapProfile,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([rsa2048], clock),
                TimeProvider = clock,
            }))
        {
            Assert.Equal("urn:example:echo", val.Context.VerifiedAction);
        }

        byte[] rsaProtectedByMirror = await WsSecuritySoapProtector.ProtectAsync(
            BuildSoap12Envelope(messageId: "urn:uuid:11111111-1111-1111-1111-111111111113"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = mirrorSoapProfile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(rsa2048),
                TimeProvider = clock,
            });
        using (ValidatedSoapEnvelope val = await WsSecuritySoapProtector.ValidateAsync(
            rsaProtectedByMirror,
            new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([rsa2048], clock),
                TimeProvider = clock,
            }))
        {
            Assert.Equal("urn:example:echo", val.Context.VerifiedAction);
        }

        byte[] ecProtectedByMirror = await WsSecuritySoapProtector.ProtectAsync(
            BuildSoap12Envelope(messageId: "urn:uuid:11111111-1111-1111-1111-111111111114"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = mirrorSoapProfile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(p256),
                SignatureAlgorithmUri = XmlLegacyAlgorithmUris.Stage2EcdsaSha256,
                TimeProvider = clock,
            });
        using (ValidatedSoapEnvelope val = await WsSecuritySoapProtector.ValidateAsync(
            ecProtectedByMirror,
            new WsSecuritySoapValidationOptions
            {
                Profile = mirrorSoapProfile,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([p256], clock),
                TimeProvider = clock,
            }))
        {
            Assert.Equal("urn:example:echo", val.Context.VerifiedAction);
        }
    }

    [Fact]
    public async Task Stage2ClassicalMirrorMultiReferenceSignature_Matches_MultiReference_And_Attachment_Profiles()
    {
        var clock = new FixedClock(BaseTime);
        XmlSignatureProfile mirror = XmlLegacyProfiles.Stage2ClassicalMirrorMultiReferenceSignature;

        Assert.Equal(XmlIdAttributeRule.WsuId, mirror.IdAttributeRule);
        Assert.True(mirror.IsIdAttributeRuleAllowed(XmlIdAttributeRule.Id));
        Assert.Empty(mirror.RequiredTransforms);
        Assert.False(mirror.AllowWholeDocumentReference);
        Assert.True(mirror.AllowSameDocumentIdReference);
        Assert.True(mirror.AllowMultipleReferences);
        Assert.True(mirror.AllowDetachedReferences);
        Assert.True(mirror.AllowContentIdReferences);

        foreach (string sigUri in new[]
        {
            XmlSecurityAlgorithmUris.RsaSha256,
            XmlSecurityAlgorithmUris.RsaSha384,
            XmlSecurityAlgorithmUris.RsaSha512,
            XmlSecurityAlgorithmUris.RsaPssSha256,
            XmlSecurityAlgorithmUris.RsaPssSha384,
            XmlSecurityAlgorithmUris.RsaPssSha512,
            XmlSecurityAlgorithmUris.EcdsaSha256,
            XmlSecurityAlgorithmUris.EcdsaSha384,
            XmlSecurityAlgorithmUris.EcdsaSha512,
        })
        {
            Assert.True(mirror.IsSignatureAlgorithmUriAllowed(sigUri), $"Expected signature URI allowed: {sigUri}");
        }
        foreach (string digUri in new[] { XmlSecurityAlgorithmUris.Sha256, XmlSecurityAlgorithmUris.Sha384, XmlSecurityAlgorithmUris.Sha512 })
        {
            Assert.True(mirror.IsDigestAlgorithmUriAllowed(digUri), $"Expected digest URI allowed: {digUri}");
        }

        using X509Certificate2 rsa2048 = CreateRsaCert("CN=m-mref-rsa.example.invalid", 2048);
        using X509Certificate2 p256 = CreateP256Cert("CN=m-mref-p256.example.invalid");

        byte[] multiDoc = "<Root xmlns=\"urn:mr\"><Header/><PartA Id=\"p1\">alpha</PartA><PartB Id=\"p2\">beta</PartB></Root>"u8.ToArray();
        XmlExpandedName root = new("Root", "urn:mr");
        XmlTargetSelector partA = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("PartA", "urn:mr"), XmlIdAttributeRule.Id, [root]);
        XmlTargetSelector partB = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("PartB", "urn:mr"), XmlIdAttributeRule.Id, [root]);
        XmlTargetSelector sigParent = XmlTargetSelector.ForElement(new XmlExpandedName("Header", "urn:mr"), [root]);
        XmlExpectedReference[] expectedRefs = [XmlExpectedReference.ForIdentifiedElement(partA), XmlExpectedReference.ForIdentifiedElement(partB)];

        (X509Certificate2 Cert, string SigUri, string DigUri)[] multiCases =
        [
            (rsa2048, XmlSecurityAlgorithmUris.RsaSha256, XmlSecurityAlgorithmUris.Sha256),
            (p256, XmlSecurityAlgorithmUris.EcdsaSha256, XmlSecurityAlgorithmUris.Sha256),
            (rsa2048, XmlSecurityAlgorithmUris.RsaPssSha256, XmlSecurityAlgorithmUris.Sha384),
        ];

        foreach ((X509Certificate2 cert, string sigUri, string digUri) in multiCases)
        {
            var trust = new PinnedCertificateTrustPolicy([cert], clock);
            byte[] signedByCore = await XmlStreamingSignature.SignMultiReferenceAsync(
                multiDoc, [partA, partB], sigParent, XmlSigningCredentials.FromCertificate(cert),
                options: new XmlSigningOptions
                {
                    Profile = XmlSignatureProfile.MultiReferenceModernExcC14nV1,
                    SignatureAlgorithmUri = sigUri,
                    DigestAlgorithmUri = digUri,
                });
            using (VerifiedXmlSignatureBundle verified = XmlStreamingSignature.VerifyMultiReference(
                signedByCore, expectedRefs, sigParent, trust, new XmlVerificationOptions { Profile = mirror }))
            {
                Assert.Equal(2, verified.References.Count);
            }

            byte[] signedByMirror = await XmlStreamingSignature.SignMultiReferenceAsync(
                multiDoc, [partA, partB], sigParent, XmlSigningCredentials.FromCertificate(cert),
                options: new XmlSigningOptions
                {
                    Profile = mirror,
                    SignatureAlgorithmUri = sigUri,
                    DigestAlgorithmUri = digUri,
                });
            using (VerifiedXmlSignatureBundle verified = XmlStreamingSignature.VerifyMultiReference(
                signedByMirror, expectedRefs, sigParent, trust, new XmlVerificationOptions { Profile = XmlSignatureProfile.MultiReferenceModernExcC14nV1 }))
            {
                Assert.Equal(2, verified.References.Count);
            }
        }

        // Attachment profile parity with AttachmentSignatureRsaSha256V1
        var mirrorSoap = new WsSecuritySoapProfile(
            name: "stx-test-mirror-att/soap",
            protectionMode: WsSecurityProtectionMode.SignedOnly,
            signatureProfile: mirror);
        var mirrorAttProfile = new SoapAttachmentSecurityProfile(
            name: "stx-test-mirror-att/v1",
            model: SoapAttachmentSecurityModel.SwaContentOnly,
            protectionMode: WsSecurityProtectionMode.SignedOnly,
            encryptSoapBody: false,
            protectedMimeHeaders: null,
            soapProfile: mirrorSoap);

        byte[] attPayload = "attachment-mirror-payload"u8.ToArray();
        using var ms = new MemoryStream();
        string ct = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
            BuildSoap12Envelope(messageId: "urn:uuid:11111111-1111-1111-1111-111111111115"),
            [new SoapAttachmentInput { ContentId = "att-1@example.invalid", PayloadBytes = attPayload }],
            ms,
            new SoapAttachmentProtectionOptions
            {
                Profile = SoapAttachmentSecurityProfile.SwaContentOnlySignedV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(rsa2048),
                TimeProvider = clock,
            });
        ms.Position = 0;
        using (ValidatedSoapAttachmentPackage pkg = await SoapAttachmentProcessor.ValidateMultipartAsync(
            ms, ct, new SoapAttachmentValidationOptions
            {
                Profile = mirrorAttProfile,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([rsa2048], clock),
                TimeProvider = clock,
            }))
        {
            Assert.Single(pkg.Attachments);
            Assert.Equal(attPayload, pkg.Attachments[0].ToArray());
        }
    }

    [Fact]
    public void Stage2ClassicalMirrorEncryption_Matches_Core_And_Saml2_Profiles()
    {
        XmlEncryptionProfile mirror = XmlLegacyProfiles.Stage2ClassicalMirrorEncryption;

        Assert.True(mirror.IsContentEncryptionAlgorithmUriAllowed(XmlSecurityAlgorithmUris.Aes256Gcm));
        Assert.True(mirror.IsContentEncryptionAlgorithmUriAllowed(XmlLegacyAlgorithmUris.Stage2Aes128Gcm));
        Assert.True(mirror.IsKeyManagementAlgorithmUriAllowed(XmlSecurityAlgorithmUris.RsaOaep11));
        Assert.True(mirror.AllowElementReplacement);
        Assert.True(mirror.AllowContentReplacement);
        Assert.False(mirror.AllowDetachedCipherReference);
        Assert.Equal(2048, mirror.MinimumRsaKeySizeBits);

        using X509Certificate2 rsa2048 = CreateRsaCert("CN=m-enc-rsa.example.invalid", 2048);
        byte[] xml = "<Doc xmlns=\"urn:menc\"><Secret>mirror-enc</Secret></Doc>"u8.ToArray();
        var secretSel = XmlTargetSelector.ForElement(new XmlExpandedName("Secret", "urn:menc"), [new XmlExpandedName("Doc", "urn:menc")]);
        var encDataElemSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace), [new XmlExpandedName("Doc", "urn:menc")]);
        var encDataContentSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace), [new XmlExpandedName("Doc", "urn:menc"), new XmlExpandedName("Secret", "urn:menc")]);

        foreach ((XmlEncryptionMode Mode, XmlTargetSelector EncSel) in new[] { (XmlEncryptionMode.Element, encDataElemSel), (XmlEncryptionMode.Content, encDataContentSel) })
        {
            byte[] encByCore = StxXmlEnc.Encrypt(
                xml, secretSel, Mode, XmlEncryptionRecipient.FromCertificate(rsa2048, "m-k1"),
                new XmlEncryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1 });
            using (DecryptedXmlResult dec = StxXmlEnc.Decrypt(
                encByCore, EncSel, StaticKeyMaterialResolver.FromCertificate(rsa2048, "m-k1"),
                new XmlDecryptionOptions { Profile = mirror }))
            {
                Assert.Contains("mirror-enc", Encoding.UTF8.GetString(dec.ToDecryptedUtf8Bytes()), StringComparison.Ordinal);
            }

            byte[] encByMirrorDefault = StxXmlEnc.Encrypt(
                xml, secretSel, Mode, XmlEncryptionRecipient.FromCertificate(rsa2048, "m-k1"),
                new XmlEncryptionOptions { Profile = mirror });
            using (DecryptedXmlResult dec = StxXmlEnc.Decrypt(
                encByMirrorDefault, EncSel, StaticKeyMaterialResolver.FromCertificate(rsa2048, "m-k1"),
                new XmlDecryptionOptions { Profile = mirror }))
            {
                Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, dec.SecurityTier);
                Assert.Contains("mirror-enc", Encoding.UTF8.GetString(dec.ToDecryptedUtf8Bytes()), StringComparison.Ordinal);
            }

            byte[] encByMirror256 = StxXmlEnc.Encrypt(
                xml, secretSel, Mode, XmlEncryptionRecipient.FromCertificate(rsa2048, "m-k1"),
                new XmlEncryptionOptions { Profile = mirror, ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes256Gcm });
            using (DecryptedXmlResult dec = StxXmlEnc.Decrypt(
                encByMirror256, EncSel, StaticKeyMaterialResolver.FromCertificate(rsa2048, "m-k1"),
                new XmlDecryptionOptions { Profile = Saml2EncryptionProfiles.Aes256GcmRsaOaepSha256V1 }))
            {
                Assert.Contains("mirror-enc", Encoding.UTF8.GetString(dec.ToDecryptedUtf8Bytes()), StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Stage2ClassicalMirrorEcdhP256Encryption_Matches_Ecdh_Profiles()
    {
        XmlEncryptionProfile mirror = XmlLegacyProfiles.Stage2ClassicalMirrorEcdhP256Encryption;

        Assert.True(mirror.IsContentEncryptionAlgorithmUriAllowed(XmlSecurityAlgorithmUris.Aes256Gcm));
        Assert.True(mirror.IsContentEncryptionAlgorithmUriAllowed(XmlLegacyAlgorithmUris.Stage2Aes128Gcm));
        Assert.Contains(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap, mirror.AllowedKeyManagementAlgorithms);
        Assert.Contains(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap, mirror.AllowedKeyManagementAlgorithms);
        Assert.True(mirror.AllowElementReplacement);
        Assert.True(mirror.AllowContentReplacement);
        Assert.False(mirror.AllowDetachedCipherReference);
        Assert.True(mirror.KeyConstraints.IsEcCurveAllowed(XmlEcCurve.NistP256));

        using ECDiffieHellman ecdhKey = CreateEcdhP256Key();
        byte[] xml = "<Doc xmlns=\"urn:mecdh\"><Secret>mirror-ecdh</Secret></Doc>"u8.ToArray();
        var secretSel = XmlTargetSelector.ForElement(new XmlExpandedName("Secret", "urn:mecdh"), [new XmlExpandedName("Doc", "urn:mecdh")]);
        var encDataElemSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace), [new XmlExpandedName("Doc", "urn:mecdh")]);
        var encDataContentSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace), [new XmlExpandedName("Doc", "urn:mecdh"), new XmlExpandedName("Secret", "urn:mecdh")]);

        (XmlEncryptionProfile Core, XmlContentEncryptionAlgorithm ContentAlg, string ContentUri, XmlKeyManagementAlgorithm KmAlg, XmlAlgorithmSecurityTier ExpectedMirrorTier)[] algCases =
        [
            (XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1, XmlContentEncryptionAlgorithm.Aes256Gcm, XmlSecurityAlgorithmUris.Aes256Gcm, XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap, XmlAlgorithmSecurityTier.ClassicalStrong),
            (XmlEncryptionProfile.Aes128GcmEcdhEsHkdfV1, XmlContentEncryptionAlgorithm.Aes128Gcm, XmlLegacyAlgorithmUris.Stage2Aes128Gcm, XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap, XmlAlgorithmSecurityTier.LegacyCompat),
        ];

        foreach ((XmlEncryptionProfile core, XmlContentEncryptionAlgorithm contentAlg, string contentUri, XmlKeyManagementAlgorithm kmAlg, XmlAlgorithmSecurityTier expectedTier) in algCases)
        {
            foreach ((XmlEncryptionMode mode, XmlTargetSelector encSel) in new[] { (XmlEncryptionMode.Element, encDataElemSel), (XmlEncryptionMode.Content, encDataContentSel) })
            {
                byte[] encByCore = StxXmlEnc.Encrypt(
                    xml, secretSel, mode, XmlEncryptionRecipient.FromEcdhPublicKey(ecdhKey, "ecdh-k1"),
                    new XmlEncryptionOptions { Profile = core });
                using (DecryptedXmlResult dec = StxXmlEnc.Decrypt(
                    encByCore, encSel, StaticKeyMaterialResolver.FromEcdh(ecdhKey, "ecdh-k1"),
                    new XmlDecryptionOptions { Profile = mirror }))
                {
                    Assert.Equal(expectedTier, dec.SecurityTier);
                    Assert.Contains("mirror-ecdh", Encoding.UTF8.GetString(dec.ToDecryptedUtf8Bytes()), StringComparison.Ordinal);
                }

                byte[] encByMirror = StxXmlEnc.Encrypt(
                    xml, secretSel, mode, XmlEncryptionRecipient.FromEcdhPublicKey(ecdhKey, "ecdh-k1"),
                    new XmlEncryptionOptions
                    {
                        Profile = mirror,
                        ContentEncryptionAlgorithm = contentAlg,
                        ContentEncryptionAlgorithmUri = contentUri,
                        KeyManagementAlgorithm = kmAlg,
                    });
                using (DecryptedXmlResult dec = StxXmlEnc.Decrypt(
                    encByMirror, encSel, StaticKeyMaterialResolver.FromEcdh(ecdhKey, "ecdh-k1"),
                    new XmlDecryptionOptions { Profile = core }))
                {
                    Assert.Contains("mirror-ecdh", Encoding.UTF8.GetString(dec.ToDecryptedUtf8Bytes()), StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public void Stage2ClassicalMirrorDetachedEncryption_Matches_Detached_Profiles()
    {
        XmlEncryptionProfile mirror = XmlLegacyProfiles.Stage2ClassicalMirrorDetachedEncryption;

        Assert.True(mirror.AllowDetachedCipherReference);
        Assert.False(mirror.AllowElementReplacement);
        Assert.False(mirror.AllowContentReplacement);
        Assert.True(mirror.IsContentEncryptionAlgorithmUriAllowed(XmlSecurityAlgorithmUris.Aes256Gcm));
        Assert.True(mirror.IsContentEncryptionAlgorithmUriAllowed(XmlLegacyAlgorithmUris.Stage2Aes128Gcm));
        Assert.Contains(XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256, mirror.AllowedKeyManagementAlgorithms);
        Assert.Contains(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap, mirror.AllowedKeyManagementAlgorithms);
        Assert.True(mirror.KeyConstraints.IsEcCurveAllowed(XmlEcCurve.NistP256));

        using X509Certificate2 rsa2048 = CreateRsaCert("CN=m-det-rsa.example.invalid", 2048);
        using ECDiffieHellman ecdhKey = CreateEcdhP256Key();
        byte[] payload = "detached-mirror-binary-payload"u8.ToArray();

        // RSA-OAEP-SHA256 + AES-256-GCM cross-interop
        using (DetachedEncryptedBinaryResult encCore = StxXmlEnc.EncryptDetachedBinary(
            payload, "cid:doc-1@example.invalid", "application/octet-stream",
            XmlEncryptionRecipient.FromCertificate(rsa2048, "det-rsa"),
            new XmlEncryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1 }))
        {
            IReadOnlyList<DetachedEncryptedDataDescriptor> descs = StxXmlEnc.ParseDetachedEncryptedDataDescriptors(
                encCore.EncryptedDataXmlUtf8.Span, parentElementPath: null, options: new XmlDecryptionOptions { Profile = mirror });
            using DetachedDecryptedBinaryResult dec = StxXmlEnc.DecryptDetachedBinary(
                encCore.CipherPayload.Span, descs[0], StaticKeyMaterialResolver.FromCertificate(rsa2048, "det-rsa"),
                new XmlDecryptionOptions { Profile = mirror });
            Assert.Equal(payload, dec.Plaintext.ToArray());
        }

        using (DetachedEncryptedBinaryResult encMirrorRsa = StxXmlEnc.EncryptDetachedBinary(
            payload, "cid:doc-2@example.invalid", "application/octet-stream",
            XmlEncryptionRecipient.FromCertificate(rsa2048, "det-rsa"),
            new XmlEncryptionOptions { Profile = mirror }))
        {
            IReadOnlyList<DetachedEncryptedDataDescriptor> descs = StxXmlEnc.ParseDetachedEncryptedDataDescriptors(
                encMirrorRsa.EncryptedDataXmlUtf8.Span, parentElementPath: null, options: new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1 });
            using DetachedDecryptedBinaryResult dec = StxXmlEnc.DecryptDetachedBinary(
                encMirrorRsa.CipherPayload.Span, descs[0], StaticKeyMaterialResolver.FromCertificate(rsa2048, "det-rsa"),
                new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1 });
            Assert.Equal(payload, dec.Plaintext.ToArray());
        }

        // ECDH-ES P-256 + AES-256-GCM cross-interop
        using (DetachedEncryptedBinaryResult encCoreEcdh = StxXmlEnc.EncryptDetachedBinary(
            payload, "cid:doc-3@example.invalid", "application/octet-stream",
            XmlEncryptionRecipient.FromEcdhPublicKey(ecdhKey, "det-ecdh"),
            new XmlEncryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1 }))
        {
            IReadOnlyList<DetachedEncryptedDataDescriptor> descs = StxXmlEnc.ParseDetachedEncryptedDataDescriptors(
                encCoreEcdh.EncryptedDataXmlUtf8.Span, parentElementPath: null, options: new XmlDecryptionOptions { Profile = mirror });
            using DetachedDecryptedBinaryResult dec = StxXmlEnc.DecryptDetachedBinary(
                encCoreEcdh.CipherPayload.Span, descs[0], StaticKeyMaterialResolver.FromEcdh(ecdhKey, "det-ecdh"),
                new XmlDecryptionOptions { Profile = mirror });
            Assert.Equal(payload, dec.Plaintext.ToArray());
        }

        using (DetachedEncryptedBinaryResult encMirrorEcdh = StxXmlEnc.EncryptDetachedBinary(
            payload, "cid:doc-4@example.invalid", "application/octet-stream",
            XmlEncryptionRecipient.FromEcdhPublicKey(ecdhKey, "det-ecdh"),
            new XmlEncryptionOptions { Profile = mirror, KeyManagementAlgorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap }))
        {
            IReadOnlyList<DetachedEncryptedDataDescriptor> descs = StxXmlEnc.ParseDetachedEncryptedDataDescriptors(
                encMirrorEcdh.EncryptedDataXmlUtf8.Span, parentElementPath: null, options: new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1 });
            using DetachedDecryptedBinaryResult dec = StxXmlEnc.DecryptDetachedBinary(
                encMirrorEcdh.CipherPayload.Span, descs[0], StaticKeyMaterialResolver.FromEcdh(ecdhKey, "det-ecdh"),
                new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1 });
            Assert.Equal(payload, dec.Plaintext.ToArray());
        }

        // Stage-2 AES-128-GCM detached roundtrip (RSA & ECDH)
        foreach ((XmlEncryptionRecipient Rec, IXmlKeyMaterialResolver Resolver, XmlKeyManagementAlgorithm Km) in new[]
        {
            (XmlEncryptionRecipient.FromCertificate(rsa2048, "det-rsa128"), StaticKeyMaterialResolver.FromCertificate(rsa2048, "det-rsa128"), XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256),
            (XmlEncryptionRecipient.FromEcdhPublicKey(ecdhKey, "det-ecdh128"), StaticKeyMaterialResolver.FromEcdh(ecdhKey, "det-ecdh128"), XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap),
        })
        {
            using DetachedEncryptedBinaryResult enc128 = StxXmlEnc.EncryptDetachedBinary(
                payload, "cid:doc-128@example.invalid", "application/octet-stream", Rec,
                new XmlEncryptionOptions
                {
                    Profile = mirror,
                    ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes128Gcm,
                    ContentEncryptionAlgorithmUri = XmlLegacyAlgorithmUris.Stage2Aes128Gcm,
                    KeyManagementAlgorithm = Km,
                });
            IReadOnlyList<DetachedEncryptedDataDescriptor> descs = StxXmlEnc.ParseDetachedEncryptedDataDescriptors(
                enc128.EncryptedDataXmlUtf8.Span, parentElementPath: null, options: new XmlDecryptionOptions { Profile = mirror });
            using DetachedDecryptedBinaryResult dec = StxXmlEnc.DecryptDetachedBinary(
                enc128.CipherPayload.Span, descs[0], Resolver,
                new XmlDecryptionOptions { Profile = mirror });
            Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, dec.SecurityTier);
            Assert.Equal(payload, dec.Plaintext.ToArray());
        }
    }
}
