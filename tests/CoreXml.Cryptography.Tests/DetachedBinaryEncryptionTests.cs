using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

public sealed class DetachedBinaryEncryptionTests : IDisposable
{
    private readonly RSA _rsa;
    private readonly X509Certificate2 _cert;
    private readonly RSA _otherRsa;
    private readonly X509Certificate2 _otherCert;

    public DetachedBinaryEncryptionTests()
    {
        _rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=stx-detached-enc-test", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        _cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        _otherRsa = RSA.Create(2048);
        var otherReq = new CertificateRequest("CN=stx-detached-enc-other", _otherRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        _otherCert = otherReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    public void Dispose()
    {
        _cert.Dispose();
        _rsa.Dispose();
        _otherCert.Dispose();
        _otherRsa.Dispose();
    }

    [Test]
    public void DefaultProfile_FailsClosedOnAllDetachedCipherReferenceEntryPoints()
    {
        XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1.AllowDetachedCipherReference.ShouldBeFalse();
        XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1.AllowDetachedCipherReference.ShouldBeTrue();

        XmlEncryptionRecipient recipient = XmlEncryptionRecipient.FromCertificate(_cert, "test-key");
        var defaultEncOpts = new XmlEncryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1 };
        var defaultDecOpts = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1 };

        XmlSecurityException encEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.EncryptDetachedBinary("secret"u8, "cid:att-1@example.org", "urn:example:binary", recipient, defaultEncOpts));
        encEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        encEx.FailureCode.ShouldBe("CXML_SEC_CIPHER_REFERENCE_DISALLOWED");

        using DetachedEncryptedBinaryResult valid = XmlEncryption.EncryptDetachedBinary(
            "secret"u8,
            "cid:att-1@example.org",
            "urn:example:binary",
            recipient);

