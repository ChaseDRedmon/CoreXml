using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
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

    [Test]
    public async Task As4SpillBuffer_PooledInMemoryAndAsyncDiskSpill_SupportsSpanAndAsyncReads()
    {
        byte[] small = RandomNumberGenerator.GetBytes(200);
        await using (var memBuf = new As4SpillBuffer(inMemoryThresholdBytes: 1024, maxBytes: 4096))
        {
            await memBuf.WriteAsync(small.AsMemory(0, 100));
            await memBuf.WriteAsync(small.AsMemory(100, 100));
            memBuf.IsSpilledToDisk.ShouldBeFalse();
            memBuf.Length.ShouldBe(200);
            memBuf.AsMemorySpanOrThrow().ToArray().ShouldBe(small);

            memBuf.Seek(0, SeekOrigin.Begin).ShouldBe(0);
            byte[] part1 = new byte[80];
            memBuf.Read(part1.AsSpan()).ShouldBe(80);
            byte[] part2 = new byte[60];
            (await memBuf.ReadAsync(part2.AsMemory())).ShouldBe(60);
            byte[] part3 = new byte[60];
#pragma warning disable CA1835 // Intentionally exercising byte[] ReadAsync override.
            (await memBuf.ReadAsync(part3, 0, part3.Length)).ShouldBe(60);
#pragma warning restore CA1835
            byte[] combined = [.. part1, .. part2, .. part3];
            combined.ShouldBe(small);

            using var copied = new MemoryStream();
            await memBuf.WritePayloadToAsync(copied);
            copied.ToArray().ShouldBe(small);
        }

        byte[] large = RandomNumberGenerator.GetBytes(90_000);
        string? spillPath;
        await using (var spillBuf = new As4SpillBuffer(inMemoryThresholdBytes: 512, maxBytes: 128 * 1024))
        {
            await spillBuf.WriteAsync(large.AsMemory(0, 400));
            spillBuf.IsSpilledToDisk.ShouldBeFalse();
            await spillBuf.WriteAsync(large.AsMemory(400));
            spillBuf.IsSpilledToDisk.ShouldBeTrue();
            spillPath = spillBuf.SpillFilePath;
            spillPath.ShouldNotBeNullOrWhiteSpace();
            File.Exists(spillPath).ShouldBeTrue();

            spillBuf.Position = 0;
            byte[] readBack = new byte[large.Length];
            int total = 0;
            while (total < readBack.Length)
            {
                int n = await spillBuf.ReadAsync(readBack.AsMemory(total, Math.Min(4096, readBack.Length - total)));
                if (n == 0) break;
                total += n;
            }
            total.ShouldBe(large.Length);
            readBack.ShouldBe(large);
        }

        File.Exists(spillPath!).ShouldBeFalse();
    }
}
