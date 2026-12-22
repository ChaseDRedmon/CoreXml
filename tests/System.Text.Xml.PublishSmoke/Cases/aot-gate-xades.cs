using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Cryptography.XAdES;
using System.Text.Xml.Packaging.Asic;

namespace SystemTextXml.PublishSmoke;

internal static class AotGateXades
{
    public static async Task VerifyXadesRoundTripsAsync()
    {
        DateTimeOffset now = new(2026, 12, 19, 4, 0, 0, TimeSpan.Zero);
        DateTimeOffset notBefore = now.AddDays(-10);
        DateTimeOffset notAfter = now.AddDays(365);

        using var rsa = RSA.Create(3072);
        using X509Certificate2 signerCert = CreateCert("CN=aot-xades-signer.example.invalid", rsa, notBefore, notAfter, tsa: false);
        using var tsaRsa = RSA.Create(3072);
        using X509Certificate2 tsaCert = CreateCert("CN=aot-xades-tsa.example.invalid", tsaRsa, notBefore, notAfter, tsa: true);
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using X509Certificate2 ecCert = CreateEcdsaCert("CN=aot-xades-ec.example.invalid", ecdsa, notBefore, notAfter);

        byte[] payload = "<Order xmlns=\"urn:example:aot\" Id=\"ord-1\"><Total>99.00</Total></Order>"u8.ToArray();
        var tsaClient = new AotOfflineTsa(XmlSigningCredentials.FromRsa(tsaRsa, tsaCert), now);
        var timeProvider = new FixedAotTimeProvider(now);
        var signerTrust = new PinnedCertificateTrustPolicy([signerCert], timeProvider, requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([tsaCert], timeProvider, requireDigitalSignatureKeyUsage: true);

        // RSA-PSS-SHA384 Enveloped B-T
        byte[] signedBt = await XadesSigner.SignAsync(
            payload,
            XmlSigningCredentials.FromRsa(rsa, signerCert),
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineT,
                Packaging = XadesPackaging.Enveloped,
                SignatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha384,
                DigestAlgorithm = XmlDigestAlgorithm.Sha384,
                MinimumRsaKeySizeBits = 3072,
                AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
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
                MinimumRsaKeySizeBits = 3072,
                AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
            });
        if (!resBt.IsValid || resBt.VerifiedLevel != XadesLevel.BaselineT || !resBt.HasVerifiedSignatureTimestamp)
            throw new InvalidOperationException("AOT XAdES B-T verification failed.");

        // ECDSA-P384 Enveloping B-B
        byte[] signedEc = await XadesSigner.SignAsync(
            payload,
            XmlSigningCredentials.FromEcdsa(ecdsa, ecCert),
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineB,
                Packaging = XadesPackaging.Enveloping,
                SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha384,
                DigestAlgorithm = XmlDigestAlgorithm.Sha384,
                MinimumRsaKeySizeBits = 3072,
                AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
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
                MinimumRsaKeySizeBits = 3072,
                AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
            });
        if (!resEc.IsValid || resEc.SignatureAlgorithm != XmlSignatureAlgorithm.EcdsaSha384)
            throw new InvalidOperationException("AOT XAdES ECDSA B-B verification failed.");

        // ASiC-S (B-T) sign + verify round-trip under NativeAOT
        using (var asicSStream = new MemoryStream())
        {
            await AsicContainerWriter.CreateAndSignAsync(
                asicSStream,
                [new AsicEntryInput("order.xml", payload, "application/xml")],
                XmlSigningCredentials.FromRsa(rsa, signerCert),
                new AsicSigningOptions
                {
                    Kind = AsicContainerKind.AsicS,
                    XadesLevel = XadesLevel.BaselineT,
                    SignatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha384,
                    DigestAlgorithm = XmlDigestAlgorithm.Sha384,
                    SigningTimeUtc = now,
                    TimestampClient = tsaClient,
                },
                leaveOpen: true);
            asicSStream.Position = 0;
            using AsicContainerReader asicSReader = AsicContainerReader.Open(
                asicSStream,
                new AsicVerificationOptions
                {
                    ExpectedKind = AsicContainerKind.AsicS,
                    MinimumLevel = XadesLevel.BaselineT,
                    TimestampTrustPolicy = tsaTrust,
                    EvaluationTimeUtc = now,
                },
                leaveOpen: true);
            AsicVerificationResult asicSRes = asicSReader.Verify(signerTrust);
            if (asicSRes.Kind != AsicContainerKind.AsicS || asicSRes.Entries.Count != 1 || asicSRes.SignatureResults[0].VerifiedLevel != XadesLevel.BaselineT)
                throw new InvalidOperationException("AOT ASiC-S B-T verification failed.");
            if (!asicSReader.ReadVerifiedEntryBytes("order.xml").AsSpan().SequenceEqual(payload))
                throw new InvalidOperationException("AOT ASiC-S payload mismatch.");
        }

        // ASiC-E (ECDSA-P384 B-B, multi-entry with manifest bijection) sign + verify round-trip under NativeAOT
        using (var asicEStream = new MemoryStream())
        {
            byte[] binEntry = [0x01, 0x02, 0x03, 0x04, 0x55];
            await AsicContainerWriter.CreateAndSignAsync(
                asicEStream,
                [
                    new AsicEntryInput("order.xml", payload, "application/xml"),
                    new AsicEntryInput("data/blob.bin", binEntry, "application/octet-stream"),
                ],
                XmlSigningCredentials.FromEcdsa(ecdsa, ecCert),
                new AsicSigningOptions
                {
                    Kind = AsicContainerKind.AsicE,
                    XadesLevel = XadesLevel.BaselineB,
                    SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha384,
                    DigestAlgorithm = XmlDigestAlgorithm.Sha384,
                    SigningTimeUtc = now,
                },
                leaveOpen: true);
            asicEStream.Position = 0;
            using AsicContainerReader asicEReader = AsicContainerReader.Open(
                asicEStream,
                new AsicVerificationOptions
                {
                    ExpectedKind = AsicContainerKind.AsicE,
                    MinimumLevel = XadesLevel.BaselineB,
                    EvaluationTimeUtc = now,
                },
                leaveOpen: true);
            AsicVerificationResult asicERes = asicEReader.Verify(ecTrust);
            if (asicERes.Kind != AsicContainerKind.AsicE || !asicERes.ManifestPresent || asicERes.Entries.Count != 2)
                throw new InvalidOperationException("AOT ASiC-E B-B verification failed.");
            if (!asicEReader.ReadVerifiedEntryBytes("data/blob.bin").AsSpan().SequenceEqual(binEntry))
                throw new InvalidOperationException("AOT ASiC-E payload mismatch.");
        }

        Console.WriteLine("  OK System.Text.Xml.Cryptography.XAdES + System.Text.Xml.Packaging.Asic (ASiC-S B-T + ASiC-E ECDSA B-B)");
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
#pragma warning disable STX8100 // Offline AOT smoke harness uses synthetic TSA token
            byte[] token = XadesTimestampCodec.CreateSyntheticTimestampToken(
                request.MessageImprint.Span,
                request.DigestAlgorithm,
                creds,
                genTimeUtc,
                [1]);
#pragma warning restore STX8100
            return ValueTask.FromResult<ReadOnlyMemory<byte>>(token);
        }
    }

    private sealed class FixedAotTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
