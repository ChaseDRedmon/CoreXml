using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

public sealed class High1CryptoUtf16BomTests : IDisposable
{
    private readonly RSA _rsa;
    private readonly X509Certificate2 _cert;

    public High1CryptoUtf16BomTests()
    {
        _rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=High1-Test", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        _cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    public void Dispose()
    {
        _cert.Dispose();
        _rsa.Dispose();
    }

    public static IEnumerable<object[]> InvalidUtf16CryptoPayloads()
    {
        const string body = "<Root><Val>1</Val></Root>";

        // Duplicate UTF-16LE / UTF-16BE BOM
        yield return [(byte[])[0xFF, 0xFE, 0xFF, 0xFE, .. Encoding.Unicode.GetBytes(body)]];
        yield return [(byte[])[0xFE, 0xFF, 0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(body)]];

        // BOM-less UTF-16LE / UTF-16BE without XML declaration
        yield return [Encoding.Unicode.GetBytes(body)];
        yield return [Encoding.BigEndianUnicode.GetBytes(body)];

        // BOM-less UTF-16LE / UTF-16BE with version-only declaration (no encoding)
        yield return [Encoding.Unicode.GetBytes("<?xml version=\"1.0\"?>" + body)];
        yield return [Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\"?>" + body)];

        // BOM-less UTF-16LE / UTF-16BE with generic encoding="UTF-16"
        yield return [Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-16\"?>" + body)];
        yield return [Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?>" + body)];

        // Contradictory endianness (with and without BOM)
        yield return [Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16be\"?>" + body)];
        yield return [Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16le\"?>" + body)];
        yield return [(byte[])[0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16be\"?>" + body)]];
        yield return [(byte[])[0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16le\"?>" + body)]];

        // Non-UTF-16 encoding declaration on UTF-16 stream
        yield return [(byte[])[0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>" + body)]];
        yield return [(byte[])[0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?>" + body)]];
        yield return [Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>" + body)];

        // Whitespace-padded (>4096-byte) mismatched encoding="utf-8" declaration on BOM UTF-16LE/BE
        string paddedMismatch = "<?xml version=\"1.0\"" + new string(' ', 4100) + "encoding=\"utf-8\"?>" + body;
        yield return [(byte[])[0xFF, 0xFE, .. Encoding.Unicode.GetBytes(paddedMismatch)]];
        yield return [(byte[])[0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(paddedMismatch)]];
    }
    [TestCaseSource(nameof(InvalidUtf16CryptoPayloads))]
    public void SignAndEncrypt_RejectInvalidUtf16BomOrDeclaration_WithInvalidUtf16FailureCode(byte[] payload)
    {
        var credentials = XmlSigningCredentials.FromCertificate(_cert);
        var recipient = XmlEncryptionRecipient.FromCertificate(_cert, "r1");

        XmlSecurityException signEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Sign(payload, XmlTargetSelector.WholeDocument, credentials));
        signEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        signEx.FailureCode.ShouldBe("CXML_SEC_INVALID_UTF16");

        XmlSecurityException encEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Encrypt(payload, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, recipient));
        encEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        encEx.FailureCode.ShouldBe("CXML_SEC_INVALID_UTF16");
    }

    [Test]
    public void SignAndVerify_ValidBomlessUtf16LeAndBe_WithExplicitEndianDeclaration_Succeed()
    {
        const string body = "<Root><Val>42</Val></Root>";
        byte[] le = Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16le\"?>" + body);
        byte[] be = Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16be\"?>" + body);
        byte[] bomLeNoDecl = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(body)];

        var credentials = XmlSigningCredentials.FromCertificate(_cert);
        var trust = new PinnedCertificateTrustPolicy([_cert]);

        foreach (byte[] input in new[] { le, be, bomLeNoDecl })
        {
            byte[] signed = XmlEnvelopedSignature.Sign(input, XmlTargetSelector.WholeDocument, credentials);
            using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(signed, XmlTargetSelector.WholeDocument, trust);
            Encoding.UTF8.GetString(verified.ToUtf8Bytes()).ShouldBe(body);
        }

        // BOM UTF-16LE starting with <?xml-stylesheet ...?> (not an XML declaration) succeeds even when >4096 bytes.
        string stylesheetPi = "<?xml-stylesheet type=\"text/xsl\" href=\"" + new string('a', 4100) + ".xsl\"?>";
        byte[] bomLeStylesheet = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(stylesheetPi + body)];
        byte[] signedPi = XmlEnvelopedSignature.Sign(bomLeStylesheet, XmlTargetSelector.WholeDocument, credentials);
        using VerifiedXmlSelection verifiedPi = XmlEnvelopedSignature.Verify(signedPi, XmlTargetSelector.WholeDocument, trust);
        Encoding.UTF8.GetString(verifiedPi.ToUtf8Bytes()).ShouldBe(stylesheetPi + "\n" + body);
    }
}
