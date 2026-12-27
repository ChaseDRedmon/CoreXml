using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using CoreXml.Dom;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

public sealed class ModernAlgorithmsAndKeyAgreementTests
{
    private static X509Certificate2 CreateEphemeralRsaCert(string subject, int keySize = 2048)
    {
        using RSA rsa = RSA.Create(keySize);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
    }

    private static X509Certificate2 CreateEphemeralEcdsaCert(string subject, ECCurve curve, HashAlgorithmName hash)
    {
        using ECDsa ecdsa = ECDsa.Create(curve);
        var req = new CertificateRequest(subject, ecdsa, hash);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
    }

    private static XmlSignatureProfile MakeEnvelopedProfile(XmlSignatureAlgorithm alg, XmlDigestAlgorithm digest = XmlDigestAlgorithm.Sha256) =>
        new(
            name: $"test-env-{alg}-{digest}",
            allowedSignatureAlgorithms: [alg],
            allowedDigestAlgorithms: [digest],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
            idAttributeRule: XmlIdAttributeRule.Id);

    private static byte[] ReplaceSignatureValue(byte[] signedXml, byte[] newSigBytes)
    {
        string xml = Encoding.UTF8.GetString(signedXml);
        int start = xml.IndexOf("<SignatureValue", StringComparison.Ordinal);
        int gt = xml.IndexOf('>', start);
        int end = xml.IndexOf("</SignatureValue>", gt, StringComparison.Ordinal);
        string updated = xml[..(gt + 1)] + Convert.ToBase64String(newSigBytes) + xml[end..];
        return Encoding.UTF8.GetBytes(updated);
    }

    private static byte[] ExtractSignatureValue(byte[] signedXml)
    {
        string xml = Encoding.UTF8.GetString(signedXml);
        int start = xml.IndexOf("<SignatureValue", StringComparison.Ordinal);
        int gt = xml.IndexOf('>', start);
        int end = xml.IndexOf("</SignatureValue>", gt, StringComparison.Ordinal);
        return Convert.FromBase64String(xml[(gt + 1)..end]);
    }
    [TestCase(256)]
    [TestCase(384)]
    [TestCase(521)]
    public async Task Ecdsa_enveloped_enveloping_detached_and_multiref_round_trip_with_exact_p1363_lengths(int curveBits)
    {
        (ECCurve curve, XmlSignatureAlgorithm sigAlg, XmlDigestAlgorithm digestAlg, HashAlgorithmName hashName, int expectedSigBytes) = curveBits switch
        {
            256 => (ECCurve.NamedCurves.nistP256, XmlSignatureAlgorithm.EcdsaSha256, XmlDigestAlgorithm.Sha256, HashAlgorithmName.SHA256, 64),
            384 => (ECCurve.NamedCurves.nistP384, XmlSignatureAlgorithm.EcdsaSha384, XmlDigestAlgorithm.Sha384, HashAlgorithmName.SHA384, 96),
            _ => (ECCurve.NamedCurves.nistP521, XmlSignatureAlgorithm.EcdsaSha512, XmlDigestAlgorithm.Sha512, HashAlgorithmName.SHA512, 132),
        };

        using ECDsa key = ECDsa.Create(curve);
        var req = new CertificateRequest($"CN=ec-{curveBits}.example.invalid", key, hashName);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
        var trust = new PinnedCertificateTrustPolicy([cert]);

        byte[] payload = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:ec\" Id=\"d1\"><Body>modern</Body></Doc>");
        XmlTargetSelector idTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:ec"), XmlIdAttributeRule.Id);

        // 1. Enveloped (borrowed ECDsa handle via FromEcdsa)
        XmlSignatureProfile envProfile = MakeEnvelopedProfile(sigAlg, digestAlg);
        byte[] signed = XmlEnvelopedSignature.Sign(
            payload,
            idTarget,
            XmlSigningCredentials.FromEcdsa(key, cert),
            new XmlSigningOptions { Profile = envProfile, SignatureAlgorithm = sigAlg, DigestAlgorithm = digestAlg });

        byte[] sigBytes = ExtractSignatureValue(signed);
        sigBytes.Length.ShouldBe(expectedSigBytes);

