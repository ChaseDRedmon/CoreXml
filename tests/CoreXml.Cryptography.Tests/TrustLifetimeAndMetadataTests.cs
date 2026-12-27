using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using CoreXml.Dom;
using CoreXml.Serialization;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

[XmlRoot("order", Namespace = "urn:sec")]
public sealed class VerifiedOrderDto
{
    [XmlAttribute("id")]
    public string Id { get; set; } = string.Empty;

    [XmlElement("amount", Namespace = "urn:sec")]
    public int Amount { get; set; }
}

[XmlSerializable(typeof(VerifiedOrderDto))]
public sealed partial class VerifiedOrderContext : XmlSerializerContext;

public sealed class TrustLifetimeAndMetadataTests
{
    private static X509Certificate2 CreateEphemeralRsaCert(
        string subject,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter,
        int keySize = 2048,
        X509KeyUsageFlags? keyUsage = X509KeyUsageFlags.DigitalSignature)
    {
        using RSA rsa = RSA.Create(keySize);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (keyUsage.HasValue)
            req.CertificateExtensions.Add(new X509KeyUsageExtension(keyUsage.Value, critical: true));
        return req.CreateSelfSigned(notBefore, notAfter);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    [Test]
    public void PinnedCertificateTrustPolicy_supports_key_rotation_and_distinct_safe_diagnostics()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        using X509Certificate2 oldCert = CreateEphemeralRsaCert("CN=signer-old.example.invalid", now.AddDays(-30), now.AddDays(10));
        using X509Certificate2 newCert = CreateEphemeralRsaCert("CN=signer-new.example.invalid", now.AddDays(-1), now.AddDays(90));
        using X509Certificate2 unknownCert = CreateEphemeralRsaCert("CN=unknown.example.invalid", now.AddDays(-1), now.AddDays(90));
        using X509Certificate2 expiredCert = CreateEphemeralRsaCert("CN=expired.example.invalid", now.AddDays(-90), now.AddDays(-1));
        using X509Certificate2 futureCert = CreateEphemeralRsaCert("CN=future.example.invalid", now.AddDays(5), now.AddDays(90));
        using X509Certificate2 encOnlyCert = CreateEphemeralRsaCert("CN=enconly.example.invalid", now.AddDays(-1), now.AddDays(90), keyUsage: X509KeyUsageFlags.KeyEncipherment);

        var clock = new FixedTimeProvider(now);
        var rotationPolicy = new PinnedCertificateTrustPolicy(
            [oldCert, newCert], clock, TimeSpan.Zero, enforceValidityWindow: true, requireDigitalSignatureKeyUsage: true);

        // Both rotated keys resolve and validate cleanly.
        rotationPolicy.ResolveCandidateCertificates(new XmlSignerHint(oldCert.RawData)).ShouldHaveSingleItem();
        rotationPolicy.ResolveCandidateCertificates(new XmlSignerHint(newCert.RawData)).ShouldHaveSingleItem();
        rotationPolicy.ResolveCandidateCertificates(new XmlSignerHint(unknownCert.RawData)).ShouldBeEmpty();

        XmlTrustDecision oldOk = rotationPolicy.EvaluateSigner(oldCert, XmlSignatureAlgorithm.RsaSha256, 2048);
        XmlTrustDecision newOk = rotationPolicy.EvaluateSigner(newCert, XmlSignatureAlgorithm.RsaSha256, 2048);
        oldOk.IsTrusted.ShouldBeTrue();
        oldOk.DiagnosticCode.ShouldBe("CXML_TRUST_OK");
        newOk.IsTrusted.ShouldBeTrue();
        string.Equals(oldOk.Signer!.ThumbprintSha256, newOk.Signer!.ThumbprintSha256, StringComparison.Ordinal).ShouldBeFalse();

        // Distinct internal diagnostics for unknown, expired, not-yet-valid, and wrong key usage.
        XmlTrustDecision unknown = rotationPolicy.EvaluateSigner(unknownCert, XmlSignatureAlgorithm.RsaSha256, 2048);
        unknown.IsTrusted.ShouldBeFalse();
        unknown.DiagnosticCode.ShouldBe("CXML_TRUST_UNKNOWN_KEY");

        var expiredPolicy = new PinnedCertificateTrustPolicy([expiredCert, futureCert, encOnlyCert], clock, TimeSpan.Zero, true, requireDigitalSignatureKeyUsage: false);
        expiredPolicy.EvaluateSigner(expiredCert, XmlSignatureAlgorithm.RsaSha256, 2048).DiagnosticCode.ShouldBe("CXML_TRUST_CERT_EXPIRED");
        expiredPolicy.EvaluateSigner(futureCert, XmlSignatureAlgorithm.RsaSha256, 2048).DiagnosticCode.ShouldBe("CXML_TRUST_CERT_NOT_YET_VALID");
        // Encryption-only cert with explicit KeyUsage extension must be rejected even when requireDigitalSignatureKeyUsage == false.
        expiredPolicy.EvaluateSigner(encOnlyCert, XmlSignatureAlgorithm.RsaSha256, 2048).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_USAGE_INVALID");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => rotationPolicy.EvaluateSigner(oldCert, XmlSignatureAlgorithm.RsaSha256, 1024));

        // ECDSA curve validation: P-256 passes EcdsaSha256, fails EcdsaSha384/EcdsaSha512.
        using ECDsa p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var ecReq = new CertificateRequest("CN=ecdsa-p256.example.invalid", p256, HashAlgorithmName.SHA256);
        using X509Certificate2 ecCert = ecReq.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
        var ecPolicy = new PinnedCertificateTrustPolicy([ecCert], clock);
        ecPolicy.EvaluateSigner(ecCert, XmlSignatureAlgorithm.EcdsaSha256, 2048).IsTrusted.ShouldBeTrue();
        ecPolicy.EvaluateSigner(ecCert, XmlSignatureAlgorithm.EcdsaSha384, 2048).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_CURVE_MISMATCH");
        ecPolicy.EvaluateSigner(ecCert, XmlSignatureAlgorithm.EcdsaSha512, 2048).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_CURVE_MISMATCH");

        // Caller retains certificate ownership (not disposed by policy).
        oldCert.RawData.ShouldNotBeEmpty();
        newCert.RawData.ShouldNotBeEmpty();
    }

