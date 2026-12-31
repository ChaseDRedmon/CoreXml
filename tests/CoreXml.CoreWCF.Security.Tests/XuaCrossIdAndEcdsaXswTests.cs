using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using CoreXml.Cryptography;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Security.Tests;

[TestFixture]
public sealed class XuaCrossIdAndEcdsaXswTests : IDisposable
{
    private const string Soap12Ns = "http://www.w3.org/2003/05/soap-envelope";
    private const string WsseNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    private const string WsuNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
    private const string Saml2Ns = "urn:oasis:names:tc:SAML:2.0:assertion";
    private const string Issuer = "https://issuer.example.invalid/xua";
    private const string Audience = "https://service.example.invalid/xua";
    private static readonly DateTimeOffset FixedNow = new(2026, 6, 15, 12, 5, 0, TimeSpan.Zero);

    private static readonly XmlSignatureProfile Saml2EcdsaSha256Profile = new(
        name: "stx-test-saml2-enveloped-ecdsa-sha256/v1",
        allowedSignatureAlgorithms: [XmlSignatureAlgorithm.EcdsaSha256],
        allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
        allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        idAttributeRule: XmlIdAttributeRule.SamlId,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: false);

    private readonly RSA _rsa;
    private readonly X509Certificate2 _rsaCert;
    private readonly ECDsa _ecdsa;
    private readonly X509Certificate2 _ecdsaCert;

    public XuaCrossIdAndEcdsaXswTests()
    {
        _rsa = RSA.Create(2048);
        _rsaCert = CreateRsaCert(_rsa, "CN=xua-cross-id-rsa.example.invalid");
        _ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _ecdsaCert = CreateEcdsaCert(_ecdsa, "CN=xua-xsw-ecdsa.example.invalid");
    }

    public void Dispose()
    {
        _rsaCert.Dispose();
        _rsa.Dispose();
        _ecdsaCert.Dispose();
        _ecdsa.Dispose();
    }

