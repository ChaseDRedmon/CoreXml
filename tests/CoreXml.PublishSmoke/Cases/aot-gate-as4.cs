using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.As4;
using CoreXml.Cryptography;

namespace CoreXml.PublishSmoke;

internal static class AotGateAs4
{
    private static readonly BoundedAs4ReplayCache s_as4ReplayCache115 = new();
    private static readonly BoundedAs4ReplayCache s_as4ReplayCache20 = new();

    public static async Task VerifyAs4Async()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using RSA senderRsa = RSA.Create(3072);
        var senderReq = new CertificateRequest("CN=aot-as4-tx.example.invalid", senderRsa, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        senderReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        using X509Certificate2 senderCert = senderReq.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        using RSA rxRsa = RSA.Create(3072);
        var rxReq = new CertificateRequest("CN=aot-as4-rx.example.invalid", rxRsa, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        rxReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        using X509Certificate2 rxCert = rxReq.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        byte[] payload = Encoding.UTF8.GetBytes("<As4AotPayload xmlns=\"urn:stx:as4\">ok</As4AotPayload>");

        // 1. eDelivery AS4 1.15 strict classical round-trip + GZip + NRR receipt
        As4PMode pMode115 = As4PMode.CreateEDelivery115StrictClassical("aot-1.15", As4Mep.OneWayPush, compressionEnabled: true);
        var userMsg = new EbMs3Messaging(UserMessage: new EbMs3UserMessage(
            new EbMs3MessageInfo(now, "aot-msg-1@tx.example.invalid"),
            new EbMs3PartyInfo(
                new EbMs3Party([new EbMs3PartyId("aot-tx")], As4Namespaces.DefaultRole),
                new EbMs3Party([new EbMs3PartyId("aot-rx")], As4Namespaces.DefaultRole)),
            new EbMs3CollaborationInfo(new EbMs3Service(As4Namespaces.TestService), As4Namespaces.TestAction, "aot-conv")));

        using (As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = userMsg,
            PMode = pMode115,
            Attachments = [new As4AttachmentInput("aot-att@tx.example.invalid", "application/xml", payload, compress: true)],
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(rxCert, "aot-rx"),
        }))
        {
            byte[] wire = await sent.ToWireBytesAsync();
            using var ms = new MemoryStream(wire, 0, wire.Length, writable: false, publiclyVisible: true);
            try
            {
                using As4ValidatedMessage validated = await As4MessageValidator.ValidateAsync(
                    ms,
                    sent.ContentTypeHeader,
                    new As4ValidationOptions
                    {
                        PMode = pMode115,
                        ReplayCache = s_as4ReplayCache115,
                        TrustPolicy = new PinnedCertificateTrustPolicy([senderCert]),
                        RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(rxCert, "aot-rx"),
                    });
                if (!validated.Attachments[0].ToArray().AsSpan().SequenceEqual(payload))
                    throw new InvalidOperationException("AS4 1.15 AOT attachment mismatch.");

                byte[] receiptSoap = await As4ReceiptBuilder.BuildReceiptSoapAsync(
                    validated,
                    "aot-rcpt-1@rx.example.invalid",
                    pMode115,
                    signingCredentials: XmlSigningCredentials.FromCertificate(rxCert));
                if (receiptSoap.Length == 0)
                    throw new InvalidOperationException("AS4 1.15 AOT receipt empty.");
            }
            finally
            {
                if (ms.TryGetBuffer(out ArraySegment<byte> seg))
                    CryptographicOperations.ZeroMemory(seg);
            }
        }

        // 2. eDelivery AS4 2.0 strict classical (ECDSA-P384 + ECDH-ES/HKDF-SHA384/AES-256-KW/AES-256-GCM) round-trip
        using ECDsa ec = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var ecReq = new CertificateRequest("CN=aot-as4-ec.example.invalid", ec, HashAlgorithmName.SHA384);
        ecReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 ecCert = ecReq.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
        using ECDiffieHellman ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);

        As4PMode pMode20 = As4PMode.CreateEDelivery20StrictClassical("aot-2.0", As4Mep.OneWayPush, compressionEnabled: true);
        using (As4ProtectedMessage sent20 = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = userMsg,
            PMode = pMode20,
            Attachments = [new As4AttachmentInput("aot-att20@tx.example.invalid", "application/xml", payload, compress: true)],
            SigningCredentials = XmlSigningCredentials.FromEcdsa(ec, ecCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromEcdhPublicKey(ecdh, "aot-ecdh"),
        }))
        {
            byte[] wire20 = await sent20.ToWireBytesAsync();
            using var ms20 = new MemoryStream(wire20, 0, wire20.Length, writable: false, publiclyVisible: true);
            try
            {
                using As4ValidatedMessage validated20 = await As4MessageValidator.ValidateAsync(
                    ms20,
                    sent20.ContentTypeHeader,
                    new As4ValidationOptions
                    {
                        PMode = pMode20,
                        ReplayCache = s_as4ReplayCache20,
                        TrustPolicy = new PinnedCertificateTrustPolicy([ecCert]),
                        KeyAgreementDecryptionKeyResolver = StaticEcdhDecryptionKeyResolver.FromEcdh(ecdh, "aot-ecdh"),
                    });
                if (!validated20.Attachments[0].ToArray().AsSpan().SequenceEqual(payload))
                    throw new InvalidOperationException("AS4 2.0 AOT attachment mismatch.");
            }
            finally
            {
                if (ms20.TryGetBuffer(out ArraySegment<byte> seg20))
                    CryptographicOperations.ZeroMemory(seg20);
            }
        }

        Console.WriteLine("  OK CoreXml.As4 (1.15 + 2.0 + GZip + NRR receipt)");
    }
}
