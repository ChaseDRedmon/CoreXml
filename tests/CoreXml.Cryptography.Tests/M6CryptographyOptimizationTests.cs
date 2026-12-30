using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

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

    [Test]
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

        hintA.Equals(hintB).ShouldBeTrue();
        (hintA == hintB).ShouldBeTrue();
        (hintA != hintB).ShouldBeFalse();
        hintA.Equals((object)hintB).ShouldBeTrue();
        hintB.GetHashCode().ShouldBe(hintA.GetHashCode());

        hintA.Equals(hintC).ShouldBeFalse();
        (hintA != hintC).ShouldBeTrue();
        hintA.Equals(hintD).ShouldBeFalse();
        hintA.Equals(defaultHint).ShouldBeFalse();
        hintA.Equals(new object()).ShouldBeFalse();
        defaultHint.Equals(new XmlEncryptedKeyHint(null, ReadOnlyMemory<byte>.Empty)).ShouldBeTrue();

        using var rsa1 = RSA.Create(2048);
        using var rsa2 = RSA.Create(2048);
        var keyA = new XmlResolvedDecryptionKey("k1", rsa1, ownsKey: false);
        var keyB = new XmlResolvedDecryptionKey("k1", rsa1, ownsKey: false);
        var keyC = new XmlResolvedDecryptionKey("k1", rsa1, ownsKey: true);
        var keyD = new XmlResolvedDecryptionKey("k1", rsa2, ownsKey: false);
        var keyE = new XmlResolvedDecryptionKey("k2", rsa1, ownsKey: false);

        keyA.Equals(keyB).ShouldBeTrue();
        (keyA == keyB).ShouldBeTrue();
        (keyA != keyB).ShouldBeFalse();
        keyA.Equals((object)keyB).ShouldBeTrue();
        keyB.GetHashCode().ShouldBe(keyA.GetHashCode());

        keyA.Equals(keyC).ShouldBeFalse();
        (keyA != keyC).ShouldBeTrue();
        keyA.Equals(keyD).ShouldBeFalse();
        keyA.Equals(keyE).ShouldBeFalse();
        keyA.Equals(new object()).ShouldBeFalse();
    }

    [Test]
    [NonParallelizable]
    public void PinnedCertificateTrustPolicy_CachesMetadataAndVerifiedSignerWithoutWarmAllocations()
    {
        using X509Certificate2 cert = CreateSelfSignedRsaCert("PinnedPerf");
        var policy = new PinnedCertificateTrustPolicy([cert]);
        var hint = new XmlSignerHint(cert.RawDataMemory, keyName: null);

        XmlTrustDecision d1 = policy.EvaluateSigner(cert, XmlSignatureAlgorithm.RsaSha256, 2048);
        XmlTrustDecision d2 = policy.EvaluateSigner(cert, XmlSignatureAlgorithm.RsaSha256, 2048);
        d1.IsTrusted.ShouldBeTrue();
        d2.IsTrusted.ShouldBeTrue();
        d2.Signer.ShouldBeSameAs(d1.Signer);

        // Warm ResolveCandidateCertificates & EvaluateSigner path past Tier-1 JIT threshold
        IReadOnlyList<X509Certificate2> c1 = policy.ResolveCandidateCertificates(hint);
        IReadOnlyList<X509Certificate2> c2 = policy.ResolveCandidateCertificates(XmlSignerHint.Empty);
        c1.ShouldHaveSingleItem();
        c2.ShouldHaveSingleItem();
        policy.ResolveCandidateCertificates(XmlSignerHint.Empty).ShouldBeSameAs(c2);
        long minAllocated = long.MaxValue;
        for (int attempt = 0; attempt < 3; attempt++)
        {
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
                    NUnit.Framework.Assert.Fail("Expected trusted signer.");
                _ = policy.ResolveCandidateCertificates(XmlSignerHint.Empty);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated < minAllocated)
                minAllocated = allocated;
            if (minAllocated == 0L)
                break;
        }
        minAllocated.ShouldBe(0L);
    }

    [Test]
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
            res.Mode.ShouldBe(XmlEncryptionMode.Content);
            string decryptedFrag = Encoding.UTF8.GetString(res.ToDecryptedUtf8Bytes());
            decryptedFrag.ShouldContain("<p:Leaf>hello</p:Leaf>",Shouldly.Case.Sensitive);
            decryptedFrag.ShouldContain("<Second>world</Second>",Shouldly.Case.Sensitive);
        }

        // Plaintext reaching combined outerDepth + innerDepth = MaxDepth + 1 (2 + 6 = 8 > 7) inside content fragment fails closed.
        byte[] deepDoc = Encoding.UTF8.GetBytes(
            "<Envelope xmlns=\"urn:env\"><Body Id=\"b1\"><A><B><C><D><E><F>too-deep</F></E></D></C></B></A></Body></Envelope>");
        byte[] encDeep = XmlEncryption.Encrypt(deepDoc, bodySelector, XmlEncryptionMode.Content, recipient);
        XmlSecurityException depthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(encDeep, bodySelector, resolver, atBoundary));
        depthEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
        depthEx.FailureCode.ShouldBe("CXML_SEC_LIMIT_DEPTH");
    }

    [Test]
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

            list.Count.ShouldBe(2);
            list[0].CipherReferenceUri.ShouldBe("cid:part1@example.org");
            list[0].KeyName.ShouldBe("k&d");
            list[0].CertificateDer.ToArray().ShouldBe(cert.RawData);
            list[1].CipherReferenceUri.ShouldBe("cid:part2@example.org");
            list[1].KeyName.ShouldBe("k&d");
            list[1].CertificateDer.IsEmpty.ShouldBeTrue();
        }
    }

    [Test]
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
        dec.RecipientKeyId.ShouldBe("enc-kid");
        Encoding.UTF8.GetString(dec.ToDecryptedUtf8Bytes()).ShouldBe("<Payload xmlns=\"urn:enc\">secret-after-sig</Payload>");
    }

    [Test]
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

        verified.References.Count.ShouldBe(targetCount);
        for (int i = 0; i < targetCount; i++)
        {
            VerifiedXmlReference r = verified.GetReference($"#id-{i}");
            r.XmlSelection.ShouldNotBeNull();
            Encoding.UTF8.GetString(r.XmlSelection!.ToUtf8Bytes()).ShouldContain($"v{i}",Shouldly.Case.Sensitive);
        }
    }
}
