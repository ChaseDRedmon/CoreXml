using System.Security.Cryptography;
using CoreXml.Cryptography;
using CoreXml.Cryptography.Legacy;
using Xunit;

namespace CoreXml.Cryptography.Legacy.Tests;

public sealed class Low2LegacyCbcHygieneTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(31)]
    [InlineData(32)]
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
            Assert.Equal(plain, dest[..decLen]);

            // Wrong key lengths fail before encryption/decryption work.
            foreach (int badKeyLen in new[] { 0, 8, keyLen - 1, keyLen + 1 })
            {
                byte[] badKey = new byte[badKeyLen];
                XmlSecurityException encEx = Assert.Throws<XmlSecurityException>(() =>
                    XmlLegacyCbcEncryptionProvider.Default.Encrypt(plain, badKey, algUri));
                Assert.Equal(XmlSecurityFailureKind.InvalidInput, encEx.FailureKind);
                Assert.Equal("CXML_SEC_INVALID_KEY", encEx.FailureCode);

                XmlSecurityException decEx = Assert.Throws<XmlSecurityException>(() =>
                    XmlLegacyCbcEncryptionProvider.Default.Decrypt(ct, badKey, algUri, dest));
                Assert.Equal(XmlSecurityFailureKind.AuthenticationFailed, decEx.FailureKind);
                Assert.Equal("CXML_SEC_DECRYPTION_FAILED", decEx.FailureCode);
            }

            // Invalid IV / ciphertext lengths (< 32 bytes or non-multiple of 16) fail uniformly before key allocation.
            foreach (int badCipherLen in new[] { 0, 1, 15, 16, 17, 31, 33, 47 })
            {
                byte[] badCipher = new byte[badCipherLen];
                XmlSecurityException ex = Assert.Throws<XmlSecurityException>(() =>
                    XmlLegacyCbcEncryptionProvider.Default.Decrypt(badCipher, key, algUri, dest));
                Assert.Equal(XmlSecurityFailureKind.AuthenticationFailed, ex.FailureKind);
                Assert.Equal("CXML_SEC_DECRYPTION_FAILED", ex.FailureCode);
            }
        }
    }
}
