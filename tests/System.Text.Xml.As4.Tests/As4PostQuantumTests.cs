#pragma warning disable STXPQC001, SYSLIB5006 // Exercises experimental post-quantum AS4 profiles.

using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.As4;
using System.Text.Xml.Cryptography;
using Xunit;

namespace SystemTextXml.As4.Tests;

public sealed class As4PostQuantumTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task As4_Cnsa20_EncryptedCompressed_RoundTrip_And_SignedNrrReceipt()
    {
        if (!MLDsa.IsSupported || !MLKem.IsSupported)
            return;

        using MLDsa senderKey = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa87);
        var sReq = new CertificateRequest(new X500DistinguishedName("CN=as4-pq-sender.example.invalid"), senderKey);
        sReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 senderCert = sReq.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(30));

        using MLDsa rxSignKey = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa87);
        var rReq = new CertificateRequest(new X500DistinguishedName("CN=as4-pq-rx.example.invalid"), rxSignKey);
        rReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 rxSignCert = rReq.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(30));

        using MLKem rxKem = MLKem.GenerateKey(MLKemAlgorithm.MLKem1024);
        var clock = new FixedTimeProvider(BaseTime);

        As4PMode pMode = As4PMode.CreateCnsa20(compressionEnabled: true);
        byte[] payload = Encoding.UTF8.GetBytes("<Invoice xmlns=\"urn:pq:inv\"><Id>INV-PQ-1</Id></Invoice>");
        byte[] body = "<Meta xmlns=\"urn:pq:meta\"><Note>pq</Note></Meta>"u8.ToArray();

        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("pq-push-1@tx.example.invalid", timestamp: BaseTime),
            PMode = pMode,
            BodyInnerXmlUtf8 = body,
            Attachments = [new As4AttachmentInput("pq-doc-1@tx.example.invalid", "application/xml", payload)],
            SigningCredentials = XmlSigningCredentials.FromMlDsa(senderKey, senderCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromMlKem(rxKem, "rx-kem-pq"),
            TimeProvider = clock,
        });

        byte[] wire = await sent.ToWireBytesAsync();
        Assert.DoesNotContain("INV-PQ-1", Encoding.UTF8.GetString(wire), StringComparison.Ordinal);

        using var wireStream = new NonSeekableStream(wire);
        using As4ValidatedMessage received = await As4MessageValidator.ValidateAsync(
            wireStream,
            sent.ContentTypeHeader,
            new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                KeyMaterialResolver = StaticKeyMaterialResolver.FromMlKem(rxKem, "rx-kem-pq"),
                TimeProvider = clock,
            });
        Assert.True(received.WasSigned);
        Assert.True(received.WasEncrypted);
        Assert.Equal(payload, received.Attachments[0].ToArray());

        byte[] receiptSoap = await As4ReceiptBuilder.BuildReceiptSoapAsync(
            received,
            "pq-rcpt-1@rx.example.invalid",
            pMode,
            signingCredentials: XmlSigningCredentials.FromMlDsa(rxSignKey, rxSignCert),
            timeProvider: clock);

        using As4ValidatedMessage validatedReceipt = await As4MessageValidator.ValidateEnvelopeAsync(
            receiptSoap,
            new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([rxSignCert], timeProvider: clock),
                TimeProvider = clock,
            });

        As4ReceiptBuilder.VerifyReceiptMatchesReferences(
            validatedReceipt.Messaging.SignalMessage!,
            "pq-push-1@tx.example.invalid",
            received.VerifiedReferences);

        // Transition profile accepts inbound ML-DSA-87 as well
        var transitionMode = new As4PMode(
            "transition-pq",
            As4Mep.OneWayPush,
            As4SecurityProfile.TransitionPostQuantumStrictClassical,
            signatureAlgorithm: null,
            digestAlgorithm: XmlDigestAlgorithm.Sha384,
            canonicalizationAlgorithm: XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            contentEncryptionAlgorithm: XmlContentEncryptionAlgorithm.Aes256Gcm,
            keyManagementAlgorithm: null)
        {
            CompressionEnabled = true,
        };
        using var wireStream2 = new NonSeekableStream(wire);
        using As4ValidatedMessage receivedTransition = await As4MessageValidator.ValidateAsync(
            wireStream2,
            sent.ContentTypeHeader,
            new As4ValidationOptions
            {
                PMode = transitionMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                KeyMaterialResolver = StaticKeyMaterialResolver.FromMlKem(rxKem, "rx-kem-pq"),
                TimeProvider = clock,
            });
        Assert.Equal(payload, receivedTransition.Attachments[0].ToArray());
    }

    [Fact]
    public void As4_DeprecatedFactories_And_Curve25519MinimumRsaKeySize()
    {
        MethodInfo m115 = typeof(As4PMode).GetMethod(nameof(As4PMode.CreateEDelivery115), BindingFlags.Public | BindingFlags.Static)!;
        XmlAlgorithmLifecycleAttribute? attr115 = m115.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>();
        Assert.NotNull(attr115);
        Assert.Equal(XmlCryptoLifecycleStage.Deprecated, attr115!.Stage);
        Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, attr115.SecurityTier);
        Assert.Equal(nameof(As4PMode.CreateEDelivery115StrictClassical), attr115.Replacement);
        Assert.Equal("2.0", attr115.TargetEvictionVersion);

        MethodInfo m20 = typeof(As4PMode).GetMethod(nameof(As4PMode.CreateEDelivery20), BindingFlags.Public | BindingFlags.Static)!;
        XmlAlgorithmLifecycleAttribute? attr20 = m20.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>();
        Assert.NotNull(attr20);
        Assert.Equal(XmlCryptoLifecycleStage.Deprecated, attr20!.Stage);
        Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, attr20.SecurityTier);
        Assert.Equal(nameof(As4PMode.CreateEDelivery20StrictClassical), attr20.Replacement);
        Assert.Equal("2.0", attr20.TargetEvictionVersion);

        Assert.Equal(3072, As4SecurityProfile.EDelivery20Curve25519.MinimumRsaKeySizeBits);
        Assert.Equal(3072, As4SecurityProfile.EDelivery20Curve25519.KeyConstraints.MinimumRsaKeySizeBits);

        Assert.Equal(3072, As4SecurityProfile.EDelivery20StrictClassical.MinimumRsaKeySizeBits);
        Assert.False(As4SecurityProfile.EDelivery20StrictClassical.KeyConstraints.IsEcCurveAllowed(XmlEcCurve.NistP256));
    }
}
