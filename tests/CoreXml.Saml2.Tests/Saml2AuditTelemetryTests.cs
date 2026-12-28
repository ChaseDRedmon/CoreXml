using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Saml2.Tests;

public sealed class Saml2AuditTelemetryTests
{
    private const string SentinelAssertionId = "_PHI_ASSERTION_ID_999887777";
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void Saml2Verification_EmitsNonPhiAuditEvents_ForSuccessInvalidSignatureAndReplay()
    {
        using X509Certificate2 signCert = Saml2TestCerts.CreateRsaCert("CN=idp-audit.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        using X509Certificate2 wrongCert = Saml2TestCerts.CreateRsaCert("CN=wrong-audit.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([signCert], enforceValidityWindow: false);
        var events = new List<XmlSecurityAuditEvent>();
        var opts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            ExpectedAudience = "https://sp.example.invalid",
            ExpectedRecipient = "https://sp.example.invalid/acs",
            AuditCallback = events.Add,
        };

        var assertion = new Saml2Assertion(
            Id: SentinelAssertionId,
            IssueInstant: BaseTime,
            Issuer: new Saml2Issuer("https://idp.example.invalid"),
            Subject: new Saml2Subject(
                new Saml2NameId("patient-phi@example.invalid", Saml2Constants.NameIdFormatEmailAddress),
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

        Saml2ProtocolVerifier.VerifyAssertion(signed, trust, opts).ShouldNotBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(signed, trust, opts))
            .FailureKind.ShouldBe(Saml2FailureKind.ReplayDetected);
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2ProtocolVerifier.VerifyAssertion(signed, new PinnedCertificateTrustPolicy([wrongCert], enforceValidityWindow: false), opts));

        events.Count.ShouldBe(3);
        events[0].Component.ShouldBe("saml2");
        events[0].Operation.ShouldBe("verify-assertion");
        events[0].Succeeded.ShouldBeTrue();
        events[0].Stage.ShouldBe("accepted");
        events[0].AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaSha256);
        events[0].SecurityTier.ShouldNotBeNull();
        events[0].ReplayKeyHashSha256.ShouldBe(BoundedXmlReplayCache.ComputeHashedKey("saml2:assertion", SentinelAssertionId));
        events[0].ReplayKeyHashSha256!.ShouldNotContain(SentinelAssertionId);

        events[1].Succeeded.ShouldBeFalse();
        events[1].Stage.ShouldBe("replay");
        events[1].FailureCode.ShouldBe("CXML_SAML2_REPLAY_DETECTED");

        events[2].Succeeded.ShouldBeFalse();
        events[2].Stage.ShouldBe("verify");
        events[2].FailureKind.ShouldBe(XmlSecurityFailureKind.UntrustedSigner);

        foreach (XmlSecurityAuditEvent ev in events)
        {
            (ev.FailureCode ?? string.Empty).ShouldNotContain(SentinelAssertionId);
            (ev.ReplayKeyHashSha256 ?? string.Empty).ShouldNotContain("patient-phi");
        }
    }
}
