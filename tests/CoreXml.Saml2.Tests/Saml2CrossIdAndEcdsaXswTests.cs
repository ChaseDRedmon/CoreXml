using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Saml2.Tests;

[TestFixture]
public sealed class Saml2CrossIdAndEcdsaXswTests
{
    private const string WsuNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void VerifyResponse_Rejects_CrossAttributeIdCollisions_WsuId_XmlId_PlainId()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        var opts = new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(BaseTime), ReplayCache = null };

        string signedResp = Encoding.UTF8.GetString(Saml2ProtocolVerifier.SignResponseAssertion(
            Saml2ProtocolSerializer.WriteResponse(new Saml2Response(
                "_resp_cross",
                BaseTime,
                new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
                new Saml2Issuer("https://idp.example.invalid"),
                Assertions: [CreateSampleAssertion(id: "_assert_cross")])),
            XmlSigningCredentials.FromCertificate(cert)));

        // Control: distinct valid xml:id / Id / wsu:Id in <samlp:Extensions> continues to pass
        string distinctExtension = signedResp.Replace(
            "<samlp:Status>",
            $"<samlp:Extensions><Note xmlns=\"urn:example:n\" xmlns:wsu=\"{WsuNs}\" xml:id=\"_note1\" wsu:Id=\"_note2\" Id=\"_note3\"/></samlp:Extensions><samlp:Status>",
            StringComparison.Ordinal);
        Saml2VerifiedResponse verified = Saml2ProtocolVerifier.VerifyResponse(Encoding.UTF8.GetBytes(distinctExtension), trust, opts);
        verified.Assertion.Id.ShouldBe("_assert_cross");

        // Cross-attribute collisions against signed Assertion ID="_assert_cross" MUST fail closed
        string[] collidingExtensions =
        [
            $"<samlp:Extensions><Decoy xmlns=\"urn:example:d\" xmlns:wsu=\"{WsuNs}\" wsu:Id=\"_assert_cross\"/></samlp:Extensions>",
            "<samlp:Extensions><Decoy xmlns=\"urn:example:d\" xml:id=\"_assert_cross\"/></samlp:Extensions>",
            "<samlp:Extensions><Decoy xmlns=\"urn:example:d\" Id=\"_assert_cross\"/></samlp:Extensions>",
        ];

        foreach (string ext in collidingExtensions)
        {
            string mutated = signedResp.Replace("<samlp:Status>", ext + "<samlp:Status>", StringComparison.Ordinal);
            Saml2Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
                Saml2ProtocolVerifier.VerifyResponse(Encoding.UTF8.GetBytes(mutated), trust, opts));
            ex.FailureKind.ShouldBe(Saml2FailureKind.AmbiguousTarget);
            ex.FailureCode.ShouldBe("CXML_SAML2_DUPLICATE_ID");
        }

        // Cross-attribute collision against Response ID="_resp_cross" MUST also fail closed
        string respCollision = signedResp.Replace(
            "<samlp:Status>",
            "<samlp:Extensions><Decoy xmlns=\"urn:example:d\" xml:id=\"_resp_cross\"/></samlp:Extensions><samlp:Status>",
            StringComparison.Ordinal);
        Saml2Exception respEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2ProtocolVerifier.VerifyResponse(Encoding.UTF8.GetBytes(respCollision), trust, opts));
        respEx.FailureKind.ShouldBe(Saml2FailureKind.AmbiguousTarget);
        respEx.FailureCode.ShouldBe("CXML_SAML2_DUPLICATE_ID");
    }

    [Test]
    public void VerifyResponse_EcdsaSha256_Xsw1Through8_AndCrossIdCollisions_AllRejectedFailClosed()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateEcdsaCert();
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        var opts = new Saml2VerificationOptions
        {
            TimeProvider = new FixedTimeProvider(BaseTime),
            SignatureProfile = Saml2SignatureProfiles.ModernV1,
            ReplayCache = null,
        };

        byte[] signedRespBytes = Saml2ProtocolVerifier.SignResponse(
            Saml2ProtocolSerializer.WriteResponse(new Saml2Response(
                "_ec_resp1",
                BaseTime,
                new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
                new Saml2Issuer("https://idp.example.invalid"),
                Assertions: [CreateSampleAssertion(id: "_ec_assert1", subjectEmail: "alice@example.invalid")])),
            XmlSigningCredentials.FromCertificate(cert),
            XmlSignatureAlgorithm.EcdsaSha256);

        byte[] signedAssertionRespBytes = Saml2ProtocolVerifier.SignResponseAssertion(
            Saml2ProtocolSerializer.WriteResponse(new Saml2Response(
                "_ec_resp2",
                BaseTime,
                new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
                new Saml2Issuer("https://idp.example.invalid"),
                Assertions: [CreateSampleAssertion(id: "_ec_assert2", subjectEmail: "alice@example.invalid")])),
            XmlSigningCredentials.FromCertificate(cert),
            XmlSignatureAlgorithm.EcdsaSha256);

        // Control: both ECDSA-SHA256 signed envelopes verify cleanly
        Saml2ProtocolVerifier.VerifyResponse(signedRespBytes, trust, opts).Assertion.Id.ShouldBe("_ec_assert1");
        Saml2ProtocolVerifier.VerifyResponse(signedAssertionRespBytes, trust, opts).Assertion.Id.ShouldBe("_ec_assert2");

        string validSignedResp = Encoding.UTF8.GetString(signedRespBytes);
        string validSignedAssertionResp = Encoding.UTF8.GetString(signedAssertionRespBytes);
        string evilAssertion = Encoding.UTF8.GetString(Saml2ProtocolSerializer.WriteAssertion(
            CreateSampleAssertion(id: "_ec_evil1", subjectEmail: "mallory@example.invalid")))
            .Replace(" xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\"", string.Empty, StringComparison.Ordinal);

        // XSW1: Clone signed Response inside Extensions of an unsigned wrapper Response
        string xsw1 = $"<samlp:Response xmlns:samlp=\"{Saml2Constants.ProtocolNamespace}\" xmlns:saml=\"{Saml2Constants.AssertionNamespace}\" ID=\"_wrap\" Version=\"2.0\" IssueInstant=\"{BaseTime.UtcDateTime:O}\"><samlp:Extensions>{validSignedResp}</samlp:Extensions><samlp:Status><samlp:StatusCode Value=\"{Saml2Constants.StatusSuccess}\"/></samlp:Status>{evilAssertion}</samlp:Response>";
        AssertRejectedXsw(xsw1, trust, opts);

        // XSW2: Relocate detached Signature into an unsigned sibling wrapper
        (int sigStart, int sigEnd) = FindSignatureSpan(validSignedResp);
        string sigXml = validSignedResp[sigStart..sigEnd];
        string respNoSig = validSignedResp.Remove(sigStart, sigEnd - sigStart);
        string xsw2 = $"<samlp:Response xmlns:samlp=\"{Saml2Constants.ProtocolNamespace}\" xmlns:saml=\"{Saml2Constants.AssertionNamespace}\" ID=\"_xsw2\" Version=\"2.0\" IssueInstant=\"{BaseTime.UtcDateTime:O}\"><samlp:Status><samlp:StatusCode Value=\"{Saml2Constants.StatusSuccess}\"/></samlp:Status>{evilAssertion}<samlp:Extensions>{respNoSig}{sigXml}</samlp:Extensions></samlp:Response>";
        AssertRejectedXsw(xsw2, trust, opts);

        // XSW3: Evil unsigned Assertion prepended before signed Assertion
        string xsw3 = validSignedAssertionResp.Replace("<saml:Assertion ", evilAssertion + "<saml:Assertion ", StringComparison.Ordinal);
        AssertRejectedXsw(xsw3, trust, opts);

        // XSW4: Signed Assertion wrapped inside evil Assertion's Advice
        string xsw4 = validSignedAssertionResp.Replace("<saml:Assertion ", $"<saml:Assertion ID=\"_evilwrap\" Version=\"2.0\" IssueInstant=\"{BaseTime.UtcDateTime:O}\"><saml:Issuer>https://evil.example.invalid</saml:Issuer><saml:Advice><saml:Assertion ", StringComparison.Ordinal)
            .Replace("</samlp:Response>", "</saml:Advice></saml:Assertion></samlp:Response>", StringComparison.Ordinal);
        AssertRejectedXsw(xsw4, trust, opts);

        // XSW5: Signature moved from Assertion to evil sibling
        (int aSigStart, int aSigEnd) = FindSignatureSpan(validSignedAssertionResp);
        string aSig = validSignedAssertionResp[aSigStart..aSigEnd];
        string xsw5 = validSignedAssertionResp.Remove(aSigStart, aSigEnd - aSigStart)
            .Replace("</samlp:Response>", aSig + evilAssertion + "</samlp:Response>", StringComparison.Ordinal);
        AssertRejectedXsw(xsw5, trust, opts);

        // XSW6: Signed Assertion relocated into Extensions while evil Assertion sits in direct slot
        int aStart = validSignedAssertionResp.IndexOf("<saml:Assertion ", StringComparison.Ordinal);
        int aEnd = validSignedAssertionResp.IndexOf("</saml:Assertion>", StringComparison.Ordinal) + "</saml:Assertion>".Length;
        string signedAssertionOnly = validSignedAssertionResp[aStart..aEnd];
        string xsw6 = validSignedAssertionResp.Remove(aStart, aEnd - aStart)
            .Replace("<samlp:Status>", $"<samlp:Extensions>{signedAssertionOnly}</samlp:Extensions><samlp:Status>", StringComparison.Ordinal)
            .Replace("</samlp:Response>", evilAssertion + "</samlp:Response>", StringComparison.Ordinal);
        AssertRejectedXsw(xsw6, trust, opts);

        // XSW7: Signed Assertion wrapped inside Extensions + duplicate ID on evil Assertion
        string evilSameId = evilAssertion.Replace("ID=\"_ec_evil1\"", "ID=\"_ec_assert2\"", StringComparison.Ordinal);
        string xsw7 = validSignedAssertionResp.Remove(aStart, aEnd - aStart)
            .Replace("<samlp:Status>", $"<samlp:Extensions>{signedAssertionOnly}</samlp:Extensions><samlp:Status>", StringComparison.Ordinal)
            .Replace("</samlp:Response>", evilSameId + "</samlp:Response>", StringComparison.Ordinal);
        AssertRejectedXsw(xsw7, trust, opts);

        // XSW8: Duplicate direct Assertion with same ID + cross-attribute wsu:Id collision
        string xsw8 = validSignedAssertionResp.Replace("</samlp:Response>", evilSameId + "</samlp:Response>", StringComparison.Ordinal);
        AssertRejectedXsw(xsw8, trust, opts);

        string crossId = validSignedAssertionResp.Replace(
            "<samlp:Status>",
            $"<samlp:Extensions><Decoy xmlns=\"urn:example:d\" xmlns:wsu=\"{WsuNs}\" wsu:Id=\"_ec_assert2\"/></samlp:Extensions><samlp:Status>",
            StringComparison.Ordinal);
        AssertRejectedXsw(crossId, trust, opts);
    }

    private static (int Start, int End) FindSignatureSpan(string xml)
    {
        int start = xml.IndexOf("<Signature ", StringComparison.Ordinal);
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

    private static void AssertRejectedXsw(string xml, IXmlSignerTrustPolicy trust, Saml2VerificationOptions opts)
    {
        Saml2Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2ProtocolVerifier.VerifyResponse(Encoding.UTF8.GetBytes(xml), trust, opts));
        (ex.FailureKind is Saml2FailureKind.SecurityViolation or Saml2FailureKind.AmbiguousTarget).ShouldBeTrue(
            $"Expected SecurityViolation or AmbiguousTarget, got {ex.FailureKind} ({ex.FailureCode}).");
    }

    private static Saml2Assertion CreateSampleAssertion(string id, string subjectEmail = "alice@example.invalid") =>
        new(
            Id: id,
            IssueInstant: BaseTime,
            Issuer: new Saml2Issuer("https://idp.example.invalid"),
            Subject: new Saml2Subject(
                new Saml2NameId(subjectEmail, Saml2Constants.NameIdFormatEmailAddress),
                [new Saml2SubjectConfirmation(
                    Saml2Constants.SubjectConfirmationMethodBearer,
                    new Saml2SubjectConfirmationData(NotOnOrAfter: BaseTime.AddMinutes(5), Recipient: "https://sp.example.invalid/acs", InResponseTo: "_req1"))]),
            Conditions: new Saml2Conditions(
                NotBefore: BaseTime.AddMinutes(-1),
                NotOnOrAfter: BaseTime.AddMinutes(5),
                AudienceRestrictions: [new Saml2AudienceRestriction(["https://sp.example.invalid"])]),
            AuthnStatements: [new Saml2AuthnStatement(BaseTime, new Saml2AuthnContext(Saml2Constants.AuthnContextPasswordProtectedTransport), "_sess1")],
            AttributeStatements: [new Saml2AttributeStatement([new Saml2Attribute("urn:oid:department", ["engineering"])])]);
}
