using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SystemTextXml.Saml2.Tests;

internal static class Saml2TestCerts
{
    public static X509Certificate2 CreateRsaCert(string cn = "CN=idp.example.invalid", int keySize = 2048, DateTimeOffset? notBefore = null, DateTimeOffset? notAfter = null)
    {
        using var rsa = RSA.Create(keySize);
        var req = new CertificateRequest(cn, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: false));
        return req.CreateSelfSigned(
            notBefore ?? DateTimeOffset.UtcNow.AddMinutes(-10),
            notAfter ?? DateTimeOffset.UtcNow.AddYears(1));
    }

    public static X509Certificate2 CreateEcdsaCert(string cn = "CN=idp-ec.example.invalid", ECCurve? curve = null)
    {
        using var ecdsa = ECDsa.Create(curve ?? ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(cn, ecdsa, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: false));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddYears(1));
    }

    public static X509Certificate2 CreateEcdhCert(string cn = "CN=sp-ecdh.example.invalid", ECCurve? curve = null)
    {
        using var ecdh = ECDiffieHellman.Create(curve ?? ECCurve.NamedCurves.nistP256);
        // Generate self-signed cert carrying the ECDH public key by importing signing key on the same curve.
        ECParameters ecParams = ecdh.ExportParameters(includePrivateParameters: true);
        using var ecdsaSameKey = ECDsa.Create(ecParams);
        var ecReq = new CertificateRequest(cn, ecdsaSameKey, HashAlgorithmName.SHA256);
        ecReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyAgreement | X509KeyUsageFlags.DigitalSignature, critical: false));
        return ecReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddYears(1));
    }
}

internal sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => utcNow;
}
