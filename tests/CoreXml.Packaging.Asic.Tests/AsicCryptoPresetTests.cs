#pragma warning disable CXMLPQC001, SYSLIB5006 // Exercises deprecated metadata and experimental PQ ASiC presets.

using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using CoreXml.Packaging.Asic;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Packaging.Asic.Tests;

public sealed class AsicCryptoPresetTests
{
    private static readonly byte[] SampleXml = "<invoice id=\"INV-PRESET\"><total>99.00</total></invoice>"u8.ToArray();

    [Test]
    public void OptionsMetadata_ReflectsDeprecationStrictClassicalAndPqPolicies()
    {
        PropertyInfo defaultProp = typeof(AsicVerificationOptions).GetProperty(nameof(AsicVerificationOptions.Default), BindingFlags.Public | BindingFlags.Static)!;
        XmlAlgorithmLifecycleAttribute? attr = defaultProp.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>();
        attr.ShouldNotBeNull();
        attr!.Stage.ShouldBe(XmlCryptoLifecycleStage.Deprecated);
        attr.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
        attr.Replacement.ShouldBe(nameof(AsicVerificationOptions.StrictClassical));
        attr.TargetEvictionVersion.ShouldBe("2.0");

        AsicSigningOptions strictSign = AsicSigningOptions.CreateStrictClassical();
        strictSign.MinimumRsaKeySizeBits.ShouldBe(3072);
        strictSign.AllowedEcCurves.ShouldBe(XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves);
        strictSign.DigestAlgorithm.ShouldBe(XmlDigestAlgorithm.Sha384);

        AsicVerificationOptions.StrictClassical.MinimumRsaKeySizeBits.ShouldBe(3072);
        AsicVerificationOptions.StrictClassical.AllowedEcCurves.ShouldBe(XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves);
        (AsicVerificationOptions.StrictClassical.AllowedDigestAlgorithms!).ShouldNotContain(XmlDigestAlgorithm.Sha256);

        AsicSigningOptions cnsaSign = AsicSigningOptions.CreateCnsa20();
        cnsaSign.SignatureAlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.MlDsa87);
        cnsaSign.MinimumRsaKeySizeBits.ShouldBe(3072);

