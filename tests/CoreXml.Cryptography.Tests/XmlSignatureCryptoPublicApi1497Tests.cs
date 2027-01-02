using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

[TestFixture]
public sealed class XmlSignatureCryptoPublicApi1497Tests
{
    [Test]
    public void DigestHelpers_AllSupportedAlgorithms_MatchBclAndRejectUnknown()
    {
        ReadOnlySpan<byte> payload = "corexml-crypto-dispatch-1497"u8;

        XmlSignatureCrypto.GetHashAlgorithmName(XmlDigestAlgorithm.Sha256).ShouldBe(HashAlgorithmName.SHA256);
        XmlSignatureCrypto.GetHashAlgorithmName(XmlDigestAlgorithm.Sha384).ShouldBe(HashAlgorithmName.SHA384);
        XmlSignatureCrypto.GetHashAlgorithmName(XmlDigestAlgorithm.Sha512).ShouldBe(HashAlgorithmName.SHA512);

        XmlSignatureCrypto.GetDigestByteLength(XmlDigestAlgorithm.Sha256).ShouldBe(32);
        XmlSignatureCrypto.GetDigestByteLength(XmlDigestAlgorithm.Sha384).ShouldBe(48);
        XmlSignatureCrypto.GetDigestByteLength(XmlDigestAlgorithm.Sha512).ShouldBe(64);

        XmlSignatureCrypto.ComputeDigest(XmlDigestAlgorithm.Sha256, payload).ShouldBe(SHA256.HashData(payload));
        XmlSignatureCrypto.ComputeDigest(XmlDigestAlgorithm.Sha384, payload).ShouldBe(SHA384.HashData(payload));
        XmlSignatureCrypto.ComputeDigest(XmlDigestAlgorithm.Sha512, payload).ShouldBe(SHA512.HashData(payload));

        Span<byte> dest = new byte[64];
        XmlSignatureCrypto.TryComputeDigest(XmlDigestAlgorithm.Sha384, payload, dest, out int written).ShouldBeTrue();
        written.ShouldBe(48);
        dest[..written].ToArray().ShouldBe(SHA384.HashData(payload));

        XmlSignatureCrypto.TryComputeDigest(XmlDigestAlgorithm.Sha256, payload, dest[..16], out int tooSmall).ShouldBeFalse();
        tooSmall.ShouldBe(0);

        Should.Throw<XmlSecurityException>(() => XmlSignatureCrypto.GetHashAlgorithmName((XmlDigestAlgorithm)99));
        Should.Throw<XmlSecurityException>(() => XmlSignatureCrypto.GetDigestByteLength((XmlDigestAlgorithm)99));
        Should.Throw<XmlSecurityException>(() => XmlSignatureCrypto.ComputeDigest((XmlDigestAlgorithm)99, "a"u8));
    }

    [Test]
    public void SignatureAlgorithmMetadataHelpers_ClassifyAndValidateCorrectly()
    {
        XmlSignatureCrypto.IsRsaAlgorithm(XmlSignatureAlgorithm.RsaSha256).ShouldBeTrue();
        XmlSignatureCrypto.IsRsaAlgorithm(XmlSignatureAlgorithm.RsaPssSha512).ShouldBeTrue();
        XmlSignatureCrypto.IsRsaAlgorithm(XmlSignatureAlgorithm.EcdsaSha256).ShouldBeFalse();

        XmlSignatureCrypto.IsEcdsaAlgorithm(XmlSignatureAlgorithm.EcdsaSha256).ShouldBeTrue();
        XmlSignatureCrypto.IsEcdsaAlgorithm(XmlSignatureAlgorithm.EcdsaSha512).ShouldBeTrue();
        XmlSignatureCrypto.IsEcdsaAlgorithm(XmlSignatureAlgorithm.RsaSha256).ShouldBeFalse();

        XmlSignatureCrypto.GetRsaPadding(XmlSignatureAlgorithm.RsaSha384).ShouldBe(RSASignaturePadding.Pkcs1);
        XmlSignatureCrypto.GetRsaPadding(XmlSignatureAlgorithm.RsaPssSha384).ShouldBe(RSASignaturePadding.Pss);
        Should.Throw<XmlSecurityException>(() => XmlSignatureCrypto.GetRsaPadding(XmlSignatureAlgorithm.EcdsaSha256));

        XmlSignatureCrypto.GetHashAlgorithmName(XmlSignatureAlgorithm.RsaPssSha256).ShouldBe(HashAlgorithmName.SHA256);
        XmlSignatureCrypto.GetHashAlgorithmName(XmlSignatureAlgorithm.EcdsaSha384).ShouldBe(HashAlgorithmName.SHA384);
        XmlSignatureCrypto.GetHashAlgorithmName(XmlSignatureAlgorithm.RsaSha512).ShouldBe(HashAlgorithmName.SHA512);

        XmlSignatureCrypto.GetDigestAlgorithm(XmlSignatureAlgorithm.RsaSha256).ShouldBe(XmlDigestAlgorithm.Sha256);
        XmlSignatureCrypto.GetDigestAlgorithm(XmlSignatureAlgorithm.RsaPssSha384).ShouldBe(XmlDigestAlgorithm.Sha384);
        XmlSignatureCrypto.GetDigestAlgorithm(XmlSignatureAlgorithm.EcdsaSha512).ShouldBe(XmlDigestAlgorithm.Sha512);

        XmlSignatureCrypto.GetExpectedEcdsaSignatureByteLength(XmlSignatureAlgorithm.EcdsaSha256).ShouldBe(64);
        XmlSignatureCrypto.GetExpectedEcdsaSignatureByteLength(XmlSignatureAlgorithm.EcdsaSha384).ShouldBe(96);
        XmlSignatureCrypto.GetExpectedEcdsaSignatureByteLength(XmlSignatureAlgorithm.EcdsaSha512).ShouldBe(132);
        Should.Throw<XmlSecurityException>(() => XmlSignatureCrypto.GetExpectedEcdsaSignatureByteLength(XmlSignatureAlgorithm.RsaSha256));

        XmlSignatureCrypto.IsSignatureValueLengthValid(XmlSignatureAlgorithm.EcdsaSha256, 64).ShouldBeTrue();
        XmlSignatureCrypto.IsSignatureValueLengthValid(XmlSignatureAlgorithm.EcdsaSha256, 63).ShouldBeFalse();
        XmlSignatureCrypto.IsSignatureValueLengthValid(XmlSignatureAlgorithm.RsaSha256, 256, 2048).ShouldBeTrue();
        XmlSignatureCrypto.IsSignatureValueLengthValid(XmlSignatureAlgorithm.RsaSha256, 128, 2048).ShouldBeFalse();
        XmlSignatureCrypto.IsSignatureValueLengthValid(XmlSignatureAlgorithm.RsaSha256, 0, 1).ShouldBeFalse();
        XmlSignatureCrypto.IsSignatureValueLengthValid(XmlSignatureAlgorithm.RsaSha256, 1, 1).ShouldBeTrue();
        XmlSignatureCrypto.IsSignatureValueLengthValid(XmlSignatureAlgorithm.RsaSha256, 256, 2049).ShouldBeFalse();
        XmlSignatureCrypto.IsSignatureValueLengthValid(XmlSignatureAlgorithm.RsaSha256, 257, 2049).ShouldBeTrue();
    }

