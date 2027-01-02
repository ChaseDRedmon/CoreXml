using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

[TestFixture]
public sealed class CryptographyFaultInjectionTests : IDisposable
{
    private const string PhiSentinel = "PHI-SSN-999-88-7777";
    private readonly RSA _rsa;
    private readonly RSA _wrongRsa;
    private readonly X509Certificate2 _cert;
    private readonly X509Certificate2 _wrongCert;
    private readonly XmlSigningCredentials _credentials;

    public CryptographyFaultInjectionTests()
    {
        _rsa = RSA.Create(2048);
        _wrongRsa = RSA.Create(2048);
        var req1 = new CertificateRequest("CN=fault-test.corexml.invalid", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req1.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        _cert = req1.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        var req2 = new CertificateRequest("CN=wrong-key.corexml.invalid", _wrongRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req2.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        _wrongCert = req2.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        _credentials = XmlSigningCredentials.FromCertificate(_cert);
    }

    public void Dispose()
    {
        _cert.Dispose();
        _wrongCert.Dispose();
        _rsa.Dispose();
        _wrongRsa.Dispose();
    }

    [Test]
    public async Task XmlStreamingSignature_SignEnvelopedAsync_FaultingStreamAndPipe_PropagatesFaultWithZeroPartialOutputOnReadFailure()
    {
        byte[] xml = Encoding.UTF8.GetBytes(
            $"<Patient xmlns=\"urn:example:phi\"><Name>{PhiSentinel}</Name><Note>{new string('A', 256)}</Note></Patient>");
        XmlTargetSelector selector = XmlTargetSelector.WholeDocument;

        // 1. Mid-read IOException on source Stream writes zero bytes to destination.
        await using (var failSrc = new FaultingStream(readData: xml, maxBytesPerRead: 24, failOnReadCall: 3))
        await using (var dest = new FaultingStream())
        {
            await Should.ThrowAsync<IOException>(() =>
                XmlStreamingSignature.SignEnvelopedAsync(failSrc, dest, selector, _credentials).AsTask());
            dest.BytesWritten.ShouldBe(0);
        }

        // 2. Mid-write IOException on destination Stream unwinds cleanly.
        await using (var src = new MemoryStream(xml))
        await using (var failDest = new FaultingStream(failAfterWriteBytes: 32))
        {
            await Should.ThrowAsync<IOException>(() =>
                XmlStreamingSignature.SignEnvelopedAsync(src, failDest, selector, _credentials).AsTask());
        }

        // 3. Mid-read IOException on PipeReader advances previous read cleanly and writes zero bytes to PipeWriter.
        var failPipeReader = new FaultingPipeReader(xml, chunkSize: 24, failOnReadCall: 3);
        var pipeWriter = new FaultingPipeWriter();
        await Should.ThrowAsync<IOException>(() =>
            XmlStreamingSignature.SignEnvelopedAsync(failPipeReader, pipeWriter, selector, _credentials).AsTask());
        failPipeReader.IsReadingActive.ShouldBeFalse();
        pipeWriter.WrittenSpan.Length.ShouldBe(0);

        // 4. Mid-flush IOException on PipeWriter unwinds cleanly.
        var goodPipeReader = new FaultingPipeReader(xml, chunkSize: 64);
        var failPipeWriter = new FaultingPipeWriter(failOnFlushCall: 1);
        await Should.ThrowAsync<IOException>(() =>
            XmlStreamingSignature.SignEnvelopedAsync(goodPipeReader, failPipeWriter, selector, _credentials).AsTask());
        goodPipeReader.IsReadingActive.ShouldBeFalse();
    }

    [Test]
    public void Utf8Canonicalizer_FaultingDestinationBufferWriter_UnwindsCleanlyWithoutLeaks()
    {
        byte[] xml = Encoding.UTF8.GetBytes($"<Patient xmlns=\"urn:example:phi\"><Record>{PhiSentinel}_{new string('X', 256)}</Record></Patient>");
        var failingSink = new FaultingPipeWriter(
            failOnGetMemoryCall: 1,
            exceptionFactory: static () => new OutOfMemoryException("Simulated destination writer OOM."));

        Should.Throw<OutOfMemoryException>(() => Utf8Canonicalizer.Canonicalize(xml, failingSink));
    }

    [Test]
    public void XmlEncryption_Decrypt_WrongKeyOrCorruptCiphertext_FailsClosedWithScrubbedExceptionAndNoOracleInnerException()
    {
        byte[] xml = Encoding.UTF8.GetBytes($"<Patient xmlns=\"urn:example:phi\"><Secret>{PhiSentinel}</Secret></Patient>");
        XmlTargetSelector target = XmlTargetSelector.ForElement(new XmlExpandedName("Patient", "urn:example:phi"));
        byte[] encrypted = XmlEncryption.Encrypt(xml, target, XmlEncryptionMode.Element, XmlEncryptionRecipient.FromCertificate(_cert, "k1"));

        XmlTargetSelector encTarget = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace));
        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(encrypted, encTarget, StaticRsaDecryptionKeyResolver.FromCertificate(_wrongCert, "k1")));

        ex.InnerException.ShouldBeNull();
        ex.Message.ShouldNotContain(PhiSentinel);
        ex.Message.ShouldNotContain("OAEP");
        ex.Message.ShouldNotContain("padding");
    }
}
