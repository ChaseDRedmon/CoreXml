#pragma warning disable STXPQC001, SYSLIB5006 // Exercises experimental post-quantum XAdES profiles.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Cryptography.XAdES;
using Xunit;

namespace SystemTextXml.Cryptography.XAdES.Tests;

public sealed class XadesPostQuantumTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Xades_Cnsa20_And_PostQuantum_Enveloped_RoundTrip()
    {
        if (!MLDsa.IsSupported)
            return;

        using MLDsa signerKey = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa87);
        var req = new CertificateRequest(new X500DistinguishedName("CN=xades-pq.example.invalid"), signerKey);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 signerCert = req.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(30));

        byte[] doc = "<Document xmlns=\"urn:example:xades-pq\" Id=\"doc-pq\"><Body>hello-pq</Body></Document>"u8.ToArray();
        XadesSigningOptions signOpts = XadesSigningOptions.CreateCnsa20();
        byte[] signed = await XadesSigner.SignAsync(doc, XmlSigningCredentials.FromMlDsa(signerKey, signerCert), signOpts);

        var trust = new PinnedCertificateTrustPolicy([signerCert], new FixedClock(BaseTime), requireDigitalSignatureKeyUsage: true);
        XadesVerificationResult cnsaResult = XadesVerifier.Verify(signed, trust, XadesVerificationOptions.Cnsa20);
        Assert.True(cnsaResult.IsValid);
        Assert.Equal(XadesLevel.BaselineB, cnsaResult.VerifiedLevel);

        XadesVerificationResult pqResult = XadesVerifier.Verify(signed, trust, XadesVerificationOptions.PostQuantum);
        Assert.True(pqResult.IsValid);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
