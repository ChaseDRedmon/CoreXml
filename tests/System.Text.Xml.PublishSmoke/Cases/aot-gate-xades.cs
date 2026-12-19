using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Cryptography.XAdES;

namespace SystemTextXml.PublishSmoke;

internal static class AotGateXades
{
    public static async Task VerifyXadesRoundTripsAsync()
    {
        DateTimeOffset now = new(2026, 12, 19, 4, 0, 0, TimeSpan.Zero);
        DateTimeOffset notBefore = now.AddDays(-10);
        DateTimeOffset notAfter = now.AddDays(365);

        using var rsa = RSA.Create(2048);
        using X509Certificate2 signerCert = CreateCert("CN=aot-xades-signer.example.invalid", rsa, notBefore, notAfter, tsa: false);
        using var tsaRsa = RSA.Create(2048);
        using X509Certificate2 tsaCert = CreateCert("CN=aot-xades-tsa.example.invalid", tsaRsa, notBefore, notAfter, tsa: true);
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 ecCert = CreateEcdsaCert("CN=aot-xades-ec.example.invalid", ecdsa, notBefore, notAfter);

        byte[] payload = "<Order xmlns=\"urn:example:aot\" Id=\"ord-1\"><Total>99.00</Total></Order>"u8.ToArray();
        var tsaClient = new AotOfflineTsa(XmlSigningCredentials.FromRsa(tsaRsa, tsaCert), now);
        var timeProvider = new FixedAotTimeProvider(now);
        var signerTrust = new PinnedCertificateTrustPolicy([signerCert], timeProvider, requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([tsaCert], timeProvider, requireDigitalSignatureKeyUsage: true);

        // RSA-SHA256 Enveloped B-T
        byte[] signedBt = await XadesSigner.SignAsync(
            payload,
            XmlSigningCredentials.FromRsa(rsa, signerCert),
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineT,
                Packaging = XadesPackaging.Enveloped,
                SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
                SigningTimeUtc = now,
                TimestampClient = tsaClient,
            });
        XadesVerificationResult resBt = XadesVerifier.Verify(
            signedBt,
            signerTrust,
            new XadesVerificationOptions
            {
                MinimumLevel = XadesLevel.BaselineT,
                ExpectedPackaging = XadesPackaging.Enveloped,
                TimestampTrustPolicy = tsaTrust,
                EvaluationTimeUtc = now,
            });
        if (!resBt.IsValid || resBt.VerifiedLevel != XadesLevel.BaselineT || !resBt.HasVerifiedSignatureTimestamp)
            throw new InvalidOperationException("AOT XAdES B-T verification failed.");

        // ECDSA-P256 Enveloping B-B
        byte[] signedEc = await XadesSigner.SignAsync(
            payload,
            XmlSigningCredentials.FromEcdsa(ecdsa, ecCert),
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineB,
                Packaging = XadesPackaging.Enveloping,
                SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha256,
                SigningTimeUtc = now,
            });
        var ecTrust = new PinnedCertificateTrustPolicy([ecCert], timeProvider, requireDigitalSignatureKeyUsage: true);
        XadesVerificationResult resEc = XadesVerifier.Verify(
            signedEc,
            ecTrust,
            new XadesVerificationOptions
            {
                MinimumLevel = XadesLevel.BaselineB,
                ExpectedPackaging = XadesPackaging.Enveloping,
                EvaluationTimeUtc = now,
            });
        if (!resEc.IsValid || resEc.SignatureAlgorithm != XmlSignatureAlgorithm.EcdsaSha256)
            throw new InvalidOperationException("AOT XAdES ECDSA B-B verification failed.");
    }

    private static X509Certificate2 CreateCert(string subject, RSA rsa, DateTimeOffset notBefore, DateTimeOffset notAfter, bool tsa)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        if (tsa)
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(XadesConstants.TimeStampingEkuOid)], critical: true));
        return req.CreateSelfSigned(notBefore, notAfter);
    }

    private static X509Certificate2 CreateEcdsaCert(string subject, ECDsa ecdsa, DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        var req = new CertificateRequest(subject, ecdsa, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        return req.CreateSelfSigned(notBefore, notAfter);
    }

    private sealed class AotOfflineTsa(XmlSigningCredentials creds, DateTimeOffset genTimeUtc) : IXadesTimestampClient
    {
        public ValueTask<ReadOnlyMemory<byte>> RequestTimestampAsync(XadesTimestampRequest request, CancellationToken cancellationToken = default)
        {
            byte[] token = XadesTimestampCodec.CreateSyntheticTimestampToken(
                request.MessageImprint.Span,
                request.DigestAlgorithm,
                creds,
                genTimeUtc,
                [1]);
            return ValueTask.FromResult<ReadOnlyMemory<byte>>(token);
        }
    }

    private sealed class FixedAotTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
