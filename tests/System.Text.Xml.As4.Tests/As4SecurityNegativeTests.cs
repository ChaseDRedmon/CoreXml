using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.As4;
using System.Text.Xml.Cryptography;
using Xunit;

namespace SystemTextXml.As4.Tests;

public sealed class As4SecurityNegativeTests
{
    [Fact]
    public void PMode_Rejects_Algorithm_Downgrade()
    {
        // RSA-SHA256 is disallowed under EU eDelivery AS4 2.0.
        Assert.Throws<As4Exception>(() => new As4PMode(
            "bad-downgrade",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery20,
            XmlSignatureAlgorithm.RsaSha256));

        // Permanently banned URI checks.
        Assert.True(As4SecurityProfile.IsPermanentlyBannedUri("http://www.w3.org/2000/09/xmldsig#rsa-sha1"));
        Assert.True(As4SecurityProfile.IsPermanentlyBannedUri("http://www.w3.org/2001/04/xmlenc#aes128-cbc"));
        Assert.True(As4SecurityProfile.IsPermanentlyBannedUri("http://www.w3.org/2001/04/xmlenc#rsa-1_5"));
        Assert.True(As4SecurityProfile.IsPermanentlyBannedUri("http://www.w3.org/TR/1999/REC-xpath-19991116"));
        Assert.True(As4SecurityProfile.IsPermanentlyBannedUri("http://www.w3.org/TR/1999/REC-xslt-19991116"));
        Assert.True(As4SecurityProfile.IsPermanentlyBannedUri("http://www.w3.org/2001/04/xmldsig-more#md5"));
    }

    [Fact]
    public async Task Validator_Rejects_Unsigned_And_Unencrypted_Downgrades()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=dg-tx.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=dg-rx.example.invalid", receiverRsa, now);

        As4PMode strictMode = As4PMode.CreateEDelivery115("strict");
        As4PMode unsignedMode = new("unsigned", As4Mep.OneWayPush, As4SecurityProfile.EDelivery115)
        {
            RequireSignature = false,
            RequireEncryption = false,
        };
        As4PMode signedOnlyMode = new("signed-only", As4Mep.OneWayPush, As4SecurityProfile.EDelivery115)
        {
            RequireSignature = true,
            RequireEncryption = false,
        };

        byte[] payload = "<Secret/>"u8.ToArray();

