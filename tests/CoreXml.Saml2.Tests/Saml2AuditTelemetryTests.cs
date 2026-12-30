using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Saml2.Tests;

[NonParallelizable]
public sealed class Saml2AuditTelemetryTests
{
    private const string SentinelAssertionId = "_PHI_ASSERTION_ID_999887777";
    private const string IssuerUri = "https://idp.example.invalid";
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void Saml2Verification_EmitsNonPhiAuditEvents_WithExactReplayKeyCorrelation_AndSingleMeter()
    {
        using X509Certificate2 signCert = Saml2TestCerts.CreateRsaCert("CN=idp-audit.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        using X509Certificate2 wrongCert = Saml2TestCerts.CreateRsaCert("CN=wrong-audit.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([signCert], enforceValidityWindow: false);
        var recordingCache = new RecordingReplayCache();
        var events = new List<XmlSecurityAuditEvent>();

        var publishedSecurityMeters = new HashSet<Meter>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (inst, listener) =>
        {
            if (string.Equals(inst.Meter.Name, XmlSecurityTelemetry.MeterName, StringComparison.Ordinal))
            {
                publishedSecurityMeters.Add(inst.Meter);
                listener.EnableMeasurementEvents(inst);
            }
        };
        meterListener.Start();

        var opts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            ExpectedAudience = "https://sp.example.invalid",
            ExpectedRecipient = "https://sp.example.invalid/acs",
            ReplayCache = recordingCache,
            AuditCallback = events.Add,
        };

        var assertion = new Saml2Assertion(
            Id: SentinelAssertionId,
            IssueInstant: BaseTime,
            Issuer: new Saml2Issuer(IssuerUri),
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

        publishedSecurityMeters.Count.ShouldBe(1);

        events.Count.ShouldBe(3);
        events[0].Component.ShouldBe("saml2");
        events[0].Operation.ShouldBe("verify-assertion");
        events[0].Succeeded.ShouldBeTrue();
        events[0].Stage.ShouldBe("accepted");
        events[0].AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaSha256);
        events[0].SecurityTier.ShouldNotBeNull();

        string expectedKey = BoundedXmlReplayCache.ComputeHashedKey(IssuerUri, SentinelAssertionId);
        recordingCache.SeenKeys.Contains(expectedKey, StringComparer.Ordinal).ShouldBeTrue();
        events[0].ReplayKeyHashSha256.ShouldBe(expectedKey);
        events[0].ReplayKeyHashSha256.ShouldBe(recordingCache.SeenKeys[0]);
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

    [Test]
    public async Task EncryptedAssertionProcessor_EmitsDecryptTelemetryOnSuccessAndFailure_AndForwardsAuditCallback()
    {
        using X509Certificate2 signCert = Saml2TestCerts.CreateRsaCert("CN=idp-enc.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        using X509Certificate2 encCert = Saml2TestCerts.CreateRsaCert("CN=sp-enc.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        using RSA wrongRsa = RSA.Create(2048);

        var trust = new PinnedCertificateTrustPolicy([signCert], enforceValidityWindow: false);
        var assertion = new Saml2Assertion(
            Id: "_enc_audit_1",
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
            "_resp_enc_1",
            BaseTime,
            new Saml2Issuer(IssuerUri),
            new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
            encryptedAssertion);

        var activities = new List<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = src => string.Equals(src.Name, XmlSecurityTelemetry.ActivitySourceName, StringComparison.Ordinal),
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Add,
        };
        ActivitySource.AddActivityListener(activityListener);

        var events = new List<XmlSecurityAuditEvent>();
        var verifyOpts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            ExpectedAudience = "https://sp.example.invalid",
            ExpectedRecipient = "https://sp.example.invalid/acs",
            ReplayCache = null,
            AuditCallback = events.Add,
        };

        // Sync success: must emit saml2.decrypt-assertion (success), forwarded xmlenc.decrypt (success), and saml2.verify-assertion (success).
        Saml2VerifiedAssertion syncOk = Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(
            response,
            StaticRsaDecryptionKeyResolver.FromCertificate(encCert, "sp-key"),
            trust,
            verificationOptions: verifyOpts);
        syncOk.Assertion.Id.ShouldBe("_enc_audit_1");

        events.ShouldContain(e => e.Component == "saml2" && e.Operation == "decrypt-assertion" && e.Succeeded);
        events.ShouldContain(e => e.Component == "xmlenc" && e.Operation == "decrypt" && e.Succeeded);
        events.ShouldContain(e => e.Component == "saml2" && e.Operation == "verify-assertion" && e.Succeeded);
        activities.ShouldContain(a => a.OperationName == "saml2.decrypt-assertion" && a.Status == ActivityStatusCode.Ok);

        // Async failure with wrong decryption key: must emit both xmlenc.decrypt (failed) and saml2.decrypt-assertion (failed).
        events.Clear();
        activities.Clear();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
            await Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertionAsync(
                response,
                StaticRsaDecryptionKeyResolver.FromRsa(wrongRsa, "wrong"),
                trust,
                verificationOptions: verifyOpts));

        events.ShouldContain(e => e.Component == "xmlenc" && e.Operation == "decrypt" && !e.Succeeded);
        events.ShouldContain(e => e.Component == "saml2" && e.Operation == "decrypt-assertion" && !e.Succeeded);
        activities.ShouldContain(a => a.OperationName == "saml2.decrypt-assertion" && a.Status == ActivityStatusCode.Error);
    }

    private sealed class RecordingReplayCache : IXmlAsyncReplayCache
    {
        private readonly BoundedXmlReplayCache _inner = new();
        public List<string> SeenKeys { get; } = [];

        public bool TryCheckAndRecordSynchronously(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc, out XmlReplayCheckOutcome outcome)
        {
            SeenKeys.Add(replayKey);
            outcome = _inner.CheckAndRecord(replayKey, expiresAtUtc, nowUtc);
            return true;
        }

        public ValueTask<XmlReplayCheckOutcome> CheckAndRecordAsync(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
        {
            SeenKeys.Add(replayKey);
            return ValueTask.FromResult(_inner.CheckAndRecord(replayKey, expiresAtUtc, nowUtc));
        }
    }
}
