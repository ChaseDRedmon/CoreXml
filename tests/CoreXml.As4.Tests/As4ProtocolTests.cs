using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.As4.Tests;

public sealed class As4ProtocolTests
{
    [Test]
    public async Task EDelivery115_OneWayPush_RsaSha256_RoundTrip_With_SignedNrrReceipt()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=sender.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=receiver.example.invalid", receiverRsa, now);

        As4PMode pMode = As4PMode.CreateEDelivery115(compressionEnabled: false);
        byte[] payload = Encoding.UTF8.GetBytes("<Order xmlns=\"urn:example:order\"><Id>ORD-100</Id></Order>");
        byte[] body = "<Meta xmlns=\"urn:example:meta\"><Note>hi</Note></Meta>"u8.ToArray();

        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("push-1@tx.example.invalid", timestamp: now),
            PMode = pMode,
            BodyInnerXmlUtf8 = body,
            Attachments = [new As4AttachmentInput("doc-1@tx.example.invalid", "application/xml", payload)],
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx-rsa"),
            TimeProvider = clock,
        });

        byte[] wire = await sent.ToWireBytesAsync();
        Encoding.UTF8.GetString(wire).ShouldNotContain("ORD-100",Shouldly.Case.Sensitive);

        var replay = new BoundedAs4ReplayCache();
        using var wireStream = new NonSeekableStream(wire);
        using As4ValidatedMessage received = await As4MessageValidator.ValidateAsync(
            wireStream,
            sent.ContentTypeHeader,
            new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx-rsa"),
                ReplayCache = replay,
                TimeProvider = clock,
            });

        received.WasSigned.ShouldBeTrue();
        received.WasEncrypted.ShouldBeTrue();
        received.Attachments.ShouldHaveSingleItem();
        received.Attachments[0].ToArray().ShouldBe(payload);
        received.VerifiedReferences.Count.ShouldBe(4); // Messaging + Body + Timestamp + cid:

        // Pre-canceled token cancels immediately before signing receipt.
        using var canceledCts = new CancellationTokenSource();
        await canceledCts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(            async () => await As4ReceiptBuilder.BuildReceiptSoapAsync(
                received,
                "rcpt-cancel@rx.example.invalid",
                pMode,
                signingCredentials: XmlSigningCredentials.FromCertificate(receiverCert),
                timeProvider: clock,
                cancellationToken: canceledCts.Token));

        // Build and verify signed NRR receipt.
        byte[] receiptSoap = await As4ReceiptBuilder.BuildReceiptSoapAsync(
            received,
            "rcpt-1@rx.example.invalid",
            pMode,
            signingCredentials: XmlSigningCredentials.FromCertificate(receiverCert),
            timeProvider: clock);

        using As4ValidatedMessage validatedReceipt = await As4MessageValidator.ValidateEnvelopeAsync(
            receiptSoap,
            new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([receiverCert], timeProvider: clock),
                TimeProvider = clock,
            });

        As4ReceiptBuilder.VerifyReceiptMatchesReferences(
            validatedReceipt.Messaging.SignalMessage!,
            "push-1@tx.example.invalid",
            received.VerifiedReferences);
    }

    [Test]
    public async Task EDelivery115_RsaPss_Aes128Gcm_GzipCompressed_EnforcesAs4Section31Order()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=pss-sender.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=pss-rx.example.invalid", receiverRsa, now);

        var pMode = new As4PMode(
            "edelivery-1.15-pss",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery115,
            XmlSignatureAlgorithm.RsaPssSha256,
            XmlDigestAlgorithm.Sha256,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes128Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            CompressionEnabled = true,
        };

        byte[] payload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<Item>compressible-as4-payload</Item>", 1000)));
        byte[] expectedUncompressedDigest = SHA256.HashData(payload);

        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("pss-gz-1@tx.example.invalid", timestamp: now),
            PMode = pMode,
            Attachments = [new As4AttachmentInput("gz-1@tx.example.invalid", "application/xml", payload, compress: true)],
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx-pss"),
            TimeProvider = clock,
        });

        byte[] wire = await sent.ToWireBytesAsync();
        (wire.Length < payload.Length).ShouldBeTrue(); // Proves compression occurred before encryption.

        using var wireStream = new MemoryStream(wire);
        using As4ValidatedMessage received = await As4MessageValidator.ValidateAsync(
            wireStream,
            sent.ContentTypeHeader,
            new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx-pss"),
                TimeProvider = clock,
            });

        As4VerifiedAttachment att = received.Attachments.ShouldHaveSingleItem();
        att.WasCompressed.ShouldBeTrue();
        att.WasEncrypted.ShouldBeTrue();
        att.ContentType.ShouldBe("application/xml");
        att.ToArray().ShouldBe(payload);

        // Digest inside ds:Reference MUST match UNCOMPRESSED payload bytes (AS4 §3.1)!
        EbMs3NonRepudiationReference cidRef = received.VerifiedReferences.Where(r => string.Equals(r.Uri, "cid:gz-1@tx.example.invalid", StringComparison.Ordinal)).ShouldHaveSingleItem();
        Convert.FromBase64String(cidRef.DigestValueBase64).ShouldBe(expectedUncompressedDigest);
    }

    [Test]
    public async Task EDelivery20_EcdsaP256_EcdhEsHkdf_Aes128And256Gcm_RoundTrip()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using ECDsa senderEc = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 senderCert = As4TestFixtures.CreateEcCert("CN=ec-sender.example.invalid", senderEc, now);
        using ECDiffieHellman rxEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

        foreach (var (encAlg, kmAlg) in new[]
        {
            (XmlContentEncryptionAlgorithm.Aes256Gcm, XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap),
            (XmlContentEncryptionAlgorithm.Aes128Gcm, XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap),
        })
        {
            var pMode = new As4PMode(
                $"v2-{encAlg}",
                As4Mep.OneWayPush,
                As4SecurityProfile.EDelivery20,
                XmlSignatureAlgorithm.EcdsaSha256,
                XmlDigestAlgorithm.Sha256,
                XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                encAlg,
                kmAlg)
            {
                CompressionEnabled = true,
            };

            byte[] payload = Encoding.UTF8.GetBytes($"<V2Payload alg=\"{encAlg}\">{new string('Z', 2048)}</V2Payload>");
            using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging($"v2-{encAlg}@tx.example.invalid", timestamp: now),
                PMode = pMode,
                Attachments = [new As4AttachmentInput("v2-att@tx.example.invalid", "application/xml", payload)],
                SigningCredentials = XmlSigningCredentials.FromEcdsa(senderEc, senderCert),
                EncryptionRecipient = XmlEncryptionRecipient.FromEcdhPublicKey(rxEcdh, "rx-ecdh"),
                TimeProvider = clock,
            });

            byte[] wire = await sent.ToWireBytesAsync();
            using var ms = new MemoryStream(wire);
            using As4ValidatedMessage received = await As4MessageValidator.ValidateAsync(
                ms,
                sent.ContentTypeHeader,
                new As4ValidationOptions
                {
                    PMode = pMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                    KeyAgreementDecryptionKeyResolver = StaticEcdhDecryptionKeyResolver.FromEcdh(rxEcdh, "rx-ecdh"),
                    TimeProvider = clock,
                });

            received.Attachments[0].ToArray().ShouldBe(payload);
        }
    }

    [Test]
    public async Task OneWayPull_And_TwoWayMeps_RoundTrip()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=mep-a.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=mep-b.example.invalid", receiverRsa, now);

        // One-Way Pull: PullRequest signal + pulled UserMessage.
        As4PMode pullMode = As4PMode.CreateEDelivery115("pull-mode", As4Mep.OneWayPull);
        var pullSignal = new EbMs3Messaging(SignalMessage: new EbMs3SignalMessage(
            new EbMs3MessageInfo(now, "pull-req-1@b.example.invalid"),
            PullRequest: new EbMs3PullRequest(As4Namespaces.DefaultMpc)));
        using As4ProtectedMessage sentPull = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = pullSignal,
            PMode = pullMode,
            SigningCredentials = XmlSigningCredentials.FromCertificate(receiverCert),
            TimeProvider = clock,
        });
        using As4ValidatedMessage valPull = await As4MessageValidator.ValidateEnvelopeAsync(
            sentPull.SoapEnvelopeUtf8,
            new As4ValidationOptions { PMode = pullMode, TrustPolicy = new PinnedCertificateTrustPolicy([receiverCert], timeProvider: clock), TimeProvider = clock });
        valPull.Messaging.SignalMessage!.PullRequest!.Mpc.ShouldBe(As4Namespaces.DefaultMpc);

        // Two-Way Sync & Async.
        foreach (As4Mep mep in new[] { As4Mep.TwoWaySync, As4Mep.TwoWayAsync })
        {
            As4PMode mode = As4PMode.CreateEDelivery115($"mep-{mep}", mep);
            using As4ProtectedMessage req = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging($"req-{mep}@a.example.invalid", timestamp: now),
                PMode = mode,
                BodyInnerXmlUtf8 = "<Query/>"u8.ToArray(),
                SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                TimeProvider = clock,
            });
            using As4ValidatedMessage valReq = await As4MessageValidator.ValidateEnvelopeAsync(
                req.SoapEnvelopeUtf8,
                new As4ValidationOptions { PMode = mode, TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock), TimeProvider = clock });

            using As4ProtectedMessage resp = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging($"resp-{mep}@b.example.invalid", refToMessageId: $"req-{mep}@a.example.invalid", timestamp: now),
                PMode = mode,
                BodyInnerXmlUtf8 = "<Answer/>"u8.ToArray(),
                SigningCredentials = XmlSigningCredentials.FromCertificate(receiverCert),
                TimeProvider = clock,
            });
            using As4ValidatedMessage valResp = await As4MessageValidator.ValidateEnvelopeAsync(
                resp.SoapEnvelopeUtf8,
                new As4ValidationOptions { PMode = mode, TrustPolicy = new PinnedCertificateTrustPolicy([receiverCert], timeProvider: clock), TimeProvider = clock });

            valResp.Messaging.UserMessage!.MessageInfo.RefToMessageId.ShouldBe($"req-{mep}@a.example.invalid");
        }
    }

    [Test]
    public async Task OutOfOrder_NonSeekable_SwA_Streaming_And_BoundedDiskSpill_CleansUp()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=ooo-tx.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=ooo-rx.example.invalid", receiverRsa, now);

        var limits = new As4Limits { InMemoryThresholdBytes = 1024 }; // Force spill for 64 KiB payload
        As4PMode pMode = As4PMode.CreateEDelivery115("spill-mode", compressionEnabled: false, limits: limits);
        byte[] payload = RandomNumberGenerator.GetBytes(64 * 1024);

        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("ooo-1@tx.example.invalid", timestamp: now),
            PMode = pMode,
            Attachments = [new As4AttachmentInput("att-ooo@tx.example.invalid", "application/octet-stream", payload)],
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx-ooo"),
            TimeProvider = clock,
        });
        sent.HasDiskSpilledAttachment.ShouldBeTrue();

        // Manually assemble an OUT-OF-ORDER SwA package where the attachment part arrives BEFORE the SOAP root part!
        byte[] wire = await sent.ToWireBytesAsync();
        string boundary = sent.Boundary;
        string sep = $"--{boundary}\r\n";
        byte[] sepBytes = Encoding.ASCII.GetBytes(sep);
        int firstPartStart = wire.AsSpan().IndexOf(sepBytes);
        int secondPartStart = firstPartStart + sepBytes.Length + wire.AsSpan(firstPartStart + sepBytes.Length).IndexOf(sepBytes);
        int closingIdx = wire.AsSpan().IndexOf(Encoding.ASCII.GetBytes($"\r\n--{boundary}--"));
        byte[] soapPart = wire[firstPartStart..secondPartStart];
        byte[] attPart = wire[secondPartStart..closingIdx];

        using var reorderedMs = new MemoryStream();
        reorderedMs.Write(attPart);
        reorderedMs.Write("\r\n"u8);
        reorderedMs.Write(soapPart);
        reorderedMs.Write(Encoding.ASCII.GetBytes($"--{boundary}--\r\n"));
        byte[] reorderedWire = reorderedMs.ToArray();

        string stagingDir = Path.Combine(Path.GetTempPath(), "stx-as4-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        string? spillPath;
        ReadOnlyMemory<byte> capturedBody;
        try
        {
            using (var nonSeekable = new NonSeekableStream(reorderedWire, maxReadChunk: 1024))
            using (As4ValidatedMessage received = await As4MessageValidator.ValidateAsync(
                nonSeekable,
                sent.ContentTypeHeader,
                new As4ValidationOptions
                {
                    PMode = As4PMode.CreateEDelivery115(
                        "spill-mode",
                        compressionEnabled: false,
                        limits: new As4Limits
                        {
                            InMemoryThresholdBytes = pMode.Limits.InMemoryThresholdBytes,
                            MaxAttachmentBytes = pMode.Limits.MaxAttachmentBytes,
                            StagingDirectory = stagingDir,
                        }),
                    TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx-ooo"),
                    TimeProvider = clock,
                }))
            {
                As4VerifiedAttachment att = received.Attachments.ShouldHaveSingleItem();
                att.IsSpilledToDisk.ShouldBeTrue();
                spillPath = att.SpillFilePath;
                spillPath.ShouldNotBeNull();
                Path.GetDirectoryName(spillPath).ShouldBe(stagingDir);
                File.Exists(spillPath).ShouldBeTrue();
                ShouldlyTestExtensions.ShouldThrowExact<IOException>(() =>
                    new FileStream(spillPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite));
                att.ToArray().ShouldBe(payload);
                capturedBody = received.BodyElementUtf8;
                capturedBody.Length.ShouldBeGreaterThan(0);
            }

            // Spill file MUST be deleted deterministically on Dispose() and body bytes zeroed!
            File.Exists(spillPath).ShouldBeFalse();
            Directory.GetFiles(stagingDir).ShouldBeEmpty();
            foreach (byte b in capturedBody.Span)
                b.ShouldBe((byte)0);
        }
        finally
        {
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, recursive: true);
        }
    }

    [Test]
    public async Task EDelivery20_Ed25519_X25519_FailClosedByDefault_And_WorkWithCustomProviders()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using ECDsa certKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 cert = As4TestFixtures.CreateEcCert("CN=curve25519.example.invalid", certKey, now);
        using ECDiffieHellman dummyEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

        var pMode = new As4PMode(
            "curve25519-mode",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery20Curve25519);
        byte[] payload = Encoding.UTF8.GetBytes("<Curve25519Test/>");

        var edProvider = new TestEd25519SignatureProvider(RandomNumberGenerator.GetBytes(32));
        var xProvider = new TestX25519KeyAgreementProvider();

        // 1. Without custom providers -> MUST fail closed with UnsupportedProvider!
        As4Exception sendEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging("c25519-fail@tx.example.invalid", timestamp: now),
                PMode = pMode,
                Attachments = [new As4AttachmentInput("c-att@tx.example.invalid", "application/xml", payload)],
                SigningCredentials = XmlSigningCredentials.FromEcdsa(certKey, cert),
                EncryptionRecipient = XmlEncryptionRecipient.FromEcdhPublicKey(dummyEcdh, "rx-x25519"),
                TimeProvider = clock,
            }));
        sendEx.FailureKind.ShouldBe(As4FailureKind.UnsupportedProvider);

        // 2. With pluggable custom providers -> succeeds end-to-end!
        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("c25519-ok@tx.example.invalid", timestamp: now),
            PMode = pMode,
            Attachments = [new As4AttachmentInput("c-att@tx.example.invalid", "application/xml", payload)],
            SigningCredentials = XmlSigningCredentials.FromCustomProvider(edProvider, cert),
            EncryptionRecipient = XmlEncryptionRecipient.FromEcdhPublicKey(dummyEcdh, "rx-x25519"),
            CustomSignatureProvider = edProvider,
            KeyAgreementProvider = xProvider,
            TimeProvider = clock,
        });

        byte[] wire = await sent.ToWireBytesAsync();

        // 3. Receive without custom providers -> MUST fail closed with UnsupportedProvider!
        using (var noProviderStream = new MemoryStream(wire))
        {
            As4Exception recvEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(
                    noProviderStream,
                    sent.ContentTypeHeader,
                    new As4ValidationOptions
                    {
                        PMode = pMode,
                        TrustPolicy = new PinnedCertificateTrustPolicy([cert], timeProvider: clock),
                        KeyAgreementDecryptionKeyResolver = new DummyKeyAgreementResolver(dummyEcdh),
                        TimeProvider = clock,
                    }));
            recvEx.FailureKind.ShouldBe(As4FailureKind.UnsupportedProvider);
        }

        // 4. Receive WITH custom providers -> verifies cleanly!
        using (var okStream = new MemoryStream(wire))
        using (As4ValidatedMessage received = await As4MessageValidator.ValidateAsync(
            okStream,
            sent.ContentTypeHeader,
            new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new TestEd25519TrustPolicy(cert),
                KeyAgreementDecryptionKeyResolver = new DummyKeyAgreementResolver(dummyEcdh),
                CustomSignatureProvider = edProvider,
                KeyAgreementProvider = xProvider,
                TimeProvider = clock,
            }))
        {
            received.Attachments[0].ToArray().ShouldBe(payload);
        }
    }

    [Test]
    public async Task ValidationOptions_DefaultReplayCache_AndAsyncAdapter_FailClosed()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=sender-replay.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=receiver-replay.example.invalid", receiverRsa, now);
        As4PMode pMode = As4PMode.CreateEDelivery115(compressionEnabled: false);

        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("replay-default@tx.example.invalid", timestamp: now),
            PMode = pMode,
            BodyInnerXmlUtf8 = "<Meta/>"u8.ToArray(),
            Attachments = [new As4AttachmentInput("att-r@tx.example.invalid", "application/xml", "<Payload/>"u8.ToArray())],
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx-rsa"),
            TimeProvider = clock,
        });
        byte[] wire = await sent.ToWireBytesAsync();

        // Default As4ValidationOptions must populate a bounded replay cache (fail closed instead of null).
        var defaultOpts = new As4ValidationOptions
        {
            PMode = pMode,
            TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
            RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx-rsa"),
            TimeProvider = clock,
        };
        defaultOpts.ReplayCache.ShouldNotBeNull();

        using (var first = new MemoryStream(wire))
        using (await As4MessageValidator.ValidateAsync(first, sent.ContentTypeHeader, defaultOpts))
        {
        }

        using (var second = new MemoryStream(wire))
        {
            As4Exception replayEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(second, sent.ContentTypeHeader, defaultOpts));
            replayEx.FailureKind.ShouldBe(As4FailureKind.ReplayDetected);
            replayEx.FailureCode.ShouldBe("AS4_REPLAY_DETECTED");
        }

        // Async-only IXmlAsyncReplayCache bridged via AsyncAs4ReplayCacheAdapter executes non-blocking.
        var asyncOnly = new AsyncOnlyAs4ReplayCache(new BoundedXmlReplayCache(maxEntries: 1));
        var adapter = new AsyncAs4ReplayCacheAdapter(asyncOnly, clock);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => adapter.TryAccept("sync-fail", now, now.AddMinutes(5)));

        var asyncOpts = new As4ValidationOptions
        {
            PMode = pMode,
            TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
            RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx-rsa"),
            ReplayCache = adapter,
            TimeProvider = clock,
        };

        using (var third = new MemoryStream(wire))
        using (await As4MessageValidator.ValidateAsync(third, sent.ContentTypeHeader, asyncOpts))
        {
        }
        asyncOnly.AsyncCalls.ShouldBe(1);

        // Replay rejected
        using (var fourth = new MemoryStream(wire))
        {
            As4Exception replayEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(fourth, sent.ContentTypeHeader, asyncOpts));
            replayEx.FailureKind.ShouldBe(As4FailureKind.ReplayDetected);
            replayEx.FailureCode.ShouldBe("AS4_REPLAY_DETECTED");
        }

        // Throwing cache fails closed with AS4_REPLAY_CACHE_UNAVAILABLE
        var throwingOpts = new As4ValidationOptions
        {
            PMode = pMode,
            TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
            RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx-rsa"),
            ReplayCache = new AsyncAs4ReplayCacheAdapter(new ThrowingAsyncReplayCache(), clock),
            TimeProvider = clock,
        };
        using (var fifth = new MemoryStream(wire))
        {
            As4Exception failEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(fifth, sent.ContentTypeHeader, throwingOpts));
            failEx.FailureKind.ShouldBe(As4FailureKind.ReplayDetected);
            failEx.FailureCode.ShouldBe("AS4_REPLAY_CACHE_UNAVAILABLE");
        }
    }

    private sealed class AsyncOnlyAs4ReplayCache(BoundedXmlReplayCache inner) : IXmlAsyncReplayCache
    {
        public int AsyncCalls { get; private set; }

        public async ValueTask<XmlReplayCheckOutcome> CheckAndRecordAsync(
            string replayKey,
            DateTimeOffset expiresAtUtc,
            DateTimeOffset nowUtc,
            CancellationToken cancellationToken = default)
        {
            AsyncCalls++;
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return inner.CheckAndRecord(replayKey, expiresAtUtc, nowUtc);
        }
    }

    private sealed class ThrowingAsyncReplayCache : IXmlAsyncReplayCache
    {
        public ValueTask<XmlReplayCheckOutcome> CheckAndRecordAsync(
            string replayKey,
            DateTimeOffset expiresAtUtc,
            DateTimeOffset nowUtc,
            CancellationToken cancellationToken = default) =>
            throw new IOException("Simulated distributed replay store outage.");
    }
}
