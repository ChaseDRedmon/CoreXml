#pragma warning disable CXMLPQC001, SYSLIB5006 // Exercises experimental post-quantum APIs and .NET 10/11 PQ X.509/SPKI helpers.

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

public sealed class PostQuantumXmlSecurityTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

    private static (MLDsa Key, X509Certificate2 Cert) CreateSelfSignedMlDsaCert(MLDsaAlgorithm alg, string subject)
    {
        MLDsa key = MLDsa.GenerateKey(alg);
        var req = new CertificateRequest(new X500DistinguishedName(subject), key);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        X509Certificate2 cert = req.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(30));
        return (key, cert);
    }

    private static (MLDsa CaKey, X509Certificate2 CaCert, MLKem KemKey, X509Certificate2 KemCert) CreateMlKemCertSignedByCa(MLKemAlgorithm kemAlg)
    {
        MLDsa caKey = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa87);
        var caReq = new CertificateRequest(new X500DistinguishedName("CN=STX-PQ-CA.example.invalid"), caKey);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, critical: true));
        caReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.DigitalSignature, critical: true));
        X509Certificate2 caCert = caReq.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(30));

        MLKem kemKey = MLKem.GenerateKey(kemAlg);
        PublicKey kemPub = PublicKey.CreateFromSubjectPublicKeyInfo(kemKey.ExportSubjectPublicKeyInfo(), out _);
        var kemReq = new CertificateRequest(new X500DistinguishedName("CN=STX-KEM-Recipient.example.invalid"), kemPub, HashAlgorithmName.SHA384);
        kemReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, critical: true));
        X509SignatureGenerator sigGen = X509SignatureGenerator.CreateForMLDsa(caKey);
        X509Certificate2 kemCert = kemReq.Create(caCert.SubjectName, sigGen, BaseTime.AddDays(-1), BaseTime.AddDays(15), [1, 2, 3, 4]);
        return (caKey, caCert, kemKey, kemCert);
    }

    private static byte[] ExtractSignatureValueBytes(byte[] signedXml)
    {
        string xml = Encoding.UTF8.GetString(signedXml);
        int start = xml.IndexOf("<SignatureValue", StringComparison.Ordinal);
        (start >= 0).ShouldBeTrue();
        int contentStart = xml.IndexOf('>', start) + 1;
        int end = xml.IndexOf("</SignatureValue>", contentStart, StringComparison.Ordinal);
        (end > contentStart).ShouldBeTrue();
        return Convert.FromBase64String(xml[contentStart..end].Trim());
    }

    private static byte[] ExtractCipherValueBytes(byte[] encryptedXml)
    {
        string xml = Encoding.UTF8.GetString(encryptedXml);
        int start = xml.IndexOf("<xenc:EncryptedKey", StringComparison.Ordinal);
        (start >= 0).ShouldBeTrue();
        int cvStart = xml.IndexOf("<xenc:CipherValue>", start, StringComparison.Ordinal);
        (cvStart >= 0).ShouldBeTrue();
        cvStart += "<xenc:CipherValue>".Length;
        int cvEnd = xml.IndexOf("</xenc:CipherValue>", cvStart, StringComparison.Ordinal);
        (cvEnd > cvStart).ShouldBeTrue();
        return Convert.FromBase64String(xml[cvStart..cvEnd].Trim());
    }

    [Test]
    public void Capabilities_report_host_MLDsa_and_MLKem_support_and_default_profiles_reject_PQ_URIs()
    {
        XmlCryptoProviderCapabilities.IsMlDsaSupported.ShouldBe(MLDsa.IsSupported);
        XmlCryptoProviderCapabilities.IsMlKemSupported.ShouldBe(MLKem.IsSupported);
        XmlSecurityAlgorithmUris.MlDsa44.ShouldBe("http://www.w3.org/2026/08/xmldsig-more#ml-dsa-44");
        XmlSecurityAlgorithmUris.MlDsa65.ShouldBe("http://www.w3.org/2026/08/xmldsig-more#ml-dsa-65");
        XmlSecurityAlgorithmUris.MlDsa87.ShouldBe("http://www.w3.org/2026/08/xmldsig-more#ml-dsa-87");
        XmlSecurityAlgorithmUris.MlKem512.ShouldBe("http://www.w3.org/2026/08/xmldsig-more#ml-kem-512");
        XmlSecurityAlgorithmUris.MlKem768.ShouldBe("http://www.w3.org/2026/08/xmldsig-more#ml-kem-768");
        XmlSecurityAlgorithmUris.MlKem1024.ShouldBe("http://www.w3.org/2026/08/xmldsig-more#ml-kem-1024");

        XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1.IsSignatureAlgorithmUriAllowed(XmlSecurityAlgorithmUris.MlDsa87).ShouldBeFalse();
        XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1.IsKeyManagementAlgorithmUriAllowed(XmlSecurityAlgorithmUris.MlKem1024).ShouldBeFalse();
    }
    [TestCase("44",2420)]
    [TestCase("65",3309)]
    [TestCase("87",4627)]
    public async Task MlDsa_AllParameterSets_Enveloped_Enveloping_Detached_And_MultiRef_RoundTrip(string level, int expectedSigBytes)
    {
        if (!MLDsa.IsSupported)
            return;

        (MLDsaAlgorithm alg, string uri) = level switch
        {
            "44" => (MLDsaAlgorithm.MLDsa44, XmlSecurityAlgorithmUris.MlDsa44),
            "65" => (MLDsaAlgorithm.MLDsa65, XmlSecurityAlgorithmUris.MlDsa65),
            _ => (MLDsaAlgorithm.MLDsa87, XmlSecurityAlgorithmUris.MlDsa87),
        };

        using var pair = new DisposableCertPair(CreateSelfSignedMlDsaCert(alg, $"CN=mldsa-{level}.example.invalid"));
        var clock = new FixedClock(BaseTime);
        var trust = new PinnedCertificateTrustPolicy([pair.Cert], timeProvider: clock);

        XmlSignatureProfile envProfile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1.WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithSignatureProvider(new XmlMlDsaSignatureProvider([uri])),
            allowedSignatureAlgorithmUris: [uri],
            outboundSignatureAlgorithmUri: uri);
        XmlSignatureProfile multiProfile = XmlSignatureProfile.MultiReferenceStrictClassicalExcC14nV1.WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithSignatureProvider(new XmlMlDsaSignatureProvider([uri])),
            allowedSignatureAlgorithmUris: [uri],
            outboundSignatureAlgorithmUri: uri);

        envProfile.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);
        multiProfile.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);

        // Enveloped using borrowed MLDsa handle (verify not disposed after Sign!)
        byte[] xml = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:pq\" Id=\"d1\"><Value>quantum</Value></Doc>");
        XmlTargetSelector target = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:pq"), XmlIdAttributeRule.Id);
        byte[] signedEnv = XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromMlDsa(pair.Key, pair.Cert),
            new XmlSigningOptions { Profile = envProfile, DigestAlgorithm = XmlDigestAlgorithm.Sha384 });

        // Borrowed key must still be usable
        byte[] probeSig = new byte[expectedSigBytes];
        pair.Key.SignData("still-alive"u8, probeSig);
        ExtractSignatureValueBytes(signedEnv).Length.ShouldBe(expectedSigBytes);

        using (VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(
            signedEnv, target, trust, new XmlVerificationOptions { Profile = envProfile }))
        {
            ver.AlgorithmUri.ShouldBe(uri);
            ver.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);
        }

        // Enveloped using X509Certificate2 with embedded ML-DSA private key
        byte[] signedCert = XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromCertificate(pair.Cert),
            new XmlSigningOptions { Profile = envProfile, DigestAlgorithm = XmlDigestAlgorithm.Sha384 });
        using (VerifiedXmlSelection verCert = XmlEnvelopedSignature.Verify(
            signedCert, target, trust, new XmlVerificationOptions { Profile = envProfile }))
        {
            verCert.AlgorithmUri.ShouldBe(uri);
            verCert.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);
        }

        // Enveloping ds:Object
        byte[] objXml = "<Item xmlns=\"urn:pq\">hi</Item>"u8.ToArray();
        byte[] signedEnveloping = XmlStreamingSignature.SignEnvelopingXml(
            objXml,
            "obj1",
            XmlSigningCredentials.FromMlDsa(pair.Key, pair.Cert),
            new XmlSigningOptions { Profile = multiProfile, DigestAlgorithm = XmlDigestAlgorithm.Sha384 });
        using (VerifiedXmlSignatureBundle verObj = await XmlStreamingSignature.VerifyMultiReferenceAsync(
            signedEnveloping,
            [XmlExpectedReference.ForEnvelopingXmlObject("obj1")],
            expectedSignatureParent: null,
            trust,
            new XmlVerificationOptions { Profile = multiProfile }))
        {
            verObj.AlgorithmUri.ShouldBe(uri);
            verObj.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);
        }

        // Detached binary
        byte[] payload = "detached-pq-binary"u8.ToArray();
        byte[] signedDetached = await XmlStreamingSignature.SignDetachedAsync(
            [XmlDetachedResource.FromBinary("urn:pq:blob", payload)],
            XmlSigningCredentials.FromMlDsa(pair.Key, pair.Cert),
            new XmlSigningOptions { Profile = multiProfile, DigestAlgorithm = XmlDigestAlgorithm.Sha384 });
        using (VerifiedXmlSignatureBundle verDet = await XmlStreamingSignature.VerifyMultiReferenceAsync(
            signedDetached,
            [XmlExpectedReference.ForDetachedResource(XmlDetachedResource.FromBinary("urn:pq:blob", payload))],
            expectedSignatureParent: null,
            trust,
            new XmlVerificationOptions { Profile = multiProfile }))
        {
            verDet.AlgorithmUri.ShouldBe(uri);
            verDet.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);
        }

        // Multi-reference (same-doc XML + detached binary)
        byte[] multiDoc = "<Envelope xmlns=\"urn:pq\"><Part Id=\"p1\">alpha</Part><SigHost/></Envelope>"u8.ToArray();
        var partSel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Part", "urn:pq"), XmlIdAttributeRule.Id, [new XmlExpandedName("Envelope", "urn:pq")]);
        var sigHost = XmlTargetSelector.ForElement(new XmlExpandedName("SigHost", "urn:pq"), [new XmlExpandedName("Envelope", "urn:pq")]);
        byte[] signedMulti = await XmlStreamingSignature.SignMultiReferenceAsync(
            multiDoc,
            [partSel],
            sigHost,
            XmlSigningCredentials.FromMlDsa(pair.Key, pair.Cert),
            [XmlDetachedResource.FromBinary("urn:pq:att", payload)],
            new XmlSigningOptions { Profile = multiProfile, DigestAlgorithm = XmlDigestAlgorithm.Sha384 });
        using (VerifiedXmlSignatureBundle verMulti = await XmlStreamingSignature.VerifyMultiReferenceAsync(
            signedMulti,
            [
                XmlExpectedReference.ForIdentifiedElement(partSel),
                XmlExpectedReference.ForDetachedResource(XmlDetachedResource.FromBinary("urn:pq:att", payload)),
            ],
            sigHost,
            trust,
            new XmlVerificationOptions { Profile = multiProfile }))
        {
            verMulti.References.Count.ShouldBe(2);
            verMulti.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);
        }
    }
    [TestCase(0)]
    [TestCase(32)]
    [TestCase(255)]
    public async Task MlDsa_SignatureContext_RoundTrips_And_Rejects_Tamper_Oversize_And_Classical(int ctxLength)
    {
        if (!MLDsa.IsSupported)
            return;

        using var pair = new DisposableCertPair(CreateSelfSignedMlDsaCert(MLDsaAlgorithm.MLDsa65, "CN=mldsa-ctx.example.invalid"));
        var clock = new FixedClock(BaseTime);
        var trust = new PinnedCertificateTrustPolicy([pair.Cert], timeProvider: clock);
        byte[] ctx = new byte[ctxLength];
        for (int i = 0; i < ctx.Length; i++)
            ctx[i] = (byte)(i + 1);

        byte[] xml = "<Doc xmlns=\"urn:ctx\" Id=\"c1\"><Body>ctx-test</Body></Doc>"u8.ToArray();
        XmlTargetSelector target = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:ctx"), XmlIdAttributeRule.Id);

        byte[] signed = XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromMlDsa(pair.Key, pair.Cert),
            new XmlSigningOptions
            {
                Profile = XmlSignatureProfile.PostQuantumV1,
                DigestAlgorithm = XmlDigestAlgorithm.Sha384,
                SignatureMethodParameters = new XmlSignatureMethodParameters(ctx),
            });

        using (VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(
            signed, target, trust, new XmlVerificationOptions { Profile = XmlSignatureProfile.PostQuantumV1 }))
        {
            ver.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);
        }

        if (ctxLength > 0)
        {
            string xmlText = Encoding.UTF8.GetString(signed);
            xmlText.ShouldContain("SignatureContext",Shouldly.Case.Sensitive);

            // Tamper the Base64 context value (flip first character)
            byte[] flipped = (byte[])ctx.Clone();
            flipped[0] ^= 0xFF;
            string tamperedText = xmlText.Replace(Convert.ToBase64String(ctx), Convert.ToBase64String(flipped), StringComparison.Ordinal);
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(
                Encoding.UTF8.GetBytes(tamperedText), target, trust, new XmlVerificationOptions { Profile = XmlSignatureProfile.PostQuantumV1 }));

            // Multi-reference roundtrip with context
            byte[] multiDoc = "<Env xmlns=\"urn:ctx\"><Item Id=\"m1\">val</Item></Env>"u8.ToArray();
            var itemSel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Item", "urn:ctx"), XmlIdAttributeRule.Id, [new XmlExpandedName("Env", "urn:ctx")]);
            var envSel = XmlTargetSelector.ForElement(new XmlExpandedName("Env", "urn:ctx"));
            byte[] signedMulti = await XmlStreamingSignature.SignMultiReferenceAsync(
                multiDoc,
                [itemSel],
                envSel,
                XmlSigningCredentials.FromMlDsa(pair.Key, pair.Cert),
                detachedResources: null,
                new XmlSigningOptions
                {
                    Profile = XmlSignatureProfile.MultiReferencePostQuantumV1,
                    DigestAlgorithm = XmlDigestAlgorithm.Sha384,
                    SignatureMethodParameters = new XmlSignatureMethodParameters(ctx),
                });
            using VerifiedXmlSignatureBundle verMulti = await XmlStreamingSignature.VerifyMultiReferenceAsync(
                signedMulti,
                [XmlExpectedReference.ForIdentifiedElement(itemSel)],
                envSel,
                trust,
                new XmlVerificationOptions { Profile = XmlSignatureProfile.MultiReferencePostQuantumV1 });
            verMulti.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);
        }

        // 256-byte context rejected fail-closed
        XmlSecurityException overEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromMlDsa(pair.Key, pair.Cert),
            new XmlSigningOptions
            {
                Profile = XmlSignatureProfile.PostQuantumV1,
                DigestAlgorithm = XmlDigestAlgorithm.Sha384,
                SignatureMethodParameters = new XmlSignatureMethodParameters(new byte[256]),
            }));
        overEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        // Classical RSA signature rejects non-empty SignatureMethodParameters
        using var rsa = RSA.Create(3072);
        var req = new CertificateRequest("CN=rsa-noparams.example.invalid", rsa, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        using X509Certificate2 rsaCert = req.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(1));
        XmlSecurityException classicalEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromCertificate(rsaCert),
            new XmlSigningOptions
            {
                Profile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1,
                SignatureMethodParameters = new XmlSignatureMethodParameters(new byte[] { 1, 2, 3 }),
            }));
        classicalEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
    }
    [TestCase("512",768,false)]
    [TestCase("768",1088,false)]
    [TestCase("1024",1568,false)]
    [TestCase("1024",1568,true)]
    public void MlKem_AllParameterSets_Element_Content_Detached_And_Tamper_Rejection(string level, int expectedCtLen, bool useSha512Hkdf)
    {
        if (!MLKem.IsSupported)
            return;

        (MLKemAlgorithm alg, string uri) = level switch
        {
            "512" => (MLKemAlgorithm.MLKem512, XmlSecurityAlgorithmUris.MlKem512),
            "768" => (MLKemAlgorithm.MLKem768, XmlSecurityAlgorithmUris.MlKem768),
            _ => (MLKemAlgorithm.MLKem1024, XmlSecurityAlgorithmUris.MlKem1024),
        };

        (MLDsa caKey, X509Certificate2 caCert, MLKem kemKey, X509Certificate2 kemCert) = CreateMlKemCertSignedByCa(alg);
        using (caKey)
        using (caCert)
        using (kemKey)
        using (kemCert)
        {
            var kemProv = new XmlMlKemKeyManagementProvider([uri], useSha512Hkdf ? HashAlgorithmName.SHA512 : HashAlgorithmName.SHA384);
            XmlEncryptionProfile profile = XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1.WithCryptoProviders(
                XmlCryptoProviderSet.Empty.WithKeyManagementProvider(kemProv),
                allowedKeyManagementAlgorithmUris: [uri],
                outboundKeyManagementAlgorithmUri: uri);
            XmlEncryptionProfile detachedProfile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1.WithCryptoProviders(
                XmlCryptoProviderSet.Empty.WithKeyManagementProvider(kemProv),
                allowedKeyManagementAlgorithmUris: [uri],
                outboundKeyManagementAlgorithmUri: uri);

            profile.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);

            byte[] doc = "<Order xmlns=\"urn:kem\"><Secret><Card>4111-SYNTH</Card></Secret></Order>"u8.ToArray();
            var secretSel = XmlTargetSelector.ForElement(new XmlExpandedName("Secret", "urn:kem"), [new XmlExpandedName("Order", "urn:kem")]);
            var encDataSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace), [new XmlExpandedName("Order", "urn:kem")]);
            XmlEncryptionRecipient recipient = XmlEncryptionRecipient.FromMlKem(kemKey, "kem-k1", kemCert);
            IXmlKeyMaterialResolver resolver = StaticKeyMaterialResolver.FromMlKem(kemKey, "kem-k1");

            // #Element
            byte[] encElem = XmlEncryption.Encrypt(doc, secretSel, XmlEncryptionMode.Element, recipient, new XmlEncryptionOptions { Profile = profile });
            byte[] kemAndWrap = ExtractCipherValueBytes(encElem);
            kemAndWrap.Length.ShouldBe(expectedCtLen + 40); // CT || AES-256-KW(32-byte CEK -> 40 bytes)
            Encoding.UTF8.GetString(encElem).ShouldNotContain("4111-SYNTH",Shouldly.Case.Sensitive);

            using (DecryptedXmlResult decElem = XmlEncryption.Decrypt(encElem, encDataSel, resolver, new XmlDecryptionOptions { Profile = profile }))
            {
                decElem.KeyManagementAlgorithmUri.ShouldBe(uri);
                decElem.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);
                Encoding.UTF8.GetString(decElem.ToDecryptedUtf8Bytes()).ShouldContain("4111-SYNTH",Shouldly.Case.Sensitive);
            }

            // #Content
            byte[] encContent = XmlEncryption.Encrypt(doc, secretSel, XmlEncryptionMode.Content, recipient, new XmlEncryptionOptions { Profile = profile });
            using (DecryptedXmlResult decContent = XmlEncryption.Decrypt(encContent, secretSel, resolver, new XmlDecryptionOptions { Profile = profile }))
            {
                decContent.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);
                Encoding.UTF8.GetString(decContent.ToDecryptedUtf8Bytes()).ShouldContain("4111-SYNTH",Shouldly.Case.Sensitive);
            }

            // Tampered KEM ciphertext -> uniform CXML_SEC_DECRYPTION_FAILED
            byte[] badCt = (byte[])kemAndWrap.Clone();
            badCt[0] ^= 0x01;
            string tamperedCtXml = Encoding.UTF8.GetString(encElem).Replace(Convert.ToBase64String(kemAndWrap), Convert.ToBase64String(badCt), StringComparison.Ordinal);
            XmlSecurityException ctEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(tamperedCtXml), encDataSel, resolver, new XmlDecryptionOptions { Profile = profile }));
            ctEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");

            // Tampered wrapped CEK -> uniform CXML_SEC_DECRYPTION_FAILED
            byte[] badWrap = (byte[])kemAndWrap.Clone();
            badWrap[^1] ^= 0x01;
            string tamperedWrapXml = Encoding.UTF8.GetString(encElem).Replace(Convert.ToBase64String(kemAndWrap), Convert.ToBase64String(badWrap), StringComparison.Ordinal);
            XmlSecurityException wrapEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(tamperedWrapXml), encDataSel, resolver, new XmlDecryptionOptions { Profile = profile }));
            wrapEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");

            // Detached <xenc:CipherReference> binary
            byte[] binary = Encoding.UTF8.GetBytes("detached-kem-secret-payload");
            using DetachedEncryptedBinaryResult detEnc = XmlEncryption.EncryptDetachedBinary(
                binary, "cid:part1", "http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Content-Only",
                recipient, new XmlEncryptionOptions { Profile = detachedProfile });
            byte[] descXml = detEnc.ToEncryptedDataXmlUtf8Bytes();
            var descriptors = XmlEncryption.ParseDetachedEncryptedDataDescriptors(descXml, [], new XmlDecryptionOptions { Profile = detachedProfile });
            using DetachedDecryptedBinaryResult detDec = XmlEncryption.DecryptDetachedBinary(
                detEnc.CipherPayload.Span, descriptors[0], resolver, new XmlDecryptionOptions { Profile = detachedProfile });
            detDec.Plaintext.ToArray().ShouldBe(binary);
            detDec.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);

            // Tampered GCM tag in detached ciphertext -> uniform CXML_SEC_DECRYPTION_FAILED
            byte[] badPayload = detEnc.CipherPayload.ToArray();
            badPayload[^1] ^= 0x80;
            XmlSecurityException tagEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.DecryptDetachedBinary(
                badPayload.AsSpan(), descriptors[0], resolver, new XmlDecryptionOptions { Profile = detachedProfile }));
            tagEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");

            // Borrowed MLKem handle must still be usable
            byte[] probeCt = new byte[expectedCtLen];
            byte[] probeSs = new byte[32];
            kemKey.Encapsulate(probeCt, probeSs);
            CryptographicOperations.ZeroMemory(probeSs);
        }
    }

    [Test]
    public void ParameterSet_Downgrade_Rejected_And_X509_Chain_And_DerEncodedKeyValue_Validated()
    {
        if (!MLDsa.IsSupported || !MLKem.IsSupported)
            return;

        // ML-DSA-65 cert rejected under CNSA 2.0 (ML-DSA-87 only)
        using var dsa65 = new DisposableCertPair(CreateSelfSignedMlDsaCert(MLDsaAlgorithm.MLDsa65, "CN=mldsa65.example.invalid"));
        byte[] xml = "<Doc xmlns=\"urn:cnsa\" Id=\"x1\">test</Doc>"u8.ToArray();
        var target = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:cnsa"), XmlIdAttributeRule.Id);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(
            xml, target, XmlSigningCredentials.FromMlDsa(dsa65.Key, dsa65.Cert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.Cnsa20V1, DigestAlgorithm = XmlDigestAlgorithm.Sha384 }));

        // X.509 ML-DSA CA -> ML-KEM recipient cert chain
        (MLDsa caKey, X509Certificate2 caCert, MLKem kemKey, X509Certificate2 kemCert) = CreateMlKemCertSignedByCa(MLKemAlgorithm.MLKem1024);
        using (caKey)
        using (caCert)
        using (kemKey)
        using (kemCert)
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(caCert);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationTime = BaseTime.UtcDateTime;
            chain.Build(kemCert).ShouldBeTrue();

            // dsig11:DEREncodedKeyValue validation for ML-DSA and ML-KEM SPKIs
            byte[] dsaSpki = dsa65.Key.ExportSubjectPublicKeyInfo();
            byte[] kemSpki = kemKey.ExportSubjectPublicKeyInfo();
            byte[] dsaKeyInfo = Encoding.UTF8.GetBytes(
                $"<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:KeyValue><dsig11:DEREncodedKeyValue xmlns:dsig11=\"http://www.w3.org/2009/xmldsig11#\">{Convert.ToBase64String(dsaSpki)}</dsig11:DEREncodedKeyValue></ds:KeyValue></ds:KeyInfo>");
            XmlParsedKeyInfo parsedDsa = XmlKeyInfoMatcher.ParseKeyInfo(dsaKeyInfo);
            parsedDsa.SubjectPublicKeyInfo.ToArray().ShouldBe(dsaSpki);

            byte[] kemKeyInfo = Encoding.UTF8.GetBytes(
                $"<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:KeyValue><dsig11:DEREncodedKeyValue xmlns:dsig11=\"http://www.w3.org/2009/xmldsig11#\">{Convert.ToBase64String(kemSpki)}</dsig11:DEREncodedKeyValue></ds:KeyValue></ds:KeyInfo>");
            XmlParsedKeyInfo parsedKem = XmlKeyInfoMatcher.ParseKeyInfo(kemKeyInfo);
            parsedKem.SubjectPublicKeyInfo.ToArray().ShouldBe(kemSpki);

            // Truncated ML-DSA SPKI rejected fail-closed
            byte[] badSpki = dsaSpki[..^4];
            byte[] badKeyInfo = Encoding.UTF8.GetBytes(
                $"<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:KeyValue><dsig11:DEREncodedKeyValue xmlns:dsig11=\"http://www.w3.org/2009/xmldsig11#\">{Convert.ToBase64String(badSpki)}</dsig11:DEREncodedKeyValue></ds:KeyValue></ds:KeyInfo>");
            XmlSecurityException spkiEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlKeyInfoMatcher.ParseKeyInfo(badKeyInfo));
            spkiEx.FailureCode.ShouldBe("CXML_KEYINFO_INVALID_DER_SPKI");

            // Conflicting X509Certificate vs DEREncodedKeyValue rejected
            byte[] conflictKeyInfo = Encoding.UTF8.GetBytes(
                $"<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:X509Data><ds:X509Certificate>{Convert.ToBase64String(dsa65.Cert.RawData)}</ds:X509Certificate></ds:X509Data><ds:KeyValue><dsig11:DEREncodedKeyValue xmlns:dsig11=\"http://www.w3.org/2009/xmldsig11#\">{Convert.ToBase64String(kemSpki)}</dsig11:DEREncodedKeyValue></ds:KeyValue></ds:KeyInfo>");
            XmlSecurityException conflictEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlKeyInfoMatcher.ParseKeyInfo(conflictKeyInfo));
            conflictEx.FailureCode.ShouldBe("CXML_KEYINFO_CONFLICTING_KEYS");
        }
    }

    [Test]
    public void Fips203_204_DeterministicSeed_Vectors_And_UnsupportedProvider_FailClosed()
    {
        if (MLDsa.IsSupported && MLKem.IsSupported)
        {
            byte[] dsaSeed = new byte[32];
            byte[] kemSeed = new byte[64];
            for (int i = 0; i < dsaSeed.Length; i++) dsaSeed[i] = (byte)(i + 1);
            for (int i = 0; i < kemSeed.Length; i++) kemSeed[i] = (byte)(i + 10);

            using MLDsa dsaA = MLDsa.ImportMLDsaPrivateSeed(MLDsaAlgorithm.MLDsa87, dsaSeed);
            using MLDsa dsaB = MLDsa.ImportMLDsaPrivateSeed(MLDsaAlgorithm.MLDsa87, dsaSeed);
            dsaB.ExportSubjectPublicKeyInfo().ShouldBe(dsaA.ExportSubjectPublicKeyInfo());

            using MLKem kemA = MLKem.ImportPrivateSeed(MLKemAlgorithm.MLKem1024, kemSeed);
            using MLKem kemB = MLKem.ImportPrivateSeed(MLKemAlgorithm.MLKem1024, kemSeed);
            kemB.ExportSubjectPublicKeyInfo().ShouldBe(kemA.ExportSubjectPublicKeyInfo());
        }

        // Fail-closed UnsupportedProvider check
        var unsupportedSig = new UnsupportedStubSigProvider();
        XmlSignatureProfile stubProfile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1.WithCryptoProviders(
            XmlCryptoProviderSet.Empty.WithSignatureProvider(unsupportedSig),
            allowedSignatureAlgorithmUris: ["urn:stx:test:unsupported-pq"],
            outboundSignatureAlgorithmUri: "urn:stx:test:unsupported-pq");
        using var rsa = RSA.Create(3072);
        var req = new CertificateRequest("CN=stub.example.invalid", rsa, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        using X509Certificate2 cert = req.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(1));
        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(
            "<Doc Id=\"s1\">x</Doc>"u8,
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc"), XmlIdAttributeRule.Id),
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions { Profile = stubProfile }));
        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedProvider);
    }

    private sealed class DisposableCertPair((MLDsa Key, X509Certificate2 Cert) pair) : IDisposable
    {
        public MLDsa Key { get; } = pair.Key;
        public X509Certificate2 Cert { get; } = pair.Cert;
        public void Dispose()
        {
            Cert.Dispose();
            Key.Dispose();
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class UnsupportedStubSigProvider : IXmlSignatureAlgorithmProvider
    {
        public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; } =
            [new XmlAlgorithmUri("urn:stx:test:unsupported-pq", XmlAlgorithmSecurityTier.PostQuantum, XmlCryptoLifecycleStage.Preview)];
        public bool Supports(string algorithmUri) => string.Equals(algorithmUri, "urn:stx:test:unsupported-pq", StringComparison.Ordinal);
        public bool IsSupportedOnCurrentPlatform(string algorithmUri) => false;
        public bool IsSignatureLengthValid(string algorithmUri, int signatureByteLength, XmlKeyConstraintPolicy keyConstraints) => true;
        public void ValidateSigningKey(string algorithmUri, XmlSigningCredentials credentials, XmlKeyConstraintPolicy keyConstraints) { }
        public XmlTrustDecision ValidateVerificationKey(string algorithmUri, X509Certificate2 certificate, XmlKeyConstraintPolicy keyConstraints) => XmlTrustDecision.Untrusted("CXML_SEC_UNSUPPORTED_PROVIDER");
        public byte[] Sign(ReadOnlySpan<byte> canonicalSignedInfo, string algorithmUri, XmlSigningCredentials credentials, XmlSignatureMethodParameters? parameters = null) => throw new NotSupportedException();
        public bool Verify(ReadOnlySpan<byte> canonicalSignedInfo, ReadOnlySpan<byte> signatureBytes, string algorithmUri, X509Certificate2 signerCertificate, XmlSignatureMethodParameters? parameters = null) => false;
    }
}
