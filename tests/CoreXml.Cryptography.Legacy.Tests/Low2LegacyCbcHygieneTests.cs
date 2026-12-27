using System.Security.Cryptography;
using CoreXml.Cryptography;
using CoreXml.Cryptography.Legacy;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Legacy.Tests;

public sealed class Low2LegacyCbcHygieneTests
{
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(15)]
    [TestCase(16)]
    [TestCase(17)]
    [TestCase(31)]
    [TestCase(32)]
    public void LegacyCbc_PreconditionFailurePaths_AndBlockBoundaryRoundTrips(int plaintextLength)
    {
        byte[] plain = new byte[plaintextLength];
        RandomNumberGenerator.Fill(plain);

        foreach ((string algUri, int keyLen) in new[]
        {
            (XmlLegacyAlgorithmUris.Aes128Cbc, 16),
            (XmlLegacyAlgorithmUris.Aes256Cbc, 32),
        })
        {
            byte[] key = RandomNumberGenerator.GetBytes(keyLen);
            byte[] ct = XmlLegacyCbcEncryptionProvider.Default.Encrypt(plain, key, algUri);
            byte[] dest = new byte[ct.Length];
            int decLen = XmlLegacyCbcEncryptionProvider.Default.Decrypt(ct, key, algUri, dest);
            dest[..decLen].ShouldBe(plain);

            // Wrong key lengths fail before encryption/decryption work.
            foreach (int badKeyLen in new[] { 0, 8, keyLen - 1, keyLen + 1 })
            {
                byte[] badKey = new byte[badKeyLen];
                XmlSecurityException encEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                    XmlLegacyCbcEncryptionProvider.Default.Encrypt(plain, badKey, algUri));
                encEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
                encEx.FailureCode.ShouldBe("CXML_SEC_INVALID_KEY");

                XmlSecurityException decEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                    XmlLegacyCbcEncryptionProvider.Default.Decrypt(ct, badKey, algUri, dest));
                decEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
                decEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
            }

            // Invalid IV / ciphertext lengths (< 32 bytes or non-multiple of 16) fail uniformly before key allocation.
            foreach (int badCipherLen in new[] { 0, 1, 15, 16, 17, 31, 33, 47 })
            {
                byte[] badCipher = new byte[badCipherLen];
                XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                    XmlLegacyCbcEncryptionProvider.Default.Decrypt(badCipher, key, algUri, dest));
                ex.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
                ex.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
            }
        }
    }
}
