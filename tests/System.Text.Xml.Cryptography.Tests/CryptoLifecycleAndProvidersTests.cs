using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Cryptography;
using Xunit;

namespace SystemTextXml.Cryptography.Tests;

public sealed class CryptoLifecycleAndProvidersTests
{
    private const string CustomSigUri = "urn:stx:test:custom-sig-v1";
    private const string CustomDigUri = "urn:stx:test:custom-dig-sha384";
    private const string CustomKmUri = "urn:stx:test:custom-km-wrap";
    private const string CustomEncUri = "urn:stx:test:custom-enc-gcm";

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

    [Fact]
    public void Stage2_presets_carry_deprecated_lifecycle_metadata()
    {
        var props = new[]
        {
            typeof(XmlSignatureProfile).GetProperty(nameof(XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1)),
            typeof(XmlSignatureProfile).GetProperty(nameof(XmlSignatureProfile.EnvelopedRsaSha256C14n11V1)),
            typeof(XmlSignatureProfile).GetProperty(nameof(XmlSignatureProfile.Saml2EnvelopedRsaSha256V1)),
            typeof(XmlSignatureProfile).GetProperty(nameof(XmlSignatureProfile.EnvelopedEcdsaSha256ExcC14nV1)),
            typeof(XmlSignatureProfile).GetProperty(nameof(XmlSignatureProfile.EnvelopedRsaPssSha256ExcC14nV1)),
            typeof(XmlSignatureProfile).GetProperty(nameof(XmlSignatureProfile.MultiReferenceModernExcC14nV1)),
            typeof(XmlEncryptionProfile).GetProperty(nameof(XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1)),
            typeof(XmlEncryptionProfile).GetProperty(nameof(XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1)),
            typeof(XmlEncryptionProfile).GetProperty(nameof(XmlEncryptionProfile.Aes128GcmEcdhEsHkdfV1)),
        };

        foreach (var prop in props)
        {
            Assert.NotNull(prop);
            var attr = prop!.GetCustomAttributes(typeof(XmlAlgorithmLifecycleAttribute), inherit: false)
                .Cast<XmlAlgorithmLifecycleAttribute>()
                .SingleOrDefault();
            Assert.NotNull(attr);
            Assert.Equal(XmlCryptoLifecycleStage.Deprecated, attr!.Stage);
            Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, attr.SecurityTier);
            Assert.False(string.IsNullOrWhiteSpace(attr.Replacement));
        }

