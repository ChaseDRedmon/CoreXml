#pragma warning disable CXMLPQC001, SYSLIB5006 // Exercises experimental post-quantum CoreWCF WS-Security profiles.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.CoreWCF.Security;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Security.Tests;

public sealed class CoreWcfPostQuantumTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task Soap12_Signed_And_SignThenEncrypt_And_Swa_Cnsa20_RoundTrip()
    {
        if (!MLDsa.IsSupported || !MLKem.IsSupported)
            return;

        using MLDsa signerKey = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa87);
        var req = new CertificateRequest(new X500DistinguishedName("CN=wssec-pq-signer.example.invalid"), signerKey);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 signerCert = req.CreateSelfSigned(BaseTime.AddDays(-1), BaseTime.AddDays(30));

        using MLKem recipientKem = MLKem.GenerateKey(MLKemAlgorithm.MLKem1024);
        var clock = new FixedClock(BaseTime);

        byte[] soap = Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<s:Header><a:Action>urn:example:pq</a:Action><a:To>https://svc.example.invalid/pq</a:To><a:MessageID>urn:uuid:22222222-2222-2222-2222-222222222222</a:MessageID></s:Header>" +
            "<s:Body><Echo>pq-secret</Echo></s:Body></s:Envelope>");

        // SignedOnly
        byte[] signedOnly = await WsSecuritySoapProtector.ProtectAsync(soap, new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampCnsa20V1,
            SigningCredentials = XmlSigningCredentials.FromMlDsa(signerKey, signerCert),
            TimeProvider = clock,
        });
        using (ValidatedSoapEnvelope valSigned = await WsSecuritySoapProtector.ValidateAsync(signedOnly, new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampCnsa20V1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([signerCert], timeProvider: clock),
            TimeProvider = clock,
        }))
        {
            valSigned.Context.VerifiedAction.ShouldBe("urn:example:pq");
        }

        // SignThenEncrypt
        byte[] encMsg = await WsSecuritySoapProtector.ProtectAsync(soap, new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyCnsa20V1,
            SigningCredentials = XmlSigningCredentials.FromMlDsa(signerKey, signerCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromMlKem(recipientKem, "pq-rec"),
            TimeProvider = clock,
        });
        Encoding.UTF8.GetString(encMsg).ShouldNotContain("pq-secret",Case.Sensitive);

        using (ValidatedSoapEnvelope valEnc = await WsSecuritySoapProtector.ValidateAsync(encMsg, new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyCnsa20V1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([signerCert], timeProvider: clock),
            KeyMaterialResolver = StaticKeyMaterialResolver.FromMlKem(recipientKem, "pq-rec"),
            TimeProvider = clock,
        }))
        {
            valEnc.Context.WasEncrypted.ShouldBeTrue();
            valEnc.Context.VerifiedAction.ShouldBe("urn:example:pq");
        }

        // SwA content-only SignThenEncrypt
        byte[] attachmentPayload = "pq-swa-attachment-payload"u8.ToArray();
        var attachment = new SoapAttachmentInput { ContentId = "att-pq@example.invalid", ContentType = "application/octet-stream", PayloadBytes = attachmentPayload };
        using var mimeOut = new MemoryStream();
        string contentType = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
            soap,
            [attachment],
            mimeOut,
            new SoapAttachmentProtectionOptions
            {
                Profile = SoapAttachmentSecurityProfile.SwaContentOnlySignThenEncryptCnsa20V1,
                SigningCredentials = XmlSigningCredentials.FromMlDsa(signerKey, signerCert),
                EncryptionRecipient = XmlEncryptionRecipient.FromMlKem(recipientKem, "pq-rec"),
                TimeProvider = clock,
            });

        mimeOut.Position = 0;
        using ValidatedSoapAttachmentPackage valSwa = await SoapAttachmentProcessor.ValidateMultipartAsync(
            mimeOut,
            contentType,
            new SoapAttachmentValidationOptions
            {
                Profile = SoapAttachmentSecurityProfile.SwaContentOnlySignThenEncryptCnsa20V1,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([signerCert], timeProvider: clock),
                KeyMaterialResolver = StaticKeyMaterialResolver.FromMlKem(recipientKem, "pq-rec"),
                TimeProvider = clock,
            });
        valSwa.Attachments.ShouldHaveSingleItem();
        valSwa.Attachments[0].ToArray().ShouldBe(attachmentPayload);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
