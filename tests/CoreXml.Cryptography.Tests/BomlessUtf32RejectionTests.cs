using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

public sealed class BomlessUtf32RejectionTests
{
    private sealed class DenyAllTrustPolicy : IXmlSignerTrustPolicy
    {
        public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint untrustedHint) => [];

        public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits) =>
            XmlTrustDecision.Untrusted("CXML_SEC_UNTRUSTED");
    }
    [TestCase(false,false)]
    [TestCase(true,false)]
    [TestCase(false,true)]
    [TestCase(true,true)]
    public void Utf32_WithOrWithoutBom_IsRejectedWithUnsupportedEncodingFailureCode(bool bigEndian, bool emitBom)
    {
        var encoding = new UTF32Encoding(bigEndian, byteOrderMark: emitBom, throwOnInvalidCharacters: true);
        byte[] preamble = emitBom ? encoding.GetPreamble() : [];
        byte[] body = encoding.GetBytes("<root>hello</root>");
        byte[] payload = [.. preamble, .. body];

        XmlSecurityException transcoderEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncodingTranscoder.DetectEncoding(payload));
        transcoderEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        transcoderEx.FailureCode.ShouldBe("CXML_SEC_UNSUPPORTED_ENCODING");

        XmlSecurityException verifyEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(payload, XmlTargetSelector.WholeDocument, new DenyAllTrustPolicy()));
        verifyEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        verifyEx.FailureCode.ShouldBe("CXML_SEC_UNSUPPORTED_ENCODING");
    }
}
