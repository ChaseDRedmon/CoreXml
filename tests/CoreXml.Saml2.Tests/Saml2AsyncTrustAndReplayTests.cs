using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Saml2.Tests;

public sealed class Saml2AsyncTrustAndReplayTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private static Saml2Assertion CreateAssertion(string id) =>
        new(
            Id: id,
            IssueInstant: BaseTime,
            Issuer: new Saml2Issuer("https://idp.example.invalid"),
            Subject: new Saml2Subject(
                new Saml2NameId("alice@example.invalid", Saml2Constants.NameIdFormatEmailAddress),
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

    [Test]
    public async Task VerifyAssertionAsync_YieldingTrustAndReplay_AcceptedThenReplayedThenUnavailable()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert("CN=idp-async.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new YieldingTrustPolicy([cert]);
        var replay = new YieldingReplayCache(new BoundedXmlReplayCache(maxEntries: 1));
        var opts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            ExpectedAudience = "https://sp.example.invalid",
            ExpectedRecipient = "https://sp.example.invalid/acs",
            ReplayCache = replay,
        };

        byte[] a1 = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(CreateAssertion("_async_a1")),
            XmlSigningCredentials.FromCertificate(cert));
        byte[] a2 = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(CreateAssertion("_async_a2")),
            XmlSigningCredentials.FromCertificate(cert));

        Saml2VerifiedAssertion accepted = await Saml2ProtocolVerifier.VerifyAssertionAsync(a1, trust, opts);
        accepted.Assertion.Id.ShouldBe("_async_a1");
        trust.ResolveCalls.ShouldBe(1);
        trust.EvaluateCalls.ShouldBe(1);
        replay.AsyncCalls.ShouldBe(1);

        Saml2Exception replayed = await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
            await Saml2ProtocolVerifier.VerifyAssertionAsync(a1, trust, opts));
        replayed.FailureKind.ShouldBe(Saml2FailureKind.ReplayDetected);
        replayed.FailureCode.ShouldBe("CXML_SAML2_REPLAY_DETECTED");
        replay.AsyncCalls.ShouldBe(2);

        Saml2Exception unavailable = await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
            await Saml2ProtocolVerifier.VerifyAssertionAsync(a2, trust, opts));
        unavailable.FailureKind.ShouldBe(Saml2FailureKind.LimitExceeded);
        unavailable.FailureCode.ShouldBe("CXML_SAML2_REPLAY_CACHE_UNAVAILABLE");
        replay.AsyncCalls.ShouldBe(3);

        // Untrusted signer must fail before touching replay cache.
        var denyTrust = new YieldingTrustPolicy([cert], forceUntrustedCode: "CXML_TRUST_DENIED");
        Saml2Exception denied = await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
            await Saml2ProtocolVerifier.VerifyAssertionAsync(a2, denyTrust, opts));
        denied.FailureKind.ShouldBe(Saml2FailureKind.UntrustedSigner);
        replay.AsyncCalls.ShouldBe(3);
    }

    [Test]
    public async Task VerifyResponseAsync_YieldingTrustAndReplay_AcceptedThenReplayedThenUnavailable()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert("CN=idp-resp-async.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new YieldingTrustPolicy([cert]);
        var replay = new YieldingReplayCache(new BoundedXmlReplayCache(maxEntries: 1));
        var opts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            ExpectedAudience = "https://sp.example.invalid",
            ExpectedRecipient = "https://sp.example.invalid/acs",
            ReplayCache = replay,
        };

        byte[] r1 = Saml2ProtocolVerifier.SignResponse(
            Saml2ProtocolSerializer.WriteResponse(new Saml2Response(
                Id: "_resp_a1",
                IssueInstant: BaseTime,
                Status: new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
                Issuer: new Saml2Issuer("https://idp.example.invalid"),
                Assertions: [CreateAssertion("_resp_assert_1")])),
            XmlSigningCredentials.FromCertificate(cert));
        byte[] r2 = Saml2ProtocolVerifier.SignResponseAssertion(
            Saml2ProtocolSerializer.WriteResponse(new Saml2Response(
                Id: "_resp_a2",
                IssueInstant: BaseTime,
                Status: new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
                Issuer: new Saml2Issuer("https://idp.example.invalid"),
                Assertions: [CreateAssertion("_resp_assert_2")])),
            XmlSigningCredentials.FromCertificate(cert));

        Saml2VerifiedResponse verified = await Saml2ProtocolVerifier.VerifyResponseAsync(r1, trust, opts);
        verified.IsResponseSigned.ShouldBeTrue();
        verified.Assertion.Id.ShouldBe("_resp_assert_1");
        trust.ResolveCalls.ShouldBe(1);
        trust.EvaluateCalls.ShouldBe(1);
        replay.AsyncCalls.ShouldBe(1);

        Saml2Exception replayed = await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
            await Saml2ProtocolVerifier.VerifyResponseAsync(r1, trust, opts));
        replayed.FailureKind.ShouldBe(Saml2FailureKind.ReplayDetected);
        replay.AsyncCalls.ShouldBe(2);

        Saml2Exception unavailable = await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
            await Saml2ProtocolVerifier.VerifyResponseAsync(r2, trust, opts));
        unavailable.FailureKind.ShouldBe(Saml2FailureKind.LimitExceeded);
        unavailable.FailureCode.ShouldBe("CXML_SAML2_REPLAY_CACHE_UNAVAILABLE");
        replay.AsyncCalls.ShouldBe(3);
    }

    [Test]
    public async Task VerifyLogoutRequestAndResponseAsync_YieldingAndPinnedAndSyncPolicies_SucceedAndCancel()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert("CN=idp-logout-async.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var asyncTrust = new YieldingTrustPolicy([cert]);
        var pinnedTrust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        var opts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            ReplayCache = new YieldingReplayCache(new BoundedXmlReplayCache(maxEntries: 8)),
        };

        byte[] logoutReq = Saml2ProtocolVerifier.SignLogoutRequest(
            Saml2ProtocolSerializer.WriteLogoutRequest(new Saml2LogoutRequest(
                Id: "_slo_req_1",
                IssueInstant: BaseTime,
                Issuer: new Saml2Issuer("https://sp.example.invalid"),
                NameId: new Saml2NameId("alice@example.invalid", Saml2Constants.NameIdFormatEmailAddress),
                SessionIndex: "_sess_1")),
            XmlSigningCredentials.FromCertificate(cert));
        byte[] logoutResp = Saml2ProtocolVerifier.SignLogoutResponse(
            Saml2ProtocolSerializer.WriteLogoutResponse(new Saml2LogoutResponse(
                Id: "_slo_resp_1",
                IssueInstant: BaseTime,
                Status: new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
                Issuer: new Saml2Issuer("https://idp.example.invalid"),
                InResponseTo: "_slo_req_1")),
            XmlSigningCredentials.FromCertificate(cert));

        (Saml2LogoutRequest req, XmlVerifiedSigner reqSigner) =
            await Saml2ProtocolVerifier.VerifyLogoutRequestAsync(logoutReq, asyncTrust, opts);
        req.Id.ShouldBe("_slo_req_1");
        reqSigner.ThumbprintSha256.ShouldNotBeNullOrWhiteSpace();
        asyncTrust.ResolveCalls.ShouldBe(1);
        asyncTrust.EvaluateCalls.ShouldBe(1);

        (Saml2LogoutResponse resp, XmlVerifiedSigner respSigner) =
            await Saml2ProtocolVerifier.VerifyLogoutResponseAsync(logoutResp, asyncTrust, opts);
        resp.Id.ShouldBe("_slo_resp_1");
        resp.InResponseTo.ShouldBe("_slo_req_1");
        respSigner.ThumbprintSha256.ShouldBe(reqSigner.ThumbprintSha256);
        asyncTrust.ResolveCalls.ShouldBe(2);
        asyncTrust.EvaluateCalls.ShouldBe(2);

        // PinnedCertificateTrustPolicy resolves unambiguously to the async overload.
        (Saml2LogoutRequest pinnedReq, _) = await Saml2ProtocolVerifier.VerifyLogoutRequestAsync(logoutReq, pinnedTrust, opts);
        pinnedReq.Id.ShouldBe("_slo_req_1");
        (Saml2LogoutResponse pinnedResp, _) = await Saml2ProtocolVerifier.VerifyLogoutResponseAsync(logoutResp, pinnedTrust, opts);
        pinnedResp.Id.ShouldBe("_slo_resp_1");

        // Cancellation propagates cleanly from async trust evaluation.
        using var cts = new CancellationTokenSource();
        var cancelTrust = new YieldingTrustPolicy([cert], onEvaluate: cts.Cancel);
        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await Saml2ProtocolVerifier.VerifyLogoutRequestAsync(logoutReq, cancelTrust, opts, cts.Token));
    }

    private sealed class YieldingTrustPolicy(
        IReadOnlyList<X509Certificate2> certs,
        string? forceUntrustedCode = null,
        Action? onEvaluate = null) : IAsyncXmlSignerTrustPolicy
    {
        private readonly PinnedCertificateTrustPolicy _inner = new(certs, enforceValidityWindow: false);

        public int ResolveCalls { get; private set; }
        public int EvaluateCalls { get; private set; }

        public async ValueTask<IReadOnlyList<X509Certificate2>> ResolveCandidateCertificatesAsync(
            XmlSignerHint untrustedHint,
            CancellationToken cancellationToken = default)
        {
            ResolveCalls++;
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return _inner.ResolveCandidateCertificates(untrustedHint);
        }

        public async ValueTask<XmlTrustDecision> EvaluateSignerAsync(
            XmlSignerEvaluationContext context,
            CancellationToken cancellationToken = default)
        {
            EvaluateCalls++;
            await Task.Yield();
            onEvaluate?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return forceUntrustedCode is not null
                ? XmlTrustDecision.Untrusted(forceUntrustedCode)
                : _inner.EvaluateSigner(context);
        }
    }

    private sealed class YieldingReplayCache(BoundedXmlReplayCache inner) : IXmlAsyncReplayCache
    {
        public int AsyncCalls { get; private set; }

        public async ValueTask<XmlReplayCheckOutcome> CheckAndRecordAsync(
            string replayKey,
            DateTimeOffset expiresAtUtc,
            DateTimeOffset nowUtc,
            CancellationToken cancellationToken = default)
        {
            AsyncCalls++;
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return inner.CheckAndRecord(replayKey, expiresAtUtc, nowUtc);
        }
    }
}
