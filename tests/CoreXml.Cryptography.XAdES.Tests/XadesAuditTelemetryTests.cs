using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.XAdES.Tests;

public sealed class XadesAuditTelemetryTests : IDisposable
{
    private const string SentinelPhi = "PHI-XADES-999-88-7777";
    private readonly SyntheticPki _pki = new();

    public void Dispose() => _pki.Dispose();

    [Test]
    public async Task XadesVerifier_EmitsPrivacySafeAuditEvents_OnValidAndTamperedSignatures()
    {
        byte[] doc = Encoding.UTF8.GetBytes($"<Document xmlns=\"urn:example:doc\" Id=\"doc-1\"><Patient>{SentinelPhi}</Patient></Document>");
        byte[] signed = await XadesSigner.SignAsync(
            doc,
            XmlSigningCredentials.FromCertificate(_pki.SignerRsaCert),
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineB,
                Packaging = XadesPackaging.Enveloped,
                SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
                DigestAlgorithm = XmlDigestAlgorithm.Sha256,
                SigningTimeUtc = _pki.BaseTimeUtc,
            });

        var events = new List<XmlSecurityAuditEvent>();
        var trust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var opts = new XadesVerificationOptions
        {
            MinimumLevel = XadesLevel.BaselineB,
            ExpectedPackaging = XadesPackaging.Enveloped,
            EvaluationTimeUtc = _pki.BaseTimeUtc,
            AuditCallback = events.Add,
        };

        XadesVerifier.Verify(signed, trust, opts).IsValid.ShouldBeTrue();

        byte[] tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(signed).Replace(SentinelPhi, "TAMPERED", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(tampered, trust, opts));

        events.Count.ShouldBe(2);
        events[0].Component.ShouldBe("xades");
        events[0].Operation.ShouldBe("verify");
        events[0].Succeeded.ShouldBeTrue();
        events[0].Stage.ShouldBe("accepted");
        events[0].AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaSha256);
        events[0].SecurityTier.ShouldNotBeNull();
        events[0].SignerThumbprintSha256.ShouldNotBeNullOrWhiteSpace();

        events[1].Succeeded.ShouldBeFalse();
        events[1].Stage.ShouldBe("verify");
        events[1].FailureCode.ShouldNotBeNullOrWhiteSpace();
        events[1].FailureCode!.ShouldNotContain(SentinelPhi);
    }
}
