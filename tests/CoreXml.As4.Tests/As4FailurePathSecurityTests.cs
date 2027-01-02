using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.As4.Tests;

public sealed class As4FailurePathSecurityTests
{
    [Test]
    [TestCase(false)]
    [TestCase(true)]
    public async Task ValidateAsync_ThrowingAuditCallback_DoesNotDoubleFaultOrLeakSpillFiles(bool throwAs4Exception)
    {
        string stagingDir = Path.Combine(Path.GetTempPath(), "stx-as4-1522-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        try
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var clock = new FixedTimeProvider(now);
            using RSA senderRsa = RSA.Create(2048);
            using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=as4-fp-s.example.invalid", senderRsa, now);
            using RSA receiverRsa = RSA.Create(2048);
            using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=as4-fp-r.example.invalid", receiverRsa, now);

            var limits = new As4Limits
            {
                InMemoryThresholdBytes = 128,
                StagingDirectory = stagingDir,
            };
            As4PMode pMode = As4PMode.CreateEDelivery115("fp-mode", compressionEnabled: false, limits: limits);

            byte[] largePayload = Encoding.UTF8.GetBytes(new string('X', 2048));
            byte[] wire;
            string contentType;
            using (As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging($"fp-audit-{throwAs4Exception}@tx.example.invalid", timestamp: now),
                PMode = pMode,
                BodyInnerXmlUtf8 = "<ClinicalPayload>PHI-TEST</ClinicalPayload>"u8.ToArray(),
                Attachments = [new As4AttachmentInput("att-1@tx.example.invalid", "application/octet-stream", largePayload)],
                SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx-rsa"),
                TimeProvider = clock,
            }))
            {
                contentType = sent.ContentTypeHeader;
                wire = await sent.ToWireBytesAsync();
            }
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            int auditCalls = 0;
            bool sawSucceeded = false;
            var opts = new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx-rsa"),
                TimeProvider = clock,
                AuditCallback = ev =>
                {
                    auditCalls++;
                    sawSucceeded = ev.Succeeded;
                    throw throwAs4Exception
                        ? As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_AUDIT_THROW")
                        : new InvalidOperationException("audit sink boom");
                },
            };

            if (throwAs4Exception)
                await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                    await As4MessageValidator.ValidateAsync(new MemoryStream(wire), contentType, opts));
            else
                await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(async () =>
                    await As4MessageValidator.ValidateAsync(new MemoryStream(wire), contentType, opts));

            auditCalls.ShouldBe(1);
            sawSucceeded.ShouldBeTrue();
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // ValidateEnvelopeAsync throwing AuditCallback
            using As4ProtectedMessage envMsg = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging($"fp-env-{throwAs4Exception}@tx.example.invalid", timestamp: now),
                PMode = pMode,
                BodyInnerXmlUtf8 = "<Ping/>"u8.ToArray(),
                SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                TimeProvider = clock,
            });
            auditCalls = 0;
            sawSucceeded = false;
            if (throwAs4Exception)
                await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                    await As4MessageValidator.ValidateEnvelopeAsync(envMsg.SoapEnvelopeUtf8, opts));
            else
                await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(async () =>
                    await As4MessageValidator.ValidateEnvelopeAsync(envMsg.SoapEnvelopeUtf8, opts));
            auditCalls.ShouldBe(1);
            sawSucceeded.ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, recursive: true);
        }
    }

    [Test]
    public async Task ValidateAsync_TamperedEncryptedAttachment_StripsCryptoInnerOracleAndLeaksNoSpillFiles()
    {
        string stagingDir = Path.Combine(Path.GetTempPath(), "stx-as4-tamper-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        try
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var clock = new FixedTimeProvider(now);
            using RSA senderRsa = RSA.Create(2048);
            using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=as4-tp-s.example.invalid", senderRsa, now);
            using RSA receiverRsa = RSA.Create(2048);
            using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=as4-tp-r.example.invalid", receiverRsa, now);

            var limits = new As4Limits
            {
                InMemoryThresholdBytes = 128,
                StagingDirectory = stagingDir,
            };
            As4PMode pMode = As4PMode.CreateEDelivery115("fp-mode", compressionEnabled: false, limits: limits);

            byte[] payload = new byte[2048];
            RandomNumberGenerator.Fill(payload);
            byte[] wire;
            string contentType;
            using (As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging("fp-tamper@tx.example.invalid", timestamp: now),
                PMode = pMode,
                BodyInnerXmlUtf8 = "<Doc/>"u8.ToArray(),
                Attachments = [new As4AttachmentInput("att-t@tx.example.invalid", "application/octet-stream", payload)],
                SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx-rsa"),
                TimeProvider = clock,
            }))
            {
                contentType = sent.ContentTypeHeader;
                wire = await sent.ToWireBytesAsync();
            }
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            int marker = wire.AsSpan().LastIndexOf("application/octet-stream"u8);
            marker.ShouldBeGreaterThan(0);
            int headerEnd = wire.AsSpan(marker).IndexOf("\r\n\r\n"u8);
            headerEnd.ShouldBeGreaterThan(0);
            int tamperIdx = marker + headerEnd + 4 + 32;
            wire[tamperIdx] ^= 0xFF;

            As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(
                    new MemoryStream(wire),
                    contentType,
                    new As4ValidationOptions
                    {
                        PMode = pMode,
                        TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                        RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx-rsa"),
                        TimeProvider = clock,
                    }));
            ex.FailureKind.ShouldBe(As4FailureKind.DecryptionFailed);
            XmlSecurityException inner = ex.InnerException.ShouldBeOfType<XmlSecurityException>();
            inner.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
            inner.InnerException.ShouldBeNull();
            Directory.GetFiles(stagingDir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, recursive: true);
        }
    }

    [Test]
    public async Task As4ProtectedMessage_Dispose_ZeroesEnvelopeAndThrowsOnSubsequentAccess()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=as4-disp.example.invalid", senderRsa, now);
        As4PMode pMode = As4PMode.CreateEDelivery115(compressionEnabled: false);

        As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("fp-disp@tx.example.invalid", timestamp: now),
            PMode = pMode,
            BodyInnerXmlUtf8 = "<Secret>PHI-DISPOSE</Secret>"u8.ToArray(),
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            TimeProvider = clock,
        });

        ReadOnlyMemory<byte> envView = sent.SoapEnvelopeUtf8;
        envView.Length.ShouldBeGreaterThan(0);

        sent.Dispose();
        envView.Span.ToArray().ShouldAllBe(b => b == 0);
        Should.Throw<ObjectDisposedException>(() => _ = sent.SoapEnvelopeUtf8);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
