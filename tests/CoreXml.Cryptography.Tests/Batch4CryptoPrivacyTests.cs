using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

public enum EncryptedPhiStatus
{
    Open,
    Closed,
}

public sealed class EncryptedPhiDto
{
    public int PatientCode { get; set; }
    public bool Flag { get; set; }
    public decimal Balance { get; set; }
    public EncryptedPhiStatus Status { get; set; }
}

[XmlSerializable(typeof(EncryptedPhiDto))]
public partial class EncryptedPhiContext : XmlSerializerContext
{
}

public sealed class Batch4CryptoPrivacyTests
{
    private const string SecretToken = "SECRET-PHI-12345";

    private static X509Certificate2 CreateRsaCert(RSA rsa, string subject)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    private static void AssertNoSecret(Action action)
    {
        Exception? ex = TestRecord.Exception(action);
        ex.ShouldNotBeNull();
        for (Exception? cur = ex; cur is not null; cur = cur.InnerException)
            cur.Message.ShouldNotContain(SecretToken,Shouldly.Case.Sensitive);
    }
    [TestCase($"<EncryptedPhiDto><PatientCode>{SecretToken}</PatientCode><Flag>true</Flag><Balance>1.0</Balance><Status>Open</Status></EncryptedPhiDto>")]
    [TestCase($"<EncryptedPhiDto><PatientCode>1</PatientCode><Flag>{SecretToken}</Flag><Balance>1.0</Balance><Status>Open</Status></EncryptedPhiDto>")]
    [TestCase($"<EncryptedPhiDto><PatientCode>1</PatientCode><Flag>true</Flag><Balance>{SecretToken}</Balance><Status>Open</Status></EncryptedPhiDto>")]
    [TestCase($"<EncryptedPhiDto><PatientCode>1</PatientCode><Flag>true</Flag><Balance>1.0</Balance><Status>{SecretToken}</Status></EncryptedPhiDto>")]
    public void Issue1281_DecryptedAndVerifiedDeserialize_NeverLeakPlaintextTokensInExceptionMessages(string xml)
    {
        using RSA rsa = RSA.Create(2048);
        using X509Certificate2 cert = CreateRsaCert(rsa, "CN=privacy-test.invalid");
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        // 1. Encrypted -> DecryptedXmlResult.DeserializeDecrypted<T> (reflection and source-generated context)
        byte[] encrypted = XmlEncryption.Encrypt(
            utf8,
            XmlTargetSelector.WholeDocument,
            XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromCertificate(cert));
        using (DecryptedXmlResult decrypted = XmlEncryption.Decrypt(
            encrypted,
            XmlTargetSelector.WholeDocument,
            StaticRsaDecryptionKeyResolver.FromRsa(rsa, "k1", cert)))
        {
            AssertNoSecret(() => decrypted.DeserializeDecrypted<EncryptedPhiDto>());
            AssertNoSecret(() => decrypted.DeserializeDecrypted<EncryptedPhiDto>(EncryptedPhiContext.Default));
        }

        // 2. Signed -> VerifiedXmlSelection.Deserialize<T> (reflection and source-generated context)
        byte[] signed = XmlEnvelopedSignature.Sign(
            utf8,
            XmlTargetSelector.WholeDocument,
            XmlSigningCredentials.FromRsa(rsa, cert));
        using (VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
            signed,
            XmlTargetSelector.WholeDocument,
            new PinnedCertificateTrustPolicy([cert])))
        {
            AssertNoSecret(() => verified.Deserialize<EncryptedPhiDto>());
            AssertNoSecret(() => verified.Deserialize<EncryptedPhiDto>(EncryptedPhiContext.Default));
        }
    }
}
