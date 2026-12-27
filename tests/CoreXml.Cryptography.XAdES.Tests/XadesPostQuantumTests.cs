#pragma warning disable CXMLPQC001, SYSLIB5006 // Exercises experimental post-quantum XAdES profiles.

using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.XAdES.Tests;

public sealed class XadesPostQuantumTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

    [Test]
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
        cnsaResult.IsValid.ShouldBeTrue();
        cnsaResult.VerifiedLevel.ShouldBe(XadesLevel.BaselineB);

        XadesVerificationResult pqResult = XadesVerifier.Verify(signed, trust, XadesVerificationOptions.PostQuantum);
        pqResult.IsValid.ShouldBeTrue();
    }

    [Test]
    public async Task Xades_DefaultIsDeprecated_And_StrictClassicalRejectsRsa2048AndP256()
    {
        PropertyInfo defaultProp = typeof(XadesVerificationOptions).GetProperty(nameof(XadesVerificationOptions.Default), BindingFlags.Public | BindingFlags.Static)!;
        XmlAlgorithmLifecycleAttribute? attr = defaultProp.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>();
        attr.ShouldNotBeNull();
        attr!.Stage.ShouldBe(XmlCryptoLifecycleStage.Deprecated);
        attr.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
        attr.Replacement.ShouldBe(nameof(XadesVerificationOptions.StrictClassical));
        attr.TargetEvictionVersion.ShouldBe("2.0");

        XadesVerificationOptions.StrictClassical.MinimumRsaKeySizeBits.ShouldBe(3072);
        XadesVerificationOptions.StrictClassical.AllowedEcCurves.ShouldBe(XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves);

        byte[] doc = "<Document xmlns=\"urn:example:xades-sc\" Id=\"doc-sc\"><Body>hello</Body></Document>"u8.ToArray();

        using RSA rsa2048 = RSA.Create(2048);
        var r2048Req = new CertificateRequest("CN=xades-rsa2048", rsa2048, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        r2048Req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert2048 = r2048Req.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(30));

        byte[] signed2048 = await XadesSigner.SignAsync(
            doc,
            XmlSigningCredentials.FromRsa(rsa2048, cert2048),
            new XadesSigningOptions { SignatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha384, DigestAlgorithm = XmlDigestAlgorithm.Sha384 });
        var trust2048 = new PinnedCertificateTrustPolicy([cert2048], new FixedClock(BaseTime), requireDigitalSignatureKeyUsage: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(signed2048, trust2048, XadesVerificationOptions.StrictClassical));

        using ECDsa ec256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var e256Req = new CertificateRequest("CN=xades-p256", ec256, HashAlgorithmName.SHA256);
        e256Req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert256 = e256Req.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(30));

        byte[] signed256 = await XadesSigner.SignAsync(
            doc,
            XmlSigningCredentials.FromEcdsa(ec256, cert256),
            new XadesSigningOptions { SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha256, DigestAlgorithm = XmlDigestAlgorithm.Sha384 });
        var trust256 = new PinnedCertificateTrustPolicy([cert256], new FixedClock(BaseTime), requireDigitalSignatureKeyUsage: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(signed256, trust256, XadesVerificationOptions.StrictClassical));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