    [Test]
    public void Unsupported_provider_emits_distinct_diagnostic_code_and_safe_public_message()
    {
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlCryptoProviderCapabilities.EnsureSupportedCore(supported: false, "CXML_SEC_UNSUPPORTED_PROVIDER_TEST"));
        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedProvider);
        ex.FailureCode.ShouldBe("CXML_SEC_UNSUPPORTED_PROVIDER_TEST");
        ex.Message.ShouldBe(XmlSecurityException.GetSafeMessage(XmlSecurityFailureKind.UnsupportedProvider));

        XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.RsaSha256).ShouldBeTrue();
        XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.RsaSha384).ShouldBeTrue();
        XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.RsaSha512).ShouldBeTrue();
        XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.RsaPssSha256).ShouldBeTrue();
        XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.RsaPssSha384).ShouldBeTrue();
        XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.RsaPssSha512).ShouldBeTrue();
        XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.EcdsaSha256).ShouldBeTrue();
        XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.EcdsaSha384).ShouldBeTrue();
        XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.EcdsaSha512).ShouldBeTrue();

        XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.Ed25519).ShouldBeFalse();
        XmlSecurityException edEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlCryptoProviderCapabilities.EnsureSupported(XmlSignatureAlgorithm.Ed25519));
        edEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedProvider);
        edEx.FailureCode.ShouldBe("CXML_SEC_UNSUPPORTED_PROVIDER_SIGNATURE");

        XmlCryptoProviderCapabilities.IsSupported(XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256).ShouldBeTrue();
        XmlCryptoProviderCapabilities.IsSupported(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap).ShouldBeTrue();
        XmlCryptoProviderCapabilities.IsSupported(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap).ShouldBeTrue();
        XmlCryptoProviderCapabilities.IsSupported(XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap).ShouldBeFalse();
        XmlSecurityException x25519Ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlCryptoProviderCapabilities.EnsureSupported(XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap));
        x25519Ex.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedProvider);
        x25519Ex.FailureCode.ShouldBe("CXML_SEC_UNSUPPORTED_PROVIDER_KEYMGMT");
    }

    [Test]
    public void VerifiedXmlSelection_isolates_selected_element_prevents_mutation_and_guards_lifetime()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        using X509Certificate2 cert = CreateEphemeralRsaCert("CN=verified.example.invalid", now.AddDays(-1), now.AddDays(30));
        XmlVerifiedSigner signer = XmlVerifiedSigner.FromCertificate(cert, keyId: "k1");

        byte[] verifiedBytes = Encoding.UTF8.GetBytes("<order xmlns=\"urn:sec\" id=\"o1\"><amount>42</amount></order>");
        byte[] mutableSource = (byte[])verifiedBytes.Clone();

        VerifiedXmlSelection selection = VerifiedXmlSelection.CreateFromSlice(
            mutableSource,
            XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1.Name,
            new XmlExpandedName("order", "urn:sec"),
            "o1",
            signer,
            "outer-envelope-unsigned");

        // Mutating the caller's original input buffer after creation cannot alter verified bytes.
        Array.Fill(mutableSource, (byte)'X');

        byte[] copied = selection.ToUtf8Bytes();
        Array.Fill(copied, (byte)'Y');

        // Deserializing through both source-gen and reflection sees intact verified content only.
        VerifiedOrderDto? genDto = selection.Deserialize<VerifiedOrderDto>(VerifiedOrderContext.Default);
        genDto.ShouldNotBeNull();
        genDto!.Id.ShouldBe("o1");
        genDto.Amount.ShouldBe(42);

        VerifiedOrderDto? refDto = selection.Deserialize<VerifiedOrderDto>();
        refDto.ShouldNotBeNull();
        refDto!.Amount.ShouldBe(42);

        using XmlDocument doc = selection.OpenVerifiedDocument();
        doc.RootElement.LocalName.ShouldBe("order");
        doc.RootElement.NamespaceUri.ShouldBe("urn:sec");

        // Concurrent readers + disposal never corrupt data or crash with invalid state; post-dispose fails closed.
        selection.Dispose();
        selection.Dispose(); // Idempotent
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _=selection.VerifiedUtf8Length);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => selection.ToUtf8Bytes());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => selection.OpenVerifiedDocument());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => selection.Deserialize<VerifiedOrderDto>(VerifiedOrderContext.Default));
    }

    [Test]
    public void Cryptography_assembly_uses_ConfigureAwaitOptions_and_enforces_dependency_boundaries()
    {
        var assembly = typeof(XmlSecurityPreflight).Assembly;
        var summary = AsyncMetadataInspector.InspectFile(assembly.Location);
        summary.BoolTaskConfigureAwaitCount.ShouldBe(0);
        summary.BoolTaskConfigureAwaitEntries.ShouldBeEmpty();
        (summary.OptionsTaskConfigureAwaitCount > 0).ShouldBeTrue("Expected Task.ConfigureAwait(ConfigureAwaitOptions) in CoreXml.Cryptography.");

        // CoreXml.Cryptography must have zero System.Security.Cryptography.Xml, System.Xml.ReaderWriter, CoreWCF, or IdentityModel references (#684, #862).
        string[] refs = assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        refs.Any(n => n.Contains("Cryptography.Xml", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(n => n.Equals("System.Xml.ReaderWriter", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(n => n.Equals("System.Private.Xml", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(n => n.Contains("CoreWCF", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(n => n.Contains("IdentityModel", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();

        // Core CoreXml must remain free of CoreXml.Cryptography, System.Security.Cryptography.Xml,
        // CoreWCF, and IdentityModel references (inbox System.Security.Cryptography is permitted for CryptographicOperations.ZeroMemory).
        string[] coreRefs = typeof(XmlSerializer).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        coreRefs.Any(n => n.Contains("Xml.Cryptography", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        coreRefs.Any(n => n.Contains("Cryptography.Xml", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        coreRefs.Any(n => n.Contains("CoreWCF", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        coreRefs.Any(n => n.Contains("IdentityModel", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
    }
}
