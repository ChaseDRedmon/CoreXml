using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.As4;
using CoreXml.Cryptography;
using CoreXml.Dom;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.As4.Tests;

public sealed class High3As4SplicingTests
{
    [Test]
    public async Task EncryptionOnly_WithLiteralWsseSecurityCloseInBody_SplicesIntoSoapHeaderNotBody()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=enc-only-rx.example.invalid", receiverRsa, now);

        As4PMode pMode = new(
            "enc-only-no-sig-no-ts",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery115,
            XmlSignatureAlgorithm.RsaSha256,
            XmlDigestAlgorithm.Sha256,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes128Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            RequireSignature = false,
            RequireTimestamp = false,
            RequireEncryption = true,
            RequireReceipt = false,
            RequireSignedReceipt = false,
        };

        byte[] payload = Encoding.UTF8.GetBytes("<Payload>confidential-attachment-data</Payload>");
        byte[][] adversarialBodies =
        [
            Encoding.UTF8.GetBytes("<Note xmlns=\"urn:example:body\"><![CDATA[</wsse:Security>]]></Note>"),
            Encoding.UTF8.GetBytes("<Note xmlns=\"urn:example:body\"><!-- </wsse:Security> -->ok</Note>"),
            Encoding.UTF8.GetBytes(
                "<Note xmlns=\"urn:example:body\"><wsse:Security xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\">spoof</wsse:Security></Note>"),
        ];

