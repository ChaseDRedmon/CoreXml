using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Dom;
using Xunit;

namespace SystemTextXml.Cryptography.Tests;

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

    [Theory]
    [InlineData(256)]
    [InlineData(384)]
    [InlineData(521)]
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
        Assert.Equal(expectedSigBytes, sigBytes.Length);

        using (VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
            signed,
            idTarget,
            trust,
            new XmlVerificationOptions { Profile = envProfile }))
        {
            Assert.Equal("d1", verified.TargetId);
        }

        // Borrowed key was NOT disposed by library.
        Assert.Equal(curveBits, key.KeySize);

        // 2. Reject mathematically valid DER-encoded signature over the actual canonical SignedInfo bytes (must be exact IEEE P1363).
        string signedXmlStr = Encoding.UTF8.GetString(signed);
        int siStart = signedXmlStr.IndexOf("<SignedInfo", StringComparison.Ordinal);
        int siEnd = signedXmlStr.IndexOf("</SignedInfo>", siStart, StringComparison.Ordinal) + "</SignedInfo>".Length;
        byte[] actualCanonicalSignedInfo = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes(signedXmlStr[siStart..siEnd]),
            new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments });
        byte[] derSig = key.SignData(actualCanonicalSignedInfo, hashName, DSASignatureFormat.Rfc3279DerSequence);
        Assert.True(key.VerifyData(actualCanonicalSignedInfo, derSig, hashName, DSASignatureFormat.Rfc3279DerSequence));
        Assert.NotEqual(expectedSigBytes, derSig.Length);
        byte[] derSubstituted = ReplaceSignatureValue(signed, derSig);
        XmlSecurityException derEx = Assert.Throws<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(derSubstituted, idTarget, trust, new XmlVerificationOptions { Profile = envProfile }));
        Assert.Equal(XmlSecurityFailureKind.AuthenticationFailed, derEx.FailureKind);

        // 3. Reject truncated signature.
        byte[] truncSubstituted = ReplaceSignatureValue(signed, sigBytes[..^1]);
        Assert.Throws<XmlSecurityException>(() =>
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
            Assert.Single(envBundle.References);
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
            Assert.Single(detBundle.References);
        }
    }

    [Fact]
    public void Ecdsa_rejects_curve_mismatch_and_duplicate_id_xsw()
    {
        using X509Certificate2 p256Cert = CreateEphemeralEcdsaCert("CN=p256.example.invalid", ECCurve.NamedCurves.nistP256, HashAlgorithmName.SHA256);
        using X509Certificate2 p384Cert = CreateEphemeralEcdsaCert("CN=p384.example.invalid", ECCurve.NamedCurves.nistP384, HashAlgorithmName.SHA384);

        byte[] xml = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:ec\" Id=\"d1\"><V>1</V></Doc>");
        XmlTargetSelector target = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:ec"), XmlIdAttributeRule.Id);

        // Signing with P-256 cert under EcdsaSha384 fails closed.
        XmlSignatureProfile p384Profile = MakeEnvelopedProfile(XmlSignatureAlgorithm.EcdsaSha384, XmlDigestAlgorithm.Sha384);
        Assert.Throws<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(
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
        XmlSecurityException untrusted = Assert.Throws<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(signed384, target, new PinnedCertificateTrustPolicy([p256Cert]), new XmlVerificationOptions { Profile = p384Profile }));
        Assert.Equal(XmlSecurityFailureKind.UntrustedSigner, untrusted.FailureKind);

        // Duplicate ID injection rejected (XSW defense).
        byte[] dupId = Encoding.UTF8.GetBytes("<Root><Doc xmlns=\"urn:ec\" Id=\"d1\"><V>1</V></Doc><Doc xmlns=\"urn:ec\" Id=\"d1\"><V>evil</V></Doc></Root>");
        XmlSecurityException xswEx = Assert.Throws<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Sign(
                dupId,
                XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:ec"), XmlIdAttributeRule.Id, [new XmlExpandedName("Root", string.Empty)]),
                XmlSigningCredentials.FromCertificate(p256Cert),
                new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedEcdsaSha256ExcC14nV1, SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha256 }));
        Assert.Equal(XmlSecurityFailureKind.AmbiguousTarget, xswEx.FailureKind);
    }

    [Theory]
    [InlineData(XmlSignatureAlgorithm.RsaPssSha256, XmlDigestAlgorithm.Sha256)]
    [InlineData(XmlSignatureAlgorithm.RsaPssSha384, XmlDigestAlgorithm.Sha384)]
    [InlineData(XmlSignatureAlgorithm.RsaPssSha512, XmlDigestAlgorithm.Sha512)]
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
            Assert.Equal("Order", verified.TargetName.Name);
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
        Assert.Throws<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(swappedToPss, target, trust, new XmlVerificationOptions { Profile = pssProfile }));

        // Inject PSS signature bytes into PKCS#1 v1.5-URI signed XML -> must fail!
        byte[] swappedToPkcs1 = ReplaceSignatureValue(pkcs1Signed, ExtractSignatureValue(pssSigned));
        Assert.Throws<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(swappedToPkcs1, target, trust, new XmlVerificationOptions { Profile = pkcs1Profile }));

        // Weak <RSAPSSParams> (SHA-1) inside <SignatureMethod> must fail closed with UnsupportedAlgorithm.
        string pssXml = Encoding.UTF8.GetString(pssSigned);
        string injected = pssXml.Replace(
            $"<SignatureMethod Algorithm=\"{XmlSecurityAlgorithmUris.GetUri(pssAlg)}\"/>",
            $"<SignatureMethod Algorithm=\"{XmlSecurityAlgorithmUris.GetUri(pssAlg)}\"><RSAPSSParams xmlns=\"http://www.w3.org/2007/05/xmldsig-more#\"><DigestMethod xmlns=\"http://www.w3.org/2000/09/xmldsig#\" Algorithm=\"http://www.w3.org/2000/09/xmldsig#sha1\"/></RSAPSSParams></SignatureMethod>",
            StringComparison.Ordinal);
        XmlSecurityException paramsEx = Assert.Throws<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(injected), target, trust, new XmlVerificationOptions { Profile = pssProfile }));
        Assert.Equal(XmlSecurityFailureKind.UnsupportedAlgorithm, paramsEx.FailureKind);
        Assert.Equal("STX_SEC_UNSUPPORTED_RSAPSS_PARAMS", paramsEx.FailureCode);
    }

    [Fact]
    public void RsaPss_rejects_keys_under_2048_bits()
    {
        using RSA small = RSA.Create(1024);
        var req = new CertificateRequest("CN=small.example.invalid", small, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        using X509Certificate2 smallCert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        XmlTargetSelector target = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Order", "urn:pss"));
        byte[] xml = Encoding.UTF8.GetBytes("<Order xmlns=\"urn:pss\"/>");

        Assert.Throws<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromCertificate(smallCert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedRsaPssSha256ExcC14nV1, SignatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha256 }));
    }

    [Fact]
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
        Assert.Contains("Id=\"sig-1\"", signedStr, StringComparison.Ordinal);
        Assert.Contains("Id=\"sigval-1\"", signedStr, StringComparison.Ordinal);
        Assert.Contains($"Type=\"{spType}\"", signedStr, StringComparison.Ordinal);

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

        Assert.Equal(2, bundle.References.Count);
        Assert.Equal(spType, bundle.GetReference("#sp-1").ReferenceType);

        // Fail closed when caller does NOT expect Reference/@Type.
        await Assert.ThrowsAsync<XmlSecurityException>(async () =>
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
        await Assert.ThrowsAsync<XmlSecurityException>(async () =>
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

    [Theory]
    [InlineData(XmlHmacAlgorithm.HmacSha256, 32)]
    [InlineData(XmlHmacAlgorithm.HmacSha384, 48)]
    [InlineData(XmlHmacAlgorithm.HmacSha512, 64)]
    public void HmacLau_validates_raw_and_canonical_xml_and_rejects_weak_inputs(XmlHmacAlgorithm alg, int keyBytes)
    {
        byte[] key = RandomNumberGenerator.GetBytes(keyBytes);
        byte[] data = "iso20022-lau-payload"u8.ToArray();

        byte[] tag = XmlHmacLauAuthenticator.ComputeMac(data, key, alg);
        Assert.Equal(keyBytes, tag.Length);
        Assert.True(XmlHmacLauAuthenticator.VerifyMac(data, key, tag, alg));
        Assert.True(XmlHmacLauAuthenticator.VerifyMac(data, key, tag, XmlSecurityAlgorithmUris.GetUri(alg)));

        // Truncated, extended, and mutated tags fail closed.
        Assert.False(XmlHmacLauAuthenticator.VerifyMac(data, key, tag.AsSpan(..^1), alg));
        byte[] extended = [.. tag, 0x00];
        Assert.False(XmlHmacLauAuthenticator.VerifyMac(data, key, extended, alg));
        byte[] mutated = (byte[])tag.Clone();
        mutated[0] ^= 0x01;
        Assert.False(XmlHmacLauAuthenticator.VerifyMac(data, key, mutated, alg));

        // Short & empty keys rejected.
        Assert.Throws<ArgumentException>(() => XmlHmacLauAuthenticator.ComputeMac(data, [], alg));
        Assert.Throws<ArgumentException>(() => XmlHmacLauAuthenticator.ComputeMac(data, key.AsSpan(..^1), alg));

        // TryComputeMac too small returns false.
        Assert.False(XmlHmacLauAuthenticator.TryComputeMac(data, key, new byte[keyBytes - 1], out int written, alg));
        Assert.Equal(0, written);

        // Canonical XML MAC matches semantically equivalent XML with reordered attributes.
        byte[] xml1 = "<Doc b=\"2\" a=\"1\"><Item>x</Item></Doc>"u8.ToArray();
        byte[] xml2 = "<?xml version=\"1.0\" encoding=\"utf-8\"?><Doc a=\"1\"  b=\"2\"><Item>x</Item></Doc>"u8.ToArray();
        byte[] xmlMac = XmlHmacLauAuthenticator.ComputeCanonicalMac(xml1, key, alg);
        Assert.True(XmlHmacLauAuthenticator.VerifyCanonicalMac(xml2, key, xmlMac, alg));
        Assert.True(XmlHmacLauAuthenticator.VerifyCanonicalMac(xml2, key, xmlMac, XmlSecurityAlgorithmUris.GetUri(alg)));

        // SHA-1 and MD5 URIs rejected fail-closed.
        XmlSecurityException sha1Ex = Assert.Throws<XmlSecurityException>(() =>
            XmlHmacLauAuthenticator.VerifyMac(data, key, tag, "http://www.w3.org/2000/09/xmldsig#hmac-sha1"));
        Assert.Equal(XmlSecurityFailureKind.UnsupportedAlgorithm, sha1Ex.FailureKind);
        Assert.Equal("STX_SEC_UNSUPPORTED_HMAC_ALG", sha1Ex.FailureCode);

        XmlSecurityException md5Ex = Assert.Throws<XmlSecurityException>(() =>
            XmlHmacLauAuthenticator.VerifyCanonicalMac(xml1, key, tag, "http://www.w3.org/2001/04/xmldsig-more#hmac-md5"));
        Assert.Equal(XmlSecurityFailureKind.UnsupportedAlgorithm, md5Ex.FailureKind);
    }

    [Fact]
    public void InclusiveC14n10WithComments_formats_comments_inherits_xml_attrs_and_skips_c14n11_base_fixup()
    {
        byte[] input = Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\"?><!--before1--><!--before2--><root xmlns:a=\"urn:a\" xml:base=\"http://example.invalid/dir/sub/file.xml\" xml:lang=\"en\">" +
            "<!--inside--><child xml:base=\"../other.xml\"/>" +
            "</root><!--after1--><!--after2-->");

        var withComments = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments };
        byte[] once = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(input, withComments);
        string text = Encoding.UTF8.GetString(once);

        Assert.Equal(
            "<!--before1-->\n<!--before2-->\n<root xmlns:a=\"urn:a\" xml:base=\"http://example.invalid/dir/sub/file.xml\" xml:lang=\"en\">" +
            "<!--inside--><child xml:base=\"../other.xml\"></child>" +
            "</root>\n<!--after1-->\n<!--after2-->",
            text);

        // Idempotent
        Assert.Equal(once, Utf8Canonicalizer.CanonicalizeToUtf8Bytes(once, withComments));

        // Default (ExclusiveC14n10WithoutComments) strips comments unchanged.
        string defaultText = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(input));
        Assert.DoesNotContain("<!--", defaultText, StringComparison.Ordinal);

        // Subtree C14N 1.0 copies raw ancestor xml:base & xml:lang verbatim (NO C14N 1.1 relative-path resolution!).
        var childOpts = new XmlCanonicalizationOptions
        {
            Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments,
            TargetSelector = XmlTargetSelector.ForElement(new XmlExpandedName("child", string.Empty), [new XmlExpandedName("root", string.Empty)]),
        };
        string childC14n = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(input, childOpts));
        Assert.Equal("<child xmlns:a=\"urn:a\" xml:base=\"../other.xml\" xml:lang=\"en\"></child>", childC14n);

        // Rejects InclusiveNamespacePrefixes.
        var badOpts = new XmlCanonicalizationOptions
        {
            Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments,
            InclusiveNamespacePrefixes = ["a"],
        };
        Assert.Throws<XmlSecurityException>(() => Utf8Canonicalizer.CanonicalizeToUtf8Bytes(input, badOpts));
    }

    [Theory]
    // RFC 3394 §4.1: 128-bit KEK, 128-bit Key Data
    [InlineData("000102030405060708090A0B0C0D0E0F", "00112233445566778899AABBCCDDEEFF", "1FA68B0A8112B447AEF34BD8FB5A7B829D3E862371D2CFE5")]
    // RFC 3394 §4.2: 192-bit KEK, 128-bit Key Data
    [InlineData("000102030405060708090A0B0C0D0E0F1011121314151617", "00112233445566778899AABBCCDDEEFF", "96778B25AE6CA435F92B5B97C050AED2468AB8A17AD84E5D")]
    // RFC 3394 §4.3: 256-bit KEK, 128-bit Key Data
    [InlineData("000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F", "00112233445566778899AABBCCDDEEFF", "64E8C3F9CE0F5BA263E9777905818A2A93C8191E7D6E8AE7")]
    // RFC 3394 §4.4: 192-bit KEK, 192-bit Key Data
    [InlineData("000102030405060708090A0B0C0D0E0F1011121314151617", "00112233445566778899AABBCCDDEEFF0001020304050607", "031D33264E15D33268F24EC260743EDCE1C6C7DDEE725A936BA814915C6762D2")]
    // RFC 3394 §4.5: 256-bit KEK, 192-bit Key Data
    [InlineData("000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F", "00112233445566778899AABBCCDDEEFF0001020304050607", "A8F9BC1612C68B3FF6E6F4FBE30E71E4769C8B80A32CB8958CD5D17D6B254DA1")]
    // RFC 3394 §4.6: 256-bit KEK, 256-bit Key Data
    [InlineData("000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F", "00112233445566778899AABBCCDDEEFF000102030405060708090A0B0C0D0E0F", "28C9F404C4B810F4CBCCB35CFB87F8263F5786E2D80ED326CBC7F0E71A99F43BFB988B9B7A02DD21")]
    public void AesKeyWrap_matches_rfc3394_official_vectors(string kekHex, string keyDataHex, string expectedWrappedHex)
    {
        byte[] kek = Convert.FromHexString(kekHex);
        byte[] keyData = Convert.FromHexString(keyDataHex);
        byte[] expected = Convert.FromHexString(expectedWrappedHex);

        byte[] wrapped = AesKeyWrap.Wrap(kek, keyData);
        Assert.Equal(expected, wrapped);

        byte[] unwrapped = new byte[keyData.Length];
        Assert.True(AesKeyWrap.TryUnwrap(kek, wrapped, unwrapped, out int written));
        Assert.Equal(keyData.Length, written);
        Assert.Equal(keyData, unwrapped);

        // Tampering any byte fails integrity check and zeroes destination.
        wrapped[0] ^= 0x80;
        Assert.False(AesKeyWrap.TryUnwrap(kek, wrapped, unwrapped, out int failWritten));
        Assert.Equal(0, failWritten);
        Assert.All(unwrapped, b => Assert.Equal(0, b));
    }

    [Theory]
    [InlineData(256)]
    [InlineData(384)]
    [InlineData(521)]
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
            Assert.Equal("active", dec.RecipientKeyId);
            Assert.Equal(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap, dec.KeyManagementAlgorithm);
            Assert.Equal("<Secret xmlns=\"urn:e\">top-secret</Secret>", Encoding.UTF8.GetString(dec.ToDecryptedUtf8Bytes()));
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
            Assert.Equal("old", dec128.RecipientKeyId);
            Assert.Equal(XmlEncryptionMode.Content, dec128.Mode);
            Assert.Equal("top-secret", Encoding.UTF8.GetString(dec128.ToDecryptedUtf8Bytes()));
        }

        // 3. Wrong key fails uniformly.
        XmlSecurityException wrongEx = Assert.Throws<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(encrypted256, encDataSel, StaticEcdhDecryptionKeyResolver.FromEcdh(wrongKey, "wrong"), dec256Opts));
        Assert.Equal(XmlSecurityFailureKind.AuthenticationFailed, wrongEx.FailureKind);
        Assert.Equal("STX_SEC_DECRYPTION_FAILED", wrongEx.FailureCode);

        // 4. Tampered ciphertext fails uniformly.
        string encStr = Encoding.UTF8.GetString(encrypted256);
        int lastCv = encStr.LastIndexOf("<xenc:CipherValue>", StringComparison.Ordinal) + "<xenc:CipherValue>".Length;
        byte[] rawCt = Convert.FromBase64String(encStr[lastCv..encStr.IndexOf("</xenc:CipherValue>", lastCv, StringComparison.Ordinal)]);
        rawCt[^1] ^= 0xFF;
        string tampered = encStr[..lastCv] + Convert.ToBase64String(rawCt) + encStr[encStr.IndexOf("</xenc:CipherValue>", lastCv, StringComparison.Ordinal)..];
        Assert.Throws<XmlSecurityException>(() =>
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
        Assert.Single(descriptors);
        Assert.Equal(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap, descriptors[0].KeyManagementAlgorithm);
        using DetachedDecryptedBinaryResult detDec =
            XmlEncryption.DecryptDetachedBinary(detEnc.CipherPayload.Span, descriptors[0], ring, detDecOpts);
        Assert.Equal(attachment, detDec.ToArray());

        // 6. Borrowed keys were NOT disposed.
        Assert.Equal(curveBits, recOld.KeySize);
        Assert.Equal(curveBits, recActive.KeySize);
    }

    [Fact]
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
        XmlSecurityException weakKdfEx = Assert.Throws<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(weakKdf), encDataSel, resolver, decOpts));
        Assert.Equal(XmlSecurityFailureKind.UnsupportedAlgorithm, weakKdfEx.FailureKind);

        // Banned AES-CBC content encryption
        string cbc = encryptedXml.Replace(XmlSecurityAlgorithmUris.Aes256Gcm, "http://www.w3.org/2001/04/xmlenc#aes256-cbc", StringComparison.Ordinal);
        XmlSecurityException cbcEx = Assert.Throws<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(cbc), encDataSel, resolver, decOpts));
        Assert.Equal(XmlSecurityFailureKind.UnsupportedAlgorithm, cbcEx.FailureKind);

        // Banned ds:RetrievalMethod inside OriginatorKeyInfo
        string retrieval = encryptedXml.Replace(
            "<xenc:OriginatorKeyInfo>",
            "<xenc:OriginatorKeyInfo><ds:RetrievalMethod URI=\"http://evil.example.invalid/key\"/>",
            StringComparison.Ordinal);
        XmlSecurityException retEx = Assert.Throws<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(retrieval), encDataSel, resolver, decOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, retEx.FailureKind);
        Assert.Equal("STX_SEC_EXTERNAL_KEY_REF", retEx.FailureCode);
    }

    [Fact]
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
        XmlSecurityException elemEx = Assert.Throws<XmlSecurityException>(() => XmlEncryption.Decrypt(p384Enc, encDataSel, p256Resolver, decOpts));
        Assert.Equal(XmlSecurityFailureKind.AuthenticationFailed, elemEx.FailureKind);
        Assert.Equal("STX_SEC_DECRYPTION_FAILED", elemEx.FailureCode);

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
        XmlSecurityException detEx = Assert.Throws<XmlSecurityException>(() =>
            XmlEncryption.DecryptDetachedBinary(detEnc.CipherPayload.Span, descriptors[0], p256Resolver, detDecOpts));
        Assert.Equal(XmlSecurityFailureKind.AuthenticationFailed, detEx.FailureKind);
        Assert.Equal("STX_SEC_DECRYPTION_FAILED", detEx.FailureCode);
    }

    [Fact]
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
        Assert.NotEqual(detXml, misplacedDigest, StringComparer.Ordinal);
        Assert.Contains("<xenc11:KeyDerivationMethod xmlns:xenc11=\"http://www.w3.org/2009/xmlenc11#\" Algorithm=\"http://www.w3.org/2021/04/xmldsig-more#hkdf\"/>", misplacedDigest, StringComparison.Ordinal);
        Assert.Contains($"<xenc:EncryptionMethod Algorithm=\"{XmlSecurityAlgorithmUris.Aes256KeyWrap}\"><ds:DigestMethod Algorithm=\"{XmlSecurityAlgorithmUris.Sha256}\"/></xenc:EncryptionMethod>", misplacedDigest, StringComparison.Ordinal);
        XmlSecurityException misplacedEx = Assert.Throws<XmlSecurityException>(() =>
            XmlEncryption.ParseDetachedEncryptedDataDescriptors(Encoding.UTF8.GetBytes(misplacedDigest), options: detDecOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, misplacedEx.FailureKind);
        Assert.Equal("STX_SEC_UNEXPECTED_ENC_STRUCTURE", misplacedEx.FailureCode);

        // 2. Preflight rejects duplicate ECKeyValue, NamedCurve, and PublicKey.
        string dupEcKv = encryptedXml.Replace("</ds:KeyValue>", "<dsig11:ECKeyValue xmlns:dsig11=\"http://www.w3.org/2009/xmldsig11#\"/></ds:KeyValue>", StringComparison.Ordinal);
        XmlSecurityException dupEcKvEx = Assert.Throws<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(dupEcKv), encDataSel, resolver, decOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, dupEcKvEx.FailureKind);
        Assert.Equal("STX_SEC_UNEXPECTED_ENC_STRUCTURE", dupEcKvEx.FailureCode);

        string dupCurve = encryptedXml.Replace(
            "</dsig11:ECKeyValue>",
            "<dsig11:NamedCurve URI=\"urn:oid:1.2.840.10045.3.1.7\"/></dsig11:ECKeyValue>",
            StringComparison.Ordinal);
        XmlSecurityException dupCurveEx = Assert.Throws<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(dupCurve), encDataSel, resolver, decOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, dupCurveEx.FailureKind);
        Assert.Equal("STX_SEC_UNEXPECTED_ENC_STRUCTURE", dupCurveEx.FailureCode);

        string dupPub = encryptedXml.Replace(
            "</dsig11:ECKeyValue>",
            "<dsig11:PublicKey>AAAA</dsig11:PublicKey></dsig11:ECKeyValue>",
            StringComparison.Ordinal);
        XmlSecurityException dupPubEx = Assert.Throws<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(dupPub), encDataSel, resolver, decOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, dupPubEx.FailureKind);
        Assert.Equal("STX_SEC_UNEXPECTED_ENC_STRUCTURE", dupPubEx.FailureCode);

        // 3. Preflight rejects orphaned AgreementMethod directly under EncryptedData/ds:KeyInfo.
        string orphaned = encryptedXml.Replace(
            "<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><xenc:EncryptedKey>",
            "<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><xenc:AgreementMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#ECDH-ES\"/><xenc:EncryptedKey>",
            StringComparison.Ordinal);
        XmlSecurityException orphanedEx = Assert.Throws<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(orphaned), encDataSel, resolver, decOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, orphanedEx.FailureKind);
        Assert.Equal("STX_SEC_UNEXPECTED_ENC_STRUCTURE", orphanedEx.FailureCode);

        // 4. Preflight rejects ds:KeyName before or after AgreementMethod inside EncryptedKey/ds:KeyInfo.
        string keyNameBefore = encryptedXml.Replace(
            "<xenc:AgreementMethod ",
            "<ds:KeyName>mixed</ds:KeyName><xenc:AgreementMethod ",
            StringComparison.Ordinal);
        XmlSecurityException beforeEx = Assert.Throws<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(keyNameBefore), encDataSel, resolver, decOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, beforeEx.FailureKind);
        Assert.Equal("STX_SEC_UNEXPECTED_ENC_STRUCTURE", beforeEx.FailureCode);

        string keyNameAfter = encryptedXml.Replace(
            "</xenc:AgreementMethod>",
            "</xenc:AgreementMethod><ds:KeyName>mixed</ds:KeyName>",
            StringComparison.Ordinal);
        XmlSecurityException afterEx = Assert.Throws<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(keyNameAfter), encDataSel, resolver, decOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, afterEx.FailureKind);
        Assert.Equal("STX_SEC_UNEXPECTED_ENC_STRUCTURE", afterEx.FailureCode);
    }

    [Fact]
    public void Ed25519_and_X25519_fail_closed_by_default_and_work_via_opt_in_hooks()
    {
        using X509Certificate2 cert = CreateEphemeralRsaCert("CN=ed-hook.example.invalid");
        byte[] xml = Encoding.UTF8.GetBytes("<Msg xmlns=\"urn:as4\">ok</Msg>");
        var target = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Msg", "urn:as4"));

        // Ed25519 fails closed by default.
        XmlSignatureProfile edProfile = MakeEnvelopedProfile(XmlSignatureAlgorithm.Ed25519);
        XmlSecurityException edEx = Assert.Throws<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions { Profile = edProfile, SignatureAlgorithm = XmlSignatureAlgorithm.Ed25519 }));
        Assert.Equal(XmlSecurityFailureKind.UnsupportedProvider, edEx.FailureKind);

        // Opt-in IXmlCustomSignatureProvider succeeds cleanly with 64-byte mock signature.
        var customSig = new TestEd25519Provider();
        byte[] edSigned = XmlEnvelopedSignature.Sign(
            xml,
            target,
            XmlSigningCredentials.FromCustomProvider(customSig, cert),
            new XmlSigningOptions { Profile = edProfile, SignatureAlgorithm = XmlSignatureAlgorithm.Ed25519, CustomSignatureProvider = customSig });
        Assert.Contains(XmlSecurityAlgorithmUris.Ed25519, Encoding.UTF8.GetString(edSigned), StringComparison.Ordinal);
        using (VerifiedXmlSelection edVerified = XmlEnvelopedSignature.Verify(
            edSigned,
            target,
            new AlwaysAllowTestTrustPolicy(cert),
            new XmlVerificationOptions { Profile = edProfile, CustomSignatureProvider = customSig }))
        {
            Assert.Equal("Msg", edVerified.TargetName.Name);
        }

        // X25519 fails closed by default.
        var x25519Profile = new XmlEncryptionProfile(
            "test-x25519",
            [XmlContentEncryptionAlgorithm.Aes128Gcm],
            [XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap]);
        using ECDiffieHellman dummyEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        XmlSecurityException xEx = Assert.Throws<XmlSecurityException>(() => XmlEncryption.Encrypt(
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
        Assert.Equal(XmlSecurityFailureKind.UnsupportedProvider, xEx.FailureKind);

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
        Assert.Contains(XmlSecurityAlgorithmUris.X25519, Encoding.UTF8.GetString(xEnc), StringComparison.Ordinal);
        var encDataSel = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace));
        using DecryptedXmlResult xDec = XmlEncryption.Decrypt(
            xEnc,
            encDataSel,
            StaticEcdhDecryptionKeyResolver.FromEcdh(dummyEcdh, "x25519-k1"),
            new XmlDecryptionOptions { Profile = x25519Profile, KeyAgreementProvider = customKa });
        Assert.Equal("<Msg xmlns=\"urn:as4\">ok</Msg>", Encoding.UTF8.GetString(xDec.ToDecryptedUtf8Bytes()));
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