    [TestCase(XuaVerificationMode.SingleVerify)]
    [TestCase(XuaVerificationMode.DualVerify)]
    public void XuaValidator_Rejects_CrossAttributeIdCollisions_WsuId_XmlId_PlainId_InSecurityHeaderAndBody(
        XuaVerificationMode mode)
    {
        string assertionId = "_assert_1";
        string signedAssertion = BuildSignedAssertionXml(_rsaCert, XmlSignatureProfile.Saml2EnvelopedRsaSha256V1, assertionId);

        XuaSamlAssertionValidator CreateValidator() => new(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_rsaCert], enforceValidityWindow: false),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            VerificationMode = mode,
            TimeProvider = new FixedClock(FixedNow),
        });

        // Control: distinct valid NCNames (wsu:Id="_body_1" + ID="_assert_1") MUST succeed cleanly
        byte[] validEnvelope = WrapSoap12(signedAssertion, bodyAttrs: " wsu:Id=\"_body_1\"");
        CreateValidator().Validate(validEnvelope).AssertionId.ShouldBe(assertionId);

        // 1. Colliding decoys in <wsse:Security>, <s:Header>, and <s:Body> across wsu:Id, xml:id, and plain Id
        string[] decoys =
        [
            $"<Decoy xmlns=\"urn:example:d\" wsu:Id=\"{assertionId}\"/>",
            $"<Decoy xmlns=\"urn:example:d\" xml:id=\"{assertionId}\"/>",
            $"<Decoy xmlns=\"urn:example:d\" Id=\"{assertionId}\"/>",
        ];

        foreach (string decoy in decoys)
        {
            // Inside <wsse:Security>
            XmlSecurityException secEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                CreateValidator().Validate(WrapSoap12(decoy + signedAssertion)));
            secEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
            secEx.FailureCode.ShouldBe("CXML_XUA_DUPLICATE_ID");

            // Inside <s:Header> (outside <wsse:Security>)
            XmlSecurityException hdrEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                CreateValidator().Validate(WrapSoap12(signedAssertion, extraHeaderXml: decoy)));
            hdrEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
            hdrEx.FailureCode.ShouldBe("CXML_XUA_DUPLICATE_ID");

            // Inside <s:Body>
            XmlSecurityException bodyEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                CreateValidator().Validate(WrapSoap12(signedAssertion, bodyInnerXml: decoy + "<Ping/>")));
            bodyEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
            bodyEx.FailureCode.ShouldBe("CXML_XUA_DUPLICATE_ID");
        }

        // 2. Decoy <saml:Assertion wsu:Id="_assert_1"> inside <wsse:Security> -> ProfileMismatch
        string decoyAssertion = BuildUnsignedAssertionXml("_unused").Replace("ID=\"_unused\"", $"wsu:Id=\"{assertionId}\"", StringComparison.Ordinal);
        XmlSecurityException decoyAssertEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            CreateValidator().Validate(WrapSoap12(decoyAssertion + signedAssertion)));
        decoyAssertEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 3. Same-element collision (<saml:Assertion ID="_assert_1" wsu:Id="_assert_1">) -> AmbiguousTarget
        string sameElemCollision = signedAssertion.Replace(
            $"ID=\"{assertionId}\"",
            $"ID=\"{assertionId}\" wsu:Id=\"{assertionId}\"",
            StringComparison.Ordinal);
        XmlSecurityException sameEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            CreateValidator().Validate(WrapSoap12(sameElemCollision)));
        sameEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
        sameEx.FailureCode.ShouldBe("CXML_XUA_DUPLICATE_ID");
    }

    [Test]
    public void XuaValidator_EcdsaSha256_RoundTrip_And_Xsw1Through8_AllFailClosed()
    {
        const string legitId = "_ec_assert_1";
        string signedAssertion = BuildSignedAssertionXml(_ecdsaCert, Saml2EcdsaSha256Profile, legitId);
        string evilUnsignedAssertion = BuildUnsignedAssertionXml("_ec_evil_1", subject: "attacker@evil.invalid");

        XuaSamlAssertionValidator CreateValidator(XuaVerificationMode mode = XuaVerificationMode.SingleVerify) => new(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_ecdsaCert], enforceValidityWindow: false),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            SignatureProfile = Saml2EcdsaSha256Profile,
            VerificationMode = mode,
            TimeProvider = new FixedClock(FixedNow),
        });

        // Happy path: P-256 ECDSA-SHA256 verifies cleanly in SingleVerify
        byte[] validSoap = WrapSoap12(signedAssertion, bodyAttrs: " wsu:Id=\"_body_ec_1\"");
        AuthenticatedXuaContext ctx = CreateValidator(XuaVerificationMode.SingleVerify).Validate(validSoap);
        ctx.AssertionId.ShouldBe(legitId);
        ctx.Principal.FindFirst(ClaimTypes.NameIdentifier)?.Value.ShouldBe("dr.alice@hospital.invalid");

        // XSW1: Clone signed assertion inside <Extensions> inside <wsse:Security> + unsigned evil assertion in direct slot
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            CreateValidator().Validate(WrapSoap12($"<Extensions xmlns=\"urn:example:ext\">{signedAssertion}</Extensions>{evilUnsignedAssertion}")));

        // XSW2: Detach <ds:Signature> from signed assertion into sibling <Wrapper> alongside unsigned evil assertion
        (int sigStart, int sigEnd) = FindSignatureSpan(signedAssertion);
        string sigXml = signedAssertion[sigStart..sigEnd];
        string assertionNoSig = signedAssertion.Remove(sigStart, sigEnd - sigStart);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            CreateValidator().Validate(WrapSoap12($"{evilUnsignedAssertion}<Wrapper xmlns=\"urn:example:w\">{assertionNoSig}{sigXml}</Wrapper>")));

        // XSW3: Evil unsigned sibling assertion prepended before signed assertion
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            CreateValidator().Validate(WrapSoap12(evilUnsignedAssertion + signedAssertion)));

        // XSW4: Signed assertion wrapped inside evil assertion's <saml:Advice>
        string xsw4 = evilUnsignedAssertion.Replace(
            "</saml:Assertion>",
            $"<saml:Advice>{signedAssertion}</saml:Advice></saml:Assertion>",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            CreateValidator().Validate(WrapSoap12(xsw4)));

        // XSW5: Signature moved from legitimate assertion into evil sibling assertion
        string xsw5 = evilUnsignedAssertion.Replace(
            "</saml:Assertion>",
            sigXml + "</saml:Assertion>",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            CreateValidator().Validate(WrapSoap12(assertionNoSig + xsw5)));

        // XSW6: Clone signed assertion into <ds:Object> while mutating active NameID
        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        doc.LoadXml(signedAssertion);
        XmlElement sigElem = (XmlElement)doc.GetElementsByTagName("Signature", "http://www.w3.org/2000/09/xmldsig#")[0]!;
        XmlElement clonedNoSig = (XmlElement)doc.DocumentElement!.CloneNode(deep: true);
        clonedNoSig.RemoveChild(clonedNoSig.GetElementsByTagName("Signature", "http://www.w3.org/2000/09/xmldsig#")[0]!);
        doc.GetElementsByTagName("NameID", Saml2Ns)[0]!.InnerText = "attacker@evil.invalid";
        XmlElement dsObj = doc.CreateElement("Object", "http://www.w3.org/2000/09/xmldsig#");
        dsObj.AppendChild(clonedNoSig);
        sigElem.AppendChild(dsObj);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            CreateValidator().Validate(WrapSoap12(doc.OuterXml)));

        // XSW7: Duplicate ID & cross-attribute ID collisions (ID, wsu:Id, xml:id, Id)
        foreach (string decoy in new[]
        {
            $"<Decoy xmlns=\"urn:example:d\" ID=\"{legitId}\"/>",
            $"<Decoy xmlns=\"urn:example:d\" wsu:Id=\"{legitId}\"/>",
            $"<Decoy xmlns=\"urn:example:d\" xml:id=\"{legitId}\"/>",
            $"<Decoy xmlns=\"urn:example:d\" Id=\"{legitId}\"/>",
        })
        {
            XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                CreateValidator().Validate(WrapSoap12(signedAssertion, bodyInnerXml: decoy + "<Ping/>")));
            ex.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
            ex.FailureCode.ShouldBe("CXML_XUA_DUPLICATE_ID");
        }

        // XSW8: Namespace rebind / InclusiveNamespaces PrefixList tamper on signed assertion
        string xsw8 = signedAssertion.Replace(
            "<ds:Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\" />",
            "<ds:Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"><ec:InclusiveNamespaces xmlns:ec=\"http://www.w3.org/2001/10/xml-exc-c14n#\" PrefixList=\"saml\" /></ds:Transform>",
            StringComparison.Ordinal);
        if (string.Equals(xsw8, signedAssertion, StringComparison.Ordinal))
        {
            xsw8 = signedAssertion.Replace(
                "<Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\" />",
                "<Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"><ec:InclusiveNamespaces xmlns:ec=\"http://www.w3.org/2001/10/xml-exc-c14n#\" PrefixList=\"saml\" /></Transform>",
                StringComparison.Ordinal);
        }
        if (string.Equals(xsw8, signedAssertion, StringComparison.Ordinal))
        {
            xsw8 = signedAssertion.Replace(
                "Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"/>",
                "Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"><ec:InclusiveNamespaces xmlns:ec=\"http://www.w3.org/2001/10/xml-exc-c14n#\" PrefixList=\"saml\"/></Transform>",
                StringComparison.Ordinal);
        }
        string.Equals(xsw8, signedAssertion, StringComparison.Ordinal).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            CreateValidator().Validate(WrapSoap12(xsw8)));
    }

    private static byte[] WrapSoap12(
        string securityInnerXml,
        string extraHeaderXml = "",
        string bodyAttrs = "",
        string bodyInnerXml = "<Ping/>") =>
        Encoding.UTF8.GetBytes($"""
            <s:Envelope xmlns:s="{Soap12Ns}" xmlns:wsse="{WsseNs}" xmlns:wsu="{WsuNs}">
              <s:Header>
                {extraHeaderXml}
                <wsse:Security s:mustUnderstand="true">{securityInnerXml}</wsse:Security>
              </s:Header>
              <s:Body{bodyAttrs}>{bodyInnerXml}</s:Body>
            </s:Envelope>
            """);

    private static string BuildUnsignedAssertionXml(string id, string subject = "dr.alice@hospital.invalid") =>
        $"""
        <saml:Assertion xmlns:saml="{Saml2Ns}" ID="{id}" Version="2.0" IssueInstant="2026-06-15T12:00:00Z">
          <saml:Issuer>{Issuer}</saml:Issuer>
          <saml:Subject>
            <saml:NameID>{subject}</saml:NameID>
            <saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer"/>
          </saml:Subject>
          <saml:Conditions NotBefore="2026-06-15T12:00:00Z" NotOnOrAfter="2026-06-15T12:15:00Z">
            <saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction>
          </saml:Conditions>
          <saml:AuthnStatement AuthnInstant="2026-06-15T12:00:00Z">
            <saml:AuthnContext><saml:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport</saml:AuthnContextClassRef></saml:AuthnContext>
          </saml:AuthnStatement>
        </saml:Assertion>
        """;

    private static string BuildSignedAssertionXml(X509Certificate2 cert, XmlSignatureProfile profile, string id)
    {
        byte[] unsigned = Encoding.UTF8.GetBytes(BuildUnsignedAssertionXml(id));
        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Assertion", Saml2Ns),
            XmlIdAttributeRule.SamlId);
        byte[] signed = XmlEnvelopedSignature.Sign(
            unsigned,
            selector,
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions { Profile = profile });
        return Encoding.UTF8.GetString(signed);
    }

    private static (int Start, int End) FindSignatureSpan(string xml)
    {
        int start = xml.IndexOf("<Signature", StringComparison.Ordinal);
        string closeTag = "</Signature>";
        if (start < 0)
        {
            start = xml.IndexOf("<ds:Signature", StringComparison.Ordinal);
            closeTag = "</ds:Signature>";
        }
        start.ShouldBeGreaterThanOrEqualTo(0);
        int end = xml.IndexOf(closeTag, start, StringComparison.Ordinal);
        end.ShouldBeGreaterThan(start);
        return (start, end + closeTag.Length);
    }

    private static X509Certificate2 CreateRsaCert(RSA rsa, string subject)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 ephemeral = req.CreateSelfSigned(now.AddYears(-2), now.AddYears(2));
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);
    }

    private static X509Certificate2 CreateEcdsaCert(ECDsa ecdsa, string subject)
    {
        var req = new CertificateRequest(subject, ecdsa, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 ephemeral = req.CreateSelfSigned(now.AddYears(-2), now.AddYears(2));
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
