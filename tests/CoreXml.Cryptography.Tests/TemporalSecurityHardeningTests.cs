using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using Xunit;

namespace CoreXml.Cryptography.Tests;

public sealed class TemporalSecurityHardeningTests
{
    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static X509Certificate2 CreateCert(DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using RSA rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=max-validity.example.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        return req.CreateSelfSigned(notBefore, notAfter);
    }

    [Fact]
    public void PinnedCertificateTrustPolicy_Rfc5280_InclusiveBounds_And_ExtremeClock_NoOverflow()
    {
        DateTimeOffset notBefore = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset notAfterMax = new(9999, 12, 31, 23, 59, 59, TimeSpan.Zero);
        using X509Certificate2 cert = CreateCert(notBefore, notAfterMax);

        // Exact NotAfterUtc with zero skew MUST be accepted (RFC 5280 §4.1.2.5 inclusive).
        var atNotAfter = new PinnedCertificateTrustPolicy([cert], new FixedTimeProvider(new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero)), TimeSpan.Zero);
        Assert.True(atNotAfter.EvaluateSigner(cert, XmlSignatureAlgorithm.RsaSha256, 2048).IsTrusted);

        // Exact NotBeforeUtc with zero skew MUST be accepted.
        var atNotBefore = new PinnedCertificateTrustPolicy([cert], new FixedTimeProvider(new DateTimeOffset(cert.NotBefore.ToUniversalTime(), TimeSpan.Zero)), TimeSpan.Zero);
        Assert.True(atNotBefore.EvaluateSigner(cert, XmlSignatureAlgorithm.RsaSha256, 2048).IsTrusted);

        // 9999-12-31T23:59:59Z with 24h clock skew must NOT throw ArgumentOutOfRangeException.
        var atMaxWithSkew = new PinnedCertificateTrustPolicy([cert], new FixedTimeProvider(notAfterMax), TimeSpan.FromHours(24));
        Assert.True(atMaxWithSkew.EvaluateSigner(cert, XmlSignatureAlgorithm.RsaSha256, 2048).IsTrusted);

        // DateTimeOffset.MaxValue with 24h skew must NOT overflow and remains within skew of 9999-12-31T23:59:59Z.
        var atDtoMax = new PinnedCertificateTrustPolicy([cert], new FixedTimeProvider(DateTimeOffset.MaxValue), TimeSpan.FromHours(24));
        Assert.True(atDtoMax.EvaluateSigner(cert, XmlSignatureAlgorithm.RsaSha256, 2048).IsTrusted);

        // DateTimeOffset.MinValue with 24h skew must NOT overflow and returns NOT_YET_VALID.
        var atDtoMin = new PinnedCertificateTrustPolicy([cert], new FixedTimeProvider(DateTimeOffset.MinValue), TimeSpan.FromHours(24));
        XmlTrustDecision minDecision = atDtoMin.EvaluateSigner(cert, XmlSignatureAlgorithm.RsaSha256, 2048);
        Assert.False(minDecision.IsTrusted);
        Assert.Equal("CXML_TRUST_CERT_NOT_YET_VALID", minDecision.DiagnosticCode);

        // 1 second past NotAfterUtc with zero skew MUST be expired.
        DateTimeOffset finiteAfter = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        using X509Certificate2 finiteCert = CreateCert(notBefore, finiteAfter);
        var exactFinite = new PinnedCertificateTrustPolicy([finiteCert], new FixedTimeProvider(new DateTimeOffset(finiteCert.NotAfter.ToUniversalTime(), TimeSpan.Zero)), TimeSpan.Zero);
        Assert.True(exactFinite.EvaluateSigner(finiteCert, XmlSignatureAlgorithm.RsaSha256, 2048).IsTrusted);

        var pastFinite = new PinnedCertificateTrustPolicy([finiteCert], new FixedTimeProvider(new DateTimeOffset(finiteCert.NotAfter.ToUniversalTime(), TimeSpan.Zero).AddSeconds(1)), TimeSpan.Zero);
        XmlTrustDecision expDecision = pastFinite.EvaluateSigner(finiteCert, XmlSignatureAlgorithm.RsaSha256, 2048);
        Assert.False(expDecision.IsTrusted);
        Assert.Equal("CXML_TRUST_CERT_EXPIRED", expDecision.DiagnosticCode);
    }
}