    [Test]
    public void SignDataAndVerifyData_RsaAndEcdsa_RoundTripAndRejectMismatches()
    {
        byte[] data = "detached-payload-1497"u8.ToArray();

        using RSA rsa = RSA.Create(2048);
        var rsaReq = new CertificateRequest("CN=CoreXml1497Rsa", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 rsaCert = rsaReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        XmlSigningCredentials rsaCreds = XmlSigningCredentials.FromCertificate(rsaCert);

        XmlSignatureCrypto.IsCertificateKeyCompatible(rsaCert, XmlSignatureAlgorithm.RsaSha256).ShouldBeTrue();
        XmlSignatureCrypto.IsCertificateKeyCompatible(rsaCert, XmlSignatureAlgorithm.RsaPssSha256).ShouldBeTrue();
        XmlSignatureCrypto.IsCertificateKeyCompatible(rsaCert, XmlSignatureAlgorithm.EcdsaSha256).ShouldBeFalse();

        foreach (XmlSignatureAlgorithm alg in new[] { XmlSignatureAlgorithm.RsaSha256, XmlSignatureAlgorithm.RsaPssSha256 })
        {
            byte[] sig = XmlSignatureCrypto.SignData(data, alg, rsaCreds);
            XmlSignatureCrypto.VerifyData(data, sig, alg, rsaCert).ShouldBeTrue();

            byte[] tampered = (byte[])sig.Clone();
            tampered[0] ^= 0xFF;
            XmlSignatureCrypto.VerifyData(data, tampered, alg, rsaCert).ShouldBeFalse();
        }

        using ECDsa ec256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa ec384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        XmlSignatureCrypto.IsEcdsaKeyMatchingAlgorithm(ec256, XmlSignatureAlgorithm.EcdsaSha256).ShouldBeTrue();
        XmlSignatureCrypto.IsEcdsaKeyMatchingAlgorithm(ec256, XmlSignatureAlgorithm.EcdsaSha384).ShouldBeFalse();
        XmlSignatureCrypto.IsEcdsaKeyMatchingAlgorithm(ec384, XmlSignatureAlgorithm.EcdsaSha384).ShouldBeTrue();

        var ecReq = new CertificateRequest("CN=CoreXml1497Ec", ec256, HashAlgorithmName.SHA256);
        using X509Certificate2 ecCert = ecReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        XmlSigningCredentials ecCreds = XmlSigningCredentials.FromCertificate(ecCert);

        XmlSignatureCrypto.IsCertificateKeyCompatible(ecCert, XmlSignatureAlgorithm.EcdsaSha256).ShouldBeTrue();
        XmlSignatureCrypto.IsCertificateKeyCompatible(ecCert, XmlSignatureAlgorithm.RsaSha256).ShouldBeFalse();

        byte[] ecSig = XmlSignatureCrypto.SignData(data, XmlSignatureAlgorithm.EcdsaSha256, ecCreds);
        ecSig.Length.ShouldBe(64);
        XmlSignatureCrypto.VerifyData(data, ecSig, XmlSignatureAlgorithm.EcdsaSha256, ecCert).ShouldBeTrue();
        XmlSignatureCrypto.VerifyData(data, ecSig, XmlSignatureAlgorithm.EcdsaSha384, ecCert).ShouldBeFalse();
        Should.Throw<XmlSecurityException>(() => XmlSignatureCrypto.SignData(data, XmlSignatureAlgorithm.EcdsaSha384, ecCreds));
    }
}
