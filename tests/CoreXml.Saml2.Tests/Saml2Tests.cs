using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Saml2.Tests;

public sealed class Saml2Tests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void Saml2Assembly_HasZeroIdentityModelOrLegacyXmlReferences()
    {
        Assembly asm = typeof(Saml2ProtocolSerializer).Assembly;
        AssemblyName[] refs = asm.GetReferencedAssemblies();

        refs.Any(r => r.Name?.StartsWith("Microsoft.IdentityModel", StringComparison.OrdinalIgnoreCase) == true).ShouldBeFalse();
        refs.Any(r => string.Equals(r.Name, "System.Security.Cryptography.Xml", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(r => string.Equals(r.Name, "System.Xml.ReaderWriter", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(r => string.Equals(r.Name, "System.Xml.XmlDocument", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(r => string.Equals(r.Name, "System.Xml", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
    }

    [Test]
    public void Metadata_EntityDescriptor_RsaAndEcdsa_KeyRollover_RoundTrips()
    {
        using X509Certificate2 idpSign1 = Saml2TestCerts.CreateRsaCert("CN=idp-sign-1.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        using X509Certificate2 idpSign2 = Saml2TestCerts.CreateEcdsaCert("CN=idp-sign-2.example.invalid");
        using X509Certificate2 idpEnc = Saml2TestCerts.CreateRsaCert("CN=idp-enc.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));

        var entity = new Saml2EntityDescriptor(
            EntityId: "https://idp.example.invalid/metadata",
            Id: "_meta1",
            ValidUntil: BaseTime.AddDays(7),
            CacheDuration: TimeSpan.FromHours(6),
            IdpSsoDescriptor: new Saml2IdpSsoDescriptor(
                ProtocolSupportEnumeration: [Saml2Constants.ProtocolNamespace],
                KeyDescriptors:
                [
                    new Saml2KeyDescriptor(Saml2KeyUse.Signing, [idpSign1.RawDataMemory], "key-1"),
                    new Saml2KeyDescriptor(Saml2KeyUse.Signing, [idpSign2.RawDataMemory], "key-2"),
                    new Saml2KeyDescriptor(Saml2KeyUse.Encryption, [idpEnc.RawDataMemory], "enc-1"),
                ],
                SingleSignOnServices:
                [
                    new Saml2Endpoint(Saml2Constants.HttpRedirectBinding, "https://idp.example.invalid/sso/redirect"),
                    new Saml2Endpoint(Saml2Constants.HttpPostBinding, "https://idp.example.invalid/sso/post"),
                ],
                SingleLogoutServices:
                [
                    new Saml2Endpoint(Saml2Constants.HttpRedirectBinding, "https://idp.example.invalid/slo"),
                ],
                NameIdFormats: [Saml2Constants.NameIdFormatEmailAddress],
                WantAuthnRequestsSigned: true));

        byte[] xml = Saml2MetadataWriter.WriteEntityDescriptor(entity);
        byte[] signedRsa = Saml2MetadataVerifier.SignEntityDescriptor(xml, XmlSigningCredentials.FromCertificate(idpSign1), XmlSignatureAlgorithm.RsaSha256);
        byte[] signedPss = Saml2MetadataVerifier.SignEntityDescriptor(xml, XmlSigningCredentials.FromCertificate(idpSign1), XmlSignatureAlgorithm.RsaPssSha256);
        byte[] signedEc = Saml2MetadataVerifier.SignEntityDescriptor(xml, XmlSigningCredentials.FromCertificate(idpSign2), XmlSignatureAlgorithm.EcdsaSha256);

        var opts = new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(BaseTime), ValidateLifetime = true, ReplayCache = null };
        var rsaTrust = new PinnedCertificateTrustPolicy([idpSign1], enforceValidityWindow: false);
        var ecTrust = new PinnedCertificateTrustPolicy([idpSign2], enforceValidityWindow: false);

        Saml2VerifiedMetadata<Saml2EntityDescriptor> verifiedRsa = Saml2MetadataVerifier.VerifyEntityDescriptor(signedRsa, rsaTrust, opts);
        Saml2VerifiedMetadata<Saml2EntityDescriptor> verifiedPss = Saml2MetadataVerifier.VerifyEntityDescriptor(signedPss, rsaTrust, opts);
        Saml2VerifiedMetadata<Saml2EntityDescriptor> verifiedEc = Saml2MetadataVerifier.VerifyEntityDescriptor(signedEc, ecTrust, opts);

        verifiedRsa.Metadata.EntityId.ShouldBe("https://idp.example.invalid/metadata");
        verifiedPss.Metadata.EntityId.ShouldBe(verifiedRsa.Metadata.EntityId);
        verifiedEc.Metadata.EntityId.ShouldBe(verifiedRsa.Metadata.EntityId);

        using Saml2TrustedEntity trusted = Saml2MetadataReader.ResolveTrustedEntity(verifiedRsa.Metadata);
        trusted.SigningCertificates.Count.ShouldBe(2);
        trusted.EncryptionCertificates.ShouldHaveSingleItem();
        PinnedCertificateTrustPolicy rolloverPolicy = trusted.CreateSigningTrustPolicy(enforceValidityWindow: false);
        rolloverPolicy.TrustedCertificates.Count.ShouldBe(2);

        // Both key-1 (RSA) and key-2 (ECDSA) verify under the rolled-over metadata policy!
        byte[] assertionXml = Saml2ProtocolSerializer.WriteAssertion(CreateSampleAssertion());
        byte[] signedByOldKey = Saml2ProtocolVerifier.SignAssertion(assertionXml, XmlSigningCredentials.FromCertificate(idpSign1), XmlSignatureAlgorithm.RsaSha256);
        byte[] signedByNewKey = Saml2ProtocolVerifier.SignAssertion(assertionXml, XmlSigningCredentials.FromCertificate(idpSign2), XmlSignatureAlgorithm.EcdsaSha256);
        Saml2ProtocolVerifier.VerifyAssertion(signedByOldKey, rolloverPolicy, opts).ShouldNotBeNull();
        Saml2ProtocolVerifier.VerifyAssertion(signedByNewKey, rolloverPolicy, opts).ShouldNotBeNull();
    }

    [Test]
    public void Metadata_ExpiredValidUntil_FailsClosed()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-10), notAfter: BaseTime.AddDays(30));
        var entity = new Saml2EntityDescriptor(
            EntityId: "https://idp.example.invalid/expired",
            Id: "_exp1",
            ValidUntil: BaseTime.AddMinutes(-10),
            IdpSsoDescriptor: new Saml2IdpSsoDescriptor(
                [Saml2Constants.ProtocolNamespace],
                [new Saml2KeyDescriptor(Saml2KeyUse.Signing, [cert.RawDataMemory])],
                [new Saml2Endpoint(Saml2Constants.HttpPostBinding, "https://idp.example.invalid/sso")]));

        byte[] signed = Saml2MetadataVerifier.SignEntityDescriptor(
            Saml2MetadataWriter.WriteEntityDescriptor(entity),
            XmlSigningCredentials.FromCertificate(cert));

        var ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2MetadataVerifier.VerifyEntityDescriptor(
            signed,
            new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false),
            new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(BaseTime), ClockSkew = TimeSpan.FromMinutes(1) }));
        ex.FailureKind.ShouldBe(Saml2FailureKind.ValidityWindowFailed);
    }

    [Test]
    public void Metadata_EntitiesDescriptor_SignedBundle_RoundTrips()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var entities = new List<Saml2EntityDescriptor>();
        for (int i = 0; i < 10; i++)
        {
            entities.Add(new Saml2EntityDescriptor(
                EntityId: $"https://sp-{i}.example.invalid/metadata",
                Id: $"_ent{i}",
                ValidUntil: BaseTime.AddDays(3),
                SpSsoDescriptor: new Saml2SpSsoDescriptor(
                    [Saml2Constants.ProtocolNamespace],
                    [new Saml2KeyDescriptor(Saml2KeyUse.Signing, [cert.RawDataMemory])],
                    [new Saml2IndexedEndpoint(Saml2Constants.HttpPostBinding, $"https://sp-{i}.example.invalid/acs", 0, IsDefault: true)])));
        }

        var bundle = new Saml2EntitiesDescriptor(entities, Id: "_bundle1", Name: "example-fed", ValidUntil: BaseTime.AddDays(2));
        byte[] signed = Saml2MetadataVerifier.SignEntitiesDescriptor(
            Saml2MetadataWriter.WriteEntitiesDescriptor(bundle),
            XmlSigningCredentials.FromCertificate(cert));

        Saml2VerifiedMetadata<Saml2EntitiesDescriptor> verified = Saml2MetadataVerifier.VerifyEntitiesDescriptor(
            signed,
            new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false),
            new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(BaseTime), Limits = Saml2Limits.FederationMetadata });

        verified.Metadata.Entities.Count.ShouldBe(10);
        verified.Metadata.Name.ShouldBe("example-fed");
        verified.Metadata.Entities[9].SpSsoDescriptor!.AssertionConsumerServices[0].Location.ShouldBe("https://sp-9.example.invalid/acs");
    }

    [Test]
    public void Protocol_RoundTrips_PreserveWhitespaceAndVerify()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        var opts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            ExpectedAudience = "https://sp.example.invalid",
            ExpectedRecipient = "https://sp.example.invalid/acs",
            ExpectedInResponseTo = "_req1",
            ReplayCache = null,
        };

        var authnReq = new Saml2AuthnRequest(
            Id: "_req1",
            IssueInstant: BaseTime,
            Issuer: new Saml2Issuer("https://sp.example.invalid"),
            Destination: "https://idp.example.invalid/sso",
            AssertionConsumerServiceUrl: "https://sp.example.invalid/acs",
            ProtocolBinding: Saml2Constants.HttpPostBinding,
            ForceAuthn: true,
            NameIdPolicyFormat: Saml2Constants.NameIdFormatEmailAddress,
            NameIdPolicyAllowCreate: true);
        byte[] signedAuthnReq = Saml2ProtocolVerifier.SignAuthnRequest(Saml2ProtocolSerializer.WriteAuthnRequest(authnReq), XmlSigningCredentials.FromCertificate(cert));
        var (parsedReq, _) = Saml2ProtocolVerifier.VerifyAuthnRequest(signedAuthnReq, trust, opts);
        parsedReq.Id.ShouldBe("_req1");
        parsedReq.ForceAuthn.ShouldBe(true);

        // Response with signed Assertion (whitespace preserved inside AttributeValue)
        var assertion = CreateSampleAssertion(attributeValue: "  spaced value  ");
        var response = new Saml2Response(
            Id: "_resp1",
            IssueInstant: BaseTime,
            Status: new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
            Issuer: new Saml2Issuer("https://idp.example.invalid"),
            Destination: "https://sp.example.invalid/acs",
            InResponseTo: "_req1",
            Assertions: [assertion]);

        byte[] signedAssertionResp = Saml2ProtocolVerifier.SignResponseAssertion(Saml2ProtocolSerializer.WriteResponse(response), XmlSigningCredentials.FromCertificate(cert));
        Saml2VerifiedResponse v1 = Saml2ProtocolVerifier.VerifyResponse(signedAssertionResp, trust, opts);
        v1.IsResponseSigned.ShouldBeFalse();
        v1.Assertion.AttributeStatements![0].Attributes[0].Values[0].ShouldBe("  spaced value  ");

        byte[] signedResp = Saml2ProtocolVerifier.SignResponse(Saml2ProtocolSerializer.WriteResponse(response), XmlSigningCredentials.FromCertificate(cert));
        Saml2VerifiedResponse v2 = Saml2ProtocolVerifier.VerifyResponse(signedResp, trust, opts);
        v2.IsResponseSigned.ShouldBeTrue();
        v2.Assertion.Subject!.NameId!.Value.ShouldBe("alice@example.invalid");

        var logoutReq = new Saml2LogoutRequest("_slo1", BaseTime, new Saml2Issuer("https://sp.example.invalid"), new Saml2NameId("alice@example.invalid"), SessionIndex: "_sess1");
        byte[] signedLogoutReq = Saml2ProtocolVerifier.SignLogoutRequest(Saml2ProtocolSerializer.WriteLogoutRequest(logoutReq), XmlSigningCredentials.FromCertificate(cert));
        var (parsedLogoutReq, _) = Saml2ProtocolVerifier.VerifyLogoutRequest(signedLogoutReq, trust, opts);
        parsedLogoutReq.SessionIndex.ShouldBe("_sess1");

        var logoutResp = new Saml2LogoutResponse("_slor1", BaseTime, new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)), new Saml2Issuer("https://idp.example.invalid"), InResponseTo: "_slo1");
        byte[] signedLogoutResp = Saml2ProtocolVerifier.SignLogoutResponse(Saml2ProtocolSerializer.WriteLogoutResponse(logoutResp), XmlSigningCredentials.FromCertificate(cert));
        var (parsedLogoutResp, _) = Saml2ProtocolVerifier.VerifyLogoutResponse(signedLogoutResp, trust, opts);
        parsedLogoutResp.InResponseTo.ShouldBe("_slo1");
    }

    [Test]
    public void HttpRedirectBinding_RsaPssEcdsa_RelayState_AndNegativeCases()
    {
        using X509Certificate2 rsaCert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        using X509Certificate2 ecCert = Saml2TestCerts.CreateEcdsaCert();
        var rsaTrust = new PinnedCertificateTrustPolicy([rsaCert], enforceValidityWindow: false);
        var ecTrust = new PinnedCertificateTrustPolicy([ecCert], enforceValidityWindow: false);

        byte[] reqXml = Saml2ProtocolSerializer.WriteAuthnRequest(new Saml2AuthnRequest("_r1", BaseTime, new Saml2Issuer("https://sp.example.invalid")));

        string qRsa = Saml2HttpRedirectBinding.EncodeRequest(reqXml, "https://sp.example.invalid/app?a=1&b=2", XmlSigningCredentials.FromCertificate(rsaCert), XmlSignatureAlgorithm.RsaSha256);
        Saml2HttpRedirectMessage dRsa = Saml2HttpRedirectBinding.DecodeAndVerify(qRsa, rsaTrust);
        dRsa.XmlPayloadUtf8.ShouldBe(reqXml);
        dRsa.RelayState.ShouldBe("https://sp.example.invalid/app?a=1&b=2");

        string qPss = Saml2HttpRedirectBinding.EncodeRequest(reqXml, "state-pss", XmlSigningCredentials.FromCertificate(rsaCert), XmlSignatureAlgorithm.RsaPssSha256);
        Saml2HttpRedirectBinding.DecodeAndVerify(qPss, rsaTrust).XmlPayloadUtf8.ShouldBe(reqXml);

        string qEc = Saml2HttpRedirectBinding.EncodeResponse(reqXml, "state-ec", XmlSigningCredentials.FromCertificate(ecCert), XmlSignatureAlgorithm.EcdsaSha256);
        Saml2HttpRedirectMessage dEc = Saml2HttpRedirectBinding.DecodeAndVerify(qEc, ecTrust);
        dEc.Kind.ShouldBe(Saml2RedirectMessageKind.Response);
        dEc.XmlPayloadUtf8.ShouldBe(reqXml);

        // Duplicate parameter rejected
        string dup = qRsa + "&SAMLRequest=AAAA";
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2HttpRedirectBinding.DecodeAndVerify(dup, rsaTrust)).FailureKind.ShouldBe(Saml2FailureKind.SecurityViolation);

        // Out-of-order parameter rejected
        string outOfOrder = "RelayState=abc&" + Saml2HttpRedirectBinding.EncodeRequest(reqXml);
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2HttpRedirectBinding.DecodeAndVerify(outOfOrder, rsaTrust, requireSignature: false)).FailureKind.ShouldBe(Saml2FailureKind.SecurityViolation);

        // SHA-1 SigAlg rejected fail-closed
        string sha1Query = qRsa.Replace(Uri.EscapeDataString(XmlSecurityAlgorithmUris.GetUri(XmlSignatureAlgorithm.RsaSha256)), Uri.EscapeDataString("http://www.w3.org/2000/09/xmldsig#rsa-sha1"), StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2HttpRedirectBinding.DecodeAndVerify(sha1Query, rsaTrust)).FailureKind.ShouldBe(Saml2FailureKind.UnsupportedAlgorithm);

        // DSA-SHA1 SigAlg rejected fail-closed
        string dsaQuery = qRsa.Replace(Uri.EscapeDataString(XmlSecurityAlgorithmUris.GetUri(XmlSignatureAlgorithm.RsaSha256)), Uri.EscapeDataString("http://www.w3.org/2000/09/xmldsig#dsa-sha1"), StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2HttpRedirectBinding.DecodeAndVerify(dsaQuery, rsaTrust)).FailureKind.ShouldBe(Saml2FailureKind.UnsupportedAlgorithm);
    }

    [Test]
    public void HttpRedirectBinding_DeflateBomb_RejectedBySizeAndRatio()
    {
        // Craft a 512 KiB zero-filled raw DEFLATE bomb (~500 bytes compressed, ~1000:1 ratio)
        byte[] bomb = CreateRawDeflate(new byte[512 * 1024]);
        (bomb.Length < 2048).ShouldBeTrue();

        var sizeLimits = new Saml2Limits { MaxDecompressedBytes = 64 * 1024, MaxCompressionRatio = 10000 };
        var sizeEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2HttpRedirectBinding.DeflateDecompress(bomb, sizeLimits));
        sizeEx.FailureCode.ShouldBe("CXML_SAML2_DEFLATE_BOMB_SIZE");

        var ratioLimits = new Saml2Limits { MaxDecompressedBytes = 10 * 1024 * 1024, MaxCompressionRatio = 20 };
        var ratioEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2HttpRedirectBinding.DeflateDecompress(bomb, ratioLimits));
        ratioEx.FailureCode.ShouldBe("CXML_SAML2_DEFLATE_BOMB_RATIO");
    }

    [Test]
    public void HttpPostBinding_RoundTrip_AndMarkupInjectionRejected()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        var opts = new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(BaseTime) };

        byte[] resp = Saml2ProtocolVerifier.SignResponse(
            Saml2ProtocolSerializer.WriteResponse(new Saml2Response(
                "_resp1",
                BaseTime,
                new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
                new Saml2Issuer("https://idp.example.invalid"),
                Assertions: [CreateSampleAssertion()])),
            XmlSigningCredentials.FromCertificate(cert));

        Saml2HttpPostPayload payload = Saml2HttpPostBinding.EncodeResponse(resp, "relay-1");
        payload.FieldName.ShouldBe("SAMLResponse");
        Saml2VerifiedResponse verified = Saml2HttpPostBinding.DecodeAndVerifyResponse(payload.Base64Message, trust, opts);
        verified.Assertion.Subject!.NameId!.Value.ShouldBe("alice@example.invalid");

        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2HttpPostBinding.DecodeMessage("<script>alert(1)</script>"));
    }

    [Test]
    public void EncryptedAssertion_RsaOaepAndEcdhEs_DecryptThenVerify_AndRejectsWeakOrTampered()
    {
        using X509Certificate2 signCert = Saml2TestCerts.CreateRsaCert("CN=idp-sign.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        using X509Certificate2 spRsaEnc = Saml2TestCerts.CreateRsaCert("CN=sp-enc.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        using X509Certificate2 spEcdhEnc = Saml2TestCerts.CreateEcdhCert("CN=sp-ecdh.example.invalid");

        var trust = new PinnedCertificateTrustPolicy([signCert], enforceValidityWindow: false);
        var verifyOpts = new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(BaseTime), ReplayCache = null };

        byte[] signedAssertion = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(CreateSampleAssertion()),
            XmlSigningCredentials.FromCertificate(signCert));

        // RSA-OAEP-SHA256 + AES-256-GCM
        byte[] encRsa = Saml2EncryptedAssertionProcessor.EncryptAssertion(
            signedAssertion,
            XmlEncryptionRecipient.FromCertificate(spRsaEnc),
            new XmlEncryptionOptions
            {
                Profile = Saml2EncryptionProfiles.Aes256GcmRsaOaepSha256V1,
                ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes256Gcm,
                KeyManagementAlgorithm = XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256,
            });
        byte[] respRsa = Saml2EncryptedAssertionProcessor.WrapEncryptedAssertionInResponse(
            "_er1", BaseTime, new Saml2Issuer("https://idp.example.invalid"),
            new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)), encRsa);

        Saml2VerifiedAssertion vRsa = Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(
            respRsa,
            StaticRsaDecryptionKeyResolver.FromCertificate(spRsaEnc),
            trust,
            verificationOptions: verifyOpts);
        vRsa.Assertion.Subject!.NameId!.Value.ShouldBe("alice@example.invalid");

        // ECDH-ES + HKDF-SHA256 + AES-256-KW + AES-256-GCM
        byte[] encEcdh = Saml2EncryptedAssertionProcessor.EncryptAssertion(
            signedAssertion,
            XmlEncryptionRecipient.FromEcdhCertificate(spEcdhEnc),
            new XmlEncryptionOptions
            {
                Profile = Saml2EncryptionProfiles.Aes256GcmEcdhEsHkdfV1,
                ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes256Gcm,
                KeyManagementAlgorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap,
            });
        byte[] respEcdh = Saml2EncryptedAssertionProcessor.WrapEncryptedAssertionInResponse(
            "_ee1", BaseTime, new Saml2Issuer("https://idp.example.invalid"),
            new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)), encEcdh);

        Saml2VerifiedAssertion vEcdh = Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(
            respEcdh,
            StaticEcdhDecryptionKeyResolver.FromCertificate(spEcdhEnc),
            trust,
            verificationOptions: verifyOpts);
        vEcdh.Assertion.Subject!.NameId!.Value.ShouldBe("alice@example.invalid");

        // Tampered ciphertext rejected fail-closed
        string tampered = Encoding.UTF8.GetString(respRsa);
        int cvIdx = tampered.IndexOf("<xenc:CipherValue>", StringComparison.Ordinal) + "<xenc:CipherValue>".Length;
        // Flip a character inside the second CipherValue (content ciphertext)
        int cv2Idx = tampered.IndexOf("<xenc:CipherValue>", cvIdx, StringComparison.Ordinal) + "<xenc:CipherValue>".Length + 10;
        char flipped = tampered[cv2Idx] == 'A' ? 'B' : 'A';
        byte[] tamperedBytes = Encoding.UTF8.GetBytes(string.Concat(tampered.AsSpan(0, cv2Idx), flipped.ToString(), tampered.AsSpan(cv2Idx + 1)));
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(
            tamperedBytes,
            StaticRsaDecryptionKeyResolver.FromCertificate(spRsaEnc),
            trust,
            verificationOptions: verifyOpts));

        // AES-CBC algorithm URI rejected fail-closed
        byte[] aesCbcBytes = Encoding.UTF8.GetBytes(tampered.Replace(
            "http://www.w3.org/2009/xmlenc11#aes256-gcm",
            "http://www.w3.org/2001/04/xmlenc#aes256-cbc",
            StringComparison.Ordinal));
        var cbcEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(
            aesCbcBytes,
            StaticRsaDecryptionKeyResolver.FromCertificate(spRsaEnc),
            trust,
            verificationOptions: verifyOpts));
        (cbcEx.FailureKind is Saml2FailureKind.UnsupportedAlgorithm or Saml2FailureKind.SecurityViolation or Saml2FailureKind.AuthenticationFailed).ShouldBeTrue();
    }
    [TestCase("NameID")]
    [TestCase("Issuer")]
    [TestCase("Audience")]
    public void CommentInjection_InsideIdentifierElements_RejectedEvenWhenSigned(string targetElement)
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        var opts = new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(BaseTime) };

        string raw = Encoding.UTF8.GetString(Saml2ProtocolSerializer.WriteResponse(new Saml2Response(
            "_resp1",
            BaseTime,
            new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
            new Saml2Issuer("https://idp.example.invalid"),
            Assertions: [CreateSampleAssertion()])));

        string injected = targetElement switch
        {
            "NameID" => raw.Replace(">alice@example.invalid<", ">alice<!--evil-->@example.invalid<", StringComparison.Ordinal),
            "Issuer" => raw.Replace(">https://idp.example.invalid<", ">https://idp<!--evil-->.example.invalid<", StringComparison.Ordinal),
            "Audience" => raw.Replace(">https://sp.example.invalid<", ">https://sp<!--evil-->.example.invalid<", StringComparison.Ordinal),
            _ => throw new InvalidOperationException(),
        };

        byte[] signedInjected = Saml2ProtocolVerifier.SignResponse(Encoding.UTF8.GetBytes(injected), XmlSigningCredentials.FromCertificate(cert));
        var ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyResponse(signedInjected, trust, opts));
        ex.FailureCode.ShouldBe("CXML_SAML2_COMMENT_INJECTION");

        // Also reject unsigned parse directly
        var parseEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolSerializer.ReadResponse(Encoding.UTF8.GetBytes(injected)));
        parseEx.FailureCode.ShouldBe("CXML_SAML2_COMMENT_INJECTION");
    }

    [Test]
    public void ProcessingInstruction_InsideNameId_Rejected()
    {
        string raw = Encoding.UTF8.GetString(Saml2ProtocolSerializer.WriteAssertion(CreateSampleAssertion()));
        string injected = raw.Replace("alice@example.invalid", "alice<?pi x?>@example.invalid", StringComparison.Ordinal);
        var ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolSerializer.ReadAssertion(Encoding.UTF8.GetBytes(injected)));
        ex.FailureCode.ShouldBe("CXML_SAML2_PI_INJECTION");
    }

    [Test]
    public void Xsw1Through8_AndDuplicateId_AllRejectedFailClosed()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        var opts = new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(BaseTime) };

        string validSignedResp = Encoding.UTF8.GetString(Saml2ProtocolVerifier.SignResponse(
            Saml2ProtocolSerializer.WriteResponse(new Saml2Response(
                "_resp1",
                BaseTime,
                new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
                new Saml2Issuer("https://idp.example.invalid"),
                Assertions: [CreateSampleAssertion(id: "_assert1", subjectEmail: "alice@example.invalid")])),
            XmlSigningCredentials.FromCertificate(cert)));

        string evilAssertion = Encoding.UTF8.GetString(Saml2ProtocolSerializer.WriteAssertion(
            CreateSampleAssertion(id: "_evil1", subjectEmail: "mallory@example.invalid")))
            .Replace(" xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\"", string.Empty, StringComparison.Ordinal);

        string validSignedAssertionResp = Encoding.UTF8.GetString(Saml2ProtocolVerifier.SignResponseAssertion(
            Saml2ProtocolSerializer.WriteResponse(new Saml2Response(
                "_resp2",
                BaseTime,
                new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
                new Saml2Issuer("https://idp.example.invalid"),
                Assertions: [CreateSampleAssertion(id: "_assert2", subjectEmail: "alice@example.invalid")])),
            XmlSigningCredentials.FromCertificate(cert)));

        // Duplicate ID across Response and Assertion
        string dupId = validSignedAssertionResp.Replace("ID=\"_assert2\"", "ID=\"_resp2\"", StringComparison.Ordinal);
        AssertRejectedXsw(dupId, trust, opts);

        // XSW1: Clone signed Response inside Extensions of an unsigned wrapper Response
        string xsw1 = $"<samlp:Response xmlns:samlp=\"{Saml2Constants.ProtocolNamespace}\" xmlns:saml=\"{Saml2Constants.AssertionNamespace}\" ID=\"_wrap\" Version=\"2.0\" IssueInstant=\"{BaseTime.UtcDateTime:O}\"><samlp:Extensions>{validSignedResp}</samlp:Extensions><samlp:Status><samlp:StatusCode Value=\"{Saml2Constants.StatusSuccess}\"/></samlp:Status>{evilAssertion}</samlp:Response>";
        AssertRejectedXsw(xsw1, trust, opts);

        // XSW2: Relocate detached Signature into an unsigned sibling Wrapper / Response
        (int sigStart, int sigEnd) = FindSignatureSpan(validSignedResp);
        string sigXml = validSignedResp[sigStart..sigEnd];
        string respNoSig = validSignedResp.Remove(sigStart, sigEnd - sigStart);
        string xsw2 = $"<samlp:Response xmlns:samlp=\"{Saml2Constants.ProtocolNamespace}\" xmlns:saml=\"{Saml2Constants.AssertionNamespace}\" ID=\"_xsw2\" Version=\"2.0\" IssueInstant=\"{BaseTime.UtcDateTime:O}\"><samlp:Status><samlp:StatusCode Value=\"{Saml2Constants.StatusSuccess}\"/></samlp:Status>{evilAssertion}<samlp:Extensions>{respNoSig}{sigXml}</samlp:Extensions></samlp:Response>";
        AssertRejectedXsw(xsw2, trust, opts);

        // XSW3: Evil unsigned Assertion inserted before signed Assertion in Response
        string xsw3 = validSignedAssertionResp.Replace("<saml:Assertion ", evilAssertion + "<saml:Assertion ", StringComparison.Ordinal);
        AssertRejectedXsw(xsw3, trust, opts);

        // XSW4: Signed Assertion wrapped inside evil Assertion's Advice/Extensions
        string xsw4 = validSignedAssertionResp.Replace("<saml:Assertion ", $"<saml:Assertion ID=\"_evilwrap\" Version=\"2.0\" IssueInstant=\"{BaseTime.UtcDateTime:O}\"><saml:Issuer>https://evil.example.invalid</saml:Issuer><saml:Advice><saml:Assertion ", StringComparison.Ordinal)
            .Replace("</samlp:Response>", "</saml:Advice></saml:Assertion></samlp:Response>", StringComparison.Ordinal);
        AssertRejectedXsw(xsw4, trust, opts);

        // XSW5: Signature moved from Assertion to evil sibling wrapper
        (int aSigStart, int aSigEnd) = FindSignatureSpan(validSignedAssertionResp);
        string aSig = validSignedAssertionResp[aSigStart..aSigEnd];
        string xsw5 = validSignedAssertionResp.Remove(aSigStart, aSigEnd - aSigStart)
            .Replace("</samlp:Response>", aSig + evilAssertion + "</samlp:Response>", StringComparison.Ordinal);
        AssertRejectedXsw(xsw5, trust, opts);

        // XSW6: Signed Assertion relocated into Extensions while evil Assertion sits in direct slot
        int aStart = validSignedAssertionResp.IndexOf("<saml:Assertion ", StringComparison.Ordinal);
        int aEnd = validSignedAssertionResp.IndexOf("</saml:Assertion>", StringComparison.Ordinal) + "</saml:Assertion>".Length;
        string signedAssertionOnly = validSignedAssertionResp[aStart..aEnd];
        string xsw6 = validSignedAssertionResp.Remove(aStart, aEnd - aStart)
            .Replace("<samlp:Status>", $"<samlp:Extensions>{signedAssertionOnly}</samlp:Extensions><samlp:Status>", StringComparison.Ordinal)
            .Replace("</samlp:Response>", evilAssertion + "</samlp:Response>", StringComparison.Ordinal);
        AssertRejectedXsw(xsw6, trust, opts);

        // XSW7: Signed Assertion wrapped inside samlp:Extensions with duplicate ID on evil Assertion
        string evilSameId = evilAssertion.Replace("ID=\"_evil1\"", "ID=\"_assert2\"", StringComparison.Ordinal);
        string xsw7 = validSignedAssertionResp.Remove(aStart, aEnd - aStart)
            .Replace("<samlp:Status>", $"<samlp:Extensions>{signedAssertionOnly}</samlp:Extensions><samlp:Status>", StringComparison.Ordinal)
            .Replace("</samlp:Response>", evilSameId + "</samlp:Response>", StringComparison.Ordinal);
        AssertRejectedXsw(xsw7, trust, opts);

        // XSW8: Two direct Assertion elements (one signed, one unsigned evil copy with same ID)
        string xsw8 = validSignedAssertionResp.Replace("</samlp:Response>", evilSameId + "</samlp:Response>", StringComparison.Ordinal);
        AssertRejectedXsw(xsw8, trust, opts);
    }

    private static (int Start, int End) FindSignatureSpan(string xml)
    {
        int start = xml.IndexOf("<Signature ", StringComparison.Ordinal);
        string closeTag = "</Signature>";
        if (start < 0)
        {
            start = xml.IndexOf("<ds:Signature", StringComparison.Ordinal);
            closeTag = "</ds:Signature>";
        }
        (start >= 0).ShouldBeTrue("Expected Signature element in signed XML.");
        int end = xml.IndexOf(closeTag, start, StringComparison.Ordinal);
        (end >= 0).ShouldBeTrue("Expected Signature closing tag in signed XML.");
        return (start, end + closeTag.Length);
    }

    private static void AssertRejectedXsw(string xml, IXmlSignerTrustPolicy trust, Saml2VerificationOptions opts)
    {
        Saml2Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyResponse(Encoding.UTF8.GetBytes(xml), trust, opts));
        (ex.FailureKind is Saml2FailureKind.SecurityViolation or Saml2FailureKind.AmbiguousTarget).ShouldBeTrue(            $"Expected SecurityViolation or AmbiguousTarget, got {ex.FailureKind} ({ex.FailureCode}).");
    }

    [Test]
    public void ReviewRegressions_EntitiesDescriptorCommentInjection_AndNestedEntities_Rejected()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        var opts = new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(BaseTime), Limits = Saml2Limits.FederationMetadata };

        var entity = new Saml2EntityDescriptor(
            "https://idp.example.invalid/m",
            "_e1",
            BaseTime.AddDays(1),
            IdpSsoDescriptor: new Saml2IdpSsoDescriptor(
                [Saml2Constants.ProtocolNamespace],
                [new Saml2KeyDescriptor(Saml2KeyUse.Signing, [cert.RawDataMemory], "k1")],
                [new Saml2Endpoint(Saml2Constants.HttpPostBinding, "https://idp.example.invalid/sso")],
                NameIdFormats: [Saml2Constants.NameIdFormatEmailAddress]));
        byte[] raw = Saml2MetadataWriter.WriteEntitiesDescriptor(new Saml2EntitiesDescriptor([entity], "_b1", "fed", BaseTime.AddDays(1)));

        string injected = Encoding.UTF8.GetString(raw).Replace(
            Saml2Constants.NameIdFormatEmailAddress,
            "urn:oasis:names:tc:SAML:1.1:nameid-format:email<!--x-->Address",
            StringComparison.Ordinal);
        byte[] signedInjected = Saml2MetadataVerifier.SignEntitiesDescriptor(Encoding.UTF8.GetBytes(injected), XmlSigningCredentials.FromCertificate(cert));
        Saml2Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2MetadataVerifier.VerifyEntitiesDescriptor(signedInjected, trust, opts));
        ex.FailureCode.ShouldBe("CXML_SAML2_COMMENT_INJECTION");

        // Nested md:EntitiesDescriptor rejected
        string inner = Encoding.UTF8.GetString(raw);
        string nested = $"<md:EntitiesDescriptor xmlns:md=\"{Saml2Constants.MetadataNamespace}\" ID=\"_outer\">{inner}</md:EntitiesDescriptor>";
        Saml2Exception nestedEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2MetadataReader.ReadEntitiesDescriptor(Encoding.UTF8.GetBytes(nested)));
        nestedEx.FailureCode.ShouldBe("CXML_SAML2_NESTED_ENTITIES_DESCRIPTOR");
    }

    [Test]
    public void ReviewRegressions_KeyInfoComments_AndCacheDurationValidation()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var entity = new Saml2EntityDescriptor(
            "https://idp.example.invalid/m",
            "_e1",
            BaseTime.AddDays(1),
            IdpSsoDescriptor: new Saml2IdpSsoDescriptor(
                [Saml2Constants.ProtocolNamespace],
                [new Saml2KeyDescriptor(Saml2KeyUse.Signing, [cert.RawDataMemory], "keyname1")],
                [new Saml2Endpoint(Saml2Constants.HttpPostBinding, "https://idp.example.invalid/sso")]));
        string raw = Encoding.UTF8.GetString(Saml2MetadataWriter.WriteEntityDescriptor(entity));

        string keyNameComment = raw.Replace(">keyname1<", ">key<!--x-->name1<", StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2MetadataReader.ReadEntityDescriptor(Encoding.UTF8.GetBytes(keyNameComment))).FailureCode.ShouldBe("CXML_SAML2_COMMENT_INJECTION");

        string x509Comment = raw.Replace("<ds:X509Certificate>", "<ds:X509Certificate><!--x-->", StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2MetadataReader.ReadEntityDescriptor(Encoding.UTF8.GetBytes(x509Comment))).FailureCode.ShouldBe("CXML_SAML2_COMMENT_INJECTION");

        foreach (string badDuration in new[] { "P99999999999999999Y", "-PT5M", "P1DT", "PT", "P1D1D" })
        {
            string withBad = raw.Replace("ID=\"_e1\"", $"ID=\"_e1\" cacheDuration=\"{badDuration}\"", StringComparison.Ordinal);
            Saml2Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2MetadataReader.ReadEntityDescriptor(Encoding.UTF8.GetBytes(withBad)));
            ex.FailureCode.ShouldBe("CXML_SAML2_INVALID_DURATION");
        }
    }

    [Test]
    public void ReviewRegressions_EncryptedAssertion_CommentInjection_CipherReference_AndSiblingAssertion()
    {
        using X509Certificate2 signCert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        using X509Certificate2 encCert = Saml2TestCerts.CreateRsaCert("CN=sp-enc.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([signCert], enforceValidityWindow: false);
        var verifyOpts = new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(BaseTime), ReplayCache = null };

        // Comment injection inside encrypted signed assertion rejected after decryption
        // (Bypass EncryptAssertion's own sender-side guard using XmlEncryption.Encrypt directly to simulate a malicious IdP.)
        string rawAssertion = Encoding.UTF8.GetString(Saml2ProtocolSerializer.WriteAssertion(CreateSampleAssertion()));
        string injectedAssertion = rawAssertion.Replace(">alice@example.invalid<", ">alice<!--x-->@example.invalid<", StringComparison.Ordinal);
        byte[] signedInjected = Saml2ProtocolVerifier.SignAssertion(Encoding.UTF8.GetBytes(injectedAssertion), XmlSigningCredentials.FromCertificate(signCert));
        byte[] encDataInjected = XmlEncryption.Encrypt(signedInjected, XmlTargetSelector.ForElement(Saml2Constants.AssertionElement), XmlEncryptionMode.Element, XmlEncryptionRecipient.FromCertificate(encCert));
        byte[] encInjected = Encoding.UTF8.GetBytes($"<saml:EncryptedAssertion xmlns:saml=\"{Saml2Constants.AssertionNamespace}\">{Encoding.UTF8.GetString(encDataInjected)}</saml:EncryptedAssertion>");
        byte[] respInjected = Saml2EncryptedAssertionProcessor.WrapEncryptedAssertionInResponse(
            "_er_inj", BaseTime, new Saml2Issuer("https://idp.example.invalid"),
            new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)), encInjected);
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(respInjected, StaticRsaDecryptionKeyResolver.FromCertificate(encCert), trust, verificationOptions: verifyOpts)).FailureCode.ShouldBe("CXML_SAML2_COMMENT_INJECTION");

        // CipherReference rejected
        byte[] validSigned = Saml2ProtocolVerifier.SignAssertion(Saml2ProtocolSerializer.WriteAssertion(CreateSampleAssertion()), XmlSigningCredentials.FromCertificate(signCert));
        byte[] validEnc = Saml2EncryptedAssertionProcessor.EncryptAssertion(validSigned, XmlEncryptionRecipient.FromCertificate(encCert));
        string validResp = Encoding.UTF8.GetString(Saml2EncryptedAssertionProcessor.WrapEncryptedAssertionInResponse(
            "_er_ok", BaseTime, new Saml2Issuer("https://idp.example.invalid"),
            new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)), validEnc));
        string withCipherRef = validResp.Replace("<xenc:CipherValue>", "<xenc:CipherReference URI=\"https://evil.example.invalid/c\"/><xenc:CipherValue>", StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(Encoding.UTF8.GetBytes(withCipherRef), StaticRsaDecryptionKeyResolver.FromCertificate(encCert), trust, verificationOptions: verifyOpts)).FailureCode.ShouldBe("CXML_SAML2_CIPHER_REFERENCE_FORBIDDEN");

        // Sibling plaintext Assertion alongside EncryptedAssertion rejected
        string evilAssertion = Encoding.UTF8.GetString(Saml2ProtocolSerializer.WriteAssertion(CreateSampleAssertion(id: "_evil", subjectEmail: "mallory@example.invalid")))
            .Replace(" xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\"", string.Empty, StringComparison.Ordinal);
        string withSibling = validResp.Replace("</samlp:Response>", evilAssertion + "</samlp:Response>", StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(Encoding.UTF8.GetBytes(withSibling), StaticRsaDecryptionKeyResolver.FromCertificate(encCert), trust, verificationOptions: verifyOpts)).FailureKind.ShouldBe(Saml2FailureKind.SecurityViolation);
    }

    [Test]
    public void ReviewRegressions_HttpRedirect_NonAsciiAndOversizedParams_Rejected()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        byte[] reqXml = Saml2ProtocolSerializer.WriteAuthnRequest(new Saml2AuthnRequest("_r1", BaseTime, new Saml2Issuer("https://sp.example.invalid")));
        string validQuery = Saml2HttpRedirectBinding.EncodeRequest(reqXml, "ok", XmlSigningCredentials.FromCertificate(cert));

        string nonAscii = validQuery.Replace("RelayState=ok", "RelayState=a\u00e9", StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2HttpRedirectBinding.DecodeAndVerify(nonAscii, trust)).FailureCode.ShouldBe("CXML_SAML2_INVALID_QUERY_CHAR");

        string bigRelay = Saml2HttpRedirectBinding.EncodeRequest(reqXml, new string('x', 9000));
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2HttpRedirectBinding.DecodeAndVerify(bigRelay, trust, requireSignature: false)).FailureCode.ShouldBe("CXML_SAML2_LIMIT_RELAY_STATE");

        string hugeQuery = "SAMLRequest=" + new string('A', Saml2Limits.Default.MaxPostBase64Bytes + 20_000);
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2HttpRedirectBinding.DecodeAndVerify(hugeQuery, trust, requireSignature: false)).FailureCode.ShouldBe("CXML_SAML2_LIMIT_QUERY_LENGTH");
    }

    [Test]
    public void ReviewRegressions_SubjectConfirmationDataLifetime_InResponseTo_AndDuplicateElements()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);

        // Expired SubjectConfirmationData/@NotOnOrAfter even when Conditions is still valid
        var expiredScAssertion = new Saml2Assertion(
            "_a_sc", BaseTime, new Saml2Issuer("https://idp.example.invalid"),
            new Saml2Subject(new Saml2NameId("alice@example.invalid"),
                [new Saml2SubjectConfirmation(Saml2Constants.SubjectConfirmationMethodBearer,
                    new Saml2SubjectConfirmationData(NotOnOrAfter: BaseTime.AddMinutes(-10), InResponseTo: "_req_other"))]),
            new Saml2Conditions(BaseTime.AddMinutes(-1), BaseTime.AddMinutes(30)));
        byte[] signedSc = Saml2ProtocolVerifier.SignAssertion(Saml2ProtocolSerializer.WriteAssertion(expiredScAssertion), XmlSigningCredentials.FromCertificate(cert));
        Saml2Exception scEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(
            signedSc, trust, new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(BaseTime), ClockSkew = TimeSpan.FromMinutes(1), ValidateLifetime = true }));
        scEx.FailureKind.ShouldBe(Saml2FailureKind.ValidityWindowFailed);

        // Conflicting SubjectConfirmationData/@InResponseTo rejected
        Saml2Exception irtEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(
            signedSc, trust, new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(BaseTime), ValidateLifetime = false, ExpectedInResponseTo = "_req_expected" }));
        irtEx.FailureKind.ShouldBe(Saml2FailureKind.ConditionFailed);

        // Duplicate cardinality-1 Issuer rejected as AmbiguousTarget
        string raw = Encoding.UTF8.GetString(Saml2ProtocolSerializer.WriteAssertion(CreateSampleAssertion()));
        string dupIssuer = raw.Replace("</saml:Issuer>", "</saml:Issuer><saml:Issuer>https://evil.example.invalid</saml:Issuer>", StringComparison.Ordinal);
        Saml2Exception dupEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolSerializer.ReadAssertion(Encoding.UTF8.GetBytes(dupIssuer)));
        dupEx.FailureKind.ShouldBe(Saml2FailureKind.AmbiguousTarget);
        dupEx.FailureCode.ShouldBe("CXML_SAML2_AMBIGUOUS_ELEMENT");
    }

    private static Saml2Assertion CreateSampleAssertion(
        string id = "_assert1",
        string subjectEmail = "alice@example.invalid",
        string attributeValue = "engineering") =>
        new(
            Id: id,
            IssueInstant: BaseTime,
            Issuer: new Saml2Issuer("https://idp.example.invalid"),
            Subject: new Saml2Subject(
                new Saml2NameId(subjectEmail, Saml2Constants.NameIdFormatEmailAddress),
                [new Saml2SubjectConfirmation(
                    Saml2Constants.SubjectConfirmationMethodBearer,
                    new Saml2SubjectConfirmationData(NotOnOrAfter: BaseTime.AddMinutes(5), Recipient: "https://sp.example.invalid/acs", InResponseTo: "_req1"))]),
            Conditions: new Saml2Conditions(
                NotBefore: BaseTime.AddMinutes(-1),
                NotOnOrAfter: BaseTime.AddMinutes(5),
                AudienceRestrictions: [new Saml2AudienceRestriction(["https://sp.example.invalid"])]),
            AuthnStatements: [new Saml2AuthnStatement(BaseTime, new Saml2AuthnContext(Saml2Constants.AuthnContextPasswordProtectedTransport), "_sess1")],
            AttributeStatements: [new Saml2AttributeStatement([new Saml2Attribute("urn:oid:department", [attributeValue])])]);

    private static byte[] CreateRawDeflate(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var d = new DeflateStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
            d.Write(raw);
        return ms.ToArray();
    }
}
