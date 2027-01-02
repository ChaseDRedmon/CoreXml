using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.As4.Tests;

[TestFixture]
public sealed class Issue1579BufferWriterTests
{
    [Test]
    public void EbMs3HeaderSerializer_WriteToBufferWriter_MatchesSerializeToUtf8BytesByteForByte()
    {
        DateTimeOffset now = new(2026, 12, 31, 18, 0, 0, TimeSpan.Zero);
        EbMs3Messaging userMsg = As4TestFixtures.CreateUserMessaging("msg-1579@tx.example.invalid", timestamp: now);
        var signalMsg = new EbMs3Messaging(
            SignalMessage: new EbMs3SignalMessage(
                new EbMs3MessageInfo(now, "sig-1579@rx.example.invalid", RefToMessageId: "msg-1579@tx.example.invalid"),
                Receipt: new EbMs3Receipt([
                    new EbMs3NonRepudiationReference(
                        "#body-1",
                        XmlSecurityAlgorithmUris.Sha256,
                        Convert.ToBase64String(new byte[32]),
                        [XmlSecurityAlgorithmUris.ExclusiveC14n10WithoutComments])
                ])),
            WsuId: "ebms-1579");

        foreach (bool mustUnderstand in new[] { true, false })
        {
            foreach (bool includeWsu in new[] { true, false })
            {
                byte[] expectedUser = EbMs3HeaderSerializer.SerializeToUtf8Bytes(userMsg, mustUnderstand, includeWsu);
                var userBuf = new ArrayBufferWriter<byte>();
                EbMs3HeaderSerializer.WriteTo(userBuf, userMsg, mustUnderstand, includeWsu);
                userBuf.WrittenSpan.SequenceEqual(expectedUser).ShouldBeTrue();

                byte[] expectedSignal = EbMs3HeaderSerializer.SerializeToUtf8Bytes(signalMsg, mustUnderstand, includeWsu);
                var sigBuf = new ArrayBufferWriter<byte>();
                EbMs3HeaderSerializer.WriteTo(sigBuf, signalMsg, mustUnderstand, includeWsu);
                sigBuf.WrittenSpan.SequenceEqual(expectedSignal).ShouldBeTrue();
            }
        }

        Should.Throw<ArgumentNullException>(() => EbMs3HeaderSerializer.WriteTo((IBufferWriter<byte>)null!, userMsg));
    }

    [Test]
    public async Task SignedAs4Receipt_RoundTripsWithPooledSignatureBuffers()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=as4-1579-s.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=as4-1579-r.example.invalid", receiverRsa, now);

        As4PMode pMode = As4PMode.CreateEDelivery115("mode-1579-receipt");
        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("msg-1579-rcpt@tx.example.invalid", timestamp: now),
            PMode = pMode,
            BodyInnerXmlUtf8 = "<Order><Id>1579</Id></Order>"u8.ToArray(),
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            TimeProvider = clock,
        });

        using As4ValidatedMessage validated = await As4MessageValidator.ValidateEnvelopeAsync(
            sent.SoapEnvelopeUtf8,
            new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                TimeProvider = clock,
            });

        byte[] receiptSoap = await As4ReceiptBuilder.BuildReceiptSoapAsync(
            validated,
            "rcpt-1579@rx.example.invalid",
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

        validatedReceipt.WasSigned.ShouldBeTrue();
        validatedReceipt.Messaging.SignalMessage.ShouldNotBeNull();
        As4ReceiptBuilder.VerifyReceiptMatchesReferences(
            validatedReceipt.Messaging.SignalMessage!,
            "msg-1579-rcpt@tx.example.invalid",
            validated.VerifiedReferences);
    }
}
