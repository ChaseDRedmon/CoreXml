using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.XAdES.Tests;

public sealed class Med3XadesBase64PaddingTests
{
    [TestCase("AB==")]
    [TestCase("AC==")]
    [TestCase("Ax==")]
    [TestCase("AAB=")]
    [TestCase("AAC=")]
    [TestCase("AAD=")]
    [TestCase(" A B = \r\n = ")]
    [TestCase(" A A B \t = ")]
    public void Issue1315_XadesXmlHelpers_DecodeBase64Bounded_RejectsNonCanonicalPaddingBits(string badB64)
    {
        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesXmlHelpers.DecodeBase64Bounded(badB64, maxDecodedBytes: 1024, limitCode: "CXML_XADES_LIMIT_TEST"));
        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        ex.FailureCode.ShouldBe("CXML_XADES_INVALID_BASE64");
    }
    [TestCase("AA==",new byte[] { 0x00 })]
    [TestCase("AQ==",new byte[] { 0x01 })]
    [TestCase("AAA=",new byte[] { 0x00, 0x00 })]
    [TestCase("AAE=",new byte[] { 0x00, 0x01 })]
    [TestCase(" A g = \n = ",new byte[] { 0x02 })]
    public void Issue1315_XadesXmlHelpers_DecodeBase64Bounded_AcceptsCanonicalPaddingBits(string canonicalB64, byte[] expected)
    {
        byte[] decoded = XadesXmlHelpers.DecodeBase64Bounded(canonicalB64, maxDecodedBytes: 1024, limitCode: "CXML_XADES_LIMIT_TEST");
        decoded.ShouldBe(expected);
    }
}
