using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using CoreXml.Saml2;

internal static class Saml2AotGate
{
    private static readonly BoundedXmlReplayCache s_saml2ReplayCache = new();

    public static void Run()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        using var rsa = RSA.Create(3072);
        var req = new CertificateRequest("CN=saml2-aot.example.invalid", rsa, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        using X509Certificate2 cert = req.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var ecReq = new CertificateRequest("CN=saml2-ec-aot.example.invalid", ecdsa, HashAlgorithmName.SHA384);
        using X509Certificate2 ecCert = ecReq.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));

        var clock = new FixedGateClock(now);
        var rsaTrust = new PinnedCertificateTrustPolicy([cert], timeProvider: clock);
        var ecTrust = new PinnedCertificateTrustPolicy([ecCert], timeProvider: clock);
        var verifyOpts = new Saml2VerificationOptions
        {
            TimeProvider = clock,
            ExpectedAudience = "https://sp.example.invalid",
            SignatureProfile = Saml2SignatureProfiles.StrictClassicalV1,
            ReplayCache = s_saml2ReplayCache,
        };

        // Metadata round-trip + sign + verify
        var entity = new Saml2EntityDescriptor(
            "https://idp.example.invalid/metadata",
            "_aot_m1",
            now.AddDays(7),
            IdpSsoDescriptor: new Saml2IdpSsoDescriptor(
                [Saml2Constants.ProtocolNamespace],
                [new Saml2KeyDescriptor(Saml2KeyUse.Signing, [cert.RawDataMemory])],
                [new Saml2Endpoint(Saml2Constants.HttpRedirectBinding, "https://idp.example.invalid/sso")]));
        byte[] signedMeta = Saml2MetadataVerifier.SignEntityDescriptor(
            Saml2MetadataWriter.WriteEntityDescriptor(entity),
            XmlSigningCredentials.FromCertificate(cert),
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlDigestAlgorithm.Sha384);
        Saml2VerifiedMetadata<Saml2EntityDescriptor> verifiedMeta = Saml2MetadataVerifier.VerifyEntityDescriptor(signedMeta, rsaTrust, verifyOpts);
        if (!string.Equals(verifiedMeta.Metadata.EntityId, "https://idp.example.invalid/metadata", StringComparison.Ordinal))
            throw new InvalidOperationException("SAML2 metadata AOT check failed.");

        // Assertion + EncryptedAssertion decrypt-then-verify
        var assertion = new Saml2Assertion(
            "_aot_a1",
            now,
            new Saml2Issuer("https://idp.example.invalid"),
            new Saml2Subject(
                new Saml2NameId("aot@example.invalid", Saml2Constants.NameIdFormatEmailAddress),
                [new Saml2SubjectConfirmation("urn:oasis:names:tc:SAML:2.0:cm:bearer", new Saml2SubjectConfirmationData(NotOnOrAfter: now.AddMinutes(5), Recipient: "https://sp.example.invalid/acs"))]),
            new Saml2Conditions(now.AddMinutes(-1), now.AddMinutes(5), [new Saml2AudienceRestriction(["https://sp.example.invalid"])]));
        byte[] signedAssertion = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(assertion),
            XmlSigningCredentials.FromCertificate(ecCert),
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlDigestAlgorithm.Sha384);
        byte[] enc = Saml2EncryptedAssertionProcessor.EncryptAssertion(
            signedAssertion,
            XmlEncryptionRecipient.FromCertificate(cert),
            new XmlEncryptionOptions { Profile = Saml2EncryptionProfiles.Aes256GcmRsaOaepStrictClassicalV1 });
        byte[] resp = Saml2EncryptedAssertionProcessor.WrapEncryptedAssertionInResponse(
            "_aot_r1", now, new Saml2Issuer("https://idp.example.invalid"),
            new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)), enc);
        Saml2VerifiedAssertion va = Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(
            resp,
            StaticRsaDecryptionKeyResolver.FromCertificate(cert),
            ecTrust,
            new XmlDecryptionOptions { Profile = Saml2EncryptionProfiles.Aes256GcmRsaOaepStrictClassicalV1 },
            new Saml2VerificationOptions
            {
                TimeProvider = clock,
                ExpectedAudience = "https://sp.example.invalid",
                ExpectedRecipient = "https://sp.example.invalid/acs",
                SignatureProfile = Saml2SignatureProfiles.StrictClassicalV1,
                ReplayCache = s_saml2ReplayCache,
            });
        if (!string.Equals(va.Assertion.Subject?.NameId?.Value, "aot@example.invalid", StringComparison.Ordinal))
            throw new InvalidOperationException("SAML2 EncryptedAssertion AOT check failed.");

        // HTTP-Redirect DEFLATE + detached ECDSA-P384 signature
        byte[] authnReq = Saml2ProtocolSerializer.WriteAuthnRequest(new Saml2AuthnRequest("_aot_ar1", now, new Saml2Issuer("https://sp.example.invalid")));
        string qs = Saml2HttpRedirectBinding.EncodeRequest(authnReq, "aot-state", XmlSigningCredentials.FromCertificate(ecCert), XmlSignatureAlgorithm.EcdsaSha384);
        Saml2HttpRedirectMessage redir = Saml2HttpRedirectBinding.DecodeAndVerify(qs, ecTrust);
        if (!redir.XmlPayloadUtf8.AsSpan().SequenceEqual(authnReq))
            throw new InvalidOperationException("SAML2 HTTP-Redirect AOT check failed.");
    }

    private sealed class FixedGateClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
