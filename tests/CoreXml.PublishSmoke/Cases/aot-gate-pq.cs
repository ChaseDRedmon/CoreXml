#pragma warning disable CXMLPQC001, SYSLIB5006 // NativeAOT gate for experimental post-quantum XMLDSig and XML Encryption.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;

namespace CoreXml.PublishSmoke;

internal static class AotGatePq
{
    public static void VerifyPostQuantum()
    {
        if (!XmlCryptoProviderCapabilities.IsMlDsaSupported || !XmlCryptoProviderCapabilities.IsMlKemSupported)
        {
            Console.WriteLine("SKIP pq-aot (MLDsa/MLKem unsupported on host)");
            return;
        }

        DateTimeOffset now = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);
        var clock = new FixedPqClock(now);
        byte[] xml = "<Doc xmlns=\"urn:aot-pq\" Id=\"p1\"><Secret>quantum-aot</Secret></Doc>"u8.ToArray();
        var docSel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:aot-pq"), XmlIdAttributeRule.Id);
        var secretSel = XmlTargetSelector.ForElement(new XmlExpandedName("Secret", "urn:aot-pq"), [new XmlExpandedName("Doc", "urn:aot-pq")]);
        var encDataSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace), [new XmlExpandedName("Doc", "urn:aot-pq")]);

        // ML-DSA-65 + ML-KEM-768 (PostQuantumV1)
        VerifyPair(MLDsaAlgorithm.MLDsa65, MLKemAlgorithm.MLKem768, XmlSignatureProfile.PostQuantumV1, XmlEncryptionProfile.PostQuantumV1, xml, docSel, secretSel, encDataSel, clock, now);
        // ML-DSA-87 + ML-KEM-1024 (Cnsa20V1)
        VerifyPair(MLDsaAlgorithm.MLDsa87, MLKemAlgorithm.MLKem1024, XmlSignatureProfile.Cnsa20V1, XmlEncryptionProfile.Cnsa20V1, xml, docSel, secretSel, encDataSel, clock, now);
    }

    private static void VerifyPair(
        MLDsaAlgorithm dsaAlg,
        MLKemAlgorithm kemAlg,
        XmlSignatureProfile sigProfile,
        XmlEncryptionProfile encProfile,
        byte[] xml,
        XmlTargetSelector docSel,
        XmlTargetSelector secretSel,
        XmlTargetSelector encDataSel,
        TimeProvider clock,
        DateTimeOffset now)
    {
        using MLDsa dsaKey = MLDsa.GenerateKey(dsaAlg);
        var req = new CertificateRequest(new X500DistinguishedName("CN=aot-pq.example.invalid"), dsaKey);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert = req.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));

        byte[] signed = XmlEnvelopedSignature.Sign(
            xml,
            docSel,
            XmlSigningCredentials.FromMlDsa(dsaKey, cert),
            new XmlSigningOptions { Profile = sigProfile, DigestAlgorithm = XmlDigestAlgorithm.Sha384 });
        using VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(
            signed,
            docSel,
            new PinnedCertificateTrustPolicy([cert], timeProvider: clock),
            new XmlVerificationOptions { Profile = sigProfile });
        if (ver.SecurityTier != XmlAlgorithmSecurityTier.PostQuantum)
            throw new InvalidOperationException("Expected PostQuantum security tier from ML-DSA verification.");

        using MLKem kemKey = MLKem.GenerateKey(kemAlg);
        byte[] enc = XmlEncryption.Encrypt(
            xml,
            secretSel,
            XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromMlKem(kemKey, "aot-kem"),
            new XmlEncryptionOptions { Profile = encProfile });
        using DecryptedXmlResult dec = XmlEncryption.Decrypt(
            enc,
            encDataSel,
            StaticKeyMaterialResolver.FromMlKem(kemKey, "aot-kem"),
            new XmlDecryptionOptions { Profile = encProfile });
        byte[] decryptedBytes = dec.ToDecryptedUtf8Bytes();
        try
        {
            if (dec.SecurityTier != XmlAlgorithmSecurityTier.PostQuantum ||
                !Encoding.UTF8.GetString(decryptedBytes).Contains("quantum-aot", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("ML-KEM NativeAOT roundtrip failed.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decryptedBytes);
        }
    }

    private sealed class FixedPqClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