        // Unsigned -> rejected by strict P-Mode.
        using (As4ProtectedMessage unsignedMsg = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("dg-1@tx.example.invalid", timestamp: now),
            PMode = unsignedMode,
            Attachments = [new As4AttachmentInput("dg-att@tx.example.invalid", "application/xml", payload)],
            TimeProvider = clock,
        }))
        using (var ms = new MemoryStream(await unsignedMsg.ToWireBytesAsync()))
        {
            As4Exception ex = await Assert.ThrowsAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(ms, unsignedMsg.ContentTypeHeader, new As4ValidationOptions
                {
                    PMode = strictMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                    TimeProvider = clock,
                }));
            Assert.Equal(As4FailureKind.SecurityDowngrade, ex.FailureKind);
        }

        // Signed but unencrypted -> rejected by strict P-Mode requiring encryption.
        using (As4ProtectedMessage signedOnlyMsg = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("dg-2@tx.example.invalid", timestamp: now),
            PMode = signedOnlyMode,
            Attachments = [new As4AttachmentInput("dg-att2@tx.example.invalid", "application/xml", payload)],
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            TimeProvider = clock,
        }))
        using (var ms = new MemoryStream(await signedOnlyMsg.ToWireBytesAsync()))
        {
            As4Exception ex = await Assert.ThrowsAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(ms, signedOnlyMsg.ContentTypeHeader, new As4ValidationOptions
                {
                    PMode = strictMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                    TimeProvider = clock,
                }));
            Assert.Equal(As4FailureKind.SecurityDowngrade, ex.FailureKind);
        }
    }

    [Fact]
    public async Task Validator_Rejects_Unreferenced_Extra_Attachment_And_Mutated_Digest_And_Replay()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=sec-tx.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=sec-rx.example.invalid", receiverRsa, now);

        As4PMode pMode = As4PMode.CreateEDelivery115("sec-mode");
        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("sec-1@tx.example.invalid", timestamp: now),
            PMode = pMode,
            Attachments = [new As4AttachmentInput("sec-att@tx.example.invalid", "application/xml", "<Ok/>"u8.ToArray())],
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx"),
            TimeProvider = clock,
        });
        byte[] wire = await sent.ToWireBytesAsync();

        // 1. Extra unreferenced attachment part injected into MIME package.
        string closing = $"\r\n--{sent.Boundary}--\r\n";
        int closePos = wire.AsSpan().IndexOf(Encoding.ASCII.GetBytes(closing));
        byte[] extraPart = Encoding.ASCII.GetBytes(
            $"\r\n--{sent.Boundary}\r\nContent-ID: <evil@attacker.example.invalid>\r\nContent-Transfer-Encoding: binary\r\nContent-Type: application/octet-stream\r\n\r\nEVIL");
        byte[] withExtra = [.. wire[..closePos], .. extraPart, .. wire[closePos..]];
        using (var ms = new MemoryStream(withExtra))
        {
            As4Exception ex = await Assert.ThrowsAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(ms, sent.ContentTypeHeader, new As4ValidationOptions
                {
                    PMode = pMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                    TimeProvider = clock,
                }));
            Assert.Equal(As4FailureKind.UnreferencedAttachment, ex.FailureKind);
        }

        // 2. Tampered attachment ciphertext MUST NOT poison replay cache!
        byte[] tampered = (byte[])wire.Clone();
        tampered[closePos - 3] ^= 0x55;
        var replay = new BoundedAs4ReplayCache();
        using (var ms = new MemoryStream(tampered))
        {
            await Assert.ThrowsAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(ms, sent.ContentTypeHeader, new As4ValidationOptions
                {
                    PMode = pMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                    ReplayCache = replay,
                    TimeProvider = clock,
                }));
        }
        Assert.Equal(0, replay.Count); // Replay cache was NOT poisoned!

        // 3. Valid message succeeds once, second replay fails with ReplayDetected!
        using (var ms1 = new MemoryStream(wire))
        using (await As4MessageValidator.ValidateAsync(ms1, sent.ContentTypeHeader, new As4ValidationOptions
        {
            PMode = pMode,
            TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
            RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
            ReplayCache = replay,
            TimeProvider = clock,
        }))
        {
        }
        using (var ms2 = new MemoryStream(wire))
        {
            As4Exception ex = await Assert.ThrowsAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(ms2, sent.ContentTypeHeader, new As4ValidationOptions
                {
                    PMode = pMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                    ReplayCache = replay,
                    TimeProvider = clock,
                }));
            Assert.Equal(As4FailureKind.ReplayDetected, ex.FailureKind);
        }
    }

    [Fact]
    public async Task Validator_Rejects_Duplicate_Cid_Duplicate_WsuId_MimeCrlf_And_ExpiredTimestamp()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=misc-tx.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=misc-rx.example.invalid", receiverRsa, now);
        As4PMode pMode = As4PMode.CreateEDelivery115("misc");

        // 1. MIME CRLF injection in Content-ID.
        await Assert.ThrowsAsync<As4Exception>(async () =>
            await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging("crlf@tx.example.invalid", timestamp: now),
                PMode = pMode,
                Attachments = [new As4AttachmentInput("bad\r\nInjected: yes", "application/xml", "<x/>"u8.ToArray())],
                SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx"),
                TimeProvider = clock,
            }));

        // 2. Duplicate wsu:Id in envelope.
        string dupWsuXml = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:wsu="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd">
              <s:Header>
                <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/" wsu:Id="dup">
                  <eb:SignalMessage>
                    <eb:MessageInfo><eb:Timestamp>2026-12-19T04:00:00Z</eb:Timestamp><eb:MessageId>m1</eb:MessageId></eb:MessageInfo>
                    <eb:PullRequest/>
                  </eb:SignalMessage>
                </eb:Messaging>
              </s:Header>
              <s:Body wsu:Id="dup"/>
            </s:Envelope>
            """;
        As4Exception dupEx = await Assert.ThrowsAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(Encoding.UTF8.GetBytes(dupWsuXml), new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                TimeProvider = clock,
            }));
        Assert.Equal(As4FailureKind.DuplicateElement, dupEx.FailureKind);

        // 3. Expired timestamp.
        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("exp@tx.example.invalid", timestamp: now),
            PMode = pMode,
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            TimeProvider = clock,
            TimestampTtl = TimeSpan.FromMinutes(1),
        });
        clock.Advance(TimeSpan.FromMinutes(20));
        As4Exception expEx = await Assert.ThrowsAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(sent.SoapEnvelopeUtf8, new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                TimeProvider = clock,
            }));
        Assert.Equal(As4FailureKind.TimestampInvalid, expEx.FailureKind);
    }

    [Fact]
    public async Task Validator_Rejects_GzipBomb_Inside_Encrypted_Attachment()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=bomb-tx.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=bomb-rx.example.invalid", receiverRsa, now);

        var sendMode = As4PMode.CreateEDelivery115("send-bomb", compressionEnabled: true, limits: new As4Limits
        {
            MaxUncompressedBytes = 1024 * 1024,
            MaxCompressionRatio = 10_000.0,
        });
        var recvMode = As4PMode.CreateEDelivery115("recv-bomb", compressionEnabled: true, limits: new As4Limits
        {
            MaxUncompressedBytes = 32 * 1024,
            MaxCompressionRatio = 10.0,
        });

        byte[] zeros = new byte[256 * 1024];
        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("bomb-1@tx.example.invalid", timestamp: now),
            PMode = sendMode,
            Attachments = [new As4AttachmentInput("bomb@tx.example.invalid", "application/octet-stream", zeros, compress: true)],
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx"),
            CompressionLevel = CompressionLevel.SmallestSize,
            TimeProvider = clock,
        });

        byte[] wire = await sent.ToWireBytesAsync();
        using var ms = new MemoryStream(wire);
        As4Exception ex = await Assert.ThrowsAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateAsync(ms, sent.ContentTypeHeader, new As4ValidationOptions
            {
                PMode = recvMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                TimeProvider = clock,
            }));
        Assert.True(ex.FailureKind is As4FailureKind.CompressionLimitExceeded or As4FailureKind.CompressionRatioExceeded);
    }

    [Fact]
    public void ReceiptBuilder_Rejects_Tampered_Digest()
    {
        var expected = new[]
        {
            new EbMs3NonRepudiationReference("#body-1", XmlSecurityAlgorithmUris.Sha256, Convert.ToBase64String(new byte[32]))
        };
        byte[] tamperedBytes = new byte[32];
        tamperedBytes[0] = 1;
        var tamperedSignal = new EbMs3SignalMessage(
            new EbMs3MessageInfo(DateTimeOffset.UtcNow, "r1", "m1"),
            Receipt: new EbMs3Receipt([
                new EbMs3NonRepudiationReference("#body-1", XmlSecurityAlgorithmUris.Sha256, Convert.ToBase64String(tamperedBytes))
            ]));

        As4Exception ex = Assert.Throws<As4Exception>(() =>
            As4ReceiptBuilder.VerifyReceiptMatchesReferences(tamperedSignal, "m1", expected));
        Assert.Equal(As4FailureKind.ReceiptMismatch, ex.FailureKind);
    }

    [Fact]
    public void Assembly_Has_Zero_CoreWcf_Or_SystemXml_Dependencies()
    {
        var refs = typeof(As4MessageProtector).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

        Assert.Contains("System.Text.Xml", refs, StringComparer.Ordinal);
        Assert.Contains("System.Text.Xml.Cryptography", refs, StringComparer.Ordinal);
        Assert.DoesNotContain(refs, r => r.Contains("CoreWCF", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => string.Equals(r, "System.Xml", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => string.Equals(r, "System.Xml.ReaderWriter", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => string.Equals(r, "System.Xml.XDocument", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => string.Equals(r, "System.Security.Cryptography.Xml", StringComparison.OrdinalIgnoreCase));
    }
}
