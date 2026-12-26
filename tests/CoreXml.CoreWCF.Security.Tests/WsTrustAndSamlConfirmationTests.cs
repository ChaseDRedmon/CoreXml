using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.CoreWCF;
using CoreXml.CoreWCF.Security;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Security.Tests;

public sealed class WsTrustAndSamlConfirmationTests
{
    private const string Issuer = "https://sts.example.invalid/xua";
    private const string Audience = "https://gateway.example.invalid/xcpd";
    private static readonly DateTimeOffset FixedNow = new(2026, 4, 1, 12, 5, 0, TimeSpan.Zero);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static X509Certificate2 CreateCertificate(string cn)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, critical: false));
        using X509Certificate2 ephemeral = req.CreateSelfSigned(FixedNow.AddDays(-1), FixedNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);
    }

    private static byte[] BuildSignedSamlAssertion(
        string assertionId,
        X509Certificate2 idpCert,
        string confirmationMethodUri,
        X509Certificate2? hokHolderCert = null,
        bool signAssertion = true)
    {
        string notBefore = FixedNow.AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string notOnOrAfter = FixedNow.AddMinutes(30).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string issueInstant = FixedNow.AddMinutes(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        string confirmationData = hokHolderCert is not null
            ? $"""
               <saml:SubjectConfirmationData NotOnOrAfter="{notOnOrAfter}">
                 <ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
                   <ds:X509Data>
                     <ds:X509Certificate>{Convert.ToBase64String(hokHolderCert.RawData)}</ds:X509Certificate>
                   </ds:X509Data>
                 </ds:KeyInfo>
               </saml:SubjectConfirmationData>
               """
            : $"""<saml:SubjectConfirmationData NotOnOrAfter="{notOnOrAfter}"/>""";

        string xml = $"""
            <saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" ID="{assertionId}" Version="2.0" IssueInstant="{issueInstant}">
              <saml:Issuer>{Issuer}</saml:Issuer>
              <saml:Subject>
                <saml:NameID Format="urn:oasis:names:tc:SAML:1.1:nameid-format:unspecified">dr.sara@hospital.example</saml:NameID>
                <saml:SubjectConfirmation Method="{confirmationMethodUri}">
                  {confirmationData}
                </saml:SubjectConfirmation>
              </saml:Subject>
              <saml:Conditions NotBefore="{notBefore}" NotOnOrAfter="{notOnOrAfter}">
                <saml:AudienceRestriction>
                  <saml:Audience>{Audience}</saml:Audience>
                </saml:AudienceRestriction>
              </saml:Conditions>
              <saml:AuthnStatement AuthnInstant="{issueInstant}">
                <saml:AuthnContext>
                  <saml:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:X509</saml:AuthnContextClassRef>
                </saml:AuthnContext>
              </saml:AuthnStatement>
            </saml:Assertion>
            """;

        byte[] unsignedBytes = Encoding.UTF8.GetBytes(xml);
        if (!signAssertion)
            return unsignedBytes;

        XmlTargetSelector selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion"),
            XmlIdAttributeRule.SamlId);

        return XmlEnvelopedSignature.Sign(
            unsignedBytes,
            selector,
            XmlSigningCredentials.FromCertificate(idpCert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });
    }

    private static byte[] WrapAssertionInSoap12(byte[] assertionUtf8, string extraHeaders = "")
    {
        string assertionXml = Encoding.UTF8.GetString(assertionUtf8);
        string soap = $"""
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:a="http://www.w3.org/2005/08/addressing" xmlns:wsse="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd">
              <s:Header>
                <a:Action s:mustUnderstand="1">urn:ihe:iti:2007:CrossGatewayQuery</a:Action>
                <a:MessageID>urn:uuid:{Guid.NewGuid():D}</a:MessageID>
                <a:To s:mustUnderstand="1">{Audience}</a:To>
                {extraHeaders}
                <wsse:Security s:mustUnderstand="1">{assertionXml}</wsse:Security>
              </s:Header>
              <s:Body>
                <Ping xmlns="urn:example:ping">ok</Ping>
              </s:Body>
            </s:Envelope>
            """;
        return Encoding.UTF8.GetBytes(soap);
    }

    [Test]
    public void WsTrust13And14_RstRstrAndRstrc_RoundTripAndPreserveIssuedSamlSignature()
    {
        using X509Certificate2 stsCert = CreateCertificate("HealthSts");
        using X509Certificate2 holderCert = CreateCertificate("ClientGateway");

        var rst = new WsTrustRequestSecurityToken
        {
            Version = WsTrustVersion.WsTrust14,
            Context = "ctx-xua-001",
            RequestType = WsTrustConstants.IssueRequestType,
            TokenType = WsTrustConstants.Saml2TokenType,
            AppliesTo = new WsAddressingEndpointReference(
                Audience,
                [WsAddressingEndpointReference.CreateReferenceParameter("HomeCommunityId", "urn:ihe:iti:xca", "urn:oid:2.16.840.1.113883.3.1")]),
            KeyType = WsTrustConstants.PublicKeyKeyType,
            KeySize = 2048,
            Lifetime = new WsTrustLifetime(FixedNow, FixedNow.AddHours(1)),
            UseKeyCertificateDer = holderCert.RawData,
            ActAsRawXmlUtf8 = Encoding.UTF8.GetBytes("""<saml:NameID xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion">delegate-clinician</saml:NameID>"""),
            ClaimsDialect = WsTrustConstants.IdentityClaimsDialect,
        };
        rst.Claims.Add(new WsTrustClaimType("urn:oasis:names:tc:xspa:1.0:subject:purposeofuse"));
        rst.Claims.Add(new WsTrustClaimType("urn:oasis:names:tc:xspa:1.0:subject:organization", isOptional: true));

        byte[] rstBytes = WsTrustSerializer.SerializeRst(rst);
        WsTrustRequestSecurityToken parsedRst = WsTrustSerializer.DeserializeRst(rstBytes);

        parsedRst.Version.ShouldBe(WsTrustVersion.WsTrust14);
        parsedRst.Context.ShouldBe("ctx-xua-001");
        parsedRst.RequestType.ShouldBe(WsTrustConstants.IssueRequestType);
        parsedRst.TokenType.ShouldBe(WsTrustConstants.Saml2TokenType);
        (parsedRst.AppliesTo?.Address).ShouldBe(Audience);
        parsedRst.AppliesTo!.ReferenceParameters.ShouldHaveSingleItem();
        parsedRst.AppliesTo.ReferenceParameters[0].InnerText.ShouldBe("urn:oid:2.16.840.1.113883.3.1");
        parsedRst.KeyType.ShouldBe(WsTrustConstants.PublicKeyKeyType);
        parsedRst.KeySize.ShouldBe(2048);
        CryptographicOperations.FixedTimeEquals(parsedRst.UseKeyCertificateDer.Span, holderCert.RawData).ShouldBeTrue();
        Encoding.UTF8.GetString(parsedRst.ActAsRawXmlUtf8.Span).ShouldContain("delegate-clinician",Case.Sensitive);
        parsedRst.Claims.Count.ShouldBe(2);
        parsedRst.Claims[0].IsOptional.ShouldBeFalse();
        parsedRst.Claims[1].IsOptional.ShouldBeTrue();

        // Issue a real signed SAML 2.0 HoK assertion, wrap in RSTRC, round-trip, extract, and verify XMLDSig!
        byte[] signedAssertion = BuildSignedSamlAssertion(
            "_sts_issued_hok_1",
            stsCert,
            "urn:oasis:names:tc:SAML:2.0:cm:holder-of-key",
            hokHolderCert: holderCert);

        var rstr = new WsTrustRequestSecurityTokenResponse
        {
            Context = "ctx-xua-001",
            TokenType = WsTrustConstants.Saml2TokenType,
            AppliesTo = new WsAddressingEndpointReference(Audience),
            Lifetime = new WsTrustLifetime(FixedNow, FixedNow.AddMinutes(30)),
            RequestedSecurityTokenUtf8 = signedAssertion,
            RequestedAttachedReferenceId = "_sts_issued_hok_1",
            RequestedUnattachedReferenceId = "_sts_issued_hok_1",
        };
        var rstrc = new WsTrustRequestSecurityTokenResponseCollection();
        rstrc.Responses.Add(rstr);

        byte[] rstrcBytes = WsTrustSerializer.SerializeRstrCollection(rstrc);
        WsTrustRequestSecurityTokenResponseCollection parsedRstrc = WsTrustSerializer.DeserializeRstrCollection(rstrcBytes);
        parsedRstrc.Responses.ShouldHaveSingleItem();
        parsedRstrc.Responses[0].RequestedAttachedReferenceId.ShouldBe("_sts_issued_hok_1");
        parsedRstrc.Responses[0].RequestedSecurityTokenUtf8.ToArray().ShouldBe(signedAssertion);

        byte[] extractedAssertion = WsTrustSerializer.ExtractIssuedSaml2AssertionUtf8(rstrcBytes);
        extractedAssertion.ShouldBe(signedAssertion);

        // Verify the extracted HoK assertion directly through XuaSamlAssertionValidator with TLS client cert proof!
        byte[] soapEnvelope = WrapAssertionInSoap12(extractedAssertion);
        var validator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([stsCert], new FixedTimeProvider(FixedNow)),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            TimeProvider = new FixedTimeProvider(FixedNow),
            AllowedSubjectConfirmationMethods = Saml2SubjectConfirmationMethods.HolderOfKey,
        });

        AuthenticatedXuaContext auth = validator.Validate(
            soapEnvelope,
            new XuaProofOfPossession { TlsClientCertificate = holderCert });
        auth.AssertionId.ShouldBe("_sts_issued_hok_1");
        auth.ConfirmationMethod.ShouldBe(Saml2SubjectConfirmationMethods.HolderOfKey);
    }

    [Test]
    public async Task Saml2HolderOfKey_VerifiedViaWsSecuritySoapSignature_RejectsWrongOrMissingProof()
    {
        using X509Certificate2 idpCert = CreateCertificate("HokIdp");
        using X509Certificate2 holderCert = CreateCertificate("HokClient");
        using X509Certificate2 imposterCert = CreateCertificate("ImposterClient");

        byte[] hokAssertion = BuildSignedSamlAssertion(
            "_hok_soap_1",
            idpCert,
            "urn:oasis:names:tc:SAML:2.0:cm:holder-of-key",
            hokHolderCert: holderCert);
        byte[] soapWithHok = WrapAssertionInSoap12(hokAssertion);

        // 1. Fail-closed when missing proof-of-possession or mismatched key.
        var directValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([idpCert], new FixedTimeProvider(FixedNow)),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            TimeProvider = new FixedTimeProvider(FixedNow),
            AllowedSubjectConfirmationMethods = Saml2SubjectConfirmationMethods.HolderOfKey,
        });

        XmlSecurityException missingEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => directValidator.Validate(soapWithHok));
        missingEx.FailureCode.ShouldBe("CXML_XUA_HOK_MISSING_PROOF");

        XmlSecurityException mismatchEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            directValidator.Validate(soapWithHok, new XuaProofOfPossession { TlsClientCertificate = imposterCert }));
        mismatchEx.FailureCode.ShouldBe("CXML_XUA_HOK_PROOF_MISMATCH");

        // 2. End-to-end WS-Security SOAP 1.2 signature signed by holderCert satisfies HoK proof automatically!
        byte[] signedSoap = await WsSecuritySoapProtector.ProtectAsync(
            soapWithHok,
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(holderCert),
                TimeProvider = new FixedTimeProvider(FixedNow),
            });

        using ValidatedSoapEnvelope validated = await WsSecuritySoapProtector.ValidateAsync(
            signedSoap,
            new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([holderCert], new FixedTimeProvider(FixedNow)),
                TimeProvider = new FixedTimeProvider(FixedNow),
                XuaValidator = directValidator,
                RequireXuaAssertion = true,
            });

        validated.Context.XuaContext.ShouldNotBeNull();
        validated.Context.XuaContext!.ConfirmationMethod.ShouldBe(Saml2SubjectConfirmationMethods.HolderOfKey);
        validated.Context.XuaContext.AssertionId.ShouldBe("_hok_soap_1");

        // 3. Signed by an imposter (even if trusted at transport/WS-Security layer) MUST fail HoK proof!
        byte[] imposterSignedSoap = await WsSecuritySoapProtector.ProtectAsync(
            soapWithHok,
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(imposterCert),
                TimeProvider = new FixedTimeProvider(FixedNow),
            });

        XmlSecurityException imposterEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(
                imposterSignedSoap,
                new WsSecuritySoapValidationOptions
                {
                    Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                    SignerTrustPolicy = new PinnedCertificateTrustPolicy([holderCert, imposterCert], new FixedTimeProvider(FixedNow)),
                    TimeProvider = new FixedTimeProvider(FixedNow),
                    XuaValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
                    {
                        SignerTrustPolicy = new PinnedCertificateTrustPolicy([idpCert], new FixedTimeProvider(FixedNow)),
                        ValidIssuers = [Issuer],
                        ValidAudiences = [Audience],
                        TimeProvider = new FixedTimeProvider(FixedNow),
                        AllowedSubjectConfirmationMethods = Saml2SubjectConfirmationMethods.HolderOfKey,
                    }),
                    RequireXuaAssertion = true,
                }));
        imposterEx.FailureCode.ShouldBe("CXML_XUA_HOK_PROOF_MISMATCH");
    }

    [Test]
    public async Task Saml2SenderVouches_SignedByAttestingGateway_SucceedsAndRejectsUnsigned()
    {
        using X509Certificate2 gatewayCert = CreateCertificate("AttestingGateway");

        byte[] svAssertion = BuildSignedSamlAssertion(
            "_sv_assertion_1",
            gatewayCert,
            "urn:oasis:names:tc:SAML:2.0:cm:sender-vouches",
            hokHolderCert: null,
            signAssertion: false);
        byte[] soapWithSv = WrapAssertionInSoap12(svAssertion);

        var xuaValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([gatewayCert], new FixedTimeProvider(FixedNow)),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            TimeProvider = new FixedTimeProvider(FixedNow),
            AllowedSubjectConfirmationMethods = Saml2SubjectConfirmationMethods.SenderVouches,
        });

        // 1. Unsigned direct call fails closed!
        XmlSecurityException unsignedEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => xuaValidator.Validate(soapWithSv));
        unsignedEx.FailureCode.ShouldBe("CXML_XUA_SV_MISSING_MESSAGE_SIGNATURE");

        // 2. Protected with SignSamlAssertionWhenPresent = true -> SOAP signature covers #_sv_assertion_1 directly!
        WsSecuritySoapProfile svProfile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1
            .WithExtendedHeaderProtection(signSamlAssertionWhenPresent: true);

        byte[] protectedSoap = await WsSecuritySoapProtector.ProtectAsync(
            soapWithSv,
            new WsSecuritySoapProtectionOptions
            {
                Profile = svProfile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(gatewayCert),
                TimeProvider = new FixedTimeProvider(FixedNow),
            });

        using ValidatedSoapEnvelope validated = await WsSecuritySoapProtector.ValidateAsync(
            protectedSoap,
            new WsSecuritySoapValidationOptions
            {
                Profile = svProfile,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([gatewayCert], new FixedTimeProvider(FixedNow)),
                TimeProvider = new FixedTimeProvider(FixedNow),
                XuaValidator = xuaValidator,
                RequireXuaAssertion = true,
            });

        validated.Context.XuaContext.ShouldNotBeNull();
        validated.Context.XuaContext!.ConfirmationMethod.ShouldBe(Saml2SubjectConfirmationMethods.SenderVouches);
        validated.Context.XuaContext.AssertionId.ShouldBe("_sv_assertion_1");

        // 3. Tampering with the Sender-Vouches assertion invalidates the SOAP signature!
        string tampered = Encoding.UTF8.GetString(protectedSoap).Replace("dr.sara@hospital.example", "dr.evil@hospital.example", StringComparison.Ordinal);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(
                Encoding.UTF8.GetBytes(tampered),
                new WsSecuritySoapValidationOptions
                {
                    Profile = svProfile,
                    SignerTrustPolicy = new PinnedCertificateTrustPolicy([gatewayCert], new FixedTimeProvider(FixedNow)),
                    TimeProvider = new FixedTimeProvider(FixedNow),
                    XuaValidator = xuaValidator,
                    RequireXuaAssertion = true,
                }));
    }

    [Test]
    public async Task WsSecurityExtendedAddressingProtection_SignsReplyToFaultToFromAndReferenceParameters_DetectsTampering()
    {
        using X509Certificate2 senderCert = CreateCertificate("AddressingSender");

        string soap = $"""
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:a="http://www.w3.org/2005/08/addressing" xmlns:app="urn:example:routing">
              <s:Header>
                <a:Action s:mustUnderstand="1">urn:example:async</a:Action>
                <a:MessageID>urn:uuid:{Guid.NewGuid():D}</a:MessageID>
                <a:To s:mustUnderstand="1">{Audience}</a:To>
                <a:ReplyTo><a:Address>https://callback.example.invalid/reply</a:Address></a:ReplyTo>
                <a:FaultTo><a:Address>https://callback.example.invalid/fault</a:Address></a:FaultTo>
                <a:From><a:Address>https://sender.example.invalid/node</a:Address></a:From>
                <app:TenantId a:IsReferenceParameter="true">hospital-west</app:TenantId>
              </s:Header>
              <s:Body>
                <Ping xmlns="urn:example:ping">hello</Ping>
              </s:Body>
            </s:Envelope>
            """;

        WsSecuritySoapProfile extendedProfile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1
            .WithExtendedHeaderProtection(
                signReplyToWhenPresent: true,
                signFaultToWhenPresent: true,
                signFromWhenPresent: true,
                signReferenceParametersWhenPresent: true);

        var limits = new XmlSecurityLimits { MaxReferences = 16 };
        byte[] protectedBytes = await WsSecuritySoapProtector.ProtectAsync(
            Encoding.UTF8.GetBytes(soap),
            new WsSecuritySoapProtectionOptions
            {
                Profile = extendedProfile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                TimeProvider = new FixedTimeProvider(FixedNow),
                Limits = limits,
            });

        using ValidatedSoapEnvelope validated = await WsSecuritySoapProtector.ValidateAsync(
            protectedBytes,
            new WsSecuritySoapValidationOptions
            {
                Profile = extendedProfile,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], new FixedTimeProvider(FixedNow)),
                TimeProvider = new FixedTimeProvider(FixedNow),
                Limits = limits,
            });

        validated.Context.VerifiedReplyToAddress.ShouldBe("https://callback.example.invalid/reply");
        validated.Context.VerifiedFaultToAddress.ShouldBe("https://callback.example.invalid/fault");
        validated.Context.VerifiedFromAddress.ShouldBe("https://sender.example.invalid/node");

        // Tampering with ReplyTo or ReferenceParameter MUST fail verification!
        string tamperedReplyTo = Encoding.UTF8.GetString(protectedBytes)
            .Replace("https://callback.example.invalid/reply", "https://attacker.invalid/reply", StringComparison.Ordinal);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(
                Encoding.UTF8.GetBytes(tamperedReplyTo),
                new WsSecuritySoapValidationOptions
                {
                    Profile = extendedProfile,
                    SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], new FixedTimeProvider(FixedNow)),
                    TimeProvider = new FixedTimeProvider(FixedNow),
                    Limits = limits,
                }));

        string tamperedRefParam = Encoding.UTF8.GetString(protectedBytes)
            .Replace("hospital-west", "hospital-evil", StringComparison.Ordinal);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(
                Encoding.UTF8.GetBytes(tamperedRefParam),
                new WsSecuritySoapValidationOptions
                {
                    Profile = extendedProfile,
                    SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], new FixedTimeProvider(FixedNow)),
                    TimeProvider = new FixedTimeProvider(FixedNow),
                    Limits = limits,
                }));
    }

    [Test]
    public void P30_M05c_WsTrustSerializer_AlignsNameTableQuota_WrapsXmlException_AndRejectsDuplicates()
    {
        // 1. >16 KiB of distinct element names in <wsa:ReferenceParameters> succeeds when MaxDecodedCharacters permits it.
        var sb = new StringBuilder();
        sb.Append("""<wst:RequestSecurityToken xmlns:wst="http://docs.oasis-open.org/ws-sx/ws-trust/200512" xmlns:wsp="http://schemas.xmlsoap.org/ws/2004/09/policy" xmlns:wsa="http://www.w3.org/2005/08/addressing">""");
        sb.Append("""<wst:RequestType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/Issue</wst:RequestType>""");
        sb.Append("""<wsp:AppliesTo><wsa:EndpointReference><wsa:Address>https://rp.example.invalid/</wsa:Address><wsa:ReferenceParameters>""");
        for (int i = 0; i < 650; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<p{i:D4}_distinct_element_name_padding_xyz xmlns=\"urn:rp\">v</p{i:D4}_distinct_element_name_padding_xyz>");
        sb.Append("""</wsa:ReferenceParameters></wsa:EndpointReference></wsp:AppliesTo></wst:RequestSecurityToken>""");

        var limits = new XmlSecurityLimits { MaxDecodedCharacters = 512 * 1024, MaxInputBytes = 512 * 1024, MaxAggregateWorkUnits = 20_000 };
        WsTrustRequestSecurityToken parsed = WsTrustSerializer.DeserializeRst(Encoding.UTF8.GetBytes(sb.ToString()), limits);
        (parsed.AppliesTo?.Address).ShouldBe("https://rp.example.invalid/");
        parsed.AppliesTo!.ReferenceParameters.Count.ShouldBe(650);

        // 2. Duplicate <wst:RequestType>, <wsp:AppliesTo>, and <wst:UseKey> rejected with XmlSecurityException.
        byte[] dupReqType = Encoding.UTF8.GetBytes(
            """<wst:RequestSecurityToken xmlns:wst="http://docs.oasis-open.org/ws-sx/ws-trust/200512"><wst:RequestType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/Issue</wst:RequestType><wst:RequestType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/Renew</wst:RequestType></wst:RequestSecurityToken>""");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => WsTrustSerializer.DeserializeRst(dupReqType)).FailureCode.ShouldBe("CXML_WST_DUPLICATE_REQUEST_TYPE");

        byte[] dupAppliesTo = Encoding.UTF8.GetBytes(
            """<wst:RequestSecurityToken xmlns:wst="http://docs.oasis-open.org/ws-sx/ws-trust/200512" xmlns:wsp="http://schemas.xmlsoap.org/ws/2004/09/policy" xmlns:wsa="http://www.w3.org/2005/08/addressing"><wst:RequestType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/Issue</wst:RequestType><wsp:AppliesTo><wsa:EndpointReference><wsa:Address>https://a.invalid/</wsa:Address></wsa:EndpointReference></wsp:AppliesTo><wsp:AppliesTo><wsa:EndpointReference><wsa:Address>https://b.invalid/</wsa:Address></wsa:EndpointReference></wsp:AppliesTo></wst:RequestSecurityToken>""");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => WsTrustSerializer.DeserializeRst(dupAppliesTo)).FailureCode.ShouldBe("CXML_WST_DUPLICATE_APPLIES_TO");

        using X509Certificate2 cert = CreateCertificate("DupUseKey");
        string certB64 = Convert.ToBase64String(cert.RawData);
        byte[] dupUseKey = Encoding.UTF8.GetBytes(
            $$"""<wst:RequestSecurityToken xmlns:wst="http://docs.oasis-open.org/ws-sx/ws-trust/200512" xmlns:ds="http://www.w3.org/2000/09/xmldsig#"><wst:RequestType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/Issue</wst:RequestType><wst:UseKey><ds:KeyInfo><ds:X509Data><ds:X509Certificate>{{certB64}}</ds:X509Certificate></ds:X509Data></ds:KeyInfo></wst:UseKey><wst:UseKey><CustomKey/></wst:UseKey></wst:RequestSecurityToken>""");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => WsTrustSerializer.DeserializeRst(dupUseKey)).FailureCode.ShouldBe("CXML_WST_DUPLICATE_USE_KEY");

        byte[] dupRstrAppliesTo = Encoding.UTF8.GetBytes(
            """<wst:RequestSecurityTokenResponse xmlns:wst="http://docs.oasis-open.org/ws-sx/ws-trust/200512" xmlns:wsp="http://schemas.xmlsoap.org/ws/2004/09/policy" xmlns:wsa="http://www.w3.org/2005/08/addressing"><wsp:AppliesTo><wsa:EndpointReference><wsa:Address>https://a.invalid/</wsa:Address></wsa:EndpointReference></wsp:AppliesTo><wsp:AppliesTo><wsa:EndpointReference><wsa:Address>https://b.invalid/</wsa:Address></wsa:EndpointReference></wsp:AppliesTo></wst:RequestSecurityTokenResponse>""");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => WsTrustSerializer.DeserializeRstr(dupRstrAppliesTo)).FailureCode.ShouldBe("CXML_WST_DUPLICATE_APPLIES_TO");

        // 3. Tight MaxDecodedCharacters causes XmlDictionaryReader quota XmlException -> mapped to XmlSecurityException (never raw XmlException).
        byte[] tightEprRst = Encoding.UTF8.GetBytes(
            """<wst:RequestSecurityToken xmlns:wst="http://docs.oasis-open.org/ws-sx/ws-trust/200512" xmlns:wsp="http://schemas.xmlsoap.org/ws/2004/09/policy" xmlns:wsa="http://www.w3.org/2005/08/addressing"><wst:RequestType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/Issue</wst:RequestType><wsp:AppliesTo><wsa:EndpointReference><wsa:Address>https://a.invalid/</wsa:Address><wsa:ReferenceParameters><LongElementNameExceedingTinyNameTable xmlns="urn:x">v</LongElementNameExceedingTinyNameTable></wsa:ReferenceParameters></wsa:EndpointReference></wsp:AppliesTo></wst:RequestSecurityToken>""");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            WsTrustSerializer.DeserializeRst(tightEprRst, new XmlSecurityLimits { MaxDecodedCharacters = 16 }));
    }

    [Test]
    public void WsTrustSerializer_InheritedNamespacesWithSpecialXmlChars_PreservedViaUtf8XmlWriter()
    {
        byte[] rstBytes = Encoding.UTF8.GetBytes(
            """<wst:RequestSecurityToken xmlns:wst="http://docs.oasis-open.org/ws-sx/ws-trust/200512" xmlns:wsp="http://schemas.xmlsoap.org/ws/2004/09/policy" xmlns:wsa="http://www.w3.org/2005/08/addressing" xmlns:ext="urn:example:a&amp;b&gt;c"><wst:RequestType>http://docs.oasis-open.org/ws-sx/ws-trust/200512/Issue</wst:RequestType><wsp:AppliesTo><wsa:EndpointReference><wsa:Address>https://rp.example.invalid/</wsa:Address><wsa:ReferenceParameters><ext:Tenant>t1</ext:Tenant></wsa:ReferenceParameters></wsa:EndpointReference></wsp:AppliesTo><wst:UseKey><ext:CustomKey>k1</ext:CustomKey></wst:UseKey></wst:RequestSecurityToken>""");

        WsTrustRequestSecurityToken parsed = WsTrustSerializer.DeserializeRst(rstBytes);
        (parsed.AppliesTo?.Address).ShouldBe("https://rp.example.invalid/");
        parsed.AppliesTo!.ReferenceParameters.ShouldHaveSingleItem();
        parsed.AppliesTo.ReferenceParameters[0].NamespaceURI.ShouldBe("urn:example:a&b>c");
        parsed.AppliesTo.ReferenceParameters[0].LocalName.ShouldBe("Tenant");
        parsed.UseKeyRawXmlUtf8.IsEmpty.ShouldBeFalse();

        string useKeyXml = Encoding.UTF8.GetString(parsed.UseKeyRawXmlUtf8.Span);
        useKeyXml.ShouldContain("xmlns:ext=\"urn:example:a&amp;b&gt;c\"",Case.Sensitive);
        using var doc = CoreXml.Dom.XmlDocument.Parse(parsed.UseKeyRawXmlUtf8.Span);
        doc.RootElement.NamespaceUri.ShouldBe("urn:example:a&b>c");
    }

    [Test]
    public void XuaSamlAssertionValidator_HolderOfKey_InheritedNamespacesWithSpecialChars_ValidatedViaUtf8XmlWriter()
    {
        using X509Certificate2 idpCert = CreateCertificate("HokInheritedNsIdp");
        using X509Certificate2 holderCert = CreateCertificate("HokInheritedNsClient");

        string notBefore = FixedNow.AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string notOnOrAfter = FixedNow.AddMinutes(30).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string issueInstant = FixedNow.AddMinutes(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        // Declare xmlns:ds and an extra namespace with XML-special characters on Assertion (inherited by ds:KeyInfo).
        string xml = $"""
            <saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" xmlns:ext="urn:example:a&amp;b&gt;c" ID="_hok_inherited_ns_1" Version="2.0" IssueInstant="{issueInstant}">
              <saml:Issuer>{Issuer}</saml:Issuer>
              <saml:Subject>
                <saml:NameID Format="urn:oasis:names:tc:SAML:1.1:nameid-format:unspecified">dr.sara@hospital.example</saml:NameID>
                <saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:holder-of-key">
                  <saml:SubjectConfirmationData NotOnOrAfter="{notOnOrAfter}">
                    <ds:KeyInfo>
                      <ds:X509Data>
                        <ds:X509Certificate>{Convert.ToBase64String(holderCert.RawData)}</ds:X509Certificate>
                      </ds:X509Data>
                    </ds:KeyInfo>
                  </saml:SubjectConfirmationData>
                </saml:SubjectConfirmation>
              </saml:Subject>
              <saml:Conditions NotBefore="{notBefore}" NotOnOrAfter="{notOnOrAfter}">
                <saml:AudienceRestriction>
                  <saml:Audience>{Audience}</saml:Audience>
                </saml:AudienceRestriction>
              </saml:Conditions>
              <saml:AuthnStatement AuthnInstant="{issueInstant}">
                <saml:AuthnContext>
                  <saml:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:X509</saml:AuthnContextClassRef>
                </saml:AuthnContext>
              </saml:AuthnStatement>
            </saml:Assertion>
            """;

        XmlTargetSelector selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion"),
            XmlIdAttributeRule.SamlId);
        byte[] signedAssertion = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(xml),
            selector,
            XmlSigningCredentials.FromCertificate(idpCert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });

        var validator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([idpCert], new FixedTimeProvider(FixedNow)),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            TimeProvider = new FixedTimeProvider(FixedNow),
            AllowedSubjectConfirmationMethods = Saml2SubjectConfirmationMethods.HolderOfKey,
        });

        AuthenticatedXuaContext auth = validator.Validate(
            WrapAssertionInSoap12(signedAssertion),
            new XuaProofOfPossession { TlsClientCertificate = holderCert });
        auth.AssertionId.ShouldBe("_hok_inherited_ns_1");
        auth.ConfirmationMethod.ShouldBe(Saml2SubjectConfirmationMethods.HolderOfKey);
    }
}
