using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

public sealed class CryptoFailurePathSecurityTests : IDisposable
{
    private const string CustomKmUri = "urn:stx:test:km-throw";
    private const string CustomEncUri = "urn:stx:test:enc-throw";
    private const string CustomSigUri = "urn:stx:test:sig-throw";

    private static readonly XmlTargetSelector EncDataTarget =
        XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace));

    private readonly RSA _rsa;
    private readonly RSA _wrongRsa;
    private readonly X509Certificate2 _rsaCert;
    private readonly ECDiffieHellman _ecdh;
    private readonly PinnedCertificateTrustPolicy _trustPolicy;
    private readonly XmlSigningCredentials _credentials;

    public CryptoFailurePathSecurityTests()
    {
        _rsa = RSA.Create(2048);
        _wrongRsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=failpath.stx.invalid", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        _rsaCert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        _ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        _trustPolicy = new PinnedCertificateTrustPolicy([_rsaCert], requireDigitalSignatureKeyUsage: true);
        _credentials = XmlSigningCredentials.FromCertificate(_rsaCert);
    }

    public void Dispose()
    {
        _ecdh.Dispose();
        _rsaCert.Dispose();
        _wrongRsa.Dispose();
        _rsa.Dispose();
    }

    [Test]
    [TestCase(false)]
    [TestCase(true)]
    public void XmlEncryption_Decrypt_Rsa_ThrowingAuditCallback_DoesNotDoubleFault(bool throwSecurityException)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<Patient xmlns=\"urn:example:phi\"><Name>Alice</Name></Patient>");
        XmlTargetSelector target = XmlTargetSelector.ForElement(new XmlExpandedName("Patient", "urn:example:phi"));
        byte[] encrypted = XmlEncryption.Encrypt(xml, target, XmlEncryptionMode.Element, XmlEncryptionRecipient.FromCertificate(_rsaCert, "k1"));

        int auditCalls = 0;
        bool sawSucceeded = false;
        var opts = new XmlDecryptionOptions
        {
            AuditCallback = ev =>
            {
                auditCalls++;
                sawSucceeded = ev.Succeeded;
                throw throwSecurityException
                    ? XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_TEST_AUDIT_THROW")
                    : new InvalidOperationException("audit sink boom");
            },
        };

        if (throwSecurityException)
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEncryption.Decrypt(encrypted, EncDataTarget, StaticRsaDecryptionKeyResolver.FromCertificate(_rsaCert, "k1"), opts));
        else
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
                XmlEncryption.Decrypt(encrypted, EncDataTarget, StaticRsaDecryptionKeyResolver.FromCertificate(_rsaCert, "k1"), opts));

        auditCalls.ShouldBe(1);
        sawSucceeded.ShouldBeTrue();
    }

    [Test]
    [TestCase(false)]
    [TestCase(true)]
    public void XmlEncryption_Decrypt_KeyAgreement_ThrowingAuditCallback_DoesNotDoubleFault(bool throwSecurityException)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<Patient xmlns=\"urn:example:phi\"><Name>Alice</Name></Patient>");
        XmlTargetSelector target = XmlTargetSelector.ForElement(new XmlExpandedName("Patient", "urn:example:phi"));
        byte[] encrypted = XmlEncryption.Encrypt(
            xml,
            target,
            XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromEcdhPublicKey(_ecdh, "ec1"),
            new XmlEncryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1 });

        int auditCalls = 0;
        bool sawSucceeded = false;
        var opts = new XmlDecryptionOptions
        {
            Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1,
            AuditCallback = ev =>
            {
                auditCalls++;
                sawSucceeded = ev.Succeeded;
                throw throwSecurityException
                    ? XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_TEST_AUDIT_THROW")
                    : new InvalidOperationException("audit sink boom");
            },
        };

        if (throwSecurityException)
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEncryption.Decrypt(encrypted, EncDataTarget, StaticEcdhResolver(_ecdh, "ec1"), opts));
        else
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
                XmlEncryption.Decrypt(encrypted, EncDataTarget, StaticEcdhResolver(_ecdh, "ec1"), opts));

        auditCalls.ShouldBe(1);
        sawSucceeded.ShouldBeTrue();
    }

    [Test]
    [TestCase(false)]
    [TestCase(true)]
    public void XmlEncryption_Decrypt_KeyMaterial_ThrowingAuditCallback_DoesNotDoubleFault(bool throwSecurityException)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<Patient xmlns=\"urn:example:phi\"><Name>Alice</Name></Patient>");
        XmlTargetSelector target = XmlTargetSelector.ForElement(new XmlExpandedName("Patient", "urn:example:phi"));
        byte[] encrypted = XmlEncryption.Encrypt(xml, target, XmlEncryptionMode.Element, XmlEncryptionRecipient.FromCertificate(_rsaCert, "k1"));

        int auditCalls = 0;
        bool sawSucceeded = false;
        var opts = new XmlDecryptionOptions
        {
            AuditCallback = ev =>
            {
                auditCalls++;
                sawSucceeded = ev.Succeeded;
                throw throwSecurityException
                    ? XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_TEST_AUDIT_THROW")
                    : new InvalidOperationException("audit sink boom");
            },
        };

        if (throwSecurityException)
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEncryption.Decrypt(encrypted, EncDataTarget, new StaticRsaKeyMaterialResolver(_rsa, "k1"), opts));
        else
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
                XmlEncryption.Decrypt(encrypted, EncDataTarget, new StaticRsaKeyMaterialResolver(_rsa, "k1"), opts));

        auditCalls.ShouldBe(1);
        sawSucceeded.ShouldBeTrue();
    }

    [Test]
    [TestCase(false)]
    [TestCase(true)]
    public void XmlEncryption_DecryptDetachedBinary_AllOverloads_ThrowingAuditCallback_DoesNotDoubleFault(bool throwSecurityException)
    {
        byte[] plaintext = "detached-secret-payload"u8.ToArray();

        // RSA
        using DetachedEncryptedBinaryResult rsaEnc = XmlEncryption.EncryptDetachedBinary(
            plaintext, "cid:a1", "http://example.invalid/raw", XmlEncryptionRecipient.FromCertificate(_rsaCert, "k1"));
        DetachedEncryptedDataDescriptor rsaDesc = ParseSingleDescriptor(rsaEnc.EncryptedDataXmlUtf8.Span, XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1);
        AssertDetachedAuditNoDoubleFault(
            throwSecurityException,
            cb => XmlEncryption.DecryptDetachedBinary(
                rsaEnc.CipherPayload.Span,
                rsaDesc,
                StaticRsaDecryptionKeyResolver.FromCertificate(_rsaCert, "k1"),
                new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1, AuditCallback = cb }));

        // KeyAgreement
        var ecProfile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1;
        using DetachedEncryptedBinaryResult ecEnc = XmlEncryption.EncryptDetachedBinary(
            plaintext,
            "cid:a2",
            "http://example.invalid/raw",
            XmlEncryptionRecipient.FromEcdhPublicKey(_ecdh, "ec1"),
            new XmlEncryptionOptions { Profile = ecProfile });
        DetachedEncryptedDataDescriptor ecDesc = ParseSingleDescriptor(ecEnc.EncryptedDataXmlUtf8.Span, ecProfile);
        AssertDetachedAuditNoDoubleFault(
            throwSecurityException,
            cb => XmlEncryption.DecryptDetachedBinary(
                ecEnc.CipherPayload.Span,
                ecDesc,
                StaticEcdhResolver(_ecdh, "ec1"),
                new XmlDecryptionOptions { Profile = ecProfile, AuditCallback = cb }));

        // KeyMaterial
        AssertDetachedAuditNoDoubleFault(
            throwSecurityException,
            cb => XmlEncryption.DecryptDetachedBinary(
                rsaEnc.CipherPayload.Span,
                rsaDesc,
                new StaticRsaKeyMaterialResolver(_rsa, "k1"),
                new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1, AuditCallback = cb }));
    }

    [Test]
    public void XmlEncryption_DecryptDetachedBinary_StripsCryptographicInnerExceptionOracle()
    {
        byte[] plaintext = "secret-binary-phi"u8.ToArray();
        var rsaProfile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1;
        using DetachedEncryptedBinaryResult rsaEnc = XmlEncryption.EncryptDetachedBinary(
            plaintext, "cid:o1", "http://example.invalid/raw", XmlEncryptionRecipient.FromCertificate(_rsaCert, "k1"));
        DetachedEncryptedDataDescriptor rsaDesc = ParseSingleDescriptor(rsaEnc.EncryptedDataXmlUtf8.Span, rsaProfile);

        // 1. RSA wrong key -> uniform CXML_SEC_DECRYPTION_FAILED with null InnerException
        XmlSecurityException wrongKeyEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.DecryptDetachedBinary(
                rsaEnc.CipherPayload.Span,
                rsaDesc,
                StaticRsaDecryptionKeyResolver.FromRsa(_wrongRsa, "wrong"),
                new XmlDecryptionOptions { Profile = rsaProfile }));
        wrongKeyEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
        wrongKeyEx.InnerException.ShouldBeNull();

        // 2. RSA tampered GCM tag -> uniform CXML_SEC_DECRYPTION_FAILED with null InnerException
        byte[] tamperedTag = rsaEnc.CipherPayload.ToArray();
        tamperedTag[^1] ^= 0xFF;
        XmlSecurityException rsaTagEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.DecryptDetachedBinary(
                tamperedTag,
                rsaDesc,
                StaticRsaDecryptionKeyResolver.FromCertificate(_rsaCert, "k1"),
                new XmlDecryptionOptions { Profile = rsaProfile }));
        rsaTagEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
        rsaTagEx.InnerException.ShouldBeNull();

        // 3. KeyAgreement tampered GCM tag -> null InnerException
        var ecProfile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1;
        using DetachedEncryptedBinaryResult ecEnc = XmlEncryption.EncryptDetachedBinary(
            plaintext,
            "cid:o2",
            "http://example.invalid/raw",
            XmlEncryptionRecipient.FromEcdhPublicKey(_ecdh, "ec1"),
            new XmlEncryptionOptions { Profile = ecProfile });
        DetachedEncryptedDataDescriptor ecDesc = ParseSingleDescriptor(ecEnc.EncryptedDataXmlUtf8.Span, ecProfile);
        byte[] ecTampered = ecEnc.CipherPayload.ToArray();
        ecTampered[^1] ^= 0xFF;
        XmlSecurityException ecTagEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.DecryptDetachedBinary(
                ecTampered,
                ecDesc,
                StaticEcdhResolver(_ecdh, "ec1"),
                new XmlDecryptionOptions { Profile = ecProfile }));
        ecTagEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
        ecTagEx.InnerException.ShouldBeNull();

        // 4. KeyMaterial wrong key + tampered tag -> null InnerException
        XmlSecurityException kmWrongEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.DecryptDetachedBinary(
                rsaEnc.CipherPayload.Span,
                rsaDesc,
                new StaticRsaKeyMaterialResolver(_wrongRsa, "wrong"),
                new XmlDecryptionOptions { Profile = rsaProfile }));
        kmWrongEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
        kmWrongEx.InnerException.ShouldBeNull();

        XmlSecurityException kmTagEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.DecryptDetachedBinary(
                tamperedTag,
                rsaDesc,
                new StaticRsaKeyMaterialResolver(_rsa, "k1"),
                new XmlDecryptionOptions { Profile = rsaProfile }));
        kmTagEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
        kmTagEx.InnerException.ShouldBeNull();
    }

    [Test]
    public void CustomProviders_ThrowingCryptographicException_MapCleanlyToXmlSecurityException()
    {
        byte[] xml = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:p\"><Secret>1</Secret></Doc>");
        XmlTargetSelector target = XmlTargetSelector.ForElement(new XmlExpandedName("Doc", "urn:p"));

        // 1. ThrowingKmProvider + WorkingContentProvider (exercises customKmProv.UnwrapKey catch)
        var kmThrowProviders = XmlCryptoProviderSet.Empty
            .WithKeyManagementProvider(new ThrowingKmProvider())
            .WithContentEncryptionProvider(new WorkingContentProvider());
        AssertCustomDecryptionMapsCleanly(kmThrowProviders, xml, target);

        // 2. WorkingKmProvider + ThrowingContentProvider (exercises customContentProv.Decrypt catch)
        var contentThrowProviders = XmlCryptoProviderSet.Empty
            .WithKeyManagementProvider(new WorkingKmProvider())
            .WithContentEncryptionProvider(new ThrowingContentProvider());
        AssertCustomDecryptionMapsCleanly(contentThrowProviders, xml, target);

        // 3. Custom Signature provider throwing CryptographicException from ValidateSigningKey
        var sigProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(new ThrowingValidateSigProvider());
        XmlSignatureProfile customSigProfile = XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1.WithCryptoProviders(
            sigProviders,
            allowedSignatureAlgorithmUris: [CustomSigUri]);
        byte[] docToSign = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:p\" Id=\"d1\">x</Doc>");
        XmlTargetSelector signTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:p"), XmlIdAttributeRule.Id);
        XmlSecurityException signEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Sign(docToSign, signTarget, _credentials, new XmlSigningOptions { Profile = customSigProfile }));
        signEx.FailureCode.ShouldBe("CXML_SEC_SIGN_FAILED");
    }

    private void AssertCustomDecryptionMapsCleanly(XmlCryptoProviderSet encProviders, byte[] xml, XmlTargetSelector target)
    {
        XmlEncryptionProfile elemEncProfile = XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1.WithCryptoProviders(
            encProviders,
            allowedContentEncryptionAlgorithmUris: [CustomEncUri],
            allowedKeyManagementAlgorithmUris: [CustomKmUri]);
        XmlEncryptionProfile detachedEncProfile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1.WithCryptoProviders(
            encProviders,
            allowedContentEncryptionAlgorithmUris: [CustomEncUri],
            allowedKeyManagementAlgorithmUris: [CustomKmUri]);

        byte[] encXml = XmlEncryption.Encrypt(
            xml,
            target,
            XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromCertificate(_rsaCert, "k1"),
            new XmlEncryptionOptions { Profile = elemEncProfile });

        XmlSecurityException decXmlEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(
                encXml,
                EncDataTarget,
                new StaticRsaKeyMaterialResolver(_rsa, "k1"),
                new XmlDecryptionOptions { Profile = elemEncProfile }));
        decXmlEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
        decXmlEx.InnerException.ShouldBeNull();

        using DetachedEncryptedBinaryResult detEnc = XmlEncryption.EncryptDetachedBinary(
            "payload"u8,
            "cid:p1",
            "http://example.invalid/raw",
            XmlEncryptionRecipient.FromCertificate(_rsaCert, "k1"),
            new XmlEncryptionOptions { Profile = detachedEncProfile });
        DetachedEncryptedDataDescriptor detDesc = ParseSingleDescriptor(detEnc.EncryptedDataXmlUtf8.Span, detachedEncProfile);

        XmlSecurityException detEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.DecryptDetachedBinary(
                detEnc.CipherPayload.Span,
                detDesc,
                new StaticRsaKeyMaterialResolver(_rsa, "k1"),
                new XmlDecryptionOptions { Profile = detachedEncProfile }));
        detEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
        detEx.InnerException.ShouldBeNull();
    }

    [Test]
    [TestCase(false)]
    [TestCase(true)]
    public async Task SignatureVerify_ThrowingAuditCallback_DoesNotDoubleFault(bool throwSecurityException)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:example:doc\" Id=\"d1\"><V>ok</V></Doc>");
        XmlTargetSelector target = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:example:doc"), XmlIdAttributeRule.Id);
        byte[] signed = XmlEnvelopedSignature.Sign(xml, target, _credentials);

        int envCalls = 0;
        bool envSucceeded = false;
        var envOpts = new XmlVerificationOptions
        {
            AuditCallback = ev =>
            {
                envCalls++;
                envSucceeded = ev.Succeeded;
                throw throwSecurityException
                    ? XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_TEST_AUDIT_THROW")
                    : new InvalidOperationException("audit sink boom");
            },
        };
        if (throwSecurityException)
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(signed, target, _trustPolicy, envOpts));
        else
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlEnvelopedSignature.Verify(signed, target, _trustPolicy, envOpts));
        envCalls.ShouldBe(1);
        envSucceeded.ShouldBeTrue();

        // Multi-reference sync + async
        byte[] multiDoc = Encoding.UTF8.GetBytes("<Env xmlns=\"urn:example:doc\"><Body Id=\"b1\">ok</Body></Env>");
        XmlTargetSelector envSel = XmlTargetSelector.ForElement(new XmlExpandedName("Env", "urn:example:doc"));
        XmlTargetSelector bodySel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Body", "urn:example:doc"), XmlIdAttributeRule.Id, [new XmlExpandedName("Env", "urn:example:doc")]);
        byte[] multiSigned = await XmlStreamingSignature.SignMultiReferenceAsync(multiDoc, [bodySel], envSel, _credentials);
        XmlExpectedReference[] expected = [XmlExpectedReference.ForIdentifiedElement(bodySel)];

        int syncCalls = 0;
        bool syncSucceeded = false;
        var syncOpts = new XmlVerificationOptions
        {
            Profile = XmlSignatureProfile.MultiReferenceRsaSha256ExcC14nV1,
            AuditCallback = ev =>
            {
                syncCalls++;
                syncSucceeded = ev.Succeeded;
                throw throwSecurityException
                    ? XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_TEST_AUDIT_THROW")
                    : new InvalidOperationException("audit sink boom");
            },
        };
        if (throwSecurityException)
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlStreamingSignature.VerifyMultiReference(multiSigned, expected, envSel, _trustPolicy, syncOpts));
        else
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
                XmlStreamingSignature.VerifyMultiReference(multiSigned, expected, envSel, _trustPolicy, syncOpts));
        syncCalls.ShouldBe(1);
        syncSucceeded.ShouldBeTrue();

        int asyncCalls = 0;
        bool asyncSucceeded = false;
        var asyncOpts = new XmlVerificationOptions
        {
            Profile = XmlSignatureProfile.MultiReferenceRsaSha256ExcC14nV1,
            AuditCallback = ev =>
            {
                asyncCalls++;
                asyncSucceeded = ev.Succeeded;
                throw throwSecurityException
                    ? XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_TEST_AUDIT_THROW")
                    : new InvalidOperationException("audit sink boom");
            },
        };
        if (throwSecurityException)
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await XmlStreamingSignature.VerifyMultiReferenceAsync(multiSigned, expected, envSel, _trustPolicy, asyncOpts));
        else
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(async () =>
                await XmlStreamingSignature.VerifyMultiReferenceAsync(multiSigned, expected, envSel, _trustPolicy, asyncOpts));
        asyncCalls.ShouldBe(1);
        asyncSucceeded.ShouldBeTrue();
    }

    [Test]
    public void AesKeyWrap_WrapAndUnwrap_ValidAndTampered()
    {
        byte[] kek = new byte[32];
        byte[] key = new byte[32];
        RandomNumberGenerator.Fill(kek);
        RandomNumberGenerator.Fill(key);

        byte[] wrapped = new byte[key.Length + 8];
        AesKeyWrap.WrapCore(kek, key, wrapped);

        byte[] unwrapped = new byte[key.Length];
        AesKeyWrap.TryUnwrap(kek, wrapped, unwrapped, out int written).ShouldBeTrue();
        written.ShouldBe(key.Length);
        unwrapped.ShouldBe(key);

        wrapped[^1] ^= 0x01;
        AesKeyWrap.TryUnwrap(kek, wrapped, unwrapped, out int badWritten).ShouldBeFalse();
        badWritten.ShouldBe(0);
    }

    private static void AssertDetachedAuditNoDoubleFault(bool throwSecurityException, Func<Action<XmlSecurityAuditEvent>, DetachedDecryptedBinaryResult> invoke)
    {
        int calls = 0;
        bool sawSucceeded = false;
        void Callback(XmlSecurityAuditEvent ev)
        {
            calls++;
            sawSucceeded = ev.Succeeded;
            throw throwSecurityException
                ? XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_TEST_AUDIT_THROW")
                : new InvalidOperationException("audit sink boom");
        }

        if (throwSecurityException)
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => invoke(Callback));
        else
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => invoke(Callback));

        calls.ShouldBe(1);
        sawSucceeded.ShouldBeTrue();
    }

    private static DetachedEncryptedDataDescriptor ParseSingleDescriptor(ReadOnlySpan<byte> encXml, XmlEncryptionProfile profile)
    {
        using var ms = new MemoryStream();
        byte[] prefix = "<Wrap>"u8.ToArray();
        byte[] suffix = "</Wrap>"u8.ToArray();
        ms.Write(prefix);
        ms.Write(encXml);
        ms.Write(suffix);
        IReadOnlyList<DetachedEncryptedDataDescriptor> descs = XmlEncryption.ParseDetachedEncryptedDataDescriptors(
            ms.ToArray(),
            [new XmlExpandedName("Wrap", string.Empty)],
            new XmlDecryptionOptions { Profile = profile });
        return descs.ShouldHaveSingleItem();
    }

    private static IXmlKeyAgreementDecryptionKeyResolver StaticEcdhResolver(ECDiffieHellman key, string keyId) =>
        new StaticEcdhKeyResolverImpl(key, keyId);

    private sealed class StaticEcdhKeyResolverImpl(ECDiffieHellman key, string keyId) : IXmlKeyAgreementDecryptionKeyResolver
    {
        public bool TryResolveKey(XmlEncryptedKeyHint hint, out XmlResolvedKeyAgreementKey resolvedKey)
        {
            resolvedKey = new XmlResolvedKeyAgreementKey(keyId, key, ownsKey: false);
            return true;
        }
    }

    private sealed class StaticRsaKeyMaterialResolver(RSA key, string keyId) : IXmlKeyMaterialResolver
    {
        public bool TryResolveKey(XmlEncryptedKeyHint hint, string algorithmUri, out XmlResolvedKeyMaterial resolvedKey)
        {
            resolvedKey = new XmlResolvedKeyMaterial(keyId, key, ownsKey: false);
            return true;
        }
    }

    private sealed class WorkingKmProvider : IXmlKeyManagementProvider
    {
        public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; } =
            [new XmlAlgorithmUri(CustomKmUri, XmlAlgorithmSecurityTier.PostQuantum, XmlCryptoLifecycleStage.Active)];
        public XmlKeyManagementMode Mode => XmlKeyManagementMode.KeyTransport;
        public bool Supports(string algorithmUri) => string.Equals(algorithmUri, CustomKmUri, StringComparison.Ordinal);
        public bool IsSupportedOnCurrentPlatform(string algorithmUri) => Supports(algorithmUri);
        public XmlWrappedKeyResult WrapKey(ReadOnlySpan<byte> cek, string algorithmUri, XmlEncryptionRecipient recipient, XmlKeyManagementContext context)
            => new(cek.ToArray(), algorithmUri, XmlKeyManagementMode.KeyTransport);
        public string UnwrapKey(XmlEncryptedKeyWireData wireData, XmlEncryptedKeyHint hint, IXmlKeyMaterialResolver keyResolver, Span<byte> cekDestination, XmlKeyManagementContext context)
        {
            wireData.WrappedKeyBytes.Span.CopyTo(cekDestination);
            return "test-km";
        }
    }

    private sealed class ThrowingKmProvider : IXmlKeyManagementProvider
    {
        public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; } =
            [new XmlAlgorithmUri(CustomKmUri, XmlAlgorithmSecurityTier.PostQuantum, XmlCryptoLifecycleStage.Active)];
        public XmlKeyManagementMode Mode => XmlKeyManagementMode.KeyTransport;
        public bool Supports(string algorithmUri) => string.Equals(algorithmUri, CustomKmUri, StringComparison.Ordinal);
        public bool IsSupportedOnCurrentPlatform(string algorithmUri) => Supports(algorithmUri);
        public XmlWrappedKeyResult WrapKey(ReadOnlySpan<byte> cek, string algorithmUri, XmlEncryptionRecipient recipient, XmlKeyManagementContext context)
            => new(cek.ToArray(), algorithmUri, XmlKeyManagementMode.KeyTransport);
        public string UnwrapKey(XmlEncryptedKeyWireData wireData, XmlEncryptedKeyHint hint, IXmlKeyMaterialResolver keyResolver, Span<byte> cekDestination, XmlKeyManagementContext context)
            => throw new CryptographicException("Simulated KM failure");
    }

    private sealed class WorkingContentProvider : IXmlContentEncryptionProvider
    {
        public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; } =
            [new XmlAlgorithmUri(CustomEncUri, XmlAlgorithmSecurityTier.PostQuantum, XmlCryptoLifecycleStage.Active)];
        public bool Supports(string algorithmUri) => string.Equals(algorithmUri, CustomEncUri, StringComparison.Ordinal);
        public bool IsSupportedOnCurrentPlatform(string algorithmUri) => Supports(algorithmUri);
        public bool IsAuthenticatedEncryption(string algorithmUri) => true;
        public int GetKeyByteLength(string algorithmUri) => 32;
        public byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> key, string algorithmUri) => plaintext.ToArray();
        public int Decrypt(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> key, string algorithmUri, Span<byte> plaintextDestination)
        {
            ciphertext.CopyTo(plaintextDestination);
            return ciphertext.Length;
        }
    }

    private sealed class ThrowingContentProvider : IXmlContentEncryptionProvider
    {
        public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; } =
            [new XmlAlgorithmUri(CustomEncUri, XmlAlgorithmSecurityTier.PostQuantum, XmlCryptoLifecycleStage.Active)];
        public bool Supports(string algorithmUri) => string.Equals(algorithmUri, CustomEncUri, StringComparison.Ordinal);
        public bool IsSupportedOnCurrentPlatform(string algorithmUri) => Supports(algorithmUri);
        public bool IsAuthenticatedEncryption(string algorithmUri) => true;
        public int GetKeyByteLength(string algorithmUri) => 32;
        public byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> key, string algorithmUri) => plaintext.ToArray();
        public int Decrypt(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> key, string algorithmUri, Span<byte> plaintextDestination)
            => throw new CryptographicException("Simulated content failure");
    }

    private sealed class ThrowingValidateSigProvider : IXmlSignatureAlgorithmProvider
    {
        public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; } =
            [new XmlAlgorithmUri(CustomSigUri, XmlAlgorithmSecurityTier.PostQuantum, XmlCryptoLifecycleStage.Active)];
        public bool Supports(string algorithmUri) => string.Equals(algorithmUri, CustomSigUri, StringComparison.Ordinal);
        public bool IsSupportedOnCurrentPlatform(string algorithmUri) => Supports(algorithmUri);
        public bool IsSignatureLengthValid(string algorithmUri, int signatureByteLength, XmlKeyConstraintPolicy keyConstraints) => true;
        public void ValidateSigningKey(string algorithmUri, XmlSigningCredentials credentials, XmlKeyConstraintPolicy keyConstraints)
            => throw new CryptographicException("Simulated key validation failure");
        public XmlTrustDecision ValidateVerificationKey(string algorithmUri, X509Certificate2 certificate, XmlKeyConstraintPolicy keyConstraints)
            => XmlTrustDecision.Untrusted("CXML_TEST_REJECTED");
        public byte[] Sign(ReadOnlySpan<byte> canonicalSignedInfo, string algorithmUri, XmlSigningCredentials credentials, XmlSignatureMethodParameters? parameters = null) => [];
        public bool Verify(ReadOnlySpan<byte> canonicalSignedInfo, ReadOnlySpan<byte> signatureBytes, string algorithmUri, X509Certificate2 signerCertificate, XmlSignatureMethodParameters? parameters = null) => false;
    }
}
