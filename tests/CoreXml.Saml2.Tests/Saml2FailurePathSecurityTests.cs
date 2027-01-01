using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Saml2.Tests;

public sealed class Saml2FailurePathSecurityTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 31, 18, 0, 0, TimeSpan.Zero);
    private const string IssuerUri = "https://idp.example.invalid";

    [Test]
    [TestCase(false)]
    [TestCase(true)]
    public async Task EncryptedAssertionProcessor_ThrowingAuditCallback_DoesNotDoubleEmitFailure(bool throwSamlException)
    {
        using X509Certificate2 signCert = Saml2TestCerts.CreateRsaCert("CN=idp-fp.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        using X509Certificate2 encCert = Saml2TestCerts.CreateRsaCert("CN=sp-fp.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));

        var trust = new PinnedCertificateTrustPolicy([signCert], enforceValidityWindow: false);
        var assertion = new Saml2Assertion(
            Id: "_enc_fp_1",
            IssueInstant: BaseTime,
            Issuer: new Saml2Issuer(IssuerUri),
            Subject: new Saml2Subject(
                new Saml2NameId("user@example.invalid", Saml2Constants.NameIdFormatEmailAddress),
                [new Saml2SubjectConfirmation(
                    Saml2Constants.SubjectConfirmationMethodBearer,
                    new Saml2SubjectConfirmationData(
                        NotBefore: BaseTime.AddMinutes(-1),
                        NotOnOrAfter: BaseTime.AddMinutes(5),
                        Recipient: "https://sp.example.invalid/acs"))]),
            Conditions: new Saml2Conditions(
                NotBefore: BaseTime.AddMinutes(-1),
                NotOnOrAfter: BaseTime.AddMinutes(5),
                AudienceRestrictions: [new Saml2AudienceRestriction(["https://sp.example.invalid"])]));

        byte[] signed = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(assertion),
            XmlSigningCredentials.FromCertificate(signCert));
        byte[] encryptedAssertion = Saml2EncryptedAssertionProcessor.EncryptAssertion(
            signed,
            XmlEncryptionRecipient.FromCertificate(encCert, "sp-key"));
        byte[] response = Saml2EncryptedAssertionProcessor.WrapEncryptedAssertionInResponse(
            "_resp_fp_1",
            BaseTime,
            new Saml2Issuer(IssuerUri),
            new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
            encryptedAssertion);

        int samlDecryptEvents = 0;
        bool sawSucceeded = false;
        var verifyOpts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            ExpectedAudience = "https://sp.example.invalid",
            ExpectedRecipient = "https://sp.example.invalid/acs",
            ReplayCache = null,
            AuditCallback = ev =>
            {
                if (string.Equals(ev.Component, "saml2", StringComparison.Ordinal) && string.Equals(ev.Operation, "decrypt-assertion", StringComparison.Ordinal))
                {
                    samlDecryptEvents++;
                    sawSucceeded = ev.Succeeded;
                    throw throwSamlException
                        ? Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_AUDIT_THROW")
                        : new InvalidOperationException("audit sink boom");
                }
            },
        };

        // Sync
        if (throwSamlException)
            ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
                Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(
                    response,
                    StaticRsaDecryptionKeyResolver.FromCertificate(encCert, "sp-key"),
                    trust,
                    verificationOptions: verifyOpts));
        else
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
                Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(
                    response,
                    StaticRsaDecryptionKeyResolver.FromCertificate(encCert, "sp-key"),
                    trust,
                    verificationOptions: verifyOpts));
        samlDecryptEvents.ShouldBe(1);
        sawSucceeded.ShouldBeTrue();

        // Async
        samlDecryptEvents = 0;
        sawSucceeded = false;
        if (throwSamlException)
            await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
                await Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertionAsync(
                    response,
                    StaticRsaDecryptionKeyResolver.FromCertificate(encCert, "sp-key"),
                    trust,
                    verificationOptions: verifyOpts));
        else
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(async () =>
                await Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertionAsync(
                    response,
                    StaticRsaDecryptionKeyResolver.FromCertificate(encCert, "sp-key"),
                    trust,
                    verificationOptions: verifyOpts));
        samlDecryptEvents.ShouldBe(1);
        sawSucceeded.ShouldBeTrue();
    }

    [Test]
    public async Task HttpPostAndRedirectBindings_InvalidAndOversizedPayloads_FailClosedCleanly()
    {
        using X509Certificate2 signCert = Saml2TestCerts.CreateRsaCert("CN=idp-bind.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([signCert], enforceValidityWindow: false);

        // Oversized decoded XML in HTTP-POST binding
        string validB64 = Convert.ToBase64String("<samlp:Response xmlns:samlp=\"urn:oasis:names:tc:SAML:2.0:protocol\"/>"u8);
        var tinyLimits = new Saml2Limits { MaxPostBase64Bytes = 1024, MaxXmlBytes = 16 };
        Saml2Exception limitEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2HttpPostBinding.DecodeMessage(validB64, tinyLimits));
        limitEx.FailureCode.ShouldBe("CXML_SAML2_LIMIT_XML_BYTES");

        // Non-canonical Base64 padding
        Saml2Exception padEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2HttpRedirectBinding.DecodeStrictBase64("AB==", 64));
        padEx.FailureCode.ShouldBe("CXML_SAML2_INVALID_BASE64");

        // Failure paths through DecodeAndVerifyResponse / Async zero decoded buffer in finally
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2HttpPostBinding.DecodeAndVerifyResponse(validB64, trust));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
            await Saml2HttpPostBinding.DecodeAndVerifyResponseAsync(validB64, trust));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
