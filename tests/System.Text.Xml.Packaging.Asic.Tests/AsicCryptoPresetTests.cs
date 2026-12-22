#pragma warning disable STXPQC001, SYSLIB5006 // Exercises deprecated metadata and experimental PQ ASiC presets.

using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Cryptography.XAdES;
using System.Text.Xml.Packaging.Asic;
using Xunit;

namespace SystemTextXml.Packaging.Asic.Tests;

public sealed class AsicCryptoPresetTests
{
    private static readonly byte[] SampleXml = "<invoice id=\"INV-PRESET\"><total>99.00</total></invoice>"u8.ToArray();

    [Fact]
    public void OptionsMetadata_ReflectsDeprecationStrictClassicalAndPqPolicies()
    {
        PropertyInfo defaultProp = typeof(AsicVerificationOptions).GetProperty(nameof(AsicVerificationOptions.Default), BindingFlags.Public | BindingFlags.Static)!;
        XmlAlgorithmLifecycleAttribute? attr = defaultProp.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>();
        Assert.NotNull(attr);
        Assert.Equal(XmlCryptoLifecycleStage.Deprecated, attr!.Stage);
        Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, attr.SecurityTier);
        Assert.Equal(nameof(AsicVerificationOptions.StrictClassical), attr.Replacement);
        Assert.Equal("2.0", attr.TargetEvictionVersion);

        AsicSigningOptions strictSign = AsicSigningOptions.CreateStrictClassical();
        Assert.Equal(3072, strictSign.MinimumRsaKeySizeBits);
        Assert.Equal(XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves, strictSign.AllowedEcCurves);
        Assert.Equal(XmlDigestAlgorithm.Sha384, strictSign.DigestAlgorithm);

        Assert.Equal(3072, AsicVerificationOptions.StrictClassical.MinimumRsaKeySizeBits);
        Assert.Equal(XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves, AsicVerificationOptions.StrictClassical.AllowedEcCurves);
        Assert.DoesNotContain(XmlDigestAlgorithm.Sha256, AsicVerificationOptions.StrictClassical.AllowedDigestAlgorithms!);

        AsicSigningOptions cnsaSign = AsicSigningOptions.CreateCnsa20();
        Assert.Equal(XmlSecurityAlgorithmUris.MlDsa87, cnsaSign.SignatureAlgorithmUri);
        Assert.Equal(3072, cnsaSign.MinimumRsaKeySizeBits);

        Assert.Equal([XmlSecurityAlgorithmUris.MlDsa87], AsicVerificationOptions.Cnsa20.AllowedSignatureAlgorithmUris);
        Assert.Equal([XmlSecurityAlgorithmUris.MlDsa65, XmlSecurityAlgorithmUris.MlDsa87], AsicVerificationOptions.PostQuantum.AllowedSignatureAlgorithmUris);
    }

    [Fact]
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
            Assert.Equal(XmlSignatureAlgorithm.RsaPssSha384, verified.SignatureResults[0].SignatureAlgorithm);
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
            Assert.Equal(XmlSignatureAlgorithm.EcdsaSha384, verified.SignatureResults[0].SignatureAlgorithm);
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
            Assert.Throws<AsicException>(() => AsicContainerReader.Verify(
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
            Assert.Throws<AsicException>(() => AsicContainerReader.Verify(
                ms,
                new PinnedCertificateTrustPolicy([ec256Cert], enforceValidityWindow: false),
                AsicVerificationOptions.StrictClassical));
        }
    }

    [Fact]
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
        Assert.Equal(XadesLevel.BaselineB, cnsaResult.SignatureResults[0].VerifiedLevel);

        ms.Position = 0;
        AsicVerificationResult pqResult = AsicContainerReader.Verify(ms, trust, AsicVerificationOptions.PostQuantum, leaveOpen: true);
        Assert.Equal(XadesLevel.BaselineB, pqResult.SignatureResults[0].VerifiedLevel);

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
        Assert.Equal(XadesLevel.BaselineB, AsicContainerReader.Verify(ms65, trust65, AsicVerificationOptions.PostQuantum, leaveOpen: true).SignatureResults[0].VerifiedLevel);

        ms65.Position = 0;
        Assert.Throws<AsicException>(() => AsicContainerReader.Verify(ms65, trust65, AsicVerificationOptions.Cnsa20, leaveOpen: true));
    }
}
