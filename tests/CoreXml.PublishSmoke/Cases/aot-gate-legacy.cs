#pragma warning disable CXML9004 // Dedicated NativeAOT gate for quarantined legacy providers.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Cryptography.Legacy;

namespace CoreXml.PublishSmoke;

internal static class AotGateLegacy
{
    public static void VerifyLegacy()
    {
        DateTimeOffset now = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);
        var clock = new FixedLegacyClock(now);
        using var rsa = RSA.Create(3072);
        var req = new CertificateRequest("CN=aot-legacy.example.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        using X509Certificate2 cert = req.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));

        // 1. Carequality RSA-SHA1 + SHA-1 roundtrip (per-profile only)
        byte[] samlXml = "<saml:Assertion xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\" ID=\"_leg1\">legacy</saml:Assertion>"u8.ToArray();
        var samlTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion"), XmlIdAttributeRule.SamlId);
        byte[] signed = XmlEnvelopedSignature.Sign(
            samlXml,
            samlTarget,
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions { Profile = XmlLegacyProfiles.CarequalitySamlOutbound });
        using VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(
            signed,
            samlTarget,
            new PinnedCertificateTrustPolicy([cert], timeProvider: clock),
            new XmlVerificationOptions { Profile = XmlLegacyProfiles.CarequalitySamlInbound });
        if (ver.SecurityTier != XmlAlgorithmSecurityTier.LegacyCompat)
            throw new InvalidOperationException("Expected LegacyCompat security tier on RSA-SHA1 verification.");

        // 2. AES-256-CBC (ISO 10126) + RSA-1.5 roundtrip (explicit outer-signature policy guard for CXML9006)
        XmlLegacyEncryptionPolicy.EnsureOuterSignatureIfUnauthenticated(XmlLegacyAlgorithmUris.Aes256Cbc, hasVerifiedOuterSignature: true);
        byte[] docXml = "<Doc xmlns=\"urn:leg\"><Secret>legacy-aot</Secret></Doc>"u8.ToArray();
        var secretSel = XmlTargetSelector.ForElement(new XmlExpandedName("Secret", "urn:leg"), [new XmlExpandedName("Doc", "urn:leg")]);
        var encDataSel = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace), [new XmlExpandedName("Doc", "urn:leg")]);
        byte[] enc = XmlEncryption.Encrypt(
            docXml,
            secretSel,
            XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromCertificate(cert, "leg-rec"),
            new XmlEncryptionOptions { Profile = XmlLegacyProfiles.LegacyAes256CbcRsa15Encryption });
        using DecryptedXmlResult dec = XmlEncryption.Decrypt(
            enc,
            encDataSel,
            StaticKeyMaterialResolver.FromCertificate(cert, "leg-rec"),
            new XmlDecryptionOptions { Profile = XmlLegacyProfiles.LegacyAes256CbcRsa15Encryption });
        byte[] decryptedBytes = dec.ToDecryptedUtf8Bytes();
        try
        {
            if (dec.SecurityTier != XmlAlgorithmSecurityTier.LegacyCompat ||
                !Encoding.UTF8.GetString(decryptedBytes).Contains("legacy-aot", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Legacy AES-256-CBC + RSA-1.5 NativeAOT roundtrip failed.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decryptedBytes);
        }
    }

    private sealed class FixedLegacyClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
