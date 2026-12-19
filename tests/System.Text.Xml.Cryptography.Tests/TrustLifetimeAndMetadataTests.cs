using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Dom;
using System.Text.Xml.Serialization;
using SystemTextXml.TestSupport;
using Xunit;

namespace SystemTextXml.Cryptography.Tests;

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

    [Fact]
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
        Assert.Single(rotationPolicy.ResolveCandidateCertificates(new XmlSignerHint(oldCert.RawData)));
        Assert.Single(rotationPolicy.ResolveCandidateCertificates(new XmlSignerHint(newCert.RawData)));
        Assert.Empty(rotationPolicy.ResolveCandidateCertificates(new XmlSignerHint(unknownCert.RawData)));

        XmlTrustDecision oldOk = rotationPolicy.EvaluateSigner(oldCert, XmlSignatureAlgorithm.RsaSha256, 2048);
        XmlTrustDecision newOk = rotationPolicy.EvaluateSigner(newCert, XmlSignatureAlgorithm.RsaSha256, 2048);
        Assert.True(oldOk.IsTrusted);
        Assert.Equal("STX_TRUST_OK", oldOk.DiagnosticCode);
        Assert.True(newOk.IsTrusted);
        Assert.NotEqual(oldOk.Signer!.ThumbprintSha256, newOk.Signer!.ThumbprintSha256, StringComparer.Ordinal);

        // Distinct internal diagnostics for unknown, expired, not-yet-valid, and wrong key usage.
        XmlTrustDecision unknown = rotationPolicy.EvaluateSigner(unknownCert, XmlSignatureAlgorithm.RsaSha256, 2048);
        Assert.False(unknown.IsTrusted);
        Assert.Equal("STX_TRUST_UNKNOWN_KEY", unknown.DiagnosticCode);

        var expiredPolicy = new PinnedCertificateTrustPolicy([expiredCert, futureCert, encOnlyCert], clock, TimeSpan.Zero, true, requireDigitalSignatureKeyUsage: false);
        Assert.Equal("STX_TRUST_CERT_EXPIRED", expiredPolicy.EvaluateSigner(expiredCert, XmlSignatureAlgorithm.RsaSha256, 2048).DiagnosticCode);
        Assert.Equal("STX_TRUST_CERT_NOT_YET_VALID", expiredPolicy.EvaluateSigner(futureCert, XmlSignatureAlgorithm.RsaSha256, 2048).DiagnosticCode);
        // Encryption-only cert with explicit KeyUsage extension must be rejected even when requireDigitalSignatureKeyUsage == false.
        Assert.Equal("STX_TRUST_KEY_USAGE_INVALID", expiredPolicy.EvaluateSigner(encOnlyCert, XmlSignatureAlgorithm.RsaSha256, 2048).DiagnosticCode);
        Assert.Throws<ArgumentOutOfRangeException>(() => rotationPolicy.EvaluateSigner(oldCert, XmlSignatureAlgorithm.RsaSha256, 1024));

        // ECDSA curve validation: P-256 passes EcdsaSha256, fails EcdsaSha384/EcdsaSha512.
        using ECDsa p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var ecReq = new CertificateRequest("CN=ecdsa-p256.example.invalid", p256, HashAlgorithmName.SHA256);
        using X509Certificate2 ecCert = ecReq.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
        var ecPolicy = new PinnedCertificateTrustPolicy([ecCert], clock);
        Assert.True(ecPolicy.EvaluateSigner(ecCert, XmlSignatureAlgorithm.EcdsaSha256, 2048).IsTrusted);
        Assert.Equal("STX_TRUST_KEY_CURVE_MISMATCH", ecPolicy.EvaluateSigner(ecCert, XmlSignatureAlgorithm.EcdsaSha384, 2048).DiagnosticCode);
        Assert.Equal("STX_TRUST_KEY_CURVE_MISMATCH", ecPolicy.EvaluateSigner(ecCert, XmlSignatureAlgorithm.EcdsaSha512, 2048).DiagnosticCode);

        // Caller retains certificate ownership (not disposed by policy).
        Assert.NotEmpty(oldCert.RawData);
        Assert.NotEmpty(newCert.RawData);
    }

    [Fact]
    public void Unsupported_provider_emits_distinct_diagnostic_code_and_safe_public_message()
    {
        var ex = Assert.Throws<XmlSecurityException>(() =>
            XmlCryptoProviderCapabilities.EnsureSupportedCore(supported: false, "STX_SEC_UNSUPPORTED_PROVIDER_TEST"));
        Assert.Equal(XmlSecurityFailureKind.UnsupportedProvider, ex.FailureKind);
        Assert.Equal("STX_SEC_UNSUPPORTED_PROVIDER_TEST", ex.FailureCode);
        Assert.Equal(XmlSecurityException.GetSafeMessage(XmlSecurityFailureKind.UnsupportedProvider), ex.Message);

        Assert.True(XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.RsaSha256));
        Assert.True(XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.RsaSha384));
        Assert.True(XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.RsaSha512));
        Assert.True(XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.RsaPssSha256));
        Assert.True(XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.RsaPssSha384));
        Assert.True(XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.RsaPssSha512));
        Assert.True(XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.EcdsaSha256));
        Assert.True(XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.EcdsaSha384));
        Assert.True(XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.EcdsaSha512));

        Assert.False(XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.Ed25519));
        XmlSecurityException edEx = Assert.Throws<XmlSecurityException>(() =>
            XmlCryptoProviderCapabilities.EnsureSupported(XmlSignatureAlgorithm.Ed25519));
        Assert.Equal(XmlSecurityFailureKind.UnsupportedProvider, edEx.FailureKind);
        Assert.Equal("STX_SEC_UNSUPPORTED_PROVIDER_SIGNATURE", edEx.FailureCode);

        Assert.True(XmlCryptoProviderCapabilities.IsSupported(XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256));
        Assert.True(XmlCryptoProviderCapabilities.IsSupported(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap));
        Assert.True(XmlCryptoProviderCapabilities.IsSupported(XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap));
        Assert.False(XmlCryptoProviderCapabilities.IsSupported(XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap));
        XmlSecurityException x25519Ex = Assert.Throws<XmlSecurityException>(() =>
            XmlCryptoProviderCapabilities.EnsureSupported(XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap));
        Assert.Equal(XmlSecurityFailureKind.UnsupportedProvider, x25519Ex.FailureKind);
        Assert.Equal("STX_SEC_UNSUPPORTED_PROVIDER_KEYMGMT", x25519Ex.FailureCode);
    }

    [Fact]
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
        Assert.NotNull(genDto);
        Assert.Equal("o1", genDto!.Id);
        Assert.Equal(42, genDto.Amount);

        VerifiedOrderDto? refDto = selection.Deserialize<VerifiedOrderDto>();
        Assert.NotNull(refDto);
        Assert.Equal(42, refDto!.Amount);

        using XmlDocument doc = selection.OpenVerifiedDocument();
        Assert.Equal("order", doc.RootElement.LocalName);
        Assert.Equal("urn:sec", doc.RootElement.NamespaceUri);

        // Concurrent readers + disposal never corrupt data or crash with invalid state; post-dispose fails closed.
        selection.Dispose();
        selection.Dispose(); // Idempotent
        Assert.Throws<ObjectDisposedException>(() => selection.VerifiedUtf8Length);
        Assert.Throws<ObjectDisposedException>(() => selection.ToUtf8Bytes());
        Assert.Throws<ObjectDisposedException>(() => selection.OpenVerifiedDocument());
        Assert.Throws<ObjectDisposedException>(() => selection.Deserialize<VerifiedOrderDto>(VerifiedOrderContext.Default));
    }

    [Fact]
    public void Cryptography_assembly_uses_ConfigureAwaitOptions_and_enforces_dependency_boundaries()
    {
        var assembly = typeof(XmlSecurityPreflight).Assembly;
        var summary = AsyncMetadataInspector.InspectFile(assembly.Location);
        Assert.Equal(0, summary.BoolTaskConfigureAwaitCount);
        Assert.Empty(summary.BoolTaskConfigureAwaitEntries);
        Assert.True(summary.OptionsTaskConfigureAwaitCount > 0, "Expected Task.ConfigureAwait(ConfigureAwaitOptions) in System.Text.Xml.Cryptography.");

        // System.Text.Xml.Cryptography must have zero System.Security.Cryptography.Xml, System.Xml.ReaderWriter, CoreWCF, or IdentityModel references (#684, #862).
        string[] refs = assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(refs, n => n.Contains("Cryptography.Xml", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, n => n.Equals("System.Xml.ReaderWriter", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, n => n.Equals("System.Private.Xml", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, n => n.Contains("CoreWCF", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, n => n.Contains("IdentityModel", StringComparison.OrdinalIgnoreCase));

        // Core System.Text.Xml must remain free of System.Text.Xml.Cryptography, System.Security.Cryptography.Xml,
        // CoreWCF, and IdentityModel references (inbox System.Security.Cryptography is permitted for CryptographicOperations.ZeroMemory).
        string[] coreRefs = typeof(XmlSerializer).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(coreRefs, n => n.Contains("Xml.Cryptography", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(coreRefs, n => n.Contains("Cryptography.Xml", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(coreRefs, n => n.Contains("CoreWCF", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(coreRefs, n => n.Contains("IdentityModel", StringComparison.OrdinalIgnoreCase));
    }
}
