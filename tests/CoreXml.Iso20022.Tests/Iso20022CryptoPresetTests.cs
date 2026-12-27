#pragma warning disable CXMLPQC001, SYSLIB5006 // Exercises deprecated metadata and experimental PQ ISO 20022 presets.

using System.Buffers;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using CoreXml.Iso20022;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Iso20022.Tests;

public sealed class Iso20022CryptoPresetTests
{
    private static byte[] BuildSyntheticEnvelope(string appHdrId = "bah-preset-1", string docId = "doc-preset-1")
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using var writer = new Iso20022EnvelopeWriter(buffer);
        writer.WriteEnvelopeStart();
        writer.WriteAppHdr(new Iso20022MessageHeader
        {
            NamespaceUri = Iso20022Constants.Head001V03Namespace,
            BizMsgIdr = "MSG-PRESET-0001",
            MsgDefIdr = "pain.001.001.11",
            BizSvc = "swift.cbprplus.02",
            RawCreationDateTime = "2026-08-15T12:00:00Z",
            FromBic = "BANKDEFFXXX",
            ToBic = "BANKGB2LXXX",
            ElementId = appHdrId,
        });
        writer.WriteDocumentStart("urn:iso:std:iso:20022:tech:xsd:pain.001.001.11", docId);
        writer.WriteStartElement("CstmrCdtTrfInitn");
        writer.WriteStartElement("GrpHdr");
        writer.WriteSimpleElement("MsgId", "GRP-PRESET-1");
        writer.WriteDateTimeElement("CreDtTm", new DateTimeOffset(2026, 8, 15, 12, 0, 0, TimeSpan.Zero));
        writer.WriteSimpleElement("NbOfTxs", "1");
        writer.WriteEndElement();
        writer.WriteStartElement("PmtInf");
        writer.WriteStartElement("CdtTrfTxInf");
        writer.WriteSimpleElement("EndToEndId", "E2E-1");
        writer.WriteAmountElement("InstdAmt", "42.00", "EUR");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteDocumentEnd();
        writer.WriteEnvelopeEnd();
        return buffer.WrittenSpan.ToArray();
    }
    [TestCase(nameof(Iso20022SignatureProfile.RsaSha256ExcC14nV1),nameof(Iso20022SignatureProfile.StrictClassicalExcC14nV1))]
    [TestCase(nameof(Iso20022SignatureProfile.RsaSha256C14n11V1),nameof(Iso20022SignatureProfile.StrictClassicalC14n11V1))]
    [TestCase(nameof(Iso20022SignatureProfile.RsaPssSha256ExcC14nV1),nameof(Iso20022SignatureProfile.RsaPssSha384ExcC14nV1))]
    [TestCase(nameof(Iso20022SignatureProfile.RsaPssSha256C14n11V1),nameof(Iso20022SignatureProfile.StrictClassicalC14n11V1))]
    [TestCase(nameof(Iso20022SignatureProfile.EcdsaSha256ExcC14nV1),nameof(Iso20022SignatureProfile.EcdsaSha384ExcC14nV1))]
    [TestCase(nameof(Iso20022SignatureProfile.EcdsaSha256C14n11V1),nameof(Iso20022SignatureProfile.StrictClassicalC14n11V1))]
    public void LegacyPresets_CarryDeprecatedLifecycleMetadata(string propertyName, string expectedReplacement)
    {
        PropertyInfo prop = typeof(Iso20022SignatureProfile).GetProperty(propertyName, BindingFlags.Public | BindingFlags.Static)!;
        XmlAlgorithmLifecycleAttribute? attr = prop.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>();
        attr.ShouldNotBeNull();
        attr!.Stage.ShouldBe(XmlCryptoLifecycleStage.Deprecated);
        attr.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
        attr.Replacement.ShouldBe(expectedReplacement);
        attr.TargetEvictionVersion.ShouldBe("2.0");
    }

    [Test]
    public void StrictClassicalAndPqPresets_ExposeExpectedPolicyMetadata()
    {
        Iso20022SignatureProfile[] strictProfiles =
        [
            Iso20022SignatureProfile.StrictClassicalExcC14nV1,
            Iso20022SignatureProfile.StrictClassicalC14n11V1,
            Iso20022SignatureProfile.RsaPssSha384ExcC14nV1,
            Iso20022SignatureProfile.EcdsaSha384ExcC14nV1,
        ];

        foreach (Iso20022SignatureProfile profile in strictProfiles)
        {
            profile.UnderlyingProfile.MinimumRsaKeySizeBits.ShouldBe(3072);
            profile.UnderlyingProfile.KeyConstraints.IsEcCurveAllowed(XmlEcCurve.NistP256).ShouldBeFalse();
            profile.UnderlyingProfile.KeyConstraints.IsEcCurveAllowed(XmlEcCurve.NistP384).ShouldBeTrue();
            profile.UnderlyingProfile.AllowedDigestAlgorithms.ShouldNotContain(XmlDigestAlgorithm.Sha256);
            profile.UnderlyingProfile.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.ClassicalStrong);
            profile.UnderlyingProfile.LifecycleStage.ShouldBe(XmlCryptoLifecycleStage.Active);
        }

        Iso20022SignatureProfile.PostQuantumV1.UnderlyingProfile.OutboundSignatureAlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.MlDsa65);
        Iso20022SignatureProfile.PostQuantumV1.UnderlyingProfile.AllowedSignatureAlgorithmUris.ShouldBe([XmlSecurityAlgorithmUris.MlDsa65, XmlSecurityAlgorithmUris.MlDsa87]);
        Iso20022SignatureProfile.PostQuantumV1.UnderlyingProfile.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);

        Iso20022SignatureProfile.Cnsa20V1.UnderlyingProfile.OutboundSignatureAlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.MlDsa87);
        Iso20022SignatureProfile.Cnsa20V1.UnderlyingProfile.AllowedSignatureAlgorithmUris.ShouldBe([XmlSecurityAlgorithmUris.MlDsa87]);
        Iso20022SignatureProfile.Cnsa20V1.UnderlyingProfile.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.PostQuantum);

        Iso20022SignatureProfile.TransitionPostQuantumStrictClassicalV1.UnderlyingProfile.OutboundSignatureAlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.MlDsa87);
        Iso20022SignatureProfile.TransitionPostQuantumStrictClassicalV1.UnderlyingProfile.AllowedSignatureAlgorithmUris.Contains(XmlSecurityAlgorithmUris.MlDsa65, StringComparer.Ordinal).ShouldBeTrue();
        Iso20022SignatureProfile.TransitionPostQuantumStrictClassicalV1.UnderlyingProfile.AllowedSignatureAlgorithmUris.Contains(XmlSecurityAlgorithmUris.RsaPssSha384, StringComparer.Ordinal).ShouldBeTrue();
        Iso20022SignatureProfile.TransitionPostQuantumStrictClassicalV1.UnderlyingProfile.AllowedSignatureAlgorithmUris.Contains(XmlSecurityAlgorithmUris.EcdsaSha384, StringComparer.Ordinal).ShouldBeTrue();
        Iso20022SignatureProfile.TransitionPostQuantumStrictClassicalV1.UnderlyingProfile.AllowedSignatureAlgorithmUris.Contains(XmlSecurityAlgorithmUris.EcdsaSha256, StringComparer.Ordinal).ShouldBeFalse();
        Iso20022SignatureProfile.TransitionPostQuantumStrictClassicalV1.UnderlyingProfile.MinimumRsaKeySizeBits.ShouldBe(3072);
        Iso20022SignatureProfile.TransitionPostQuantumStrictClassicalV1.UnderlyingProfile.KeyConstraints.IsEcCurveAllowed(XmlEcCurve.NistP256).ShouldBeFalse();
    }

    [Test]
    public async Task StrictClassicalProfiles_RoundTripRsa3072AndP384_AndRejectRsa2048AndP256()
    {
        byte[] envelope = BuildSyntheticEnvelope();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        using RSA rsa3072 = RSA.Create(3072);
        using X509Certificate2 rsa3072Cert = CreateRsaCert("CN=iso-rsa3072", rsa3072, HashAlgorithmName.SHA384, now);
        var rsa3072Creds = XmlSigningCredentials.FromCertificate(rsa3072Cert);
        var rsa3072Trust = new PinnedCertificateTrustPolicy([rsa3072Cert]);

        using ECDsa ec384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using X509Certificate2 ec384Cert = CreateEcCert("CN=iso-p384", ec384, HashAlgorithmName.SHA384, now);
        var ec384Creds = XmlSigningCredentials.FromCertificate(ec384Cert);
        var ec384Trust = new PinnedCertificateTrustPolicy([ec384Cert]);

        foreach (Iso20022SignatureProfile profile in new[]
                 {
                     Iso20022SignatureProfile.StrictClassicalExcC14nV1,
                     Iso20022SignatureProfile.StrictClassicalC14n11V1,
                     Iso20022SignatureProfile.RsaPssSha384ExcC14nV1,
                 })
        {
            byte[] signed = await Iso20022Signer.SignEnvelopeAsync(envelope, rsa3072Creds, new Iso20022SigningOptions { Profile = profile });
            using Iso20022VerifiedEnvelope verified = await Iso20022Verifier.VerifyEnvelopeAsync(signed, rsa3072Trust, new Iso20022VerificationOptions { Profile = profile });
            verified.Header.BizMsgIdr.ShouldBe("MSG-PRESET-0001");
        }

        byte[] signedEc = await Iso20022Signer.SignEnvelopeAsync(envelope, ec384Creds, new Iso20022SigningOptions { Profile = Iso20022SignatureProfile.EcdsaSha384ExcC14nV1 });
        using (Iso20022VerifiedEnvelope verifiedEc = await Iso20022Verifier.VerifyEnvelopeAsync(signedEc, ec384Trust, new Iso20022VerificationOptions { Profile = Iso20022SignatureProfile.StrictClassicalExcC14nV1 }))
            verifiedEc.Header.BizMsgIdr.ShouldBe("MSG-PRESET-0001");

        // RSA-2048 rejected by strict classical.
        using RSA rsa2048 = RSA.Create(2048);
        using X509Certificate2 rsa2048Cert = CreateRsaCert("CN=iso-rsa2048", rsa2048, HashAlgorithmName.SHA256, now);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await Iso20022Signer.SignEnvelopeAsync(envelope, XmlSigningCredentials.FromCertificate(rsa2048Cert), new Iso20022SigningOptions { Profile = Iso20022SignatureProfile.StrictClassicalExcC14nV1 }));

        byte[] legacyRsaSigned = await Iso20022Signer.SignEnvelopeAsync(envelope, XmlSigningCredentials.FromCertificate(rsa2048Cert), new Iso20022SigningOptions { Profile = Iso20022SignatureProfile.RsaPssSha256ExcC14nV1 });
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await Iso20022Verifier.VerifyEnvelopeAsync(legacyRsaSigned, new PinnedCertificateTrustPolicy([rsa2048Cert]), new Iso20022VerificationOptions { Profile = Iso20022SignatureProfile.StrictClassicalExcC14nV1 }));

        // P-256 rejected by strict classical.
        using ECDsa ec256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 ec256Cert = CreateEcCert("CN=iso-p256", ec256, HashAlgorithmName.SHA256, now);
        byte[] legacyEcSigned = await Iso20022Signer.SignEnvelopeAsync(envelope, XmlSigningCredentials.FromCertificate(ec256Cert), new Iso20022SigningOptions { Profile = Iso20022SignatureProfile.EcdsaSha256ExcC14nV1 });
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await Iso20022Verifier.VerifyEnvelopeAsync(legacyEcSigned, new PinnedCertificateTrustPolicy([ec256Cert]), new Iso20022VerificationOptions { Profile = Iso20022SignatureProfile.StrictClassicalExcC14nV1 }));
    }

    [Test]
    public async Task PostQuantumPresets_RoundTripWhenMlDsaSupported()
    {
        if (!MLDsa.IsSupported)
            return;

        byte[] envelope = BuildSyntheticEnvelope();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        using MLDsa mldsa65 = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa65);
        var req65 = new CertificateRequest(new X500DistinguishedName("CN=iso-mldsa65.example.invalid"), mldsa65);
        req65.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert65 = req65.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        using MLDsa mldsa87 = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa87);
        var req87 = new CertificateRequest(new X500DistinguishedName("CN=iso-mldsa87.example.invalid"), mldsa87);
        req87.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert87 = req87.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        byte[] signed65 = await Iso20022Signer.SignEnvelopeAsync(
            envelope,
            XmlSigningCredentials.FromMlDsa(mldsa65, cert65),
            new Iso20022SigningOptions { Profile = Iso20022SignatureProfile.PostQuantumV1 });
        using (Iso20022VerifiedEnvelope verified65 = await Iso20022Verifier.VerifyEnvelopeAsync(
            signed65,
            new PinnedCertificateTrustPolicy([cert65]),
            new Iso20022VerificationOptions { Profile = Iso20022SignatureProfile.PostQuantumV1 }))
            verified65.Header.BizMsgIdr.ShouldBe("MSG-PRESET-0001");

        // CNSA 2.0 rejects ML-DSA-65.
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await Iso20022Verifier.VerifyEnvelopeAsync(
                signed65,
                new PinnedCertificateTrustPolicy([cert65]),
                new Iso20022VerificationOptions { Profile = Iso20022SignatureProfile.Cnsa20V1 }));

        byte[] signed87 = await Iso20022Signer.SignEnvelopeAsync(
            envelope,
            XmlSigningCredentials.FromMlDsa(mldsa87, cert87),
            new Iso20022SigningOptions { Profile = Iso20022SignatureProfile.Cnsa20V1 });
        using (Iso20022VerifiedEnvelope verified87 = await Iso20022Verifier.VerifyEnvelopeAsync(
            signed87,
            new PinnedCertificateTrustPolicy([cert87]),
            new Iso20022VerificationOptions { Profile = Iso20022SignatureProfile.Cnsa20V1 }))
            verified87.Header.BizMsgIdr.ShouldBe("MSG-PRESET-0001");

        // Transition profile signs outbound ML-DSA-87 and verifies inbound ML-DSA-87, ML-DSA-65, and strict classical RSA-3072.
        byte[] signedTransition = await Iso20022Signer.SignEnvelopeAsync(
            envelope,
            XmlSigningCredentials.FromMlDsa(mldsa87, cert87),
            new Iso20022SigningOptions { Profile = Iso20022SignatureProfile.TransitionPostQuantumStrictClassicalV1 });
        using (Iso20022VerifiedEnvelope verifiedTrans = await Iso20022Verifier.VerifyEnvelopeAsync(
            signedTransition,
            new PinnedCertificateTrustPolicy([cert87]),
            new Iso20022VerificationOptions { Profile = Iso20022SignatureProfile.Cnsa20V1 }))
            verifiedTrans.Header.BizMsgIdr.ShouldBe("MSG-PRESET-0001");

        using (Iso20022VerifiedEnvelope verified65ByTrans = await Iso20022Verifier.VerifyEnvelopeAsync(
            signed65,
            new PinnedCertificateTrustPolicy([cert65]),
            new Iso20022VerificationOptions { Profile = Iso20022SignatureProfile.TransitionPostQuantumStrictClassicalV1 }))
            verified65ByTrans.Header.BizMsgIdr.ShouldBe("MSG-PRESET-0001");

        using RSA rsa3072 = RSA.Create(3072);
        using X509Certificate2 rsa3072Cert = CreateRsaCert("CN=iso-trans-rsa3072", rsa3072, HashAlgorithmName.SHA384, now);
        byte[] signedRsa3072 = await Iso20022Signer.SignEnvelopeAsync(
            envelope,
            XmlSigningCredentials.FromCertificate(rsa3072Cert),
            new Iso20022SigningOptions { Profile = Iso20022SignatureProfile.RsaPssSha384ExcC14nV1 });
        using (Iso20022VerifiedEnvelope verifiedClassicalByTrans = await Iso20022Verifier.VerifyEnvelopeAsync(
            signedRsa3072,
            new PinnedCertificateTrustPolicy([rsa3072Cert]),
            new Iso20022VerificationOptions { Profile = Iso20022SignatureProfile.TransitionPostQuantumStrictClassicalV1 }))
            verifiedClassicalByTrans.Header.BizMsgIdr.ShouldBe("MSG-PRESET-0001");
    }

    private static X509Certificate2 CreateRsaCert(string subject, RSA rsa, HashAlgorithmName hash, DateTimeOffset now)
    {
        var req = new CertificateRequest(subject, rsa, hash, RSASignaturePadding.Pkcs1);
        return req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
    }

    private static X509Certificate2 CreateEcCert(string subject, ECDsa ecdsa, HashAlgorithmName hash, DateTimeOffset now)
    {
        var req = new CertificateRequest(subject, ecdsa, hash);
        return req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
    }
}
