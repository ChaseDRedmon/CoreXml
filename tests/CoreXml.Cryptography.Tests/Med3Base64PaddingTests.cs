using System.Security.Cryptography;
using System.Text;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

public sealed class Med3Base64PaddingTests
{
    [TestCase("AB==")]
    [TestCase("AAB=")]
    public void Issue1315_XmlSecurityPreflight_RejectsNonCanonicalBase64PaddingInSignatureAndCert(string badB64)
    {
        string xml = $"""
            <Root xmlns="urn:example:med3" Id="r1">
              <ds:Signature xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
                <ds:SignedInfo>
                  <ds:CanonicalizationMethod Algorithm="http://www.w3.org/2001/10/xml-exc-c14n#"/>
                  <ds:SignatureMethod Algorithm="http://www.w3.org/2001/04/xmldsig-more#rsa-sha256"/>
                  <ds:Reference URI="#r1">
                    <ds:Transforms>
                      <ds:Transform Algorithm="http://www.w3.org/2000/09/xmldsig#enveloped-signature"/>
                      <ds:Transform Algorithm="http://www.w3.org/2001/10/xml-exc-c14n#"/>
                    </ds:Transforms>
                    <ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>
                    <ds:DigestValue>{badB64}</ds:DigestValue>
                  </ds:Reference>
                </ds:SignedInfo>
                <ds:SignatureValue>AAAA</ds:SignatureValue>
              </ds:Signature>
            </Root>
            """;

        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(Encoding.UTF8.GetBytes(xml), XmlTargetSelector.WholeDocument));
        ex.FailureCode.ShouldBe("CXML_SEC_INVALID_BASE64");
    }
    [TestCase("AB==")]
    [TestCase("AAB=")]
    public void Issue1315_XmlKeyInfoMatcher_DecodeBoundedBase64_AndParseKeyInfo_RejectNonCanonicalPadding(string badB64)
    {
        int total = 0;
        XmlSecurityException boundedEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlKeyInfoMatcher.DecodeBoundedBase64(badB64, ref total, 1024));
        boundedEx.FailureCode.ShouldBe("CXML_SEC_INVALID_BASE64");

        string keyInfoXml = $"""
            <ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
              <ds:X509Data>
                <ds:X509Certificate>{badB64}</ds:X509Certificate>
              </ds:X509Data>
            </ds:KeyInfo>
            """;
        XmlSecurityException parseEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(keyInfoXml), XmlSecurityLimits.Default));
        parseEx.FailureCode.ShouldBe("CXML_SEC_INVALID_BASE64");
    }
    [TestCase("AB==")]
    [TestCase("AAB=")]
    public void Issue1315_XmlEncryption_ParseDetachedEncryptedDataDescriptors_RejectsNonCanonicalPadding(string badB64)
    {
        string soap = $"""
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope">
              <s:Header>
                <wsse:Security xmlns:wsse="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd">
                  <xenc:EncryptedData xmlns:xenc="http://www.w3.org/2001/04/xmlenc#" Type="http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Content-Only">
                    <xenc:EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#aes256-gcm"/>
                    <ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
                      <xenc:EncryptedKey>
                        <xenc:EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#rsa-oaep">
                          <ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>
                          <xenc11:MGF xmlns:xenc11="http://www.w3.org/2009/xmlenc11#" Algorithm="http://www.w3.org/2009/xmlenc11#mgf1sha256"/>
                        </xenc:EncryptionMethod>
                        <xenc:CipherData><xenc:CipherValue>{badB64}</xenc:CipherValue></xenc:CipherData>
                      </xenc:EncryptedKey>
                    </ds:KeyInfo>
                    <xenc:CipherData><xenc:CipherReference URI="cid:att-1"/></xenc:CipherData>
                  </xenc:EncryptedData>
                </wsse:Security>
              </s:Header>
              <s:Body/>
            </s:Envelope>
            """;

        XmlExpandedName[] securityPath =
        [
            new("Envelope", "http://www.w3.org/2003/05/soap-envelope"),
            new("Header", "http://www.w3.org/2003/05/soap-envelope"),
            new("Security", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"),
        ];

        // First prove canonical padding parses cleanly to a detached descriptor.
        string validSoap = soap.Replace(badB64, "AA==", StringComparison.Ordinal);
        IReadOnlyList<DetachedEncryptedDataDescriptor> ok = XmlEncryption.ParseDetachedEncryptedDataDescriptors(
            Encoding.UTF8.GetBytes(validSoap),
            securityPath,
            new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1 });
        ok.ShouldHaveSingleItem();

        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.ParseDetachedEncryptedDataDescriptors(
                Encoding.UTF8.GetBytes(soap),
                securityPath,
                new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1 }));
        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
        ex.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
    }

    [Test]
    public void Issue1315_XmlKeyInfoMatcher_DecodeBoundedBase64_AcceptsCanonicalPadding()
    {
        int total = 0;
        XmlKeyInfoMatcher.DecodeBoundedBase64("AA==", ref total, 1024).ShouldBe(new byte[] { 0x00 });
        XmlKeyInfoMatcher.DecodeBoundedBase64("AAA=", ref total, 1024).ShouldBe(new byte[] { 0x00, 0x00 });
        total.ShouldBe(3);
    }
}
