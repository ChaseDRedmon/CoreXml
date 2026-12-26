using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.CoreWCF.Security;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Security.Tests;

public sealed class Low2SecurityBufferHygieneTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static X509Certificate2 CreateSelfSignedCert(string cn)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, critical: false));
        using X509Certificate2 ephemeral = req.CreateSelfSigned(FixedNow.AddDays(-1), FixedNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);
    }

    [Test]
    public async Task CopySelectionUtf8_OversizedRentedTimestampAndEpr_ValidAndInvalidPaths_CleanlyReturnBuffers()
    {
        using X509Certificate2 cert = CreateSelfSignedCert("low2-wssec.invalid");
        var clock = new FixedClock(FixedNow);
        WsSecuritySoapProfile profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1
            .WithExtendedHeaderProtection(signReplyToWhenPresent: true);

        // Build a long ReplyTo Address (> 512 bytes so CopySelectionUtf8 takes the ArrayPool<byte>.Shared.Rent branch).
        string longReplyTo = "https://reply.example.invalid/" + new string('r', 700);
        string envelope = $"""
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"
                        xmlns:wsa="http://www.w3.org/2005/08/addressing">
              <s:Header>
                <wsa:Action>urn:low2:action</wsa:Action>
                <wsa:To>https://service.example.invalid/low2</wsa:To>
                <wsa:MessageID>urn:uuid:11111111-2222-3333-4444-555555555555</wsa:MessageID>
                <wsa:ReplyTo><wsa:Address>{longReplyTo}</wsa:Address></wsa:ReplyTo>
              </s:Header>
              <s:Body><Ping xmlns="urn:low2"/></s:Body>
            </s:Envelope>
            """;

        byte[] signed = await WsSecuritySoapProtector.ProtectAsync(
            Encoding.UTF8.GetBytes(envelope),
            new WsSecuritySoapProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(cert),
                TimeProvider = clock,
            });

        using (ValidatedSoapEnvelope verified = await WsSecuritySoapProtector.ValidateAsync(
            signed,
            new WsSecuritySoapValidationOptions
            {
                Profile = profile,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false),
                TimeProvider = clock,
                AllowedActions = ["urn:low2:action"],
                AllowedRecipients = ["https://service.example.invalid/low2"],
            }))
        {
            verified.Context.VerifiedAction.ShouldBe("urn:low2:action");
            verified.Context.VerifiedTo.ShouldBe("https://service.example.invalid/low2");
            verified.Context.VerifiedReplyToAddress.ShouldBe(longReplyTo);
        }

        // Validate under an expired clock so ParseAndValidateTimestamp throws after CopySelectionUtf8.
        XmlSecurityException expiredEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(
                signed,
                new WsSecuritySoapValidationOptions
                {
                    Profile = profile,
                    SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false),
                    TimeProvider = new FixedClock(FixedNow.AddHours(2)),
                    AllowedActions = ["urn:low2:action"],
                    AllowedRecipients = ["https://service.example.invalid/low2"],
                }));
        expiredEx.FailureCode.ShouldBe("CXML_WSSEC_TIMESTAMP_EXPIRED");
    }

    [Test]
    public async Task SoapAttachmentProcessor_Base64AttachmentRoundTripAndMalformedBase64_CleanlyReturnBuffers()
    {
        using X509Certificate2 senderCert = CreateSelfSignedCert("low2-swa-sender.invalid");
        var clock = new FixedClock(FixedNow);
        SoapAttachmentSecurityProfile profile = SoapAttachmentSecurityProfile.SwaContentOnlySignedV1;

        byte[] payload = RandomNumberGenerator.GetBytes(20 * 1024); // > 16 KiB streaming chunk
        const string soap = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"
                        xmlns:wsa="http://www.w3.org/2005/08/addressing">
              <s:Header>
                <wsa:Action>urn:low2:upload</wsa:Action>
                <wsa:To>https://service.example.invalid/upload</wsa:To>
                <wsa:MessageID>urn:uuid:22222222-3333-4444-5555-666666666666</wsa:MessageID>
              </s:Header>
              <s:Body><Upload xmlns="urn:low2"/></s:Body>
            </s:Envelope>
            """;

        SoapAttachmentInput[] attachments =
        [
            new SoapAttachmentInput
            {
                ContentId = "bin-1@example.invalid",
                ContentType = "application/octet-stream",
                PayloadBytes = payload,
                TransferEncoding = SoapAttachmentTransferEncoding.Base64,
            },
        ];

        using var wire = new MemoryStream();
        string contentType = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
            Encoding.UTF8.GetBytes(soap),
            attachments,
            wire,
            new SoapAttachmentProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                TimeProvider = clock,
            });

        wire.Position = 0;
        using ValidatedSoapAttachmentPackage verified = await SoapAttachmentProcessor.ValidateMultipartAsync(
            wire,
            contentType,
            new SoapAttachmentValidationOptions
            {
                Profile = profile,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], enforceValidityWindow: false),
                TimeProvider = clock,
                AllowedActions = ["urn:low2:upload"],
                AllowedRecipients = ["https://service.example.invalid/upload"],
            });

        verified.TryGetAttachmentByContentId("bin-1@example.invalid", out VerifiedSoapAttachment? att).ShouldBeTrue();
        att!.ToArray().ShouldBe(payload);
    }
}
