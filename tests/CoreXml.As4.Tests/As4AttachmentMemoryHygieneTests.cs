using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.As4;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.As4.Tests;

public sealed class As4AttachmentMemoryHygieneTests
{
    [Test]
    public async Task ProtectAndValidate_EncryptedAttachments_DirectMemoryAndDiskSpilledCompressed_RoundTrip()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=hygiene-sender.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=hygiene-rx.example.invalid", receiverRsa, now);

        var pMode = new As4PMode(
            "edelivery-hygiene",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery115,
            XmlSignatureAlgorithm.RsaPssSha256,
            XmlDigestAlgorithm.Sha256,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes128Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            CompressionEnabled = true,
            Limits = new As4Limits
            {
                InMemoryThresholdBytes = 16,
                MaxAttachmentBytes = 1024 * 1024,
                MaxUncompressedBytes = 1024 * 1024,
            },
        };

        byte[] directPayload = Encoding.UTF8.GetBytes("<Small>direct-span-encrypt</Small>");
        byte[] directCopy = directPayload.ToArray();
        byte[] spilledPayload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<Row>disk-spilled-compress-encrypt</Row>", 200)));

        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("hygiene-1@tx.example.invalid", timestamp: now),
            PMode = pMode,
            Attachments =
            [
                new As4AttachmentInput("direct@tx.example.invalid", "application/xml", directPayload, compress: false),
                new As4AttachmentInput("spilled@tx.example.invalid", "application/xml", spilledPayload, compress: true),
            ],
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx-hygiene"),
            TimeProvider = clock,
        });

        // Caller's ReadOnlyMemory<byte> must NOT be zeroed when passed directly as Span.
        directPayload.ShouldBe(directCopy);

        byte[] wire = await sent.ToWireBytesAsync();
        using var wireStream = new NonSeekableStream(wire);
        using As4ValidatedMessage received = await As4MessageValidator.ValidateAsync(
            wireStream,
            sent.ContentTypeHeader,
            new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx-hygiene"),
                TimeProvider = clock,
            });

        received.Attachments.Count.ShouldBe(2);
        received.Attachments[0].ToArray().ShouldBe(directCopy);
        received.Attachments[1].ToArray().ShouldBe(spilledPayload);
    }
}
