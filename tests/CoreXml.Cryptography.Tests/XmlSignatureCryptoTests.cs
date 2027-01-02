using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

public sealed class XmlSignatureCryptoTests
{
    private static X509Certificate2 CreateSelfSignedEcdsa(ECDsa key, string subject, HashAlgorithmName hashAlg)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var req = new CertificateRequest(subject, key, hashAlg);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        return req.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
    }

    [TestCase(XmlSignatureAlgorithm.EcdsaSha256, XmlSecurityAlgorithmUris.EcdsaSha256, 64)]
    [TestCase(XmlSignatureAlgorithm.EcdsaSha384, XmlSecurityAlgorithmUris.EcdsaSha384, 96)]
    [TestCase(XmlSignatureAlgorithm.EcdsaSha512, XmlSecurityAlgorithmUris.EcdsaSha512, 132)]
    public void SignByUri_And_VerifyByUri_RoundTrip_AllNistCurves(
        XmlSignatureAlgorithm algorithm,
        string algorithmUri,
        int expectedSigLen)
    {
        ECCurve curve = algorithm switch
        {
            XmlSignatureAlgorithm.EcdsaSha256 => ECCurve.NamedCurves.nistP256,
            XmlSignatureAlgorithm.EcdsaSha384 => ECCurve.NamedCurves.nistP384,
            _ => ECCurve.NamedCurves.nistP521,
        };
        HashAlgorithmName hashAlg = XmlSignatureCrypto.GetHashAlgorithmName(algorithm);
        using ECDsa key = ECDsa.Create(curve);
        using X509Certificate2 cert = CreateSelfSignedEcdsa(key, $"CN=ecdsa-{algorithm}.invalid", hashAlg);
        ReadOnlySpan<byte> payload = "canonical-signed-info-ecdsa"u8;

        XmlSignatureProfile defaultProfile = XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1.WithKeyConstraints(XmlKeyConstraintPolicy.Default);
        XmlSigningCredentials creds = XmlSigningCredentials.FromEcdsa(key, cert);

        byte[] sigByUri = XmlSignatureCrypto.SignByUri(payload, algorithmUri, creds, defaultProfile, customProvider: null);
        sigByUri.Length.ShouldBe(expectedSigLen);
        XmlSignatureCrypto.VerifyByUri(payload, sigByUri, algorithmUri, cert, defaultProfile, customProvider: null).ShouldBeTrue();
        XmlSignatureCrypto.VerifyData(payload, sigByUri, algorithm, cert).ShouldBeTrue();

        byte[] sigData = XmlSignatureCrypto.SignData(payload, algorithm, creds, defaultProfile);
        sigData.Length.ShouldBe(expectedSigLen);
        XmlSignatureCrypto.VerifyData(payload, sigData, algorithm, cert).ShouldBeTrue();

        // Single-pass DER SPKI / EncodedParameters helpers match canonical NIST curve OIDs.
        string expectedOid = XmlSignatureCrypto.GetExpectedEcdsaCurveOid(algorithm);
        XmlSignatureCrypto.TryGetEcCurveOidFromCertificate(cert).ShouldBe(expectedOid);
        XmlSignatureCrypto.TryGetEcCurveOid(key).ShouldBe(expectedOid);
        XmlSignatureCrypto.IsEcdsaKeyMatchingAlgorithm(key, algorithm).ShouldBeTrue();
    }

    [Test]
    public void SignByUri_And_SignData_Enforce_KeyConstraints_And_ExceptionPrecedence()
    {
        byte[] payload = "canonical-signed-info"u8.ToArray();
        XmlSignatureProfile strictProfile = XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1.WithKeyConstraints(XmlKeyConstraintPolicy.StrictClassical);
        XmlSignatureProfile defaultProfile = XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1.WithKeyConstraints(XmlKeyConstraintPolicy.Default);

        // 1. RSA credential passed with ECDSA algorithm must preserve CXML_SEC_SIGNING_KEY_UNAVAILABLE precedence.
        using RSA rsaKey = RSA.Create(2048);
        XmlSigningCredentials rsaCreds = XmlSigningCredentials.FromRsa(rsaKey);
        XmlSecurityException rsaEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlSignatureCrypto.SignByUri(payload, XmlSecurityAlgorithmUris.EcdsaSha256, rsaCreds, strictProfile, customProvider: null));
        rsaEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);
        rsaEx.FailureCode.ShouldBe("CXML_SEC_SIGNING_KEY_UNAVAILABLE");

        // 2. P-256 under StrictClassical throws CXML_SEC_KEY_CURVE_MISMATCH for both SignByUri and SignData.
        using ECDsa p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        XmlSigningCredentials p256Creds = XmlSigningCredentials.FromEcdsa(p256);
        XmlSecurityException strictUriEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlSignatureCrypto.SignByUri(payload, XmlSecurityAlgorithmUris.EcdsaSha256, p256Creds, strictProfile, customProvider: null));
        strictUriEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);
        strictUriEx.FailureCode.ShouldBe("CXML_SEC_KEY_CURVE_MISMATCH");

        XmlSecurityException strictDataEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlSignatureCrypto.SignData(payload, XmlSignatureAlgorithm.EcdsaSha256, p256Creds, strictProfile));
        strictDataEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);
        strictDataEx.FailureCode.ShouldBe("CXML_SEC_KEY_CURVE_MISMATCH");

        // 3. Mismatched curve (P-384 key with EcdsaSha256) throws CXML_SEC_KEY_CURVE_MISMATCH.
        using ECDsa p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        XmlSigningCredentials p384Creds = XmlSigningCredentials.FromEcdsa(p384);
        XmlSecurityException mismatchEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlSignatureCrypto.SignByUri(payload, XmlSecurityAlgorithmUris.EcdsaSha256, p384Creds, defaultProfile, customProvider: null));
        mismatchEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);
        mismatchEx.FailureCode.ShouldBe("CXML_SEC_KEY_CURVE_MISMATCH");

        // 4. P-384 succeeds under StrictClassical.
        byte[] p384Sig = XmlSignatureCrypto.SignByUri(payload, XmlSecurityAlgorithmUris.EcdsaSha384, p384Creds, strictProfile, customProvider: null);
        p384Sig.Length.ShouldBe(96);

        // 5. Cross-curve IsEcdsaKeyMatchingAlgorithm rejects mismatched NIST curves.
        XmlSignatureCrypto.IsEcdsaKeyMatchingAlgorithm(p256, XmlSignatureAlgorithm.EcdsaSha384).ShouldBeFalse();
        XmlSignatureCrypto.IsEcdsaKeyMatchingAlgorithm(p384, XmlSignatureAlgorithm.EcdsaSha256).ShouldBeFalse();
    }

    [Test]
    public void IsEcdsaKeyMatchingAlgorithm_Rejects_NonNist_256Bit_Curve_When_Supported_By_Platform()
    {
        ECDsa? nonNist = null;
        try
        {
            nonNist = ECDsa.Create(ECCurve.CreateFromOid(new Oid("1.3.132.0.10"))); // secp256k1
        }
        catch (PlatformNotSupportedException)
        {
        }
        catch (CryptographicException)
        {
        }

        if (nonNist is null)
            return;

        using (nonNist)
        {
            nonNist.KeySize.ShouldBe(256);
            XmlSignatureCrypto.IsEcdsaKeyMatchingAlgorithm(nonNist, XmlSignatureAlgorithm.EcdsaSha256).ShouldBeFalse();
        }
    }
}