        using (VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
            signed,
            idTarget,
            trust,
            new XmlVerificationOptions { Profile = envProfile }))
        {
            verified.TargetId.ShouldBe("d1");
        }

        // Borrowed key was NOT disposed by library.
        key.KeySize.ShouldBe(curveBits);

        // 2. Reject mathematically valid DER-encoded signature over the actual canonical SignedInfo bytes (must be exact IEEE P1363).
        string signedXmlStr = Encoding.UTF8.GetString(signed);
        int siStart = signedXmlStr.IndexOf("<SignedInfo", StringComparison.Ordinal);
        int siEnd = signedXmlStr.IndexOf("</SignedInfo>", siStart, StringComparison.Ordinal) + "</SignedInfo>".Length;
        byte[] actualCanonicalSignedInfo = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes(signedXmlStr[siStart..siEnd]),
            new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments });
        byte[] derSig = key.SignData(actualCanonicalSignedInfo, hashName, DSASignatureFormat.Rfc3279DerSequence);
        key.VerifyData(actualCanonicalSignedInfo, derSig, hashName, DSASignatureFormat.Rfc3279DerSequence).ShouldBeTrue();
        derSig.Length.ShouldNotBe(expectedSigBytes);
        byte[] derSubstituted = ReplaceSignatureValue(signed, derSig);
        XmlSecurityException derEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(derSubstituted, idTarget, trust, new XmlVerificationOptions { Profile = envProfile }));
        derEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);

        // 3. Reject truncated signature.
        byte[] truncSubstituted = ReplaceSignatureValue(signed, sigBytes[..^1]);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(truncSubstituted, idTarget, trust, new XmlVerificationOptions { Profile = envProfile }));

        // 4. Enveloping XML object
        var envObjProfile = new XmlSignatureProfile(
            $"test-enveloping-{sigAlg}",
            [sigAlg],
            [digestAlg],
            [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            [XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
            XmlIdAttributeRule.Id,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: false);
        byte[] enveloping = XmlStreamingSignature.SignEnvelopingXml(
            Encoding.UTF8.GetBytes("<Item xmlns=\"urn:ec\">42</Item>"),
            "obj-1",
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions { Profile = envObjProfile, SignatureAlgorithm = sigAlg, DigestAlgorithm = digestAlg });
        using (VerifiedXmlSignatureBundle envBundle = await XmlStreamingSignature.VerifyEnvelopingAsync(
            enveloping,
            "obj-1",
            XmlEnvelopingObjectKind.CanonicalizedXml,
            trust,
            new XmlVerificationOptions { Profile = envObjProfile }))
        {
            envBundle.References.ShouldHaveSingleItem();
        }

        // 5. Detached binary
        var detProfile = new XmlSignatureProfile(
            $"test-det-{sigAlg}",
            [sigAlg],
            [digestAlg],
            [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            [],
            XmlIdAttributeRule.Id,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: false,
            allowMultipleReferences: true,
            allowDetachedReferences: true);
        var binRes = XmlDetachedResource.FromBinary("urn:payload:bin", "hello-ecdsa"u8.ToArray());
        byte[] detached = await XmlStreamingSignature.SignDetachedAsync(
            [binRes],
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions { Profile = detProfile, SignatureAlgorithm = sigAlg, DigestAlgorithm = digestAlg });
        using (VerifiedXmlSignatureBundle detBundle = await XmlStreamingSignature.VerifyDetachedAsync(
            detached,
            [binRes],
            trust,
            new XmlVerificationOptions { Profile = detProfile }))
        {
            detBundle.References.ShouldHaveSingleItem();
        }
    }

    [Test]
    public void Ecdsa_rejects_curve_mismatch_and_duplicate_id_xsw()
    {
        using X509Certificate2 p256Cert = CreateEphemeralEcdsaCert("CN=p256.example.invalid", ECCurve.NamedCurves.nistP256, HashAlgorithmName.SHA256);
        using X509Certificate2 p384Cert = CreateEphemeralEcdsaCert("CN=p384.example.invalid", ECCurve.NamedCurves.nistP384, HashAlgorithmName.SHA384);

        byte[] xml = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:ec\" Id=\"d1\"><V>1</V></Doc>");
        XmlTargetSelector target = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:ec"), XmlIdAttributeRule.Id);

        // Signing with P-256 cert under EcdsaSha384 fails closed.
        XmlSignatureProfile p384Profile = MakeEnvelopedProfile(XmlSignatureAlgorithm.EcdsaSha384, XmlDigestAlgorithm.Sha384);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromCertificate(p256Cert),
            new XmlSigningOptions { Profile = p384Profile, SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha384, DigestAlgorithm = XmlDigestAlgorithm.Sha384 }));

        // Verifying P-384 signature against P-256 trust anchor fails closed.
        byte[] signed384 = XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromCertificate(p384Cert),
            new XmlSigningOptions { Profile = p384Profile, SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha384, DigestAlgorithm = XmlDigestAlgorithm.Sha384 });
        XmlSecurityException untrusted = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(signed384, target, new PinnedCertificateTrustPolicy([p256Cert]), new XmlVerificationOptions { Profile = p384Profile }));
        untrusted.FailureKind.ShouldBe(XmlSecurityFailureKind.UntrustedSigner);

        // Duplicate ID injection rejected (XSW defense).
        byte[] dupId = Encoding.UTF8.GetBytes("<Root><Doc xmlns=\"urn:ec\" Id=\"d1\"><V>1</V></Doc><Doc xmlns=\"urn:ec\" Id=\"d1\"><V>evil</V></Doc></Root>");
        XmlSecurityException xswEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Sign(
                dupId,
                XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:ec"), XmlIdAttributeRule.Id, [new XmlExpandedName("Root", string.Empty)]),
                XmlSigningCredentials.FromCertificate(p256Cert),
                new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedEcdsaSha256ExcC14nV1, SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha256 }));
        xswEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
    }
    [TestCase(XmlSignatureAlgorithm.RsaPssSha256,XmlDigestAlgorithm.Sha256)]
    [TestCase(XmlSignatureAlgorithm.RsaPssSha384,XmlDigestAlgorithm.Sha384)]
    [TestCase(XmlSignatureAlgorithm.RsaPssSha512,XmlDigestAlgorithm.Sha512)]
    public void RsaPss_round_trips_and_rejects_cross_padding_and_rsapss_params(XmlSignatureAlgorithm pssAlg, XmlDigestAlgorithm digestAlg)
    {
        using X509Certificate2 cert = CreateEphemeralRsaCert("CN=pss.example.invalid", 2048);
        var trust = new PinnedCertificateTrustPolicy([cert]);
        XmlSignatureProfile pssProfile = MakeEnvelopedProfile(pssAlg, digestAlg);

        byte[] xml = Encoding.UTF8.GetBytes("<Order xmlns=\"urn:pss\" Id=\"o1\"><Amount>99</Amount></Order>");
        XmlTargetSelector target = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Order", "urn:pss"));

        byte[] pssSigned = XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions { Profile = pssProfile, SignatureAlgorithm = pssAlg, DigestAlgorithm = digestAlg });

        using (VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
            pssSigned,
            target,
            trust,
            new XmlVerificationOptions { Profile = pssProfile }))
        {
            verified.TargetName.Name.ShouldBe("Order");
        }

        // Cross-padding confusion: re-label PSS signature URI as PKCS#1 v1.5 (and vice versa).
        XmlSignatureAlgorithm pkcs1Alg = pssAlg switch
        {
            XmlSignatureAlgorithm.RsaPssSha256 => XmlSignatureAlgorithm.RsaSha256,
            XmlSignatureAlgorithm.RsaPssSha384 => XmlSignatureAlgorithm.RsaSha384,
            _ => XmlSignatureAlgorithm.RsaSha512,
        };
        XmlSignatureProfile pkcs1Profile = MakeEnvelopedProfile(pkcs1Alg, digestAlg);
        byte[] pkcs1Signed = XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions { Profile = pkcs1Profile, SignatureAlgorithm = pkcs1Alg, DigestAlgorithm = digestAlg });

        // Inject PKCS#1 v1.5 signature bytes into PSS-URI signed XML -> must fail!
        byte[] swappedToPss = ReplaceSignatureValue(pssSigned, ExtractSignatureValue(pkcs1Signed));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(swappedToPss, target, trust, new XmlVerificationOptions { Profile = pssProfile }));

        // Inject PSS signature bytes into PKCS#1 v1.5-URI signed XML -> must fail!
        byte[] swappedToPkcs1 = ReplaceSignatureValue(pkcs1Signed, ExtractSignatureValue(pssSigned));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(swappedToPkcs1, target, trust, new XmlVerificationOptions { Profile = pkcs1Profile }));

        // Weak <RSAPSSParams> (SHA-1) inside <SignatureMethod> must fail closed with UnsupportedAlgorithm.
        string pssXml = Encoding.UTF8.GetString(pssSigned);
        string injected = pssXml.Replace(
            $"<SignatureMethod Algorithm=\"{XmlSecurityAlgorithmUris.GetUri(pssAlg)}\"/>",
            $"<SignatureMethod Algorithm=\"{XmlSecurityAlgorithmUris.GetUri(pssAlg)}\"><RSAPSSParams xmlns=\"http://www.w3.org/2007/05/xmldsig-more#\"><DigestMethod xmlns=\"http://www.w3.org/2000/09/xmldsig#\" Algorithm=\"http://www.w3.org/2000/09/xmldsig#sha1\"/></RSAPSSParams></SignatureMethod>",
            StringComparison.Ordinal);
        XmlSecurityException paramsEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(injected), target, trust, new XmlVerificationOptions { Profile = pssProfile }));
        paramsEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);
        paramsEx.FailureCode.ShouldBe("CXML_SEC_UNSUPPORTED_RSAPSS_PARAMS");
    }

    [Test]
    public void RsaPss_rejects_keys_under_2048_bits()
    {
        using RSA small = RSA.Create(1024);
        var req = new CertificateRequest("CN=small.example.invalid", small, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        using X509Certificate2 smallCert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        XmlTargetSelector target = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Order", "urn:pss"));
        byte[] xml = Encoding.UTF8.GetBytes("<Order xmlns=\"urn:pss\"/>");

        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromCertificate(smallCert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedRsaPssSha256ExcC14nV1, SignatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha256 }));
    }

    [Test]
    public async Task MultiReference_supports_reference_type_extra_objects_and_signature_ids()
    {
        using X509Certificate2 cert = CreateEphemeralEcdsaCert("CN=xades-hook.example.invalid", ECCurve.NamedCurves.nistP256, HashAlgorithmName.SHA256);
        var trust = new PinnedCertificateTrustPolicy([cert]);

        const string spType = "http://uri.etsi.org/01903#SignedProperties";
        byte[] doc = Encoding.UTF8.GetBytes("<Envelope xmlns=\"urn:xades\"><Payload Id=\"pay-1\">hello</Payload></Envelope>");
        byte[] qpInner = Encoding.UTF8.GetBytes(
            "<xades:QualifyingProperties xmlns:xades=\"http://uri.etsi.org/01903/v1.3.2#\" Target=\"#sig-1\">" +
            "<xades:SignedProperties Id=\"sp-1\"><xades:SignedSignatureProperties/></xades:SignedProperties>" +
            "</xades:QualifyingProperties>");

        // Compute digest over SignedProperties using the exact same Exc-C14N transform.
        byte[] spOnly = Encoding.UTF8.GetBytes(
            "<xades:SignedProperties xmlns:xades=\"http://uri.etsi.org/01903/v1.3.2#\" Id=\"sp-1\"><xades:SignedSignatureProperties/></xades:SignedProperties>");
        byte[] spDigest = Utf8Canonicalizer.ComputeDigest(spOnly, XmlDigestAlgorithm.Sha256);

        var envTarget = XmlTargetSelector.ForElement(new XmlExpandedName("Envelope", "urn:xades"));
        var payTarget = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Payload", "urn:xades"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope", "urn:xades")]);

        byte[] signed = await XmlStreamingSignature.SignMultiReferenceAsync(
            doc,
            [payTarget],
            envTarget,
            XmlSigningCredentials.FromCertificate(cert),
            detachedResources: null,
            additionalObjects: [new XmlSignatureObjectSpec(qpInner)],
            additionalReferences:
            [
                new XmlAdditionalReference("#sp-1", spDigest, [XmlTransformAlgorithm.ExclusiveC14n10WithoutComments], referenceType: spType),
            ],
            options: new XmlSigningOptions
            {
                Profile = XmlSignatureProfile.MultiReferenceModernExcC14nV1,
                SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha256,
                SignatureId = "sig-1",
                SignatureValueId = "sigval-1",
            });

        string signedStr = Encoding.UTF8.GetString(signed);
        signedStr.ShouldContain("Id=\"sig-1\"",Shouldly.Case.Sensitive);
        signedStr.ShouldContain("Id=\"sigval-1\"",Shouldly.Case.Sensitive);
        signedStr.ShouldContain($"Type=\"{spType}\"",Shouldly.Case.Sensitive);

        var spTarget = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("SignedProperties", "http://uri.etsi.org/01903/v1.3.2#"),
            XmlIdAttributeRule.Id,
            [
                new XmlExpandedName("Envelope", "urn:xades"),
                new XmlExpandedName("Signature", XmlSecurityAlgorithmUris.XmlDsigNamespace),
                new XmlExpandedName("Object", XmlSecurityAlgorithmUris.XmlDsigNamespace),
                new XmlExpandedName("QualifyingProperties", "http://uri.etsi.org/01903/v1.3.2#"),
            ]);

        using VerifiedXmlSignatureBundle bundle = await XmlStreamingSignature.VerifyMultiReferenceAsync(
            signed,
            [
                XmlExpectedReference.ForIdentifiedElement(payTarget),
                XmlExpectedReference.ForIdentifiedElement(spTarget).WithReferenceType(spType),
            ],
            envTarget,
            trust,
            new XmlVerificationOptions { Profile = XmlSignatureProfile.MultiReferenceModernExcC14nV1 });

        bundle.References.Count.ShouldBe(2);
        bundle.GetReference("#sp-1").ReferenceType.ShouldBe(spType);

        // Fail closed when caller does NOT expect Reference/@Type.
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(
                signed,
                [
                    XmlExpectedReference.ForIdentifiedElement(payTarget),
                    XmlExpectedReference.ForIdentifiedElement(spTarget),
                ],
                envTarget,
                trust,
                new XmlVerificationOptions { Profile = XmlSignatureProfile.MultiReferenceModernExcC14nV1 }));

        // Fail closed when Reference/@Type mismatches.
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(
                signed,
                [
                    XmlExpectedReference.ForIdentifiedElement(payTarget),
                    XmlExpectedReference.ForIdentifiedElement(spTarget).WithReferenceType("http://example.invalid/wrong-type"),
                ],
                envTarget,
                trust,
                new XmlVerificationOptions { Profile = XmlSignatureProfile.MultiReferenceModernExcC14nV1 }));
    }
    [TestCase(XmlHmacAlgorithm.HmacSha256,32)]
    [TestCase(XmlHmacAlgorithm.HmacSha384,48)]
    [TestCase(XmlHmacAlgorithm.HmacSha512,64)]
    public void HmacLau_validates_raw_and_canonical_xml_and_rejects_weak_inputs(XmlHmacAlgorithm alg, int keyBytes)
    {
        byte[] key = RandomNumberGenerator.GetBytes(keyBytes);
        byte[] data = "iso20022-lau-payload"u8.ToArray();

        byte[] tag = XmlHmacLauAuthenticator.ComputeMac(data, key, alg);
        tag.Length.ShouldBe(keyBytes);
        XmlHmacLauAuthenticator.VerifyMac(data, key, tag, alg).ShouldBeTrue();
        XmlHmacLauAuthenticator.VerifyMac(data, key, tag, XmlSecurityAlgorithmUris.GetUri(alg)).ShouldBeTrue();

        // Truncated, extended, and mutated tags fail closed.
        XmlHmacLauAuthenticator.VerifyMac(data, key, tag.AsSpan(..^1), alg).ShouldBeFalse();
        byte[] extended = [.. tag, 0x00];
        XmlHmacLauAuthenticator.VerifyMac(data, key, extended, alg).ShouldBeFalse();
        byte[] mutated = (byte[])tag.Clone();
        mutated[0] ^= 0x01;
        XmlHmacLauAuthenticator.VerifyMac(data, key, mutated, alg).ShouldBeFalse();

        // Short & empty keys rejected.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlHmacLauAuthenticator.ComputeMac(data, [], alg));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlHmacLauAuthenticator.ComputeMac(data, key.AsSpan(..^1), alg));

        // TryComputeMac too small returns false.
        XmlHmacLauAuthenticator.TryComputeMac(data, key, new byte[keyBytes - 1], out int written, alg).ShouldBeFalse();
        written.ShouldBe(0);

        // Canonical XML MAC matches semantically equivalent XML with reordered attributes.
        byte[] xml1 = "<Doc b=\"2\" a=\"1\"><Item>x</Item></Doc>"u8.ToArray();
        byte[] xml2 = "<?xml version=\"1.0\" encoding=\"utf-8\"?><Doc a=\"1\"  b=\"2\"><Item>x</Item></Doc>"u8.ToArray();
        byte[] xmlMac = XmlHmacLauAuthenticator.ComputeCanonicalMac(xml1, key, alg);
        XmlHmacLauAuthenticator.VerifyCanonicalMac(xml2, key, xmlMac, alg).ShouldBeTrue();
        XmlHmacLauAuthenticator.VerifyCanonicalMac(xml2, key, xmlMac, XmlSecurityAlgorithmUris.GetUri(alg)).ShouldBeTrue();

        // SHA-1 and MD5 URIs rejected fail-closed.
        XmlSecurityException sha1Ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlHmacLauAuthenticator.VerifyMac(data, key, tag, "http://www.w3.org/2000/09/xmldsig#hmac-sha1"));
        sha1Ex.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);
        sha1Ex.FailureCode.ShouldBe("CXML_SEC_UNSUPPORTED_HMAC_ALG");

        XmlSecurityException md5Ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlHmacLauAuthenticator.VerifyCanonicalMac(xml1, key, tag, "http://www.w3.org/2001/04/xmldsig-more#hmac-md5"));
        md5Ex.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);
    }

    [Test]
    public void InclusiveC14n10WithComments_formats_comments_inherits_xml_attrs_and_skips_c14n11_base_fixup()
    {
        byte[] input = Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\"?><!--before1--><!--before2--><root xmlns:a=\"urn:a\" xml:base=\"http://example.invalid/dir/sub/file.xml\" xml:lang=\"en\">" +
            "<!--inside--><child xml:base=\"../other.xml\"/>" +
            "</root><!--after1--><!--after2-->");

        var withComments = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments };
        byte[] once = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(input, withComments);
        string text = Encoding.UTF8.GetString(once);

        text.ShouldBe(            "<!--before1-->\n<!--before2-->\n<root xmlns:a=\"urn:a\" xml:base=\"http://example.invalid/dir/sub/file.xml\" xml:lang=\"en\">" +
            "<!--inside--><child xml:base=\"../other.xml\"></child>" +
            "</root>\n<!--after1-->\n<!--after2-->");

        // Idempotent
        Utf8Canonicalizer.CanonicalizeToUtf8Bytes(once, withComments).ShouldBe(once);

        // Default (ExclusiveC14n10WithoutComments) strips comments unchanged.
        string defaultText = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(input));
        defaultText.ShouldNotContain("<!--",Shouldly.Case.Sensitive);

        // Subtree C14N 1.0 copies raw ancestor xml:base & xml:lang verbatim (NO C14N 1.1 relative-path resolution!).
        var childOpts = new XmlCanonicalizationOptions
        {
            Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments,
            TargetSelector = XmlTargetSelector.ForElement(new XmlExpandedName("child", string.Empty), [new XmlExpandedName("root", string.Empty)]),
        };
        string childC14n = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(input, childOpts));
        childC14n.ShouldBe("<child xmlns:a=\"urn:a\" xml:base=\"../other.xml\" xml:lang=\"en\"></child>");

        // Rejects InclusiveNamespacePrefixes.
        var badOpts = new XmlCanonicalizationOptions
        {
            Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments,
            InclusiveNamespacePrefixes = ["a"],
        };
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => Utf8Canonicalizer.CanonicalizeToUtf8Bytes(input, badOpts));
    }
    // RFC 3394 §4.1: 128-bit KEK, 128-bit Key Data
    [TestCase("000102030405060708090A0B0C0D0E0F","00112233445566778899AABBCCDDEEFF","1FA68B0A8112B447AEF34BD8FB5A7B829D3E862371D2CFE5")]
    // RFC 3394 §4.2: 192-bit KEK, 128-bit Key Data
    [TestCase("000102030405060708090A0B0C0D0E0F1011121314151617","00112233445566778899AABBCCDDEEFF","96778B25AE6CA435F92B5B97C050AED2468AB8A17AD84E5D")]
    // RFC 3394 §4.3: 256-bit KEK, 128-bit Key Data
    [TestCase("000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F","00112233445566778899AABBCCDDEEFF","64E8C3F9CE0F5BA263E9777905818A2A93C8191E7D6E8AE7")]
    // RFC 3394 §4.4: 192-bit KEK, 192-bit Key Data
    [TestCase("000102030405060708090A0B0C0D0E0F1011121314151617","00112233445566778899AABBCCDDEEFF0001020304050607","031D33264E15D33268F24EC260743EDCE1C6C7DDEE725A936BA814915C6762D2")]
    // RFC 3394 §4.5: 256-bit KEK, 192-bit Key Data
    [TestCase("000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F","00112233445566778899AABBCCDDEEFF0001020304050607","A8F9BC1612C68B3FF6E6F4FBE30E71E4769C8B80A32CB8958CD5D17D6B254DA1")]
    // RFC 3394 §4.6: 256-bit KEK, 256-bit Key Data
    [TestCase("000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F","00112233445566778899AABBCCDDEEFF000102030405060708090A0B0C0D0E0F","28C9F404C4B810F4CBCCB35CFB87F8263F5786E2D80ED326CBC7F0E71A99F43BFB988B9B7A02DD21")]
    public void AesKeyWrap_matches_rfc3394_official_vectors(string kekHex, string keyDataHex, string expectedWrappedHex)
    {
        byte[] kek = Convert.FromHexString(kekHex);
        byte[] keyData = Convert.FromHexString(keyDataHex);
        byte[] expected = Convert.FromHexString(expectedWrappedHex);

        byte[] wrapped = AesKeyWrap.Wrap(kek, keyData);
        wrapped.ShouldBe(expected);

        byte[] unwrapped = new byte[keyData.Length];
        AesKeyWrap.TryUnwrap(kek, wrapped, unwrapped, out int written).ShouldBeTrue();
        written.ShouldBe(keyData.Length);
        unwrapped.ShouldBe(keyData);

        // Tampering any byte fails integrity check and zeroes destination.
        wrapped[0] ^= 0x80;
        AesKeyWrap.TryUnwrap(kek, wrapped, unwrapped, out int failWritten).ShouldBeFalse();
        failWritten.ShouldBe(0);
        unwrapped.ShouldAllMatch(b => b.ShouldBe((byte)0));
    }
    [TestCase(256)]
    [TestCase(384)]
    [TestCase(521)]
    public void EcdhEs_hkdf_aes_kw_gcm_round_trips_element_content_and_detached_with_rotation(int curveBits)
    {
        ECCurve curve = curveBits switch
        {
            256 => ECCurve.NamedCurves.nistP256,
            384 => ECCurve.NamedCurves.nistP384,
            _ => ECCurve.NamedCurves.nistP521,
        };

        using ECDiffieHellman recOld = ECDiffieHellman.Create(curve);
        using ECDiffieHellman recActive = ECDiffieHellman.Create(curve);
        using ECDiffieHellman wrongKey = ECDiffieHellman.Create(curve);

        var ring = StaticEcdhDecryptionKeyResolver.FromKeyRing([
            ("old", recOld, null),
            ("active", recActive, null),
        ]);

        byte[] xml = Encoding.UTF8.GetBytes("<Envelope xmlns=\"urn:e\"><Secret>top-secret</Secret></Envelope>");
        var secretSel = XmlTargetSelector.ForElement(new XmlExpandedName("Secret", "urn:e"), [new XmlExpandedName("Envelope", "urn:e")]);
        var encDataSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace), [new XmlExpandedName("Envelope", "urn:e")]);

        // 1. AES-256-GCM + ECDH-ES + HKDF-SHA256 + AES-256-KW (#Element)
        var enc256Opts = new XmlEncryptionOptions
        {
            Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1,
            ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes256Gcm,
            KeyManagementAlgorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap,
        };
        var dec256Opts = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1 };

        byte[] encrypted256 = XmlEncryption.Encrypt(
            xml,
            secretSel,
            XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromEcdhPublicKey(recActive, keyName: "active"),
            enc256Opts);

        using (DecryptedXmlResult dec = XmlEncryption.Decrypt(encrypted256, encDataSel, ring, dec256Opts))
        {
            dec.RecipientKeyId.ShouldBe("active");
            dec.KeyManagementAlgorithm.ShouldBe(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap);
            Encoding.UTF8.GetString(dec.ToDecryptedUtf8Bytes()).ShouldBe("<Secret xmlns=\"urn:e\">top-secret</Secret>");
        }

        // 2. AES-128-GCM + ECDH-ES + HKDF-SHA256 + AES-128-KW (#Content)
        var enc128Opts = new XmlEncryptionOptions
        {
            Profile = XmlEncryptionProfile.Aes128GcmEcdhEsHkdfV1,
            ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes128Gcm,
            KeyManagementAlgorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap,
        };
        var dec128Opts = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.Aes128GcmEcdhEsHkdfV1 };

        byte[] encrypted128 = XmlEncryption.Encrypt(
            xml,
            secretSel,
            XmlEncryptionMode.Content,
            XmlEncryptionRecipient.FromEcdhPublicKey(recOld, keyName: "old"),
            enc128Opts);

        using (DecryptedXmlResult dec128 = XmlEncryption.Decrypt(encrypted128, secretSel, ring, dec128Opts))
        {
            dec128.RecipientKeyId.ShouldBe("old");
            dec128.Mode.ShouldBe(XmlEncryptionMode.Content);
            Encoding.UTF8.GetString(dec128.ToDecryptedUtf8Bytes()).ShouldBe("top-secret");
        }

        // 3. Wrong key fails uniformly.
        XmlSecurityException wrongEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(encrypted256, encDataSel, StaticEcdhDecryptionKeyResolver.FromEcdh(wrongKey, "wrong"), dec256Opts));
        wrongEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
        wrongEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");

        // 4. Tampered ciphertext fails uniformly.
        string encStr = Encoding.UTF8.GetString(encrypted256);
        int lastCv = encStr.LastIndexOf("<xenc:CipherValue>", StringComparison.Ordinal) + "<xenc:CipherValue>".Length;
        byte[] rawCt = Convert.FromBase64String(encStr[lastCv..encStr.IndexOf("</xenc:CipherValue>", lastCv, StringComparison.Ordinal)]);
        rawCt[^1] ^= 0xFF;
        string tampered = encStr[..lastCv] + Convert.ToBase64String(rawCt) + encStr[encStr.IndexOf("</xenc:CipherValue>", lastCv, StringComparison.Ordinal)..];
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(tampered), encDataSel, ring, dec256Opts));

        // 5. Detached binary round-trip
        var detEncOpts = new XmlEncryptionOptions
        {
            Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1,
            ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes256Gcm,
            KeyManagementAlgorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap,
        };
        var detDecOpts = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1 };
        byte[] attachment = RandomNumberGenerator.GetBytes(128);
        using DetachedEncryptedBinaryResult detEnc = XmlEncryption.EncryptDetachedBinary(
            attachment,
            "cid:att-1@example.invalid",
            "http://www.w3.org/2001/04/xmlenc#Content",
            XmlEncryptionRecipient.FromEcdhPublicKey(recActive, keyName: "active"),
            detEncOpts);
        IReadOnlyList<DetachedEncryptedDataDescriptor> descriptors =
            XmlEncryption.ParseDetachedEncryptedDataDescriptors(detEnc.EncryptedDataXmlUtf8.Span, options: detDecOpts);
        descriptors.ShouldHaveSingleItem();
        descriptors[0].KeyManagementAlgorithm.ShouldBe(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap);
        using DetachedDecryptedBinaryResult detDec =
            XmlEncryption.DecryptDetachedBinary(detEnc.CipherPayload.Span, descriptors[0], ring, detDecOpts);
        detDec.ToArray().ShouldBe(attachment);

        // 6. Borrowed keys were NOT disposed.
        recOld.KeySize.ShouldBe(curveBits);
        recActive.KeySize.ShouldBe(curveBits);
    }

    [Test]
    public void AgreementMethod_rejects_banned_sha1_cbc_and_retrieval_method()
    {
        using ECDiffieHellman rec = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] xml = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:e\"><S>x</S></Doc>");
        var target = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Doc", "urn:e"));
        var encDataSel = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace));
        var encOpts = new XmlEncryptionOptions
        {
            Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1,
            ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes256Gcm,
            KeyManagementAlgorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap,
        };
        var decOpts = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1 };
        var resolver = StaticEcdhDecryptionKeyResolver.FromEcdh(rec);

        string encryptedXml = Encoding.UTF8.GetString(
            XmlEncryption.Encrypt(xml, target, XmlEncryptionMode.Element, XmlEncryptionRecipient.FromEcdhPublicKey(rec), encOpts));

        // Weak SHA-1 in KeyDerivationMethod
        string weakKdf = encryptedXml.Replace(XmlSecurityAlgorithmUris.Sha256, "http://www.w3.org/2000/09/xmldsig#sha1", StringComparison.Ordinal);
        XmlSecurityException weakKdfEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(weakKdf), encDataSel, resolver, decOpts));
        weakKdfEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

        // Banned AES-CBC content encryption
        string cbc = encryptedXml.Replace(XmlSecurityAlgorithmUris.Aes256Gcm, "http://www.w3.org/2001/04/xmlenc#aes256-cbc", StringComparison.Ordinal);
        XmlSecurityException cbcEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(cbc), encDataSel, resolver, decOpts));
        cbcEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

        // Banned ds:RetrievalMethod inside OriginatorKeyInfo
        string retrieval = encryptedXml.Replace(
            "<xenc:OriginatorKeyInfo>",
            "<xenc:OriginatorKeyInfo><ds:RetrievalMethod URI=\"http://evil.example.invalid/key\"/>",
            StringComparison.Ordinal);
        XmlSecurityException retEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(retrieval), encDataSel, resolver, decOpts));
        retEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        retEx.FailureCode.ShouldBe("CXML_SEC_EXTERNAL_KEY_REF");
    }

    [Test]
    public void EcdhEs_curve_mismatch_fails_uniformly_on_element_and_detached_decrypt()
    {
        using ECDiffieHellman p384Rec = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);
        using ECDiffieHellman p256Wrong = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

        var p256Resolver = StaticEcdhDecryptionKeyResolver.FromEcdh(p256Wrong, "p256-local");

        // Element decrypt curve mismatch -> uniform AuthenticationFailed (NOT ArgumentException).
        byte[] xml = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:e\"><S>x</S></Doc>");
        var target = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Doc", "urn:e"));
        var encDataSel = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace));
        var encOpts = new XmlEncryptionOptions
        {
            Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1,
            ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes256Gcm,
            KeyManagementAlgorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap,
        };
        var decOpts = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1 };
        byte[] p384Enc = XmlEncryption.Encrypt(xml, target, XmlEncryptionMode.Element, XmlEncryptionRecipient.FromEcdhPublicKey(p384Rec), encOpts);
        XmlSecurityException elemEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(p384Enc, encDataSel, p256Resolver, decOpts));
        elemEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
        elemEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");

        // Detached binary decrypt curve mismatch -> uniform AuthenticationFailed (NOT ArgumentException).
        var detEncOpts = new XmlEncryptionOptions
        {
            Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1,
            ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes256Gcm,
            KeyManagementAlgorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap,
        };
        var detDecOpts = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1 };
        using DetachedEncryptedBinaryResult detEnc = XmlEncryption.EncryptDetachedBinary(
            "payload"u8,
            "cid:curve-mismatch@example.invalid",
            "http://www.w3.org/2001/04/xmlenc#Content",
            XmlEncryptionRecipient.FromEcdhPublicKey(p384Rec),
            detEncOpts);
        IReadOnlyList<DetachedEncryptedDataDescriptor> descriptors =
            XmlEncryption.ParseDetachedEncryptedDataDescriptors(detEnc.EncryptedDataXmlUtf8.Span, options: detDecOpts);
        XmlSecurityException detEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.DecryptDetachedBinary(detEnc.CipherPayload.Span, descriptors[0], p256Resolver, detDecOpts));
        detEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
        detEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
    }

    [Test]
    public void AgreementMethod_preflight_and_detached_reject_malformed_or_mixed_structures()
    {
        using ECDiffieHellman rec = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] xml = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:e\"><S>x</S></Doc>");
        var target = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Doc", "urn:e"));
        var encDataSel = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace));
        var encOpts = new XmlEncryptionOptions
        {
            Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1,
            ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes256Gcm,
            KeyManagementAlgorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap,
        };
        var decOpts = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1 };
        var resolver = StaticEcdhDecryptionKeyResolver.FromEcdh(rec);

        string encryptedXml = Encoding.UTF8.GetString(
            XmlEncryption.Encrypt(xml, target, XmlEncryptionMode.Element, XmlEncryptionRecipient.FromEcdhPublicKey(rec), encOpts));

        // 1. Detached parser rejects DigestMethod placed inside EncryptionMethod with empty KeyDerivationMethod.
        var detEncOpts = new XmlEncryptionOptions
        {
            Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1,
            ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes256Gcm,
            KeyManagementAlgorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap,
        };
        var detDecOpts = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1 };
        using DetachedEncryptedBinaryResult detEnc = XmlEncryption.EncryptDetachedBinary(
            "abc"u8, "cid:d1@example.invalid", "http://www.w3.org/2001/04/xmlenc#Content", XmlEncryptionRecipient.FromEcdhPublicKey(rec), detEncOpts);
        string detXml = Encoding.UTF8.GetString(detEnc.EncryptedDataXmlUtf8.Span);
        string misplacedDigest = detXml
            .Replace(
                $"<xenc:EncryptionMethod Algorithm=\"{XmlSecurityAlgorithmUris.Aes256KeyWrap}\"/>",
                $"<xenc:EncryptionMethod Algorithm=\"{XmlSecurityAlgorithmUris.Aes256KeyWrap}\"><ds:DigestMethod Algorithm=\"{XmlSecurityAlgorithmUris.Sha256}\"/></xenc:EncryptionMethod>",
                StringComparison.Ordinal)
            .Replace(
                $"<xenc11:KeyDerivationMethod xmlns:xenc11=\"{XmlSecurityAlgorithmUris.XmlEnc11Namespace}\" Algorithm=\"{XmlSecurityAlgorithmUris.Hkdf}\"><ds:DigestMethod Algorithm=\"{XmlSecurityAlgorithmUris.Sha256}\"/></xenc11:KeyDerivationMethod>",
                $"<xenc11:KeyDerivationMethod xmlns:xenc11=\"{XmlSecurityAlgorithmUris.XmlEnc11Namespace}\" Algorithm=\"{XmlSecurityAlgorithmUris.Hkdf}\"/>",
                StringComparison.Ordinal);
        string.Equals(detXml, misplacedDigest, StringComparison.Ordinal).ShouldBeFalse();
        misplacedDigest.ShouldContain("<xenc11:KeyDerivationMethod xmlns:xenc11=\"http://www.w3.org/2009/xmlenc11#\" Algorithm=\"http://www.w3.org/2021/04/xmldsig-more#hkdf\"/>",Shouldly.Case.Sensitive);
        misplacedDigest.ShouldContain($"<xenc:EncryptionMethod Algorithm=\"{XmlSecurityAlgorithmUris.Aes256KeyWrap}\"><ds:DigestMethod Algorithm=\"{XmlSecurityAlgorithmUris.Sha256}\"/></xenc:EncryptionMethod>",Shouldly.Case.Sensitive);
        XmlSecurityException misplacedEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.ParseDetachedEncryptedDataDescriptors(Encoding.UTF8.GetBytes(misplacedDigest), options: detDecOpts));
        misplacedEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        misplacedEx.FailureCode.ShouldBe("CXML_SEC_UNEXPECTED_ENC_STRUCTURE");

        // 2. Preflight rejects duplicate ECKeyValue, NamedCurve, and PublicKey.
        string dupEcKv = encryptedXml.Replace("</ds:KeyValue>", "<dsig11:ECKeyValue xmlns:dsig11=\"http://www.w3.org/2009/xmldsig11#\"/></ds:KeyValue>", StringComparison.Ordinal);
        XmlSecurityException dupEcKvEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(dupEcKv), encDataSel, resolver, decOpts));
        dupEcKvEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        dupEcKvEx.FailureCode.ShouldBe("CXML_SEC_UNEXPECTED_ENC_STRUCTURE");

        string dupCurve = encryptedXml.Replace(
            "</dsig11:ECKeyValue>",
            "<dsig11:NamedCurve URI=\"urn:oid:1.2.840.10045.3.1.7\"/></dsig11:ECKeyValue>",
            StringComparison.Ordinal);
        XmlSecurityException dupCurveEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(dupCurve), encDataSel, resolver, decOpts));
        dupCurveEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        dupCurveEx.FailureCode.ShouldBe("CXML_SEC_UNEXPECTED_ENC_STRUCTURE");

        string dupPub = encryptedXml.Replace(
            "</dsig11:ECKeyValue>",
            "<dsig11:PublicKey>AAAA</dsig11:PublicKey></dsig11:ECKeyValue>",
            StringComparison.Ordinal);
        XmlSecurityException dupPubEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(dupPub), encDataSel, resolver, decOpts));
        dupPubEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        dupPubEx.FailureCode.ShouldBe("CXML_SEC_UNEXPECTED_ENC_STRUCTURE");

        // 3. Preflight rejects orphaned AgreementMethod directly under EncryptedData/ds:KeyInfo.
        string orphaned = encryptedXml.Replace(
            "<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><xenc:EncryptedKey>",
            "<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><xenc:AgreementMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#ECDH-ES\"/><xenc:EncryptedKey>",
            StringComparison.Ordinal);
        XmlSecurityException orphanedEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(orphaned), encDataSel, resolver, decOpts));
        orphanedEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        orphanedEx.FailureCode.ShouldBe("CXML_SEC_UNEXPECTED_ENC_STRUCTURE");

        // 4. Preflight rejects ds:KeyName before or after AgreementMethod inside EncryptedKey/ds:KeyInfo.
        string keyNameBefore = encryptedXml.Replace(
            "<xenc:AgreementMethod ",
            "<ds:KeyName>mixed</ds:KeyName><xenc:AgreementMethod ",
            StringComparison.Ordinal);
        XmlSecurityException beforeEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(keyNameBefore), encDataSel, resolver, decOpts));
        beforeEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        beforeEx.FailureCode.ShouldBe("CXML_SEC_UNEXPECTED_ENC_STRUCTURE");

        string keyNameAfter = encryptedXml.Replace(
            "</xenc:AgreementMethod>",
            "</xenc:AgreementMethod><ds:KeyName>mixed</ds:KeyName>",
            StringComparison.Ordinal);
        XmlSecurityException afterEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(keyNameAfter), encDataSel, resolver, decOpts));
        afterEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        afterEx.FailureCode.ShouldBe("CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
    }

    [Test]
    public void Ed25519_and_X25519_fail_closed_by_default_and_work_via_opt_in_hooks()
    {
        using X509Certificate2 cert = CreateEphemeralRsaCert("CN=ed-hook.example.invalid");
        byte[] xml = Encoding.UTF8.GetBytes("<Msg xmlns=\"urn:as4\">ok</Msg>");
        var target = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Msg", "urn:as4"));

        // Ed25519 fails closed by default.
        XmlSignatureProfile edProfile = MakeEnvelopedProfile(XmlSignatureAlgorithm.Ed25519);
        XmlSecurityException edEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions { Profile = edProfile, SignatureAlgorithm = XmlSignatureAlgorithm.Ed25519 }));
        edEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedProvider);

        // Opt-in IXmlCustomSignatureProvider succeeds cleanly with 64-byte mock signature.
        var customSig = new TestEd25519Provider();
        byte[] edSigned = XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromCustomProvider(customSig, cert),
            new XmlSigningOptions { Profile = edProfile, SignatureAlgorithm = XmlSignatureAlgorithm.Ed25519, CustomSignatureProvider = customSig });
        Encoding.UTF8.GetString(edSigned).ShouldContain(XmlSecurityAlgorithmUris.Ed25519,Shouldly.Case.Sensitive);
        using (VerifiedXmlSelection edVerified = XmlEnvelopedSignature.Verify(
            edSigned,
            target,
            new AlwaysAllowTestTrustPolicy(cert),
            new XmlVerificationOptions { Profile = edProfile, CustomSignatureProvider = customSig }))
        {
            edVerified.TargetName.Name.ShouldBe("Msg");
        }

        // X25519 fails closed by default.
        var x25519Profile = new XmlEncryptionProfile(
            "test-x25519",
            [XmlContentEncryptionAlgorithm.Aes128Gcm],
            [XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap]);
        using ECDiffieHellman dummyEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        XmlSecurityException xEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Encrypt(
            xml,
            target,
            XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromEcdhPublicKey(dummyEcdh),
            new XmlEncryptionOptions
            {
                Profile = x25519Profile,
                ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes128Gcm,
                KeyManagementAlgorithm = XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap,
            }));
        xEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedProvider);

        // Opt-in IXmlKeyAgreementProvider succeeds cleanly.
        var customKa = new TestX25519Provider();
        byte[] xEnc = XmlEncryption.Encrypt(
            xml,
            target,
            XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromEcdhPublicKey(dummyEcdh, keyName: "x25519-k1"),
            new XmlEncryptionOptions
            {
                Profile = x25519Profile,
                ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes128Gcm,
                KeyManagementAlgorithm = XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap,
                KeyAgreementProvider = customKa,
            });
        Encoding.UTF8.GetString(xEnc).ShouldContain(XmlSecurityAlgorithmUris.X25519,Shouldly.Case.Sensitive);
        var encDataSel = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace));
        using DecryptedXmlResult xDec = XmlEncryption.Decrypt(
            xEnc,
            encDataSel,
            StaticEcdhDecryptionKeyResolver.FromEcdh(dummyEcdh, "x25519-k1"),
            new XmlDecryptionOptions { Profile = x25519Profile, KeyAgreementProvider = customKa });
        Encoding.UTF8.GetString(xDec.ToDecryptedUtf8Bytes()).ShouldBe("<Msg xmlns=\"urn:as4\">ok</Msg>");
    }

    private sealed class TestEd25519Provider : IXmlCustomSignatureProvider
    {
        private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

        public bool Supports(XmlSignatureAlgorithm algorithm) => algorithm == XmlSignatureAlgorithm.Ed25519;

        public byte[] Sign(ReadOnlySpan<byte> canonicalSignedInfo, XmlSignatureAlgorithm algorithm, XmlSigningCredentials credentials)
            => HMACSHA512.HashData(_key, canonicalSignedInfo);

        public bool Verify(ReadOnlySpan<byte> canonicalSignedInfo, ReadOnlySpan<byte> signatureBytes, XmlSignatureAlgorithm algorithm, X509Certificate2 signerCertificate)
            => CryptographicOperations.FixedTimeEquals(HMACSHA512.HashData(_key, canonicalSignedInfo), signatureBytes);
    }

    private sealed class AlwaysAllowTestTrustPolicy(X509Certificate2 cert) : IXmlSignerTrustPolicy
    {
        public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint untrustedHint) => [cert];

        public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits)
            => XmlTrustDecision.Trusted(XmlVerifiedSigner.FromCertificate(verifiedCertificate));
    }

    private sealed class TestX25519Provider : IXmlKeyAgreementProvider
    {
        private readonly byte[] _shared = RandomNumberGenerator.GetBytes(32);
        private readonly byte[] _origPub = RandomNumberGenerator.GetBytes(32);

        public bool Supports(XmlKeyManagementAlgorithm algorithm) => algorithm == XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap;

        public (byte[] SharedSecret, byte[] OriginatorPublicKey, string NamedCurveOid) DeriveSenderSecret(XmlKeyManagementAlgorithm algorithm, XmlEncryptionRecipient recipient)
            => ((byte[])_shared.Clone(), (byte[])_origPub.Clone(), "1.3.101.110");

        public byte[] DeriveRecipientSecret(XmlKeyManagementAlgorithm algorithm, ReadOnlySpan<byte> originatorPublicKey, string? originatorCurveOid, XmlEncryptedKeyHint recipientHint)
            => string.Equals(originatorCurveOid, "1.3.101.110", StringComparison.Ordinal) && originatorPublicKey.SequenceEqual(_origPub)
                ? (byte[])_shared.Clone()
                : throw new CryptographicException("Originator key mismatch.");
    }
}
