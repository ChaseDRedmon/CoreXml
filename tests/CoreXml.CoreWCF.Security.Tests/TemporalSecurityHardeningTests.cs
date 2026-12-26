using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.CoreWCF.Security;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Security.Tests;

public sealed class TemporalSecurityHardeningTests : IDisposable
{
    private const string Soap12Ns = "http://www.w3.org/2003/05/soap-envelope";
    private const string WsseNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    private const string Saml2Ns = "urn:oasis:names:tc:SAML:2.0:assertion";
    private const string Issuer = "https://idp.temporal.invalid/xua";
    private const string Audience = "https://sp.temporal.invalid/xds";
    private static readonly DateTimeOffset FixedNow = new(2026, 4, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly RSA _idpRsa;
    private readonly X509Certificate2 _idpCert;

    public TemporalSecurityHardeningTests()
    {
        _idpRsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=idp.temporal.invalid", _idpRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, critical: false));
        using X509Certificate2 ephemeral = req.CreateSelfSigned(FixedNow.AddDays(-2), FixedNow.AddDays(30));
        _idpCert = X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);
    }

    public void Dispose()
    {
        _idpCert.Dispose();
        _idpRsa.Dispose();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
    [TestCase("14:00:00Z")]
    [TestCase("23:59:59")]
    [TestCase("---25Z")]
    [TestCase("2026-12-25Z")]
    [TestCase("2026-12-25")]
    [TestCase("12/25/2026 1:00 PM")]
    [TestCase("2026-04-15T12:00:00z")]
    [TestCase("2026-04-15T12:00:00")]
    [TestCase("2026-04-15T24:01:00Z")]
    [TestCase("2026-04-15T12:60:00Z")]
    [TestCase("2026-04-15T12:34:60Z")]
    [TestCase("2025-02-29T12:00:00Z")]
    [TestCase("2026-04-15T12:00:00+14:01")]
    [TestCase("2026-04-15T12:00:00+00:60")]
    [TestCase("9999-12-31T24:00:00Z")]
    [TestCase("0001-01-01T00:00:00+01:00")]
    [TestCase("9999-12-31T23:59:59-01:00")]
    public void WsSecurity_TryParseStrictUtcTimestamp_RejectsEvergreenAndInvalid(string bad)
    {
        WsSecurityXmlHelpers.TryParseStrictUtcTimestamp(Encoding.UTF8.GetBytes(bad), out _).ShouldBeFalse();
        WsSecurityXmlHelpers.TryParseStrictUtcTimestamp(bad.AsSpan(), out _).ShouldBeFalse();
    }
    [TestCase("14:00:00Z")]
    [TestCase("23:59:59")]
    [TestCase("2026-12-25")]
    [TestCase("12/25/2026 1:00 PM")]
    [TestCase("2026-04-15T12:00:00")]
    [TestCase("2026-04-15T12:00:00z")]
    [TestCase("2026-04-15T12:00:00+14:01")]
    [TestCase("2025-02-29T12:00:00Z")]
    public void WsTrust_Lifetime_RejectsEvergreenAndMalformedTimestamps(string bad)
    {
        string xml = $"""
            <wst:RequestSecurityToken xmlns:wst="http://docs.oasis-open.org/ws-sx/ws-trust/200512" xmlns:wsu="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd">
              <wst:RequestType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/Issue</wst:RequestType>
              <wst:Lifetime><wsu:Created>{bad}</wsu:Created><wsu:Expires>2026-04-15T13:00:00Z</wsu:Expires></wst:Lifetime>
            </wst:RequestSecurityToken>
            """;

        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            WsTrustSerializer.DeserializeRst(Encoding.UTF8.GetBytes(xml)));
        ex.FailureCode.ShouldBe("CXML_WST_INVALID_LIFETIME");
    }

    [Test]
    public void WsTrust_Lifetime_AcceptsStrictUtcWithXmlWhitespace()
    {
        string xml = """
            <wst:RequestSecurityToken xmlns:wst="http://docs.oasis-open.org/ws-sx/ws-trust/200512" xmlns:wsu="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd">
              <wst:RequestType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/Issue</wst:RequestType>
              <wst:Lifetime><wsu:Created> 2026-04-15T12:00:00Z </wsu:Created><wsu:Expires>2026-04-15T15:00:00+02:00</wsu:Expires></wst:Lifetime>
            </wst:RequestSecurityToken>
            """;

        WsTrustRequestSecurityToken rst = WsTrustSerializer.DeserializeRst(Encoding.UTF8.GetBytes(xml));
        rst.Lifetime.ShouldNotBeNull();
        rst.Lifetime.CreatedUtc.ShouldBe(FixedNow);
        rst.Lifetime.ExpiresUtc.ShouldBe(FixedNow.AddHours(1));
    }
    [TestCase("2026-04-15T12:00:00+00:00")]
    [TestCase("2026-04-15T12:00:00+02:00")]
    [TestCase("2026-04-15T12:00:00z")]
    [TestCase("2026-04-15T12:00:00")]
    public void Xua_RejectsNonUtcZ_IssueInstant_And_AuthnInstant(string badInstant)
    {
        XuaSamlAssertionValidator validator = CreateValidator();
        string nb = IsoUtc(FixedNow.AddMinutes(-1));
        string exp = IsoUtc(FixedNow.AddMinutes(5));

        string badIssue = $"""
            <saml:Assertion xmlns:saml="{Saml2Ns}" Version="2.0" ID="_bad_ii" IssueInstant="{badInstant}">
              <saml:Issuer>{Issuer}</saml:Issuer>
              <saml:Subject><saml:NameID>u</saml:NameID><saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer"><saml:SubjectConfirmationData NotOnOrAfter="{exp}"/></saml:SubjectConfirmation></saml:Subject>
              <saml:Conditions NotBefore="{nb}" NotOnOrAfter="{exp}"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>
            </saml:Assertion>
            """;
        XmlSecurityException iiEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(WrapSigned(badIssue)));
        iiEx.FailureCode.ShouldBe("CXML_XUA_INVALID_TIMESTAMP");

