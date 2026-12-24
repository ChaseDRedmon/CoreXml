using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using CoreXml.CoreWCF.Security;
using CoreXml.Cryptography;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace CoreXml.CoreWCF.Security.Tests;

public sealed class CoreWcfSecurityCveHardeningTests
{
    private const string Soap12Ns = "http://www.w3.org/2003/05/soap-envelope";
    private const string WsseNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    private const string Saml2Ns = "urn:oasis:names:tc:SAML:2.0:assertion";

    [Fact]
    public void XuaValidator_Rejects_Comments_In_AttributeValue_And_AuthnContextClassRef()
    {
        using RSA rsa = RSA.Create(2048);
        using X509Certificate2 cert = CreateSelfSignedCert(rsa, "CN=xua-comment-test.example.invalid");
        var clock = new FixedClock(new DateTimeOffset(2026, 4, 1, 12, 5, 0, TimeSpan.Zero));
        var validator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false),
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            ReplayCache = new BoundedMemoryReplayCache(16),
            TimeProvider = clock,
        });

        byte[] signedWithAttrComment = BuildSignedSoapEnvelope(
            cert,
            rsa,
            "_xua_attr_comment",
            extraAttributeValue: "admin<!--spoof-->user");
        XmlSecurityException ex1 = Assert.Throws<XmlSecurityException>(() => validator.Validate(signedWithAttrComment));
        Assert.Equal("CXML_XUA_COMMENT_INJECTION", ex1.FailureCode);

        byte[] signedWithAuthnComment = BuildSignedSoapEnvelope(
            cert,
            rsa,
            "_xua_authn_comment",
            authnContextClassRef: "urn:oasis:names:tc:SAML:2.0:ac:classes:<!--c-->PasswordProtectedTransport");
        XmlSecurityException ex2 = Assert.Throws<XmlSecurityException>(() => validator.Validate(signedWithAuthnComment));
        Assert.Equal("CXML_XUA_COMMENT_INJECTION", ex2.FailureCode);
    }

    [Fact]
    public async Task XuaSoapSecurityMiddleware_Default_Strips_Security_Header_And_OptIn_Replaces_With_Canonical_Verified()
    {
        using RSA rsa = RSA.Create(2048);
        using X509Certificate2 cert = CreateSelfSignedCert(rsa, "CN=xua-mw-test.example.invalid");
        var clock = new FixedClock(new DateTimeOffset(2026, 4, 1, 12, 5, 0, TimeSpan.Zero));
        byte[] soapBytes = BuildSignedSoapEnvelope(
            cert,
            rsa,
            "_xua_mw_strip",
            securityHeaderPrefixComment: "<!--untrusted-security-comment-->");

        // 1. Default StripVerifiedSecurityHeader = true -> downstream receives NO wsse:Security header
        string? downstreamStrippedBody = null;
        var stripOptions = new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false),
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            ReplayCache = new BoundedMemoryReplayCache(16),
            TimeProvider = clock,
        };
        Assert.True(stripOptions.StripVerifiedSecurityHeader);

        var stripMw = new XuaSoapSecurityMiddleware(async ctx =>
        {
            using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8, leaveOpen: true);
            downstreamStrippedBody = await sr.ReadToEndAsync();
        }, stripOptions);

        var ctx1 = new DefaultHttpContext();
        ctx1.Request.Method = HttpMethods.Post;
        ctx1.Request.Path = "/soap";
        ctx1.Request.Body = new MemoryStream(soapBytes);
        await stripMw.InvokeAsync(ctx1);

        Assert.NotNull(downstreamStrippedBody);
        Assert.DoesNotContain("wsse:Security", downstreamStrippedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Assertion", downstreamStrippedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("untrusted-security-comment", downstreamStrippedBody, StringComparison.Ordinal);
        Assert.Contains("<Ping/>", downstreamStrippedBody, StringComparison.Ordinal);

        // 2. Opt-in StripVerifiedSecurityHeader = false -> downstream receives canonical verified assertion WITHOUT comments or ds:Signature
        string? downstreamCanonicalBody = null;
        var keepOptions = new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false),
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            ReplayCache = new BoundedMemoryReplayCache(16),
            TimeProvider = clock,
            StripVerifiedSecurityHeader = false,
        };
        var keepMw = new XuaSoapSecurityMiddleware(async ctx =>
        {
            using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8, leaveOpen: true);
            downstreamCanonicalBody = await sr.ReadToEndAsync();
        }, keepOptions);

        var ctx2 = new DefaultHttpContext();
        ctx2.Request.Method = HttpMethods.Post;
        ctx2.Request.Path = "/soap";
        ctx2.Request.Body = new MemoryStream(soapBytes);
        await keepMw.InvokeAsync(ctx2);

        Assert.NotNull(downstreamCanonicalBody);
        Assert.Contains("<wsse:Security", downstreamCanonicalBody, StringComparison.Ordinal);
        Assert.Contains("ID=\"_xua_mw_strip\"", downstreamCanonicalBody, StringComparison.Ordinal);
        Assert.DoesNotContain("untrusted-security-comment", downstreamCanonicalBody, StringComparison.Ordinal);
        Assert.DoesNotContain("SignatureValue", downstreamCanonicalBody, StringComparison.Ordinal);

        // 3. Default-namespace SOAP Envelope with StripVerifiedSecurityHeader = false MUST reset xmlns="" on <wsse:Security>
        //    so SOAP namespace never leaks into unqualified child elements inside the verified assertion.
        byte[] defaultNsSoap = BuildSignedSoapEnvelopeWithDefaultSoapNamespace(cert, rsa, "_xua_mw_defns");
        string? downstreamDefaultNsBody = null;
        var defNsMw = new XuaSoapSecurityMiddleware(async ctx =>
        {
            using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8, leaveOpen: true);
            downstreamDefaultNsBody = await sr.ReadToEndAsync();
        }, new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false),
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            ReplayCache = new BoundedMemoryReplayCache(16),
            TimeProvider = clock,
            StripVerifiedSecurityHeader = false,
        });

        var ctx3 = new DefaultHttpContext();
        ctx3.Request.Method = HttpMethods.Post;
        ctx3.Request.Path = "/soap";
        ctx3.Request.Body = new MemoryStream(defaultNsSoap);
        await defNsMw.InvokeAsync(ctx3);

        Assert.NotNull(downstreamDefaultNsBody);
        XDocument parsed = XDocument.Parse(downstreamDefaultNsBody);
        XElement? roleElem = parsed.Descendants().SingleOrDefault(e => string.Equals(e.Name.LocalName, "UnqualifiedRole", StringComparison.Ordinal));
        Assert.NotNull(roleElem);
        Assert.Equal(string.Empty, roleElem.Name.NamespaceName);
    }

    [Fact]
    public async Task WsSecuritySoapProtector_Rejects_CrossAttribute_Id_Collision_Between_WsuId_And_XmlId_Or_Id()
    {
        using RSA rsa = RSA.Create(2048);
        using X509Certificate2 cert = CreateSelfSignedCert(rsa, "CN=wssec-id-test.example.invalid");
        var clock = new FixedClock(new DateTimeOffset(2026, 4, 1, 12, 5, 0, TimeSpan.Zero));
        var profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1;

        byte[] baseSoap = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:a="http://www.w3.org/2005/08/addressing" xmlns:wsu="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd">
              <s:Header>
                <a:Action>urn:example:ping</a:Action>
                <a:To>https://service.example.invalid/ws</a:To>
                <a:MessageID>urn:uuid:11111111-1111-1111-1111-111111111111</a:MessageID>
              </s:Header>
              <s:Body wsu:Id="body-1"><Ping/></s:Body>
            </s:Envelope>
            """u8.ToArray();

        byte[] signed = await WsSecuritySoapProtector.ProtectAsync(baseSoap, new WsSecuritySoapProtectionOptions
        {
            Profile = profile,
            SigningCredentials = XmlSigningCredentials.FromRsa(rsa, cert),
            TimeProvider = clock,
        });

        var valOpts = new WsSecuritySoapValidationOptions
        {
            Profile = profile,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false),
            ReplayCache = new BoundedMemoryReplayCache(16),
            TimeProvider = clock,
        };

        string signedXml = Encoding.UTF8.GetString(signed);

        // Collision via xml:id="body-1"
        string xmlIdCollision = signedXml.Replace("<Ping/>", "<Ping xml:id=\"body-1\"/>", StringComparison.Ordinal);
        XmlSecurityException ex1 = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(Encoding.UTF8.GetBytes(xmlIdCollision), valOpts));
        Assert.Equal("CXML_WSSEC_DUPLICATE_ID", ex1.FailureCode);

        // Collision via Id="body-1"
        string plainIdCollision = signedXml.Replace("<Ping/>", "<Ping Id=\"body-1\"/>", StringComparison.Ordinal);
        XmlSecurityException ex2 = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(Encoding.UTF8.GetBytes(plainIdCollision), valOpts));
        Assert.Equal("CXML_WSSEC_DUPLICATE_ID", ex2.FailureCode);
    }

    private static byte[] BuildSignedSoapEnvelope(
        X509Certificate2 cert,
        RSA rsa,
        string assertionId,
        string extraAttributeValue = "hello",
        string authnContextClassRef = "urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport",
        string securityHeaderPrefixComment = "")
    {
        string rawAssertion = $"""
            <saml:Assertion xmlns:saml="{Saml2Ns}" ID="{assertionId}" Version="2.0" IssueInstant="2026-04-01T12:00:00Z">
              <saml:Issuer>https://issuer.example.invalid/xua</saml:Issuer>
              <saml:Subject>
                <saml:NameID>user-1</saml:NameID>
                <saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer"/>
              </saml:Subject>
              <saml:Conditions NotBefore="2026-04-01T12:00:00Z" NotOnOrAfter="2026-04-01T12:15:00Z">
                <saml:AudienceRestriction><saml:Audience>https://service.example.invalid/xua</saml:Audience></saml:AudienceRestriction>
              </saml:Conditions>
              <saml:AuthnStatement AuthnInstant="2026-04-01T12:00:00Z">
                <saml:AuthnContext><saml:AuthnContextClassRef>{authnContextClassRef}</saml:AuthnContextClassRef></saml:AuthnContext>
              </saml:AuthnStatement>
              <saml:AttributeStatement>
                <saml:Attribute Name="urn:example:attr"><saml:AttributeValue>{extraAttributeValue}</saml:AttributeValue></saml:Attribute>
              </saml:AttributeStatement>
            </saml:Assertion>
            """;

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Assertion", Saml2Ns),
            XmlIdAttributeRule.SamlId);
        byte[] signedAssertion = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(rawAssertion),
            selector,
            XmlSigningCredentials.FromRsa(rsa, cert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });

        string envelope = $"""
            <s:Envelope xmlns:s="{Soap12Ns}">
              <s:Header>
                <wsse:Security xmlns:wsse="{WsseNs}" s:mustUnderstand="1">{securityHeaderPrefixComment}{Encoding.UTF8.GetString(signedAssertion)}</wsse:Security>
              </s:Header>
              <s:Body><Ping/></s:Body>
            </s:Envelope>
            """;
        return Encoding.UTF8.GetBytes(envelope);
    }

    private static byte[] BuildSignedSoapEnvelopeWithDefaultSoapNamespace(X509Certificate2 cert, RSA rsa, string assertionId)
    {
        string rawAssertion = $"""
            <saml:Assertion xmlns:saml="{Saml2Ns}" ID="{assertionId}" Version="2.0" IssueInstant="2026-04-01T12:00:00Z">
              <saml:Issuer>https://issuer.example.invalid/xua</saml:Issuer>
              <saml:Subject>
                <saml:NameID>user-1</saml:NameID>
                <saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer"/>
              </saml:Subject>
              <saml:Conditions NotBefore="2026-04-01T12:00:00Z" NotOnOrAfter="2026-04-01T12:15:00Z">
                <saml:AudienceRestriction><saml:Audience>https://service.example.invalid/xua</saml:Audience></saml:AudienceRestriction>
              </saml:Conditions>
              <saml:AttributeStatement>
                <saml:Attribute Name="urn:example:role"><saml:AttributeValue><UnqualifiedRole code="1"/></saml:AttributeValue></saml:Attribute>
              </saml:AttributeStatement>
            </saml:Assertion>
            """;

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Assertion", Saml2Ns),
            XmlIdAttributeRule.SamlId);
        byte[] signedAssertion = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(rawAssertion),
            selector,
            XmlSigningCredentials.FromRsa(rsa, cert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });

        string envelope = $"""
            <Envelope xmlns="{Soap12Ns}">
              <Header>
                <wsse:Security xmlns:wsse="{WsseNs}" xmlns:s="{Soap12Ns}" s:mustUnderstand="1" xmlns="">{Encoding.UTF8.GetString(signedAssertion)}</wsse:Security>
              </Header>
              <Body><Ping/></Body>
            </Envelope>
            """;
        return Encoding.UTF8.GetBytes(envelope);
    }

    private static X509Certificate2 CreateSelfSignedCert(RSA rsa, string subject)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
