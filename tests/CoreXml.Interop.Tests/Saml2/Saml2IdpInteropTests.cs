using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using CoreXml.Cryptography;
using CoreXml.Saml2;
using CoreSaml2Constants = CoreXml.Saml2.Saml2Constants;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Tokens.Saml2;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Interop.Tests.Saml2;

public sealed class Saml2IdpInteropTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [TestCase("entra-id")]
    [TestCase("okta")]
    [TestCase("keycloak")]
    public void SyntheticIdpResponseShapes_CrossVerifyWithCoreXmlAndIdentityModel(string idpStyle)
    {
        using RSA rsa = RSA.Create(3072);
        var req = new CertificateRequest($"CN={idpStyle}.synthetic.example.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-365), DateTimeOffset.UtcNow.AddDays(365));

        string issuer = $"https://{idpStyle}.synthetic.example.invalid/issuer";
        string audience = "https://sp.synthetic.example.invalid/metadata";
        string nameId = "alice.synthetic@example.invalid";
        string assertionId = $"_assert-{idpStyle}-001";
        string responseId = $"_resp-{idpStyle}-001";

        string unsignedAssertion = idpStyle switch
        {
            // Entra ID style: default xmlns on Assertion, multi-valued string attributes with xsi:type.
            "entra-id" => $"""
                <Assertion ID="{assertionId}" IssueInstant="2026-06-15T11:59:00Z" Version="2.0" xmlns="urn:oasis:names:tc:SAML:2.0:assertion" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xs="http://www.w3.org/2001/XMLSchema">
                  <Issuer>{issuer}</Issuer>
                  <Subject>
                    <NameID Format="urn:oasis:names:tc:SAML:1.1:nameid-format:emailAddress">{nameId}</NameID>
                    <SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer">
                      <SubjectConfirmationData NotOnOrAfter="2026-06-15T12:05:00Z" Recipient="https://sp.synthetic.example.invalid/acs"/>
                    </SubjectConfirmation>
                  </Subject>
                  <Conditions NotBefore="2026-06-15T11:55:00Z" NotOnOrAfter="2026-06-15T12:05:00Z">
                    <AudienceRestriction><Audience>{audience}</Audience></AudienceRestriction>
                  </Conditions>
                  <AuthnStatement AuthnInstant="2026-06-15T11:59:00Z" SessionIndex="_sess-entra">
                    <AuthnContext><AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport</AuthnContextClassRef></AuthnContext>
                  </AuthnStatement>
                  <AttributeStatement>
                    <Attribute Name="http://schemas.microsoft.com/ws/2008/06/identity/claims/role">
                      <AttributeValue xsi:type="xs:string">clinician</AttributeValue>
                      <AttributeValue xsi:type="xs:string">auditor</AttributeValue>
                    </Attribute>
                  </AttributeStatement>
                </Assertion>
                """,
            // Okta style: saml2: prefix, SubjectConfirmationData InResponseTo.
            "okta" => $"""
                <saml2:Assertion xmlns:saml2="urn:oasis:names:tc:SAML:2.0:assertion" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xs="http://www.w3.org/2001/XMLSchema" ID="{assertionId}" IssueInstant="2026-06-15T11:59:00Z" Version="2.0">
                  <saml2:Issuer Format="urn:oasis:names:tc:SAML:2.0:nameid-format:entity">{issuer}</saml2:Issuer>
                  <saml2:Subject>
                    <saml2:NameID Format="urn:oasis:names:tc:SAML:1.1:nameid-format:emailAddress">{nameId}</saml2:NameID>
                    <saml2:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer">
                      <saml2:SubjectConfirmationData InResponseTo="_req-1" NotOnOrAfter="2026-06-15T12:05:00Z" Recipient="https://sp.synthetic.example.invalid/acs"/>
                    </saml2:SubjectConfirmation>
                  </saml2:Subject>
                  <saml2:Conditions NotBefore="2026-06-15T11:55:00Z" NotOnOrAfter="2026-06-15T12:05:00Z">
                    <saml2:AudienceRestriction><saml2:Audience>{audience}</saml2:Audience></saml2:AudienceRestriction>
                  </saml2:Conditions>
                  <saml2:AuthnStatement AuthnInstant="2026-06-15T11:59:00Z" SessionIndex="_sess-okta">
                    <saml2:AuthnContext><saml2:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport</saml2:AuthnContextClassRef></saml2:AuthnContext>
                  </saml2:AuthnStatement>
                  <saml2:AttributeStatement>
                    <saml2:Attribute Name="role" NameFormat="urn:oasis:names:tc:SAML:2.0:attrname-format:basic">
                      <saml2:AttributeValue xsi:type="xs:string">clinician</saml2:AttributeValue>
                      <saml2:AttributeValue xsi:type="xs:string">auditor</saml2:AttributeValue>
                    </saml2:Attribute>
                  </saml2:AttributeStatement>
                </saml2:Assertion>
                """,
            // Keycloak style: saml: prefix, explicit attrname-format:basic.
            _ => $"""
                <saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xs="http://www.w3.org/2001/XMLSchema" ID="{assertionId}" IssueInstant="2026-06-15T11:59:00Z" Version="2.0">
                  <saml:Issuer>{issuer}</saml:Issuer>
                  <saml:Subject>
                    <saml:NameID Format="urn:oasis:names:tc:SAML:1.1:nameid-format:emailAddress">{nameId}</saml:NameID>
                    <saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer">
                      <saml:SubjectConfirmationData NotOnOrAfter="2026-06-15T12:05:00Z" Recipient="https://sp.synthetic.example.invalid/acs"/>
                    </saml:SubjectConfirmation>
                  </saml:Subject>
                  <saml:Conditions NotBefore="2026-06-15T11:55:00Z" NotOnOrAfter="2026-06-15T12:05:00Z">
                    <saml:AudienceRestriction><saml:Audience>{audience}</saml:Audience></saml:AudienceRestriction>
                  </saml:Conditions>
                  <saml:AuthnStatement AuthnInstant="2026-06-15T11:59:00Z" SessionIndex="_sess-kc">
                    <saml:AuthnContext><saml:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport</saml:AuthnContextClassRef></saml:AuthnContext>
                  </saml:AuthnStatement>
                  <saml:AttributeStatement>
                    <saml:Attribute Name="roles" NameFormat="urn:oasis:names:tc:SAML:2.0:attrname-format:basic">
                      <saml:AttributeValue xsi:type="xs:string">clinician</saml:AttributeValue>
                      <saml:AttributeValue xsi:type="xs:string">auditor</saml:AttributeValue>
                    </saml:Attribute>
                  </saml:AttributeStatement>
                </saml:Assertion>
                """,
        };

        byte[] signedAssertion = Saml2ProtocolVerifier.SignAssertion(
            Encoding.UTF8.GetBytes(unsignedAssertion),
            XmlSigningCredentials.FromCertificate(cert),
            XmlSignatureAlgorithm.RsaSha256);

        // 1. Verify standalone signed Assertion with CoreXml.Saml2 (with replay cache & cert pinning).
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        var replay = new BoundedXmlReplayCache();
        var verifyOpts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            ExpectedAudience = audience,
            ExpectedRecipient = "https://sp.synthetic.example.invalid/acs",
            ReplayCache = replay,
            SignatureProfile = Saml2SignatureProfiles.ModernV1,
        };

        Saml2VerifiedAssertion verified = Saml2ProtocolVerifier.VerifyAssertion(signedAssertion, trust, verifyOpts);
        verified.Assertion.Issuer.Value.ShouldBe(issuer);
        verified.Assertion.Subject?.NameId?.Value.ShouldBe(nameId);
        verified.Assertion.AttributeStatements.ShouldNotBeNull();
        verified.Assertion.AttributeStatements[0].Attributes[0].Values.ShouldBe(["clinician", "auditor"]);

        // Replay must be rejected.
        Should.Throw<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(signedAssertion, trust, verifyOpts));

        // 2. Cross-verify the exact same signed assertion bytes with Microsoft.IdentityModel.Tokens.Saml2.
        var handler = new Saml2SecurityTokenHandler();
        var tvp = new TokenValidationParameters
        {
            ValidIssuer = issuer,
            ValidAudience = audience,
            IssuerSigningKey = new X509SecurityKey(cert),
            LifetimeValidator = (nb, exp, _, _) =>
                (nb is null || nb <= BaseTime.UtcDateTime) && (exp is null || exp >= BaseTime.UtcDateTime),
            ValidateLifetime = true,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
        };
        string signedAssertionStr = Encoding.UTF8.GetString(signedAssertion);
        ClaimsPrincipal principal = handler.ValidateToken(signedAssertionStr, tvp, out _);
        principal.FindFirst(ClaimTypes.NameIdentifier)?.Value.ShouldBe(nameId);
        principal.Claims.Where(c => c.Value is "clinician" or "auditor").Select(c => c.Value).ToArray()
            .ShouldBe(["clinician", "auditor"]);

        // 3. Tampered assertion rejected by BOTH CoreXml.Saml2 and IdentityModel.
        string tampered = signedAssertionStr.Replace("clinician", "adminrole", StringComparison.Ordinal);
        Should.Throw<Saml2Exception>(() =>
            Saml2ProtocolVerifier.VerifyAssertion(Encoding.UTF8.GetBytes(tampered), trust, new Saml2VerificationOptions
            {
                TimeProvider = new FixedTimeProvider(BaseTime),
                ReplayCache = new BoundedXmlReplayCache(),
                SignatureProfile = Saml2SignatureProfiles.ModernV1,
            }));
        Should.Throw<SecurityTokenException>(() => handler.ValidateToken(tampered, tvp, out _));

        // 4. Signed Response envelope wrapping unsigned Assertion (Entra/Okta/Keycloak SSO Response shape).
        string responseXml =
            $"<samlp:Response xmlns:samlp=\"{CoreSaml2Constants.ProtocolNamespace}\" ID=\"{responseId}\" Version=\"2.0\" IssueInstant=\"2026-06-15T11:59:00Z\" Destination=\"https://sp.synthetic.example.invalid/acs\">" +
            $"<saml:Issuer xmlns:saml=\"{CoreSaml2Constants.AssertionNamespace}\">{issuer}</saml:Issuer>" +
            "<samlp:Status><samlp:StatusCode Value=\"urn:oasis:names:tc:SAML:2.0:status:Success\"/></samlp:Status>" +
            unsignedAssertion +
            "</samlp:Response>";
        byte[] signedResponse = Saml2ProtocolVerifier.SignResponse(
            Encoding.UTF8.GetBytes(responseXml),
            XmlSigningCredentials.FromCertificate(cert),
            XmlSignatureAlgorithm.RsaSha256);

        Saml2VerifiedResponse verifiedResp = Saml2ProtocolVerifier.VerifyResponse(
            signedResponse,
            trust,
            new Saml2VerificationOptions
            {
                TimeProvider = new FixedTimeProvider(BaseTime),
                ExpectedAudience = audience,
                ExpectedRecipient = "https://sp.synthetic.example.invalid/acs",
                ReplayCache = new BoundedXmlReplayCache(),
                SignatureProfile = Saml2SignatureProfiles.ModernV1,
            });
        verifiedResp.Response.Assertions.ShouldHaveSingleItem().Issuer.Value.ShouldBe(issuer);
        verifiedResp.Response.Assertions.ShouldHaveSingleItem().Subject!.NameId!.Value.ShouldBe(nameId);
    }
}