        Assert.Equal(XmlAlgorithmSecurityTier.ClassicalStrong, XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1.SecurityTier);
        Assert.Equal(XmlCryptoLifecycleStage.Active, XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1.LifecycleStage);
        Assert.Equal(3072, XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1.MinimumRsaKeySizeBits);
        Assert.DoesNotContain(XmlEcCurve.NistP256, XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1.AllowedEcCurves);
    }

    [Fact]
    public void LifecycleAttribute_supports_LegacyMirror_and_annotates_core_crypto_enums()
    {
        var sample = new XmlAlgorithmLifecycleAttribute(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat)
        {
            Replacement = "Strict",
            LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorSignature",
            TargetEvictionVersion = "2.0",
        };
        Assert.Equal("System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2ClassicalMirrorSignature", sample.LegacyMirror);

        (Type EnumType, string Name, XmlCryptoLifecycleStage Stage, XmlAlgorithmSecurityTier Tier, string Replacement)[] expected =
        [
            (typeof(XmlEcCurve), nameof(XmlEcCurve.NistP256), XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, nameof(XmlEcCurve.NistP384)),
            (typeof(XmlSignatureAlgorithm), nameof(XmlSignatureAlgorithm.EcdsaSha256), XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, nameof(XmlSignatureAlgorithm.EcdsaSha384)),
            (typeof(XmlContentEncryptionAlgorithm), nameof(XmlContentEncryptionAlgorithm.Aes128Gcm), XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, nameof(XmlContentEncryptionAlgorithm.Aes256Gcm)),
            (typeof(XmlKeyManagementAlgorithm), nameof(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap), XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, nameof(XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap)),
            (typeof(XmlKeyManagementAlgorithm), nameof(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap), XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, nameof(XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap)),
            (typeof(XmlSignatureAlgorithm), nameof(XmlSignatureAlgorithm.RsaSha256), XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.ClassicalStrong, nameof(XmlSignatureAlgorithm.RsaPssSha384)),
            (typeof(XmlSignatureAlgorithm), nameof(XmlSignatureAlgorithm.RsaSha384), XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.ClassicalStrong, nameof(XmlSignatureAlgorithm.RsaPssSha384)),
            (typeof(XmlSignatureAlgorithm), nameof(XmlSignatureAlgorithm.RsaSha512), XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.ClassicalStrong, nameof(XmlSignatureAlgorithm.RsaPssSha512)),
        ];

        foreach ((Type enumType, string name, XmlCryptoLifecycleStage stage, XmlAlgorithmSecurityTier tier, string replacement) in expected)
        {
            var field = enumType.GetField(name);
            Assert.NotNull(field);
            var attr = field!.GetCustomAttributes(typeof(XmlAlgorithmLifecycleAttribute), inherit: false)
                .Cast<XmlAlgorithmLifecycleAttribute>()
                .SingleOrDefault();
            Assert.NotNull(attr);
            Assert.Equal(stage, attr!.Stage);
            Assert.Equal(tier, attr.SecurityTier);
            Assert.Equal(replacement, attr.Replacement);
            Assert.Equal("2.0", attr.TargetEvictionVersion);
        }
    }

    [Fact]
    public void StrictClassical_enveloped_accepts_Rsa3072_and_P384_and_rejects_Rsa2048_and_P256()
    {
        byte[] xml = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:strict\" Id=\"d1\"><Body>hello</Body></Doc>");
        XmlTargetSelector target = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:strict"), XmlIdAttributeRule.Id);

        using X509Certificate2 rsa3072 = CreateRsaCert("CN=rsa3072", 3072);
        using X509Certificate2 rsa2048 = CreateRsaCert("CN=rsa2048", 2048);
        using X509Certificate2 p384 = CreateEcCert("CN=p384", ECCurve.NamedCurves.nistP384, HashAlgorithmName.SHA384);
        using X509Certificate2 p256 = CreateEcCert("CN=p256", ECCurve.NamedCurves.nistP256, HashAlgorithmName.SHA256);

        // RSA-3072 PSS-SHA384 succeeds
        byte[] signedRsa = XmlEnvelopedSignature.Sign(
            xml, target, XmlSigningCredentials.FromCertificate(rsa3072),
            new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1 });
        using (VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(
            signedRsa, target, new PinnedCertificateTrustPolicy([rsa3072]),
            new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1 }))
        {
            Assert.Equal(XmlSecurityAlgorithmUris.RsaPssSha384, ver.AlgorithmUri);
            Assert.Equal(XmlSecurityAlgorithmUris.Sha384, ver.DigestAlgorithmUri);
            Assert.Equal(XmlAlgorithmSecurityTier.ClassicalStrong, ver.SecurityTier);
        }

        // P-384 ECDSA-SHA384 succeeds
        byte[] signedEc = XmlEnvelopedSignature.Sign(
            xml, target, XmlSigningCredentials.FromCertificate(p384),
            new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedEcdsaSha384ExcC14nV1 });
        using (VerifiedXmlSelection verEc = XmlEnvelopedSignature.Verify(
            signedEc, target, new PinnedCertificateTrustPolicy([p384]),
            new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedEcdsaSha384ExcC14nV1 }))
        {
            Assert.Equal(XmlSecurityAlgorithmUris.EcdsaSha384, verEc.AlgorithmUri);
            Assert.Equal(XmlAlgorithmSecurityTier.ClassicalStrong, verEc.SecurityTier);
        }

        // RSA-2048 rejected under StrictClassical
        Assert.Throws<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(
            xml, target, XmlSigningCredentials.FromCertificate(rsa2048),
            new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1 }));

        // P-256 rejected under StrictClassical
        Assert.Throws<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(
            xml, target, XmlSigningCredentials.FromCertificate(p256),
            new XmlSigningOptions
            {
                Profile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1,
                SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha256,
            }));
    }

    [Theory]
    [InlineData(384)]
    [InlineData(521)]
    public void StrictClassical_ecdh_hkdf_sha384_and_sha512_roundtrip_and_reject_P256(int curveBits)
    {
        ECCurve curve = curveBits == 384 ? ECCurve.NamedCurves.nistP384 : ECCurve.NamedCurves.nistP521;
        XmlKeyManagementAlgorithm kmAlg = curveBits == 384
            ? XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap
            : XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap;

        byte[] xml = Encoding.UTF8.GetBytes("<Secret xmlns=\"urn:enc\">classified</Secret>");
        XmlTargetSelector target = XmlTargetSelector.WholeDocument;
        XmlTargetSelector encSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace));

        using var recipient = ECDiffieHellman.Create(curve);
        byte[] enc = XmlEncryption.Encrypt(
            xml, target, XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromEcdhPublicKey(recipient, "rec"),
            new XmlEncryptionOptions
            {
                Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfSha384V1,
                KeyManagementAlgorithm = kmAlg,
            });

        using (DecryptedXmlResult dec = XmlEncryption.Decrypt(
            enc, encSel, StaticEcdhDecryptionKeyResolver.FromEcdh(recipient, "rec"),
            new XmlDecryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfSha384V1 }))
        {
            Assert.Equal(xml, dec.ToDecryptedUtf8Bytes());
            Assert.Equal(XmlSecurityAlgorithmUris.Aes256Gcm, dec.ContentEncryptionAlgorithmUri);
            Assert.Equal(XmlSecurityAlgorithmUris.EcdhEs, dec.KeyManagementAlgorithmUri);
        }

        // Detached binary round-trip with HKDF-SHA384/512
        byte[] raw = Encoding.UTF8.GetBytes("detached-strict-payload");
        using DetachedEncryptedBinaryResult detEnc = XmlEncryption.EncryptDetachedBinary(
            raw, "cid:strict@example.invalid", "http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Content-Only",
            XmlEncryptionRecipient.FromEcdhPublicKey(recipient, "det"),
            new XmlEncryptionOptions
            {
                Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfSha384V1,
                KeyManagementAlgorithm = kmAlg,
            });
        IReadOnlyList<DetachedEncryptedDataDescriptor> descriptors = XmlEncryption.ParseDetachedEncryptedDataDescriptors(
            detEnc.EncryptedDataXmlUtf8.Span,
            options: new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfSha384V1 });
        using DetachedDecryptedBinaryResult detDec = XmlEncryption.DecryptDetachedBinary(
            detEnc.CipherPayload.Span, descriptors[0],
            StaticKeyMaterialResolver.FromEcdh(recipient, "det"),
            new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfSha384V1 });
        Assert.Equal(raw, detDec.Plaintext.ToArray());

        // P-256 rejected under StrictClassical ECDH-ES
        using var p256 = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<XmlSecurityException>(() => XmlEncryption.Encrypt(
            xml, target, XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromEcdhPublicKey(p256, "weak"),
            new XmlEncryptionOptions
            {
                Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfSha384V1,
                KeyManagementAlgorithm = kmAlg,
            }));
    }

    [Fact]
    public async Task Custom_uri_providers_replace_allowlists_without_enum_leak_and_enforce_digest_length()
    {
        using X509Certificate2 cert = CreateRsaCert("CN=custom-provider", 3072);
        var providerSet = XmlCryptoProviderSet.Empty
            .WithSignatureProvider(new TestRsaPssAliasSigProvider())
            .WithDigestProvider(new TestSha384AliasDigestProvider());

        // Replacing allowedSignatureAlgorithmUris with disjoint [CustomSigUri] must NOT leak built-in RsaSha256
        // and must default OutboundSignatureAlgorithmUri to CustomSigUri without throwing!
        XmlSignatureProfile customProfile = XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1.WithCryptoProviders(
            providerSet,
            allowedSignatureAlgorithmUris: [CustomSigUri],
            allowedDigestAlgorithmUris: [CustomDigUri]);

        Assert.Equal(CustomSigUri, customProfile.OutboundSignatureAlgorithmUri);
        Assert.Equal(CustomDigUri, customProfile.OutboundDigestAlgorithmUri);
        Assert.False(customProfile.IsSignatureAlgorithmAllowed(XmlSecurityAlgorithmUris.RsaSha256, out _));
        Assert.False(customProfile.IsDigestAlgorithmAllowed(XmlSecurityAlgorithmUris.Sha256, out _));

        byte[] xml = Encoding.UTF8.GetBytes("<Payload xmlns=\"urn:prov\" Id=\"p1\"><Data>42</Data></Payload>");
        XmlTargetSelector target = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Payload", "urn:prov"), XmlIdAttributeRule.Id);

        byte[] signed = XmlEnvelopedSignature.Sign(
            xml, target, XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions { Profile = customProfile });

        using (VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(
            signed, target, new PinnedCertificateTrustPolicy([cert]),
            new XmlVerificationOptions { Profile = customProfile }))
        {
            Assert.Equal(CustomSigUri, ver.AlgorithmUri);
            Assert.Equal(CustomDigUri, ver.DigestAlgorithmUri);
            Assert.Equal(XmlAlgorithmSecurityTier.PostQuantum, ver.SecurityTier);
        }

        // Built-in RSA-SHA256 signed document must be REJECTED by the custom-only profile (regression for Bug #1!)
        byte[] rsaSigned = XmlEnvelopedSignature.Sign(xml, target, XmlSigningCredentials.FromCertificate(cert));
        Assert.Throws<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(
            rsaSigned, target, new PinnedCertificateTrustPolicy([cert]),
            new XmlVerificationOptions { Profile = customProfile }));

        // Truncated custom digest must fail closed with STX_SEC_INVALID_DIGEST_LENGTH (regression for Bug #3!)
        string tampered = Encoding.UTF8.GetString(signed);
        int dStart = tampered.IndexOf("<DigestValue>", StringComparison.Ordinal) + "<DigestValue>".Length;
        int dEnd = tampered.IndexOf("</DigestValue>", dStart, StringComparison.Ordinal);
        byte[] badDigestXml = Encoding.UTF8.GetBytes(tampered[..dStart] + Convert.ToBase64String([0x01]) + tampered[dEnd..]);
        XmlSecurityException ex = Assert.Throws<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(
            badDigestXml, target, new PinnedCertificateTrustPolicy([cert]),
            new XmlVerificationOptions { Profile = customProfile }));
        Assert.Equal("STX_SEC_INVALID_DIGEST_LENGTH", ex.FailureCode);

        // Multi-reference custom provider + truncated digest rejection
        XmlSignatureProfile multiCustom = XmlSignatureProfile.MultiReferenceStrictClassicalExcC14nV1.WithCryptoProviders(
            providerSet,
            allowedSignatureAlgorithmUris: [CustomSigUri],
            allowedDigestAlgorithmUris: [CustomDigUri]);
        byte[] multiDoc = Encoding.UTF8.GetBytes("<Env xmlns=\"urn:prov\"><Body Id=\"b1\">ok</Body><Hdr Id=\"h1\">hdr</Hdr></Env>");
        XmlTargetSelector bodySel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Body", "urn:prov"), XmlIdAttributeRule.Id, [new XmlExpandedName("Env", "urn:prov")]);
        XmlTargetSelector hdrSel = XmlTargetSelector.ForElement(new XmlExpandedName("Hdr", "urn:prov"), [new XmlExpandedName("Env", "urn:prov")]);
        byte[] multiSigned = await XmlStreamingSignature.SignMultiReferenceAsync(
            multiDoc, [bodySel], hdrSel, XmlSigningCredentials.FromCertificate(cert),
            options: new XmlSigningOptions { Profile = multiCustom });

        using (VerifiedXmlSignatureBundle bundle = XmlStreamingSignature.VerifyMultiReference(
            multiSigned, [XmlExpectedReference.ForIdentifiedElement(bodySel)], hdrSel,
            new PinnedCertificateTrustPolicy([cert]),
            new XmlVerificationOptions { Profile = multiCustom }))
        {
            Assert.Equal(CustomSigUri, bundle.AlgorithmUri);
            Assert.Equal(XmlAlgorithmSecurityTier.PostQuantum, bundle.SecurityTier);
            Assert.Equal(CustomDigUri, bundle.References[0].DigestAlgorithmUri);
        }

        string mTampered = Encoding.UTF8.GetString(multiSigned);
        int mdStart = mTampered.IndexOf("<DigestValue>", StringComparison.Ordinal) + "<DigestValue>".Length;
        int mdEnd = mTampered.IndexOf("</DigestValue>", mdStart, StringComparison.Ordinal);
        byte[] badMulti = Encoding.UTF8.GetBytes(mTampered[..mdStart] + Convert.ToBase64String([0xAA, 0xBB]) + mTampered[mdEnd..]);
        XmlSecurityException multiEx = Assert.Throws<XmlSecurityException>(() => XmlStreamingSignature.VerifyMultiReference(
            badMulti, [XmlExpectedReference.ForIdentifiedElement(bodySel)], hdrSel,
            new PinnedCertificateTrustPolicy([cert]),
            new XmlVerificationOptions { Profile = multiCustom }));
        Assert.Equal("STX_SEC_INVALID_DIGEST_LENGTH", multiEx.FailureCode);
    }

    [Fact]
    public void Key_rotation_verify_reports_security_tier_from_matched_certificate_not_first_candidate()
    {
        // Regression test for Bug #2: first trusted candidate is RSA-2048 (LegacyCompat),
        // second candidate is the actual RSA-3072 signer (ClassicalStrong).
        using X509Certificate2 oldRsa2048 = CreateRsaCert("CN=old-2048", 2048);
        using X509Certificate2 newRsa3072 = CreateRsaCert("CN=new-3072", 3072);

        byte[] xml = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:rot\" Id=\"r1\">data</Doc>");
        XmlTargetSelector target = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:rot"), XmlIdAttributeRule.Id);
        // Sign with an enveloped profile that permits both RSA-2048 and RSA-3072 so old candidate passes EvaluateSigner.
        var rotationProfile = new XmlSignatureProfile(
            name: "test-rotation",
            allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaPssSha384],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha384],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: 2048);

        byte[] signedEnv = XmlEnvelopedSignature.Sign(
            xml, target, XmlSigningCredentials.FromCertificate(newRsa3072),
            new XmlSigningOptions { Profile = rotationProfile });

        var trustPolicy = new OrderedTrustPolicy([oldRsa2048, newRsa3072]);
        using VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(
            signedEnv, target, trustPolicy,
            new XmlVerificationOptions { Profile = rotationProfile });

        Assert.Equal(XmlAlgorithmSecurityTier.ClassicalStrong, ver.SecurityTier);
    }

    [Fact]
    public void Custom_encryption_and_key_management_providers_roundtrip_inline_and_detached()
    {
        using X509Certificate2 cert = CreateRsaCert("CN=custom-enc", 3072);
        var encProviders = XmlCryptoProviderSet.Empty
            .WithContentEncryptionProvider(new TestAes256GcmAliasProvider())
            .WithKeyManagementProvider(new TestRsaOaepAliasProvider());

        XmlEncryptionProfile inlineProfile = XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1.WithCryptoProviders(
            encProviders,
            allowedContentEncryptionAlgorithmUris: [CustomEncUri],
            allowedKeyManagementAlgorithmUris: [CustomKmUri]);
        XmlEncryptionProfile detachedProfile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256StrictClassicalV1.WithCryptoProviders(
            encProviders,
            allowedContentEncryptionAlgorithmUris: [CustomEncUri],
            allowedKeyManagementAlgorithmUris: [CustomKmUri]);

        byte[] xml = Encoding.UTF8.GetBytes("<Payload xmlns=\"urn:cenc\">secret</Payload>");
        byte[] enc = XmlEncryption.Encrypt(
            xml, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromCertificate(cert, "k1"),
            new XmlEncryptionOptions { Profile = inlineProfile });

        XmlTargetSelector encSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace));
        using (DecryptedXmlResult dec = XmlEncryption.Decrypt(
            enc, encSel, StaticKeyMaterialResolver.FromCertificate(cert, "k1"),
            new XmlDecryptionOptions { Profile = inlineProfile }))
        {
            Assert.Equal(xml, dec.ToDecryptedUtf8Bytes());
            Assert.Equal(CustomEncUri, dec.ContentEncryptionAlgorithmUri);
            Assert.Equal(CustomKmUri, dec.KeyManagementAlgorithmUri);
            Assert.Equal(XmlAlgorithmSecurityTier.PostQuantum, dec.SecurityTier);
        }

        // Detached custom provider round-trip
        byte[] raw = Encoding.UTF8.GetBytes("custom-detached-bytes");
        using DetachedEncryptedBinaryResult detEnc = XmlEncryption.EncryptDetachedBinary(
            raw, "cid:c1@example.invalid", "http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Content-Only",
            XmlEncryptionRecipient.FromCertificate(cert, "k1"),
            new XmlEncryptionOptions { Profile = detachedProfile });
        IReadOnlyList<DetachedEncryptedDataDescriptor> descs = XmlEncryption.ParseDetachedEncryptedDataDescriptors(
            detEnc.EncryptedDataXmlUtf8.Span,
            options: new XmlDecryptionOptions { Profile = detachedProfile });
        Assert.Equal(CustomEncUri, descs[0].ContentEncryptionAlgorithmUri);
        Assert.Equal(CustomKmUri, descs[0].KeyManagementAlgorithmUri);
        using DetachedDecryptedBinaryResult detDec = XmlEncryption.DecryptDetachedBinary(
            detEnc.CipherPayload.Span, descs[0],
            StaticKeyMaterialResolver.FromCertificate(cert, "k1"),
            new XmlDecryptionOptions { Profile = detachedProfile });
        Assert.Equal(raw, detDec.Plaintext.ToArray());
        Assert.Equal(XmlAlgorithmSecurityTier.PostQuantum, detDec.SecurityTier);
    }

    [Fact]
    public void KeyInfoMatcher_parses_DEREncodedKeyValue_and_invokes_custom_keyinfo_parser()
    {
        using RSA rsa3072 = RSA.Create(3072);
        using RSA rsa2048 = RSA.Create(2048);
        byte[] spki3072 = rsa3072.ExportSubjectPublicKeyInfo();
        byte[] spki2048 = rsa2048.ExportSubjectPublicKeyInfo();

        byte[] derKeyInfo3072 = Encoding.UTF8.GetBytes(
            $"<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:KeyValue><dsig11:DEREncodedKeyValue xmlns:dsig11=\"http://www.w3.org/2009/xmldsig11#\">{Convert.ToBase64String(spki3072)}</dsig11:DEREncodedKeyValue></ds:KeyValue></ds:KeyInfo>");
        XmlParsedKeyInfo parsed = XmlKeyInfoMatcher.ParseKeyInfo(derKeyInfo3072, null, XmlKeyConstraintPolicy.StrictClassical);
        Assert.Equal(spki3072, parsed.SubjectPublicKeyInfo.ToArray());

        byte[] derKeyInfo2048 = Encoding.UTF8.GetBytes(
            $"<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:KeyValue><dsig11:DEREncodedKeyValue xmlns:dsig11=\"http://www.w3.org/2009/xmldsig11#\">{Convert.ToBase64String(spki2048)}</dsig11:DEREncodedKeyValue></ds:KeyValue></ds:KeyInfo>");
        Assert.Throws<XmlSecurityException>(() => XmlKeyInfoMatcher.ParseKeyInfo(derKeyInfo2048, null, XmlKeyConstraintPolicy.StrictClassical));

        // Regression test for Bug #4: custom IXmlKeyInfoParser wired through XmlCryptoProviderSet
        var customParser = new TestKeyInfoParser(spki3072);
        XmlCryptoProviderSet providers = XmlCryptoProviderSet.Empty.WithKeyInfoParser(customParser);
        byte[] customKeyInfo = Encoding.UTF8.GetBytes(
            $"<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><stx:CustomKey xmlns:stx=\"urn:stx:test\">{Convert.ToBase64String(spki3072)}</stx:CustomKey></ds:KeyInfo>");
        XmlParsedKeyInfo customParsed = XmlKeyInfoMatcher.ParseKeyInfo(customKeyInfo, null, XmlKeyConstraintPolicy.StrictClassical, providers);
        Assert.True(customParser.WasCalled);
        Assert.Equal(spki3072, customParsed.SubjectPublicKeyInfo.ToArray());
    }

    [Fact]
    public void Default_trust_policy_fails_closed_on_custom_algorithm_without_override()
    {
        using X509Certificate2 cert = CreateRsaCert("CN=default-trust", 3072);
        var providerSet = XmlCryptoProviderSet.Empty
            .WithSignatureProvider(new TestRsaPssAliasSigProvider())
            .WithDigestProvider(new TestSha384AliasDigestProvider());
        XmlSignatureProfile customProfile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1.WithCryptoProviders(
            providerSet,
            allowedSignatureAlgorithmUris: [CustomSigUri],
            allowedDigestAlgorithmUris: [CustomDigUri]);

        byte[] xml = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:dt\" Id=\"d1\">x</Doc>");
        XmlTargetSelector target = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:dt"), XmlIdAttributeRule.Id);
        byte[] signed = XmlEnvelopedSignature.Sign(xml, target, XmlSigningCredentials.FromCertificate(cert), new XmlSigningOptions { Profile = customProfile });

        // OrderedTrustPolicy only implements the 3-arg EvaluateSigner; default 1-arg EvaluateSigner must fail closed!
        XmlSecurityException ex = Assert.Throws<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(
            signed, target, new OrderedTrustPolicy([cert]), new XmlVerificationOptions { Profile = customProfile }));
        Assert.Equal("STX_TRUST_ALGORITHM_UNSUPPORTED", ex.FailureCode);
    }

    [Fact]
    public void BuildEncryptedData_matches_content_uri_key_length_and_rejects_mismatched_keymgmt_uri()
    {
        using X509Certificate2 cert = CreateRsaCert("CN=enc-mismatch", 3072);
        var mixedProfile = new XmlEncryptionProfile(
            name: "test-mixed",
            allowedContentEncryptionAlgorithms: [XmlContentEncryptionAlgorithm.Aes256Gcm, XmlContentEncryptionAlgorithm.Aes128Gcm],
            allowedKeyManagementAlgorithms: [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256, XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap],
            minimumRsaKeySizeBits: 3072,
            allowElementReplacement: true,
            allowContentReplacement: true);

        byte[] xml = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:mm\">secret</Doc>");
        // Specifying ContentEncryptionAlgorithmUri = Aes128Gcm without changing enum must use 16-byte key and decrypt cleanly
        byte[] enc128 = XmlEncryption.Encrypt(
            xml, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromCertificate(cert, "k1"),
            new XmlEncryptionOptions
            {
                Profile = mixedProfile,
                ContentEncryptionAlgorithmUri = XmlSecurityAlgorithmUris.Aes128Gcm,
            });
        XmlTargetSelector encSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace));
        using (DecryptedXmlResult dec = XmlEncryption.Decrypt(
            enc128, encSel, StaticKeyMaterialResolver.FromCertificate(cert, "k1"),
            new XmlDecryptionOptions { Profile = mixedProfile }))
        {
            Assert.Equal(xml, dec.ToDecryptedUtf8Bytes());
            Assert.Equal(XmlSecurityAlgorithmUris.Aes128Gcm, dec.ContentEncryptionAlgorithmUri);
        }

        // Specifying mismatched KeyManagementAlgorithmUri (EcdhEs URI with default RSA-OAEP enum) must fail closed
        Assert.Throws<XmlSecurityException>(() => XmlEncryption.Encrypt(
            xml, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromCertificate(cert, "k1"),
            new XmlEncryptionOptions
            {
                Profile = mixedProfile,
                KeyManagementAlgorithmUri = XmlSecurityAlgorithmUris.EcdhEs,
            }));
    }

    [Fact]
    public void WithKeyConstraints_recomputes_security_tier_and_lifecycle_stage()
    {
        XmlSignatureProfile upgraded = XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1.WithKeyConstraints(XmlKeyConstraintPolicy.StrictClassical);
        Assert.Equal(XmlAlgorithmSecurityTier.ClassicalStrong, upgraded.SecurityTier);
        Assert.Equal(XmlCryptoLifecycleStage.Active, upgraded.LifecycleStage);

        XmlSignatureProfile downgraded = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1.WithKeyConstraints(XmlKeyConstraintPolicy.Default);
        Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, downgraded.SecurityTier);
        Assert.Equal(XmlCryptoLifecycleStage.Deprecated, downgraded.LifecycleStage);

        XmlEncryptionProfile encUpgraded = XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1.WithKeyConstraints(XmlKeyConstraintPolicy.StrictClassical);
        Assert.Equal(XmlAlgorithmSecurityTier.ClassicalStrong, encUpgraded.SecurityTier);
        Assert.Equal(XmlCryptoLifecycleStage.Active, encUpgraded.LifecycleStage);

        XmlEncryptionProfile encDowngraded = XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1.WithKeyConstraints(XmlKeyConstraintPolicy.Default);
        Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, encDowngraded.SecurityTier);
        Assert.Equal(XmlCryptoLifecycleStage.Deprecated, encDowngraded.LifecycleStage);
    }

    private sealed class OrderedTrustPolicy(IReadOnlyList<X509Certificate2> certs) : IXmlSignerTrustPolicy
    {
        public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint untrustedHint) => certs;
        public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits) =>
            XmlTrustDecision.Trusted(new XmlVerifiedSigner(verifiedCertificate.Subject, verifiedCertificate.GetCertHashString(HashAlgorithmName.SHA256), new DateTimeOffset(verifiedCertificate.NotBefore.ToUniversalTime(), TimeSpan.Zero), new DateTimeOffset(verifiedCertificate.NotAfter.ToUniversalTime(), TimeSpan.Zero)));
    }

    private sealed class TestRsaPssAliasSigProvider : IXmlSignatureAlgorithmProvider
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
            RSA key = credentials.AcquireRsaHandle(out bool dispose);
            try { return key.SignData(canonicalSignedInfo, HashAlgorithmName.SHA384, RSASignaturePadding.Pss); }
            finally { if (dispose) key.Dispose(); }
        }
        public bool Verify(ReadOnlySpan<byte> canonicalSignedInfo, ReadOnlySpan<byte> signatureBytes, string algorithmUri, X509Certificate2 signerCertificate, XmlSignatureMethodParameters? parameters = null)
        {
            using RSA? rsa = signerCertificate.GetRSAPublicKey();
            return rsa is not null && rsa.VerifyData(canonicalSignedInfo, signatureBytes, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        }
    }

    private sealed class TestSha384AliasDigestProvider : IXmlDigestAlgorithmProvider
    {
        public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; } =
            [new XmlAlgorithmUri(CustomDigUri, XmlAlgorithmSecurityTier.PostQuantum, XmlCryptoLifecycleStage.Active)];
        public bool Supports(string algorithmUri) => string.Equals(algorithmUri, CustomDigUri, StringComparison.Ordinal);
        public int GetDigestByteLength(string algorithmUri) => 48;
        public IncrementalHash CreateIncrementalHash(string algorithmUri) => IncrementalHash.CreateHash(HashAlgorithmName.SHA384);
        public bool TryComputeHash(string algorithmUri, ReadOnlySpan<byte> data, Span<byte> destination, out int bytesWritten) =>
            SHA384.TryHashData(data, destination, out bytesWritten);
    }

    private sealed class TestAes256GcmAliasProvider : IXmlContentEncryptionProvider
    {
        public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; } =
            [new XmlAlgorithmUri(CustomEncUri, XmlAlgorithmSecurityTier.PostQuantum, XmlCryptoLifecycleStage.Active)];
        public bool Supports(string algorithmUri) => string.Equals(algorithmUri, CustomEncUri, StringComparison.Ordinal);
        public bool IsSupportedOnCurrentPlatform(string algorithmUri) => Supports(algorithmUri);
        public bool IsAuthenticatedEncryption(string algorithmUri) => true;
        public int GetKeyByteLength(string algorithmUri) => 32;
        public byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> key, string algorithmUri)
        {
            byte[] output = new byte[12 + plaintext.Length + 16];
            RandomNumberGenerator.Fill(output.AsSpan(0, 12));
            using var gcm = new AesGcm(key, 16);
            gcm.Encrypt(output.AsSpan(0, 12), plaintext, output.AsSpan(12, plaintext.Length), output.AsSpan(12 + plaintext.Length, 16));
            return output;
        }
        public int Decrypt(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> key, string algorithmUri, Span<byte> plaintextDestination)
        {
            int ptLen = ciphertext.Length - 28;
            using var gcm = new AesGcm(key, 16);
            gcm.Decrypt(ciphertext[..12], ciphertext.Slice(12, ptLen), ciphertext.Slice(12 + ptLen, 16), plaintextDestination[..ptLen]);
            return ptLen;
        }
    }

    private sealed class TestRsaOaepAliasProvider : IXmlKeyManagementProvider
    {
        public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; } =
            [new XmlAlgorithmUri(CustomKmUri, XmlAlgorithmSecurityTier.PostQuantum, XmlCryptoLifecycleStage.Active)];
        public XmlKeyManagementMode Mode => XmlKeyManagementMode.KeyTransport;
        public bool Supports(string algorithmUri) => string.Equals(algorithmUri, CustomKmUri, StringComparison.Ordinal);
        public bool IsSupportedOnCurrentPlatform(string algorithmUri) => Supports(algorithmUri);
        public XmlWrappedKeyResult WrapKey(ReadOnlySpan<byte> cek, string algorithmUri, XmlEncryptionRecipient recipient, XmlKeyManagementContext context)
        {
            RSA rsa = recipient.AcquirePublicRsaHandle(out bool dispose);
            try { return new XmlWrappedKeyResult(rsa.Encrypt(cek, RSAEncryptionPadding.OaepSHA256), algorithmUri, XmlKeyManagementMode.KeyTransport); }
            finally { if (dispose) rsa.Dispose(); }
        }
        public string UnwrapKey(XmlEncryptedKeyWireData wireData, XmlEncryptedKeyHint hint, IXmlKeyMaterialResolver keyResolver, Span<byte> cekDestination, XmlKeyManagementContext context)
        {
            if (!keyResolver.TryResolveKey(hint, wireData.EncryptionMethodUri, out XmlResolvedKeyMaterial mat) || mat.PrivateKeyHandle is not RSA rsa)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");
            try
            {
                if (!rsa.TryDecrypt(wireData.WrappedKeyBytes.Span, cekDestination, RSAEncryptionPadding.OaepSHA256, out _))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");
                return mat.KeyId;
            }
            finally { if (mat.OwnsKey) rsa.Dispose(); }
        }
    }

    private sealed class TestKeyInfoParser(byte[] expectedSpki) : IXmlKeyInfoParser
    {
        public bool WasCalled { get; private set; }
        public bool CanParse(ReadOnlySpan<byte> namespaceUriUtf8, ReadOnlySpan<byte> localNameUtf8) =>
            namespaceUriUtf8.SequenceEqual("urn:stx:test"u8) && localNameUtf8.SequenceEqual("CustomKey"u8);
        public bool TryParsePublicKeySpki(ReadOnlySpan<byte> elementXmlUtf8, XmlKeyConstraintPolicy keyConstraints, out byte[] subjectPublicKeyInfoDer)
        {
            WasCalled = true;
            subjectPublicKeyInfoDer = expectedSpki.ToArray();
            return elementXmlUtf8.IndexOf("CustomKey"u8) >= 0;
        }
    }
}
