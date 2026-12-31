using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Saml2.Tests;

public sealed class Saml2ReplayAndLifetimeTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private static Saml2Assertion CreateAssertion(
        string id,
        DateTimeOffset? notBefore = null,
        DateTimeOffset? notOnOrAfter = null,
        string audience = "https://sp.example.invalid") =>
        new(
            Id: id,
            IssueInstant: BaseTime,
            Issuer: new Saml2Issuer("https://idp.example.invalid"),
            Subject: new Saml2Subject(
                new Saml2NameId("alice@example.invalid", Saml2Constants.NameIdFormatEmailAddress),
                [new Saml2SubjectConfirmation(
                    Saml2Constants.SubjectConfirmationMethodBearer,
                    new Saml2SubjectConfirmationData(
                        NotBefore: notBefore,
                        NotOnOrAfter: notOnOrAfter ?? BaseTime.AddMinutes(5),
                        Recipient: "https://sp.example.invalid/acs"))]),
            Conditions: new Saml2Conditions(
                NotBefore: notBefore,
                NotOnOrAfter: notOnOrAfter ?? BaseTime.AddMinutes(5),
                AudienceRestrictions: [new Saml2AudienceRestriction([audience])]));

    [Test]
    public async Task DefaultVerificationOptions_RejectsReplayAcrossSyncAndAsyncEntryPoints()
    {
        using X509Certificate2 signCert = Saml2TestCerts.CreateRsaCert("CN=idp-r.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        using X509Certificate2 encCert = Saml2TestCerts.CreateRsaCert("CN=sp-r.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([signCert], enforceValidityWindow: false);
        var opts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            ExpectedAudience = "https://sp.example.invalid",
            ExpectedRecipient = "https://sp.example.invalid/acs",
        };
        opts.ReplayCache.ShouldNotBeNull();

        // 1. Standalone assertion replay
        byte[] signedAssertion = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(CreateAssertion("_a_replay_1", BaseTime.AddMinutes(-1), BaseTime.AddMinutes(5))),
            XmlSigningCredentials.FromCertificate(signCert));
        Saml2ProtocolVerifier.VerifyAssertion(signedAssertion, trust, opts).ShouldNotBeNull();
        Saml2Exception ex1 = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2ProtocolVerifier.VerifyAssertion(signedAssertion, trust, opts));
        ex1.FailureKind.ShouldBe(Saml2FailureKind.ReplayDetected);
        ex1.FailureCode.ShouldBe("CXML_SAML2_REPLAY_DETECTED");

        // 2. Response + HTTP-POST binding replay
        var resp = new Saml2Response(
            Id: "_resp_r1",
            IssueInstant: BaseTime,
            Status: new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
            Issuer: new Saml2Issuer("https://idp.example.invalid"),
            Assertions: [CreateAssertion("_a_replay_2", BaseTime.AddMinutes(-1), BaseTime.AddMinutes(5))]);
        byte[] signedResp = Saml2ProtocolVerifier.SignResponse(Saml2ProtocolSerializer.WriteResponse(resp), XmlSigningCredentials.FromCertificate(signCert));
        Saml2HttpPostPayload post = Saml2HttpPostBinding.EncodeResponse(signedResp);
        Saml2HttpPostBinding.DecodeAndVerifyResponse(post.Base64Message, trust, opts).ShouldNotBeNull();
        Saml2Exception ex2 = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2ProtocolVerifier.VerifyResponse(signedResp, trust, opts));
        ex2.FailureKind.ShouldBe(Saml2FailureKind.ReplayDetected);

        // 3. Encrypted assertion replay via async API
        byte[] signedEncSource = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(CreateAssertion("_a_replay_3", BaseTime.AddMinutes(-1), BaseTime.AddMinutes(5))),
            XmlSigningCredentials.FromCertificate(signCert));
        byte[] enc = Saml2EncryptedAssertionProcessor.EncryptAssertion(signedEncSource, XmlEncryptionRecipient.FromCertificate(encCert));
        byte[] wrapped = Saml2EncryptedAssertionProcessor.WrapEncryptedAssertionInResponse(
            "_er_r1", BaseTime, new Saml2Issuer("https://idp.example.invalid"),
            new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)), enc);

        (await Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertionAsync(
            wrapped, StaticRsaDecryptionKeyResolver.FromCertificate(encCert), trust, verificationOptions: opts)).ShouldNotBeNull();
        Saml2Exception ex3 = await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
            await Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertionAsync(
                wrapped, StaticRsaDecryptionKeyResolver.FromCertificate(encCert), trust, verificationOptions: opts));
        ex3.FailureKind.ShouldBe(Saml2FailureKind.ReplayDetected);
    }

    [Test]
    public async Task AsyncOnlyReplayCache_WorksNonBlocking_AndFailsClosedOnSaturationAndException()
    {
        using X509Certificate2 signCert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([signCert], enforceValidityWindow: false);
        var asyncOnly = new AsyncOnlyReplayCache(new BoundedXmlReplayCache(maxEntries: 1));
        var opts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            ExpectedAudience = "https://sp.example.invalid",
            ExpectedRecipient = "https://sp.example.invalid/acs",
            ReplayCache = asyncOnly,
        };

        byte[] wrongAud = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(CreateAssertion("_a_wrong_aud", BaseTime.AddMinutes(-1), BaseTime.AddMinutes(5), audience: "https://other.example")),
            XmlSigningCredentials.FromCertificate(signCert));
        byte[] a1 = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(CreateAssertion("_a_async_1", BaseTime.AddMinutes(-1), BaseTime.AddMinutes(5))),
            XmlSigningCredentials.FromCertificate(signCert));
        byte[] a2 = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(CreateAssertion("_a_async_2", BaseTime.AddMinutes(-1), BaseTime.AddMinutes(5))),
            XmlSigningCredentials.FromCertificate(signCert));

        // Audience mismatch MUST fail before burning a replay cache slot!
        Saml2Exception audEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
            await Saml2ProtocolVerifier.VerifyAssertionAsync(wrongAud, trust, opts));
        audEx.FailureCode.ShouldBe("CXML_SAML2_AUDIENCE_MISMATCH");
        asyncOnly.AsyncCalls.ShouldBe(0);

        // Sync verification refuses async-only caches instead of blocking.
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            Saml2ProtocolVerifier.VerifyAssertion(a1, trust, opts));

        // First async verify succeeds; second replays; third hits saturation -> LimitExceeded.
        (await Saml2ProtocolVerifier.VerifyAssertionAsync(a1, trust, opts)).ShouldNotBeNull();
        asyncOnly.AsyncCalls.ShouldBe(1);

        Saml2Exception replayEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
            await Saml2ProtocolVerifier.VerifyAssertionAsync(a1, trust, opts));
        replayEx.FailureKind.ShouldBe(Saml2FailureKind.ReplayDetected);

        Saml2Exception satEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
            await Saml2ProtocolVerifier.VerifyAssertionAsync(a2, trust, opts));
        satEx.FailureKind.ShouldBe(Saml2FailureKind.LimitExceeded);
        satEx.FailureCode.ShouldBe("CXML_SAML2_REPLAY_CACHE_UNAVAILABLE");

        // Throwing cache fails closed.
        var throwOpts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            ExpectedAudience = "https://sp.example.invalid",
            ExpectedRecipient = "https://sp.example.invalid/acs",
            ReplayCache = new ThrowingReplayCache(),
        };
        Saml2Exception errEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
            await Saml2ProtocolVerifier.VerifyAssertionAsync(a1, trust, throwOpts));
        errEx.FailureKind.ShouldBe(Saml2FailureKind.LimitExceeded);
        errEx.FailureCode.ShouldBe("CXML_SAML2_REPLAY_CACHE_UNAVAILABLE");
    }

    [Test]
    public void MaxAssertionLifetime_RejectsExcessiveWindows_AndValidatesConfiguration()
    {
        using X509Certificate2 signCert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([signCert], enforceValidityWindow: false);
        var opts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            MaxAssertionLifetime = TimeSpan.FromMinutes(30),
            ReplayCache = null,
        };

        // Explicit NotBefore..NotOnOrAfter exceeding 30m fails.
        byte[] tooLong = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(CreateAssertion("_long1", BaseTime.AddMinutes(-1), BaseTime.AddMinutes(45))),
            XmlSigningCredentials.FromCertificate(signCert));
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2ProtocolVerifier.VerifyAssertion(tooLong, trust, opts)).FailureCode.ShouldBe("CXML_SAML2_ASSERTION_LIFETIME_EXCEEDED");

        // Absent NotBefore falls back to IssueInstant..NotOnOrAfter and still enforces cap.
        byte[] tooLongNoNb = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(CreateAssertion("_long2", notBefore: null, notOnOrAfter: BaseTime.AddHours(2))),
            XmlSigningCredentials.FromCertificate(signCert));
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2ProtocolVerifier.VerifyAssertion(tooLongNoNb, trust, opts)).FailureCode.ShouldBe("CXML_SAML2_ASSERTION_LIFETIME_EXCEEDED");

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Saml2VerificationOptions { MaxAssertionLifetime = TimeSpan.Zero });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Saml2VerificationOptions { MaxAssertionLifetime = TimeSpan.FromHours(25) });
        Saml2VerificationOptions.Default.ReplayCache.ShouldBeNull();

        // Absent NotBefore with IssueInstant >= NotOnOrAfter fails closed instead of bypassing MaxAssertionLifetime.
        var invertedNoNb = new Saml2Assertion(
            Id: "_inv_no_nb",
            IssueInstant: BaseTime.AddMinutes(10),
            Issuer: new Saml2Issuer("https://idp.example.invalid"),
            Conditions: new Saml2Conditions(NotBefore: null, NotOnOrAfter: BaseTime.AddMinutes(5)));
        byte[] signedInverted = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(invertedNoNb),
            XmlSigningCredentials.FromCertificate(signCert));
        ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2ProtocolVerifier.VerifyAssertion(signedInverted, trust, opts)).FailureCode.ShouldBe("CXML_SAML2_INVALID_VALIDITY_WINDOW");
    }

    [Test]
    public async Task ReplayRetention_CoversFullMaxAssertionLifetimePlusDoubleClockSkew_AndAsyncResponseBinding()
    {
        using X509Certificate2 signCert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([signCert], enforceValidityWindow: false);
        var clock = new MutableTimeProvider(BaseTime);
        var sharedCache = new AsyncOnlyReplayCache(new BoundedXmlReplayCache(maxEntries: 8));
        var opts = new Saml2VerificationOptions
        {
            TimeProvider = clock,
            ClockSkew = TimeSpan.FromMinutes(15),
            MaxAssertionLifetime = TimeSpan.FromHours(1),
            ExpectedAudience = "https://sp.example.invalid",
            ExpectedRecipient = "https://sp.example.invalid/acs",
            ReplayCache = sharedCache,
        };

        // Valid at BaseTime (12:00) because NotBefore (12:14) <= 12:00 + 15m skew; still valid at 13:20 because 13:20 - 15m < 13:14.
        var futureAssertion = CreateAssertion("_skew_replay", BaseTime.AddMinutes(14), BaseTime.AddMinutes(74));
        var resp = new Saml2Response(
            Id: "_resp_skew",
            IssueInstant: BaseTime,
            Status: new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
            Issuer: new Saml2Issuer("https://idp.example.invalid"),
            Assertions: [futureAssertion]);
        byte[] signedResp = Saml2ProtocolVerifier.SignResponse(
            Saml2ProtocolSerializer.WriteResponse(resp),
            XmlSigningCredentials.FromCertificate(signCert));
        Saml2HttpPostPayload post = Saml2HttpPostBinding.EncodeResponse(signedResp);

        (await Saml2HttpPostBinding.DecodeAndVerifyResponseAsync(post.Base64Message, trust, opts)).ShouldNotBeNull();
        clock.Now = BaseTime.AddMinutes(80); // 13:20 — past (now + 1h + 15m = 13:15), still within (NotOnOrAfter + 15m = 13:29)

        Saml2Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<Saml2Exception>(async () =>
            await Saml2ProtocolVerifier.VerifyResponseAsync(signedResp, trust, opts));
        ex.FailureKind.ShouldBe(Saml2FailureKind.ReplayDetected);
        ex.FailureCode.ShouldBe("CXML_SAML2_REPLAY_DETECTED");
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AsyncOnlyReplayCache(BoundedXmlReplayCache inner) : IXmlAsyncReplayCache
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

    private sealed class ThrowingReplayCache : IXmlAsyncReplayCache
    {
        public ValueTask<XmlReplayCheckOutcome> CheckAndRecordAsync(
            string replayKey,
            DateTimeOffset expiresAtUtc,
            DateTimeOffset nowUtc,
            CancellationToken cancellationToken = default) =>
            throw new IOException("Simulated replay store failure.");
    }
}
