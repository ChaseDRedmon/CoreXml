using System.Buffers;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Saml2.Tests;

[TestFixture]
public sealed class Issue1579BufferWriterTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 31, 18, 0, 0, TimeSpan.Zero);
    private const string IssuerUri = "https://idp.example.invalid";

    [Test]
    public void Saml2ProtocolSerializer_BufferWriterOverloads_MatchByteArrayOverloadsByteForByte()
    {
        var issuer = new Saml2Issuer(IssuerUri, Saml2Constants.NameIdFormatEntity);
        var status = new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess), "OK");
        var nameId = new Saml2NameId("alice@example.invalid", Saml2Constants.NameIdFormatEmailAddress);

        var authnRequest = new Saml2AuthnRequest(
            Id: "_req_1",
            IssueInstant: BaseTime,
            Issuer: issuer,
            Destination: "https://idp.example.invalid/sso",
            AssertionConsumerServiceUrl: "https://sp.example.invalid/acs",
            ProtocolBinding: Saml2Constants.HttpPostBinding,
            ForceAuthn: true,
            IsPassive: false,
            NameIdPolicyFormat: Saml2Constants.NameIdFormatEmailAddress,
            NameIdPolicyAllowCreate: true);

        var assertion = new Saml2Assertion(
            Id: "_assert_1",
            IssueInstant: BaseTime,
            Issuer: issuer,
            Subject: new Saml2Subject(
                nameId,
                [new Saml2SubjectConfirmation(
                    Saml2Constants.SubjectConfirmationMethodBearer,
                    new Saml2SubjectConfirmationData(
                        NotBefore: BaseTime.AddMinutes(-1),
                        NotOnOrAfter: BaseTime.AddMinutes(5),
                        Recipient: "https://sp.example.invalid/acs"))]),
            Conditions: new Saml2Conditions(
                NotBefore: BaseTime.AddMinutes(-1),
                NotOnOrAfter: BaseTime.AddMinutes(5),
                AudienceRestrictions: [new Saml2AudienceRestriction(["https://sp.example.invalid"])]),
            AuthnStatements: [new Saml2AuthnStatement(BaseTime, new Saml2AuthnContext(Saml2Constants.AuthnContextPasswordProtectedTransport), SessionIndex: "_sess_1")],
            AttributeStatements: [new Saml2AttributeStatement([new Saml2Attribute("role", ["admin", "auditor"])])]);

        var response = new Saml2Response(
            Id: "_resp_1",
            IssueInstant: BaseTime,
            Status: status,
            Issuer: issuer,
            Destination: "https://sp.example.invalid/acs",
            InResponseTo: "_req_1",
            Assertions: [assertion]);

        var logoutRequest = new Saml2LogoutRequest(
            Id: "_lreq_1",
            IssueInstant: BaseTime,
            Issuer: issuer,
            NameId: nameId,
            Destination: "https://idp.example.invalid/slo",
            Reason: "urn:oasis:names:tc:SAML:2.0:logout:user",
            NotOnOrAfter: BaseTime.AddMinutes(5),
            SessionIndex: "_sess_1");

        var logoutResponse = new Saml2LogoutResponse(
            Id: "_lresp_1",
            IssueInstant: BaseTime,
            Status: status,
            Issuer: issuer,
            Destination: "https://sp.example.invalid/slo",
            InResponseTo: "_lreq_1");

        AssertMatches(Saml2ProtocolSerializer.WriteAuthnRequest(authnRequest), w => Saml2ProtocolSerializer.WriteAuthnRequest(w, authnRequest));
        AssertMatches(Saml2ProtocolSerializer.WriteResponse(response), w => Saml2ProtocolSerializer.WriteResponse(w, response));
        AssertMatches(Saml2ProtocolSerializer.WriteLogoutRequest(logoutRequest), w => Saml2ProtocolSerializer.WriteLogoutRequest(w, logoutRequest));
        AssertMatches(Saml2ProtocolSerializer.WriteLogoutResponse(logoutResponse), w => Saml2ProtocolSerializer.WriteLogoutResponse(w, logoutResponse));
        AssertMatches(Saml2ProtocolSerializer.WriteAssertion(assertion), w => Saml2ProtocolSerializer.WriteAssertion(w, assertion));

        Should.Throw<ArgumentNullException>(() => Saml2ProtocolSerializer.WriteAuthnRequest(null!, authnRequest));
        Should.Throw<ArgumentNullException>(() => Saml2ProtocolSerializer.WriteResponse(null!, response));
        Should.Throw<ArgumentNullException>(() => Saml2ProtocolSerializer.WriteLogoutRequest(null!, logoutRequest));
        Should.Throw<ArgumentNullException>(() => Saml2ProtocolSerializer.WriteLogoutResponse(null!, logoutResponse));
        Should.Throw<ArgumentNullException>(() => Saml2ProtocolSerializer.WriteAssertion(null!, assertion));
    }

    [Test]
    public void Saml2MetadataWriter_BufferWriterOverloads_MatchByteArrayOverloadsByteForByte()
    {
        var entity = new Saml2EntityDescriptor(
            EntityId: "https://sp.example.invalid/metadata",
            Id: "_ent_1",
            ValidUntil: BaseTime.AddDays(7),
            CacheDuration: TimeSpan.FromHours(6),
            SpSsoDescriptor: new Saml2SpSsoDescriptor(
                ProtocolSupportEnumeration: [Saml2Constants.ProtocolNamespace],
                AssertionConsumerServices: [new Saml2IndexedEndpoint(Saml2Constants.HttpPostBinding, "https://sp.example.invalid/acs", Index: 0, IsDefault: true)],
                SingleLogoutServices: [new Saml2Endpoint(Saml2Constants.HttpRedirectBinding, "https://sp.example.invalid/slo")],
                NameIdFormats: [Saml2Constants.NameIdFormatEmailAddress],
                KeyDescriptors: [],
                AuthnRequestsSigned: true,
                WantAssertionsSigned: true));

        var bundle = new Saml2EntitiesDescriptor(
            Entities: [entity],
            Id: "_bundle_1",
            Name: "urn:example:federation",
            ValidUntil: BaseTime.AddDays(7),
            CacheDuration: TimeSpan.FromHours(6));

        AssertMatches(Saml2MetadataWriter.WriteEntityDescriptor(entity), w => Saml2MetadataWriter.WriteEntityDescriptor(w, entity));
        AssertMatches(Saml2MetadataWriter.WriteEntitiesDescriptor(bundle), w => Saml2MetadataWriter.WriteEntitiesDescriptor(w, bundle));

        Should.Throw<ArgumentNullException>(() => Saml2MetadataWriter.WriteEntityDescriptor(null!, entity));
        Should.Throw<ArgumentNullException>(() => Saml2MetadataWriter.WriteEntitiesDescriptor(null!, bundle));
    }

    [Test]
    public void Saml2EncryptedAssertionProcessor_BufferWriterOverloads_RoundTripAndAvoidDestinationCollision()
    {
        using X509Certificate2 signCert = Saml2TestCerts.CreateRsaCert("CN=idp-1579.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        using X509Certificate2 encCert = Saml2TestCerts.CreateRsaCert("CN=sp-1579.example.invalid", notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));

        var issuer = new Saml2Issuer(IssuerUri);
        var status = new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess));
        var assertion = new Saml2Assertion(
            Id: "_enc_bw_1",
            IssueInstant: BaseTime,
            Issuer: issuer,
            Subject: new Saml2Subject(
                new Saml2NameId("user@example.invalid", Saml2Constants.NameIdFormatEmailAddress),
                [new Saml2SubjectConfirmation(
                    Saml2Constants.SubjectConfirmationMethodBearer,
                    new Saml2SubjectConfirmationData(
                        NotBefore: BaseTime.AddMinutes(-1),
                        NotOnOrAfter: BaseTime.AddMinutes(5),
                        Recipient: "https://sp.example.invalid/acs"))]),
            Conditions: new Saml2Conditions(
                NotBefore: BaseTime.AddMinutes(-1),
                NotOnOrAfter: BaseTime.AddMinutes(5),
                AudienceRestrictions: [new Saml2AudienceRestriction(["https://sp.example.invalid"])]));

        byte[] signed = Saml2ProtocolVerifier.SignAssertion(
            Saml2ProtocolSerializer.WriteAssertion(assertion),
            XmlSigningCredentials.FromCertificate(signCert));

        var recipient = XmlEncryptionRecipient.FromCertificate(encCert, "sp-key");
        var encBuffer = new ArrayBufferWriter<byte>();
        Saml2EncryptedAssertionProcessor.EncryptAssertion(encBuffer, signed, recipient);

        byte[] expectedWrapped = Saml2EncryptedAssertionProcessor.WrapEncryptedAssertionInResponse(
            responseId: "_resp_bw_1",
            issueInstant: BaseTime,
            issuer: issuer,
            status: status,
            encryptedAssertionXml: encBuffer.WrittenSpan,
            destination: "https://sp.example.invalid/acs",
            inResponseTo: "_req_bw_1");

        var wrapBuffer = new ArrayBufferWriter<byte>();
        Saml2EncryptedAssertionProcessor.WrapEncryptedAssertionInResponse(
            output: wrapBuffer,
            responseId: "_resp_bw_1",
            issueInstant: BaseTime,
            issuer: issuer,
            status: status,
            encryptedAssertionXml: encBuffer.WrittenSpan,
            destination: "https://sp.example.invalid/acs",
            inResponseTo: "_req_bw_1");

        wrapBuffer.WrittenSpan.SequenceEqual(expectedWrapped).ShouldBeTrue();

        Saml2VerifiedAssertion verified = Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(
            wrapBuffer.WrittenSpan,
            StaticRsaDecryptionKeyResolver.FromCertificate(encCert, "sp-key"),
            new PinnedCertificateTrustPolicy([signCert], enforceValidityWindow: false),
            verificationOptions: new Saml2VerificationOptions
            {
                TimeProvider = new FixedTimeProvider(BaseTime),
                ExpectedAudience = "https://sp.example.invalid",
                ExpectedRecipient = "https://sp.example.invalid/acs",
                ReplayCache = null,
            });
        verified.Assertion.Id.ShouldBe("_enc_bw_1");

        Should.Throw<ArgumentNullException>(() => Saml2EncryptedAssertionProcessor.EncryptAssertion(null!, signed, recipient));
        Should.Throw<ArgumentNullException>(() => Saml2EncryptedAssertionProcessor.WrapEncryptedAssertionInResponse(null!, "_r", BaseTime, issuer, status, encBuffer.WrittenSpan));
    }

    private static void AssertMatches(byte[] expected, Action<IBufferWriter<byte>> write)
    {
        var writer = new ArrayBufferWriter<byte>();
        write(writer);
        writer.WrittenSpan.SequenceEqual(expected).ShouldBeTrue();
    }
}
