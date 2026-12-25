using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.CoreWCF;
using CoreXml.CoreWCF.Security;
using CoreXml.Cryptography;
using Xunit;

namespace CoreXml.CoreWCF.Security.Tests;

public sealed class Med3WcfSecurityHardeningTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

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

    // -----------------------------------------------------------------------
    // Issue #1304: SwA decrypted MIME headers must use strict UTF-8 decoding
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("invalid-value")]
    [InlineData("invalid-name")]
    [InlineData("whitespace-name")]
    public async Task Issue1304_SwaComplete_DecryptedMimeHeaders_InvalidUtf8OrEmptyName_FailsClosed(string mode)
    {
        using X509Certificate2 senderCert = CreateSelfSignedCert("med3-swa-sender.invalid");
        using X509Certificate2 receiverCert = CreateSelfSignedCert("med3-swa-receiver.invalid");
        var clock = new FixedClock(FixedNow);
        SoapAttachmentSecurityProfile profile = SoapAttachmentSecurityProfile.SwaCompleteSignThenEncryptV1;

        byte[] badHeaderPlaintext = mode switch
        {
            "invalid-value" => [
                .. Encoding.ASCII.GetBytes("Content-Type: text/plain\r\nX-Custom: bad-"),
                0xFF, 0xFE,
                .. Encoding.ASCII.GetBytes("\r\n\r\nhello-payload"),
            ],
            "invalid-name" => [
                .. Encoding.ASCII.GetBytes("Content-Type: text/plain\r\nX-"),
                0x80, 0xC0,
                .. Encoding.ASCII.GetBytes(": value\r\n\r\nhello-payload"),
            ],
            "whitespace-name" => Encoding.ASCII.GetBytes("   : value\r\n\r\npayload"),
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };

        const string cid = "doc-bad-utf8@example.invalid";
        using DetachedEncryptedBinaryResult encrypted = XmlEncryption.EncryptDetachedBinary(
            badHeaderPlaintext,
            "cid:" + cid,
            "http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Complete",
            XmlEncryptionRecipient.FromCertificate(receiverCert, "recv-key"),
            new XmlEncryptionOptions { Profile = profile.AttachmentEncryptionProfile });

        string encryptedDataXml = Encoding.UTF8.GetString(encrypted.ToEncryptedDataXmlUtf8Bytes());
        string soap = $"""
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:wsse="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd">
              <s:Header>
                <wsse:Security s:mustUnderstand="1">{encryptedDataXml}</wsse:Security>
              </s:Header>
              <s:Body><Ping xmlns="urn:example:med3"/></s:Body>
            </s:Envelope>
            """;

        const string boundary = "med3-boundary-1304";
        using var multipart = new MemoryStream();
        WriteMultipartPart(multipart, boundary, "root@example.invalid", "application/soap+xml; charset=utf-8", Encoding.UTF8.GetBytes(soap));
        WriteMultipartPart(multipart, boundary, cid, "application/octet-stream", encrypted.CipherPayload.Span);
        multipart.Write(Encoding.ASCII.GetBytes($"--{boundary}--\r\n"));
        multipart.Position = 0;

        string contentType = $"multipart/related; type=\"application/soap+xml\"; start=\"<root@example.invalid>\"; boundary=\"{boundary}\"";

        XmlSecurityException ex = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.ValidateMultipartAsync(
                multipart,
                contentType,
                new SoapAttachmentValidationOptions
                {
                    Profile = profile,
                    SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], enforceValidityWindow: false),
                    DecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "recv-key"),
                    TimeProvider = clock,
                }));

        Assert.Equal(XmlSecurityFailureKind.AuthenticationFailed, ex.FailureKind);
        Assert.Equal("CXML_SEC_DECRYPTION_FAILED", ex.FailureCode);
        if (!string.Equals(mode, "whitespace-name", StringComparison.Ordinal))
            Assert.IsType<DecoderFallbackException>(ex.InnerException);
    }

    private static void WriteMultipartPart(Stream dest, string boundary, string cid, string contentType, ReadOnlySpan<byte> body)
    {
        string header = $"--{boundary}\r\nContent-Type: {contentType}\r\nContent-Transfer-Encoding: binary\r\nContent-ID: <{cid}>\r\n\r\n";
        dest.Write(Encoding.ASCII.GetBytes(header));
        dest.Write(body);
        dest.Write("\r\n"u8);
    }

    // -----------------------------------------------------------------------
    // Issue #1312: WS-Trust duplicate singleton rejection (RST & RSTR/RSTRC)
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(
        "<wst:TokenType>urn:a</wst:TokenType><wst:TokenType>urn:b</wst:TokenType>",
        "CXML_WST_DUPLICATE_TOKEN_TYPE")]
    [InlineData(
        "<wst:RequestType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/Issue</wst:RequestType>",
        "CXML_WST_DUPLICATE_REQUEST_TYPE")]
    [InlineData(
        "<wsp:AppliesTo xmlns:wsp=\"http://schemas.xmlsoap.org/ws/2004/09/policy\" xmlns:wsa=\"http://www.w3.org/2005/08/addressing\"><wsa:EndpointReference><wsa:Address>https://rp1.example.invalid</wsa:Address></wsa:EndpointReference></wsp:AppliesTo><wsp:AppliesTo xmlns:wsp=\"http://schemas.xmlsoap.org/ws/2004/09/policy\" xmlns:wsa=\"http://www.w3.org/2005/08/addressing\"><wsa:EndpointReference><wsa:Address>https://rp2.example.invalid</wsa:Address></wsa:EndpointReference></wsp:AppliesTo>",
        "CXML_WST_DUPLICATE_APPLIES_TO")]
    [InlineData(
        "<wsp:AppliesTo xmlns:wsp=\"http://schemas.xmlsoap.org/ws/2004/09/policy\" xmlns:wsa=\"http://www.w3.org/2005/08/addressing\"><wsa:EndpointReference><wsa:Address>https://rp1.example.invalid</wsa:Address></wsa:EndpointReference><wsa:EndpointReference><wsa:Address>https://rp2.example.invalid</wsa:Address></wsa:EndpointReference></wsp:AppliesTo>",
        "CXML_WST_DUPLICATE_APPLIES_TO")]
    [InlineData(
        "<wsp:AppliesTo xmlns:wsp=\"http://schemas.xmlsoap.org/ws/2004/09/policy\" xmlns:wsa=\"http://www.w3.org/2005/08/addressing\"><wsa:EndpointReference><wsa:Address>https://rp1.example.invalid</wsa:Address><wsa:Address>https://rp2.example.invalid</wsa:Address></wsa:EndpointReference></wsp:AppliesTo>",
        "CXML_WST_DUPLICATE_EPR_ADDRESS")]
    [InlineData(
        "<wst:KeyType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/Bearer</wst:KeyType><wst:KeyType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/PublicKey</wst:KeyType>",
        "CXML_WST_DUPLICATE_KEY_TYPE")]
    [InlineData(
        "<wst:KeySize>256</wst:KeySize><wst:KeySize>512</wst:KeySize>",
        "CXML_WST_DUPLICATE_KEY_SIZE")]
    [InlineData(
        "<wst:Lifetime xmlns:wsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\"><wsu:Created>2026-05-01T12:00:00Z</wsu:Created></wst:Lifetime><wst:Lifetime xmlns:wsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\"><wsu:Created>2026-05-01T12:05:00Z</wsu:Created></wst:Lifetime>",
        "CXML_WST_DUPLICATE_LIFETIME")]
    [InlineData(
        "<wst:Lifetime xmlns:wsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\"><wsu:Created>2026-05-01T12:00:00Z</wsu:Created><wsu:Created>2026-05-01T12:01:00Z</wsu:Created></wst:Lifetime>",
        "CXML_WST_DUPLICATE_LIFETIME_CREATED")]
    [InlineData(
        "<wst:Lifetime xmlns:wsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\"><wsu:Expires>2026-05-01T13:00:00Z</wsu:Expires><wsu:Expires>2026-05-01T14:00:00Z</wsu:Expires></wst:Lifetime>",
        "CXML_WST_DUPLICATE_LIFETIME_EXPIRES")]
    [InlineData(
        "<wst:Entropy><wst:BinarySecret>AAAA</wst:BinarySecret></wst:Entropy><wst:Entropy><wst:BinarySecret>BBBB</wst:BinarySecret></wst:Entropy>",
        "CXML_WST_DUPLICATE_ENTROPY")]
    [InlineData(
        "<wst:Entropy><wst:BinarySecret>AAAA</wst:BinarySecret><wst:BinarySecret>BBBB</wst:BinarySecret></wst:Entropy>",
        "CXML_WST_DUPLICATE_BINARY_SECRET")]
    [InlineData(
        "<wst14:ActAs xmlns:wst14=\"http://docs.oasis-open.org/ws-sx/ws-trust/200802\"><tok1/></wst14:ActAs><wst14:ActAs xmlns:wst14=\"http://docs.oasis-open.org/ws-sx/ws-trust/200802\"><tok2/></wst14:ActAs>",
        "CXML_WST_DUPLICATE_ACT_AS")]
    [InlineData(
        "<wst14:ActAs xmlns:wst14=\"http://docs.oasis-open.org/ws-sx/ws-trust/200802\"><tok1/><tok2/></wst14:ActAs>",
        "CXML_WST_DUPLICATE_ACT_AS")]
    [InlineData(
        "<wst:UseKey><k1/><k2/></wst:UseKey>",
        "CXML_WST_DUPLICATE_USE_KEY")]
    public void Issue1312_WsTrust_DeserializeRst_RejectsDuplicateSingletons(string duplicateFragment, string expectedCode)
    {
        string xml = $"""
            <wst:RequestSecurityToken xmlns:wst="http://docs.oasis-open.org/ws-sx/ws-trust/200512">
              <wst:RequestType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/Issue</wst:RequestType>
              {duplicateFragment}
            </wst:RequestSecurityToken>
            """;

        XmlSecurityException ex = Assert.Throws<XmlSecurityException>(() =>
            WsTrustSerializer.DeserializeRst(Encoding.UTF8.GetBytes(xml)));
        Assert.Equal(XmlSecurityFailureKind.AmbiguousTarget, ex.FailureKind);
        Assert.Equal(expectedCode, ex.FailureCode);
    }

    [Fact]
    public void Issue1312_WsTrust_DeserializeRst_PreservesMultiOccurrenceClaims()
    {
        const string xml = """
            <wst:RequestSecurityToken xmlns:wst="http://docs.oasis-open.org/ws-sx/ws-trust/200512">
              <wst:RequestType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/Issue</wst:RequestType>
              <wst:Claims Dialect="http://schemas.xmlsoap.org/ws/2005/05/identity">
                <i:ClaimType xmlns:i="http://schemas.xmlsoap.org/ws/2005/05/identity" Uri="urn:claim:1"/>
                <i:ClaimType xmlns:i="http://schemas.xmlsoap.org/ws/2005/05/identity" Uri="urn:claim:2" Optional="true"/>
              </wst:Claims>
              <wst:Claims Dialect="http://schemas.xmlsoap.org/ws/2005/05/identity">
                <i:ClaimType xmlns:i="http://schemas.xmlsoap.org/ws/2005/05/identity" Uri="urn:claim:3"/>
              </wst:Claims>
            </wst:RequestSecurityToken>
            """;

        WsTrustRequestSecurityToken rst = WsTrustSerializer.DeserializeRst(Encoding.UTF8.GetBytes(xml));
        Assert.Equal(3, rst.Claims.Count);
        Assert.Equal("urn:claim:1", rst.Claims[0].Uri);
        Assert.Equal("urn:claim:2", rst.Claims[1].Uri);
        Assert.True(rst.Claims[1].IsOptional);
        Assert.Equal("urn:claim:3", rst.Claims[2].Uri);
    }

    [Theory]
    [InlineData(
        "<wst:TokenType>urn:a</wst:TokenType><wst:TokenType>urn:b</wst:TokenType>",
        "CXML_WST_DUPLICATE_TOKEN_TYPE")]
    [InlineData(
        "<wst:KeyType>urn:k1</wst:KeyType><wst:KeyType>urn:k2</wst:KeyType>",
        "CXML_WST_DUPLICATE_KEY_TYPE")]
    [InlineData(
        "<wst:KeySize>256</wst:KeySize><wst:KeySize>512</wst:KeySize>",
        "CXML_WST_DUPLICATE_KEY_SIZE")]
    [InlineData(
        "<wst:Lifetime xmlns:wsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\"><wsu:Created>2026-05-01T12:00:00Z</wsu:Created></wst:Lifetime><wst:Lifetime xmlns:wsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\"><wsu:Expires>2026-05-01T13:00:00Z</wsu:Expires></wst:Lifetime>",
        "CXML_WST_DUPLICATE_LIFETIME")]
    [InlineData(
        "<wst:Lifetime xmlns:wsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\"><wsu:Created>2026-05-01T12:00:00Z</wsu:Created><wsu:Created>2026-05-01T12:01:00Z</wsu:Created></wst:Lifetime>",
        "CXML_WST_DUPLICATE_LIFETIME_CREATED")]
    [InlineData(
        "<wst:Lifetime xmlns:wsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\"><wsu:Expires>2026-05-01T13:00:00Z</wsu:Expires><wsu:Expires>2026-05-01T14:00:00Z</wsu:Expires></wst:Lifetime>",
        "CXML_WST_DUPLICATE_LIFETIME_EXPIRES")]
    [InlineData(
        "<wst:RequestedSecurityToken/><wst:RequestedSecurityToken><tok/></wst:RequestedSecurityToken>",
        "CXML_WST_MULTIPLE_TOKENS")]
    [InlineData(
        "<wst:RequestedAttachedReference><wsse:SecurityTokenReference xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><wsse:KeyIdentifier>id-1</wsse:KeyIdentifier></wsse:SecurityTokenReference></wst:RequestedAttachedReference><wst:RequestedAttachedReference><wsse:SecurityTokenReference xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><wsse:KeyIdentifier>id-2</wsse:KeyIdentifier></wsse:SecurityTokenReference></wst:RequestedAttachedReference>",
        "CXML_WST_DUPLICATE_ATTACHED_REFERENCE")]
    [InlineData(
        "<wst:RequestedUnattachedReference><wsse:SecurityTokenReference xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><wsse:KeyIdentifier>id-1</wsse:KeyIdentifier></wsse:SecurityTokenReference></wst:RequestedUnattachedReference><wst:RequestedUnattachedReference><wsse:SecurityTokenReference xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><wsse:KeyIdentifier>id-2</wsse:KeyIdentifier></wsse:SecurityTokenReference></wst:RequestedUnattachedReference>",
        "CXML_WST_DUPLICATE_UNATTACHED_REFERENCE")]
    [InlineData(
        "<wst:RequestedAttachedReference><wsse:SecurityTokenReference xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><wsse:KeyIdentifier>id-1</wsse:KeyIdentifier><wsse:KeyIdentifier>id-2</wsse:KeyIdentifier></wsse:SecurityTokenReference></wst:RequestedAttachedReference>",
        "CXML_WST_DUPLICATE_TOKEN_REFERENCE")]
    [InlineData(
        "<wst:RequestedProofToken><wst:BinarySecret>AAAA</wst:BinarySecret></wst:RequestedProofToken><wst:RequestedProofToken><wst:BinarySecret>BBBB</wst:BinarySecret></wst:RequestedProofToken>",
        "CXML_WST_DUPLICATE_PROOF_TOKEN")]
    [InlineData(
        "<wst:RequestedProofToken><wst:BinarySecret>AAAA</wst:BinarySecret><wst:BinarySecret>BBBB</wst:BinarySecret></wst:RequestedProofToken>",
        "CXML_WST_DUPLICATE_BINARY_SECRET")]
    [InlineData(
        "<wst:Entropy><wst:BinarySecret>AAAA</wst:BinarySecret></wst:Entropy><wst:Entropy><wst:BinarySecret>BBBB</wst:BinarySecret></wst:Entropy>",
        "CXML_WST_DUPLICATE_ENTROPY")]
    [InlineData(
        "<wsp:AppliesTo xmlns:wsp=\"http://schemas.xmlsoap.org/ws/2004/09/policy\" xmlns:wsa=\"http://www.w3.org/2005/08/addressing\"><wsa:EndpointReference><wsa:Address>https://rp1.example.invalid</wsa:Address><wsa:Address>https://rp2.example.invalid</wsa:Address></wsa:EndpointReference></wsp:AppliesTo>",
        "CXML_WST_DUPLICATE_EPR_ADDRESS")]
    public void Issue1312_WsTrust_DeserializeRstr_RejectsDuplicateSingletons(string duplicateFragment, string expectedCode)
    {
        string xml = $"""
            <wst:RequestSecurityTokenResponse xmlns:wst="http://docs.oasis-open.org/ws-sx/ws-trust/200512">
              {duplicateFragment}
            </wst:RequestSecurityTokenResponse>
            """;

        XmlSecurityException ex = Assert.Throws<XmlSecurityException>(() =>
            WsTrustSerializer.DeserializeRstr(Encoding.UTF8.GetBytes(xml)));
        Assert.Equal(XmlSecurityFailureKind.AmbiguousTarget, ex.FailureKind);
        Assert.Equal(expectedCode, ex.FailureCode);
    }

    [Fact]
    public void Issue1312_WsTrust_RstrCollection_AllowsSeparateSingletonsPerResponse()
    {
        var collection = new WsTrustRequestSecurityTokenResponseCollection();
        collection.Responses.Add(new WsTrustRequestSecurityTokenResponse
        {
            TokenType = WsTrustConstants.Saml2TokenType,
            AppliesTo = new WsAddressingEndpointReference("https://rp1.example.invalid"),
            Lifetime = new WsTrustLifetime(FixedNow, FixedNow.AddHours(1)),
            KeySize = 256,
            RequestedSecurityTokenUtf8 = "<tok1/>"u8.ToArray(),
            RequestedAttachedReferenceId = "id-1",
            RequestedUnattachedReferenceId = "id-1",
        });
        collection.Responses.Add(new WsTrustRequestSecurityTokenResponse
        {
            TokenType = WsTrustConstants.Saml2AssertionUrnTokenType,
            AppliesTo = new WsAddressingEndpointReference("https://rp2.example.invalid"),
            Lifetime = new WsTrustLifetime(FixedNow, FixedNow.AddHours(2)),
            KeySize = 512,
            RequestedSecurityTokenUtf8 = "<tok2/>"u8.ToArray(),
            RequestedAttachedReferenceId = "id-2",
            RequestedUnattachedReferenceId = "id-2",
        });

        byte[] bytes = WsTrustSerializer.SerializeRstrCollection(collection);
        WsTrustRequestSecurityTokenResponseCollection parsed = WsTrustSerializer.DeserializeRstrCollection(bytes);
        Assert.Equal(2, parsed.Responses.Count);
        Assert.Equal("id-1", parsed.Responses[0].RequestedAttachedReferenceId);
        Assert.Equal("id-2", parsed.Responses[1].RequestedAttachedReferenceId);
    }
}