        string badAuthn = $"""
            <saml:Assertion xmlns:saml="{Saml2Ns}" Version="2.0" ID="_bad_ai" IssueInstant="{nb}">
              <saml:Issuer>{Issuer}</saml:Issuer>
              <saml:Subject><saml:NameID>u</saml:NameID><saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer"><saml:SubjectConfirmationData NotOnOrAfter="{exp}"/></saml:SubjectConfirmation></saml:Subject>
              <saml:Conditions NotBefore="{nb}" NotOnOrAfter="{exp}"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>
              <saml:AuthnStatement AuthnInstant="{badInstant}"><saml:AuthnContext><saml:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport</saml:AuthnContextClassRef></saml:AuthnContext></saml:AuthnStatement>
            </saml:Assertion>
            """;
        XmlSecurityException aiEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(WrapSigned(badAuthn)));
        aiEx.FailureCode.ShouldBe("CXML_XUA_INVALID_TIMESTAMP");
    }

    [Test]
    public void Xua_RejectsEqualBounds_AndExpiredSessionNotOnOrAfter()
    {
        XuaSamlAssertionValidator validator = CreateValidator(TimeSpan.FromMinutes(1));
        string nb = IsoUtc(FixedNow.AddMinutes(-5));
        string eqTime = IsoUtc(FixedNow);
        string exp = IsoUtc(FixedNow.AddMinutes(10));

        // Conditions NotBefore == NotOnOrAfter
        string eqCond = $"""
            <saml:Assertion xmlns:saml="{Saml2Ns}" Version="2.0" ID="_xua_eq_cond" IssueInstant="{nb}">
              <saml:Issuer>{Issuer}</saml:Issuer>
              <saml:Subject><saml:NameID>u</saml:NameID><saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer"><saml:SubjectConfirmationData NotOnOrAfter="{exp}"/></saml:SubjectConfirmation></saml:Subject>
              <saml:Conditions NotBefore="{eqTime}" NotOnOrAfter="{eqTime}"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>
            </saml:Assertion>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(WrapSigned(eqCond))).FailureCode.ShouldBe("CXML_XUA_INVALID_LIFETIME");

        // SubjectConfirmationData NotBefore == NotOnOrAfter
        string eqSc = $"""
            <saml:Assertion xmlns:saml="{Saml2Ns}" Version="2.0" ID="_xua_eq_sc" IssueInstant="{nb}">
              <saml:Issuer>{Issuer}</saml:Issuer>
              <saml:Subject><saml:NameID>u</saml:NameID><saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer"><saml:SubjectConfirmationData NotBefore="{eqTime}" NotOnOrAfter="{eqTime}"/></saml:SubjectConfirmation></saml:Subject>
              <saml:Conditions NotBefore="{nb}" NotOnOrAfter="{exp}"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>
            </saml:Assertion>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(WrapSigned(eqSc))).FailureCode.ShouldBe("CXML_XUA_INVALID_LIFETIME");

        // Expired SessionNotOnOrAfter
        string expiredSess = $"""
            <saml:Assertion xmlns:saml="{Saml2Ns}" Version="2.0" ID="_xua_exp_sess" IssueInstant="{nb}">
              <saml:Issuer>{Issuer}</saml:Issuer>
              <saml:Subject><saml:NameID>u</saml:NameID><saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer"><saml:SubjectConfirmationData NotOnOrAfter="{exp}"/></saml:SubjectConfirmation></saml:Subject>
              <saml:Conditions NotBefore="{nb}" NotOnOrAfter="{exp}"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>
              <saml:AuthnStatement AuthnInstant="{nb}" SessionNotOnOrAfter="{IsoUtc(FixedNow.AddMinutes(-2))}"><saml:AuthnContext><saml:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport</saml:AuthnContextClassRef></saml:AuthnContext></saml:AuthnStatement>
            </saml:Assertion>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(WrapSigned(expiredSess))).FailureCode.ShouldBe("CXML_XUA_SESSION_EXPIRED");
    }

    private XuaSamlAssertionValidator CreateValidator(TimeSpan? skew = null) =>
        new(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_idpCert], new FixedClock(FixedNow)),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            ClockSkew = skew ?? TimeSpan.Zero,
            TimeProvider = new FixedClock(FixedNow),
            AllowedSubjectConfirmationMethods = Saml2SubjectConfirmationMethods.Bearer,
        });

    private byte[] WrapSigned(string assertionXml)
    {
        byte[] signed = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(assertionXml),
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Assertion", Saml2Ns), XmlIdAttributeRule.SamlId),
            XmlSigningCredentials.FromRsa(_idpRsa, _idpCert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });

        string env = $"""
            <s:Envelope xmlns:s="{Soap12Ns}" xmlns:wsse="{WsseNs}">
              <s:Header>
                <wsse:Security s:mustUnderstand="1">{Encoding.UTF8.GetString(signed)}</wsse:Security>
              </s:Header>
              <s:Body><Ping xmlns="urn:example:t"/></s:Body>
            </s:Envelope>
            """;
        return Encoding.UTF8.GetBytes(env);
    }

    private static string IsoUtc(DateTimeOffset dt) =>
        dt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