        AsicVerificationOptions.Cnsa20.AllowedSignatureAlgorithmUris.ShouldBe([XmlSecurityAlgorithmUris.MlDsa87]);
        AsicVerificationOptions.PostQuantum.AllowedSignatureAlgorithmUris.ShouldBe([XmlSecurityAlgorithmUris.MlDsa65, XmlSecurityAlgorithmUris.MlDsa87]);
    }

    [Test]
    public async Task StrictClassical_RoundTripsRsa3072AndP384_AndRejectsRsa2048AndP256()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        AsicEntryInput[] entries = [new AsicEntryInput("invoice.xml", SampleXml, "application/xml")];

        using RSA rsa3072 = RSA.Create(3072);
        var rsa3072Req = new CertificateRequest("CN=asic-rsa3072", rsa3072, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        rsa3072Req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 rsa3072Cert = rsa3072Req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        using (var ms = new MemoryStream())
        {
            await AsicContainerWriter.CreateAndSignAsync(
                ms,
                entries,
                XmlSigningCredentials.FromRsa(rsa3072, rsa3072Cert),
                AsicSigningOptions.CreateStrictClassical(AsicContainerKind.AsicE, XadesLevel.BaselineB),
                leaveOpen: true);
            ms.Position = 0;
            AsicVerificationResult verified = AsicContainerReader.Verify(
                ms,
                new PinnedCertificateTrustPolicy([rsa3072Cert], enforceValidityWindow: false),
                AsicVerificationOptions.StrictClassical);
            verified.SignatureResults[0].SignatureAlgorithm.ShouldBe(XmlSignatureAlgorithm.RsaPssSha384);
        }

        using ECDsa ec384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var ec384Req = new CertificateRequest("CN=asic-p384", ec384, HashAlgorithmName.SHA384);
        ec384Req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 ec384Cert = ec384Req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        using (var ms = new MemoryStream())
        {
            await AsicContainerWriter.CreateAndSignAsync(
                ms,
                entries,
                XmlSigningCredentials.FromEcdsa(ec384, ec384Cert),
                AsicSigningOptions.CreateStrictClassical(AsicContainerKind.AsicE, XadesLevel.BaselineB, XmlSignatureAlgorithm.EcdsaSha384),
                leaveOpen: true);
            ms.Position = 0;
            AsicVerificationResult verified = AsicContainerReader.Verify(
                ms,
                new PinnedCertificateTrustPolicy([ec384Cert], enforceValidityWindow: false),
                AsicVerificationOptions.StrictClassical);
            verified.SignatureResults[0].SignatureAlgorithm.ShouldBe(XmlSignatureAlgorithm.EcdsaSha384);
        }

        // RSA-2048 rejected by StrictClassical.
        using RSA rsa2048 = RSA.Create(2048);
        var rsa2048Req = new CertificateRequest("CN=asic-rsa2048", rsa2048, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        rsa2048Req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 rsa2048Cert = rsa2048Req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        using (var ms = new MemoryStream())
        {
            await AsicContainerWriter.CreateAndSignAsync(
                ms,
                entries,
                XmlSigningCredentials.FromRsa(rsa2048, rsa2048Cert),
                new AsicSigningOptions { Kind = AsicContainerKind.AsicE, SignatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha384, DigestAlgorithm = XmlDigestAlgorithm.Sha384 },
                leaveOpen: true);
            ms.Position = 0;
            ShouldlyTestExtensions.ShouldThrowExact<AsicException>(() => AsicContainerReader.Verify(
                ms,
                new PinnedCertificateTrustPolicy([rsa2048Cert], enforceValidityWindow: false),
                AsicVerificationOptions.StrictClassical));
        }

        // P-256 rejected by StrictClassical.
        using ECDsa ec256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var ec256Req = new CertificateRequest("CN=asic-p256", ec256, HashAlgorithmName.SHA256);
        ec256Req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 ec256Cert = ec256Req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        using (var ms = new MemoryStream())
        {
            await AsicContainerWriter.CreateAndSignAsync(
                ms,
                entries,
                XmlSigningCredentials.FromEcdsa(ec256, ec256Cert),
                new AsicSigningOptions { Kind = AsicContainerKind.AsicE, SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha256, DigestAlgorithm = XmlDigestAlgorithm.Sha384 },
                leaveOpen: true);
            ms.Position = 0;
            ShouldlyTestExtensions.ShouldThrowExact<AsicException>(() => AsicContainerReader.Verify(
                ms,
                new PinnedCertificateTrustPolicy([ec256Cert], enforceValidityWindow: false),
                AsicVerificationOptions.StrictClassical));
        }
    }

    [Test]
    public async Task Cnsa20AndPostQuantum_RoundTripWhenMlDsaSupported()
    {
        if (!MLDsa.IsSupported)
            return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        using MLDsa mldsa87 = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa87);
        var req = new CertificateRequest(new X500DistinguishedName("CN=asic-mldsa87.example.invalid"), mldsa87);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert87 = req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        using var ms = new MemoryStream();
        await AsicContainerWriter.CreateAndSignAsync(
            ms,
            [new AsicEntryInput("invoice.xml", SampleXml, "application/xml")],
            XmlSigningCredentials.FromMlDsa(mldsa87, cert87),
            AsicSigningOptions.CreateCnsa20(AsicContainerKind.AsicE, XadesLevel.BaselineB),
            leaveOpen: true);

        var trust = new PinnedCertificateTrustPolicy([cert87], enforceValidityWindow: false);
        ms.Position = 0;
        AsicVerificationResult cnsaResult = AsicContainerReader.Verify(ms, trust, AsicVerificationOptions.Cnsa20, leaveOpen: true);
        cnsaResult.SignatureResults[0].VerifiedLevel.ShouldBe(XadesLevel.BaselineB);

        ms.Position = 0;
        AsicVerificationResult pqResult = AsicContainerReader.Verify(ms, trust, AsicVerificationOptions.PostQuantum, leaveOpen: true);
        pqResult.SignatureResults[0].VerifiedLevel.ShouldBe(XadesLevel.BaselineB);

        // ML-DSA-65 accepted by PostQuantum, rejected by Cnsa20.
        using MLDsa mldsa65 = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa65);
        var req65 = new CertificateRequest(new X500DistinguishedName("CN=asic-mldsa65.example.invalid"), mldsa65);
        req65.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert65 = req65.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        using var ms65 = new MemoryStream();
        await AsicContainerWriter.CreateAndSignAsync(
            ms65,
            [new AsicEntryInput("invoice.xml", SampleXml, "application/xml")],
            XmlSigningCredentials.FromMlDsa(mldsa65, cert65),
            new AsicSigningOptions
            {
                Kind = AsicContainerKind.AsicE,
                SignatureAlgorithmUri = XmlSecurityAlgorithmUris.MlDsa65,
                CryptoProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.PostQuantumDefault),
                DigestAlgorithm = XmlDigestAlgorithm.Sha384,
                MinimumRsaKeySizeBits = 3072,
                AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
            },
            leaveOpen: true);

        var trust65 = new PinnedCertificateTrustPolicy([cert65], enforceValidityWindow: false);
        ms65.Position = 0;
        AsicContainerReader.Verify(ms65, trust65, AsicVerificationOptions.PostQuantum, leaveOpen: true).SignatureResults[0].VerifiedLevel.ShouldBe(XadesLevel.BaselineB);

        ms65.Position = 0;
        ShouldlyTestExtensions.ShouldThrowExact<AsicException>(() => AsicContainerReader.Verify(ms65, trust65, AsicVerificationOptions.Cnsa20, leaveOpen: true));
    }
}