        for (int i = 0; i < adversarialBodies.Length; i++)
        {
            using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging($"enc-only-{i}@tx.example.invalid", timestamp: now),
                PMode = pMode,
                BodyInnerXmlUtf8 = adversarialBodies[i],
                Attachments = [new As4AttachmentInput($"att-{i}@tx.example.invalid", "application/xml", payload)],
                EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(receiverCert, "rx-rsa"),
                TimeProvider = clock,
            });

            using XmlDocument doc = XmlDocument.Parse(sent.SoapEnvelopeUtf8);
            XmlElementView envelope = doc.RootElement;
            XmlElementView? header = null;
            XmlElementView? body = null;
            foreach (XmlElementView child in envelope.EnumerateElements())
            {
                if (string.Equals(child.LocalName, "Header", StringComparison.Ordinal) &&
                    string.Equals(child.NamespaceUri, As4Namespaces.Soap12, StringComparison.Ordinal))
                    header = child;
                else if (string.Equals(child.LocalName, "Body", StringComparison.Ordinal) &&
                         string.Equals(child.NamespaceUri, As4Namespaces.Soap12, StringComparison.Ordinal))
                    body = child;
            }

            header.ShouldNotBeNull();
            body.ShouldNotBeNull();

            XmlElementView? headerSecurity = null;
            foreach (XmlElementView child in header.Value.EnumerateElements())
            {
                if (string.Equals(child.LocalName, "Security", StringComparison.Ordinal) &&
                    string.Equals(child.NamespaceUri, As4Namespaces.Wsse, StringComparison.Ordinal))
                    headerSecurity = child;
            }
            headerSecurity.ShouldNotBeNull();

            bool foundEncryptedDataInHeader = false;
            foreach (XmlElementView child in headerSecurity.Value.EnumerateElements())
            {
                if (string.Equals(child.LocalName, "EncryptedData", StringComparison.Ordinal) &&
                    string.Equals(child.NamespaceUri, As4Namespaces.XmlEnc, StringComparison.Ordinal))
                    foundEncryptedDataInHeader = true;
            }
            foundEncryptedDataInHeader.ShouldBeTrue("Expected <xenc:EncryptedData> inside <s:Header>/<wsse:Security>.");

            string bodyOuterXml = Encoding.UTF8.GetString(sent.SoapEnvelopeUtf8.Span);
            int bodyIdx = bodyOuterXml.IndexOf("<s:Body", StringComparison.Ordinal);
            (bodyIdx >= 0).ShouldBeTrue();
            bodyOuterXml[bodyIdx..].ShouldNotContain("EncryptedData",Shouldly.Case.Sensitive);

            byte[] wire = await sent.ToWireBytesAsync();
            using var ms = new MemoryStream(wire);
            using As4ValidatedMessage validated = await As4MessageValidator.ValidateAsync(
                ms,
                sent.ContentTypeHeader,
                new As4ValidationOptions
                {
                    PMode = pMode,
                    RsaDecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "rx-rsa"),
                    TimeProvider = clock,
                });

            validated.WasSigned.ShouldBeFalse();
            validated.WasEncrypted.ShouldBeTrue();
            As4VerifiedAttachment att = validated.Attachments.ShouldHaveSingleItem();
            att.ToArray().ShouldBe(payload);
        }
    }

    [Test]
    public async Task SignedNrrReceipt_WithRequireTimestampFalse_SucceedsAndVerifies()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        using RSA senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = As4TestFixtures.CreateRsaCert("CN=nrr-sender.example.invalid", senderRsa, now);
        using RSA receiverRsa = RSA.Create(2048);
        using X509Certificate2 receiverCert = As4TestFixtures.CreateRsaCert("CN=nrr-rx.example.invalid", receiverRsa, now);

        As4PMode pMode = new(
            "signed-no-ts",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery115,
            XmlSignatureAlgorithm.RsaSha256,
            XmlDigestAlgorithm.Sha256,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes128Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            RequireSignature = true,
            RequireEncryption = false,
            RequireTimestamp = false,
            RequireReceipt = true,
            RequireSignedReceipt = true,
        };

        using As4ProtectedMessage sent = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("nrr-nots-1@tx.example.invalid", timestamp: now),
            PMode = pMode,
            BodyInnerXmlUtf8 = "<Invoice xmlns=\"urn:example:inv\"><Id>INV-1</Id></Invoice>"u8.ToArray(),
            SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
            TimeProvider = clock,
        });

        using As4ValidatedMessage received = await As4MessageValidator.ValidateEnvelopeAsync(
            sent.SoapEnvelopeUtf8,
            new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                TimeProvider = clock,
            });

        byte[] receiptSoap = await As4ReceiptBuilder.BuildReceiptSoapAsync(
            received,
            "rcpt-nots-1@rx.example.invalid",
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
        As4ReceiptBuilder.VerifyReceiptMatchesReferences(
            validatedReceipt.Messaging.SignalMessage!,
            "nrr-nots-1@tx.example.invalid",
            received.VerifiedReferences);
    }

    [Test]
    public void SpliceIntoWsseSecurity_SelfClosingHeaderWithSpoofedBodyClose_SplicesIntoHeader()
    {
        byte[] soap = Encoding.UTF8.GetBytes(
            """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope">
              <s:Header>
                <sec:Security xmlns:sec="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd" s:mustUnderstand="true"/>
              </s:Header>
              <s:Body><![CDATA[</wsse:Security></sec:Security>]]></s:Body>
            </s:Envelope>
            """);

        byte[] injected = "<ds:Signature xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"/>"u8.ToArray();
        byte[] spliced = As4MessageProtector.SpliceIntoWsseSecurity(soap, injected, As4Limits.Default);
        string xml = Encoding.UTF8.GetString(spliced);

        int secStart = xml.IndexOf("<sec:Security", StringComparison.Ordinal);
        int sigIdx = xml.IndexOf("<ds:Signature", StringComparison.Ordinal);
        int secClose = xml.IndexOf("</sec:Security>", StringComparison.Ordinal);
        int headerClose = xml.IndexOf("</s:Header>", StringComparison.Ordinal);

        (secStart >= 0 && sigIdx > secStart && secClose > sigIdx && headerClose > secClose).ShouldBeTrue();
    }

    [Test]
    public async Task BodyInnerXmlUtf8_RejectsBom_XmlDecl_Dtd_UnboundPrefix_AndLimitViolations()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);
        As4PMode pMode = new(
            "unsigned-validation",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery115,
            XmlSignatureAlgorithm.RsaSha256,
            XmlDigestAlgorithm.Sha256,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes128Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            RequireSignature = false,
            RequireEncryption = false,
            RequireTimestamp = false,
        };

        // 1. Leading UTF-8 BOM rejected.
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. "<Order/>"u8];
        As4Exception bomEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging("bom@tx.example.invalid", timestamp: now),
                PMode = pMode,
                BodyInnerXmlUtf8 = withBom,
                TimeProvider = clock,
            }));
        bomEx.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);

        // 2. XML declaration rejected.
        As4Exception declEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging("decl@tx.example.invalid", timestamp: now),
                PMode = pMode,
                BodyInnerXmlUtf8 = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Order/>"u8.ToArray(),
                TimeProvider = clock,
            }));
        declEx.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);

        // 3. DTD rejected with AS4_DTD_PROHIBITED.
        As4Exception dtdEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging("dtd@tx.example.invalid", timestamp: now),
                PMode = pMode,
                BodyInnerXmlUtf8 = "<!DOCTYPE Order [<!ENTITY a \"b\">]><Order/>"u8.ToArray(),
                TimeProvider = clock,
            }));
        dtdEx.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
        dtdEx.FailureCode.ShouldBe("AS4_DTD_PROHIBITED");

        // 4. Unbound element prefix rejected.
        As4Exception elemPrefixEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging("unbound-elem@tx.example.invalid", timestamp: now),
                PMode = pMode,
                BodyInnerXmlUtf8 = "<ghost:Order/>"u8.ToArray(),
                TimeProvider = clock,
            }));
        elemPrefixEx.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
        elemPrefixEx.FailureCode.ShouldBe("AS4_UNDECLARED_NAMESPACE");

        // 5. Unbound attribute prefix rejected.
        As4Exception attrPrefixEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging("unbound-attr@tx.example.invalid", timestamp: now),
                PMode = pMode,
                BodyInnerXmlUtf8 = "<Order ghost:id=\"1\"/>"u8.ToArray(),
                TimeProvider = clock,
            }));
        attrPrefixEx.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
        attrPrefixEx.FailureCode.ShouldBe("AS4_UNDECLARED_NAMESPACE");

        // 6. Inherited <s:Envelope> prefixes (wsu, s, xml) are accepted.
        using As4ProtectedMessage ok = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = As4TestFixtures.CreateUserMessaging("inherited@tx.example.invalid", timestamp: now),
            PMode = pMode,
            BodyInnerXmlUtf8 = "<Payload wsu:Id=\"inner-1\" xml:lang=\"en\"/>"u8.ToArray(),
            TimeProvider = clock,
        });
        Encoding.UTF8.GetString(ok.SoapEnvelopeUtf8.Span).ShouldContain("inner-1",Shouldly.Case.Sensitive);

        // 7. Depth limit enforced on body inner XML.
        As4PMode tightLimitsMode = new(
            "tight-limits",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery115,
            XmlSignatureAlgorithm.RsaSha256,
            XmlDigestAlgorithm.Sha256,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes128Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            RequireSignature = false,
            RequireEncryption = false,
            RequireTimestamp = false,
            Limits = new As4Limits { MaxXmlDepth = 8, MaxXmlAttributes = 4 },
        };

        As4Exception depthEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging("depth@tx.example.invalid", timestamp: now),
                PMode = tightLimitsMode,
                BodyInnerXmlUtf8 = "<a><b><c><d><e><f><g/></f></e></d></c></b></a>"u8.ToArray(),
                TimeProvider = clock,
            }));
        depthEx.FailureKind.ShouldBe(As4FailureKind.LimitExceeded);

        As4Exception attrLimitEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageProtector.ProtectAsync(new As4ProtectRequest
            {
                Messaging = As4TestFixtures.CreateUserMessaging("attrs@tx.example.invalid", timestamp: now),
                PMode = tightLimitsMode,
                BodyInnerXmlUtf8 = "<a k1=\"1\" k2=\"2\" k3=\"3\" k4=\"4\" k5=\"5\"/>"u8.ToArray(),
                TimeProvider = clock,
            }));
        attrLimitEx.FailureKind.ShouldBe(As4FailureKind.LimitExceeded);
    }
}
