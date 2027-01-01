using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.As4.Tests;

public sealed class As4SecurityNegativeTests
{
    [Test]
    public void PMode_Rejects_Algorithm_Downgrade()
    {
        // RSA-SHA256 is disallowed under EU eDelivery AS4 2.0.
        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() => new As4PMode(
            "bad-downgrade",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery20,
            XmlSignatureAlgorithm.RsaSha256));

        // Permanently banned URI checks.
        As4SecurityProfile.IsPermanentlyBannedUri("http://www.w3.org/2000/09/xmldsig#rsa-sha1").ShouldBeTrue();
        As4SecurityProfile.IsPermanentlyBannedUri("http://www.w3.org/2001/04/xmlenc#aes128-cbc").ShouldBeTrue();
        As4SecurityProfile.IsPermanentlyBannedUri("http://www.w3.org/2001/04/xmlenc#rsa-1_5").ShouldBeTrue();
        As4SecurityProfile.IsPermanentlyBannedUri("http://www.w3.org/TR/1999/REC-xpath-19991116").ShouldBeTrue();
        As4SecurityProfile.IsPermanentlyBannedUri("http://www.w3.org/TR/1999/REC-xslt-19991116").ShouldBeTrue();
        As4SecurityProfile.IsPermanentlyBannedUri("http://www.w3.org/2002/06/xmldsig-filter2").ShouldBeTrue();
        As4SecurityProfile.IsPermanentlyBannedUri("http://www.w3.org/2001/04/xmldsig-more#md5").ShouldBeTrue();
    }

    [Test]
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
            As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(ms, unsignedMsg.ContentTypeHeader, new As4ValidationOptions
                {
                    PMode = strictMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                    TimeProvider = clock,
                }));
            ex.FailureKind.ShouldBe(As4FailureKind.SecurityDowngrade);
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
            As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(ms, signedOnlyMsg.ContentTypeHeader, new As4ValidationOptions
                {
                    PMode = strictMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                    TimeProvider = clock,
                }));
            ex.FailureKind.ShouldBe(As4FailureKind.SecurityDowngrade);
        }
    }

    [Test]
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
            As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(ms, sent.ContentTypeHeader, new As4ValidationOptions
                {
                    PMode = pMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                    TimeProvider = clock,
                }));
            ex.FailureKind.ShouldBe(As4FailureKind.UnreferencedAttachment);
        }

        // 2. Tampered attachment ciphertext MUST NOT poison replay cache!
        byte[] tampered = (byte[])wire.Clone();
        tampered[closePos - 3] ^= 0x55;
        var replay = new BoundedAs4ReplayCache();
        using (var ms = new MemoryStream(tampered))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(ms, sent.ContentTypeHeader, new As4ValidationOptions
                {
                    PMode = pMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                    ReplayCache = replay,
                    TimeProvider = clock,
                }));
        }
        replay.Count.ShouldBe(0); // Replay cache was NOT poisoned!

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
            As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(ms2, sent.ContentTypeHeader, new As4ValidationOptions
                {
                    PMode = pMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                    ReplayCache = replay,
                    TimeProvider = clock,
                }));
            ex.FailureKind.ShouldBe(As4FailureKind.ReplayDetected);
        }
    }

    [Test]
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
        await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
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
        As4Exception dupEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(Encoding.UTF8.GetBytes(dupWsuXml), new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                TimeProvider = clock,
            }));
        dupEx.FailureKind.ShouldBe(As4FailureKind.DuplicateElement);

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
        As4Exception expEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(sent.SoapEnvelopeUtf8, new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                TimeProvider = clock,
            }));
        expEx.FailureKind.ShouldBe(As4FailureKind.TimestampInvalid);
    }

    [Test]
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
        As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateAsync(ms, sent.ContentTypeHeader, new As4ValidationOptions
            {
                PMode = recvMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                TimeProvider = clock,
            }));
        (ex.FailureKind is As4FailureKind.CompressionLimitExceeded or As4FailureKind.CompressionRatioExceeded).ShouldBeTrue();
    }

    [Test]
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

        As4Exception ex = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4ReceiptBuilder.VerifyReceiptMatchesReferences(tamperedSignal, "m1", expected));
        ex.FailureKind.ShouldBe(As4FailureKind.ReceiptMismatch);
    }

    [Test]
    public void Assembly_Has_Zero_CoreWcf_Or_SystemXml_Dependencies()
    {
        var refs = typeof(As4MessageProtector).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

        refs.Contains("CoreXml", StringComparer.Ordinal).ShouldBeTrue();
        refs.Contains("CoreXml.Cryptography", StringComparer.Ordinal).ShouldBeTrue();
        refs.Any(r => r.Contains("CoreWCF", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(r => string.Equals(r, "System.Xml", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(r => string.Equals(r, "System.Xml.ReaderWriter", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(r => string.Equals(r, "System.Xml.XDocument", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(r => string.Equals(r, "System.Security.Cryptography.Xml", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
    }

    [Test]
    public async Task Validator_Rejects_Mismatched_EncryptedData_Type_And_Signed_With_Null_TrustPolicy()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=tp-tx.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=tp-rx.example.invalid", receiverRsa, now);

        As4PMode pMode = As4PMode.CreateEDelivery115("type-check");
        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("type-1@tx.example.invalid", timestamp: now),
            PMode = pMode,
            Attachments = [new As4AttachmentInput("type-att@tx.example.invalid", "application/xml", "<Ok/>"u8.ToArray())],
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx"),
            TimeProvider = clock,
        });

        byte[] wire = await sent.ToWireBytesAsync();

        // 1. Mutate EncryptedData/@Type from SwA Attachment-Content-Only to xmlenc#Content.
        string wireStr = Encoding.UTF8.GetString(wire);
        byte[] badTypeWire = Encoding.UTF8.GetBytes(wireStr.Replace(
            As4Namespaces.SwA11AttachmentContentOnly,
            "http://www.w3.org/2001/04/xmlenc#Content",
            StringComparison.Ordinal));
        using (var ms = new MemoryStream(badTypeWire))
        {
            As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(ms, sent.ContentTypeHeader, new As4ValidationOptions
                {
                    PMode = pMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                    TimeProvider = clock,
                }));
            ex.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
        }

        // 2. Signed incoming message with RequireSignature=false and TrustPolicy=null -> As4Exception, NOT NullReferenceException!
        var optionalSigMode = new As4PMode("opt-sig", As4Mep.OneWayPush, As4SecurityProfile.EDelivery115)
        {
            RequireSignature = false,
            RequireEncryption = true,
        };
        using (var ms = new MemoryStream(wire))
        {
            As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateAsync(ms, sent.ContentTypeHeader, new As4ValidationOptions
                {
                    PMode = optionalSigMode,
                    TrustPolicy = null,
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
                    TimeProvider = clock,
                }));
            ex.FailureKind.ShouldBe(As4FailureKind.SignatureFailed);
        }
    }

    [Test]
    public async Task ReceiptSignature_Rejects_Wrapped_BadTransform_Duplicates_And_Comments()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=rsig-tx.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=rsig-rx.example.invalid", receiverRsa, now);

        As4PMode pMode = As4PMode.CreateEDelivery115("rsig-mode");
        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("rsig-1@tx.example.invalid", timestamp: now),
            PMode = pMode,
            Attachments = [new As4AttachmentInput("rsig-att@tx.example.invalid", "application/xml", "<Ok/>"u8.ToArray())],
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx"),
            TimeProvider = clock,
        });

        using var ms = new MemoryStream(await sent.ToWireBytesAsync());
        using As4ValidatedMessage received = await As4MessageValidator.ValidateAsync(ms, sent.ContentTypeHeader, new As4ValidationOptions
        {
            PMode = pMode,
            TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
            RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx"),
            TimeProvider = clock,
        });

        byte[] receiptSoap = await As4ReceiptBuilder.BuildReceiptSoapAsync(
            received,
            "rcpt-hard@rx.example.invalid",
            pMode,
            signingCredentials: XmlSigningCredentials.FromCertificate(receiverCert),
            timeProvider: clock);
        string xml = Encoding.UTF8.GetString(receiptSoap);
        var opts = new As4ValidationOptions
        {
            PMode = pMode,
            TrustPolicy = new PinnedCertificateTrustPolicy([receiverCert], timeProvider: clock),
            TimeProvider = clock,
        };

        // 1. Wrapped ds:Signature outside wsse:Security.
        int sigStart = xml.IndexOf("<ds:Signature ", StringComparison.Ordinal);
        int sigEnd = xml.IndexOf("</ds:Signature>", sigStart, StringComparison.Ordinal) + "</ds:Signature>".Length;
        string sigBlock = xml[sigStart..sigEnd];
        string withoutSig = xml.Remove(sigStart, sigEnd - sigStart);
        string wrapped = withoutSig.Replace("<wsse:Security ", $"<x:Wrap xmlns:x=\"urn:evil\">{sigBlock}</x:Wrap><wsse:Security ", StringComparison.Ordinal);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(Encoding.UTF8.GetBytes(wrapped), opts));

        // 2. Non-allowlisted ds:Transform (xmldsig-filter2).
        string badTransform = xml.Replace(
            "<ds:Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"",
            "<ds:Transform Algorithm=\"http://www.w3.org/2002/06/xmldsig-filter2\"",
            StringComparison.Ordinal);
        As4Exception btEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(Encoding.UTF8.GetBytes(badTransform), opts));
        btEx.FailureKind.ShouldBe(As4FailureKind.AlgorithmNotAllowed);

        // 3. Duplicate SignatureValue.
        string dupSigVal = xml.Replace(
            "</ds:SignatureValue>",
            "</ds:SignatureValue><ds:SignatureValue>AAAA</ds:SignatureValue>",
            StringComparison.Ordinal);
        As4Exception dsvEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(Encoding.UTF8.GetBytes(dupSigVal), opts));
        dsvEx.FailureKind.ShouldBe(As4FailureKind.DuplicateElement);

        // 4. Comment inside SignatureValue.
        string commentSigVal = xml.Replace(
            "<ds:SignatureValue>",
            "<ds:SignatureValue><!--inject-->",
            StringComparison.Ordinal);
        As4Exception csvEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(Encoding.UTF8.GetBytes(commentSigVal), opts));
        csvEx.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);

        // 5. Comment inside DigestValue.
        string commentDigestVal = xml.Replace(
            "<ds:DigestValue>",
            "<ds:DigestValue><!--inject-->",
            StringComparison.Ordinal);
        As4Exception cdvEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(Encoding.UTF8.GetBytes(commentDigestVal), opts));
        cdvEx.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
    }

    [Test]
    public void Timestamp_Requires_Timezone_And_ReplayCache_Evicts_Shorter_Lived_Entry()
    {
        // Timezone-less and date-only timestamps must fail closed.
        string naiveXml = """
            <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/">
              <eb:SignalMessage>
                <eb:MessageInfo><eb:Timestamp>2026-12-19T04:00:00</eb:Timestamp><eb:MessageId>naive</eb:MessageId></eb:MessageInfo>
                <eb:PullRequest/>
              </eb:SignalMessage>
            </eb:Messaging>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            EbMs3HeaderSerializer.Parse(Encoding.UTF8.GetBytes(naiveXml))).FailureKind.ShouldBe(As4FailureKind.TimestampInvalid);

        string dateOnlyXml = """
            <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/">
              <eb:SignalMessage>
                <eb:MessageInfo><eb:Timestamp>2026-12-19</eb:Timestamp><eb:MessageId>date-only</eb:MessageId></eb:MessageInfo>
                <eb:PullRequest/>
              </eb:SignalMessage>
            </eb:Messaging>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            EbMs3HeaderSerializer.Parse(Encoding.UTF8.GetBytes(dateOnlyXml))).FailureKind.ShouldBe(As4FailureKind.TimestampInvalid);

        // PriorityQueue replay cache evicts shorter-lived entry even if inserted after a longer-lived entry.
        DateTimeOffset t0 = new(2026, 12, 19, 4, 0, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(t0);
        var cache = new BoundedAs4ReplayCache(maxEntries: 2, timeProvider: clock);
        cache.TryAccept("long-lived", t0, t0.AddMinutes(30)).ShouldBeTrue();
        cache.TryAccept("short-lived", t0, t0.AddMinutes(2)).ShouldBeTrue();
        cache.TryAccept("saturated", t0, t0.AddMinutes(5)).ShouldBeFalse();

        clock.Advance(TimeSpan.FromMinutes(3));
        cache.TryAccept("after-short-evicted", t0.AddMinutes(3), t0.AddMinutes(10)).ShouldBeTrue();
        cache.Count.ShouldBe(2);
    }
    [TestCase("undeclared-elem","""<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><x:Header/></s:Envelope>""","AS4_UNDECLARED_NAMESPACE")]
    [TestCase("undeclared-attr","""<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" x:bad="1"/>""","AS4_UNDECLARED_NAMESPACE")]
    [TestCase("prefix-undeclare-xml10","""<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:p="urn:p"><s:Header xmlns:p=""/></s:Envelope>""","AS4_MALFORMED_SOAP")]
    [TestCase("bad-xml-prefix","""<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:xml="http://wrong.invalid"/>""","AS4_MALFORMED_SOAP")]
    [TestCase("reserved-xmlns","""<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:xmlns="http://www.w3.org/2000/xmlns/"/>""","AS4_MALFORMED_SOAP")]
    public void SoapEnvelopeReader_Enforces_Namespaces10_Rules(string _, string xml, string expectedCode)
    {
        As4Exception ex = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4SoapEnvelopeReader.Inspect(Encoding.UTF8.GetBytes(xml), As4Limits.Default));
        ex.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
        ex.FailureCode.ShouldBe(expectedCode);
    }

    [Test]
    public void ReceiptSignatureHelper_Enforces_Namespaces10_Rules()
    {
        byte[] undeclared = Encoding.UTF8.GetBytes(
            """<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Header><x:Bad/></s:Header></s:Envelope>""");
        var envInfo = new As4SoapEnvelopeInfo
        {
            MessagingElementUtf8 = [],
            MessagingWsuId = "m1",
            BodyElementUtf8 = [],
            BodyWsuId = "b1",
        };
        As4PMode pMode = As4PMode.CreateEDelivery115("ns-receipt-test");
        using ECDsa ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 cert = As4TestFixtures.CreateEcCert("CN=ns-receipt", ec, DateTimeOffset.UtcNow);
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);

        As4Exception ex1 = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4ReceiptSignatureHelper.VerifyReceiptEnvelope(undeclared, envInfo, pMode, trust, customProvider: null));
        ex1.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
        ex1.FailureCode.ShouldBe("AS4_UNDECLARED_NAMESPACE");

        byte[] badXmlNs = Encoding.UTF8.GetBytes(
            """<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:p="urn:p"><s:Header xmlns:p=""/></s:Envelope>""");
        As4Exception ex2 = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4ReceiptSignatureHelper.VerifyReceiptEnvelope(badXmlNs, envInfo, pMode, trust, customProvider: null));
        ex2.FailureKind.ShouldBe(As4FailureKind.SignatureFailed);
        ex2.FailureCode.ShouldBe("AS4_MALFORMED_RECEIPT_SIGNATURE");

        byte[] reservedXmlns = Encoding.UTF8.GetBytes(
            """<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:xmlns="http://www.w3.org/2000/xmlns/"/>""");
        As4Exception ex3 = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4ReceiptSignatureHelper.VerifyReceiptEnvelope(reservedXmlns, envInfo, pMode, trust, customProvider: null));
        ex3.FailureKind.ShouldBe(As4FailureKind.SignatureFailed);
        ex3.FailureCode.ShouldBe("AS4_MALFORMED_RECEIPT_SIGNATURE");
    }
    [TestCase(int.MaxValue,int.MaxValue,int.MaxValue,int.MaxValue,int.MaxValue)]
    [TestCase(int.MaxValue - 1,int.MaxValue / 2 + 1,int.MaxValue,int.MaxValue,int.MaxValue)]
    [TestCase(int.MaxValue - 3,4 * 1024 * 1024,int.MaxValue,int.MaxValue - 1,8 * 1024 * 1024)]
    [TestCase(64,4 * 1024 * 1024,68,66,8 * 1024 * 1024)]
    public void As4Limits_ToXmlSecurityLimits_SaturatesWithoutOverflow(
        int maxAttachments,
        int maxEnvelopeBytes,
        int expectedMaxRefs,
        int expectedMaxEncNodes,
        int expectedMaxExpanded)
    {
        var limits = new As4Limits
        {
            MaxAttachments = maxAttachments,
            MaxEnvelopeBytes = maxEnvelopeBytes,
        };
        limits.Validate();

        XmlSecurityLimits xmlLimits = limits.ToXmlSecurityLimits();
        xmlLimits.MaxReferences.ShouldBe(expectedMaxRefs);
        xmlLimits.MaxEncryptedNodes.ShouldBe(expectedMaxEncNodes);
        xmlLimits.MaxExpandedCanonicalBytes.ShouldBe(expectedMaxExpanded);
    }

    [Test]
    public async Task As4MimeCodec_ReadPackageAsync_MaxAttachmentsIntMaxValue_DoesNotOverflow()
    {
        const string boundary = "as4-boundary-overflow-test";
        string mime =
            $"--{boundary}\r\n" +
            "Content-Type: application/soap+xml; charset=utf-8\r\n" +
            "Content-ID: <root@example.invalid>\r\n" +
            "\r\n" +
            """<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body/></s:Envelope>""" +
            $"\r\n--{boundary}--\r\n";

        var limits = new As4Limits { MaxAttachments = int.MaxValue };
        limits.Validate();

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(mime));
        string ct = $"multipart/related; boundary=\"{boundary}\"; type=\"application/soap+xml\"; start=\"<root@example.invalid>\"";
        using As4ParsedMimePackage pkg = await As4MimeCodec.ReadPackageAsync(ms, ct, limits, CancellationToken.None);

        pkg.SoapEnvelopeUtf8.ShouldNotBeEmpty();
        pkg.AttachmentsByCid.ShouldBeEmpty();
    }

    [Test]
    public async Task Issue1260_SignedBodyElementUtf8_ReturnsVerifiedCanonicalBytesWithoutUntrustedComments_AndUnsignedInvalidWsuIdFailsClosed()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=as4-1260-tx.example.invalid", senderRsa, now);

        As4PMode signedNoEncMode = new(
            "as4-1260-signed",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery115,
            XmlSignatureAlgorithm.RsaSha256,
            XmlDigestAlgorithm.Sha256,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes256Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            RequireSignature = true,
            RequireEncryption = false,
        };

        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("as4-1260-1@tx.example.invalid", timestamp: now),
            PMode = signedNoEncMode,
            BodyInnerXmlUtf8 = "<Payload xmlns=\"urn:example:as4\">trusted-body</Payload>"u8.ToArray(),
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            TimeProvider = clock,
        });

        // Inject an unauthenticated XML comment inside the signed <s:Body> on the wire
        // (Exc-C14N without comments strips comments during digest verification, so BodyElementUtf8 MUST expose verified Exc-C14N bytes, NOT raw wire bytes).
        string rawSoap = Encoding.UTF8.GetString(sent.SoapEnvelopeUtf8.Span);
        string injectedSoap = rawSoap.Replace(
            "<Payload xmlns=\"urn:example:as4\">",
            "<!--untrusted--><Payload xmlns=\"urn:example:as4\">",
            StringComparison.Ordinal);
        injectedSoap.ShouldContain("<!--untrusted-->",Shouldly.Case.Sensitive);

        using As4ValidatedMessage validated = await As4MessageValidator.ValidateEnvelopeAsync(
            Encoding.UTF8.GetBytes(injectedSoap),
            new As4ValidationOptions
            {
                PMode = signedNoEncMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                TimeProvider = clock,
            });

        string verifiedBodyXml = Encoding.UTF8.GetString(validated.BodyElementUtf8.Span);
        verifiedBodyXml.ShouldNotContain("untrusted",Shouldly.Case.Sensitive);
        verifiedBodyXml.ShouldContain("<Payload xmlns=\"urn:example:as4\">trusted-body</Payload>",Shouldly.Case.Sensitive);

        // Exact Exc-C14N bytes of BodyElementUtf8 must hash directly to the verified ds:Reference digest for #Body!
        byte[] actualBodyHash = SHA256.HashData(validated.BodyElementUtf8.Span);
        validated.VerifiedReferences.Any(r => CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(r.DigestValueBase64), actualBodyHash)).ShouldBeTrue();

        // Unsigned AS4 envelopes carrying invalid-NCName wsu:Id values must fail closed in As4SoapEnvelopeReader / As4MessageValidator!
        As4PMode unsignedMode = new("as4-1260-unsigned", As4Mep.OneWayPull, As4SecurityProfile.EDelivery115)
        {
            RequireSignature = false,
            RequireEncryption = false,
            RequireTimestamp = false,
        };

        foreach (string badWsuId in new[] { "123-starts-with-digit", "has:colon", "has space" })
        {
            string unsignedBadIdXml = $"""
                <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:wsu="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd">
                  <s:Header>
                    <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/">
                      <eb:SignalMessage>
                        <eb:MessageInfo><eb:Timestamp>2026-12-19T04:00:00Z</eb:Timestamp><eb:MessageId>m-bad-id</eb:MessageId></eb:MessageInfo>
                        <eb:PullRequest/>
                      </eb:SignalMessage>
                    </eb:Messaging>
                  </s:Header>
                  <s:Body wsu:Id="{badWsuId}"/>
                </s:Envelope>
                """;

            As4Exception badIdEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4MessageValidator.ValidateEnvelopeAsync(
                    Encoding.UTF8.GetBytes(unsignedBadIdXml),
                    new As4ValidationOptions { PMode = unsignedMode, TimeProvider = clock }));
            badIdEx.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
            badIdEx.FailureCode.ShouldBe("AS4_INVALID_WSU_ID");
        }

        // Unsigned AS4 envelope exceeding MaxIdsInDocument (256) must fail closed with LimitExceeded / AS4_LIMIT_WSU_IDS.
        var manyIdsSb = new StringBuilder(16 * 1024);
        manyIdsSb.Append("""
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:wsu="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd">
              <s:Header>
                <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/">
                  <eb:SignalMessage>
                    <eb:MessageInfo><eb:Timestamp>2026-12-19T04:00:00Z</eb:Timestamp><eb:MessageId>m-many-ids</eb:MessageId></eb:MessageInfo>
                    <eb:PullRequest/>
                  </eb:SignalMessage>
                </eb:Messaging>
              </s:Header>
              <s:Body>
            """);
        for (int i = 0; i <= XmlSecurityLimits.Default.MaxIdsInDocument; i++)
        {
            manyIdsSb.Append(CultureInfo.InvariantCulture, $"<Item wsu:Id=\"id_{i}\"/>");
        }
        manyIdsSb.Append("</s:Body></s:Envelope>");

        As4Exception manyIdsEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(
                Encoding.UTF8.GetBytes(manyIdsSb.ToString()),
                new As4ValidationOptions { PMode = unsignedMode, TimeProvider = clock }));
        manyIdsEx.FailureKind.ShouldBe(As4FailureKind.LimitExceeded);
        manyIdsEx.FailureCode.ShouldBe("AS4_LIMIT_WSU_IDS");
    }

    [Test]
    public async Task ReceiptSignature_Rejects_EcdsaCurveMismatch_And_NonCanonicalP1363Length()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using ECDsa p256Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa p384Key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var p256Req = new CertificateRequest("CN=as4-p256.example.invalid", p256Key, HashAlgorithmName.SHA256);
        p256Req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 p256Cert = p256Req.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));

        var p384Req = new CertificateRequest("CN=as4-p384.example.invalid", p384Key, HashAlgorithmName.SHA384);
        p384Req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 p384Cert = p384Req.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));

        var ecdsaPMode = new As4PMode(
            "as4-ecdsa-rcpt",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery20,
            XmlSignatureAlgorithm.EcdsaSha256,
            XmlDigestAlgorithm.Sha256,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments)
        {
            RequireEncryption = false,
            RequireSignature = true,
        };

        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("ec-rcpt-1@tx.example.invalid", timestamp: now),
            PMode = ecdsaPMode,
            BodyInnerXmlUtf8 = "<Ping/>"u8.ToArray(),
            SigningCredentials = XmlSigningCredentials.FromCertificate(p256Cert),
            TimeProvider = clock,
        });

        using var ms = new MemoryStream(await sent.ToWireBytesAsync());
        using As4ValidatedMessage received = await As4MessageValidator.ValidateAsync(ms, sent.ContentTypeHeader, new As4ValidationOptions
        {
            PMode = ecdsaPMode,
            TrustPolicy = new PinnedCertificateTrustPolicy([p256Cert], timeProvider: clock),
            TimeProvider = clock,
        });

        // 1. Valid P-256 ECDSA-SHA256 receipt succeeds.
        byte[] validReceipt = await As4ReceiptBuilder.BuildReceiptSoapAsync(
            received,
            "ec-rcpt-ack@rx.example.invalid",
            ecdsaPMode,
            signingCredentials: XmlSigningCredentials.FromCertificate(p256Cert),
            timeProvider: clock);
        using (await As4MessageValidator.ValidateEnvelopeAsync(validReceipt, new As4ValidationOptions
        {
            PMode = ecdsaPMode,
            TrustPolicy = new PinnedCertificateTrustPolicy([p256Cert], timeProvider: clock),
            TimeProvider = clock,
        }))
        {
        }

        // 2. Non-canonical ECDSA-SHA256 signature length (65 bytes instead of exact 64-byte IEEE P1363) must fail.
        string validXml = Encoding.UTF8.GetString(validReceipt);
        int valStart = validXml.IndexOf("<ds:SignatureValue>", StringComparison.Ordinal) + "<ds:SignatureValue>".Length;
        int valEnd = validXml.IndexOf("</ds:SignatureValue>", valStart, StringComparison.Ordinal);
        byte[] origSig = Convert.FromBase64String(validXml[valStart..valEnd]);
        origSig.Length.ShouldBe(64);
        byte[] paddedSig = [.. origSig, 0x00];
        string paddedXml = string.Concat(validXml[..valStart], Convert.ToBase64String(paddedSig), validXml[valEnd..]);
        As4Exception lenEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(Encoding.UTF8.GetBytes(paddedXml), new As4ValidationOptions
            {
                PMode = ecdsaPMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([p256Cert], timeProvider: clock),
                TimeProvider = clock,
            }));
        lenEx.FailureKind.ShouldBe(As4FailureKind.SignatureFailed);

        // 3a. Curve-to-algorithm mismatch: P-384 key signing with EcdsaSha256 fails closed at signing time.
        As4Exception signCurveEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4ReceiptBuilder.BuildReceiptSoapAsync(
                received,
                "ec-rcpt-mismatch@rx.example.invalid",
                ecdsaPMode,
                signingCredentials: XmlSigningCredentials.FromCertificate(p384Cert),
                timeProvider: clock));
        signCurveEx.FailureKind.ShouldBe(As4FailureKind.SignatureFailed);

        // 3b. Curve-to-algorithm mismatch also fails closed on verification (valid P-256 receipt verified against trusted P-384 cert).
        As4Exception verifyCurveEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(validReceipt, new As4ValidationOptions
            {
                PMode = ecdsaPMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([p384Cert], timeProvider: clock),
                TimeProvider = clock,
            }));
        verifyCurveEx.FailureKind.ShouldBe(As4FailureKind.SignatureFailed);
    }
}
