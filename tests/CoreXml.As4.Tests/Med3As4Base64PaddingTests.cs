using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.As4;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.As4.Tests;

public sealed class Med3As4Base64PaddingTests
{
    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
    [TestCase("AB==")]
    [TestCase("AAB=")]
    public async Task Issue1315_As4ReceiptSignatureHelper_RejectsNonCanonicalBase64PaddingInSignatureValue(string badB64)
    {
        DateTimeOffset now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(now);

        using RSA signerRsa = RSA.Create(3072);
        using X509Certificate2 signerCert = As4TestFixtures.CreateRsaCert("CN=med3-as4.example.invalid", signerRsa, now);

        As4PMode pMode = new(
            "med3-as4-b64",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery115StrictClassical,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlDigestAlgorithm.Sha384,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes256Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            RequireEncryption = false,
        };

        var creds = XmlSigningCredentials.FromRsa(signerRsa, signerCert);
        EbMs3Messaging userMsg = As4TestFixtures.CreateUserMessaging("med3-b64-user@example.invalid", timestamp: now);
        await using As4ProtectedMessage protectedMsg = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            PMode = pMode,
            Messaging = userMsg,
            SigningCredentials = creds,
            TimeProvider = clock,
            BodyInnerXmlUtf8 = "<Order xmlns=\"urn:example:as4\"><Total>10</Total></Order>"u8.ToArray(),
        });

        using As4ValidatedMessage validatedUser = await As4MessageValidator.ValidateEnvelopeAsync(
            protectedMsg.SoapEnvelopeUtf8,
            new As4ValidationOptions
            {
                PMode = pMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([signerCert], enforceValidityWindow: true, timeProvider: clock),
                TimeProvider = clock,
            });

        byte[] receiptSoap = await As4ReceiptBuilder.BuildReceiptSoapAsync(
            validatedUser,
            "med3-b64-rcpt@example.invalid",
            pMode,
            creds,
            clock);

        string receiptXml = Encoding.UTF8.GetString(receiptSoap);
        int svStart = receiptXml.IndexOf("<ds:SignatureValue>", StringComparison.Ordinal) + "<ds:SignatureValue>".Length;
        int svEnd = receiptXml.IndexOf("</ds:SignatureValue>", svStart, StringComparison.Ordinal);
        string mutated = string.Concat(receiptXml.AsSpan(0, svStart), badB64, receiptXml.AsSpan(svEnd));

        As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(() =>
            As4MessageValidator.ValidateEnvelopeAsync(
                Encoding.UTF8.GetBytes(mutated),
                new As4ValidationOptions
                {
                    PMode = pMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([signerCert], enforceValidityWindow: true, timeProvider: clock),
                    TimeProvider = clock,
                }).AsTask());

        ex.FailureKind.ShouldBe(As4FailureKind.SignatureFailed);
        ex.FailureCode.ShouldBe("AS4_INVALID_SIGNATURE_BASE64");
    }
    [TestCase("AB==")]
    [TestCase("AAB=")]
    [TestCase("A==")]
    [TestCase("A=")]
    [TestCase("AAAAA==")]
    public void Issue1315_As4_HasCanonicalBase64Padding_RejectsNonCanonicalAndShortInputs(string badB64)
    {
        As4ReceiptSignatureHelper.HasCanonicalBase64Padding(badB64.AsSpan()).ShouldBeFalse();
    }
    [TestCase("AB==")]
    [TestCase("AAB=")]
    public void Issue1315_As4_NrrDigestBase64_RejectsNonCanonicalPaddingInHeaderAndReceiptVerification(string badB64)
    {
        // 1. EbMs3HeaderSerializer rejects non-canonical padding in NonRepudiationInformation/ds:DigestValue.
        string messagingXml = $"""
            <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/"
                          xmlns:ebbp="http://docs.oasis-open.org/ebxml-bp/ebbp-signals-2.0"
                          xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
              <eb:SignalMessage>
                <eb:MessageInfo>
                  <eb:Timestamp>2026-05-01T12:00:00Z</eb:Timestamp>
                  <eb:MessageId>rcpt-b64-1@example.invalid</eb:MessageId>
                  <eb:RefToMessageId>orig-1@example.invalid</eb:RefToMessageId>
                </eb:MessageInfo>
                <eb:Receipt>
                  <ebbp:NonRepudiationInformation>
                    <ebbp:MessagePartNRInformation>
                      <ds:Reference URI="#body-1">
                        <ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>
                        <ds:DigestValue>{badB64}</ds:DigestValue>
                      </ds:Reference>
                    </ebbp:MessagePartNRInformation>
                  </ebbp:NonRepudiationInformation>
                </eb:Receipt>
              </eb:SignalMessage>
            </eb:Messaging>
            """;

        As4Exception headerEx = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            EbMs3HeaderSerializer.Parse(Encoding.UTF8.GetBytes(messagingXml)));
        headerEx.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
        headerEx.FailureCode.ShouldBe("AS4_INVALID_DIGEST_BASE64");

        // 2. As4ReceiptBuilder.VerifyReceiptMatchesReferences rejects non-canonical digest Base64 directly.
        var canonicalRef = new EbMs3NonRepudiationReference("#body-1", "http://www.w3.org/2001/04/xmlenc#sha256", "AA==");
        var nonCanonicalRef = new EbMs3NonRepudiationReference("#body-1", "http://www.w3.org/2001/04/xmlenc#sha256", badB64);
        var signal = new EbMs3SignalMessage(
            new EbMs3MessageInfo(new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero), "rcpt-b64-2@example.invalid", "orig-1@example.invalid"),
            Receipt: new EbMs3Receipt([nonCanonicalRef]));

        As4Exception verifyEx = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4ReceiptBuilder.VerifyReceiptMatchesReferences(signal, "orig-1@example.invalid", [canonicalRef]));
        verifyEx.FailureKind.ShouldBe(As4FailureKind.ReceiptMismatch);
        verifyEx.FailureCode.ShouldBe("AS4_RECEIPT_INVALID_DIGEST_BASE64");
    }
}
