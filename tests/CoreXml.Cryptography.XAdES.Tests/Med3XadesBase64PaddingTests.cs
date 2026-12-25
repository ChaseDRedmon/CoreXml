using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using Xunit;

namespace CoreXml.Cryptography.XAdES.Tests;

public sealed class Med3XadesBase64PaddingTests
{
    [Theory]
    [InlineData("AB==")]
    [InlineData("AC==")]
    [InlineData("Ax==")]
    [InlineData("AAB=")]
    [InlineData("AAC=")]
    [InlineData("AAD=")]
    [InlineData(" A B = \r\n = ")]
    [InlineData(" A A B \t = ")]
    public void Issue1315_XadesXmlHelpers_DecodeBase64Bounded_RejectsNonCanonicalPaddingBits(string badB64)
    {
        XmlSecurityException ex = Assert.Throws<XmlSecurityException>(() =>
            XadesXmlHelpers.DecodeBase64Bounded(badB64, maxDecodedBytes: 1024, limitCode: "CXML_XADES_LIMIT_TEST"));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, ex.FailureKind);
        Assert.Equal("CXML_XADES_INVALID_BASE64", ex.FailureCode);
    }

    [Theory]
    [InlineData("AA==", new byte[] { 0x00 })]
    [InlineData("AQ==", new byte[] { 0x01 })]
    [InlineData("AAA=", new byte[] { 0x00, 0x00 })]
    [InlineData("AAE=", new byte[] { 0x00, 0x01 })]
    [InlineData(" A g = \n = ", new byte[] { 0x02 })]
    public void Issue1315_XadesXmlHelpers_DecodeBase64Bounded_AcceptsCanonicalPaddingBits(string canonicalB64, byte[] expected)
    {
        byte[] decoded = XadesXmlHelpers.DecodeBase64Bounded(canonicalB64, maxDecodedBytes: 1024, limitCode: "CXML_XADES_LIMIT_TEST");
        Assert.Equal(expected, decoded);
    }
}
