#pragma warning disable CXMLPQC001, SYSLIB5006 // Exercises experimental post-quantum SAML 2.0 profiles.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Saml2.Tests;

public sealed class Saml2PostQuantumTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void Saml2_Cnsa20_Sign_Encrypt_Decrypt_Verify_And_Transition_RoundTrip()
    {
        if (!MLDsa.IsSupported || !MLKem.IsSupported)
            return;

        using MLDsa idpKey = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa87);
        var idpReq = new CertificateRequest(new X500DistinguishedName("CN=saml-pq-idp.example.invalid"), idpKey);
        idpReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 idpCert = idpReq.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(30));

        using MLKem spKem = MLKem.GenerateKey(MLKemAlgorithm.MLKem1024);
        var clock = new FixedClock(BaseTime);
        var assertion = new Saml2Assertion(
            "_pq_a1",
            BaseTime,
            new Saml2Issuer("https://idp-pq.example.invalid"),
            new Saml2Subject(new Saml2NameId("alice@example.invalid", Saml2Constants.NameIdFormatEmailAddress), []),
            new Saml2Conditions(BaseTime.AddMinutes(-1), BaseTime.AddMinutes(5), [new Saml2AudienceRestriction(["https://sp-pq.example.invalid"])]));

        byte[] assertionXml = Saml2ProtocolSerializer.WriteAssertion(assertion);
        byte[] signedAssertion = Saml2ProtocolVerifier.SignAssertion(
            assertionXml,
            XmlSigningCredentials.FromMlDsa(idpKey, idpCert),
            new XmlSigningOptions { Profile = Saml2SignatureProfiles.Cnsa20V1, DigestAlgorithm = XmlDigestAlgorithm.Sha384 });

        byte[] encryptedAssertion = Saml2EncryptedAssertionProcessor.EncryptAssertion(
            signedAssertion,
            XmlEncryptionRecipient.FromMlKem(spKem, "sp-kem-1"),
            new XmlEncryptionOptions { Profile = Saml2EncryptionProfiles.Cnsa20V1 });

        byte[] responseXml = Saml2EncryptedAssertionProcessor.WrapEncryptedAssertionInResponse(
            "_pq_r1",
            BaseTime,
            new Saml2Issuer("https://idp-pq.example.invalid"),
            new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
            encryptedAssertion);

        Saml2VerifiedAssertion verified = Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(
            responseXml,
            StaticKeyMaterialResolver.FromMlKem(spKem, "sp-kem-1"),
            new PinnedCertificateTrustPolicy([idpCert], timeProvider: clock),
            new XmlDecryptionOptions { Profile = Saml2EncryptionProfiles.Cnsa20V1 },
            new Saml2VerificationOptions
            {
                TimeProvider = clock,
                ExpectedAudience = "https://sp-pq.example.invalid",
                SignatureProfile = Saml2SignatureProfiles.Cnsa20V1,
            });
        (verified.Assertion.Subject?.NameId?.Value).ShouldBe("alice@example.invalid");

        // Transition profile accepts both ML-DSA-87 and strict classical ECDSA-P384
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var ecReq = new CertificateRequest("CN=saml-p384-idp.example.invalid", ecdsa, HashAlgorithmName.SHA384);
        using X509Certificate2 ecCert = ecReq.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(30));

        byte[] signedEc = Saml2ProtocolVerifier.SignAssertion(
            assertionXml,
            XmlSigningCredentials.FromCertificate(ecCert),
            new XmlSigningOptions
            {
                Profile = Saml2SignatureProfiles.TransitionPostQuantumStrictClassicalV1,
                SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha384,
                DigestAlgorithm = XmlDigestAlgorithm.Sha384,
            },
            limits: Saml2Limits.Default);

        var transitionVerify = new Saml2VerificationOptions
        {
            TimeProvider = clock,
            ExpectedAudience = "https://sp-pq.example.invalid",
            SignatureProfile = Saml2SignatureProfiles.TransitionPostQuantumStrictClassicalV1,
            ReplayCache = null,
        };
        Saml2VerifiedAssertion verPq = Saml2ProtocolVerifier.VerifyAssertion(signedAssertion, new PinnedCertificateTrustPolicy([idpCert], timeProvider: clock), transitionVerify);
        Saml2VerifiedAssertion verEc = Saml2ProtocolVerifier.VerifyAssertion(signedEc, new PinnedCertificateTrustPolicy([ecCert], timeProvider: clock), transitionVerify);
        (verPq.Assertion.Subject?.NameId?.Value).ShouldBe("alice@example.invalid");
        (verEc.Assertion.Subject?.NameId?.Value).ShouldBe("alice@example.invalid");
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