        XmlSecurityException parseEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.ParseDetachedEncryptedDataDescriptors(valid.EncryptedDataXmlUtf8.Span, parentElementPath: null, defaultDecOpts));
        parseEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        parseEx.FailureCode.ShouldBe("CXML_SEC_CIPHER_REFERENCE_DISALLOWED");

        IReadOnlyList<DetachedEncryptedDataDescriptor> descriptors = XmlEncryption.ParseDetachedEncryptedDataDescriptors(
            valid.EncryptedDataXmlUtf8.Span);
        descriptors.ShouldHaveSingleItem();

        var keyResolver = new SingleRsaKeyResolver(_rsa);
        XmlSecurityException decEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.DecryptDetachedBinary(valid.CipherPayload.Span, descriptors[0], keyResolver, defaultDecOpts));
        decEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        decEx.FailureCode.ShouldBe("CXML_SEC_CIPHER_REFERENCE_DISALLOWED");

        // Inline XmlEncryption.Decrypt must STILL reject <xenc:CipherReference> (GHSA-mmjf-rqrv-855v).
        XmlSecurityException inlineEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(valid.EncryptedDataXmlUtf8.Span, XmlTargetSelector.WholeDocument, keyResolver));
        inlineEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
    }
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(4096)]
    public void EncryptParseDecrypt_DetachedAes256Gcm_RoundTripsAndPropagatesMetadata(int payloadLen)
    {
        byte[] plaintext = new byte[payloadLen];
        RandomNumberGenerator.Fill(plaintext);

        XmlEncryptionRecipient recipient = XmlEncryptionRecipient.FromCertificate(_cert, "recipient-key-1");
        var encOpts = new XmlEncryptionOptions
        {
            Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1,
            IncludeRecipientCertificate = true,
        };

        using DetachedEncryptedBinaryResult encrypted = XmlEncryption.EncryptDetachedBinary(
            plaintext,
            "cid:doc-42@example.org",
            "http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Content-Only",
            recipient,
            encOpts);

        encrypted.CipherPayload.Length.ShouldBe(12 + payloadLen + 16);

        // Wrap inside a nested SOAP-like container to verify parentElementPath matching and exact offsets.
        byte[] prefix = "<Envelope xmlns=\"urn:s\"><Header><Security>"u8.ToArray();
        byte[] suffix = "</Security></Header></Envelope>"u8.ToArray();
        byte[] xmlDesc = encrypted.ToEncryptedDataXmlUtf8Bytes();
        byte[] container = [.. prefix, .. xmlDesc, .. suffix];

        XmlExpandedName[] path =
        [
            new XmlExpandedName("Envelope", "urn:s"),
            new XmlExpandedName("Header", "urn:s"),
            new XmlExpandedName("Security", "urn:s"),
        ];

        IReadOnlyList<DetachedEncryptedDataDescriptor> descriptors = XmlEncryption.ParseDetachedEncryptedDataDescriptors(
            container,
            path);
        DetachedEncryptedDataDescriptor desc = descriptors.ShouldHaveSingleItem();

        desc.CipherReferenceUri.ShouldBe("cid:doc-42@example.org");
        desc.TypeUri.ShouldBe("http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Content-Only");
        desc.ContentEncryptionAlgorithm.ShouldBe(XmlContentEncryptionAlgorithm.Aes256Gcm);
        desc.KeyName.ShouldBe("recipient-key-1");
        desc.CertificateDer.ToArray().ShouldBe(_cert.RawDataMemory.Span.ToArray());
        desc.StartOffset.ShouldBe(prefix.Length);
        desc.EndOffset.ShouldBe(prefix.Length + xmlDesc.Length);

        using DetachedDecryptedBinaryResult decrypted = XmlEncryption.DecryptDetachedBinary(
            encrypted.CipherPayload.Span,
            desc,
            new SingleRsaKeyResolver(_rsa));

        decrypted.Length.ShouldBe(payloadLen);
        decrypted.ToArray().ShouldBe(plaintext);
    }

    [Test]
    public void EncryptParseDecrypt_DetachedAes128GcmCustomProfile_RoundTrips()
    {
        var aes128Profile = new XmlEncryptionProfile(
            "stx-test-detached-aes128/v1",
            [XmlContentEncryptionAlgorithm.Aes128Gcm],
            [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256],
            minimumRsaKeySizeBits: 2048,
            allowElementReplacement: false,
            allowContentReplacement: false,
            allowDetachedCipherReference: true);

        byte[] plaintext = "detached-aes128-payload"u8.ToArray();
        XmlEncryptionRecipient recipient = XmlEncryptionRecipient.FromCertificate(_cert, "k128");

        using DetachedEncryptedBinaryResult encrypted = XmlEncryption.EncryptDetachedBinary(
            plaintext,
            "cid:part128@example.org",
            "urn:example:bin",
            recipient,
            new XmlEncryptionOptions
            {
                Profile = aes128Profile,
                ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes128Gcm,
            });

        var decOpts = new XmlDecryptionOptions { Profile = aes128Profile };
        IReadOnlyList<DetachedEncryptedDataDescriptor> descriptors = XmlEncryption.ParseDetachedEncryptedDataDescriptors(
            encrypted.EncryptedDataXmlUtf8.Span,
            parentElementPath: null,
            decOpts);
        DetachedEncryptedDataDescriptor desc = descriptors.ShouldHaveSingleItem();
        desc.ContentEncryptionAlgorithm.ShouldBe(XmlContentEncryptionAlgorithm.Aes128Gcm);

        using DetachedDecryptedBinaryResult decrypted = XmlEncryption.DecryptDetachedBinary(
            encrypted.CipherPayload.Span,
            desc,
            new SingleRsaKeyResolver(_rsa),
            decOpts);
        decrypted.ToArray().ShouldBe(plaintext);
    }

    [Test]
    public void DecryptDetachedBinary_TamperedPayloadOrWrongKey_FailsClosed()
    {
        XmlEncryptionRecipient recipient = XmlEncryptionRecipient.FromCertificate(_cert, "k1");
        using DetachedEncryptedBinaryResult encrypted = XmlEncryption.EncryptDetachedBinary(
            "sensitive-clinical-attachment"u8,
            "cid:att@example.org",
            "urn:example:bin",
            recipient);

        DetachedEncryptedDataDescriptor desc = XmlEncryption.ParseDetachedEncryptedDataDescriptors(encrypted.EncryptedDataXmlUtf8.Span).ShouldHaveSingleItem();

        // 1. Flipped tag byte
        byte[] badTag = encrypted.ToCipherPayloadBytes();
        badTag[^1] ^= 0x01;
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.DecryptDetachedBinary(badTag, desc, new SingleRsaKeyResolver(_rsa))).FailureKind.ShouldBe(            XmlSecurityFailureKind.AuthenticationFailed);

        // 2. Flipped ciphertext byte
        byte[] badCt = encrypted.ToCipherPayloadBytes();
        badCt[14] ^= 0x80;
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.DecryptDetachedBinary(badCt, desc, new SingleRsaKeyResolver(_rsa))).FailureKind.ShouldBe(            XmlSecurityFailureKind.AuthenticationFailed);

        // 3. Truncated (< nonce + tag)
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.DecryptDetachedBinary(badCt.AsSpan(0, 20), desc, new SingleRsaKeyResolver(_rsa))).FailureKind.ShouldBe(            XmlSecurityFailureKind.AuthenticationFailed);

        // 4. Wrong RSA private key
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.DecryptDetachedBinary(encrypted.CipherPayload.Span, desc, new SingleRsaKeyResolver(_otherRsa))).FailureKind.ShouldBe(            XmlSecurityFailureKind.AuthenticationFailed);
    }

    [Test]
    public void ParseDetachedEncryptedDataDescriptors_RejectsDisallowedAlgorithmsAndStructure()
    {
        XmlEncryptionRecipient recipient = XmlEncryptionRecipient.FromCertificate(_cert, "k1");
        using DetachedEncryptedBinaryResult encrypted = XmlEncryption.EncryptDetachedBinary(
            "payload"u8,
            "cid:att@example.org",
            "urn:example:bin",
            recipient);
        string validXml = Encoding.UTF8.GetString(encrypted.EncryptedDataXmlUtf8.Span);

        // 1. Disallowed AES-CBC content algorithm
        string cbcXml = validXml.Replace(XmlSecurityAlgorithmUris.Aes256Gcm, "http://www.w3.org/2001/04/xmlenc#aes256-cbc", StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.ParseDetachedEncryptedDataDescriptors(Encoding.UTF8.GetBytes(cbcXml))).FailureKind.ShouldBe(            XmlSecurityFailureKind.UnsupportedAlgorithm);

        // 2. Disallowed OAEPparams child inside EncryptedKey/EncryptionMethod
        string oaepParamsXml = validXml.Replace(
            "</xenc:EncryptionMethod>",
            "<xenc:OAEPparams>AAAA</xenc:OAEPparams></xenc:EncryptionMethod>",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.ParseDetachedEncryptedDataDescriptors(Encoding.UTF8.GetBytes(oaepParamsXml))).FailureKind.ShouldBe(            XmlSecurityFailureKind.ProfileMismatch);

        // 3. Inline CipherValue instead of CipherReference on outer CipherData
        string inlineCipherValXml = validXml.Replace(
            "<xenc:CipherReference URI=\"cid:att@example.org\"/>",
            "<xenc:CipherValue>AAAA</xenc:CipherValue>",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.ParseDetachedEncryptedDataDescriptors(Encoding.UTF8.GetBytes(inlineCipherValXml))).FailureKind.ShouldBe(            XmlSecurityFailureKind.ProfileMismatch);

        // 4. RetrievalMethod and nested EncryptedKey rejected
        string retrievalMethodXml = validXml.Replace(
            "<xenc:EncryptedKey>",
            "<ds:RetrievalMethod URI=\"#other\"/><xenc:EncryptedKey>",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.ParseDetachedEncryptedDataDescriptors(Encoding.UTF8.GetBytes(retrievalMethodXml))).FailureKind.ShouldBe(            XmlSecurityFailureKind.ProfileMismatch);

        string nestedKeyXml = validXml.Replace(
            "</xenc:EncryptedKey>",
            "<xenc:EncryptedKey/></xenc:EncryptedKey>",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.ParseDetachedEncryptedDataDescriptors(Encoding.UTF8.GetBytes(nestedKeyXml))).FailureKind.ShouldBe(            XmlSecurityFailureKind.ProfileMismatch);

        // 5. DTD refusal
        byte[] dtdXml = Encoding.UTF8.GetBytes("<!DOCTYPE x []>" + validXml);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.ParseDetachedEncryptedDataDescriptors(dtdXml)).FailureKind.ShouldBe(            XmlSecurityFailureKind.InvalidInput);

        // 6. Exact MaxDecodedBase64Bytes & MaxEncryptedNodes enforcement
        var tinyB64Opts = new XmlDecryptionOptions
        {
            Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1,
            Limits = new XmlSecurityLimits { MaxDecodedBase64Bytes = 200 },
        };
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.ParseDetachedEncryptedDataDescriptors(encrypted.EncryptedDataXmlUtf8.Span, parentElementPath: null, tinyB64Opts)).FailureKind.ShouldBe(            XmlSecurityFailureKind.LimitExceeded);

        byte[] twoDescriptors = Encoding.UTF8.GetBytes("<R>" + validXml + validXml + "</R>");
        var maxOneNodeOpts = new XmlDecryptionOptions
        {
            Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1,
            Limits = new XmlSecurityLimits { MaxEncryptedNodes = 1 },
        };
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.ParseDetachedEncryptedDataDescriptors(twoDescriptors, [new XmlExpandedName("R")], maxOneNodeOpts)).FailureKind.ShouldBe(            XmlSecurityFailureKind.LimitExceeded);

        // 7. Rejects < 2048-bit RSA recipient key
        using RSA smallRsa = RSA.Create(1024);
        XmlEncryptionRecipient smallRecipient = XmlEncryptionRecipient.FromRsaPublicKey(smallRsa, "small");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.EncryptDetachedBinary("hi"u8, "cid:small@b", "urn:t", smallRecipient)).FailureKind.ShouldBe(            XmlSecurityFailureKind.UnsupportedAlgorithm);
    }

    [Test]
    public void DetachedResults_ThrowObjectDisposedAfterDispose()
    {
        XmlEncryptionRecipient recipient = XmlEncryptionRecipient.FromCertificate(_cert, "k1");
        DetachedEncryptedBinaryResult enc = XmlEncryption.EncryptDetachedBinary("hello"u8, "cid:a@b", "urn:t", recipient);
        DetachedEncryptedDataDescriptor desc = XmlEncryption.ParseDetachedEncryptedDataDescriptors(enc.EncryptedDataXmlUtf8.Span).ShouldHaveSingleItem();
        DetachedDecryptedBinaryResult dec = XmlEncryption.DecryptDetachedBinary(enc.CipherPayload.Span, desc, new SingleRsaKeyResolver(_rsa));

        enc.Dispose();
        enc.Dispose(); // idempotent
        dec.Dispose();
        dec.Dispose(); // idempotent

        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _=enc.CipherPayload);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _=enc.EncryptedDataXmlUtf8);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => enc.ToCipherPayloadBytes());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => enc.ToEncryptedDataXmlUtf8Bytes());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _=dec.Length);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _=dec.Plaintext);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => dec.ToArray());
    }

    [Test]
    public async Task DetachedResults_ConcurrentDisposeAndReads_NeverDoubleReturnOrCorrupt()
    {
        XmlEncryptionRecipient recipient = XmlEncryptionRecipient.FromCertificate(_cert, "k1");
        byte[] payload = Enumerable.Range(0, 2048).Select(i => (byte)(i & 0xFF)).ToArray();

        for (int iter = 0; iter < 50; iter++)
        {
            DetachedEncryptedBinaryResult enc = XmlEncryption.EncryptDetachedBinary(payload, "cid:conc@b", "urn:t", recipient);
            DetachedEncryptedDataDescriptor desc = XmlEncryption.ParseDetachedEncryptedDataDescriptors(enc.EncryptedDataXmlUtf8.Span).ShouldHaveSingleItem();
            DetachedDecryptedBinaryResult dec = XmlEncryption.DecryptDetachedBinary(enc.CipherPayload.Span, desc, new SingleRsaKeyResolver(_rsa));

            using var barrier = new Barrier(4);
            Task[] tasks =
            [
                Task.Run(() =>
                {
                    barrier.SignalAndWait();
                    enc.Dispose();
                }),
                Task.Run(() =>
                {
                    barrier.SignalAndWait();
                    try { _ = enc.ToCipherPayloadBytes(); } catch (ObjectDisposedException) { }
                    try { _ = enc.ToEncryptedDataXmlUtf8Bytes(); } catch (ObjectDisposedException) { }
                    enc.Dispose();
                }),
                Task.Run(() =>
                {
                    barrier.SignalAndWait();
                    dec.Dispose();
                }),
                Task.Run(() =>
                {
                    barrier.SignalAndWait();
                    try { _ = dec.ToArray(); } catch (ObjectDisposedException) { }
                    dec.Dispose();
                }),
            ];

            await Task.WhenAll(tasks);
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _=enc.CipherPayload);
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _=dec.Plaintext);
        }
    }

    [Test]
    public void ParseDetachedEncryptedDataDescriptors_RejectsUnboundAttributePrefixAndDuplicateExpandedAttributes()
    {
        XmlEncryptionRecipient recipient = XmlEncryptionRecipient.FromCertificate(_cert, "k1");
        using DetachedEncryptedBinaryResult enc = XmlEncryption.EncryptDetachedBinary("hi"u8, "cid:attr@b", "urn:t", recipient);
        string validXml = Encoding.UTF8.GetString(enc.EncryptedDataXmlUtf8.Span);

        byte[] unboundAttr = Encoding.UTF8.GetBytes(validXml.Replace("<xenc:EncryptedData ", "<xenc:EncryptedData bad:x=\"1\" ", StringComparison.Ordinal));
        XmlSecurityException unboundEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.ParseDetachedEncryptedDataDescriptors(unboundAttr));
        unboundEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        unboundEx.FailureCode.ShouldBe("CXML_SEC_UNBOUND_PREFIX");

        byte[] dupExpandedAttr = Encoding.UTF8.GetBytes(validXml.Replace(
            "<xenc:EncryptedData ",
            "<xenc:EncryptedData xmlns:a=\"urn:dup\" xmlns:b=\"urn:dup\" a:k=\"1\" b:k=\"2\" ",
            StringComparison.Ordinal));
        XmlSecurityException dupEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.ParseDetachedEncryptedDataDescriptors(dupExpandedAttr));
        dupEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        dupEx.FailureCode.ShouldBe("CXML_SEC_DUPLICATE_ATTRIBUTE");
    }

    private sealed class SingleRsaKeyResolver(RSA privateKey) : IXmlDecryptionKeyResolver
    {
        public bool TryResolveKey(XmlEncryptedKeyHint hint, out XmlResolvedDecryptionKey key)
        {
            key = new XmlResolvedDecryptionKey("test-key", privateKey, ownsKey: false);
            return true;
        }
    }
}
