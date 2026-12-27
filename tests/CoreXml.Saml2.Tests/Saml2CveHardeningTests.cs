using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Saml2;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Saml2.Tests;

public sealed class Saml2CveHardeningTests
{
    [Test]
    public void Saml2Limits_Clamps_Depth_Namespaces_CertsPerEntity_And_CandidateAttempts()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Saml2Limits { MaxDepth = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Saml2Limits { MaxDepth = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Saml2Limits { MaxNamespaceBindings = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Saml2Limits { MaxNamespaceBindings = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Saml2Limits { MaxCertificatesPerEntity = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Saml2Limits { MaxCertificatesPerEntity = 257 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Saml2Limits { MaxCandidateVerificationAttempts = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Saml2Limits { MaxCandidateVerificationAttempts = 257 });

        var limits = new Saml2Limits
        {
            MaxDepth = 1024,
            MaxNamespaceBindings = 1024,
            MaxCertificatesPerEntity = 256,
            MaxCandidateVerificationAttempts = 256,
        };
        limits.ToXmlSecurityLimits().MaxCandidateVerificationAttempts.ShouldBe(256);
    }

    [Test]
    public void MetadataReader_Enforces_MaxCertificatesPerEntity_In_Single_And_Streaming_Bundles()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert();
        string certB64 = Convert.ToBase64String(cert.RawData);

        var certElements = new StringBuilder();
        for (int i = 0; i < 4; i++)
            certElements.Append("<ds:X509Certificate>").Append(certB64).Append("</ds:X509Certificate>");

        string entityXml = $"""
            <md:EntityDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" entityID="https://idp.example.invalid" ID="_ent1">
              <md:IDPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
                <md:KeyDescriptor use="signing">
                  <ds:KeyInfo><ds:X509Data>{certElements}</ds:X509Data></ds:KeyInfo>
                </md:KeyDescriptor>
                <md:SingleSignOnService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect" Location="https://idp.example.invalid/sso"/>
              </md:IDPSSODescriptor>
            </md:EntityDescriptor>
            """;

        var tightLimits = new Saml2Limits { MaxCertificatesPerEntity = 3 };
        Saml2Exception singleEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2MetadataReader.ReadEntityDescriptor(Encoding.UTF8.GetBytes(entityXml), tightLimits));
        singleEx.FailureCode.ShouldBe("CXML_SAML2_LIMIT_CERTS_PER_ENTITY");

        string bundleXml = $"""
            <md:EntitiesDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" ID="_bundle1">
              {entityXml}
            </md:EntitiesDescriptor>
            """;
        Saml2Exception bundleEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2MetadataReader.ReadEntitiesDescriptor(Encoding.UTF8.GetBytes(bundleXml), tightLimits));
        bundleEx.FailureCode.ShouldBe("CXML_SAML2_LIMIT_CERTS_PER_ENTITY");
    }

    [Test]
    public void ResolveTrustedEntity_Deduplicates_Unspecified_Certificates_And_Disposes_Once()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert();
        ReadOnlyMemory<byte> der = cert.RawData;
        var descriptor = new Saml2EntityDescriptor(
            "https://idp.example.invalid",
            IdpSsoDescriptor: new Saml2IdpSsoDescriptor(
                ["urn:oasis:names:tc:SAML:2.0:protocol"],
                [new Saml2KeyDescriptor(Saml2KeyUse.Unspecified, [der, der])],
                [new Saml2Endpoint(Saml2Constants.HttpRedirectBinding, "https://idp.example.invalid/sso")]));

        using Saml2TrustedEntity trusted = Saml2MetadataReader.ResolveTrustedEntity(descriptor);
        trusted.SigningCertificates.ShouldHaveSingleItem();
        trusted.EncryptionCertificates.ShouldHaveSingleItem();
        trusted.EncryptionCertificates[0].ShouldBeSameAs(trusted.SigningCertificates[0]);
    }

    [Test]
    public void Unsigned_Reads_Reject_Invalid_NcName_Id_Attributes()
    {
        byte[] badAssertion = """
            <saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" ID="123-not-ncname" Version="2.0" IssueInstant="2026-04-01T12:00:00Z">
              <saml:Issuer>https://idp.example.invalid</saml:Issuer>
            </saml:Assertion>
            """u8.ToArray();

        Saml2Exception ex1 = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolSerializer.ReadAssertion(badAssertion));
        ex1.FailureCode.ShouldBe("CXML_SAML2_INVALID_ID");

        byte[] badBundle = """
            <md:EntitiesDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" ID="999invalid">
            </md:EntitiesDescriptor>
            """u8.ToArray();

        Saml2Exception ex2 = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2MetadataReader.ReadEntitiesDescriptor(badBundle));
        ex2.FailureCode.ShouldBe("CXML_SAML2_INVALID_ID");
    }

    [Test]
    public void HttpRedirectBinding_PreFilters_Untrusted_And_Caps_CandidateVerificationAttempts()
    {
        using X509Certificate2 signer = Saml2TestCerts.CreateRsaCert("CN=signer.example.invalid");
        using X509Certificate2 wrong1 = Saml2TestCerts.CreateRsaCert("CN=wrong1.example.invalid");
        using X509Certificate2 wrong2 = Saml2TestCerts.CreateRsaCert("CN=wrong2.example.invalid");
        using X509Certificate2 ecCert = Saml2TestCerts.CreateEcdsaCert("CN=ec.example.invalid");
        using X509Certificate2 expired = Saml2TestCerts.CreateRsaCert(
            "CN=expired.example.invalid",
            notBefore: DateTimeOffset.UtcNow.AddDays(-10),
            notAfter: DateTimeOffset.UtcNow.AddDays(-1));

        byte[] reqXml = "<samlp:AuthnRequest xmlns:samlp=\"urn:oasis:names:tc:SAML:2.0:protocol\" ID=\"_req1\" Version=\"2.0\" IssueInstant=\"2026-04-01T12:00:00Z\"/>"u8.ToArray();
        var creds = XmlSigningCredentials.FromCertificate(signer);
        string query = Saml2HttpRedirectBinding.EncodeRequest(reqXml, "state1", creds, XmlSignatureAlgorithm.RsaSha256);

        // Cap exceeded when > MaxCandidateVerificationAttempts compatible RSA certs precede signer
        var capPolicy = new PinnedCertificateTrustPolicy([wrong1, wrong2, signer], enforceValidityWindow: false);
        Saml2Exception capEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2HttpRedirectBinding.DecodeAndVerify(query, capPolicy, requireSignature: true, new Saml2Limits { MaxCandidateVerificationAttempts = 2 }));
        capEx.FailureCode.ShouldBe("CXML_SAML2_CANDIDATE_KEY_LIMIT");

        // Incompatible ECDSA + expired certs are filtered out BEFORE counting RSA verification attempts
        var preFilterPolicy = new PinnedCertificateTrustPolicy([expired, ecCert, signer], enforceValidityWindow: true);
        Saml2HttpRedirectMessage ok = Saml2HttpRedirectBinding.DecodeAndVerify(
            query,
            preFilterPolicy,
            requireSignature: true,
            new Saml2Limits { MaxCandidateVerificationAttempts = 1 });
        ok.Signer.ShouldNotBeNull();

        // Only expired cert -> fails with UntrustedSigner before crypto
        var expiredOnly = new PinnedCertificateTrustPolicy([expired], enforceValidityWindow: true);
        Saml2Exception untrustedEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2HttpRedirectBinding.DecodeAndVerify(query, expiredOnly, requireSignature: true));
        untrustedEx.FailureKind.ShouldBe(Saml2FailureKind.UntrustedSigner);
        untrustedEx.FailureCode.ShouldBe("CXML_SAML2_UNTRUSTED_SIGNER");
    }
}
