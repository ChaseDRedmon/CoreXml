using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

public sealed class XmlKeyInfoMatcherTests
{
    private static X509Certificate2 CreateRsaCertificate(string subject, bool includeSki = true)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={subject}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (includeSki)
        {
            req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, critical: false));
        }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 ephemeral = req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);
    }

    private static X509Certificate2 CreateEcCertificate(string subject, ECCurve curve)
    {
        using var ecdsa = ECDsa.Create(curve);
        var req = new CertificateRequest($"CN={subject}", ecdsa, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, critical: false));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 ephemeral = req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);
    }

    [Test]
    public void ParseAndMatch_X509Certificate_MatchesThumbprintAndPublicKey_RejectsDifferentCert()
    {
        using X509Certificate2 certA = CreateRsaCertificate("HolderA");
        using X509Certificate2 certB = CreateRsaCertificate("HolderB");

        string xml = $"""
            <ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
              <ds:X509Data>
                <ds:X509Certificate>{Convert.ToBase64String(certA.RawData)}</ds:X509Certificate>
              </ds:X509Data>
            </ds:KeyInfo>
            """;

        XmlParsedKeyInfo parsed = XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(xml));
        parsed.HasKeyMaterial.ShouldBeTrue();
        parsed.CertificateThumbprintSha256.ShouldBe(certA.GetCertHashString(HashAlgorithmName.SHA256));

        XmlKeyInfoMatcher.MatchesCertificate(parsed, certA, XmlKeyInfoMatchMode.CertificateThumbprint).ShouldBeTrue();
        XmlKeyInfoMatcher.MatchesCertificate(parsed, certA, XmlKeyInfoMatchMode.PublicKey).ShouldBeTrue();
        XmlKeyInfoMatcher.MatchesCertificate(parsed, certB, XmlKeyInfoMatchMode.CertificateThumbprint).ShouldBeFalse();
        XmlKeyInfoMatcher.MatchesCertificate(parsed, certB, XmlKeyInfoMatchMode.PublicKey).ShouldBeFalse();

        XmlVerifiedSigner signerA = new(
            certA.Subject,
            certA.GetCertHashString(HashAlgorithmName.SHA256),
            new DateTimeOffset(certA.NotBefore.ToUniversalTime(), TimeSpan.Zero),
            new DateTimeOffset(certA.NotAfter.ToUniversalTime(), TimeSpan.Zero),
            keyId: null,
            certA.PublicKey.ExportSubjectPublicKeyInfo(),
            ReadOnlyMemory<byte>.Empty);
        XmlKeyInfoMatcher.MatchesSigner(parsed, signerA, XmlKeyInfoMatchMode.CertificateThumbprint).ShouldBeTrue();
        XmlKeyInfoMatcher.MatchesSigner(parsed, signerA, XmlKeyInfoMatchMode.PublicKey).ShouldBeTrue();
    }

    [Test]
    public void ParseAndMatch_X509Ski_MatchesPublicKeyModeOnly()
    {
        using X509Certificate2 certA = CreateRsaCertificate("SkiHolderA", includeSki: true);
        using X509Certificate2 certB = CreateRsaCertificate("SkiHolderB", includeSki: true);

        byte[] ski = certA.Extensions.OfType<X509SubjectKeyIdentifierExtension>().Single().SubjectKeyIdentifierBytes.ToArray();
        string xml = $"""
            <ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
              <ds:X509Data>
                <ds:X509SKI>{Convert.ToBase64String(ski)}</ds:X509SKI>
              </ds:X509Data>
            </ds:KeyInfo>
            """;

        XmlParsedKeyInfo parsed = XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(xml));
        parsed.HasKeyMaterial.ShouldBeTrue();
        XmlKeyInfoMatcher.MatchesCertificate(parsed, certA, XmlKeyInfoMatchMode.PublicKey).ShouldBeTrue();
        XmlKeyInfoMatcher.MatchesCertificate(parsed, certA, XmlKeyInfoMatchMode.CertificateThumbprint).ShouldBeFalse();
        XmlKeyInfoMatcher.MatchesCertificate(parsed, certB, XmlKeyInfoMatchMode.PublicKey).ShouldBeFalse();
    }

    [Test]
    public void ParseAndMatch_RsaKeyValue_And_EcKeyValue_MatchPublicKey()
    {
        using X509Certificate2 rsaCert = CreateRsaCertificate("RsaHolder");
        using RSA rsaPub = rsaCert.GetRSAPublicKey()!;
        RSAParameters rsaParams = rsaPub.ExportParameters(includePrivateParameters: false);

        string rsaXml = $"""
            <ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
              <ds:KeyValue>
                <ds:RSAKeyValue>
                  <ds:Modulus>{Convert.ToBase64String(rsaParams.Modulus!)}</ds:Modulus>
                  <ds:Exponent>{Convert.ToBase64String(rsaParams.Exponent!)}</ds:Exponent>
                </ds:RSAKeyValue>
              </ds:KeyValue>
            </ds:KeyInfo>
            """;

        XmlParsedKeyInfo parsedRsa = XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(rsaXml));
        XmlKeyInfoMatcher.MatchesCertificate(parsedRsa, rsaCert, XmlKeyInfoMatchMode.PublicKey).ShouldBeTrue();
        XmlKeyInfoMatcher.MatchesCertificate(parsedRsa, rsaCert, XmlKeyInfoMatchMode.CertificateThumbprint).ShouldBeFalse();

        using X509Certificate2 ecCert = CreateEcCertificate("EcHolder", ECCurve.NamedCurves.nistP256);
        using ECDsa ecPub = ecCert.GetECDsaPublicKey()!;
        ECParameters ecParams = ecPub.ExportParameters(includePrivateParameters: false);
        byte[] uncompressedPoint = new byte[1 + ecParams.Q.X!.Length + ecParams.Q.Y!.Length];
        uncompressedPoint[0] = 0x04;
        ecParams.Q.X.CopyTo(uncompressedPoint, 1);
        ecParams.Q.Y.CopyTo(uncompressedPoint, 1 + ecParams.Q.X.Length);

        string ecXml = $"""
            <ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#" xmlns:dsig11="http://www.w3.org/2009/xmldsig11#">
              <ds:KeyValue>
                <dsig11:ECKeyValue>
                  <dsig11:NamedCurve URI="urn:oid:1.2.840.10045.3.1.7"/>
                  <dsig11:PublicKey>{Convert.ToBase64String(uncompressedPoint)}</dsig11:PublicKey>
                </dsig11:ECKeyValue>
              </ds:KeyValue>
            </ds:KeyInfo>
            """;

        XmlParsedKeyInfo parsedEc = XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(ecXml));
        XmlKeyInfoMatcher.MatchesCertificate(parsedEc, ecCert, XmlKeyInfoMatchMode.PublicKey).ShouldBeTrue();
        XmlKeyInfoMatcher.MatchesCertificate(parsedEc, rsaCert, XmlKeyInfoMatchMode.PublicKey).ShouldBeFalse();
    }

    [Test]
    public void ParseKeyInfo_RejectsRetrievalMethod_And_ConflictingKeys()
    {
        string retrievalXml = """
            <ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
              <ds:RetrievalMethod URI="https://attacker.invalid/key.cer"/>
            </ds:KeyInfo>
            """;

        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(retrievalXml)));
        ex.FailureCode.ShouldBe("CXML_SEC_EXTERNAL_KEY_REF");

        using X509Certificate2 certA = CreateRsaCertificate("ConflictA");
        using X509Certificate2 certB = CreateRsaCertificate("ConflictB");
        using RSA rsaB = certB.GetRSAPublicKey()!;
        RSAParameters rsaParamsB = rsaB.ExportParameters(includePrivateParameters: false);

        string conflictingXml = $"""
            <ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
              <ds:X509Data>
                <ds:X509Certificate>{Convert.ToBase64String(certA.RawData)}</ds:X509Certificate>
              </ds:X509Data>
              <ds:KeyValue>
                <ds:RSAKeyValue>
                  <ds:Modulus>{Convert.ToBase64String(rsaParamsB.Modulus!)}</ds:Modulus>
                  <ds:Exponent>{Convert.ToBase64String(rsaParamsB.Exponent!)}</ds:Exponent>
                </ds:RSAKeyValue>
              </ds:KeyValue>
            </ds:KeyInfo>
            """;

        XmlSecurityException conflictEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(conflictingXml)));
        conflictEx.FailureCode.ShouldBe("CXML_KEYINFO_CONFLICTING_KEYS");
    }

    [Test]
    public void PreflightAndVerify_HolderOfKeySubjectKeyInfo_DoesNotShadowSignatureKeyInfo()
    {
        // Regression test: <saml:SubjectConfirmationData>/<ds:KeyInfo> appears BEFORE <ds:Signature>/<ds:KeyInfo>.
        // Preflight MUST only capture UntrustedSignerHint from <ds:Signature>/<ds:KeyInfo>, never from SubjectConfirmationData!
        using X509Certificate2 idpCert = CreateRsaCertificate("IdpSigner");
        using X509Certificate2 holderCert = CreateRsaCertificate("ClientHolder");

        string unsignedAssertion = $"""
            <saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" ID="_hok_preflight_1" Version="2.0" IssueInstant="2026-04-01T12:00:00Z">
              <saml:Issuer>https://idp.example.invalid</saml:Issuer>
              <saml:Subject>
                <saml:NameID>dr.house</saml:NameID>
                <saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:holder-of-key">
                  <saml:SubjectConfirmationData>
                    <ds:KeyInfo>
                      <ds:X509Data>
                        <ds:X509Certificate>{Convert.ToBase64String(holderCert.RawData)}</ds:X509Certificate>
                      </ds:X509Data>
                    </ds:KeyInfo>
                  </saml:SubjectConfirmationData>
                </saml:SubjectConfirmation>
              </saml:Subject>
            </saml:Assertion>
            """;

        XmlTargetSelector selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion"),
            XmlIdAttributeRule.SamlId);

        byte[] signed = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(unsignedAssertion),
            selector,
            XmlSigningCredentials.FromCertificate(idpCert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });

        XmlSecurityPreflightResult preflight = XmlSecurityPreflight.Analyze(
            signed,
            selector,
            XmlSignatureProfile.Saml2EnvelopedRsaSha256V1);

        CryptographicOperations.FixedTimeEquals(preflight.UntrustedSignerHint.RawCertificateDer.Span, idpCert.RawData).ShouldBeTrue();

        var trustPolicy = new PinnedCertificateTrustPolicy([idpCert], enforceValidityWindow: false);
        using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
            signed,
            selector,
            trustPolicy,
            new XmlVerificationOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });

        verified.Signer.ThumbprintSha256.ShouldBe(idpCert.GetCertHashString(HashAlgorithmName.SHA256));
        CryptographicOperations.FixedTimeEquals(
            verified.Signer.SubjectPublicKeyInfo.Span,
            idpCert.PublicKey.ExportSubjectPublicKeyInfo()).ShouldBeTrue();
    }
}
