using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using Xunit;

namespace CoreXml.Cryptography.Tests;

[Collection(SequentialAllocationCollection.Name)]
public sealed class M6CryptographyOptimizationTests
{
    private static X509Certificate2 CreateSelfSignedRsaCert(string cn)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 eph = req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(eph.Export(X509ContentType.Pfx), password: null);
    }

    [Fact]
    public void XmlEncryptedKeyHint_And_XmlResolvedDecryptionKey_EqualityContracts()
    {
        byte[] der1 = [1, 2, 3, 4];
        byte[] der1Copy = [1, 2, 3, 4];
        byte[] der2 = [1, 2, 3, 5];

        var hintA = new XmlEncryptedKeyHint("k1", der1);
        var hintB = new XmlEncryptedKeyHint("k1", der1Copy);
        var hintC = new XmlEncryptedKeyHint("k2", der1);
        var hintD = new XmlEncryptedKeyHint("k1", der2);
        XmlEncryptedKeyHint defaultHint = default;

        Assert.True(hintA.Equals(hintB));
        Assert.True(hintA == hintB);
        Assert.False(hintA != hintB);
        Assert.True(hintA.Equals((object)hintB));
        Assert.Equal(hintA.GetHashCode(), hintB.GetHashCode());

        Assert.False(hintA.Equals(hintC));
        Assert.True(hintA != hintC);
        Assert.False(hintA.Equals(hintD));
        Assert.False(hintA.Equals(defaultHint));
        Assert.False(hintA.Equals(new object()));
        Assert.True(defaultHint.Equals(new XmlEncryptedKeyHint(null, ReadOnlyMemory<byte>.Empty)));

        using var rsa1 = RSA.Create(2048);
        using var rsa2 = RSA.Create(2048);
        var keyA = new XmlResolvedDecryptionKey("k1", rsa1, ownsKey: false);
        var keyB = new XmlResolvedDecryptionKey("k1", rsa1, ownsKey: false);
        var keyC = new XmlResolvedDecryptionKey("k1", rsa1, ownsKey: true);
        var keyD = new XmlResolvedDecryptionKey("k1", rsa2, ownsKey: false);
        var keyE = new XmlResolvedDecryptionKey("k2", rsa1, ownsKey: false);

        Assert.True(keyA.Equals(keyB));
        Assert.True(keyA == keyB);
        Assert.False(keyA != keyB);
        Assert.True(keyA.Equals((object)keyB));
        Assert.Equal(keyA.GetHashCode(), keyB.GetHashCode());

        Assert.False(keyA.Equals(keyC));
        Assert.True(keyA != keyC);
        Assert.False(keyA.Equals(keyD));
        Assert.False(keyA.Equals(keyE));
        Assert.False(keyA.Equals(new object()));
    }

    [Fact]
    public void PinnedCertificateTrustPolicy_CachesMetadataAndVerifiedSignerWithoutWarmAllocations()
    {
        using X509Certificate2 cert = CreateSelfSignedRsaCert("PinnedPerf");
        var policy = new PinnedCertificateTrustPolicy([cert]);
        var hint = new XmlSignerHint(cert.RawDataMemory, keyName: null);

        XmlTrustDecision d1 = policy.EvaluateSigner(cert, XmlSignatureAlgorithm.RsaSha256, 2048);
        XmlTrustDecision d2 = policy.EvaluateSigner(cert, XmlSignatureAlgorithm.RsaSha256, 2048);
        Assert.True(d1.IsTrusted);
        Assert.True(d2.IsTrusted);
        Assert.Same(d1.Signer, d2.Signer);

        // Warm ResolveCandidateCertificates & EvaluateSigner path past Tier-1 JIT threshold
        IReadOnlyList<X509Certificate2> c1 = policy.ResolveCandidateCertificates(hint);
        IReadOnlyList<X509Certificate2> c2 = policy.ResolveCandidateCertificates(XmlSignerHint.Empty);
        Assert.Single(c1);
        Assert.Single(c2);
        Assert.Same(c2, policy.ResolveCandidateCertificates(XmlSignerHint.Empty));
        for (int i = 0; i < 40; i++)
        {
            _ = policy.EvaluateSigner(cert, XmlSignatureAlgorithm.RsaSha256, 2048);
            _ = policy.ResolveCandidateCertificates(XmlSignerHint.Empty);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 64; i++)
        {
            XmlTrustDecision d = policy.EvaluateSigner(cert, XmlSignatureAlgorithm.RsaSha256, 2048);
            if (!d.IsTrusted)
                Assert.Fail("Expected trusted signer.");
            _ = policy.ResolveCandidateCertificates(XmlSignerHint.Empty);
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0L, after - before);
    }

    [Fact]
    public void ContentDecryption_UsesFragmentModeWithExactMaxDepthAndInheritedNamespaces()
    {
        using var rsa = RSA.Create(2048);
        var recipient = XmlEncryptionRecipient.FromRsaPublicKey(rsa, "kid-frag");
        var resolver = StaticRsaDecryptionKeyResolver.FromRsa(rsa, "kid-frag");

        byte[] doc = Encoding.UTF8.GetBytes(
            "<Envelope xmlns=\"urn:env\" xmlns:p=\"urn:prefixed\">" +
            "<Header/><Body Id=\"b1\"><A><B><C><D><p:Leaf>hello</p:Leaf></D></C></B></A><Second>world</Second></Body>" +
            "</Envelope>");

        XmlTargetSelector bodySelector = XmlTargetSelector.ForElement(
            new XmlExpandedName("Body", "urn:env"),
            [new XmlExpandedName("Envelope", "urn:env")]);

        // Encrypt input at default limits first; encrypted XML has depth 7 (<Envelope>/<Body>/<xenc:EncryptedData>/<ds:KeyInfo>/<xenc:EncryptedKey>/<xenc:EncryptionMethod>/<ds:DigestMethod>),
        // and reconstructed document (<Envelope>/<Body> at baseDepth 2 + inner fragment depth 5) also reaches exact combined depth 7.
        byte[] encrypted = XmlEncryption.Encrypt(doc, bodySelector, XmlEncryptionMode.Content, recipient);

        var atBoundary = new XmlDecryptionOptions { Limits = new XmlSecurityLimits { MaxDepth = 7 } };
        using (DecryptedXmlResult res = XmlEncryption.Decrypt(encrypted, bodySelector, resolver, atBoundary))
        {
            Assert.Equal(XmlEncryptionMode.Content, res.Mode);
            string decryptedFrag = Encoding.UTF8.GetString(res.ToDecryptedUtf8Bytes());
            Assert.Contains("<p:Leaf>hello</p:Leaf>", decryptedFrag, StringComparison.Ordinal);
            Assert.Contains("<Second>world</Second>", decryptedFrag, StringComparison.Ordinal);
        }

        // Plaintext reaching combined outerDepth + innerDepth = MaxDepth + 1 (2 + 6 = 8 > 7) inside content fragment fails closed.
        byte[] deepDoc = Encoding.UTF8.GetBytes(
            "<Envelope xmlns=\"urn:env\"><Body Id=\"b1\"><A><B><C><D><E><F>too-deep</F></E></D></C></B></A></Body></Envelope>");
        byte[] encDeep = XmlEncryption.Encrypt(deepDoc, bodySelector, XmlEncryptionMode.Content, recipient);
        XmlSecurityException depthEx = Assert.Throws<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(encDeep, bodySelector, resolver, atBoundary));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, depthEx.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_DEPTH", depthEx.FailureCode);
    }

    [Fact]
    public void DetachedDescriptorParser_WithParentPathAndEscapedKeyName_ParsesAccurately()
    {
        using X509Certificate2 cert = CreateSelfSignedRsaCert("DetachedM6");
        var recipient = XmlEncryptionRecipient.FromCertificate(cert, keyName: "k&d");
        var optsWithCert = new XmlEncryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1, IncludeRecipientCertificate = true };
        var optsNoCert = new XmlEncryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1, IncludeRecipientCertificate = false };

        DetachedEncryptedBinaryResult part1 = XmlEncryption.EncryptDetachedBinary(
            "payload-1"u8,
            "cid:part1@example.org",
            "application/octet-stream",
            recipient,
            optsWithCert);
        DetachedEncryptedBinaryResult part2 = XmlEncryption.EncryptDetachedBinary(
            "payload-2"u8,
            "cid:part2@example.org",
            "application/octet-stream",
            recipient,
            optsNoCert);

        using (part1)
        using (part2)
        {
            string envelope =
                "<Manifest xmlns=\"urn:att\">" +
                Encoding.UTF8.GetString(part1.EncryptedDataXmlUtf8.Span) +
                Encoding.UTF8.GetString(part2.EncryptedDataXmlUtf8.Span) +
                "</Manifest>";

            IReadOnlyList<DetachedEncryptedDataDescriptor> list = XmlEncryption.ParseDetachedEncryptedDataDescriptors(
                Encoding.UTF8.GetBytes(envelope),
                [new XmlExpandedName("Manifest", "urn:att")],
                new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1 });

            Assert.Equal(2, list.Count);
            Assert.Equal("cid:part1@example.org", list[0].CipherReferenceUri);
            Assert.Equal("k&d", list[0].KeyName);
            Assert.Equal(cert.RawData, list[0].CertificateDer.ToArray());
            Assert.Equal("cid:part2@example.org", list[1].CipherReferenceUri);
            Assert.Equal("k&d", list[1].KeyName);
            Assert.True(list[1].CertificateDer.IsEmpty);
        }
    }

    [Fact]
    public void Decrypt_AfterPrecedingSignatureWithDifferentCertificate_UsesEncryptedKeyCertificateHint()
    {
        using X509Certificate2 sigCert = CreateSelfSignedRsaCert("PrecedingSigner");
        using X509Certificate2 encCert = CreateSelfSignedRsaCert("EncRecipient");
        using RSA encRsa = encCert.GetRSAPrivateKey()!;
        using RSA sigRsa = sigCert.GetRSAPrivateKey()!;

        byte[] payload = Encoding.UTF8.GetBytes("<Payload xmlns=\"urn:enc\">secret-after-sig</Payload>");
        byte[] encData = XmlEncryption.Encrypt(
            payload,
            XmlTargetSelector.WholeDocument,
            XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromCertificate(encCert));

        // Wrap preceding <ds:Signature> (with sigCert X509Certificate) and <xenc:EncryptedData Id="ed-1"> (with encCert X509Certificate)
        byte[] envelope = Encoding.UTF8.GetBytes(
            "<Envelope xmlns=\"urn:env\">" +
            "<ds:Signature xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">" +
            "<ds:KeyInfo><ds:X509Data><ds:X509Certificate>" +
            Convert.ToBase64String(sigCert.RawData) +
            "</ds:X509Certificate></ds:X509Data></ds:KeyInfo>" +
            "</ds:Signature>" +
            Encoding.UTF8.GetString(encData) +
            "</Envelope>");

        XmlTargetSelector encSelector = XmlTargetSelector.ForElement(
            new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace),
            [new XmlExpandedName("Envelope", "urn:env")]);

        // Strict key ring WITHOUT fallback-to-first-key: if CertificateDerHint is wrongly overwritten by sigCert, decryption MUST fail.
        var resolver = StaticRsaDecryptionKeyResolver.FromKeyRing(
            [("sig-kid", sigRsa, sigCert), ("enc-kid", encRsa, encCert)],
            allowFallbackToFirstKey: false);

        using DecryptedXmlResult dec = XmlEncryption.Decrypt(envelope, encSelector, resolver);
        Assert.Equal("enc-kid", dec.RecipientKeyId);
        Assert.Equal("<Payload xmlns=\"urn:enc\">secret-after-sig</Payload>", Encoding.UTF8.GetString(dec.ToDecryptedUtf8Bytes()));
    }

    [Fact]
    public async Task MultiReferenceSignAndVerify_MoreThan64XmlTargets_SucceedsWithoutBitmaskAliasing()
    {
        const int targetCount = 72;
        using X509Certificate2 cert = CreateSelfSignedRsaCert("Multi72");
        var creds = XmlSigningCredentials.FromCertificate(cert);

        var sb = new StringBuilder(targetCount * 64 + 128);
        sb.Append("<Root xmlns=\"urn:m72\"><SigHost/>");
        var targets = new XmlTargetSelector[targetCount];
        var expected = new XmlExpectedReference[targetCount];
        XmlExpandedName[] itemAncestors = [new XmlExpandedName("Root", "urn:m72")];

        for (int i = 0; i < targetCount; i++)
        {
            string elemName = $"Item{i}";
            sb.Append('<').Append(elemName).Append(" Id=\"id-").Append(i).Append("\">v").Append(i).Append("</").Append(elemName).Append('>');
            targets[i] = XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName(elemName, "urn:m72"),
                XmlIdAttributeRule.Id,
                itemAncestors);
            expected[i] = XmlExpectedReference.ForIdentifiedElement(targets[i]);
        }
        sb.Append("</Root>");

        var limits = new XmlSecurityLimits { MaxReferences = 80, MaxIdsInDocument = 128 };
        var signOpts = new XmlSigningOptions { Profile = XmlSignatureProfile.MultiReferenceRsaSha256ExcC14nV1, Limits = limits };
        var verifyOpts = new XmlVerificationOptions { Profile = XmlSignatureProfile.MultiReferenceRsaSha256ExcC14nV1, Limits = limits };
        XmlTargetSelector sigParent = XmlTargetSelector.ForElement(
            new XmlExpandedName("SigHost", "urn:m72"),
            [new XmlExpandedName("Root", "urn:m72")]);

        byte[] signed = await XmlStreamingSignature.SignMultiReferenceAsync(
            Encoding.UTF8.GetBytes(sb.ToString()),
            targets,
            sigParent,
            creds,
            detachedResources: null,
            signOpts);

        var trustPolicy = new PinnedCertificateTrustPolicy([cert]);
        using VerifiedXmlSignatureBundle verified = await XmlStreamingSignature.VerifyMultiReferenceAsync(
            signed,
            expected,
            sigParent,
            trustPolicy,
            verifyOpts);

        Assert.Equal(targetCount, verified.References.Count);
        for (int i = 0; i < targetCount; i++)
        {
            VerifiedXmlReference r = verified.GetReference($"#id-{i}");
            Assert.NotNull(r.XmlSelection);
            Assert.Contains($"v{i}", Encoding.UTF8.GetString(r.XmlSelection!.ToUtf8Bytes()), StringComparison.Ordinal);
        }
    }
}
