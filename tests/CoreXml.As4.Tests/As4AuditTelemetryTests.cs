using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.As4.Tests;

public sealed class As4AuditTelemetryTests
{
    private const string SentinelMessageId = "phi-secret-msg-999-88-7777@tx.example.invalid";

    [Test]
    public async Task As4Validation_EmitsPrivacySafeAuditEvents_WithoutRawMessageIdOrPayload()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=audit-sender.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=audit-rx.example.invalid", receiverRsa, now);
        As4PMode pMode = As4PMode.CreateEDelivery115(compressionEnabled: false);

        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging(SentinelMessageId, timestamp: now),
            PMode = pMode,
            BodyInnerXmlUtf8 = "<ClinicalPayload>PHI-RECORD-42</ClinicalPayload>"u8.ToArray(),
            Attachments = [new As4AttachmentInput("doc-1@tx.example.invalid", "application/xml", Encoding.UTF8.GetBytes("<Record>PHI-RECORD-42</Record>"))],
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx-rsa"),
            TimeProvider = clock,
        });
        byte[] wire = await sent.ToWireBytesAsync();

        var events = new List<XmlSecurityAuditEvent>();
        var opts = new As4ValidationOptions
        {
            PMode = pMode,
            TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
            RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx-rsa"),
            ReplayCache = new BoundedAs4ReplayCache(),
            TimeProvider = clock,
            AuditCallback = events.Add,
        };

        using (await As4MessageValidator.ValidateAsync(new MemoryStream(wire), sent.ContentTypeHeader, opts))
        {
        }

        await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateAsync(new MemoryStream(wire), sent.ContentTypeHeader, opts));

        events.Count.ShouldBe(2);
        events[0].Component.ShouldBe("as4");
        events[0].Operation.ShouldBe("validate");
        events[0].Succeeded.ShouldBeTrue();
        events[0].Stage.ShouldBe("accepted");
        events[0].AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaSha256);
        events[0].SecurityTier.ShouldNotBeNull();
        events[0].ReplayKeyHashSha256.ShouldBe(BoundedXmlReplayCache.ComputeHashedKey("as4:message", SentinelMessageId));
        events[0].ReplayKeyHashSha256!.ShouldNotContain(SentinelMessageId);

        events[1].Succeeded.ShouldBeFalse();
        events[1].Stage.ShouldBe("replay");
        events[1].FailureCode.ShouldBe("AS4_REPLAY_DETECTED");

        foreach (XmlSecurityAuditEvent ev in events)
        {
            (ev.FailureCode ?? string.Empty).ShouldNotContain("PHI-RECORD-42");
            (ev.ReplayKeyHashSha256 ?? string.Empty).ShouldNotContain(SentinelMessageId);
        }
    }
}
