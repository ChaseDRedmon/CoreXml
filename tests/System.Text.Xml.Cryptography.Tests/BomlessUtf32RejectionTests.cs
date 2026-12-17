using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.Cryptography;
using Xunit;

namespace SystemTextXml.Cryptography.Tests;

public sealed class BomlessUtf32RejectionTests
{
    private sealed class DenyAllTrustPolicy : IXmlSignerTrustPolicy
    {
        public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint untrustedHint) => [];

        public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits) =>
            XmlTrustDecision.Untrusted("STX_SEC_UNTRUSTED");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Utf32_WithOrWithoutBom_IsRejectedWithUnsupportedEncodingFailureCode(bool bigEndian, bool emitBom)
    {
        var encoding = new UTF32Encoding(bigEndian, byteOrderMark: emitBom, throwOnInvalidCharacters: true);
        byte[] preamble = emitBom ? encoding.GetPreamble() : [];
        byte[] body = encoding.GetBytes("<root>hello</root>");
        byte[] payload = [.. preamble, .. body];

        XmlSecurityException transcoderEx = Assert.Throws<XmlSecurityException>(() =>
            XmlEncodingTranscoder.DetectEncoding(payload));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, transcoderEx.FailureKind);
        Assert.Equal("STX_SEC_UNSUPPORTED_ENCODING", transcoderEx.FailureCode);

        XmlSecurityException verifyEx = Assert.Throws<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(payload, XmlTargetSelector.WholeDocument, new DenyAllTrustPolicy()));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, verifyEx.FailureKind);
        Assert.Equal("STX_SEC_UNSUPPORTED_ENCODING", verifyEx.FailureCode);
    }
}
